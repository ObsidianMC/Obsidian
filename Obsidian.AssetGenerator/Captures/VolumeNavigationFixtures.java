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
import java.util.HashSet;
import java.util.Map;
import java.util.Set;
import net.minecraft.commands.arguments.blocks.BlockStateParser;
import net.minecraft.core.BlockPos;
import net.minecraft.core.registries.BuiltInRegistries;
import net.minecraft.core.registries.Registries;
import net.minecraft.resources.Identifier;
import net.minecraft.server.MinecraftServer;
import net.minecraft.server.level.ServerLevel;
import net.minecraft.world.entity.AgeableMob;
import net.minecraft.world.entity.Entity;
import net.minecraft.world.entity.EntitySpawnReason;
import net.minecraft.world.entity.Mob;
import net.minecraft.world.entity.ai.attributes.Attributes;
import net.minecraft.world.entity.ai.navigation.AmphibiousPathNavigation;
import net.minecraft.world.entity.ai.navigation.FlyingPathNavigation;
import net.minecraft.world.entity.ai.navigation.GroundPathNavigation;
import net.minecraft.world.entity.ai.navigation.PathNavigation;
import net.minecraft.world.entity.ai.navigation.WaterBoundPathNavigation;
import net.minecraft.world.level.Level;
import net.minecraft.world.level.PathNavigationRegion;
import net.minecraft.world.level.block.Blocks;
import net.minecraft.world.level.block.state.BlockState;
import net.minecraft.world.level.pathfinder.FlyNodeEvaluator;
import net.minecraft.world.level.pathfinder.NodeEvaluator;
import net.minecraft.world.level.pathfinder.PathFinder;
import net.minecraft.world.level.pathfinder.PathType;

/**
 * Records flying, swimming and amphibious navigation on fixed terrain: each mob type's navigation setup, raw searches
 * through its own navigation's node evaluator, navigation requests followed tick by tick, and the speed the swimming
 * move controls store for stuck detection. No mob's AI runs; the probe ticks only what each case names.
 */
public final class VolumeNavigationFixtures {
    private static final BlockPos RESET_MIN = new BlockPos(-24, 60, -24);
    private static final BlockPos RESET_MAX = new BlockPos(48, 80, 24);
    private static MinecraftServer server;

    public static void main(String[] args) throws Exception {
        var file = Path.of(args[0]);
        var root = JsonParser.parseString(Files.readString(file)).getAsJsonObject();
        try {
            startServer();
            server.submit(() -> {
                var level = server.overworld();
                for (var entry : root.getAsJsonArray("setup")) {
                    captureSetup(level, entry.getAsJsonObject());
                }

                for (var entry : root.getAsJsonArray("searches")) {
                    captureSearch(level, entry.getAsJsonObject());
                }

                for (var entry : root.getAsJsonArray("requests")) {
                    captureRequest(level, entry.getAsJsonObject());
                }

                for (var entry : root.getAsJsonArray("controls")) {
                    captureControl(level, entry.getAsJsonObject());
                }
            }).join();

            root.addProperty("version", net.minecraft.SharedConstants.getCurrentVersion().id());
            var jar = Path.of(Mob.class.getProtectionDomain().getCodeSource().getLocation().toURI());
            var hash = MessageDigest.getInstance("SHA-256").digest(Files.readAllBytes(jar));
            root.addProperty("serverSha256", HexFormat.of().formatHex(hash));

            var temporary = Files.createTempFile(file.toAbsolutePath().getParent(), "volume-navigation-", ".json");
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

    // The navigation a mob type's createNavigation gives it, before any goal changes its flags (a baby happy ghast's
    // is the one its age gives it), and the malus its constructor sets.
    private static void captureSetup(ServerLevel level, JsonObject input) {
        System.out.println("Capturing navigation setup " + input.get("mob").getAsString());
        var mob = (Mob)entityType(input.get("mob").getAsString()).create(level, EntitySpawnReason.COMMAND);
        mob.setPos(0.5, 65, 0.5);
        if (flag(input, "baby")) {
            ((AgeableMob)mob).setBaby(true);
        }

        PathNavigation navigation;
        if (flag(input, "baby")) {
            navigation = mob.getNavigation();
        } else {
            try {
                var create = Mob.class.getDeclaredMethod("createNavigation", Level.class);
                create.setAccessible(true);
                navigation = (PathNavigation)create.invoke(mob, level);
            } catch (Exception error) {
                throw new RuntimeException(error);
            }
        }

        input.addProperty("kind", kind(navigation));
        var evaluator = navigation.getNodeEvaluator();
        input.addProperty("canFloat", evaluator.canFloat());
        input.addProperty("canOpenDoors", evaluator.canOpenDoors());
        try {
            var length = PathNavigation.class.getDeclaredField("requiredPathLength");
            length.setAccessible(true);
            input.addProperty("requiredPathLength", length.getFloat(navigation));
        } catch (Exception error) {
            throw new RuntimeException(error);
        }

        var malus = new JsonObject();
        for (var type : PathType.values()) {
            malus.addProperty(type.name(), mob.getPathfindingMalus(type));
        }

        input.add("malus", malus);
        mob.discard();
    }

    private static String kind(PathNavigation navigation) {
        if (navigation.getClass().getSimpleName().equals("FrogPathNavigation")) {
            return "Frog";
        }

        if (navigation instanceof AmphibiousPathNavigation) {
            return "Amphibious";
        }

        if (navigation instanceof WaterBoundPathNavigation) {
            return "WaterBound";
        }

        if (navigation instanceof FlyingPathNavigation) {
            return "Flying";
        }

        if (navigation instanceof GroundPathNavigation) {
            return "Ground";
        }

        throw new IllegalStateException(navigation.getClass().getName());
    }

    // One raw search with the mob's own navigation's evaluator, or a flying evaluator where the case asks for one,
    // after the case's flags (set through the navigation, as a plugin's rules would be) and malus.
    private static void captureSearch(ServerLevel level, JsonObject input) {
        System.out.println("Capturing volume search " + input.get("name").getAsString());
        prepareTerrain(level, input);
        var mob = createMob(level, input);

        float range = input.get("followRange").getAsFloat();
        float length = Math.max(range, input.get("requiredLength").getAsFloat());
        mob.getAttribute(Attributes.FOLLOW_RANGE).setBaseValue(range);

        var navigation = mob.getNavigation();
        NodeEvaluator evaluator = navigation.getNodeEvaluator();
        if (input.has("evaluator")) {
            if (!input.get("evaluator").getAsString().equals("fly")) {
                throw new IllegalArgumentException(input.get("evaluator").getAsString());
            }

            evaluator = new FlyNodeEvaluator();
            evaluator.setCanFloat(flag(input, "canFloat"));
            evaluator.setCanOpenDoors(flag(input, "canOpenDoors"));
        } else {
            if (input.has("canFloat")) {
                navigation.setCanFloat(flag(input, "canFloat"));
            }

            if (input.has("canOpenDoors")) {
                navigation.setCanOpenDoors(flag(input, "canOpenDoors"));
            }
        }

        applyMalus(mob, input);
        seed(mob, input);
        input.addProperty("effectiveCanFloat", evaluator.canFloat());
        input.addProperty("effectiveCanOpenDoors", evaluator.canOpenDoors());

        var finder = new PathFinder(evaluator, (int)Math.floor(length * 16));
        finder.setCaptureDebug(() -> true);

        var region = new PathNavigationRegion(level, new BlockPos(-32, 32, -32), new BlockPos(96, 96, 32));
        var path = finder.findPath(region, mob, Set.of(position(input.getAsJsonArray("target"))), length,
            input.get("reach").getAsInt(), 1);

        if (path == null) {
            input.add("nodes", JsonNull.INSTANCE);
        } else {
            var nodes = new JsonArray();
            var types = new JsonArray();

            for (int i = 0; i < path.getNodeCount(); i++) {
                var node = path.getNode(i);
                nodes.add(row(node.x, node.y, node.z));
                types.add(node.type.name());
            }

            input.add("nodes", nodes);
            input.add("types", types);
            input.addProperty("reached", path.canReach());
            input.addProperty("visited", path.debugData().closedSet().size() + (path.canReach() ? 1 : 0));
        }

        input.addProperty("waterMalusAfter", mob.getPathfindingMalus(PathType.WATER));
        mob.discard();
    }

    // A navigation request through the mob's own navigation, then each step's position and navigation ticks.
    private static void captureRequest(ServerLevel level, JsonObject input) {
        System.out.println("Capturing volume request " + input.get("name").getAsString());
        prepareTerrain(level, input);
        var mob = addNavigatingMob(level, input);
        var navigation = mob.getNavigation();
        applyFlags(navigation, input);
        seed(mob, input);

        var at = input.getAsJsonArray("request");
        navigation.moveTo(at.get(0).getAsDouble(), at.get(1).getAsDouble(), at.get(2).getAsDouble(),
            input.get("reach").getAsInt(), 1);
        record(mob, navigation, input);

        for (var entry : input.getAsJsonArray("steps")) {
            var step = entry.getAsJsonObject();
            if (step.has("position")) {
                var position = step.getAsJsonArray("position");
                mob.setPos(position.get(0).getAsDouble(), position.get(1).getAsDouble(),
                    position.get(2).getAsDouble());
                updateFluids(mob);
            }

            if (step.has("onGround")) {
                mob.setOnGround(step.get("onGround").getAsBoolean());
            }

            var ticks = step.has("ticks") ? step.get("ticks").getAsInt() : 0;
            for (int i = 0; i < ticks; i++) {
                navigation.tick();
            }

            record(mob, navigation, step);
        }

        mob.discard();
    }

    // Stuck timing for a mob whose move control runs: each tick runs navigation, then the move control, at the next
    // game time, as a mob's AI step does, without moving the mob. The checkpoints record the speed the control stored.
    private static void captureControl(ServerLevel level, JsonObject input) {
        System.out.println("Capturing volume control " + input.get("name").getAsString());
        prepareTerrain(level, input);
        var mob = addNavigatingMob(level, input);
        var navigation = mob.getNavigation();

        var data = (net.minecraft.world.level.storage.ServerLevelData)level.getLevelData();
        data.setGameTime(1000);
        var at = input.getAsJsonArray("request");
        navigation.moveTo(at.get(0).getAsDouble(), at.get(1).getAsDouble(), at.get(2).getAsDouble(),
            input.get("reach").getAsInt(), 1);

        var checkpoints = new HashSet<Integer>();
        for (var tick : input.getAsJsonArray("checkpoints")) {
            checkpoints.add(tick.getAsInt());
        }

        var observations = new JsonArray();
        for (int tick = 1; tick <= input.get("ticks").getAsInt(); tick++) {
            data.setGameTime(1000 + tick);
            navigation.tick();
            mob.getMoveControl().tick();
            if (checkpoints.contains(tick)) {
                var row = new JsonObject();
                row.addProperty("tick", tick);
                record(mob, navigation, row);
                row.addProperty("speed", mob.getSpeed());
                observations.add(row);
            }
        }

        input.add("observations", observations);
        mob.discard();
    }

    private static void applyFlags(PathNavigation navigation, JsonObject input) {
        if (input.has("canFloat")) {
            navigation.setCanFloat(flag(input, "canFloat"));
        }

        if (input.has("canOpenDoors")) {
            navigation.setCanOpenDoors(flag(input, "canOpenDoors"));
        }
    }

    // A small flier that can't start in its own cell draws its start from its random: seeded where the case gives a
    // seed, just before the search.
    private static void seed(Mob mob, JsonObject input) {
        if (input.has("seed")) {
            mob.getRandom().setSeed(input.get("seed").getAsLong());
        }
    }

    private static void applyMalus(Mob mob, JsonObject input) {
        if (!input.has("malus")) {
            return;
        }

        for (var entry : input.getAsJsonObject("malus").entrySet()) {
            mob.setPathfindingMalus(PathType.valueOf(entry.getKey()), entry.getValue().getAsFloat());
        }
    }

    // The navigation's path, progress, completion, stored target and the position it last sent the move control.
    private static void record(Mob mob, PathNavigation navigation, JsonObject row) {
        var path = navigation.getPath();
        if (path == null) {
            row.add("nodes", JsonNull.INSTANCE);
            row.add("reached", JsonNull.INSTANCE);
            row.add("next", JsonNull.INSTANCE);
        } else {
            var nodes = new JsonArray();
            for (int i = 0; i < path.getNodeCount(); i++) {
                var pos = path.getNodePos(i);
                nodes.add(row(pos.getX(), pos.getY(), pos.getZ()));
            }

            row.add("nodes", nodes);
            row.addProperty("reached", path.canReach());
            row.addProperty("next", path.getNextNodeIndex());
        }

        row.addProperty("done", navigation.isDone());
        var target = navigation.getTargetPos();
        row.add("target", target == null ? JsonNull.INSTANCE : row(target.getX(), target.getY(), target.getZ()));
        var control = mob.getMoveControl();
        if (control.hasWanted()) {
            var wanted = new JsonArray();
            wanted.add(control.getWantedX());
            wanted.add(control.getWantedY());
            wanted.add(control.getWantedZ());
            row.add("wanted", wanted);
        } else {
            row.add("wanted", JsonNull.INSTANCE);
        }
    }

    private static JsonArray row(int x, int y, int z) {
        var row = new JsonArray();
        row.add(x);
        row.add(y);
        row.add(z);
        return row;
    }

    // Restores the base terrain (a stone floor at y 64 under air), then applies a case's ordered fills and
    // single-block states without neighbour or shape updates, invalidating vanilla's path-type cache for each cell.
    private static void prepareTerrain(ServerLevel level, JsonObject input) {
        for (var pos : BlockPos.betweenClosed(RESET_MIN, RESET_MAX)) {
            level.setBlock(pos, pos.getY() == 64 ? Blocks.STONE.defaultBlockState()
                : Blocks.AIR.defaultBlockState(), 818);
            level.getPathTypeCache().invalidate(pos);
        }

        for (var entry : input.getAsJsonArray("fills")) {
            var fill = entry.getAsJsonObject();
            var state = state(level, fill.get("block").getAsString());
            for (var pos : BlockPos.betweenClosed(position(fill.getAsJsonArray("min")),
                position(fill.getAsJsonArray("max")))) {
                level.setBlock(pos, state, 818);
                level.getPathTypeCache().invalidate(pos);
            }
        }
    }

    private static BlockState state(ServerLevel level, String text) {
        var name = text.contains(":") ? text : "minecraft:" + text;
        try {
            return BlockStateParser.parseForBlock(level.holderLookup(Registries.BLOCK), name, false).blockState();
        } catch (Exception error) {
            throw new IllegalArgumentException(text, error);
        }
    }

    // The case's mob at its start: a baby if asked, on the ground unless airborne, with its fluid contact computed as
    // its first tick would.
    private static Mob createMob(ServerLevel level, JsonObject input) {
        var mob = (Mob)entityType(input.get("mob").getAsString()).create(level, EntitySpawnReason.COMMAND);
        if (flag(input, "baby")) {
            ((AgeableMob)mob).setBaby(true);
        }

        var start = input.getAsJsonArray("start");
        mob.setPos(start.get(0).getAsDouble(), start.get(1).getAsDouble(), start.get(2).getAsDouble());
        mob.setOnGround(!flag(input, "airborne"));
        updateFluids(mob);
        if (mob.isInWater() != flag(input, "inWater")) {
            throw new IllegalStateException(input.get("name").getAsString() + " has the wrong water contact.");
        }

        return mob;
    }

    private static Mob addNavigatingMob(ServerLevel level, JsonObject input) {
        var mob = createMob(level, input);
        mob.setNoAi(true);
        mob.getAttribute(Attributes.FOLLOW_RANGE).setBaseValue(16);
        mob.getNavigation().updatePathfinderMaxVisitedNodes();
        level.addFreshEntity(mob);
        return mob;
    }

    private static void updateFluids(Mob mob) {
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
    }

    private static boolean flag(JsonObject input, String name) {
        return input.has(name) && input.get(name).getAsBoolean();
    }

    private static BlockPos position(JsonArray row) {
        return new BlockPos(row.get(0).getAsInt(), row.get(1).getAsInt(), row.get(2).getAsInt());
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
