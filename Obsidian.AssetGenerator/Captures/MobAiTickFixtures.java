import com.google.gson.GsonBuilder;
import com.google.gson.JsonArray;
import com.google.gson.JsonNull;
import com.google.gson.JsonObject;
import com.google.gson.JsonParser;
import java.nio.file.Files;
import java.nio.file.Path;
import java.nio.file.StandardCopyOption;
import java.util.ArrayList;
import java.util.Map;
import java.util.UUID;
import java.util.concurrent.atomic.AtomicLong;
import net.minecraft.core.BlockPos;
import net.minecraft.core.registries.BuiltInRegistries;
import net.minecraft.resources.Identifier;
import net.minecraft.server.MinecraftServer;
import net.minecraft.server.level.ServerLevel;
import net.minecraft.server.level.ServerPlayer;
import net.minecraft.world.entity.Entity;
import net.minecraft.world.entity.EntitySpawnReason;
import net.minecraft.world.entity.EquipmentSlot;
import net.minecraft.world.entity.Mob;
import net.minecraft.world.entity.ai.goal.GoalSelector;
import net.minecraft.world.entity.animal.equine.AbstractHorse;
import net.minecraft.world.entity.animal.happyghast.HappyGhast;
import net.minecraft.world.item.ItemStack;
import net.minecraft.world.item.Items;
import net.minecraft.world.level.block.Blocks;
import net.minecraft.world.level.levelgen.LegacyRandomSource;
import net.minecraft.world.phys.Vec3;

/** Native entity ticks in a fixed block view. No replacement goal, control, navigation or travel code. */
public final class MobAiTickFixtures {
    private static MinecraftServer server;

    public static void main(String[] args) throws Exception {
        var fixture = Path.of(args[0]);
        var root = JsonParser.parseString(Files.readString(fixture)).getAsJsonObject();
        try {
            if (args.length > 2 && !args[2].isBlank()) {
                throw new IllegalArgumentException("Whole tick captures must refresh all scenarios");
            }
            startServer();
            server.submit(() -> {
                var level = server.overworld();
                for (int x = -2; x <= 2; x++) {
                    for (int z = -2; z <= 2; z++) {
                        level.getChunk(x, z);
                    }
                }
                server.getCommands().performPrefixedCommand(server.createCommandSourceStack(), "time set midnight");
                level.updateSkyBrightness();
                for (var entry : root.getAsJsonArray("scenarios")) {
                    capture(level, root, entry.getAsJsonObject());
                }
            }).join();
            root.addProperty("version", server.getServerVersion());
            root.addProperty("jarSha256", args[1]);
            var temporary = Files.createTempFile(fixture.toAbsolutePath().getParent(), "mob-ai-ticks-", ".tmp");
            try {
                var json = new GsonBuilder().setPrettyPrinting().serializeNulls().create().toJson(root);
                Files.writeString(temporary, json + "\n");
                Files.move(temporary, fixture, StandardCopyOption.ATOMIC_MOVE, StandardCopyOption.REPLACE_EXISTING);
            } finally {
                Files.deleteIfExists(temporary);
            }
            System.out.flush();
            Runtime.getRuntime().halt(0);
        } catch (Throwable error) {
            error.printStackTrace();
            Runtime.getRuntime().halt(1);
        }
    }

    private static void capture(ServerLevel level, JsonObject root, JsonObject input) {
        System.out.println("Capturing ticks: " + input.get("name").getAsString());
        for (var pos : BlockPos.betweenClosed(new BlockPos(-24, 60, -24), new BlockPos(24, 90, 24))) {
            level.setBlock(pos, pos.getY() <= 63 ? Blocks.GRASS_BLOCK.defaultBlockState()
                : Blocks.AIR.defaultBlockState(), 818);
            level.getPathTypeCache().invalidate(pos);
        }
        var type = BuiltInRegistries.ENTITY_TYPE.getValue(
            Identifier.parse("minecraft:" + input.get("mob").getAsString()));
        var mob = (Mob)type.create(level, EntitySpawnReason.COMMAND);
        mob.setId(root.get("entityId").getAsInt());
        mob.setPos(0.5, 64, 0.5);
        mob.setYRot(0);
        mob.setXRot(0);
        mob.setYHeadRot(0);
        mob.yBodyRot = 0;
        mob.setOnGround(true);
        mob.setPersistenceRequired();
        if (mob instanceof AbstractHorse horse) {
            horse.setTamed(true);
        }
        if (input.get("mob").getAsString().equals("skeleton")) {
            mob.setItemSlot(EquipmentSlot.MAINHAND, new ItemStack(Items.BOW));
        }
        if (mob instanceof HappyGhast) {
            mob.setPos(0.5, 70, 0.5);
        }

        var profile = new com.mojang.authlib.GameProfile(new UUID(0, 1), "tick-player");
        var player = new ServerPlayer(server, level, profile,
            net.minecraft.server.level.ClientInformation.createDefault());
        var connection = new net.minecraft.network.Connection(net.minecraft.network.protocol.PacketFlow.SERVERBOUND);
        var listener = new TickListener(connection, player, profile);
        player.connection = listener;
        set(player.connection, "clientLoadedTimeoutTimer", 0);
        player.setId(root.get("playerId").getAsInt());
        player.setPos(6.5, 64, 0.5);
        player.setYRot(0);
        player.setXRot(0);
        level.players().add(player);
        server.getPlayerList().getPlayers().add(player);
        // The level loop cannot interleave with this server-thread task. Only the selected mob is ticked.
        // Keeping it out of entity storage prevents unrelated ticking, pickups and collision pushes.
        var random = new TickRandom(input.get("seed").getAsLong());
        set(mob, "random", random);
        var soundRandom = new TickRandom(root.get("soundSeed").getAsLong());
        set(level, "soundSeedGenerator", soundRandom);
        mob.tickCount = 0;
        var observations = new JsonArray();
        for (int tick = 1; tick <= input.get("ticks").getAsInt(); tick++) {
            random.draws = new JsonArray();
            soundRandom.draws = new JsonArray();
            listener.sounds = new JsonArray();
            setTime(level, root.get("startGameTime").getAsLong() + tick);
            for (var entry : input.getAsJsonArray("actions")) {
                var action = entry.getAsJsonObject();
                if (action.get("tick").getAsInt() == tick) {
                    act(level, mob, player, action.get("kind").getAsString());
                }
            }
            // ServerLevel's entity loop: the despawn check, then tickNonPassenger's commonTick (the previous
            // position and rotation, invulnerability countdown and tick count) and the tick itself.
            mob.checkDespawn();
            mob.commonTick();
            mob.tick();
            for (var passenger : mob.getPassengers()) {
                mob.positionRider(passenger);
            }
            var row = observe(mob, player);
            row.addProperty("tick", tick);
            row.add("randomDraws", random.draws);
            row.addProperty("nextRandom", random.peek());
            row.add("soundRandomDraws", soundRandom.draws);
            row.add("sounds", listener.sounds);
            observations.add(row);
        }
        input.add("observations", observations);
        mob.ejectPassengers();
        level.players().remove(player);
        server.getPlayerList().getPlayers().remove(player);
        mob.discard();
        for (var arrow : level.getEntitiesOfClass(net.minecraft.world.entity.projectile.arrow.AbstractArrow.class,
            new net.minecraft.world.phys.AABB(-64, 0, -64, 64, 128, 64))) {
            arrow.discard();
        }
    }

    private static void act(ServerLevel level, Mob mob, ServerPlayer player, String kind) {
        switch (kind) {
            case "wheat" -> player.setItemSlot(EquipmentSlot.MAINHAND, new ItemStack(Items.WHEAT));
            case "empty_hand" -> player.setItemSlot(EquipmentSlot.MAINHAND, ItemStack.EMPTY);
            case "carrot_stick" -> player.setItemSlot(EquipmentSlot.MAINHAND, new ItemStack(Items.CARROT_ON_A_STICK));
            case "creative" -> player.setGameMode(net.minecraft.world.level.GameType.CREATIVE);
            case "survival" -> player.setGameMode(net.minecraft.world.level.GameType.SURVIVAL);
            case "hit" -> mob.hurtServer(level, mob.damageSources().playerAttack(player), 1);
            case "player_near" -> {
                mob.setPos(mob.getX(), 64, mob.getZ());
                mob.setNoGravity(false);
                mob.setOnGround(true);
                player.setPos(mob.getX() + 0.8, 64, mob.getZ());
            }
            case "player_far" -> player.setPos(16.5, 64, 0.5);
            // Lift the chaser off the platform: GroundPathNavigation cannot search while airborne.
            case "player_unreachable" -> {
                player.setPos(12.5, 64, 0.5);
                mob.setPos(mob.getX(), 67, mob.getZ());
                mob.setNoGravity(true);
                mob.setOnGround(false);
            }
            case "mount" -> player.startRiding(mob, true, false);
            case "dismount" -> {
                player.stopRiding();
                player.setPos(6.5, 64, 0.5);
            }
            case "saddle" -> mob.setItemSlot(EquipmentSlot.SADDLE, new ItemStack(Items.SADDLE));
            case "unsaddle" -> mob.setItemSlot(EquipmentSlot.SADDLE, ItemStack.EMPTY);
            case "no_ai" -> mob.setNoAi(true);
            case "ai" -> mob.setNoAi(false);
            case "stand_on_ghast" -> player.setPos(mob.getX(), mob.getBoundingBox().maxY, mob.getZ());
            case "leave_ghast" -> player.setPos(20.5, 64, 0.5);
            default -> throw new IllegalArgumentException("Unknown tick action " + kind);
        }
    }

    private static JsonObject observe(Mob mob, ServerPlayer player) {
        var row = new JsonObject();
        row.add("goals", goals((GoalSelector)get(mob, "goalSelector")));
        row.add("targetGoals", goals((GoalSelector)get(mob, "targetSelector")));
        row.add("target", mob.getTarget() == null ? JsonNull.INSTANCE
            : new com.google.gson.JsonPrimitive(mob.getTarget().getId()));
        var path = mob.getNavigation().getPath();
        var navigation = new JsonObject();
        var nodes = new JsonArray();
        if (path != null) {
            for (int index = 0; index < path.getNodeCount(); index++) {
                var node = path.getNodePos(index);
                nodes.add(vector(node.getX(), node.getY(), node.getZ()));
            }
        }
        navigation.add("nodes", path == null ? JsonNull.INSTANCE : nodes);
        navigation.add("next", path == null ? JsonNull.INSTANCE
            : new com.google.gson.JsonPrimitive(path.getNextNodeIndex()));
        navigation.add("reached", path == null ? JsonNull.INSTANCE
            : new com.google.gson.JsonPrimitive(path.canReach()));
        navigation.addProperty("done", mob.getNavigation().isDone());
        var destination = mob.getNavigation().getTargetPos();
        navigation.add("target", destination == null ? JsonNull.INSTANCE
            : vector(destination.getX(), destination.getY(), destination.getZ()));
        row.add("navigation", navigation);

        var move = mob.getMoveControl();
        var movement = new JsonObject();
        movement.addProperty("operation", get(move, "operation").toString());
        movement.add("wanted", move.hasWanted()
            ? vector(move.getWantedX(), move.getWantedY(), move.getWantedZ()) : JsonNull.INSTANCE);
        movement.addProperty("speed", move.getSpeedModifier());
        row.add("move", movement);
        var look = mob.getLookControl();
        var looking = new JsonObject();
        looking.add("wanted", look.isLookingAtTarget()
            ? vector(look.getWantedX(), look.getWantedY(), look.getWantedZ()) : JsonNull.INSTANCE);
        looking.addProperty("yawSpeed", (Number)get(look, "yMaxRotSpeed"));
        looking.addProperty("pitchSpeed", (Number)get(look, "xMaxRotAngle"));
        row.add("look", looking);
        row.addProperty("jumpRequested", (Boolean)get(mob.getJumpControl(), "jump"));
        row.addProperty("jumping", mob.isJumping());
        row.add("position", vector(mob.getX(), mob.getY(), mob.getZ()));
        Vec3 velocity = mob.getDeltaMovement();
        row.add("motion", vector(velocity.x, velocity.y, velocity.z));
        row.add("rotation", vector(mob.getYRot(), mob.getXRot(), mob.getYHeadRot()));
        row.addProperty("bodyYaw", mob.yBodyRot);
        row.addProperty("onGround", mob.onGround());
        row.addProperty("ai", !mob.isNoAi());
        row.add("controller", mob.getControllingPassenger() == null ? JsonNull.INSTANCE
            : new com.google.gson.JsonPrimitive(mob.getControllingPassenger().getId()));
        row.addProperty("passengers", mob.getPassengers().size());
        row.addProperty("ambientTime", (Number)get(mob, "ambientSoundTime"));
        row.addProperty("health", mob.getHealth());
        row.addProperty("playerHealth", player.getHealth());
        row.addProperty("arrows", mob.level().getEntitiesOfClass(
            net.minecraft.world.entity.projectile.arrow.AbstractArrow.class,
            new net.minecraft.world.phys.AABB(-64, 0, -64, 64, 128, 64)).size());
        var melee = ((GoalSelector)get(mob, "goalSelector")).getAvailableGoals().stream()
            .map(goal -> goal.getGoal())
            .filter(goal -> goal instanceof net.minecraft.world.entity.ai.goal.MeleeAttackGoal)
            .findFirst();
        row.add("meleePathDelay", melee.isPresent()
            ? new com.google.gson.JsonPrimitive((Number)get(melee.get(), "ticksUntilNextPathRecalculation"))
            : JsonNull.INSTANCE);
        row.add("stillTimeout", mob instanceof HappyGhast ?
            new com.google.gson.JsonPrimitive((Number)get(mob, "serverStillTimeout")) : JsonNull.INSTANCE);
        return row;
    }

    private static JsonArray goals(GoalSelector selector) {
        var result = new JsonArray();
        for (var goal : selector.getAvailableGoals()) {
            if (goal.isRunning()) {
                result.add(goal.getPriority() + ":" + goal.getGoal().getClass().getSimpleName());
            }
        }
        return result;
    }

    private static JsonArray vector(double x, double y, double z) {
        var result = new JsonArray();
        result.add(x);
        result.add(y);
        result.add(z);
        return result;
    }

    private static java.lang.reflect.Field field(Object target, String name) {
        for (Class<?> type = target.getClass(); type != null; type = type.getSuperclass()) {
            try {
                var field = type.getDeclaredField(name);
                field.setAccessible(true);
                return field;
            } catch (NoSuchFieldException ignored) {
                // Continue through native control/entity inheritance.
            }
        }
        throw new IllegalArgumentException(target.getClass() + "." + name);
    }

    private static Object get(Object target, String name) {
        try {
            return field(target, name).get(target);
        } catch (IllegalAccessException error) {
            throw new RuntimeException(error);
        }
    }

    private static void set(Object target, String name, Object value) {
        try {
            field(target, name).set(target, value);
        } catch (IllegalAccessException error) {
            throw new RuntimeException(error);
        }
    }

    private static void setTime(ServerLevel level, long time) {
        ((net.minecraft.world.level.storage.ServerLevelData)get(level, "serverLevelData")).setGameTime(time);
    }

    /** Records every underlying LCG draw, including rejection/gaussian/compound calls, without adding draws. */
    private static final class TickRandom extends LegacyRandomSource {
        JsonArray draws = new JsonArray();

        TickRandom(long seed) {
            super(seed);
        }

        @Override
        public int next(int bits) {
            int value = super.next(bits);
            var draw = new JsonArray();
            draw.add(bits);
            draw.add(value);
            draws.add(draw);
            return value;
        }

        int peek() {
            long state = ((AtomicLong)get(this, "seed")).get();
            return new java.util.Random(state ^ 0x5DEECE66DL).nextInt();
        }
    }

    /** Receives native sound packets without a socket or player tick. Other packets are outside the capture. */
    private static final class TickListener extends net.minecraft.server.network.ServerGamePacketListenerImpl {
        JsonArray sounds = new JsonArray();

        TickListener(net.minecraft.network.Connection connection, ServerPlayer player,
            com.mojang.authlib.GameProfile profile) {
            super(MobAiTickFixtures.server, connection, player,
                net.minecraft.server.network.CommonListenerCookie.createInitial(profile, false));
        }

        @Override
        public void send(net.minecraft.network.protocol.Packet<?> packet) {
            if (packet instanceof net.minecraft.network.protocol.game.ClientboundSoundPacket sound) {
                sound(sound.getSound().value(), sound.getVolume(), sound.getPitch(), sound.getSeed());
            } else if (packet instanceof net.minecraft.network.protocol.game.ClientboundSoundEntityPacket sound) {
                sound(sound.getSound().value(), sound.getVolume(), sound.getPitch(), sound.getSeed());
            }
        }

        private void sound(net.minecraft.sounds.SoundEvent sound, float volume, float pitch, long seed) {
            var row = new JsonObject();
            row.addProperty("id", sound.location().toString());
            row.addProperty("volume", volume);
            row.addProperty("pitch", pitch);
            row.addProperty("seed", seed);
            sounds.add(row);
        }
    }

    private static void startServer() throws Exception {
        Files.writeString(Path.of("eula.txt"), "eula=true\n");
        Files.writeString(Path.of("server.properties"), String.join("\n",
            "level-type=minecraft\\:flat",
            "generator-settings={\"layers\"\\:[{\"block\"\\:\"minecraft\\:air\",\"height\"\\:1}],"
                + "\"biome\"\\:\"minecraft\\:plains\"}",
            "generate-structures=false", "online-mode=false", "server-port=0", "max-tick-time=-1",
            "pause-when-empty-seconds=-1", "sync-chunk-writes=false", "view-distance=2", "simulation-distance=2", ""));
        net.minecraft.server.Main.main(new String[]{"--nogui"});
        var hooksField = Class.forName("java.lang.ApplicationShutdownHooks").getDeclaredField("hooks");
        hooksField.setAccessible(true);
        @SuppressWarnings("unchecked")
        var hooks = (Map<Thread, Thread>)hooksField.get(null);
        for (var hook : new ArrayList<>(hooks.keySet())) {
            if (hook.getClass().getName().equals("net.minecraft.server.Main$1")) {
                var reference = hook.getClass().getDeclaredField("val$dedicatedServer");
                reference.setAccessible(true);
                server = (MinecraftServer)reference.get(hook);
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
