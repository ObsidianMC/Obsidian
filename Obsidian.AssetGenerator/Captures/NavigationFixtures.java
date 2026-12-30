import com.google.gson.GsonBuilder;
import com.google.gson.JsonArray;
import com.google.gson.JsonNull;
import com.google.gson.JsonObject;
import com.google.gson.JsonParser;
import java.nio.file.Files;
import java.nio.file.Path;
import java.nio.file.StandardCopyOption;
import java.security.MessageDigest;
import java.util.ArrayList;
import java.util.HexFormat;
import java.util.Map;
import java.util.Set;
import net.minecraft.commands.arguments.blocks.BlockStateParser;
import net.minecraft.core.BlockPos;
import net.minecraft.core.SectionPos;
import net.minecraft.core.registries.BuiltInRegistries;
import net.minecraft.core.registries.Registries;
import net.minecraft.resources.Identifier;
import net.minecraft.server.MinecraftServer;
import net.minecraft.server.level.ServerLevel;
import net.minecraft.world.entity.Entity;
import net.minecraft.world.entity.EntitySpawnReason;
import net.minecraft.world.entity.EntityTypes;
import net.minecraft.world.entity.Mob;
import net.minecraft.world.entity.ai.attributes.Attributes;
import net.minecraft.world.entity.ai.navigation.PathNavigation;
import net.minecraft.world.level.PathNavigationRegion;
import net.minecraft.world.level.block.Blocks;
import net.minecraft.world.level.block.state.BlockState;
import net.minecraft.world.level.pathfinder.Node;
import net.minecraft.world.level.pathfinder.PathFinder;
import net.minecraft.world.level.pathfinder.PathType;
import net.minecraft.world.level.pathfinder.WalkNodeEvaluator;

/** Records native path searches on fixed terrain, without ticking a mob or drawing AI randomness. */
public final class NavigationFixtures {
    private static MinecraftServer server;

    public static void main(String[] args) throws Exception {
        var file = Path.of(args[0]);
        var root = JsonParser.parseString(Files.readString(file)).getAsJsonObject();
        try {
            startServer();
            server.submit(() -> {
                for (var entry : root.getAsJsonArray("cases")) {
                    capture(server.overworld(), entry.getAsJsonObject());
                }

                captureUpdates(server.overworld(), root);
                captureStops(server.overworld(), root);
                for (var entry : root.getAsJsonArray("navigation")) {
                    captureNavigation(server.overworld(), entry.getAsJsonObject());
                }

                captureStuck(server.overworld(), root.getAsJsonObject("stuck"));

                for (var entry : root.getAsJsonArray("mounts")) {
                    captureMount(server.overworld(), entry.getAsJsonObject());
                }
            }).join();

            root.addProperty("version", net.minecraft.SharedConstants.getCurrentVersion().id());
            var jar = Path.of(EntityTypes.class.getProtectionDomain().getCodeSource().getLocation().toURI());
            var hash = MessageDigest.getInstance("SHA-256").digest(Files.readAllBytes(jar));
            root.addProperty("serverSha256", HexFormat.of().formatHex(hash));

            var temporary = Files.createTempFile(file.toAbsolutePath().getParent(), "navigation-", ".json");
            try {
                Files.writeString(temporary,
                    new GsonBuilder().setPrettyPrinting().serializeNulls().create().toJson(root) + "\n");
                Files.move(temporary, file, StandardCopyOption.ATOMIC_MOVE, StandardCopyOption.REPLACE_EXISTING);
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

    private static void capture(ServerLevel level, JsonObject input) {
        System.out.println("Capturing navigation " + input.get("name").getAsString());
        prepareTerrain(level, input);
        var mob = createMob(level, input);

        float range = input.get("followRange").getAsFloat();
        float length = Math.max(range, input.get("requiredLength").getAsFloat());
        mob.getAttribute(Attributes.FOLLOW_RANGE).setBaseValue(range);

        var evaluator = new WalkNodeEvaluator();
        evaluator.setCanOpenDoors(flag(input, "canOpenDoors"));
        evaluator.setCanFloat(flag(input, "canFloat"));
        var finder = new PathFinder(evaluator, (int)Math.floor(length * 16));
        finder.setCaptureDebug(() -> true);

        var region = new PathNavigationRegion(level, new BlockPos(-32, 32, -32), new BlockPos(96, 96, 32));
        var path = finder.findPath(region, mob, Set.of(position(input.getAsJsonArray("target"))), length,
            input.get("reach").getAsInt(), input.get("multiplier").getAsFloat());

        var nodes = new JsonArray();
        for (int i = 0; i < path.getNodeCount(); i++) {
            Node node = path.getNode(i);
            var row = new JsonArray();
            row.add(node.x);
            row.add(node.y);
            row.add(node.z);
            nodes.add(row);
        }

        input.add("nodes", nodes);
        input.addProperty("reached", path.canReach());
        input.addProperty("visited", path.debugData().closedSet().size() + (path.canReach() ? 1 : 0));
    }

    // Restores the base terrain, then applies a case's ordered fills and single-block states without neighbour
    // or shape updates, invalidating vanilla's path-type cache for each changed cell.
    private static void prepareTerrain(ServerLevel level, JsonObject input) {
        resetTerrain(level);
        for (var entry : input.getAsJsonArray("fills")) {
            var fill = entry.getAsJsonObject();
            var state = state(level, fill.get("block").getAsString());
            for (var pos : BlockPos.betweenClosed(position(fill.getAsJsonArray("min")),
                position(fill.getAsJsonArray("max")))) {
                level.setBlock(pos, state, 818);
                level.getPathTypeCache().invalidate(pos);
            }
        }

        if (input.has("blocks")) {
            for (var entry : input.getAsJsonArray("blocks")) {
                var block = entry.getAsJsonObject();
                var pos = position(block.getAsJsonArray("pos"));
                level.setBlock(pos, state(level, block.get("state").getAsString()), 818);
                level.getPathTypeCache().invalidate(pos);
            }
        }
    }

    private static void resetTerrain(ServerLevel level) {
        for (var pos : BlockPos.betweenClosed(new BlockPos(-24, 63, -24), new BlockPos(80, 71, 24))) {
            level.setBlock(pos, pos.getY() == 64 ? Blocks.STONE.defaultBlockState()
                : Blocks.AIR.defaultBlockState(), 818);
            level.getPathTypeCache().invalidate(pos);
        }
    }

    // A block name without a namespace is a vanilla block; properties follow in brackets, as in commands.
    private static BlockState state(ServerLevel level, String text) {
        var name = text.contains(":") ? text : "minecraft:" + text;
        try {
            return BlockStateParser.parseForBlock(level.holderLookup(Registries.BLOCK), name, false).blockState();
        } catch (Exception error) {
            throw new IllegalArgumentException(text, error);
        }
    }

    // The case's mob (an adult zombie unless named), placed at its start and grounded unless airborne. A mob in
    // water has its fluid contact computed, as its first tick would.
    private static Mob createMob(ServerLevel level, JsonObject input) {
        var id = input.has("mob") ? input.get("mob").getAsString() : "zombie";
        var type = BuiltInRegistries.ENTITY_TYPE.getValue(Identifier.parse("minecraft:" + id));
        var mob = (Mob)type.create(level, EntitySpawnReason.COMMAND);

        var start = input.getAsJsonArray("start");
        mob.setPos(start.get(0).getAsDouble(), start.get(1).getAsDouble(), start.get(2).getAsDouble());
        mob.setOnGround(!flag(input, "airborne"));

        if (flag(input, "inWater")) {
            try {
                var first = Entity.class.getDeclaredField("firstTick");
                first.setAccessible(true);
                first.set(mob, false);

                var update = Entity.class.getDeclaredMethod("updateFluidInteraction");
                update.setAccessible(true);
                update.invoke(mob);
            } catch (Exception error) {
                throw new RuntimeException(error);
            }

            if (!mob.isInWater()) {
                throw new IllegalStateException(input.get("name").getAsString() + " is not in water.");
            }
        }

        return mob;
    }

    private static boolean flag(JsonObject input, String name) {
        return input.has(name) && input.get(name).getAsBoolean();
    }

    private static BlockPos position(JsonArray row) {
        return new BlockPos(row.get(0).getAsInt(), row.get(1).getAsInt(), row.get(2).getAsInt());
    }

    private static void captureUpdates(ServerLevel level, JsonObject root) {
        resetTerrain(level);

        var mob = EntityTypes.ZOMBIE.create(level, EntitySpawnReason.COMMAND);
        mob.setPos(0.5, 65, 0.5);
        mob.setOnGround(true);
        mob.setNoAi(true);
        mob.getAttribute(Attributes.FOLLOW_RANGE).setBaseValue(16);
        mob.getNavigation().updatePathfinderMaxVisitedNodes();
        level.addFreshEntity(mob);

        var target = EntityTypes.ZOMBIE.create(level, EntitySpawnReason.COMMAND);
        target.setPos(9.5, 65, 0.5);

        var navigation = mob.getNavigation();
        navigation.moveTo(target, 0, 1);
        var observations = new JsonArray();
        observe(navigation, observations, "initial");

        target.setPos(12.5, 65, 0.5);
        navigation.tick();
        observe(navigation, observations, "target_moved");

        var data = (net.minecraft.world.level.storage.ServerLevelData)level.getLevelData();
        var changed = new BlockPos(4, 65, 0);
        data.setGameTime(100);
        for (int y = 65; y <= 67; y++) {
            level.setBlock(new BlockPos(4, y, 0), Blocks.STONE.defaultBlockState(), 560);
            level.getPathTypeCache().invalidate(new BlockPos(4, y, 0));
        }

        level.sendBlockUpdated(changed, Blocks.AIR.defaultBlockState(), Blocks.STONE.defaultBlockState(), 3);
        observe(navigation, observations, "blocked_100");
        data.setGameTime(110);
        for (int y = 65; y <= 67; y++) {
            level.setBlock(new BlockPos(4, y, 0), Blocks.AIR.defaultBlockState(), 560);
            level.getPathTypeCache().invalidate(new BlockPos(4, y, 0));
        }

        level.sendBlockUpdated(changed, Blocks.STONE.defaultBlockState(), Blocks.AIR.defaultBlockState(), 3);
        observe(navigation, observations, "removed_110");

        data.setGameTime(120);
        navigation.tick();
        observe(navigation, observations, "deferred_120");

        data.setGameTime(121);
        navigation.tick();
        observe(navigation, observations, "recomputed_121");

        data.setGameTime(150);
        var floor = new BlockPos(4, 64, 0);
        level.setBlock(floor, Blocks.DIRT.defaultBlockState(), 560);
        level.sendBlockUpdated(floor, Blocks.STONE.defaultBlockState(), Blocks.DIRT.defaultBlockState(), 3);
        observe(navigation, observations, "same_shape_150");

        data.setGameTime(160);
        var distant = new BlockPos(40, 65, 0);
        level.setBlock(distant, Blocks.STONE.defaultBlockState(), 560);
        level.sendBlockUpdated(distant, Blocks.AIR.defaultBlockState(), Blocks.STONE.defaultBlockState(), 3);
        observe(navigation, observations, "distant_160");

        mob.setPos(2.1, 65, 0.5);
        navigation.tick();
        observe(navigation, observations, "overshot_corner");

        root.add("updates", observations);
        mob.discard();
    }

    private static void observe(PathNavigation navigation, JsonArray observations, String name) {
        var row = new JsonObject();
        row.addProperty("name", name);
        record(navigation, row);
        observations.add(row);
    }

    // The navigation's path, progress, completion and stored target (null before any search has succeeded).
    private static void record(PathNavigation navigation, JsonObject row) {
        var path = navigation.getPath();
        var nodes = new JsonArray();
        for (int i = 0; path != null && i < path.getNodeCount(); i++) {
            var pos = path.getNodePos(i);
            var node = new JsonArray();
            node.add(pos.getX());
            node.add(pos.getY());
            node.add(pos.getZ());
            nodes.add(node);
        }

        row.add("nodes", path == null ? JsonNull.INSTANCE : nodes);
        if (path == null) {
            row.add("reached", JsonNull.INSTANCE);
            row.add("next", JsonNull.INSTANCE);
        } else {
            row.addProperty("reached", path.canReach());
            row.addProperty("next", path.getNextNodeIndex());
        }

        row.addProperty("done", navigation.isDone());
        var target = navigation.getTargetPos();
        if (target == null) {
            row.add("target", JsonNull.INSTANCE);
        } else {
            var stored = new JsonArray();
            stored.add(target.getX());
            stored.add(target.getY());
            stored.add(target.getZ());
            row.add("target", stored);
        }
    }

    private static void captureStops(ServerLevel level, JsonObject root) {
        resetTerrain(level);
        var mob = EntityTypes.ZOMBIE.create(level, EntitySpawnReason.COMMAND);
        mob.setPos(0.5, 65, 0.5);
        mob.setOnGround(true);
        mob.setNoAi(true);
        mob.getAttribute(Attributes.FOLLOW_RANGE).setBaseValue(16);
        mob.getNavigation().updatePathfinderMaxVisitedNodes();
        level.addFreshEntity(mob);
        var navigation = mob.getNavigation();
        navigation.moveTo(9.5, 65, 0.5, 0, 1);
        var data = (net.minecraft.world.level.storage.ServerLevelData)level.getLevelData();
        var observations = new JsonArray();

        data.setGameTime(100);
        barrier(level, true);
        observe(navigation, observations, "partial_100");
        data.setGameTime(110);
        barrier(level, false);
        observe(navigation, observations, "opened_110");
        var partial = navigation.getPath();
        for (int i = 0; i < partial.getNodeCount(); i++) {
            var node = partial.getNode(i);
            mob.setPos(node.x + 0.5, node.y, node.z + 0.5);
            data.setGameTime(111 + i);
            navigation.tick();
        }

        observe(navigation, observations, "partial_finished_114");
        data.setGameTime(120);
        navigation.tick();
        observe(navigation, observations, "finished_deferred_120");
        data.setGameTime(121);
        navigation.tick();
        observe(navigation, observations, "finished_recomputed_121");

        mob.setPos(0.5, 65, 0.5);
        data.setGameTime(200);
        navigation.moveTo(9.5, 65, 0.5, 0, 1);
        barrier(level, true);
        observe(navigation, observations, "partial_200");

        data.setGameTime(210);
        barrier(level, false);
        navigation.stop();
        observe(navigation, observations, "explicit_stop_210");

        data.setGameTime(220);
        navigation.tick();
        observe(navigation, observations, "stopped_deferred_220");

        data.setGameTime(221);
        navigation.tick();
        observe(navigation, observations, "stopped_recomputed_221");

        root.add("stops", observations);
        mob.discard();
    }

    private static void barrier(ServerLevel level, boolean closed) {
        var state = closed ? Blocks.STONE.defaultBlockState() : Blocks.AIR.defaultBlockState();
        var old = closed ? Blocks.AIR.defaultBlockState() : Blocks.STONE.defaultBlockState();
        for (var pos : BlockPos.betweenClosed(new BlockPos(4, 65, -24), new BlockPos(4, 67, 24))) {
            level.setBlock(pos, state, 560);
            level.getPathTypeCache().invalidate(pos);
        }

        level.sendBlockUpdated(new BlockPos(4, 65, 0), old, state, 3);
    }

    // A grounded mob added to the level with AI off, so only the probe moves or ticks it.
    private static Mob addNavigatingMob(ServerLevel level, JsonObject input) {
        var mob = createMob(level, input);
        mob.setNoAi(true);
        mob.getAttribute(Attributes.FOLLOW_RANGE).setBaseValue(16);
        mob.getNavigation().updatePathfinderMaxVisitedNodes();
        level.addFreshEntity(mob);
        return mob;
    }

    // One request through the mob's own navigation: GroundPathNavigation adjusts the target to the terrain
    // surface (or refuses an unloaded one) before the search.
    private static void captureNavigation(ServerLevel level, JsonObject input) {
        System.out.println("Capturing navigation request " + input.get("name").getAsString());
        prepareTerrain(level, input);
        var mob = addNavigatingMob(level, input);

        var navigation = mob.getNavigation();
        var reach = input.get("reach").getAsInt();

        Entity target = null;
        if (input.has("targetEntity")) {
            var at = input.getAsJsonArray("targetEntity");
            target = EntityTypes.ZOMBIE.create(level, EntitySpawnReason.COMMAND);
            target.setPos(at.get(0).getAsDouble(), at.get(1).getAsDouble(), at.get(2).getAsDouble());
            navigation.moveTo(target, reach, 1);
        } else {

            var at = input.getAsJsonArray("request");
            var x = at.get(0).getAsDouble();
            var z = at.get(2).getAsDouble();
            var loaded = level.getChunkSource().getChunkNow(SectionPos.blockToSectionCoord(x),
                SectionPos.blockToSectionCoord(z)) != null;
            if (loaded == flag(input, "unloaded")) {
                throw new IllegalStateException(input.get("name").getAsString() + " has the wrong chunk state.");
            }

            navigation.moveTo(x, at.get(1).getAsDouble(), z, reach, 1);
        }

        record(navigation, input);
        mob.discard();
    }

    // Stuck detection: the displacement check counts navigation ticks, the node timeout counts game time, and both
    // read the mob's current control speed. The probe sets that speed and game time directly between ticks.
    private static void captureStuck(ServerLevel level, JsonObject input) {
        System.out.println("Capturing navigation stuck detection");
        prepareTerrain(level, input);
        var mob = addNavigatingMob(level, input);
        var navigation = mob.getNavigation();
        var data = (net.minecraft.world.level.storage.ServerLevelData)level.getLevelData();
        for (var entry : input.getAsJsonArray("steps")) {
            var step = entry.getAsJsonObject();
            if (step.has("time")) {
                data.setGameTime(step.get("time").getAsLong());
            }

            if (step.has("position")) {
                var at = step.getAsJsonArray("position");
                mob.setPos(at.get(0).getAsDouble(), at.get(1).getAsDouble(), at.get(2).getAsDouble());
            }

            if (step.has("speed")) {
                mob.setSpeed(step.get("speed").getAsFloat());
            }

            if (step.has("moveTo")) {
                var at = step.getAsJsonArray("moveTo");
                navigation.moveTo(at.get(0).getAsDouble(), at.get(1).getAsDouble(), at.get(2).getAsDouble(), 1, 1);
            }

            var ticks = step.has("ticks") ? step.get("ticks").getAsInt() : 0;
            for (int i = 0; i < ticks; i++) {
                navigation.tick();
            }

            record(navigation, step);
        }

        mob.discard();
    }

    // The malus a passenger reads for every path type while riding: a controlled vehicle that opts in (a strider)
    // passes its own on; any other vehicle, or one the passenger doesn't control, leaves the passenger's own.
    private static void captureMount(ServerLevel level, JsonObject input) {
        System.out.println("Capturing navigation mount " + input.get("name").getAsString());

        var vehicle = (Mob)entityType(input.get("vehicle").getAsString()).create(level, EntitySpawnReason.COMMAND);
        vehicle.setPos(0.5, 65, 0.5);
        vehicle.setNoAi(flag(input, "vehicleNoAi"));
        level.addFreshEntity(vehicle);

        var passenger = (Mob)entityType(input.get("passenger").getAsString()).create(level, EntitySpawnReason.COMMAND);
        passenger.setPos(0.5, 66, 0.5);
        passenger.setNoAi(true);
        level.addFreshEntity(passenger);

        if (!passenger.startRiding(vehicle, true, false)) {
            throw new IllegalStateException(input.get("name").getAsString() + " could not mount.");
        }

        input.addProperty("controlled", passenger.getControlledVehicle() != null);
        var malus = new JsonObject();
        for (var type : PathType.values()) {
            malus.addProperty(type.name(), passenger.getPathfindingMalus(type));
        }

        input.add("malus", malus);
        passenger.stopRiding();
        passenger.discard();
        vehicle.discard();
    }

    private static net.minecraft.world.entity.EntityType<?> entityType(String id) {
        return BuiltInRegistries.ENTITY_TYPE.getValue(Identifier.parse("minecraft:" + id));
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

        var field = Class.forName("java.lang.ApplicationShutdownHooks").getDeclaredField("hooks");
        field.setAccessible(true);
        @SuppressWarnings("unchecked")
        var hooks = (Map<Thread, Thread>)field.get(null);

        for (var hook : new ArrayList<>(hooks.keySet())) {
            if (hook.getClass().getName().equals("net.minecraft.server.Main$1")) {
                var reference = hook.getClass().getDeclaredField("val$dedicatedServer");
                reference.setAccessible(true);
                server = (MinecraftServer)reference.get(hook);
            }
        }

        if (server == null) {
            throw new IllegalStateException("The dedicated server did not start.");
        }

        while (!server.isReady()) {
            Thread.sleep(50);
        }
    }
}
