import com.google.gson.GsonBuilder;
import com.google.gson.JsonArray;
import com.google.gson.JsonNull;
import com.google.gson.JsonObject;
import com.google.gson.JsonParser;
import java.nio.file.Files;
import java.nio.file.Path;
import java.nio.file.StandardCopyOption;
import java.util.ArrayList;
import java.util.HashSet;
import java.util.Map;
import java.util.Random;
import java.util.Set;
import java.util.HexFormat;
import net.minecraft.commands.arguments.blocks.BlockStateParser;
import net.minecraft.core.BlockPos;
import net.minecraft.core.registries.BuiltInRegistries;
import net.minecraft.core.registries.Registries;
import net.minecraft.resources.Identifier;
import net.minecraft.resources.ResourceKey;
import net.minecraft.server.MinecraftServer;
import net.minecraft.server.level.ServerLevel;
import net.minecraft.world.damagesource.DamageSource;
import net.minecraft.world.entity.Entity;
import net.minecraft.world.entity.EntitySpawnReason;
import net.minecraft.world.entity.PathfinderMob;
import net.minecraft.world.entity.ai.goal.PanicGoal;
import net.minecraft.world.entity.ai.goal.RandomStrollGoal;
import net.minecraft.world.entity.ai.goal.WaterAvoidingRandomStrollGoal;
import net.minecraft.world.entity.ai.memory.MemoryModuleType;
import net.minecraft.world.level.block.Block;
import net.minecraft.world.level.block.Blocks;

/** Records native 26.3 goal decisions. Seeds are fixed after construction; no AI/travel or other goals tick. */
public final class MobWanderingFixtures {
    private static MinecraftServer server;
    private static JsonArray sampledLight;
    private static final int Flags = Block.UPDATE_CLIENTS | Block.UPDATE_KNOWN_SHAPE
        | Block.UPDATE_SUPPRESS_DROPS | Block.UPDATE_SKIP_ON_PLACE;

    public static void main(String[] args) throws Exception {
        var fixture = Path.of(args[0]);
        var root = JsonParser.parseString(Files.readString(fixture)).getAsJsonObject();
        try {
            var selected = selectedCases(root, args.length > 2 ? args[2] : "");
            startServer();
            validateProvenance(root, selected, server.getServerVersion(), args[1]);
            server.submit(() -> {
                var level = server.overworld();
                for (int x = -2; x <= 2; x++) {
                    for (int z = -2; z <= 2; z++) {
                        level.getChunk(x, z);
                    }
                }
                server.getCommands().performPrefixedCommand(server.createCommandSourceStack(), "time set noon");
                capture(root, level, selected);
            }).join();
            root.addProperty("version", server.getServerVersion());
            root.addProperty("jarSha256", args[1]);
            var gson = new GsonBuilder().setPrettyPrinting().serializeNulls().create();
            writeFixture(fixture, gson.toJson(root) + "\n");
            System.out.println("Captured " + root.getAsJsonArray("stroll").size() + " stroll, "
                + root.getAsJsonArray("panic").size() + " panic, " + root.getAsJsonArray("weights").size()
                + " walk-value cases and Java random sequences");
            System.out.flush();
            Runtime.getRuntime().halt(0);
        } catch (Throwable error) {
            error.printStackTrace();
            System.out.flush();
            Runtime.getRuntime().halt(1);
        }
    }

    private static Set<String> selectedCases(JsonObject root, String selector) {
        if (selector.isBlank()) {
            return Set.of();
        }
        var known = new HashSet<>(Set.of("random", "damageTags", "idleness"));
        for (var group : new String[]{"stroll", "panic", "weights", "despawn"}) {
            if (root.has(group)) {
                for (var element : root.getAsJsonArray(group)) {
                    known.add(element.getAsJsonObject().get("name").getAsString());
                }
            }
        }
        var selected = new HashSet<String>();
        for (var name : selector.split("\\+", -1)) {
            if (!known.contains(name)) {
                throw new IllegalArgumentException("Unknown or empty capture case: '" + name + "'");
            }
            selected.add(name);
        }
        return selected;
    }

    private static void validateProvenance(JsonObject root, Set<String> selected, String version, String hash) {
        if (!selected.isEmpty() && (!root.has("version") || !root.has("jarSha256")
            || !version.equals(root.get("version").getAsString())
            || !hash.equalsIgnoreCase(root.get("jarSha256").getAsString()))) {
            throw new IllegalArgumentException("Partial capture requires matching version and jarSha256; "
                + "omit -Cases for a full refresh");
        }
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

    private static void capture(JsonObject root, ServerLevel level, Set<String> selected) {
        if (selected.isEmpty() || selected.contains("random")) {
            root.add("random", randomSequences());
        }
        if (selected.isEmpty() || selected.contains("damageTags")) {
            var damageTags = new JsonObject();
            var damageRegistry = level.registryAccess().lookupOrThrow(Registries.DAMAGE_TYPE);
            for (var tag : java.util.List.of(net.minecraft.tags.DamageTypeTags.PANIC_CAUSES,
                net.minecraft.tags.DamageTypeTags.PANIC_ENVIRONMENTAL_CAUSES)) {
                var values = new JsonArray();
                damageRegistry.getOrThrow(tag).stream().forEach(holder ->
                    values.add(holder.unwrapKey().orElseThrow().identifier().toString()));
                damageTags.add(tag.location().toString(), values);
            }
            root.add("damageTags", damageTags);
        }
        for (var element : root.getAsJsonArray("stroll")) {
            var input = element.getAsJsonObject();
            if (!selected.isEmpty() && !selected.contains(input.get("name").getAsString())) {
                continue;
            }
            if (bool(input, "firstRollEligible")) {
                long eligibleSeed = 0;
                while (new Random(eligibleSeed).nextInt(60) != 0) {
                    eligibleSeed++;
                }
                input.addProperty("mobSeed", eligibleSeed);
            }
            prepare(level, input);
            var mob = mob(level, input);
            var home = input.getAsJsonArray("home");
            if (home != null) {
                mob.setHomeTo(blockPos(home), home.get(3).getAsInt());
            }
            if (bool(input, "attackTarget")) {
                var target = net.minecraft.world.entity.EntityTypes.PIG.create(level, EntitySpawnReason.COMMAND);
                mob.setTarget(target);
            }
            if (input.has("controller")) {
                var riderType = BuiltInRegistries.ENTITY_TYPE.getValue(
                    Identifier.parse("minecraft:" + input.get("controller").getAsString()));
                var rider = riderType.create(level, EntitySpawnReason.COMMAND);
                rider.startRiding(mob, true, false);
            }
            if (bool(input, "goingHome")) {
                set(mob, net.minecraft.world.entity.animal.turtle.Turtle.class, "goingHome", true);
            }
            if (bool(input, "hasEgg")) {
                try {
                    var setter = net.minecraft.world.entity.animal.turtle.Turtle.class
                        .getDeclaredMethod("setHasEgg", boolean.class);
                    setter.setAccessible(true);
                    setter.invoke(mob, true);
                } catch (Exception error) {
                    throw new RuntimeException(error);
                }
            }
            RandomStrollGoal goal;
            if (input.get("goal").getAsString().equals("turtle")) {
                goal = turtleStroll((net.minecraft.world.entity.animal.turtle.Turtle)mob);
            } else if (input.get("goal").getAsString().equals("land")) {
                float probability = input.has("probability") ? input.get("probability").getAsFloat() : 0.001f;
                goal = new WaterAvoidingRandomStrollGoal(mob, 1.0, probability);
            } else {
                goal = new RandomStrollGoal(mob, 1.0, input.get("interval").getAsInt());
            }
            seed(mob, input);
            var observations = new JsonArray();
            int idle = input.get("noActionTime").getAsInt();
            for (int i = 0; i < input.get("calls").getAsInt(); i++) {
                mob.setNoActionTime(idle);
                var observation = new JsonObject();
                observation.addProperty("tick", i * 2);
                sampledLight = bool(input, "recordLight") ? new JsonArray() : null;
                boolean eligible = goal.canUse();
                if (sampledLight != null) {
                    observation.add("sampleLight", sampledLight);
                    sampledLight = null;
                }
                observation.addProperty("canUse", eligible);
                observation.add("target", eligible ? goalTarget(goal, "wanted") : JsonNull.INSTANCE);
                observations.add(observation);
                if (bool(input, "incrementIdle")) {
                    idle += 2;
                }
            }
            input.add("observations", observations);
            input.addProperty("nextRandom", mob.getRandom().nextInt());
            mob.ejectPassengers();
        }
        for (var element : root.getAsJsonArray("panic")) {
            var input = element.getAsJsonObject();
            if (!selected.isEmpty() && !selected.contains(input.get("name").getAsString())) {
                continue;
            }
            prepare(level, input);
            setTime(level, 1000);
            var mob = mob(level, input);
            if (!input.get("damage").isJsonNull()) {
                var key = ResourceKey.create(Registries.DAMAGE_TYPE,
                    Identifier.parse("minecraft:" + input.get("damage").getAsString()));
                var type = level.registryAccess().lookupOrThrow(Registries.DAMAGE_TYPE).getOrThrow(key);
                mob.hurtServer(level, new DamageSource(type), 1);
            }
            mob.setRemainingFireTicks(bool(input, "fire") ? 100 : 0);
            seed(mob, input);
            var goal = new PanicGoal(mob, 1.25);
            var observations = new JsonArray();
            for (var age : input.getAsJsonArray("ages")) {
                setTime(level, 1000 + age.getAsInt());
                boolean eligible = goal.canUse();
                var observation = new JsonObject();
                observation.addProperty("tick", age.getAsInt());
                observation.addProperty("canUse", eligible);
                observation.add("target", eligible ? goalTarget(goal, "pos") : JsonNull.INSTANCE);
                observations.add(observation);
            }
            input.add("observations", observations);
            input.addProperty("nextRandom", mob.getRandom().nextInt());
        }
        captureDespawn(root, level, selected);
        if (selected.isEmpty() || selected.contains("idleness")) {
            var idleness = new JsonArray();
            for (var type : new String[]{"cow", "zombie", "pillager", "evoker", "warden"}) {
                var input = new JsonObject();
                input.addProperty("mob", type);
                var position = new JsonArray();
                position.add(0.25);
                position.add(64);
                position.add(0.75);
                input.add("position", position);
                prepare(level, input);
                var mob = mob(level, input);
                mob.setNoActionTime(99);
                if (mob instanceof net.minecraft.world.entity.monster.Monster) {
                    try {
                        var update = net.minecraft.world.entity.monster.Monster.class
                            .getDeclaredMethod("updateNoActionTime");
                        update.setAccessible(true);
                        update.invoke(mob);
                    } catch (Exception error) {
                        throw new RuntimeException(error);
                    }
                }
                var row = new JsonObject();
                row.addProperty("mob", type);
                var eye = BlockPos.containing(mob.getEyePosition());
                row.addProperty("eyeLight", level.getMaxLocalRawBrightness(eye));
                row.addProperty("noActionTime", mob.getNoActionTime());
                idleness.add(row);
            }
            root.add("idleness", idleness);
        }
        for (var element : root.getAsJsonArray("weights")) {
            var input = element.getAsJsonObject();
            if (!selected.isEmpty() && !selected.contains(input.get("name").getAsString())) {
                continue;
            }
            prepare(level, input);
            var mob = mob(level, input);
            if (bool(input, "goingHome")) {
                set(mob, net.minecraft.world.entity.animal.turtle.Turtle.class, "goingHome", true);
            }
            if (input.has("repellent")) {
                var repellent = blockPos(input.getAsJsonArray("repellent"));
                mob.getBrain().setMemory(MemoryModuleType.NEAREST_REPELLENT, repellent);
            }
            var sample = blockPos(input.getAsJsonArray("sample"));
            int light = input.has("lightLevel")
                ? input.get("lightLevel").getAsInt() : level.getMaxLocalRawBrightness(sample);
            input.addProperty("rawLight", light);
            float value = mob.getWalkTargetValue(sample, fixedLight(level, light));
            input.addProperty("value", Float.isFinite(value) ? Float.toString(value) : "-Infinity");
        }
    }

    private static RandomStrollGoal turtleStroll(net.minecraft.world.entity.animal.turtle.Turtle turtle) {
        try {
            var type = Class.forName("net.minecraft.world.entity.animal.turtle.Turtle$TurtleRandomStrollGoal");
            var constructor = type.getDeclaredConstructor(
                net.minecraft.world.entity.animal.turtle.Turtle.class, double.class, int.class);
            constructor.setAccessible(true);
            return (RandomStrollGoal)constructor.newInstance(turtle, 1.0, 100);
        } catch (Exception error) {
            throw new RuntimeException(error);
        }
    }

    private static void captureDespawn(JsonObject root, ServerLevel level, Set<String> selected) {
        if (!root.has("despawn")) {
            return;
        }
        for (var element : root.getAsJsonArray("despawn")) {
            var input = element.getAsJsonObject();
            if (!selected.isEmpty() && !selected.contains(input.get("name").getAsString())) {
                continue;
            }
            prepare(level, input);
            var mob = mob(level, input);
            set(mob, net.minecraft.world.entity.Mob.class, "persistenceRequired", bool(input, "persistent"));
            mob.setNoActionTime(input.get("noActionTime").getAsInt());
            net.minecraft.server.level.ServerPlayer player = null;
            if (!input.get("distance").isJsonNull()) {
                var profile = new com.mojang.authlib.GameProfile(java.util.UUID.randomUUID(), "mob-capture");
                player = new net.minecraft.server.level.ServerPlayer(server, level, profile,
                    net.minecraft.server.level.ClientInformation.createDefault());
                player.setPos(mob.getX() + input.get("distance").getAsDouble(), mob.getY(), mob.getZ());
                level.players().add(player);
            }
            if (bool(input, "firstDespawnRollZero")) {
                long seed = 0;
                while (new Random(seed).nextInt(800) != 0) {
                    seed++;
                }
                input.addProperty("mobSeed", seed);
            }
            seed(mob, input);
            mob.checkDespawn();
            input.addProperty("discarded", mob.isRemoved());
            input.addProperty("idleAfter", mob.getNoActionTime());
            input.addProperty("nextRandom", mob.getRandom().nextInt());
            if (player != null) {
                level.players().remove(player);
            }
        }
    }

    private static void prepare(ServerLevel level, JsonObject input) {
        int floorY = input.has("floorY") ? input.get("floorY").getAsInt() : 63;
        for (int x = -16; x <= 24; x++) {
            for (int z = -16; z <= 24; z++) {
                for (int y = 56; y <= 80; y++) {
                    var block = Blocks.AIR;
                    if (y >= 60 && y <= 73 && (y <= floorY || bool(input, "solid") && y <= 67)) {
                        block = Blocks.GRASS_BLOCK;
                    }
                    if (bool(input, "waterVolume")) {
                        block = Blocks.WATER;
                    }
                    level.setBlock(new BlockPos(x, y, z), block.defaultBlockState(), Flags);
                }
            }
        }
        if (bool(input, "inWater") || bool(input, "inLava")) {
            var block = bool(input, "inLava") ? Blocks.LAVA : Blocks.WATER;
            level.setBlock(blockPos(input.getAsJsonArray("position")), block.defaultBlockState(), Flags);
        }
        if (input.has("setup")) {
            for (var element : input.getAsJsonArray("setup")) {
                var row = element.getAsJsonObject();
                try {
                    var state = BlockStateParser.parseForBlock(
                        level.holderLookup(Registries.BLOCK), "minecraft:" + row.get("block").getAsString(), true);
                    level.setBlock(blockPos(row.getAsJsonArray("pos")), state.blockState(), Flags);
                } catch (Exception error) {
                    throw new IllegalArgumentException(row.toString(), error);
                }
            }
        }
    }

    private static PathfinderMob mob(ServerLevel level, JsonObject input) {
        var identifier = Identifier.parse("minecraft:" + input.get("mob").getAsString());
        var type = BuiltInRegistries.ENTITY_TYPE.getValue(identifier);
        PathfinderMob mob;
        if (bool(input, "recordLight") && input.get("mob").getAsString().equals("guardian")) {
            mob = new net.minecraft.world.entity.monster.Guardian(net.minecraft.world.entity.EntityTypes.GUARDIAN,
                level) {
                @Override
                public float getWalkTargetValue(BlockPos pos, net.minecraft.world.level.LevelReader reader) {
                    return super.getWalkTargetValue(pos, observeLight(reader, pos));
                }
            };
        } else if (bool(input, "recordLight") && input.get("mob").getAsString().equals("turtle")) {
            mob = new net.minecraft.world.entity.animal.turtle.Turtle(net.minecraft.world.entity.EntityTypes.TURTLE,
                level) {
                @Override
                public float getWalkTargetValue(BlockPos pos, net.minecraft.world.level.LevelReader reader) {
                    return super.getWalkTargetValue(pos, observeLight(reader, pos));
                }
            };
        } else {
            mob = (PathfinderMob)type.create(level, EntitySpawnReason.COMMAND);
        }
        var position = input.getAsJsonArray("position");
        mob.setPos(position.get(0).getAsDouble(), position.get(1).getAsDouble(), position.get(2).getAsDouble());
        mob.setPersistenceRequired();
        set(mob, Entity.class, "firstTick", false);
        if (bool(input, "inWater") || bool(input, "inLava")) {
            try {
                var update = Entity.class.getDeclaredMethod("updateFluidInteraction");
                update.setAccessible(true);
                update.invoke(mob);
            } catch (Exception error) {
                throw new RuntimeException(error);
            }
        }
        return mob;
    }

    private static net.minecraft.world.level.LevelReader observeLight(
        net.minecraft.world.level.LevelReader reader, BlockPos position) {
        int light = reader.getMaxLocalRawBrightness(position);
        if (sampledLight != null) {
            var sample = new JsonObject();
            var coordinates = new JsonArray();
            coordinates.add(position.getX());
            coordinates.add(position.getY());
            coordinates.add(position.getZ());
            sample.add("position", coordinates);
            sample.addProperty("rawLight", light);
            sampledLight.add(sample);
        }
        // Observe one real light reading, then let the native species method use that same reading. No score
        // formula or candidate logic is replaced; the view only prevents an asynchronous light update between reads.
        return fixedLight(reader, light);
    }

    private static net.minecraft.world.level.LevelReader fixedLight(
        net.minecraft.world.level.LevelReader reader, int light) {
        return (net.minecraft.world.level.LevelReader)java.lang.reflect.Proxy.newProxyInstance(
            MobWanderingFixtures.class.getClassLoader(),
            new Class<?>[]{net.minecraft.world.level.LevelReader.class}, (proxy, method, arguments) -> {
                if (method.getName().equals("getMaxLocalRawBrightness")) {
                    return light;
                }
                if (method.isDefault()) {
                    return java.lang.reflect.InvocationHandler.invokeDefault(proxy, method, arguments);
                }
                return method.invoke(reader, arguments);
            });
    }

    private static void seed(PathfinderMob mob, JsonObject input) {
        // Entity.random is not derived from the level seed. Pin it after constructors/brain setup have drawn.
        mob.getRandom().setSeed(input.get("mobSeed").getAsLong());
    }

    private static JsonArray goalTarget(Object goal, String prefix) {
        try {
            var owner = prefix.equals("wanted") ? RandomStrollGoal.class : PanicGoal.class;
            var result = new JsonArray();
            for (var axis : new String[]{"X", "Y", "Z"}) {
                var field = owner.getDeclaredField(prefix + axis);
                field.setAccessible(true);
                result.add(field.getDouble(goal));
            }
            return result;
        } catch (Exception error) {
            throw new RuntimeException(error);
        }
    }

    private static JsonArray randomSequences() {
        var cases = new JsonArray();
        for (long seed : new long[]{0, 12345, -1, Long.MIN_VALUE}) {
            var entry = new JsonObject();
            entry.addProperty("seed", seed);
            var random = new Random(seed);
            var draws = new JsonArray();
            add(draws, "int", random.nextInt());
            add(draws, "bound16", random.nextInt(16));
            add(draws, "bound21", random.nextInt(21));
            add(draws, "rejection", random.nextInt(1073741825));
            add(draws, "range", random.nextInt(15) - 7);
            add(draws, "float", random.nextFloat());
            add(draws, "double", random.nextDouble());
            for (int i = 0; i < 3; i++) {
                add(draws, "gaussian", random.nextGaussian());
            }
            random.setSeed(777);
            add(draws, "reseedGaussian", random.nextGaussian());
            add(draws, "int", random.nextInt());
            add(draws, "long", random.nextLong());
            add(draws, "longBound16", random.nextLong(16));
            add(draws, "longBound37", random.nextLong(37));
            add(draws, "longRejection", random.nextLong((1L << 62) + 1));
            add(draws, "longRange", random.nextLong(-100, 100));
            add(draws, "longOverflowRange", random.nextLong(Long.MIN_VALUE, Long.MAX_VALUE));
            for (int size : new int[]{0, 1, 3, 4, 5, 8, 9}) {
                var bytes = new byte[size];
                random.nextBytes(bytes);
                var draw = new JsonObject();
                draw.addProperty("method", size % 2 == 0 || size == 1 ? "bytesArray" : "bytesSpan");
                draw.addProperty("length", size);
                draw.addProperty("value", HexFormat.of().formatHex(bytes));
                draws.add(draw);
            }
            add(draws, "int", random.nextInt());
            entry.add("draws", draws);
            cases.add(entry);
        }
        return cases;
    }

    private static void add(JsonArray draws, String method, Number value) {
        var draw = new JsonObject();
        draw.addProperty("method", method);
        draw.addProperty("value", value);
        draws.add(draw);
    }

    private static BlockPos blockPos(JsonArray coordinates) {
        return BlockPos.containing(coordinates.get(0).getAsDouble(), coordinates.get(1).getAsDouble(),
            coordinates.get(2).getAsDouble());
    }

    private static boolean bool(JsonObject input, String name) {
        return input.has(name) && input.get(name).getAsBoolean();
    }

    private static void set(Object target, Class<?> owner, String name, Object value) {
        try {
            var field = owner.getDeclaredField(name);
            field.setAccessible(true);
            field.set(target, value);
        } catch (Exception error) {
            throw new RuntimeException(error);
        }
    }

    private static void setTime(ServerLevel level, long time) {
        try {
            var data = ServerLevel.class.getDeclaredField("serverLevelData");
            data.setAccessible(true);
            ((net.minecraft.world.level.storage.ServerLevelData)data.get(level)).setGameTime(time);
        } catch (Exception error) {
            throw new RuntimeException(error);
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
