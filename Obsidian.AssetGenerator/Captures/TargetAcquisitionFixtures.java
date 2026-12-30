import com.google.gson.GsonBuilder;
import com.google.gson.JsonArray;
import com.google.gson.JsonNull;
import com.google.gson.JsonObject;
import com.google.gson.JsonParser;
import java.nio.file.Files;
import java.nio.file.Path;
import java.nio.file.StandardCopyOption;
import java.util.ArrayList;
import java.util.List;
import java.util.Map;
import java.util.UUID;
import net.minecraft.core.BlockPos;
import net.minecraft.core.Direction;
import net.minecraft.core.registries.BuiltInRegistries;
import net.minecraft.resources.Identifier;
import net.minecraft.server.MinecraftServer;
import net.minecraft.server.level.ClientInformation;
import net.minecraft.server.level.ServerLevel;
import net.minecraft.server.level.ServerPlayer;
import net.minecraft.world.InteractionHand;
import net.minecraft.world.entity.Entity;
import net.minecraft.world.entity.EntitySpawnReason;
import net.minecraft.world.entity.EntityTypes;
import net.minecraft.world.entity.EquipmentSlot;
import net.minecraft.world.entity.LivingEntity;
import net.minecraft.world.entity.Mob;
import net.minecraft.world.entity.ai.goal.Goal;
import net.minecraft.world.entity.ai.goal.WrappedGoal;
import net.minecraft.world.entity.ai.goal.target.HurtByTargetGoal;
import net.minecraft.world.entity.animal.bee.Bee;
import net.minecraft.world.entity.monster.Phantom;
import net.minecraft.world.item.ItemStack;
import net.minecraft.world.item.Items;
import net.minecraft.world.level.block.BeehiveBlock;
import net.minecraft.world.level.block.Block;
import net.minecraft.world.level.block.Blocks;
import net.minecraft.world.level.block.entity.BeehiveBlockEntity;
import net.minecraft.world.phys.BlockHitResult;
import net.minecraft.world.phys.Vec3;

/**
 * Records native 26.3 target acquisition: a hurt mob's HurtByTargetGoal and the allies it alerts, a hive harvest's
 * targets and anger, and a phantom spawned the way PhantomSpawner spawns one. Nothing ticks: each case calls the
 * native goal or block method directly, inside one server task.
 */
public final class TargetAcquisitionFixtures {
    private static MinecraftServer server;
    private static final int Flags = Block.UPDATE_CLIENTS | Block.UPDATE_KNOWN_SHAPE
        | Block.UPDATE_SUPPRESS_DROPS | Block.UPDATE_SKIP_ON_PLACE;

    public static void main(String[] args) throws Exception {
        var fixture = Path.of(args[0]);
        var root = JsonParser.parseString(Files.readString(fixture)).getAsJsonObject();
        try {
            startServer();
            server.submit(() -> {
                var level = server.overworld();
                for (int x = -2; x <= 3; x++) {
                    for (int z = -2; z <= 3; z++) {
                        level.getChunk(x, z);
                    }
                }

                capture(root, level);
            }).join();

            root.addProperty("version", server.getServerVersion());
            root.addProperty("jarSha256", args[1]);
            var gson = new GsonBuilder().setPrettyPrinting().serializeNulls().create();
            writeFixture(fixture, gson.toJson(root) + "\n");

            System.out.println("Captured " + root.getAsJsonArray("hurtBy").size() + " hurt-by, "
                + root.getAsJsonArray("hiveHarvest").size() + " hive harvest and "
                + root.getAsJsonArray("phantom").size() + " phantom cases");
            System.out.flush();
            Runtime.getRuntime().halt(0);
        } catch (Throwable error) {
            error.printStackTrace();
            System.out.flush();
            Runtime.getRuntime().halt(1);
        }
    }

    private static void capture(JsonObject root, ServerLevel level) {
        var origin = root.getAsJsonArray("origin");
        var center = new BlockPos(origin.get(0).getAsInt(), origin.get(1).getAsInt(), origin.get(2).getAsInt());
        for (var element : root.getAsJsonArray("hurtBy")) {
            prepare(level, center);
            captureHurtBy(level, center, element.getAsJsonObject());
        }

        for (var element : root.getAsJsonArray("hiveHarvest")) {
            prepare(level, center);
            captureHive(level, center, element.getAsJsonObject());
        }

        for (var element : root.getAsJsonArray("phantom")) {
            prepare(level, center);
            capturePhantom(level, center, element.getAsJsonObject());
        }
    }

    // HurtByTargetGoal: the hurt mob's own registered goal decides and starts; each ally's target is then read.
    private static void captureHurtBy(ServerLevel level, BlockPos center, JsonObject input) {
        var mob = (Mob)spawn(level, input.get("mob").getAsString(), center, new int[]{0, 0, 0});

        var attackerInput = input.getAsJsonObject("attacker");
        var attacker = (LivingEntity)spawn(level, attackerInput.get("mob").getAsString(), center,
            offset(attackerInput.getAsJsonArray("offset")));

        var prior = (LivingEntity)spawn(level, "pig", center, new int[]{0, 0, -8});

        var allies = new ArrayList<Mob>();
        for (var element : input.getAsJsonArray("allies")) {
            var ally = element.getAsJsonObject();
            var allyOffset = offset(ally.getAsJsonArray("offset"));
            var spawned = (Mob)spawn(level, ally.get("mob").getAsString(), center, allyOffset);

            if (bool(ally, "hasTarget")) {
                spawned.setTarget(prior);
            }

            allies.add(spawned);
        }

        if (bool(input, "hiddenAttacker")) {
            for (int y = 0; y <= 2; y++) {
                for (int z = -1; z <= 1; z++) {
                    level.setBlock(center.offset(2, y, z), Blocks.STONE.defaultBlockState(), Flags);
                }
            }
        }

        var observed = new JsonObject();
        // The goal tells a new hurt by its tick: a mob that never ticked would be hurt at tick 0, its goal's start.
        mob.tickCount = 100;
        mob.hurtServer(level, level.damageSources().mobAttack(attacker), 1);
        if (bool(input, "probeBeeAlerts")) {
            var before = new JsonArray();
            for (var ally : allies) {
                var allyGoal = hurtByGoal(ally);
                if (allyGoal.canUse()) {
                    allyGoal.start();
                }

                before.add(label(ally.getTarget(), attacker, prior, null));
            }

            observed.add("alliesBeforeStart", before);
        }

        var goal = hurtByGoal(mob);
        boolean canUse = goal.canUse();
        if (canUse) {
            goal.start();
        }

        observed.addProperty("canUse", canUse);
        observed.add("target", label(mob.getTarget(), attacker, prior, null));
        var targets = new JsonArray();
        for (var ally : allies) {
            targets.add(label(ally.getTarget(), attacker, prior, null));
        }

        observed.add("allies", targets);
        if (bool(input, "probeBeeAlerts")) {
            var states = new JsonArray();
            for (var ally : allies) {
                ((Bee)ally).updatePersistentAnger(level, false);
                var row = new JsonObject();
                row.add("target", label(ally.getTarget(), attacker, prior, null));
                row.addProperty("angry", ((Bee)ally).isAngry());
                states.add(row);
            }

            observed.add("allyStates", states);
        }

        input.add("observed", observed);

        discardAll(level, center);
    }

    private static HurtByTargetGoal hurtByGoal(Mob mob) {
        try {
            var field = Mob.class.getDeclaredField("targetSelector");
            field.setAccessible(true);
            var selector = (net.minecraft.world.entity.ai.goal.GoalSelector)field.get(mob);
            for (WrappedGoal wrapped : selector.getAvailableGoals()) {
                Goal goal = wrapped.getGoal();
                if (goal instanceof HurtByTargetGoal hurtBy) {
                    return hurtBy;
                }
            }

            throw new IllegalStateException(mob.getType() + " has no HurtByTargetGoal");
        } catch (ReflectiveOperationException error) {
            throw new RuntimeException(error);
        }
    }

    // BeehiveBlock.useItemOn with shears on a full hive: the bees around it, and those it releases, target the player;
    // each then runs NeutralMob.updatePersistentAnger, as its next AI step does.
    private static void captureHive(ServerLevel level, BlockPos center, JsonObject input) {
        var state = Blocks.BEEHIVE.defaultBlockState()
            .setValue(BeehiveBlock.FACING, Direction.SOUTH)
            .setValue(BeehiveBlock.HONEY_LEVEL, 5);
        level.setBlock(center, state, Flags);
        var hive = (BeehiveBlockEntity)level.getBlockEntity(center);
        for (int i = 0; i < input.get("occupants").getAsInt(); i++) {
            var occupant = EntityTypes.BEE.create(level, EntitySpawnReason.COMMAND);
            occupant.snapTo(center.getX() + 0.5, center.getY(), center.getZ() + 0.5, 0, 0);
            hive.addOccupant(occupant);
        }

        var prior = (LivingEntity)spawn(level, "pig", center, new int[]{0, 0, -8});
        var bees = new ArrayList<Bee>();
        for (var element : input.getAsJsonArray("bees")) {
            var bee = element.getAsJsonObject();
            var spawned = (Bee)spawn(level, "bee", center, offset(bee.getAsJsonArray("offset")));
            if (bool(bee, "hasTarget")) {
                // Already angry at its target, as its AI step makes a bee with a target.
                spawned.setTarget(prior);
                spawned.updatePersistentAnger(level, false);
            }

            bees.add(spawned);
        }

        var player = player(level, center, offset(input.getAsJsonArray("player")));
        var shears = new ItemStack(Items.SHEARS);
        player.setItemInHand(InteractionHand.MAIN_HAND, shears);

        var hit = new BlockHitResult(Vec3.atCenterOf(center), Direction.SOUTH, center, false);
        state.useItemOn(shears, level, player, InteractionHand.MAIN_HAND, hit);

        var released = new ArrayList<Bee>();
        for (var bee : level.getEntitiesOfClass(Bee.class, new net.minecraft.world.phys.AABB(center).inflate(4))) {
            if (!bees.contains(bee)) {
                released.add(bee);
            }
        }

        var observed = new JsonObject();
        observed.add("bees", beeStates(level, bees, player, prior));
        observed.add("released", beeStates(level, released, player, prior));
        input.add("observed", observed);

        level.removePlayerImmediately(player, Entity.RemovalReason.DISCARDED);
        discardAll(level, center);
    }

    private static JsonArray beeStates(ServerLevel level, List<Bee> bees, ServerPlayer player, LivingEntity prior) {
        var states = new JsonArray();
        for (var bee : bees) {
            var target = label(bee.getTarget(), null, prior, player);
            bee.updatePersistentAnger(level, false);
            var row = new JsonObject();
            row.add("target", target);
            row.addProperty("angry", bee.isAngry());
            states.add(row);
        }

        return states;
    }

    // PhantomSpawner.tick's spawn: create, position, finalize and add, with no target. The phantom's own target goal
    // then picks one on later selector updates.
    private static void capturePhantom(ServerLevel level, BlockPos center, JsonObject input) {
        var player = player(level, center, offset(input.getAsJsonArray("player")));
        player.setInvisible(bool(input, "invisible"));
        if (bool(input, "helmet")) {
            player.setItemSlot(EquipmentSlot.HEAD, new ItemStack(Items.LEATHER_HELMET));
        }

        var spawn = offset(input.getAsJsonArray("spawn"));
        var position = center.offset(spawn[0], spawn[1], spawn[2]);
        var phantom = EntityTypes.PHANTOM.create(level, EntitySpawnReason.NATURAL);
        phantom.snapTo(position, 0, 0);
        phantom.finalizeSpawn(level, level.getCurrentDifficultyAt(position), EntitySpawnReason.NATURAL, null);
        level.addFreshEntityWithPassengers(phantom);

        var observed = new JsonObject();
        observed.add("afterInsertion", label(phantom.getTarget(), null, null, player));
        var goal = phantomTargetGoal(phantom);
        observed.addProperty("controls", goal.getFlags().isEmpty() ? "none" : goal.getFlags().toString());
        int selectedAt = -1;
        for (int update = 1; update <= input.get("updates").getAsInt() && selectedAt < 0; update++) {
            if (goal.canUse()) {
                goal.start();
                selectedAt = update;
            }
        }

        observed.addProperty("selectedAtUpdate", selectedAt);
        observed.add("selected", label(phantom.getTarget(), null, null, player));
        input.add("observed", observed);

        level.removePlayerImmediately(player, Entity.RemovalReason.DISCARDED);
        discardAll(level, center);
    }

    private static Goal phantomTargetGoal(Phantom phantom) {
        try {
            var field = Mob.class.getDeclaredField("targetSelector");
            field.setAccessible(true);
            var selector = (net.minecraft.world.entity.ai.goal.GoalSelector)field.get(phantom);
            for (WrappedGoal wrapped : selector.getAvailableGoals()) {
                return wrapped.getGoal();
            }

            throw new IllegalStateException("The phantom has no target goal");
        } catch (ReflectiveOperationException error) {
            throw new RuntimeException(error);
        }
    }

    // A target as the replay names it: the case's attacker, player or prior target, or null.
    private static com.google.gson.JsonElement label(
        LivingEntity target, Entity attacker, Entity prior, Entity player) {
        if (target == null) {
            return JsonNull.INSTANCE;
        }

        if (target == attacker) {
            return new com.google.gson.JsonPrimitive("attacker");
        }

        if (target == prior) {
            return new com.google.gson.JsonPrimitive("prior");
        }

        if (target == player) {
            return new com.google.gson.JsonPrimitive("player");
        }

        return new com.google.gson.JsonPrimitive("other");
    }

    private static Entity spawn(ServerLevel level, String type, BlockPos center, int[] offset) {
        var entityType = BuiltInRegistries.ENTITY_TYPE.getValue(Identifier.parse("minecraft:" + type));
        var entity = entityType.create(level, EntitySpawnReason.COMMAND);
        entity.snapTo(center.getX() + offset[0] + 0.5, center.getY() + offset[1], center.getZ() + offset[2] + 0.5,
            0, 0);
        if (entity instanceof Mob mob) {
            mob.setPersistenceRequired();
        }

        if (!level.addFreshEntity(entity)) {
            throw new IllegalStateException("Could not add " + type);
        }

        return entity;
    }

    private static ServerPlayer player(ServerLevel level, BlockPos center, int[] offset) {
        var profile = new com.mojang.authlib.GameProfile(UUID.randomUUID(), "target-capture");
        var player = new ServerPlayer(server, level, profile, ClientInformation.createDefault());
        player.snapTo(center.getX() + offset[0] + 0.5, center.getY() + offset[1], center.getZ() + offset[2] + 0.5,
            0, 0);
        player.setGameMode(net.minecraft.world.level.GameType.SURVIVAL);

        // A connection with no channel: the level sends the player its chunks, which a detached connection drops.
        var connection = new net.minecraft.network.Connection(net.minecraft.network.protocol.PacketFlow.SERVERBOUND);
        player.connection = new net.minecraft.server.network.ServerGamePacketListenerImpl(server, connection, player,
            net.minecraft.server.network.CommonListenerCookie.createInitial(profile, false));
        level.addNewPlayer(player);
        return player;
    }

    // A stone floor under the case's area, air above it, and no entities left from the last case.
    private static void prepare(ServerLevel level, BlockPos center) {
        discardAll(level, center);
        for (int x = -16; x <= 48; x++) {
            for (int z = -16; z <= 24; z++) {
                for (int y = -1; y <= 30; y++) {
                    var block = y == -1 ? Blocks.STONE : Blocks.AIR;
                    level.setBlock(center.offset(x, y, z), block.defaultBlockState(), Flags);
                }
            }
        }
    }

    private static void discardAll(ServerLevel level, BlockPos center) {
        var area = new net.minecraft.world.phys.AABB(center).inflate(64);
        for (var entity : level.getEntitiesOfClass(Entity.class, area, entity -> !(entity instanceof ServerPlayer))) {
            entity.discard();
        }
    }

    private static int[] offset(JsonArray values) {
        return new int[]{values.get(0).getAsInt(), values.get(1).getAsInt(), values.get(2).getAsInt()};
    }

    private static boolean bool(JsonObject input, String name) {
        return input.has(name) && input.get(name).getAsBoolean();
    }

    private static void writeFixture(Path fixture, String json) throws Exception {
        var destination = fixture.toAbsolutePath();
        var temporary = Files.createTempFile(destination.getParent(), destination.getFileName() + ".", ".tmp");
        try {
            Files.writeString(temporary, json);
            Files.move(temporary, destination, StandardCopyOption.ATOMIC_MOVE, StandardCopyOption.REPLACE_EXISTING);
        } finally {
            Files.deleteIfExists(temporary);
        }
    }

    private static void startServer() throws Exception {
        Files.writeString(Path.of("eula.txt"), "eula=true\n");
        Files.writeString(Path.of("server.properties"), String.join("\n",
            "level-type=minecraft\\:flat",
            "generator-settings={\"layers\"\\:[{\"block\"\\:\"minecraft\\:air\",\"height\"\\:1}],"
                + "\"biome\"\\:\"minecraft\\:plains\"}",
            "difficulty=normal", "generate-structures=false", "online-mode=false", "server-port=0",
            "max-tick-time=-1", "pause-when-empty-seconds=-1", "sync-chunk-writes=false", "view-distance=2",
            "simulation-distance=2", "spawn-monsters=false", "spawn-animals=false", ""));

        net.minecraft.server.Main.main(new String[]{"--nogui"});

        var hooksField = Class.forName("java.lang.ApplicationShutdownHooks").getDeclaredField("hooks");
        hooksField.setAccessible(true);
        @SuppressWarnings("unchecked")
        var hooks = (Map<Thread, Thread>)hooksField.get(null);

        for (var hook : new ArrayList<>(hooks.keySet())) {
            if (hook.getClass().getName().equals("net.minecraft.server.Main$1")) {
                var field = hook.getClass().getDeclaredField("val$dedicatedServer");
                field.setAccessible(true);
                server = (MinecraftServer)field.get(hook);
            }
        }

        if (server == null) {
            throw new IllegalStateException("Dedicated server not found");
        }

        while (!server.isReady()) {
            Thread.sleep(50);
        }
    }
}
