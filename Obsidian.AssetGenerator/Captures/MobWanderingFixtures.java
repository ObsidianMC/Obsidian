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
    private static final String[] Groups = {
        "stroll", "panic", "weights", "despawn", "avoid", "sampler", "turtleGoals", "happyGhast"
    };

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
        for (var group : Groups) {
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

            ride(level, mob, input);
            var knot = leash(level, mob, input);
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
            var kind = input.get("goal").getAsString();
            if (kind.equals("turtle")) {
                goal = turtleStroll((net.minecraft.world.entity.animal.turtle.Turtle)mob);
            } else if (kind.equals("land")) {
                float probability = input.has("probability") ? input.get("probability").getAsFloat() : 0.001f;
                goal = new WaterAvoidingRandomStrollGoal(mob, 1.0, probability);
            } else if (kind.equals("guardian")) {
                // The guardian's own registered stroll, which its hurt and attack-stop paths trigger.
                goal = (RandomStrollGoal)get(mob, net.minecraft.world.entity.monster.Guardian.class,
                    "randomStrollGoal");
            } else if (kind.equals("fish_swim")) {
                goal = (RandomStrollGoal)construct(
                    "net.minecraft.world.entity.animal.fish.AbstractFish$FishSwimGoal",
                    new Class<?>[]{net.minecraft.world.entity.animal.fish.AbstractFish.class}, mob);
            } else {
                goal = new RandomStrollGoal(mob, 1.0, input.get("interval").getAsInt());
            }

            if (input.has("hurtBeforeSeed")) {
                // Hurt first: the hurt's own draws (sound pitch, knockback) happen before the pinned seed.
                mob.hurtServer(level, damageSource(level, input.get("hurtBeforeSeed").getAsString(), null, null), 1);
            }

            seed(mob, input);
            var triggers = new HashSet<Integer>();
            if (input.has("triggerAt")) {
                for (var index : input.getAsJsonArray("triggerAt")) {
                    triggers.add(index.getAsInt());
                }
            }

            var observations = new JsonArray();
            int idle = input.get("noActionTime").getAsInt();
            for (int i = 0; i < input.get("calls").getAsInt(); i++) {
                mob.setNoActionTime(idle);
                if (triggers.contains(i)) {
                    goal.trigger();
                }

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
            if (knot != null) {
                knot.discard();
            }
        }

        for (var element : root.getAsJsonArray("panic")) {
            var input = element.getAsJsonObject();
            if (!selected.isEmpty() && !selected.contains(input.get("name").getAsString())) {
                continue;
            }

            prepare(level, input);
            setTime(level, 1000);
            var mob = mob(level, input);
            if (bool(input, "baby")) {
                ((net.minecraft.world.entity.AgeableMob)mob).setBaby(true);
            }

            ride(level, mob, input);
            if (!input.get("damage").isJsonNull()) {
                var attacker = input.has("attacker") ? sourceEntity(level, input.get("attacker").getAsString()) : null;
                var direct = input.has("direct") ? sourceEntity(level, input.get("direct").getAsString()) : null;
                var source = damageSource(level, input.get("damage").getAsString(), direct, attacker);
                mob.hurtServer(level, source, 1);
            }

            mob.setRemainingFireTicks(bool(input, "fire") ? 100 : 0);
            seed(mob, input);

            PanicGoal goal;
            if (bool(input, "registered")) {
                // The species' own registered panic goal: a PanicGoal subclass or its damage-tag function.
                goal = (PanicGoal)registered(mob, PanicGoal.class);
                input.addProperty("priority", registeredPriority(mob, goal));
                input.addProperty("speed", (double)get(goal, PanicGoal.class, "speedModifier"));
            } else if (input.has("tag")) {
                var tag = net.minecraft.tags.TagKey.create(Registries.DAMAGE_TYPE,
                    Identifier.parse(input.get("tag").getAsString()));
                goal = new PanicGoal(mob, 1.25, tag);
            } else {
                goal = new PanicGoal(mob, 1.25);
            }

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
            mob.ejectPassengers();
        }

        captureDespawn(root, level, selected);
        captureAvoid(root, level, selected);
        captureSampler(root, level, selected);
        captureTurtleGoals(root, level, selected);
        captureHappyGhast(root, level, selected);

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

    // Native AvoidEntityGoal.canUse: the nearest threat of the avoided class, getPosAway(16, 7) and a path there.
    @SuppressWarnings("unchecked")
    private static void captureAvoid(JsonObject root, ServerLevel level, Set<String> selected) {
        for (var input : group(root, "avoid", selected)) {
            prepare(level, input);
            var mob = mob(level, input);
            // GroundPathNavigation only creates paths for a mob on the ground.
            mob.setOnGround(true);
            setHome(mob, input);

            var threat = sourceEntity(level, input.get("threat").getAsString());
            var at = input.getAsJsonArray("threatPosition");
            threat.setPos(at.get(0).getAsDouble(), at.get(1).getAsDouble(), at.get(2).getAsDouble());
            level.addFreshEntity(threat);

            var avoided = (Class<net.minecraft.world.entity.LivingEntity>)sourceEntity(level,
                input.get("avoid").getAsString()).getClass();
            var goal = new net.minecraft.world.entity.ai.goal.AvoidEntityGoal<>(mob, avoided,
                input.get("maxDist").getAsFloat(), 1.0, 1.2);
            seed(mob, input);
            var observations = new JsonArray();

            for (int i = 0; i < input.get("calls").getAsInt(); i++) {
                var observation = new JsonObject();
                boolean eligible = goal.canUse();
                observation.addProperty("canUse", eligible);

                var path = (net.minecraft.world.level.pathfinder.Path)get(goal,
                    net.minecraft.world.entity.ai.goal.AvoidEntityGoal.class, "path");
                observation.add("target", eligible ? blockArray(path.getTarget()) : JsonNull.INSTANCE);
                observations.add(observation);
            }

            input.add("observations", observations);
            input.addProperty("nextRandom", mob.getRandom().nextInt());
            threat.discard();
        }
    }

    // DefaultRandomPos.getPosAway / getPosTowards called directly, recording every result and the stream after.
    private static void captureSampler(JsonObject root, ServerLevel level, Set<String> selected) {
        for (var input : group(root, "sampler", selected)) {
            prepare(level, input);
            var mob = mob(level, input);
            setHome(mob, input);
            seed(mob, input);

            int horizontal = input.get("horizontal").getAsInt();
            int vertical = input.get("vertical").getAsInt();
            var observations = new JsonArray();

            for (int i = 0; i < input.get("calls").getAsInt(); i++) {
                net.minecraft.world.phys.Vec3 result;
                if (input.get("method").getAsString().equals("away")) {
                    result = net.minecraft.world.entity.ai.util.DefaultRandomPos.getPosAway(mob, horizontal, vertical,
                        vec(input.getAsJsonArray("from")));
                } else {
                    result = net.minecraft.world.entity.ai.util.DefaultRandomPos.getPosTowards(mob, horizontal,
                        vertical, vec(input.getAsJsonArray("to")), input.get("radians").getAsDouble());
                }

                observations.add(result == null ? JsonNull.INSTANCE : vecArray(result));
            }

            input.add("observations", observations);
            input.addProperty("nextRandom", mob.getRandom().nextInt());
        }
    }

    // Native Turtle.TurtleGoHomeGoal and TurtleTravelGoal: canUse, start and the first tick's sampling.
    private static void captureTurtleGoals(JsonObject root, ServerLevel level, Set<String> selected) {
        var cases = group(root, "turtleGoals", selected);
        if (cases.isEmpty()) {
            return;
        }

        // TurtleTravelGoal refuses a next position whose chunks within 34 blocks aren't loaded.
        for (int x = -4; x <= 3; x++) {
            for (int z = -4; z <= 3; z++) {
                level.getChunk(x, z);
            }
        }

        var turtleClass = net.minecraft.world.entity.animal.turtle.Turtle.class;
        for (var input : cases) {
            prepare(level, input);
            var turtle = (net.minecraft.world.entity.animal.turtle.Turtle)mob(level, input);
            if (input.has("home")) {
                turtle.setHomePos(blockPos(input.getAsJsonArray("home")));
            }

            if (bool(input, "baby")) {
                turtle.setBaby(true);
            }

            if (bool(input, "hasEgg")) {
                invoke(turtle, turtleClass, "setHasEgg", new Class<?>[]{boolean.class}, true);
            }
            set(turtle, turtleClass, "goingHome", bool(input, "goingHome"));
            var name = input.get("goal").getAsString().equals("go_home") ? "TurtleGoHomeGoal" : "TurtleTravelGoal";
            var goal = (net.minecraft.world.entity.ai.goal.Goal)construct(turtleClass.getName() + "$" + name,
                new Class<?>[]{turtleClass, double.class}, turtle, 1.0);
            // The controls the goal claims in the selector, which decide what it can run alongside.
            var flags = new JsonArray();
            for (var flag : goal.getFlags()) {
                flags.add(flag.name());
            }

            input.add("flags", flags);
            if (input.has("eligibleBound")) {
                // The eligibleSkip-th seed (from zero) whose first bounded draw lets canUse go on.
                int bound = input.get("eligibleBound").getAsInt();
                int skip = input.has("eligibleSkip") ? input.get("eligibleSkip").getAsInt() : 0;
                long eligibleSeed = -1;
                for (int found = -1; found < skip; ) {
                    eligibleSeed++;
                    if (new Random(eligibleSeed).nextInt(bound) == 0) {
                        found++;
                    }
                }

                input.addProperty("mobSeed", eligibleSeed);
            }

            seed(turtle, input);
            var observations = new JsonArray();
            boolean started = false;
            for (int i = 0; i < input.get("calls").getAsInt() && !started; i++) {
                var observation = new JsonObject();
                started = goal.canUse();
                observation.addProperty("canUse", started);
                observations.add(observation);
            }

            input.add("observations", observations);

            if (started) {
                goal.start();
                input.addProperty("goingHomeAfterStart", (boolean)get(turtle, turtleClass, "goingHome"));
                input.add("travelPosAfterStart", blockArray(
                    (BlockPos)get(turtle, turtleClass, "travelPos")));

                sampledLight = bool(input, "recordLight") ? new JsonArray() : null;
                goal.tick();
                if (sampledLight != null) {
                    input.add("tickLight", sampledLight);
                    sampledLight = null;
                } else {
                    // A re-captured row that no longer samples light keeps none from an earlier run.
                    input.remove("tickLight");
                }

                input.add("moveTarget", blockArray(turtle.getNavigation().getTargetPos()));
                input.addProperty("stuck", (boolean)get(goal, goal.getClass(), "stuck"));
                input.addProperty("canContinue", goal.canContinueToUse());
            } else {
                // A re-captured row whose goal no longer starts keeps none of an earlier run's start outputs.
                for (var output : new String[]{"goingHomeAfterStart", "travelPosAfterStart", "tickLight",
                    "moveTarget", "stuck", "canContinue"}) {
                    input.remove(output);
                }
            }

            input.addProperty("nextRandom", turtle.getRandom().nextInt());
        }
    }

    // The adult happy ghast's RandomFloatAroundGoal(16), its home from checkRestriction, and the still timeout,
    // under which GhastMoveControl stops the ghast while the goals still choose destinations.
    private static void captureHappyGhast(JsonObject root, ServerLevel level, Set<String> selected) {
        var ghastClass = net.minecraft.world.entity.animal.happyghast.HappyGhast.class;
        for (var input : group(root, "happyGhast", selected)) {
            prepare(level, input);
            var ghast = mob(level, input);
            var mode = input.has("mode") ? input.get("mode").getAsString() : "float";
            if (mode.equals("moveToSelf")) {
                captureMoveToSelf(ghast, input);
                continue;
            }

            if (mode.equals("tempt")) {
                captureTempt(level, ghast, input);
                continue;
            }

            if (bool(input, "restrict")) {
                invoke(ghast, ghastClass, "checkRestriction", new Class<?>[0]);
            }

            input.add("home", home(ghast));
            if (bool(input, "still")) {
                invoke(ghast, ghastClass, "setServerStillTimeout", new Class<?>[]{int.class}, 10);
            }

            var goal = (net.minecraft.world.entity.ai.goal.Goal)registered(ghast,
                net.minecraft.world.entity.monster.Ghast.RandomFloatAroundGoal.class);
            seed(ghast, input);
            var moveControl = ghast.getMoveControl();
            var observations = new JsonArray();

            for (int i = 0; i < input.get("calls").getAsInt(); i++) {
                var observation = new JsonObject();
                boolean eligible = goal.canUse();
                observation.addProperty("canUse", eligible);

                if (eligible) {
                    goal.start();
                    var wanted = new JsonArray();
                    wanted.add(moveControl.getWantedX());
                    wanted.add(moveControl.getWantedY());
                    wanted.add(moveControl.getWantedZ());
                    observation.add("wanted", wanted);
                }

                if (bool(input, "still")) {
                    moveControl.tick();
                    observation.addProperty("hasWantedAfterMoveTick", moveControl.hasWanted());
                    observation.add("motionAfterMoveTick", vecArray(ghast.getDeltaMovement()));
                }

                observations.add(observation);
            }

            input.add("observations", observations);
            input.addProperty("nextRandom", ghast.getRandom().nextInt());
        }
    }

    // GhastMoveControl.tick wanting the ghast's own position: the travel is zero, which normalizes to zero.
    private static void captureMoveToSelf(PathfinderMob ghast, JsonObject input) {
        seed(ghast, input);
        var control = ghast.getMoveControl();
        control.setWantedPosition(ghast.getX(), ghast.getY(), ghast.getZ(), 1.0);
        control.tick();
        input.addProperty("hasWantedAfterMoveTick", control.hasWanted());
        input.add("motionAfterMoveTick", vecArray(ghast.getDeltaMovement()));
        input.addProperty("nextRandom", ghast.getRandom().nextInt());
    }

    // The adult's registered TemptGoal.ForNonPathfinders: the nearest player within the tempt range attribute, scaled
    // by the player's visibility, holding a tempting item.
    private static void captureTempt(ServerLevel level, PathfinderMob ghast, JsonObject input) {
        var profile = new com.mojang.authlib.GameProfile(java.util.UUID.randomUUID(), "mob-capture");
        var player = new net.minecraft.server.level.ServerPlayer(server, level, profile,
            net.minecraft.server.level.ClientInformation.createDefault());
        var at = input.getAsJsonArray("player");
        player.setPos(at.get(0).getAsDouble(), at.get(1).getAsDouble(), at.get(2).getAsDouble());
        if (input.has("item")) {
            var item = BuiltInRegistries.ITEM.getValue(
                Identifier.parse("minecraft:" + input.get("item").getAsString()));
            player.setItemInHand(net.minecraft.world.InteractionHand.MAIN_HAND,
                new net.minecraft.world.item.ItemStack(item));
        }

        player.setShiftKeyDown(bool(input, "sneaking"));
        if (input.has("temptRange")) {
            ghast.getAttribute(net.minecraft.world.entity.ai.attributes.Attributes.TEMPT_RANGE)
                .setBaseValue(input.get("temptRange").getAsDouble());
        }

        level.players().add(player);
        var goal = (net.minecraft.world.entity.ai.goal.Goal)registered(ghast,
            net.minecraft.world.entity.ai.goal.TemptGoal.class);
        seed(ghast, input);
        var observations = new JsonArray();
        for (int i = 0; i < input.get("calls").getAsInt(); i++) {
            var observation = new JsonObject();
            observation.addProperty("canUse", goal.canUse());
            observations.add(observation);
        }

        input.add("observations", observations);
        input.addProperty("nextRandom", ghast.getRandom().nextInt());
        level.players().remove(player);
    }

    private static java.util.List<JsonObject> group(JsonObject root, String name, Set<String> selected) {
        var cases = new ArrayList<JsonObject>();
        if (!root.has(name)) {
            return cases;
        }

        for (var element : root.getAsJsonArray(name)) {
            var input = element.getAsJsonObject();
            if (selected.isEmpty() || selected.contains(input.get("name").getAsString())) {
                cases.add(input);
            }
        }

        return cases;
    }

    private static void ride(ServerLevel level, PathfinderMob mob, JsonObject input) {
        if (!input.has("controller")) {
            return;
        }

        var riderType = BuiltInRegistries.ENTITY_TYPE.getValue(
            Identifier.parse("minecraft:" + input.get("controller").getAsString()));
        var rider = riderType.create(level, EntitySpawnReason.COMMAND);
        rider.startRiding(mob, true, false);
    }

    // Ties the mob to a fence knot and runs one native Leashable.tickLeash, whose whenLeashedTo homes the mob on
    // the holder; leashRemoved then takes the lead off, whose onLeashRemoved clears the home again.
    private static Entity leash(ServerLevel level, PathfinderMob mob, JsonObject input) {
        if (!input.has("leash")) {
            return null;
        }

        var knot = net.minecraft.world.entity.decoration.LeashFenceKnotEntity.getOrCreateKnot(level,
            blockPos(input.getAsJsonArray("leash")));
        mob.setLeashedTo(knot, true);
        net.minecraft.world.entity.Leashable.tickLeash(level, mob);
        if (bool(input, "leashRemoved")) {
            mob.removeLeash();
        }

        input.add("leashHome", home(mob));
        return knot;
    }

    private static void setHome(PathfinderMob mob, JsonObject input) {
        var home = input.getAsJsonArray("home");
        if (home != null) {
            mob.setHomeTo(blockPos(home), home.get(3).getAsInt());
        }
    }

    private static com.google.gson.JsonElement home(PathfinderMob mob) {
        if (!mob.hasHome()) {
            return JsonNull.INSTANCE;
        }

        var home = blockArray(mob.getHomePosition());
        home.getAsJsonArray().add(mob.getHomeRadius());
        return home;
    }

    private static Entity sourceEntity(ServerLevel level, String name) {
        if (name.equals("player")) {
            var profile = new com.mojang.authlib.GameProfile(java.util.UUID.randomUUID(), "mob-capture");
            return new net.minecraft.server.level.ServerPlayer(server, level, profile,
                net.minecraft.server.level.ClientInformation.createDefault());
        }

        var type = BuiltInRegistries.ENTITY_TYPE.getValue(Identifier.parse("minecraft:" + name));
        return type.create(level, EntitySpawnReason.COMMAND);
    }

    private static DamageSource damageSource(ServerLevel level, String damage, Entity direct, Entity attacker) {
        var key = ResourceKey.create(Registries.DAMAGE_TYPE, Identifier.parse("minecraft:" + damage));
        var type = level.registryAccess().lookupOrThrow(Registries.DAMAGE_TYPE).getOrThrow(key);
        return new DamageSource(type, direct == null ? attacker : direct, attacker);
    }

    // A goal the mob registered itself, by class, from its goal selector.
    private static Object registered(PathfinderMob mob, Class<?> type) {
        var selector = (net.minecraft.world.entity.ai.goal.GoalSelector)get(mob,
            net.minecraft.world.entity.Mob.class, "goalSelector");
        for (var wrapped : selector.getAvailableGoals()) {
            if (type.isInstance(wrapped.getGoal())) {
                return wrapped.getGoal();
            }
        }

        throw new IllegalStateException(mob.getType() + " registers no " + type.getSimpleName());
    }

    private static int registeredPriority(PathfinderMob mob, Object goal) {
        var selector = (net.minecraft.world.entity.ai.goal.GoalSelector)get(mob,
            net.minecraft.world.entity.Mob.class, "goalSelector");
        for (var wrapped : selector.getAvailableGoals()) {
            if (wrapped.getGoal() == goal) {
                return wrapped.getPriority();
            }
        }

        throw new IllegalStateException("The goal isn't registered");
    }

    private static Object construct(String className, Class<?>[] parameters, Object... arguments) {
        try {
            var constructor = Class.forName(className).getDeclaredConstructor(parameters);
            constructor.setAccessible(true);
            return constructor.newInstance(arguments);
        } catch (Exception error) {
            throw new RuntimeException(error);
        }
    }

    private static Object invoke(Object target, Class<?> owner, String name, Class<?>[] parameters,
        Object... arguments) {
        try {
            var method = owner.getDeclaredMethod(name, parameters);
            method.setAccessible(true);
            return method.invoke(target, arguments);
        } catch (Exception error) {
            throw new RuntimeException(error);
        }
    }

    private static Object get(Object target, Class<?> owner, String name) {
        try {
            var field = owner.getDeclaredField(name);
            field.setAccessible(true);
            return field.get(target);
        } catch (Exception error) {
            throw new RuntimeException(error);
        }
    }

    private static com.google.gson.JsonElement blockArray(BlockPos position) {
        if (position == null) {
            return JsonNull.INSTANCE;
        }

        var result = new JsonArray();
        result.add(position.getX());
        result.add(position.getY());
        result.add(position.getZ());
        return result;
    }

    private static JsonArray vecArray(net.minecraft.world.phys.Vec3 vector) {
        var result = new JsonArray();
        result.add(vector.x);
        result.add(vector.y);
        result.add(vector.z);
        return result;
    }

    private static net.minecraft.world.phys.Vec3 vec(JsonArray coordinates) {
        return new net.minecraft.world.phys.Vec3(coordinates.get(0).getAsDouble(), coordinates.get(1).getAsDouble(),
            coordinates.get(2).getAsDouble());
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

                    // A water layer up to waterBelow, over and under the floor, with air above it.
                    if (input.has("waterBelow") && block == Blocks.AIR && y <= input.get("waterBelow").getAsInt()) {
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

        forgetPathTypes(level);
        settleLight(level);
    }

    // The level caches each block's path type, and only a block update in a block-ticking chunk forgets it. The
    // prepared chunks aren't ticking, so without this a case would read the path types an earlier case left.
    private static void forgetPathTypes(ServerLevel level) {
        var cache = level.getPathTypeCache();
        for (int x = -16; x <= 24; x++) {
            for (int z = -16; z <= 24; z++) {
                for (int y = 56; y <= 80; y++) {
                    cache.invalidate(new BlockPos(x, y, z));
                }
            }
        }
    }

    // The server light engine applies block changes on its own executor. Waiting for every queued task around the
    // prepared area means each case reads fully propagated light, so a re-capture records the same readings.
    private static void settleLight(ServerLevel level) {
        var engine = level.getChunkSource().getLightEngine();
        var pending = new ArrayList<java.util.concurrent.CompletableFuture<?>>();
        for (int x = -2; x <= 2; x++) {
            for (int z = -2; z <= 2; z++) {
                pending.add(engine.waitForPendingTasks(x, z));
            }
        }

        var all = java.util.concurrent.CompletableFuture.allOf(
            pending.toArray(new java.util.concurrent.CompletableFuture<?>[0]));
        long deadline = System.nanoTime() + 60_000_000_000L;
        while (!all.isDone()) {
            if (System.nanoTime() > deadline) {
                throw new IllegalStateException("Light updates did not finish");
            }

            engine.tryScheduleUpdate();
            java.util.concurrent.locks.LockSupport.parkNanos(200_000);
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
