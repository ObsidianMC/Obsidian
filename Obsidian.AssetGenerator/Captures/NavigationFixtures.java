import com.google.gson.GsonBuilder;
import com.google.gson.JsonArray;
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
import net.minecraft.core.BlockPos;
import net.minecraft.server.MinecraftServer;
import net.minecraft.server.level.ServerLevel;
import net.minecraft.world.entity.EntitySpawnReason;
import net.minecraft.world.entity.EntityTypes;
import net.minecraft.world.entity.ai.attributes.Attributes;
import net.minecraft.world.level.PathNavigationRegion;
import net.minecraft.world.level.block.Blocks;
import net.minecraft.world.level.pathfinder.Node;
import net.minecraft.world.level.pathfinder.PathFinder;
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
        for (var pos : BlockPos.betweenClosed(new BlockPos(-24, 63, -24), new BlockPos(80, 71, 24))) {
            level.setBlock(pos, pos.getY() == 64 ? Blocks.STONE.defaultBlockState()
                : Blocks.AIR.defaultBlockState(), 818);
            level.getPathTypeCache().invalidate(pos);
        }
        for (var entry : input.getAsJsonArray("fills")) {
            var fill = entry.getAsJsonObject();
            var block = fill.get("block").getAsString().equals("water") ? Blocks.WATER : Blocks.STONE;
            for (var pos : BlockPos.betweenClosed(position(fill.getAsJsonArray("min")),
                position(fill.getAsJsonArray("max")))) {
                level.setBlock(pos, block.defaultBlockState(), 818);
                level.getPathTypeCache().invalidate(pos);
            }
        }
        var mob = EntityTypes.ZOMBIE.create(level, EntitySpawnReason.COMMAND);
        var start = input.getAsJsonArray("start");
        mob.setPos(start.get(0).getAsDouble(), start.get(1).getAsDouble(), start.get(2).getAsDouble());
        mob.setOnGround(true);
        float range = input.get("followRange").getAsFloat();
        float length = Math.max(range, input.get("requiredLength").getAsFloat());
        mob.getAttribute(Attributes.FOLLOW_RANGE).setBaseValue(range);
        var evaluator = new WalkNodeEvaluator();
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

    private static BlockPos position(JsonArray row) {
        return new BlockPos(row.get(0).getAsInt(), row.get(1).getAsInt(), row.get(2).getAsInt());
    }

    private static void captureUpdates(ServerLevel level, JsonObject root) {
        for (var pos : BlockPos.betweenClosed(new BlockPos(-24, 63, -24), new BlockPos(80, 71, 24))) {
            level.setBlock(pos, pos.getY() == 64 ? Blocks.STONE.defaultBlockState()
                : Blocks.AIR.defaultBlockState(), 818);
            level.getPathTypeCache().invalidate(pos);
        }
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

    private static void observe(net.minecraft.world.entity.ai.navigation.PathNavigation navigation,
        JsonArray observations, String name) {
        var row = new JsonObject();
        row.addProperty("name", name);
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
        row.add("nodes", path == null ? com.google.gson.JsonNull.INSTANCE : nodes);
        if (path == null) {
            row.add("reached", com.google.gson.JsonNull.INSTANCE);
            row.add("next", com.google.gson.JsonNull.INSTANCE);
        } else {
            row.addProperty("reached", path.canReach());
            row.addProperty("next", path.getNextNodeIndex());
        }
        row.addProperty("done", navigation.isDone());
        var target = navigation.getTargetPos();
        var stored = new JsonArray();
        stored.add(target.getX());
        stored.add(target.getY());
        stored.add(target.getZ());
        row.add("target", stored);
        observations.add(row);
    }

    private static void captureStops(ServerLevel level, JsonObject root) {
        for (var pos : BlockPos.betweenClosed(new BlockPos(-24, 63, -24), new BlockPos(80, 71, 24))) {
            level.setBlock(pos, pos.getY() == 64 ? Blocks.STONE.defaultBlockState()
                : Blocks.AIR.defaultBlockState(), 818);
            level.getPathTypeCache().invalidate(pos);
        }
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
