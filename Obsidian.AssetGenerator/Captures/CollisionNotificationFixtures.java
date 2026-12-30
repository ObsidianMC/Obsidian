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
import net.minecraft.core.BlockPos;
import net.minecraft.server.MinecraftServer;
import net.minecraft.server.level.ServerLevel;
import net.minecraft.world.entity.EntitySpawnReason;
import net.minecraft.world.entity.EntityTypes;
import net.minecraft.world.entity.ai.attributes.Attributes;
import net.minecraft.world.level.block.Blocks;
import net.minecraft.world.level.ChunkPos;
import net.minecraft.world.level.entity.PersistentEntitySectionManager;
import net.minecraft.world.level.entity.Visibility;
import net.minecraft.world.level.block.entity.ShulkerBoxBlockEntity;

/** Records ordered block notifications and dynamic collision replacement on a pinned vanilla server. */
public final class CollisionNotificationFixtures {
    private static MinecraftServer server;

    public static void main(String[] args) throws Exception {
        var file = Path.of(args[0]);
        var root = JsonParser.parseString(Files.readString(file)).getAsJsonObject();

        root.add("inputs", JsonParser.parseString("""
            {"seed":0,"floorY":64,"terrainMin":[-16,63,-16],"terrainMax":[24,69,16],
             "start":[0.5,65,0.5],"target":[9.5,65,0.5],"changed":[4,65,0],
             "followRange":16,"reach":0,"updateTime":100,"tickCheckpoints":[120,121],
             "dynamicLidTicks":10,"storageFlags":560,"notificationFlags":3,"entityChunkVisibility":"TRACKED"}
            """));

        try {
            startServer();
            server.submit(() -> {
                for (var entry : root.getAsJsonArray("cases")) {
                    capture(server.overworld(), entry.getAsJsonObject());
                }
            }).join();

            root.addProperty("version", net.minecraft.SharedConstants.getCurrentVersion().id());
            var jar = Path.of(EntityTypes.class.getProtectionDomain().getCodeSource().getLocation().toURI());
            var hash = MessageDigest.getInstance("SHA-256").digest(Files.readAllBytes(jar));
            root.addProperty("serverSha256", HexFormat.of().formatHex(hash));

            var temporary = Files.createTempFile(file.toAbsolutePath().getParent(), "collision-notification-", ".json");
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
        String name = input.get("name").getAsString();
        System.out.println("Capturing collision notification " + name);
        for (var pos : BlockPos.betweenClosed(new BlockPos(-16, 63, -16), new BlockPos(24, 69, 16))) {
            level.setBlock(pos, pos.getY() == 64 ? Blocks.STONE.defaultBlockState()
                : Blocks.AIR.defaultBlockState(), 560);
            level.getPathTypeCache().invalidate(pos);
        }

        var changed = new BlockPos(4, 65, 0);
        var shulker = Blocks.SHULKER_BOX.defaultBlockState();
        if (!name.equals("ordered_block_clear")) {
            level.setBlock(changed, shulker, 560);
            var entity = (ShulkerBoxBlockEntity)level.getBlockEntity(changed);
            entity.triggerEvent(1, 1);
            for (int tick = 0; tick < 10; tick++) {
                ShulkerBoxBlockEntity.tick(level, changed, shulker, entity);
            }

            var box = shulker.getCollisionShape(level, changed).bounds();
            input.addProperty("priorMaxY", box.maxY);
        }

        var mob = EntityTypes.ZOMBIE.create(level, EntitySpawnReason.COMMAND);
        mob.setPos(0.5, 65, 0.5);
        mob.setOnGround(true);
        mob.setNoAi(true);
        mob.getAttribute(Attributes.FOLLOW_RANGE).setBaseValue(16);
        mob.getNavigation().updatePathfinderMaxVisitedNodes();
        makeChunkTracked(level);
        level.addFreshEntity(mob);
        if (level.getEntity(mob.getId()) != mob) {
            throw new IllegalStateException("The probe mob is not tracked; notifications would miss it.");
        }

        var navigation = mob.getNavigation();
        navigation.moveTo(9.5, 65, 0.5, 0, 1);

        var observations = new JsonArray();
        observe(navigation, observations, "initial");

        var data = (net.minecraft.world.level.storage.ServerLevelData)level.getLevelData();
        data.setGameTime(100);

        if (name.equals("ordered_block_clear")) {
            level.setBlock(changed, Blocks.STONE.defaultBlockState(), 560);
            level.sendBlockUpdated(changed, Blocks.AIR.defaultBlockState(), Blocks.STONE.defaultBlockState(), 3);
            observe(navigation, observations, "blocked_100");

            level.setBlock(changed, Blocks.AIR.defaultBlockState(), 560);
            level.sendBlockUpdated(changed, Blocks.STONE.defaultBlockState(), Blocks.AIR.defaultBlockState(), 3);
            observe(navigation, observations, "cleared_100");
        } else {
            var replacement = name.equals("dynamic_replace") ? Blocks.STONE : Blocks.AIR;
            level.setBlock(changed, replacement.defaultBlockState(), 560);
            level.sendBlockUpdated(changed, shulker, replacement.defaultBlockState(), 3);
            observe(navigation, observations, "changed_100");
            input.addProperty("oldShapeAfterRemovalMaxY", shulker.getCollisionShape(level, changed).bounds().maxY);
        }

        data.setGameTime(120);
        navigation.tick();
        observe(navigation, observations, "tick_120");
        data.setGameTime(121);
        navigation.tick();
        observe(navigation, observations, "tick_121");
        input.add("observations", observations);
        mob.discard();
    }

    private static void makeChunkTracked(ServerLevel level) {
        try {
            // This bounded probe does not wait for spawn tickets. Use the native tracking transition so the
            // added mob enters ServerLevel's navigation set regardless of the world's spawn position.
            var field = ServerLevel.class.getDeclaredField("entityManager");
            field.setAccessible(true);
            var manager = (PersistentEntitySectionManager<?>)field.get(level);
            manager.updateChunkStatus(new ChunkPos(0, 0), Visibility.TRACKED);
        } catch (ReflectiveOperationException error) {
            throw new IllegalStateException("Cannot prepare native entity tracking.", error);
        }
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

    private static void startServer() throws Exception {
        Files.writeString(Path.of("eula.txt"), "eula=true\n");
        Files.writeString(Path.of("server.properties"), String.join("\n",
            "level-type=minecraft\\:flat",
            "generator-settings={\"layers\"\\:[{\"block\"\\:\"minecraft\\:air\",\"height\"\\:1}],"
                + "\"biome\"\\:\"minecraft\\:plains\"}",
            "level-seed=0", "generate-structures=false", "online-mode=false", "server-port=0", "max-tick-time=-1",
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
