import com.google.gson.GsonBuilder;
import com.mojang.datafixers.util.Pair;
import com.google.common.collect.ImmutableList;
import net.minecraft.nbt.CompoundTag;
import net.minecraft.nbt.NbtOps;
import net.minecraft.world.entity.LivingEntity;
import net.minecraft.world.entity.ai.ActivityData;
import net.minecraft.world.entity.ai.Brain;
import net.minecraft.world.entity.ai.behavior.AnimalMakeLove;
import net.minecraft.world.entity.ai.behavior.AnimalPanic;
import net.minecraft.world.entity.ai.behavior.Behavior;
import net.minecraft.world.entity.ai.behavior.BehaviorControl;
import net.minecraft.world.entity.ai.behavior.CrossbowAttack;
import net.minecraft.world.entity.ai.behavior.DoNothing;
import net.minecraft.world.entity.ai.behavior.GateBehavior;
import net.minecraft.world.entity.ai.behavior.InsideBrownianWalk;
import net.minecraft.world.entity.ai.behavior.JumpOnBed;
import net.minecraft.world.entity.ai.behavior.LongJumpToPreferredBlock;
import net.minecraft.world.entity.ai.behavior.LongJumpToRandomPos;
import net.minecraft.world.entity.ai.behavior.SetEntityLookTargetSometimes;
import net.minecraft.world.entity.ai.behavior.ShufflingList;
import net.minecraft.world.entity.ai.behavior.TransportItemsBetweenContainers;
import net.minecraft.world.entity.ai.behavior.WorkAtPoi;
import net.minecraft.world.entity.ai.behavior.declarative.BehaviorBuilder;
import net.minecraft.world.entity.ai.memory.MemoryModuleType;
import net.minecraft.world.entity.ai.memory.MemoryStatus;
import net.minecraft.world.entity.ai.village.poi.PoiManager;
import net.minecraft.world.entity.ai.village.poi.PoiSection;
import net.minecraft.world.entity.ai.village.poi.PoiType;
import net.minecraft.world.entity.ai.village.poi.PoiTypes;
import com.google.gson.JsonArray;
import com.google.gson.JsonElement;
import com.google.gson.JsonNull;
import com.google.gson.JsonObject;
import com.google.gson.JsonParser;
import java.nio.file.Files;
import java.nio.file.Path;
import java.nio.file.StandardCopyOption;
import java.util.ArrayList;
import java.util.Collections;
import java.util.IdentityHashMap;
import java.util.LinkedHashMap;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Map;
import java.util.Optional;
import java.util.Random;
import java.util.Set;
import java.util.UUID;
import java.util.concurrent.CompletableFuture;
import java.util.concurrent.atomic.AtomicLong;
import java.util.concurrent.locks.LockSupport;
import java.util.function.Predicate;
import java.util.stream.Collectors;
import java.util.stream.Stream;
import net.minecraft.core.BlockPos;
import net.minecraft.core.Direction;
import net.minecraft.core.GlobalPos;
import net.minecraft.core.Holder;
import net.minecraft.core.SectionPos;
import net.minecraft.core.component.DataComponents;
import net.minecraft.core.registries.BuiltInRegistries;
import net.minecraft.core.registries.Registries;
import net.minecraft.network.chat.Component;
import net.minecraft.resources.Identifier;
import net.minecraft.resources.ResourceKey;
import net.minecraft.server.MinecraftServer;
import net.minecraft.server.level.ServerLevel;
import net.minecraft.server.level.ServerPlayer;
import net.minecraft.util.RandomSource;
import net.minecraft.world.Difficulty;
import net.minecraft.world.InteractionHand;
import net.minecraft.world.clock.WorldClocks;
import net.minecraft.world.entity.Entity;
import net.minecraft.world.entity.EntitySpawnReason;
import net.minecraft.world.entity.EntityType;
import net.minecraft.world.entity.EntityTypes;
import net.minecraft.world.entity.EquipmentSlot;
import net.minecraft.world.entity.ExperienceOrb;
import net.minecraft.world.entity.Mob;
import net.minecraft.world.entity.player.Player;
import net.minecraft.world.entity.ai.attributes.Attributes;
import net.minecraft.world.entity.ai.goal.GoalSelector;
import net.minecraft.world.entity.animal.allay.Allay;
import net.minecraft.world.entity.animal.equine.AbstractHorse;
import net.minecraft.world.entity.animal.frog.Frog;
import net.minecraft.world.entity.animal.frog.ShootTongue;
import net.minecraft.world.entity.animal.frog.Tadpole;
import net.minecraft.world.entity.animal.goat.Goat;
import net.minecraft.world.entity.animal.sniffer.Sniffer;
import net.minecraft.world.entity.animal.golem.CopperGolem;
import net.minecraft.world.entity.animal.happyghast.HappyGhast;
import net.minecraft.world.entity.item.ItemEntity;
import net.minecraft.world.entity.schedule.Activity;
import net.minecraft.world.entity.monster.cubemob.AbstractCubeMob;
import net.minecraft.world.entity.monster.piglin.AbstractPiglin;
import net.minecraft.world.entity.monster.piglin.Piglin;
import net.minecraft.world.entity.monster.piglin.PiglinBrute;
import net.minecraft.world.entity.monster.hoglin.Hoglin;
import net.minecraft.world.entity.monster.Zoglin;
import net.minecraft.world.entity.monster.breeze.Breeze;
import net.minecraft.world.entity.monster.warden.Warden;
import net.minecraft.world.entity.npc.villager.Villager;
import net.minecraft.world.RandomSequence;
import net.minecraft.world.effect.MobEffectInstance;
import net.minecraft.world.effect.MobEffects;
import net.minecraft.world.item.enchantment.Enchantments;
import net.minecraft.world.entity.monster.zombie.ZombifiedPiglin;
import net.minecraft.world.entity.projectile.Projectile;
import net.minecraft.world.entity.projectile.arrow.AbstractArrow;
import net.minecraft.world.entity.projectile.arrow.Arrow;
import net.minecraft.world.item.ItemStack;
import net.minecraft.world.item.Items;
import net.minecraft.world.item.component.AttackRange;
import net.minecraft.world.item.component.KineticWeapon;
import net.minecraft.world.item.trading.ItemCost;
import net.minecraft.world.item.trading.MerchantOffer;
import net.minecraft.world.item.trading.MerchantOffers;
import net.minecraft.world.level.BlockEventData;
import net.minecraft.world.level.ChunkPos;
import net.minecraft.world.level.chunk.storage.RegionStorageInfo;
import net.minecraft.world.level.chunk.storage.SimpleRegionStorage;
import net.minecraft.world.level.block.Block;
import net.minecraft.world.level.block.BedBlock;
import net.minecraft.world.level.block.Blocks;
import net.minecraft.world.level.block.ChestBlock;
import net.minecraft.world.level.block.DoorBlock;
import net.minecraft.world.level.block.WeatheringCopper.WeatherState;
import net.minecraft.world.level.block.entity.BlockEntity;
import net.minecraft.world.level.block.entity.ChestBlockEntity;
import net.minecraft.world.level.block.entity.CopperGolemStatueBlockEntity;
import net.minecraft.world.level.block.state.properties.ChestType;
import net.minecraft.world.level.block.state.properties.DoorHingeSide;
import net.minecraft.world.level.block.state.properties.DoubleBlockHalf;
import net.minecraft.world.level.gamerules.GameRules;
import net.minecraft.world.level.entity.EntityTickList;
import net.minecraft.world.level.entity.PersistentEntitySectionManager;
import net.minecraft.world.level.entity.Visibility;
import net.minecraft.world.level.gameevent.BlockPositionSource;
import net.minecraft.world.level.gameevent.GameEvent;
import net.minecraft.world.level.gameevent.GameEventListener;
import net.minecraft.world.level.gameevent.PositionSource;
import net.minecraft.world.level.levelgen.LegacyRandomSource;
import net.minecraft.world.level.levelgen.Xoroshiro128PlusPlus;
import net.minecraft.world.level.levelgen.structure.BoundingBox;
import net.minecraft.world.level.storage.TagValueInput;
import net.minecraft.world.level.storage.TagValueOutput;
import net.minecraft.world.level.storage.ValueInput;
import net.minecraft.world.phys.BlockHitResult;
import net.minecraft.world.phys.EntityHitResult;
import net.minecraft.world.phys.HitResult;
import net.minecraft.world.phys.Vec3;

/** Native entity ticks in a fixed block view. No replacement goal, control, navigation or travel code. */
public final class MobAiTickFixtures {
    private static final java.util.List<ChunkPos> ARENA_CHUNKS = ChunkPos.rangeClosed(new ChunkPos(0, 0), 2).toList();
    private static final ThreadLocal<WorldMobTicks.PiglinCapture> PIGLIN_BIRTH_CAPTURE = new ThreadLocal<>();
    private static final ThreadLocal<TickRandom> SNIFFER_CONSTRUCTION_RANDOM = new ThreadLocal<>();
    private static final ThreadLocal<WorldMobTicks.SnifferCapture> SNIFFER_TICK_CAPTURE = new ThreadLocal<>();

    private static MinecraftServer server;

    public static RandomSource captureEntityRandom(EntityType<?> type) {
        var villager = VillagerPoiCapture.ACTIVE.get();
        if (villager != null) {
            return villager.entityRandom(type);
        }

        var warden = WardenCapture.ACTIVE.get();
        if (warden != null) {
            return warden.entityRandom(type);
        }

        var breeze = BreezeCapture.ACTIVE.get();
        if (breeze != null) {
            return breeze.entityRandom(type);
        }

        var snifferRandom = SNIFFER_CONSTRUCTION_RANDOM.get();
        if (type == EntityTypes.SNIFFER && snifferRandom != null) {
            return snifferRandom;
        }

        if (type == EntityTypes.ITEM || type == EntityTypes.EXPERIENCE_ORB) {
            var snifferCapture = SNIFFER_TICK_CAPTURE.get();
            if (snifferCapture != null) {
                return snifferCapture.dropRandom();
            }
        }

        var capture = PIGLIN_BIRTH_CAPTURE.get();
        return capture == null ? RandomSource.create() : capture.birthRandom(type);
    }

    public static void captureProjectileHit(Projectile projectile, HitResult hit) {
        var breeze = BreezeCapture.ACTIVE.get();
        if (breeze != null) {
            breeze.projectileHit(projectile, hit);
        }

        var capture = PIGLIN_BIRTH_CAPTURE.get();
        if (capture != null) {
            capture.projectileHit(projectile, hit);
        }
    }

    public static RandomSource captureDanceRandom(long gameTime, LivingEntity body) {
        var capture = PIGLIN_BIRTH_CAPTURE.get();
        return capture == null ? RandomSource.createThreadLocalInstance(gameTime)
            : capture.danceRandom(gameTime, body);
    }

    public static void main(String[] args) throws Exception {
        var fixture = Path.of(args[0]);
        var fixtureInput = Files.readString(fixture);
        var root = JsonParser.parseString(fixtureInput).getAsJsonObject();
        try {
            if (args.length > 2 && !args[2].isBlank()) {
                throw new IllegalArgumentException("Whole tick captures must refresh all scenarios");
            }

            // A fixture names its scenarios under one key or both; a misspelt key must not pass as an empty capture.
            if (!hasArray(root, "scenarios") && !hasArray(root, "brainScenarios")
                && !hasArray(root, "brainMobScenarios") && !hasArray(root, "worldMobScenarios")) {
                throw new IllegalArgumentException(fixture
                    + " has no scenarios, brainScenarios, brainMobScenarios or worldMobScenarios array");
            }

            startServer();
            server.submit(() -> {
                var level = server.overworld();
                prepareArenaChunks(level);
                server.getCommands().performPrefixedCommand(server.createCommandSourceStack(), "time set midnight");
                level.updateSkyBrightness();
                if (root.has("scenarios")) {
                    for (var entry : root.getAsJsonArray("scenarios")) {
                        capture(level, root, entry.getAsJsonObject());
                    }
                }

                if (root.has("brainScenarios")) {
                    for (var entry : root.getAsJsonArray("brainScenarios")) {
                        BrainTicks.capture(level, root, entry.getAsJsonObject());
                    }
                }

                if (root.has("brainMobScenarios")) {
                    for (var entry : root.getAsJsonArray("brainMobScenarios")) {
                        var input = entry.getAsJsonObject();
                        withDifficulty(level, input, () -> BrainMobTicks.capture(level, root, input));
                    }
                }

                if (root.has("worldMobScenarios")) {
                    for (var entry : root.getAsJsonArray("worldMobScenarios")) {
                        var input = entry.getAsJsonObject();

                        withDifficulty(level, input, () -> {
                            if (input.get("mob").getAsString().equals("breeze")) {
                                BreezeCapture.capture(level, root, input);
                            } else if (input.get("mob").getAsString().equals("warden")) {
                                WardenCapture.capture(level, root, input);
                            } else if (input.get("mob").getAsString().equals("villager")) {
                                VillagerPoiCapture.capture(level, root, input);
                            } else {
                                WorldMobTicks.capture(level, root, input);
                            }
                        });
                    }
                }
            }).join();

            root.addProperty("version", server.getServerVersion());
            root.addProperty("jarSha256", args[1]);

            var temporary = Files.createTempFile(fixture.toAbsolutePath().getParent(), "mob-ai-ticks-", ".tmp");
            try {
                var json = renderFixture(root) + "\n";
                var name = fixture.getFileName().toString();
                boolean villagerFixture = name.equals("villager_poi_ticks.json")
                    || isVillagerRest(root) || isVillagerFarm(root) || isVillagerTrade(root);
                if (villagerFixture && fixtureInput.contains("\r\n")) {
                    json = json.replace("\n", "\r\n");
                }
                Files.writeString(temporary, json);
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

    private static boolean isVillagerRest(JsonObject root) {
        return root.has("villagerRest") && root.get("villagerRest").getAsBoolean();
    }

    private static boolean isVillagerFarm(JsonObject root) {
        return root.has("villagerFarm") && root.get("villagerFarm").getAsBoolean();
    }

    private static boolean isVillagerTrade(JsonObject root) {
        return root.has("villagerTrade") && root.get("villagerTrade").getAsBoolean();
    }

    private static String renderFixture(JsonObject root) throws java.io.IOException {
        if (!root.has("inlineShortValues") || !root.get("inlineShortValues").getAsBoolean()) {
            return new GsonBuilder().setPrettyPrinting().serializeNulls().create().toJson(root);
        }

        var output = new java.io.StringWriter();
        var gson = new GsonBuilder().serializeNulls().create();
        var indentedLevels = root.has("indentedLevels") ? root.get("indentedLevels").getAsInt() : Integer.MAX_VALUE;
        try (var writer = gson.newJsonWriter(output)) {
            writer.setIndent("  ");
            writeFixtureValue(writer, gson, root, indentedLevels);
        }

        return output.toString();
    }

    // Keep the rows readable while avoiding several lines per vector, draw pair, or short memory value. A fixture
    // with indentedLevels writes everything nested deeper than that on one line.
    private static void writeFixtureValue(com.google.gson.stream.JsonWriter writer, com.google.gson.Gson gson,
        com.google.gson.JsonElement value, int indentedLevels) throws java.io.IOException {
        if (indentedLevels == 0) {
            writer.jsonValue(gson.toJson(value));
        } else if (value.isJsonArray()) {
            var array = value.getAsJsonArray();
            if (array.size() <= 8) {
                var shortValue = gson.toJson(array);
                if (shortValue.length() <= 100) {
                    writer.jsonValue(shortValue);
                    return;
                }
            }

            writer.beginArray();
            for (var child : array) {
                writeFixtureValue(writer, gson, child, indentedLevels - 1);
            }

            writer.endArray();
        } else if (value.isJsonObject()) {
            var object = value.getAsJsonObject();
            if (object.size() <= 8) {
                var shortValue = gson.toJson(object);
                if (shortValue.length() <= 100) {
                    writer.jsonValue(shortValue);
                    return;
                }
            }

            writer.beginObject();
            for (var entry : object.entrySet()) {
                writer.name(entry.getKey());
                writeFixtureValue(writer, gson, entry.getValue(), indentedLevels - 1);
            }

            writer.endObject();
        } else {
            gson.toJson(value, writer);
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
        String farmStream;
        String gateActivity;
        net.minecraft.world.entity.ai.behavior.ShufflingList<?> gateChildren;
        java.util.List<?> initialGateOrder;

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
            if (farmStream != null) {
                VillagerPoiCapture.ACTIVE.get().farm.draw(farmStream, draw);
            }
            return value;
        }

        int peek() {
            long state = ((AtomicLong)get(this, "seed")).get();
            return new java.util.Random(state ^ 0x5DEECE66DL).nextInt();
        }
    }

    /**
     * Receives native packets without a socket or player tick. The shared capture records sound and entity events.
     * Scenario-specific listeners can record additional packets, such as sniffer level events and particles.
     */
    private static final class TickListener extends net.minecraft.server.network.ServerGamePacketListenerImpl {
        JsonArray sounds = new JsonArray();
        JsonArray events = new JsonArray();

        // Captured packet IDs and any scenario-specific game events, in observed order.
        JsonArray order = new JsonArray();
        WorldMobTicks.CombatCapture combatCapture;
        WorldMobTicks.SnifferCapture snifferCapture;

        TickListener(net.minecraft.network.Connection connection, ServerPlayer player,
            com.mojang.authlib.GameProfile profile) {
            super(MobAiTickFixtures.server, connection, player,
                net.minecraft.server.network.CommonListenerCookie.createInitial(profile, false));
        }

        @Override
        public void send(net.minecraft.network.protocol.Packet<?> packet) {
            var breeze = BreezeCapture.ACTIVE.get();
            if (breeze != null && breeze.listener == this) {
                breeze.observePacket(packet);
            }

            if (combatCapture != null) {
                combatCapture.observePacket(packet);
            }

            if (snifferCapture != null) {
                snifferCapture.observePacket(packet);
            }

            var villager = VillagerPoiCapture.ACTIVE.get();
            if (villager != null && villager.listener == this) {
                if ((villager.rest || villager.farm != null)
                    && packet instanceof net.minecraft.network.protocol.game.ClientboundLevelEventPacket event) {
                    villager.observeLevelEvent(event);
                }
                if (villager.farm != null
                    && packet instanceof net.minecraft.network.protocol.game.ClientboundTakeItemEntityPacket take) {
                    villager.farm.observeTake(take);
                }
                if (villager.trade != null) {
                    villager.trade.observePacket(packet);
                }
            }

            int nextEmission = order.size();
            if (packet instanceof net.minecraft.network.protocol.game.ClientboundSoundPacket sound) {
                sound(sound.getSound().value(), sound.getVolume(), sound.getPitch(), sound.getSeed());
            } else if (packet instanceof net.minecraft.network.protocol.game.ClientboundSoundEntityPacket sound) {
                sound(sound.getSound().value(), sound.getVolume(), sound.getPitch(), sound.getSeed());
            } else if (packet instanceof net.minecraft.network.protocol.game.ClientboundEntityEventPacket event) {
                var row = new JsonArray();
                row.add((Number)get(event, "entityId"));
                row.add(event.getEventId());
                events.add(row);
                order.add("event:" + event.getEventId());
            }
            if (villager != null && villager.farm != null && villager.listener == this
                && order.size() > nextEmission) {
                villager.farm.emit(order.get(nextEmission).getAsString());
            }
        }

        private void sound(net.minecraft.sounds.SoundEvent sound, float volume, float pitch, long seed) {
            var row = new JsonObject();
            row.addProperty("id", sound.location().toString());
            row.addProperty("volume", volume);
            row.addProperty("pitch", pitch);
            row.addProperty("seed", seed);
            sounds.add(row);
            order.add("sound:" + sound.location());
        }
    }

    // Reads the synchronous placement event and its already-queued block tick in the loaded arena.
    private static final class FrogspawnEvents implements GameEventListener {
        private final BlockPositionSource source;
        private JsonArray events = new JsonArray();

        FrogspawnEvents(BlockPos at) {
            source = new BlockPositionSource(at);
        }

        @Override
        public BlockPositionSource getListenerSource() {
            return source;
        }

        @Override
        public int getListenerRadius() {
            return 16;
        }

        @Override
        public boolean handleGameEvent(ServerLevel level, net.minecraft.core.Holder<GameEvent> event,
            GameEvent.Context context, Vec3 position) {
            if (event != GameEvent.BLOCK_PLACE || context.affectedState() == null
                || !context.affectedState().is(Blocks.FROGSPAWN)) {
                return false;
            }

            var pos = BlockPos.containing(position);
            var chunk = level.getChunkAt(pos);
            var ticks = (net.minecraft.world.ticks.LevelChunkTicks<?>)chunk.getBlockTicks();
            var hatch = ticks.getAll().filter(tick -> tick.pos().equals(pos) && tick.type() == Blocks.FROGSPAWN)
                .findFirst().orElseThrow();

            var row = new JsonObject();
            row.addProperty("event", event.unwrapKey().orElseThrow().identifier().toString());
            row.addProperty("source", context.sourceEntity().getId());
            row.addProperty("block", level.getBlockState(pos).toString());
            row.add("position", vector(pos.getX(), pos.getY(), pos.getZ()));
            row.addProperty("hatchDelay", hatch.triggerTick() - level.getGameTime());
            events.add(row);

            return true;
        }
    }

    /**
     * Native brain ticks of a test brain: vanilla's Brain, Behavior, OneShot (BehaviorBuilder), GateBehavior and
     * Sensor machinery with small test behaviours and sensors, hosted by a cow whose own brain it replaces. Only the
     * brain ticks, as a brain mob's customServerAiStep ticks it; the cow itself doesn't.
     */

    private static final class BrainTicks {
        private static final java.util.List<net.minecraft.world.entity.ai.memory.MemoryModuleType<?>> OBSERVED =
            java.util.List.of(
                MemoryModuleType.HEARD_BELL_TIME, MemoryModuleType.LAST_SLEPT, MemoryModuleType.IS_PANICKING,
                MemoryModuleType.HAS_HUNTING_COOLDOWN, MemoryModuleType.HUNTED_RECENTLY, MemoryModuleType.ANGRY_AT,
                MemoryModuleType.HOME, MemoryModuleType.NEAREST_PLAYERS, MemoryModuleType.GAZE_COOLDOWN_TICKS,
                MemoryModuleType.TEMPTATION_COOLDOWN_TICKS, MemoryModuleType.PLAY_DEAD_TICKS,
                MemoryModuleType.ATTACK_COOLING_DOWN, MemoryModuleType.UNIVERSAL_ANGER, MemoryModuleType.IS_IN_WATER,
                MemoryModuleType.BREEZE_JUMP_TARGET, MemoryModuleType.IS_PREGNANT, MemoryModuleType.DANCING,
                MemoryModuleType.VISIBLE_ADULT_PIGLIN_COUNT, MemoryModuleType.VISIBLE_ADULT_HOGLIN_COUNT);

        private final Map<Object, String> names = new java.util.HashMap<>();
        private final java.util.LinkedHashMap<String, GateBehavior<LivingEntity>> gates =
            new java.util.LinkedHashMap<>();

        static void capture(ServerLevel level, JsonObject root, JsonObject input) {
            System.out.println("Capturing brain ticks: " + input.get("name").getAsString());
            var type = BuiltInRegistries.ENTITY_TYPE.getValue(
                Identifier.parse("minecraft:" + input.get("mob").getAsString()));
            var mob = (Mob)type.create(level, EntitySpawnReason.COMMAND);
            mob.setId(root.get("entityId").getAsInt());
            mob.setPos(0.5, 64, 0.5);
            var profile = new com.mojang.authlib.GameProfile(new UUID(0, 1), "tick-player");
            var player = new ServerPlayer(server, level, profile,
                net.minecraft.server.level.ClientInformation.createDefault());
            player.setId(root.get("playerId").getAsInt());
            player.setPos(6.5, 64, 0.5);

            // The three streams: the mob's (sensor delays and the behaviours' own checks), the level's (run times)
            // and each shuffled gate's own.
            var random = new TickRandom(input.get("seed").getAsLong());
            set(mob, "random", random);
            var levelRandom = new TickRandom(input.get("levelSeed").getAsLong());
            var originalLevelRandom = get(level, "random");
            set(level, "random", levelRandom);
            var gateSeed = input.get("gateSeed").getAsLong();

            random.draws = new JsonArray();
            var test = new BrainTicks();
            var brain = test.build(mob, Brain.Packed.EMPTY, gateSeed);
            var buildDraws = random.draws;
            var observations = new JsonArray();
            for (int tick = 1; tick <= input.get("ticks").getAsInt(); tick++) {
                random.draws = new JsonArray();
                levelRandom.draws = new JsonArray();
                for (var gate : test.gates.values()) {
                    ((TickRandom)gateRandom(gate)).draws = new JsonArray();
                }

                setTime(level, root.get("startGameTime").getAsLong() + tick);
                String saved = null;
                for (var entry : input.getAsJsonArray("actions")) {
                    var action = entry.getAsJsonObject();
                    if (action.get("tick").getAsInt() != tick) {
                        continue;
                    }

                    var kind = action.get("kind").getAsString();
                    if (kind.equals("save")) {
                        saved = save(brain);
                    } else if (kind.equals("reload")) {
                        var packed = Brain.Packed.CODEC.parse(NbtOps.INSTANCE, pack(brain)).getOrThrow();
                        var gateDraws = new java.util.LinkedHashMap<String, JsonArray>();
                        test.gates.forEach((name, gate) -> gateDraws.put(name, ((TickRandom)gateRandom(gate)).draws));

                        test = new BrainTicks();
                        brain = test.build(mob, packed, gateSeed);

                        for (var gate : test.gates.entrySet()) {
                            ((TickRandom)gateRandom(gate.getValue())).draws = gateDraws.get(gate.getKey());
                        }
                    } else {
                        act(brain, player, kind);
                    }
                }

                brain.tick(level, mob);
                brain.setActiveActivityToFirstValid(java.util.List.of(
                    net.minecraft.world.entity.schedule.Activity.PANIC,
                    net.minecraft.world.entity.schedule.Activity.IDLE));

                var row = test.observe(brain);
                row.addProperty("tick", tick);
                row.add("mobDraws", random.draws);
                row.addProperty("nextMob", random.peek());
                row.add("levelDraws", levelRandom.draws);
                row.addProperty("nextLevel", levelRandom.peek());
                var gateDraws = new JsonObject();
                for (var gate : test.gates.entrySet()) {
                    var gateRandom = (TickRandom)gateRandom(gate.getValue());
                    var draws = new JsonObject();
                    draws.add("draws", gateRandom.draws);
                    draws.addProperty("next", gateRandom.peek());
                    gateDraws.add(gate.getKey(), draws);
                }

                row.add("gates", gateDraws);
                if (saved != null) {
                    row.addProperty("saved", saved);
                }

                observations.add(row);
            }

            input.add("buildDraws", buildDraws);
            input.add("observations", observations);
            set(level, "random", originalLevelRandom);
            mob.discard();
        }

        private static void act(Brain<?> brain, ServerPlayer player, String kind) {
            switch (kind) {
                case "panic_long" -> brain.setMemoryWithExpiry(MemoryModuleType.IS_PANICKING, true, 10);
                case "panic_short" -> brain.setMemoryWithExpiry(MemoryModuleType.IS_PANICKING, true, 4);
                case "ttl0" -> brain.setMemoryWithExpiry(MemoryModuleType.HAS_HUNTING_COOLDOWN, true, 0);
                case "ttl1" -> brain.setMemoryWithExpiry(MemoryModuleType.HUNTED_RECENTLY, true, 1);

                case "permanent" -> {
                    brain.setMemory(MemoryModuleType.ANGRY_AT, player.getUUID());
                    brain.setMemory(MemoryModuleType.HOME, net.minecraft.core.GlobalPos.of(
                        net.minecraft.world.level.Level.OVERWORLD, new BlockPos(1, 64, 2)));
                    brain.setMemory(MemoryModuleType.IS_IN_WATER, net.minecraft.util.Unit.INSTANCE);
                    brain.setMemoryWithExpiry(MemoryModuleType.BREEZE_JUMP_TARGET, new BlockPos(3, 64, -4), 100);
                }

                case "cooldown" -> brain.setMemory(MemoryModuleType.TEMPTATION_COOLDOWN_TICKS, 3);
                case "players" -> brain.setMemory(
                    MemoryModuleType.NEAREST_PLAYERS,
                    java.util.List.<net.minecraft.world.entity.player.Player>of(player));
                case "players_empty" -> brain.setMemory(
                    MemoryModuleType.NEAREST_PLAYERS, java.util.List.<net.minecraft.world.entity.player.Player>of());

                case "unregistered" -> brain.setMemory(MemoryModuleType.UNIVERSAL_ANGER, true);
                case "cooling" -> brain.setMemory(MemoryModuleType.ATTACK_COOLING_DOWN, true);
                case "switch" -> brain.setMemoryWithExpiry(MemoryModuleType.DANCING, true, 1);
                default -> throw new IllegalArgumentException("Unknown brain action " + kind);
            }
        }

        @SuppressWarnings({"unchecked", "rawtypes"})
        private Brain<LivingEntity> build(Mob mob, Brain.Packed packed, long gateSeed) {
            var sensors = java.util.List.of(
                sensorType(() -> new TestSensor(20, java.util.Set.of(MemoryModuleType.HEARD_BELL_TIME,
                    MemoryModuleType.NEAREST_PLAYERS, MemoryModuleType.HAS_HUNTING_COOLDOWN,
                    MemoryModuleType.HUNTED_RECENTLY, MemoryModuleType.ANGRY_AT, MemoryModuleType.BREEZE_JUMP_TARGET),
                    MemoryModuleType.HEARD_BELL_TIME)),
                sensorType(() -> new TestSensor(40, java.util.Set.of(MemoryModuleType.LAST_SLEPT),
                    MemoryModuleType.LAST_SLEPT)),
                sensorType(() -> new TestSensor(
                    7,
                    java.util.Set.of(MemoryModuleType.IS_PANICKING, MemoryModuleType.HOME),
                    null)));

            var countDown = name("count_down", BehaviorBuilder.<LivingEntity>create(i -> i.group(
                    i.present(MemoryModuleType.TEMPTATION_COOLDOWN_TICKS),
                    i.absent(MemoryModuleType.ATTACK_COOLING_DOWN),
                    i.registered(MemoryModuleType.IS_IN_WATER))
                .apply(i, (cooldown, cooling, water) -> (level, body, time) -> {
                    int left = i.get(cooldown);
                    if (left <= 0) {
                        cooldown.erase();
                    } else {
                        cooldown.set(left - 1);
                    }

                    return true;
                })));

            var count = name("timed_a", new TestTimed(
                Map.of(MemoryModuleType.LAST_SLEPT, MemoryStatus.VALUE_PRESENT,
                    MemoryModuleType.GAZE_COOLDOWN_TICKS, MemoryStatus.REGISTERED),
                5, 10, true, null, null, body -> {
                    var brain = body.getBrain();
                    var ticks = brain.getMemory(MemoryModuleType.GAZE_COOLDOWN_TICKS).orElse(0);
                    brain.setMemory(MemoryModuleType.GAZE_COOLDOWN_TICKS, ticks + 1);
                }));

            var hold = name("timed_b", new TestTimed(
                Map.of(MemoryModuleType.HEARD_BELL_TIME, MemoryStatus.VALUE_PRESENT), 20, 20, true, null, null, null));
            var picky = name("picky", new TestTimed(
                Map.of(), 3, 3, false, body -> body.getRandom().nextInt(4) == 0, null, null));

            var failing = gate("failing_gate", new GateBehavior<LivingEntity>(
                Map.of(), java.util.Set.of(MemoryModuleType.ATTACK_COOLING_DOWN),
                GateBehavior.OrderPolicy.SHUFFLED, GateBehavior.RunningPolicy.RUN_ONE,
                java.util.List.of(
                    Pair.of(pregnant(), 1),
                    Pair.of(pregnant(), 2),
                    Pair.of(pregnant(), 3))), gateSeed);

            var ordered = gate("ordered_gate", new GateBehavior<LivingEntity>(
                Map.of(MemoryModuleType.HOME, MemoryStatus.VALUE_PRESENT), java.util.Set.of(),
                GateBehavior.OrderPolicy.ORDERED, GateBehavior.RunningPolicy.TRY_ALL,
                java.util.List.of(
                    Pair.of(new TestTimed(Map.of(), 2, 4, true, null, null, null), 1),
                    Pair.of(new TestTimed(Map.of(), 1, 1, false, null, null, null), 1))), gateSeed + 1);

            // Shuffled run-one, every child able to start: the weighted order alone picks which one does, and it
            // writes its index.
            var weighted = gate("weighted_gate", new GateBehavior<LivingEntity>(
                Map.of(), java.util.Set.of(),
                GateBehavior.OrderPolicy.SHUFFLED, GateBehavior.RunningPolicy.RUN_ONE,
                java.util.List.of(
                    Pair.of(counted(1), 1),
                    Pair.of(counted(2), 2),
                    Pair.of(counted(3), 3))), gateSeed + 2);
            var idleWait = name("idle_wait", new TestTimed(Map.of(), 10, 30, true, null, null, null));

            // Switches to rest as it starts; the next idle behaviour of its priority still tries to start, and records
            // whether rest was already active then (1) or not (0), so the two behaviours' order shows.
            var switcher = name("switcher", new TestTimed(
                Map.of(MemoryModuleType.DANCING, MemoryStatus.VALUE_PRESENT), 1, 1, false, null,
                body -> body.getBrain().setActiveActivityIfPossible(net.minecraft.world.entity.schedule.Activity.REST),
                null));
            var afterSwitch = name("after_switch", new TestTimed(
                Map.of(MemoryModuleType.DANCING, MemoryStatus.VALUE_PRESENT,
                    MemoryModuleType.VISIBLE_ADULT_HOGLIN_COUNT, MemoryStatus.REGISTERED), 1, 1, false, null,
                body -> body.getBrain().setMemory(MemoryModuleType.VISIBLE_ADULT_HOGLIN_COUNT,
                    body.getBrain().isActive(net.minecraft.world.entity.schedule.Activity.REST) ? 1 : 0),
                null));

            var restWait = name("rest_wait", new TestTimed(Map.of(), 2, 2, true, null, null, null));
            var panicStart = name("panic_start", new TestTimed(
                Map.of(MemoryModuleType.IS_PANICKING, MemoryStatus.VALUE_PRESENT), 4, 8, false, null,
                body -> body.getBrain().setMemory(MemoryModuleType.PLAY_DEAD_TICKS, 7), null) {
                @Override
                protected boolean canStillUse(ServerLevel level, LivingEntity body, long timestamp) {
                    return body.getBrain().hasMemoryValue(MemoryModuleType.IS_PANICKING);
                }
            });

            // Registers play_dead_ticks, so leaving panic erases a present exit memory.
            var panicHold = name("panic_hold", new TestTimed(
                Map.of(MemoryModuleType.PLAY_DEAD_TICKS, MemoryStatus.REGISTERED), 3, 3, true, null, null, null));

            var activities = java.util.List.of(
                new ActivityData<LivingEntity>(net.minecraft.world.entity.schedule.Activity.CORE,
                    ImmutableList.of(Pair.of(0, countDown), Pair.of(1, count), Pair.of(1, hold), Pair.of(2, picky),
                        Pair.of(3, failing), Pair.of(4, ordered), Pair.of(5, weighted)),
                    java.util.Set.of(), java.util.Set.of()),
                new ActivityData<LivingEntity>(net.minecraft.world.entity.schedule.Activity.IDLE,
                    ImmutableList.of(Pair.of(1, idleWait), Pair.of(2, switcher), Pair.of(2, afterSwitch)),
                    java.util.Set.of(), java.util.Set.of()),
                new ActivityData<LivingEntity>(net.minecraft.world.entity.schedule.Activity.REST,
                    ImmutableList.of(Pair.of(3, restWait)), java.util.Set.of(), java.util.Set.of()),
                new ActivityData<LivingEntity>(net.minecraft.world.entity.schedule.Activity.PANIC,
                    ImmutableList.of(Pair.of(0, panicStart), Pair.of(1, panicHold)),
                    java.util.Set.of(Pair.of(MemoryModuleType.IS_PANICKING, MemoryStatus.VALUE_PRESENT)),
                    java.util.Set.of(MemoryModuleType.IS_PANICKING, MemoryModuleType.PLAY_DEAD_TICKS)));

            var provider = Brain.provider(java.util.List.of(), (java.util.List)sensors,
                (Brain.ActivitySupplier)body -> activities);
            var brain = (Brain<LivingEntity>)provider.makeBrain(mob, packed);
            set(mob, "brain", brain);

            return brain;
        }

        private static TestTimed pregnant() {
            return new TestTimed(Map.of(MemoryModuleType.IS_PREGNANT, MemoryStatus.VALUE_PRESENT), 1, 1, false,
                null, null, null);
        }

        private static TestTimed counted(int index) {
            return new TestTimed(
                Map.of(MemoryModuleType.VISIBLE_ADULT_PIGLIN_COUNT, MemoryStatus.REGISTERED),
                1,
                1,
                false,
                null,
                body -> body.getBrain().setMemory(MemoryModuleType.VISIBLE_ADULT_PIGLIN_COUNT, index),
                null);
        }

        private <T> T name(String name, T behavior) {
            names.put(behavior, name);
            return behavior;
        }

        private GateBehavior<LivingEntity> gate(String name, GateBehavior<LivingEntity> gate, long seed) {
            set(get(gate, "behaviors"), "random", new TickRandom(seed));
            gates.put(name, gate);
            return name(name, gate);
        }

        private static Object gateRandom(GateBehavior<?> gate) {
            return get(get(gate, "behaviors"), "random");
        }

        @SuppressWarnings({"unchecked", "rawtypes"})
        private static net.minecraft.world.entity.ai.sensing.SensorType<?> sensorType(
            java.util.function.Supplier<TestSensor> factory) {
            try {
                var constructor = net.minecraft.world.entity.ai.sensing.SensorType.class
                    .getDeclaredConstructor(java.util.function.Supplier.class);
                constructor.setAccessible(true);
                return constructor.newInstance(factory);
            } catch (ReflectiveOperationException error) {
                throw new RuntimeException(error);
            }
        }

        private static net.minecraft.nbt.Tag pack(Brain<?> brain) {
            return Brain.Packed.CODEC.encodeStart(NbtOps.INSTANCE, brain.pack()).getOrThrow();
        }

        // The Brain compound as base64 of an unnamed root compound in NBT's binary form.
        private static String save(Brain<?> brain) {
            try {
                var packed = (CompoundTag)pack(brain);
                // Vanilla's memory iteration can reverse colliding NBT keys between JVM runs.
                packed.getCompound("memories").ifPresent(memories -> {
                    var ordered = new CompoundTag();
                    memories.keySet().stream().sorted().forEach(key -> ordered.put(key, memories.get(key)));
                    packed.put("memories", ordered);
                });

                var bytes = new java.io.ByteArrayOutputStream();
                net.minecraft.nbt.NbtIo.write(packed, new java.io.DataOutputStream(bytes));
                return java.util.Base64.getEncoder().encodeToString(bytes.toByteArray());
            } catch (java.io.IOException error) {
                throw new RuntimeException(error);
            }
        }

        private JsonObject observe(Brain<?> brain) {
            var row = new JsonObject();
            var activity = brain.getActiveNonCoreActivity();
            row.addProperty(
                "activity",
                activity.map(net.minecraft.world.entity.schedule.Activity::getName).orElse(null));
            var running = new JsonArray();
            for (var behavior : brain.getRunningBehaviors()) {
                running.add(names.get(behavior));
            }

            row.add("running", running);
            var memories = new JsonObject();
            for (var type : OBSERVED) {
                memories.add(BuiltInRegistries.MEMORY_MODULE_TYPE.getKey(type).toString(), memory(brain, type));
            }

            row.add("memories", memories);
            return row;
        }

        private static com.google.gson.JsonElement memory(Brain<?> brain, MemoryModuleType<?> type) {
            if (!brain.checkMemory(type, MemoryStatus.REGISTERED)) {
                return JsonNull.INSTANCE;
            }

            var value = brain.getMemory(type);
            if (value.isEmpty()) {
                return new com.google.gson.JsonPrimitive("absent");
            }

            var result = new JsonObject();
            result.add("value", value(value.get()));
            var ttl = brain.getTimeUntilExpiry(type);
            result.add("ttl", ttl == Long.MAX_VALUE ? JsonNull.INSTANCE : new com.google.gson.JsonPrimitive(ttl));
            return result;
        }

        private static com.google.gson.JsonElement value(Object value) {
            return switch (value) {
                case Boolean flag -> new com.google.gson.JsonPrimitive(flag);
                case Number number -> new com.google.gson.JsonPrimitive(number);
                case UUID uuid -> new com.google.gson.JsonPrimitive(uuid.toString());
                case net.minecraft.util.Unit unit -> new com.google.gson.JsonPrimitive("unit");
                case java.util.Collection<?> collection -> new com.google.gson.JsonPrimitive(collection.size());
                case BlockPos pos -> vector(pos.getX(), pos.getY(), pos.getZ());
                case net.minecraft.core.GlobalPos global -> {
                    var array = vector(global.pos().getX(), global.pos().getY(), global.pos().getZ());
                    array.add(global.dimension().identifier().toString());
                    yield array;
                }
                default -> throw new IllegalArgumentException("Unobserved memory value " + value);
            };
        }
    }

    private static void withDifficulty(ServerLevel level, JsonObject input, Runnable capture) {
        if (!input.has("difficulty")) {
            capture.run();
            return;
        }

        var original = level.getDifficulty();
        server.setDifficulty(Difficulty.byName(input.get("difficulty").getAsString()), true);
        try {
            capture.run();
        } finally {
            server.setDifficulty(original, true);
        }
    }

    /**
     * Native whole-mob ticks of a brain mob in a pool of water. Unlike the goal scenarios, the mob's random is seeded
     * as if before construction: the capture replaces it, then makes the constructor's draws again in the
     * constructor's order (the UUID, the starting yaw, then the brain's sensor delays), recorded as
     * constructionDraws. Spawn finalization runs as /summon runs it (finalizeSpawn with COMMAND), drawing from the
     * seeded level random, recorded as spawnDraws. The player is in the level's entity storage too, as a real
     * player is, so the nearest-living scan and the goals' entity searches find it; it is never ticked.
     */

    private static final class BrainMobTicks {
        private static final java.util.List<MemoryModuleType<?>> OBSERVED = java.util.List.of(
            MemoryModuleType.WALK_TARGET, MemoryModuleType.LOOK_TARGET, MemoryModuleType.PATH,
            MemoryModuleType.CANT_REACH_WALK_TARGET_SINCE, MemoryModuleType.IS_PANICKING, MemoryModuleType.HURT_BY,
            MemoryModuleType.HURT_BY_ENTITY, MemoryModuleType.TEMPTING_PLAYER,
            MemoryModuleType.TEMPTATION_COOLDOWN_TICKS, MemoryModuleType.NEAREST_PLAYERS,
            MemoryModuleType.NEAREST_VISIBLE_PLAYER, MemoryModuleType.NEAREST_LIVING_ENTITIES);

        static void capture(ServerLevel level, JsonObject root, JsonObject input) {
            System.out.println("Capturing brain mob ticks: " + input.get("name").getAsString());
            var observed = withAttackablePlayers(input, OBSERVED);
            buildPool(level);
            var type = BuiltInRegistries.ENTITY_TYPE.getValue(
                Identifier.parse("minecraft:" + input.get("mob").getAsString()));
            var mob = (Mob)type.create(level, EntitySpawnReason.COMMAND);
            mob.setId(root.get("entityId").getAsInt());

            // The constructor's draws, again, from the seeded random: Entity's UUID, LivingEntity's yaw, then the
            // brain LivingEntity's constructor makes.
            var random = new TickRandom(input.get("seed").getAsLong());
            set(mob, "random", random);
            mob.setUUID(net.minecraft.util.Mth.createInsecureUUID(random));
            mob.setYRot(random.nextFloat() * (float)(Math.PI * 2));
            rebuildBrain(mob, Brain.Packed.EMPTY);
            input.add("constructionDraws", random.draws);

            mob.setPos(0.5, 61, 0.5);
            mob.setYRot(0);
            mob.setXRot(0);
            mob.setYHeadRot(0);
            mob.yBodyRot = 0;
            mob.setPersistenceRequired();

            var levelRandom = new TickRandom(input.get("levelSeed").getAsLong());
            var originalLevelRandom = get(level, "random");
            set(level, "random", levelRandom);
            mob.finalizeSpawn(level, level.getCurrentDifficultyAt(mob.blockPosition()), EntitySpawnReason.COMMAND,
                null);
            input.add("spawnDraws", levelRandom.draws);

            var profile = new com.mojang.authlib.GameProfile(new UUID(0, 1), "tick-player");
            var player = new ServerPlayer(server, level, profile,
                net.minecraft.server.level.ClientInformation.createDefault());

            var connection = new net.minecraft.network.Connection(
                net.minecraft.network.protocol.PacketFlow.SERVERBOUND);
            var listener = new TickListener(connection, player, profile);
            player.connection = listener;
            set(player.connection, "clientLoadedTimeoutTimer", 0);

            player.setId(root.get("playerId").getAsInt());
            player.setPos(9.5, 62, 0.5);
            player.setYRot(0);
            player.setXRot(0);

            level.addNewPlayer(player);
            server.getPlayerList().getPlayers().add(player);

            var players = java.util.List.of(player);
            if (input.has("team")) {
                WorldMobTicks.joinTeam(level, mob, players, input.getAsJsonObject("team"));
            }

            var soundRandom = new TickRandom(root.get("soundSeed").getAsLong());
            set(level, "soundSeedGenerator", soundRandom);

            mob.tickCount = 0;
            var observations = new JsonArray();

            for (int tick = 1; tick <= input.get("ticks").getAsInt(); tick++) {
                random.draws = new JsonArray();
                levelRandom.draws = new JsonArray();
                soundRandom.draws = new JsonArray();
                listener.sounds = new JsonArray();

                setTime(level, root.get("startGameTime").getAsLong() + tick);
                String saved = null;

                for (var entry : input.getAsJsonArray("actions")) {
                    var action = entry.getAsJsonObject();
                    if (action.get("tick").getAsInt() != tick) {
                        continue;
                    }

                    var kind = action.get("kind").getAsString();
                    if (kind.equals("reload")) {
                        // Saves the brain and builds it again from the save, as loading the mob would: the sensor
                        // delays are drawn again and running behaviours start over.
                        saved = save(mob.getBrain());
                        var packed = Brain.Packed.CODEC.parse(NbtOps.INSTANCE, pack(mob.getBrain())).getOrThrow();
                        rebuildBrain(mob, packed);
                    } else if (!WorldMobTicks.actOnPlayer(players, action)) {
                        act(level, mob, player, kind);
                    }
                }

                mob.checkDespawn();
                mob.commonTick();
                mob.tick();

                var row = observe(mob, player);
                row.add("brain", observeBrain(mob.getBrain(), observed));
                row.addProperty("tick", tick);

                row.add("randomDraws", random.draws);
                row.addProperty("nextRandom", random.peek());
                row.add("levelDraws", levelRandom.draws);
                row.addProperty("nextLevel", levelRandom.peek());
                row.add("soundRandomDraws", soundRandom.draws);
                row.add("sounds", listener.sounds);

                if (saved != null) {
                    row.addProperty("saved", saved);
                }

                observations.add(row);
            }

            input.add("observations", observations);
            level.removePlayerImmediately(player, Entity.RemovalReason.DISCARDED);
            server.getPlayerList().getPlayers().remove(player);
            set(level, "random", originalLevelRandom);
            mob.discard();
            if (input.has("team")) {
                level.getScoreboard().removePlayerTeam(level.getScoreboard().getPlayerTeam("herd"));
            }
        }

        // A pool 25 blocks across and 6 deep, walled and floored with grass, open to the air above.
        private static void buildPool(ServerLevel level) {
            for (var pos : BlockPos.betweenClosed(new BlockPos(-24, 56, -24), new BlockPos(24, 90, 24))) {
                level.setBlock(pos, poolBlock(pos), 818);
                level.getPathTypeCache().invalidate(pos);
            }
        }

        // Grass below y 60, water to y 65 within 12 blocks of the centre and grass around it, air above.
        private static net.minecraft.world.level.block.state.BlockState poolBlock(BlockPos pos) {
            if (pos.getY() <= 59) {
                return Blocks.GRASS_BLOCK.defaultBlockState();
            }

            if (pos.getY() > 65) {
                return Blocks.AIR.defaultBlockState();
            }

            var inside = Math.abs(pos.getX()) <= 12 && Math.abs(pos.getZ()) <= 12;
            return inside ? Blocks.WATER.defaultBlockState() : Blocks.GRASS_BLOCK.defaultBlockState();
        }

        private static void act(ServerLevel level, Mob mob, ServerPlayer player, String kind) {
            switch (kind) {
                case "slime_ball" -> player.setItemSlot(EquipmentSlot.MAINHAND, new ItemStack(Items.SLIME_BALL));
                case "empty_hand" -> player.setItemSlot(EquipmentSlot.MAINHAND, ItemStack.EMPTY);
                case "hit" -> mob.hurtServer(level, mob.damageSources().playerAttack(player), 1);
                default -> throw new IllegalArgumentException("Unknown brain mob action " + kind);
            }
        }

        private static void rebuildBrain(Mob mob, Brain.Packed packed) {
            try {
                java.lang.reflect.Method make = null;
                for (Class<?> type = mob.getClass(); type != null && make == null; type = type.getSuperclass()) {
                    try {
                        make = type.getDeclaredMethod("makeBrain", Brain.Packed.class);
                    } catch (NoSuchMethodException ignored) {
                        // Look in the superclass.
                    }
                }

                make.setAccessible(true);
                set(mob, "brain", make.invoke(mob, packed));
            } catch (ReflectiveOperationException error) {
                throw new RuntimeException(error);
            }
        }

        private static net.minecraft.nbt.Tag pack(Brain<?> brain) {
            return Brain.Packed.CODEC.encodeStart(NbtOps.INSTANCE, brain.pack()).getOrThrow();
        }

        // The Brain compound as base64 of an unnamed root compound in NBT's binary form.
        private static String save(Brain<?> brain) {
            try {
                var bytes = new java.io.ByteArrayOutputStream();
                net.minecraft.nbt.NbtIo.write((net.minecraft.nbt.CompoundTag)pack(brain),
                    new java.io.DataOutputStream(bytes));
                return java.util.Base64.getEncoder().encodeToString(bytes.toByteArray());
            } catch (java.io.IOException error) {
                throw new RuntimeException(error);
            }
        }

        // The activity, the running behaviours named priority:activity:index in the brain's own order, and the
        // observed memories with their times to live.
        static java.util.List<MemoryModuleType<?>> withAttackablePlayers(
            JsonObject input, java.util.List<MemoryModuleType<?>> observed) {
            if (!input.has("observeAttackablePlayers") || !input.get("observeAttackablePlayers").getAsBoolean()) {
                return observed;
            }

            var extended = new ArrayList<>(observed);
            extended.add(MemoryModuleType.NEAREST_VISIBLE_ATTACKABLE_PLAYER);
            extended.add(MemoryModuleType.NEAREST_VISIBLE_ATTACKABLE_PLAYERS);
            return extended;
        }

        @SuppressWarnings("unchecked")
        static JsonObject observeBrain(Brain<?> brain, java.util.List<MemoryModuleType<?>> observed) {
            var row = new JsonObject();
            var activity = brain.getActiveNonCoreActivity();
            row.addProperty(
                "activity",
                activity.map(net.minecraft.world.entity.schedule.Activity::getName).orElse(null));

            var running = new JsonArray();
            var byPriority = (Map<Integer, Map<net.minecraft.world.entity.schedule.Activity, java.util.Set<?>>>)get(
                brain, "availableBehaviorsByPriority");
            for (var priority : byPriority.entrySet()) {
                for (var activities : priority.getValue().entrySet()) {
                    var index = 0;
                    for (var behavior : activities.getValue()) {
                        var control = (net.minecraft.world.entity.ai.behavior.BehaviorControl<?>)behavior;
                        if (control.getStatus() == Behavior.Status.RUNNING) {
                            running.add(priority.getKey() + ":" + activities.getKey().getName() + ":" + index);
                        }

                        index++;
                    }
                }
            }

            row.add("running", running);
            var memories = new JsonObject();
            for (var type : observed) {
                memories.add(BuiltInRegistries.MEMORY_MODULE_TYPE.getKey(type).toString(), memory(brain, type));
            }

            row.add("memories", memories);
            return row;
        }

        private static com.google.gson.JsonElement memory(Brain<?> brain, MemoryModuleType<?> type) {
            if (!brain.checkMemory(type, MemoryStatus.REGISTERED)) {
                return JsonNull.INSTANCE;
            }

            var value = brain.getMemory(type);
            if (value.isEmpty()) {
                return new com.google.gson.JsonPrimitive("absent");
            }

            var result = new JsonObject();
            result.add("value", value(value.get()));
            var ttl = brain.getTimeUntilExpiry(type);
            result.add("ttl", ttl == Long.MAX_VALUE ? JsonNull.INSTANCE : new com.google.gson.JsonPrimitive(ttl));
            return result;
        }

        private static com.google.gson.JsonElement value(Object value) {
            return switch (value) {
                case Boolean flag -> new com.google.gson.JsonPrimitive(flag);
                case Number number -> new com.google.gson.JsonPrimitive(number);
                case Vec3 point -> vector(point.x, point.y, point.z);
                case Entity entity -> new com.google.gson.JsonPrimitive(entity.getId());
                case UUID uuid -> new com.google.gson.JsonPrimitive(uuid.toString());
                case net.minecraft.util.Unit ignored -> new JsonObject();
                case net.minecraft.world.entity.ai.memory.NearestVisibleLivingEntities snapshot ->
                    value(snapshot.nearbyEntities());
                case java.util.Collection<?> collection -> {
                    var elements = new JsonArray();
                    for (var element : collection) {
                        elements.add(value(element));
                    }

                    yield elements;
                }
                case net.minecraft.world.level.pathfinder.Path path -> {
                    var nodes = new JsonArray();
                    for (int index = 0; index < path.getNodeCount(); index++) {
                        var node = path.getNode(index);
                        nodes.add(vector(node.x, node.y, node.z));
                    }

                    yield nodes;
                }
                case net.minecraft.world.damagesource.DamageSource source -> new com.google.gson.JsonPrimitive(
                    source.typeHolder().unwrapKey().orElseThrow().identifier().toString());
                case net.minecraft.world.entity.ai.memory.WalkTarget walk -> {
                    var target = walk.getTarget().currentPosition();
                    var array = vector(target.x, target.y, target.z);
                    array.add(walk.getSpeedModifier());
                    array.add(walk.getCloseEnoughDist());
                    yield array;
                }
                case net.minecraft.world.entity.ai.behavior.PositionTracker tracker -> {
                    var target = tracker.currentPosition();
                    yield vector(target.x, target.y, target.z);
                }
                default -> throw new IllegalArgumentException("Unobserved memory value " + value);
            };
        }
    }

    /**
     * Captures whole-mob ticks with the mobs registered in the level so sensors can query them. The shared setup
     * reconstructs the constructor's seeded draws (UUID, yaw and sensor delays). Sniffers instead receive the
     * seeded random in their native constructor. The setup finalizes mobs using the seeded level random and the
     * specified spawn reason (COMMAND by default), then seeds their shuffled gates.
     *
     * The capture calls the vanilla per-entity tick steps (despawn check, commonTick, tick and passengers) in
     * manual join order because the capture chunks have no tickets to populate the level's tick list. Players
     * skip their full tick, and player passengers are positioned on their vehicles.
     *
     * Bred children get a seeded random and a rebuilt brain before their next tick. During sniffer mob ticks
     * the construction hook seeds items and XP orbs. The entity counter starts at the scenario's specified value.
     */

    private static final class WorldMobTicks {
        private static final java.util.List<MemoryModuleType<?>> OBSERVED = java.util.List.of(
            MemoryModuleType.WALK_TARGET, MemoryModuleType.LOOK_TARGET, MemoryModuleType.PATH,
            MemoryModuleType.CANT_REACH_WALK_TARGET_SINCE, MemoryModuleType.IS_PANICKING, MemoryModuleType.HURT_BY,
            MemoryModuleType.HURT_BY_ENTITY, MemoryModuleType.TEMPTING_PLAYER,
            MemoryModuleType.TEMPTATION_COOLDOWN_TICKS, MemoryModuleType.GAZE_COOLDOWN_TICKS,
            MemoryModuleType.BREED_TARGET, MemoryModuleType.NEAREST_VISIBLE_ADULT,
            MemoryModuleType.NEAREST_LIVING_ENTITIES);

        // An armadillo's rows also record its danger memory.
        private static final java.util.List<MemoryModuleType<?>> ARMADILLO_OBSERVED = java.util.stream.Stream.concat(
            OBSERVED.stream(), java.util.stream.Stream.of(MemoryModuleType.DANGER_DETECTED_RECENTLY)).toList();

        // A happy ghast's rows add the nearest visible player, which a ghastling follows before an adult.
        private static final java.util.List<MemoryModuleType<?>> GHAST_OBSERVED;

        // A zoglin's rows add its attack target and its attack cooldown.
        private static final java.util.List<MemoryModuleType<?>> ZOGLIN_OBSERVED;

        // A creaking's rows add its attack target, its attack cooldown and the four player memories.
        private static final java.util.List<MemoryModuleType<?>> CREAKING_OBSERVED;

        static {
            var ghastObserved = new ArrayList<MemoryModuleType<?>>(OBSERVED);
            ghastObserved.add(MemoryModuleType.NEAREST_VISIBLE_PLAYER);
            GHAST_OBSERVED = java.util.List.copyOf(ghastObserved);

            var zoglinObserved = new ArrayList<MemoryModuleType<?>>(OBSERVED);
            zoglinObserved.add(MemoryModuleType.ATTACK_TARGET);
            zoglinObserved.add(MemoryModuleType.ATTACK_COOLING_DOWN);
            ZOGLIN_OBSERVED = java.util.List.copyOf(zoglinObserved);

            var creakingObserved = new ArrayList<MemoryModuleType<?>>(zoglinObserved);
            creakingObserved.add(MemoryModuleType.NEAREST_PLAYERS);
            creakingObserved.add(MemoryModuleType.NEAREST_VISIBLE_PLAYER);
            creakingObserved.add(MemoryModuleType.NEAREST_VISIBLE_ATTACKABLE_PLAYER);
            creakingObserved.add(MemoryModuleType.NEAREST_VISIBLE_ATTACKABLE_PLAYERS);
            CREAKING_OBSERVED = java.util.List.copyOf(creakingObserved);
        }

        // An axolotl's rows add every other memory its brain registers but the nearest visible mobs, whose line of
        // sight answers are cached on the first question: asking here would change what the brain sees later.
        private static final java.util.List<MemoryModuleType<?>> AXOLOTL_OBSERVED = java.util.stream.Stream.concat(
            OBSERVED.stream(),
            java.util.stream.Stream.of(
                MemoryModuleType.ATTACK_TARGET, MemoryModuleType.ATTACK_COOLING_DOWN,
                MemoryModuleType.NEAREST_ATTACKABLE, MemoryModuleType.PLAY_DEAD_TICKS,
                MemoryModuleType.HAS_HUNTING_COOLDOWN)).toList();

        private static final java.util.List<MemoryModuleType<?>> GOAT_OBSERVED = java.util.stream.Stream.concat(
            OBSERVED.stream(),
            java.util.stream.Stream.of(
                MemoryModuleType.LONG_JUMP_COOLDOWN_TICKS, MemoryModuleType.LONG_JUMP_MID_JUMP,
                MemoryModuleType.RAM_COOLDOWN_TICKS, MemoryModuleType.RAM_TARGET)).toList();

        private static final java.util.List<MemoryModuleType<?>> FROG_OBSERVED = java.util.List.of(
            MemoryModuleType.NEAREST_LIVING_ENTITIES, MemoryModuleType.NEAREST_VISIBLE_LIVING_ENTITIES,
            MemoryModuleType.WALK_TARGET, MemoryModuleType.LOOK_TARGET, MemoryModuleType.ATTACK_TARGET,
            MemoryModuleType.BREED_TARGET, MemoryModuleType.PATH, MemoryModuleType.HURT_BY,
            MemoryModuleType.HURT_BY_ENTITY, MemoryModuleType.NEAREST_ATTACKABLE,
            MemoryModuleType.CANT_REACH_WALK_TARGET_SINCE, MemoryModuleType.TEMPTING_PLAYER,
            MemoryModuleType.TEMPTATION_COOLDOWN_TICKS, MemoryModuleType.LONG_JUMP_COOLDOWN_TICKS,
            MemoryModuleType.LONG_JUMP_MID_JUMP, MemoryModuleType.IS_IN_WATER, MemoryModuleType.IS_PREGNANT,
            MemoryModuleType.IS_PANICKING, MemoryModuleType.UNREACHABLE_TONGUE_TARGETS);

        static void capture(ServerLevel level, JsonObject root, JsonObject input) {
            if (!input.has("longJumpShuffleSeed")) {
                capture(level, root, input, null);
                return;
            }

            try {
                var field = Collections.class.getDeclaredField("r");
                field.setAccessible(true);
                var original = (Random)field.get(null);

                var shuffle = new JdkShuffle(input.get("longJumpShuffleSeed").getAsLong(), original,
                    LongJumpToRandomPos.class, "calculateOptimalJumpVector");
                field.set(null, shuffle);

                try {
                    capture(level, root, input, shuffle);
                } finally {
                    field.set(null, original);
                }
            } catch (ReflectiveOperationException error) {
                throw new IllegalStateException("Cannot install the long-jump shuffle random", error);
            }
        }

        private static void capture(ServerLevel level, JsonObject root, JsonObject input, JdkShuffle shuffle) {
            System.out.println("Capturing world mob ticks: " + input.get("name").getAsString());
            var ghastObserved = BrainMobTicks.withAttackablePlayers(input, GHAST_OBSERVED);
            buildArena(level, input.has("shallowWater") && input.get("shallowWater").getAsBoolean());
            buildBlocks(level, input);
            buildFills(level, input);
            var copperCapture = input.get("mob").getAsString().equals("copper_golem")
                ? new CopperGolemCapture(level, input) : null;
            var combatCapture = CombatCapture.create(level, input);
            if (copperCapture != null) {
                copperCapture.buildContainers();
            }

            if (combatCapture instanceof PiglinBruteCapture bruteCapture) {
                bruteCapture.buildDoors();
            }

            if (combatCapture instanceof PiglinCapture piglinCapture) {
                piglinCapture.setRules();
            }

            var customBiome = input.has("arenaBiome");
            if (customBiome) {
                setArenaBiome(level, Identifier.parse(input.get("arenaBiome").getAsString()));
            }

            settleLight(level);
            var start = (input.has("startGameTime") ? input : root).get("startGameTime").getAsLong();
            var spawnTime = input.has("spawnGameTime") ? input.get("spawnGameTime").getAsLong() : start;
            setTime(level, spawnTime);
            var counter = (java.util.concurrent.atomic.AtomicInteger)staticField(ServerLevel.class, "ENTITY_COUNTER");
            counter.set(root.get("entityCounter").getAsInt());

            var random = new TickRandom(input.get("seed").getAsLong());
            var mobName = input.get("mob").getAsString();
            var id = root.get("entityId").getAsInt();
            var reason = spawnReason(input);
            var mob = mobName.equals("sniffer")
                ? createSniffer(level, id, random, reason)
                : create(level, mobName, id, random, reason);

            var snifferCapture = mob instanceof Sniffer ? new SnifferCapture(level, input) : null;
            if (copperCapture != null) {
                copperCapture.finishConstruction((CopperGolem)mob, random);
            }

            var frogConversion = mob instanceof Tadpole && input.has("tadpoleAge");
            var frogScenario = mob instanceof Frog || frogConversion;
            if (mob instanceof Frog frog) {
                input.add("constructedFrog", observeFrog(frog));
            } else if (mob instanceof Sniffer sniffer) {
                input.add("constructedSniffer", observeSniffer(sniffer));
                input.add("constructedBrain", observeSnifferBrain(sniffer));
            }

            var goatDetails = mob instanceof Goat
                && input.has("observeGoatDetails") && input.get("observeGoatDetails").getAsBoolean();
            var allayCapture = mob instanceof Allay ? new AllayCapture(level, input) : null;
            input.add("constructionDraws", random.draws);
            if (combatCapture instanceof PiglinCapture piglinCapture) {
                piglinCapture.finishConstruction(mob, input, random);
            }

            var levelRandom = new TickRandom(input.get("levelSeed").getAsLong());
            var originalLevelRandom = get(level, "random");
            set(level, "random", levelRandom);
            place(mob, input.getAsJsonArray("position"));
            var copperSoundRandom = copperCapture == null ? null
                : new SoundSeedRandom(root.get("soundSeed").getAsLong());
            if (copperCapture != null) {
                set(level, "soundSeedGenerator", copperSoundRandom);
            }

            finalizeSpawn(level, mob, input);

            if (combatCapture != null) {
                combatCapture.observeSpawn(mob, input, random, levelRandom);
            } else if (mob instanceof CopperGolem golem) {
                copperCapture.observeSpawn(golem, copperSoundRandom);
            } else if (mob instanceof Goat goat) {
                input.add("spawnGoat", observeGoat(goat, goatDetails));
                input.add("spawnBrain", BrainMobTicks.observeBrain(goat.getBrain(), GOAT_OBSERVED));
            } else if (mob instanceof Sniffer sniffer) {
                input.add("spawnSniffer", observeSniffer(sniffer));
                input.add("spawnBrain", observeSnifferBrain(sniffer));

                input.addProperty("nextSpawnRandom", random.peek());
                input.addProperty("nextSpawnLevel", levelRandom.peek());
            } else if (mob instanceof Allay allay) {
                input.add("spawnAllay", allayCapture.observeAllay(allay));
                input.add("spawnBrain", AllayCapture.observeBrain(allay));
                input.add("activityOrder", AllayCapture.observeActivityOrder(allay));
            } else if (mob instanceof Frog frog) {
                input.add("spawnFrog", observeFrog(frog));
                input.add("spawnBrain", observeFrogBrain(frog));

                input.addProperty("nextSpawnRandom", random.peek());
                input.addProperty("nextSpawnLevel", levelRandom.peek());
            } else if (frogConversion) {
                var tadpole = (Tadpole)mob;
                set(tadpole, "age", input.get("tadpoleAge").getAsInt());
                input.add("spawnTadpole", observeConversionTadpole(tadpole));
            }

            var gates = seedGates(mob, input.get("gateSeed").getAsLong(), combatCapture instanceof PiglinCapture);
            if (combatCapture instanceof PiglinCapture piglinCapture) {
                piglinCapture.setLead(mob, random, gates);
            }

            // Actors are built and finalized after the observed mob, so their spawn draws follow its own.
            var actors = new ArrayList<Mob>();
            var actorRandoms = new ArrayList<TickRandom>();
            var frogActorGates = new ArrayList<java.util.List<TickRandom>>();
            var frogActorSpawns = new JsonArray();

            if (input.has("actors")) {
                for (var entry : input.getAsJsonArray("actors")) {
                    var spec = entry.getAsJsonObject();
                    var actorRandom = new TickRandom(spec.get("seed").getAsLong());
                    var actorName = spec.get("mob").getAsString();
                    var actorId = spec.get("id").getAsInt();
                    var actorReason = spawnReason(spec);

                    var nativeSniffer = snifferCapture != null && actorName.equals("sniffer");
                    var actor = nativeSniffer
                        ? createSniffer(level, actorId, actorRandom, actorReason)
                        : create(level, actorName, actorId, actorRandom, actorReason);

                    if (combatCapture instanceof PiglinCapture piglinCapture) {
                        piglinCapture.finishConstruction(actor, spec, actorRandom);
                    }

                    place(actor, spec.getAsJsonArray("position"));
                    finalizeSpawn(level, actor, spec);
                    var noAi = spec.has("noAi") && spec.get("noAi").getAsBoolean();
                    if (noAi && !(combatCapture instanceof PiglinCapture)) {
                        actor.setNoAi(true);
                    }

                    if (frogScenario && spec.has("size") && actor instanceof AbstractCubeMob cube) {
                        cube.setSize(spec.get("size").getAsInt(), true);
                        if (spec.has("maxHealth")) {
                            cube.getAttribute(Attributes.MAX_HEALTH).setBaseValue(spec.get("maxHealth").getAsDouble());
                            cube.setHealth(cube.getMaxHealth());
                        }
                    }

                    var actorGates = seedGates(actor, spec.get("gateSeed").getAsLong(),
                        combatCapture instanceof PiglinCapture);
                    actors.add(actor);
                    actorRandoms.add(actorRandom);
                    if (combatCapture != null) {
                        combatCapture.addActor(actor, spec, actorRandom, actorGates, levelRandom);
                    }

                    if (noAi && combatCapture instanceof PiglinCapture) {
                        actor.setNoAi(true);
                    }

                    if (frogScenario) {
                        frogActorGates.add(actorGates);
                        frogActorSpawns.add(observeFrogActor(actor, actorRandom, actorGates, null));
                    }

                    if (snifferCapture != null) {
                        snifferCapture.addActor(actor, actorRandom, actorGates);
                    }
                }
            }

            if (frogScenario) {
                input.add("spawnActors", frogActorSpawns);
            }

            input.add("spawnDraws", levelRandom.draws);

            var profile = new com.mojang.authlib.GameProfile(new UUID(0, 1), "tick-player");
            var player = new ServerPlayer(server, level, profile,
                net.minecraft.server.level.ClientInformation.createDefault());

            var connection = new net.minecraft.network.Connection(
                net.minecraft.network.protocol.PacketFlow.SERVERBOUND);
            var listener = new TickListener(connection, player, profile);
            player.connection = allayCapture == null ? listener
                : allayCapture.listen(connection, player, profile, listener);
            if (copperCapture != null) {
                player.connection = copperCapture.listen(connection, player, profile, listener);
            }

            set(player.connection, "clientLoadedTimeoutTimer", 0);
            player.setId(root.get("playerId").getAsInt());

            var playerAt = input.getAsJsonArray("playerPosition");
            player.setPos(playerAt.get(0).getAsDouble(), playerAt.get(1).getAsDouble(), playerAt.get(2).getAsDouble());
            player.setYRot(0);
            player.setXRot(0);

            level.addNewPlayer(player);
            server.getPlayerList().getPlayers().add(player);

            var players = new ArrayList<ServerPlayer>();
            players.add(player);
            if (input.has("secondPlayer")) {
                players.add(addSecondPlayer(level, input.getAsJsonObject("secondPlayer")));
            }

            if (input.has("playerSeed")) {
                // A player's own random pitches the sounds others hear it make, and its constructor turned its head by
                // an unseeded draw, so each random is seeded and each head faces the way its body does.
                for (int index = 0; index < players.size(); index++) {
                    var seeded = players.get(index);
                    set(seeded, "random", new LegacyRandomSource(input.get("playerSeed").getAsLong() + index));
                    seeded.setYHeadRot(seeded.getYRot());
                }
            }

            if (input.has("team")) {
                joinTeam(level, mob, players, input.getAsJsonObject("team"));
            }

            var playerCooldowns = input.has("playerCooldowns") && input.get("playerCooldowns").getAsBoolean();

            // The mobs join the level's entity storage, and its tick list, in the scenario's order.
            level.addFreshEntity(mob);
            for (var actor : actors) {
                level.addFreshEntity(actor);
            }

            var known = new java.util.HashSet<Entity>(actors);
            known.add(mob);
            // The level's tick list: the order the mobs joined it. A reloaded mob leaves it and its replacement joins
            // at the end, as discard and addFreshEntity move it.
            var order = new ArrayList<Mob>();
            order.add(mob);
            order.addAll(actors);
            requireVisible(level, player, order, "before the first tick");

            FrogspawnEvents frogspawn = null;
            net.minecraft.world.level.gameevent.GameEventListenerRegistry frogspawnRegistry = null;
            if (frogScenario && input.has("frogspawnListener")) {
                var at = corner(input.getAsJsonArray("frogspawnListener"));
                frogspawn = new FrogspawnEvents(at);
                var section = net.minecraft.core.SectionPos.blockToSectionCoord(at.getY());
                frogspawnRegistry = level.getChunkAt(at).getListenerRegistry(section);
                frogspawnRegistry.register(frogspawn);
            }

            var soundRandom = copperSoundRandom != null ? copperSoundRandom
                : new SoundSeedRandom(root.get("soundSeed").getAsLong());
            set(level, "soundSeedGenerator", soundRandom);
            if (combatCapture != null) {
                combatCapture.start(players, listener);
            }

            if (snifferCapture != null) {
                snifferCapture.start(listener);
            }

            var observations = new JsonArray();
            Frog convertedFrog = null;
            String convertedIdentity = null;
            for (int tick = 1; tick <= input.get("ticks").getAsInt(); tick++) {
                if (allayCapture != null) {
                    allayCapture.beginTick(order);
                } else if (copperCapture != null) {
                    copperCapture.beginTick(order);
                } else if (combatCapture != null) {
                    combatCapture.beginTick();
                }

                random.draws = new JsonArray();
                levelRandom.draws = new JsonArray();
                soundRandom.draws = new JsonArray();
                soundRandom.stepDraws = new JsonArray();
                for (var gate : gates) {
                    gate.draws = new JsonArray();
                }

                if (frogScenario) {
                    for (var actorRandom : actorRandoms) {
                        actorRandom.draws = new JsonArray();
                    }

                    for (var actorGates : frogActorGates) {
                        for (var gate : actorGates) {
                            gate.draws = new JsonArray();
                        }
                    }
                }

                if (shuffle != null) {
                    shuffle.draws = new JsonArray();
                }

                listener.sounds = new JsonArray();
                listener.events = new JsonArray();
                listener.order = new JsonArray();
                if (frogspawn != null) {
                    frogspawn.events = new JsonArray();
                }

                if (snifferCapture != null) {
                    snifferCapture.beginTick();
                }

                setTime(level, start + tick);
                if (playerCooldowns) {
                    // The one step of a player's tick the scenario needs: without it, one hit makes a player immune
                    // to every later hit that isn't harder.
                    for (var target : players) {
                        target.damageCooldownTime = Math.max(0, target.damageCooldownTime - 1);
                    }
                }

                String saved = null;
                String loaded = null;
                String savedState = null;
                String loadedState = null;
                JsonObject frogReload = null;
                for (var entry : input.getAsJsonArray("actions")) {
                    var action = entry.getAsJsonObject();
                    if (action.get("tick").getAsInt() != tick) {
                        continue;
                    }

                    var kind = action.get("kind").getAsString();
                    var savedPregnancy = mob instanceof Frog && kind.equals("frog_load_pregnant");
                    if (kind.equals("reload") || kind.equals("reload_extras") || kind.equals("reload_danger")
                        || savedPregnancy) {
                        // A row holds one reload's compounds.
                        if (saved != null) {
                            throw new IllegalArgumentException("Two reloads at tick " + tick);
                        }

                        if (mob instanceof Allay allay) {
                            allayCapture.beforeReload(allay);
                        }

                        if (combatCapture instanceof PiglinCapture piglinCapture) {
                            piglinCapture.beforeReload();
                        }

                        var firstReloadDraw = random.draws.size();
                        var reloaded = mob instanceof CopperGolem golem ? copperCapture.reload(golem, random)
                            : reload(level, mob, random, kind.equals("reload_extras"),
                                kind.equals("reload_danger"), savedPregnancy);

                        known.remove(mob);
                        order.remove(mob);
                        mob = reloaded;
                        known.add(mob);
                        order.add(mob);

                        saved = lastSave;
                        loaded = lastLoad;
                        savedState = lastSaveState;
                        loadedState = lastLoadState;

                        gates = seedGates(mob, input.get("gateSeed").getAsLong(),
                            combatCapture instanceof PiglinCapture);
                        if (combatCapture instanceof PiglinCapture piglinCapture) {
                            piglinCapture.setLead(mob, random, gates);
                        }

                        if (mob instanceof Allay allay) {
                            allayCapture.afterReload(allay);
                        } else if (combatCapture != null) {
                            combatCapture.afterReload(mob, order, random, firstReloadDraw);
                        } else if (reloaded instanceof Frog frog) {
                            frogReload = new JsonObject();
                            frogReload.add("frog", observeFrog(frog));
                            frogReload.add("brain", observeFrogBrain(frog));
                            frogReload.add("savedKeys", lastFrogSavedKeys);
                            frogReload.add("loadedKeys", lastFrogLoadedKeys);
                            var tickOrder = new JsonArray();
                            for (var entity : order) {
                                tickOrder.add(entity.getId());
                            }

                            frogReload.add("tickOrder", tickOrder);
                            var draws = new JsonArray();
                            for (int index = firstReloadDraw; index < random.draws.size(); index++) {
                                draws.add(random.draws.get(index));
                            }

                            frogReload.add("loadDraws", draws);
                        } else if (reloaded instanceof Sniffer sniffer) {
                            snifferCapture.afterReload(sniffer, order, random, firstReloadDraw);
                        }
                    } else if (mob instanceof CopperGolem golem && copperCapture.act(golem, players, action)) {
                        continue;
                    } else if (combatCapture != null && combatCapture.act(mob, actors, players, action)) {
                        continue;
                    } else if (actOnMob(level, mob, actors, players, action)) {
                        continue;
                    } else if (kind.equals("goat_cooldown") && mob instanceof Goat goat) {
                        actOnGoatCooldown(goat, action);
                    } else if (kind.equals("set_block") && mob instanceof Goat) {
                        setBlock(level, action);
                    } else if (mob instanceof Allay allay && allayCapture.act(allay, players, action)) {
                        continue;
                    } else if (mob instanceof Frog frog && actOnFrog(level, frog, actors, players, action)) {
                        continue;
                    } else if (mob instanceof Sniffer sniffer && snifferCapture.act(sniffer, actors, player, action)) {
                        continue;
                    } else if (actOnNautilus(level, mob, actors, players, action)) {
                        continue;
                    } else if (!actOnPlayer(players, action)) {
                        act(level, mob, actors, player, kind);
                    }
                }

                // How many draws the mob's random took for the actions, before the level ticks the mobs.
                var actionDraws = random.draws.size();
                if (allayCapture != null) {
                    allayCapture.tick(levelRandom, known);
                } else if (copperCapture != null) {
                    copperCapture.tick(levelRandom);
                } else if (combatCapture != null) {
                    combatCapture.tick(order, levelRandom);
                } else if (snifferCapture != null) {
                    snifferCapture.tick(order);
                } else {
                    tickEntities(new ArrayList<>(order));
                }

                var born = new JsonArray();
                var goatBirths = new JsonArray();
                var hornDrops = new JsonArray();
                var frogDrops = new JsonArray();
                var frogExperience = new JsonArray();
                JsonObject conversion = null;
                for (var entity : level.getAllEntities()) {
                    if (entity instanceof Mob child && !known.contains(child)) {
                        if (combatCapture instanceof HoglinCapture hoglinCapture) {
                            hoglinCapture.observeNativeNewMob(child);
                        }

                        var nativePiglinConversion = combatCapture instanceof PiglinCapture piglinCapture
                            && piglinCapture.isConversionChild(child);
                        TickRandom childRandom;
                        if (nativePiglinConversion) {
                            childRandom = (TickRandom)get(child, "random");
                        } else {
                            childRandom = new TickRandom(input.get("childSeed").getAsLong());
                            set(child, "random", childRandom);
                        }

                        if (frogConversion && child instanceof Frog frog) {
                            // The conversion callback finalized the frog before it joined the level.
                            var jump = frog.getBrain().getMemory(MemoryModuleType.LONG_JUMP_COOLDOWN_TICKS);
                            BrainMobTicks.rebuildBrain(frog, Brain.Packed.EMPTY);
                            frog.getBrain().setMemory(MemoryModuleType.LONG_JUMP_COOLDOWN_TICKS, jump);

                            convertedFrog = frog;
                            convertedIdentity = "conversion:" + frog.getId();
                            conversion = new JsonObject();
                            conversion.addProperty("fromId", mob.getId());
                            conversion.addProperty("toId", frog.getId());
                            conversion.addProperty("fromUuid", mob.getUUID().toString());
                            conversion.addProperty("toUuid", convertedIdentity);
                            conversion.addProperty("uuidTransferred", mob.getUUID().equals(frog.getUUID()));
                            conversion.addProperty("firstTickPending", frog.tickCount == 0);
                            conversion.addProperty("persistent", frog.isPersistenceRequired());
                        } else if (!nativePiglinConversion) {
                            rebuildChildBrain(child);
                        }

                        var childGates = seedGates(child, input.get("childGateSeed").getAsLong());
                        if (combatCapture != null) {
                            combatCapture.addNewMob(mob, child, childRandom, childGates);
                        }

                        known.add(child);
                        actors.add(child);
                        order.add(child);
                        actorRandoms.add(childRandom);
                        if (frogScenario) {
                            frogActorGates.add(childGates);
                        }

                        born.add(child.getId());

                        if (goatDetails && child instanceof Goat) {
                            var birth = new JsonObject();
                            birth.addProperty("id", child.getId());
                            birth.add("constructionDraws", childRandom.draws.deepCopy());
                            goatBirths.add(birth);
                        }
                    } else if (goatDetails && entity instanceof ItemEntity item
                        && item.getItem().is(Items.GOAT_HORN) && known.add(item)) {
                        hornDrops.add(observeHorn(item));
                    } else if (frogScenario && entity instanceof ItemEntity item && known.add(item)) {
                        frogDrops.add(observeFrogDrop(item));
                    } else if (combatCapture instanceof HoglinCapture hoglinCapture
                        && entity instanceof ExperienceOrb orb && known.add(orb)) {
                        hoglinCapture.observeExperience(orb);
                    } else if (frogScenario && entity instanceof ExperienceOrb orb && known.add(orb)) {
                        var xp = new JsonObject();
                        xp.addProperty("id", orb.getId());
                        xp.addProperty("value", orb.getValue());
                        xp.add("position", BrainMobTicks.value(orb.position()));
                        frogExperience.add(xp);
                    } else if (snifferCapture != null && known.add(entity)) {
                        snifferCapture.observeDrop(entity);
                    }
                }

                var row = observe(mob, player);

                if (mob instanceof net.minecraft.world.entity.animal.armadillo.Armadillo) {
                    row.add("brain", BrainMobTicks.observeBrain(mob.getBrain(), ARMADILLO_OBSERVED));
                    row.add("armadillo", observeArmadillo(mob));
                } else if (mob instanceof HappyGhast) {
                    row.add("brain", BrainMobTicks.observeBrain(mob.getBrain(), ghastObserved));
                    row.add("ghast", observeGhast(mob));
                } else if (mob instanceof net.minecraft.world.entity.monster.Zoglin) {
                    row.add("brain", BrainMobTicks.observeBrain(mob.getBrain(), ZOGLIN_OBSERVED));
                    row.add("zoglin", observeZoglin(mob, actors, player));
                } else if (mob instanceof net.minecraft.world.entity.monster.creaking.Creaking creaking) {
                    row.add("brain", BrainMobTicks.observeBrain(mob.getBrain(), CREAKING_OBSERVED));
                    row.add("creaking", observeCreaking(creaking, players, listener));
                } else if (mob instanceof net.minecraft.world.entity.animal.axolotl.Axolotl axolotl) {
                    row.add("brain", BrainMobTicks.observeBrain(mob.getBrain(), AXOLOTL_OBSERVED));
                    row.add("axolotl", observeAxolotl(axolotl, actors, players, listener));
                } else if (mob instanceof Goat goat) {
                    row.add("brain", BrainMobTicks.observeBrain(goat.getBrain(), GOAT_OBSERVED));
                    row.add("goat", observeGoat(goat, goatDetails));
                } else if (mob instanceof Sniffer sniffer) {
                    snifferCapture.observeTick(row, sniffer);
                } else if (mob instanceof Allay allay) {
                    allayCapture.observeTick(row, allay, players, listener);
                } else if (mob instanceof CopperGolem golem) {
                    copperCapture.observeTick(row, golem, players, listener);
                } else if (combatCapture != null) {
                    combatCapture.observeTick(row, mob, players, listener);
                } else if (mob instanceof Frog frog) {
                    row.add("brain", observeFrogBrain(frog));
                    row.add("frog", observeFrog(frog));
                } else if (frogConversion) {
                    row.add("tadpole", observeConversionTadpole((Tadpole)mob));
                } else if (mob instanceof net.minecraft.world.entity.animal.nautilus.AbstractNautilus nautilus) {
                    row.add("brain", observeNautilusBrain(nautilus));
                    row.add("nautilus", observeNautilus(nautilus, actors, players, listener));
                } else {
                    row.add("brain", BrainMobTicks.observeBrain(mob.getBrain(), OBSERVED));
                    row.add("camel", observeCamel(mob));
                }

                if (frogScenario) {
                    var actorRows = new JsonArray();
                    for (int index = 0; index < actors.size(); index++) {
                        var actor = actors.get(index);
                        var identity = actor == convertedFrog ? convertedIdentity : null;
                        actorRows.add(observeFrogActor(
                            actor, actorRandoms.get(index), frogActorGates.get(index), identity));
                    }

                    row.add("actors", actorRows);
                    var playerRows = new JsonArray();
                    for (var target : players) {
                        playerRows.add(observeFrogPlayer(target));
                    }

                    row.add("players", playerRows);
                    row.add("drops", frogDrops);
                    row.add("experience", frogExperience);
                    row.add("broadcastOrder", listener.order);
                    if (frogspawn != null) {
                        row.add("frogspawn", frogspawn.events);
                    }

                    if (frogReload != null) {
                        row.add("frogReload", frogReload);
                    }

                    if (conversion != null) {
                        var tickOrder = new JsonArray();
                        for (var registered : order) {
                            if (!registered.isRemoved()) {
                                tickOrder.add(registered.getId());
                            }
                        }

                        conversion.add("nextTickOrder", tickOrder);
                        row.add("conversion", conversion);
                    }
                } else if (combatCapture == null && snifferCapture == null) {
                    row.add("actors", observeActors(actors, actorRandoms, goatDetails));
                }

                row.addProperty("tick", tick);
                row.add("randomDraws", random.draws);
                row.addProperty("actionDraws", actionDraws);
                row.addProperty("nextRandom", random.peek());
                row.add("levelDraws", levelRandom.draws);
                row.addProperty("nextLevel", levelRandom.peek());
                if (shuffle != null) {
                    row.add("longJumpShuffleDraws", shuffle.draws);
                }

                var gateRows = new JsonArray();
                for (var gate : gates) {
                    gateRows.add(observeGate(gate));
                }

                row.add("gates", gateRows);
                row.add("soundRandomDraws", soundRandom.draws);
                row.add("soundStepDraws", soundRandom.stepDraws);
                row.add("sounds", listener.sounds);
                row.add("born", born);
                if (goatDetails) {
                    row.add("goatBirths", goatBirths);
                    row.add("hornDrops", hornDrops);
                    row.add("broadcastOrder", listener.order);
                }

                row.add("events", listener.events);
                row.add("playerPosition", vector(player.getX(), player.getY(), player.getZ()));
                if (saved != null) {
                    row.addProperty("saved", saved);
                    row.addProperty("loaded", loaded);
                }

                if (savedState != null) {
                    row.addProperty("savedState", savedState);
                    row.addProperty("loadedState", loadedState);
                }

                observations.add(row);
            }

            requireVisible(level, player, order, "after the last tick");
            input.add("observations", observations);
            if (frogspawnRegistry != null) {
                frogspawnRegistry.unregister(frogspawn);
            }

            if (snifferCapture != null) {
                snifferCapture.close();
            }

            player.stopRiding();
            for (var leaving : players) {
                level.removePlayerImmediately(leaving, Entity.RemovalReason.DISCARDED);
                server.getPlayerList().getPlayers().remove(leaving);
            }
            set(level, "random", originalLevelRandom);
            // A copy, as discarding changes the level's entities; a mob that died in the scenario leaves a gap.
            var remaining = new ArrayList<Entity>();
            level.getAllEntities().forEach(remaining::add);
            for (var entity : remaining) {
                if (entity != null && !(entity instanceof Player)) {
                    entity.discard();
                }
            }

            if (allayCapture != null) {
                allayCapture.releaseBlockChunks();
            }

            if (copperCapture != null) {
                copperCapture.close();
            }

            if (combatCapture instanceof PiglinBruteCapture bruteCapture) {
                bruteCapture.close();
            }

            if (combatCapture instanceof PiglinCapture piglinCapture) {
                piglinCapture.close();
            }

            for (var name : new String[] { "herd", "rivals" }) {
                var team = level.getScoreboard().getPlayerTeam(name);
                if (team != null) {
                    level.getScoreboard().removePlayerTeam(team);
                }
            }

            if (customBiome) {
                setArenaBiome(level, Identifier.parse("minecraft:plains"));
            }
        }

        // A sand floor 49 blocks across, topped at y 60 over sandstone, with air above. With shallow water, a pool of
        // flowing water at level 7 (a ninth of a block deep) covers the floor within 3 blocks of the centre, walled by
        // sandstone two blocks high, so it doesn't flow; nothing ticks the fluid.
        private static void buildArena(ServerLevel level, boolean shallowWater) {
            var shallow = Blocks.WATER.defaultBlockState()
                .setValue(net.minecraft.world.level.block.LiquidBlock.LEVEL, 7);
            for (var pos : BlockPos.betweenClosed(new BlockPos(-24, 56, -24), new BlockPos(24, 90, 24))) {
                var block = Blocks.AIR.defaultBlockState();
                if (pos.getY() < 60) {
                    block = Blocks.SANDSTONE.defaultBlockState();
                } else if (pos.getY() == 60) {
                    block = Blocks.SAND.defaultBlockState();
                }

                var ring = Math.max(Math.abs(pos.getX()), Math.abs(pos.getZ()));
                if (shallowWater && ring <= 3 && pos.getY() == 61) {
                    block = shallow;
                } else if (shallowWater && ring == 4 && (pos.getY() == 61 || pos.getY() == 62)) {
                    block = Blocks.SANDSTONE.defaultBlockState();
                }

                level.setBlock(pos, block, 818);
                level.getPathTypeCache().invalidate(pos);
            }
        }

        // The scenario's extra sandstone blocks, each an [x, y, z] in its blocks array, such as a pillar a player
        // stands on out of reach.
        private static void buildBlocks(ServerLevel level, JsonObject input) {
            if (!input.has("blocks")) {
                return;
            }

            for (var entry : input.getAsJsonArray("blocks")) {
                var at = entry.getAsJsonArray();
                var pos = new BlockPos(at.get(0).getAsInt(), at.get(1).getAsInt(), at.get(2).getAsInt());
                level.setBlock(pos, Blocks.SANDSTONE.defaultBlockState(), 818);
                level.getPathTypeCache().invalidate(pos);
            }
        }

        // The scenario's fills, in order: each puts a block's default state in every position from one corner to the
        // other, such as a glass wall or a pool. Nothing ticks a fluid.
        private static void buildFills(ServerLevel level, JsonObject input) {
            if (!input.has("fills")) {
                return;
            }

            for (var entry : input.getAsJsonArray("fills")) {
                var fill = entry.getAsJsonObject();
                var block = BuiltInRegistries.BLOCK.getValue(Identifier.parse(fill.get("block").getAsString()));
                var from = corner(fill.getAsJsonArray("from"));
                var to = corner(fill.getAsJsonArray("to"));
                for (var pos : BlockPos.betweenClosed(from, to)) {
                    level.setBlock(pos, block.defaultBlockState(), 818);
                    level.getPathTypeCache().invalidate(pos);
                }
            }
        }

        // The flat arena starts as plains. Set every prepared chunk so the spawn biome lookup can sample its neighbors.
        private static void setArenaBiome(ServerLevel level, Identifier id) {
            var registry = net.minecraft.core.registries.Registries.BIOME;
            var key = net.minecraft.resources.ResourceKey.create(registry, id);
            var biome = level.registryAccess().lookupOrThrow(registry).getOrThrow(key);
            for (var chunk : ARENA_CHUNKS) {
                level.getChunk(chunk.x(), chunk.z()).fillBiomesFromNoise((x, y, z) -> biome);
            }
        }

        // Arena block changes propagate on the lighting executor. Vanilla stroll goals score destinations by light.
        private static void settleLight(ServerLevel level) {
            var engine = level.getChunkSource().getLightEngine();
            var pending = new ArrayList<CompletableFuture<?>>();
            for (var chunk : ARENA_CHUNKS) {
                pending.add(engine.waitForPendingTasks(chunk.x(), chunk.z()));
            }

            var lighting = CompletableFuture.allOf(pending.toArray(CompletableFuture<?>[]::new));
            var deadline = System.nanoTime() + 60_000_000_000L;
            while (!lighting.isDone()) {
                if (System.nanoTime() - deadline >= 0) {
                    throw new IllegalStateException("Arena light updates did not finish");
                }

                engine.tryScheduleUpdate();
                LockSupport.parkNanos(200_000);
            }

            lighting.join();
        }

        private static BlockPos corner(JsonArray at) {
            return new BlockPos(at.get(0).getAsInt(), at.get(1).getAsInt(), at.get(2).getAsInt());
        }

        // Apply the same quiet block update as fills before this tick's mobs run.
        private static void setBlock(ServerLevel level, JsonObject action) {
            var pos = corner(action.getAsJsonArray("position"));
            var id = Identifier.parse(action.get("block").getAsString());
            var block = BuiltInRegistries.BLOCK.get(id).orElseThrow().value();
            level.setBlock(pos, block.defaultBlockState(), 818);
            level.getPathTypeCache().invalidate(pos);
        }

        // The last reload's Brain compound as the old mob saved it, before any extras, and as the new mob saves it
        // right after loading.
        private static String lastSave;
        private static String lastLoad;

        // The last reload's selected species-specific tags, saved on either side of the load.
        private static String lastSaveState;
        private static String lastLoadState;
        private static JsonArray lastFrogSavedKeys;
        private static JsonArray lastFrogLoadedKeys;

        /*
         * A reload as a chunk load makes one: the mob is saved whole, and a new mob of its type, given the scenario's
         * random before it loads, loads the save, which builds its brain again from the saved Brain compound (drawing
         * the sensor delays again), and takes the old one's place and id in the level. With extras, the save's brain
         * also gets a gaze cooldown of 30 with 40 ticks to live and an admiring_item memory, which the camel's brain
         * doesn't have, before the load.
         */
        private static Mob reload(ServerLevel level, Mob mob, TickRandom random, boolean extras) {
            return reload(level, mob, random, extras, false);
        }

        // With permanentDanger, the save's brain also gets a danger_detected_recently memory with no time to live
        // before the load, as a save may hold one.
        private static Mob reload(ServerLevel level, Mob mob, TickRandom random, boolean extras,
            boolean permanentDanger) {
            return reload(level, mob, random, extras, permanentDanger, false);
        }

        private static Mob reload(ServerLevel level, Mob mob, TickRandom random, boolean extras,
            boolean permanentDanger, boolean savedPregnancy) {
            var output = net.minecraft.world.level.storage.TagValueOutput.createWithContext(
                net.minecraft.util.ProblemReporter.DISCARDING, level.registryAccess());
            mob.saveWithoutId(output);
            var tag = output.buildResult();

            var brain = tag.getCompoundOrEmpty("Brain");
            if (savedPregnancy) {
                var memories = brain.getCompoundOrEmpty("memories");

                var unit = new CompoundTag();
                unit.put("value", new CompoundTag());
                memories.put("minecraft:is_pregnant", unit);
                brain.put("memories", memories);
                tag.put("Brain", brain);
            }

            lastSave = encode(brain);
            lastSaveState = savedSpeciesState(mob, tag);
            if (mob instanceof Frog) {
                lastFrogSavedKeys = savedKeys(tag);
            }

            if (permanentDanger) {
                var memories = brain.getCompoundOrEmpty("memories");
                var danger = new net.minecraft.nbt.CompoundTag();
                danger.putBoolean("value", true);
                memories.put("minecraft:danger_detected_recently", danger);
                brain.put("memories", memories);
                tag.put("Brain", brain);
            }

            if (extras) {
                var memories = brain.getCompoundOrEmpty("memories");
                var gaze = new net.minecraft.nbt.CompoundTag();
                gaze.putInt("value", 30);
                gaze.putLong("ttl", 40);
                memories.put("minecraft:gaze_cooldown_ticks", gaze);
                var admiring = new net.minecraft.nbt.CompoundTag();
                admiring.putBoolean("value", true);
                memories.put("minecraft:admiring_item", admiring);
                brain.put("memories", memories);
                tag.put("Brain", brain);
            }

            var fresh = (Mob)mob.getType().create(level, EntitySpawnReason.LOAD);
            fresh.setId(mob.getId());
            set(fresh, "random", random);
            fresh.load(net.minecraft.world.level.storage.TagValueInput.create(
                net.minecraft.util.ProblemReporter.DISCARDING, level.registryAccess(), tag));
            var reloaded = net.minecraft.world.level.storage.TagValueOutput.createWithContext(
                net.minecraft.util.ProblemReporter.DISCARDING, level.registryAccess());
            fresh.saveWithoutId(reloaded);
            var reloadedTag = reloaded.buildResult();
            lastLoad = encode(reloadedTag.getCompoundOrEmpty("Brain"));
            lastLoadState = savedSpeciesState(fresh, reloadedTag);
            if (fresh instanceof Frog) {
                lastFrogLoadedKeys = savedKeys(reloadedTag);
            }

            mob.discard();
            level.addFreshEntity(fresh);
            return fresh;
        }

        private static String savedSpeciesState(Mob mob, net.minecraft.nbt.CompoundTag tag) {
            if (mob instanceof Frog) {
                var state = new CompoundTag();
                for (var key : java.util.List.of("variant", "Age", "ForcedAge", "AgeLocked", "InLove", "LoveCause")) {
                    if (tag.contains(key)) {
                        state.put(key, tag.get(key));
                    }
                }

                return encode(state);
            }

            if (mob instanceof Goat) {
                var state = new net.minecraft.nbt.CompoundTag();
                state.put("IsScreamingGoat", tag.get("IsScreamingGoat"));
                state.put("HasLeftHorn", tag.get("HasLeftHorn"));
                state.put("HasRightHorn", tag.get("HasRightHorn"));
                return encode(state);
            }

            if (mob instanceof PiglinBrute) {
                return PiglinBruteCapture.savedState(tag);
            }

            if (mob instanceof Hoglin) {
                return HoglinCapture.savedState(tag);
            }

            if (!(mob instanceof net.minecraft.world.entity.animal.armadillo.Armadillo)) {
                return null;
            }

            var state = new net.minecraft.nbt.CompoundTag();
            state.put("state", tag.get("state"));
            state.put("scute_time", tag.get("scute_time"));
            return encode(state);
        }

        private static JsonArray savedKeys(CompoundTag tag) {
            var keys = new JsonArray();
            tag.keySet().stream().sorted().forEach(keys::add);
            return keys;
        }

        // Both cooldowns are already set by Goat.getBreedOffspring before the capture reseeds the sensors.
        private static void rebuildChildBrain(Mob child) {
            if (!(child instanceof Goat goat)) {
                BrainMobTicks.rebuildBrain(child, Brain.Packed.EMPTY);
                return;
            }

            var jump = goat.getBrain().getMemory(MemoryModuleType.LONG_JUMP_COOLDOWN_TICKS);
            var ram = goat.getBrain().getMemory(MemoryModuleType.RAM_COOLDOWN_TICKS);
            BrainMobTicks.rebuildBrain(goat, Brain.Packed.EMPTY);
            goat.getBrain().setMemory(MemoryModuleType.LONG_JUMP_COOLDOWN_TICKS, jump);
            goat.getBrain().setMemory(MemoryModuleType.RAM_COOLDOWN_TICKS, ram);
        }

        // A compound as base64 of an unnamed root compound in NBT's binary form, as BrainMobTicks.save writes one.
        private static String encode(net.minecraft.nbt.CompoundTag tag) {
            try {
                var bytes = new java.io.ByteArrayOutputStream();
                net.minecraft.nbt.NbtIo.write(tag, new java.io.DataOutputStream(bytes));
                return java.util.Base64.getEncoder().encodeToString(bytes.toByteArray());
            } catch (java.io.IOException error) {
                throw new RuntimeException(error);
            }
        }

        // Builds a mob as BrainMobTicks does: its constructor's draws again from the seeded random.
        private static Mob create(ServerLevel level, String name, int id, TickRandom random) {
            return create(level, name, id, random, EntitySpawnReason.COMMAND);
        }

        private static Sniffer createSniffer(ServerLevel level, int id, TickRandom random, EntitySpawnReason reason) {
            if (!PiglinCaptureAgent.installed()) {
                throw new IllegalStateException("Run CaptureMobAiTicks.ps1 with -Sniffer for sniffer scenarios");
            }

            SNIFFER_CONSTRUCTION_RANDOM.set(random);
            try {
                var sniffer = EntityTypes.SNIFFER.create(level, reason);
                sniffer.setId(id);
                return sniffer;
            } finally {
                SNIFFER_CONSTRUCTION_RANDOM.remove();
            }
        }

        private static Mob create(ServerLevel level, String name, int id, TickRandom random,
            EntitySpawnReason reason) {
            var type = BuiltInRegistries.ENTITY_TYPE.getValue(Identifier.parse("minecraft:" + name));
            var mob = (Mob)type.create(level, reason);
            mob.setId(id);
            set(mob, "random", random);
            mob.setUUID(net.minecraft.util.Mth.createInsecureUUID(random));
            mob.setYRot(random.nextFloat() * (float)(Math.PI * 2));
            BrainMobTicks.rebuildBrain(mob, Brain.Packed.EMPTY);
            if (mob instanceof net.minecraft.world.entity.animal.armadillo.Armadillo) {
                // Vanilla's constructor draws the first scute time right after it builds the brain, so it's drawn
                // again here from the seeded random, after the sensor delays.
                set(mob, "scuteTime", callPickNextScuteDropTime(mob));
            }

            return mob;
        }

        private static int callPickNextScuteDropTime(Mob mob) {
            try {
                var pick = net.minecraft.world.entity.animal.armadillo.Armadillo.class
                    .getDeclaredMethod("pickNextScuteDropTime");
                pick.setAccessible(true);
                return (int)pick.invoke(mob);
            } catch (ReflectiveOperationException error) {
                throw new RuntimeException(error);
            }
        }

        private static void place(Mob mob, JsonArray position) {
            mob.setPos(position.get(0).getAsDouble(), position.get(1).getAsDouble(), position.get(2).getAsDouble());
            mob.setYRot(0);
            mob.setXRot(0);
            mob.setYHeadRot(0);
            mob.yBodyRot = 0;
            mob.setOnGround(true);
            mob.setPersistenceRequired();
        }

        private static EntitySpawnReason spawnReason(JsonObject spec) {
            var reason = spec.get("spawnReason");
            return reason == null ? EntitySpawnReason.COMMAND : EntitySpawnReason.valueOf(reason.getAsString());
        }

        // Finalize with the creation reason, then apply any declared animal age override.
        private static void finalizeSpawn(ServerLevel level, Mob mob, JsonObject spec) {
            mob.finalizeSpawn(level, level.getCurrentDifficultyAt(mob.blockPosition()), spawnReason(spec), null);
            if (spec.has("baby") && spec.get("baby").getAsBoolean()) {
                ((net.minecraft.world.entity.AgeableMob)mob).setBaby(true);
            }

            if (spec.has("age")) {
                ((net.minecraft.world.entity.AgeableMob)mob).setAge(spec.get("age").getAsInt());
            }
        }

        // Each gate's ShufflingList random, in the brain's order (priority, activity, insertion), seeded from seed up.
        private static List<TickRandom> seedGates(Mob mob, long seed) {
            return seedGates(mob, seed, false);
        }

        @SuppressWarnings("unchecked")
        private static List<TickRandom> seedGates(Mob mob, long seed, boolean piglinProfile) {
            var randoms = new ArrayList<TickRandom>();
            var byPriority = (Map<Integer, Map<net.minecraft.world.entity.schedule.Activity, java.util.Set<?>>>)get(
                mob.getBrain(), "availableBehaviorsByPriority");

            for (var priority : byPriority.entrySet()) {
                for (var activity : priority.getValue().entrySet()) {
                    for (var behavior : activity.getValue()) {
                        if (behavior instanceof GateBehavior<?> gate) {
                            var children = get(gate, "behaviors");
                            TickRandom gateRandom;

                            if (piglinProfile && mob instanceof Piglin) {
                                gateRandom = PiglinCapture.seedGate(seed, activity.getKey().getName(),
                                    priority.getKey(), (ShufflingList<?>)children);
                            } else if (mob instanceof PiglinBrute) {
                                gateRandom = PiglinBruteCapture.seedGate(seed, priority.getKey(),
                                    (net.minecraft.world.entity.ai.behavior.ShufflingList<?>)children);
                            } else if (mob instanceof Hoglin) {
                                gateRandom = HoglinCapture.seedGate(seed, activity.getKey().getName(),
                                    (ShufflingList<?>)children);
                            } else if (mob instanceof Frog) {
                                var activityName = activity.getKey().getName();

                                var offset = switch (activityName) {
                                    case "idle" -> 0;
                                    case "lay_spawn" -> 1;
                                    case "swim" -> 2;
                                    default -> throw new IllegalArgumentException("Unknown frog gate " + activityName);
                                };

                                gateRandom = new TickRandom(seed + offset);
                                gateRandom.gateActivity = activityName;
                                gateRandom.gateChildren =
                                    (net.minecraft.world.entity.ai.behavior.ShufflingList<?>)children;
                                gateRandom.initialGateOrder = gateRandom.gateChildren.stream().toList();
                            } else if (mob instanceof Sniffer || mob instanceof Breeze) {
                                gateRandom = new TickRandom(seed);
                                gateRandom.gateActivity = activity.getKey().getName();
                                gateRandom.gateChildren = (ShufflingList<?>)children;
                                gateRandom.initialGateOrder = gateRandom.gateChildren.stream().toList();
                            } else {
                                gateRandom = new TickRandom(seed + randoms.size());
                            }

                            set(children, "random", gateRandom);
                            randoms.add(gateRandom);
                        }
                    }
                }
            }

            if (mob instanceof Frog) {
                randoms.sort(java.util.Comparator.comparing(gate -> gate.gateActivity));
            }

            return randoms;
        }

        private static JsonObject observeGate(TickRandom gate) {
            var row = new JsonObject();
            row.add("draws", gate.draws);
            row.addProperty("next", gate.peek());

            if (gate.gateActivity != null) {
                var order = new JsonArray();
                var running = new JsonArray();
                for (var child : gate.gateChildren) {
                    var index = gate.initialGateOrder.indexOf(child);
                    order.add(index);

                    var behavior = (net.minecraft.world.entity.ai.behavior.BehaviorControl<?>)child;
                    if (behavior.getStatus() == Behavior.Status.RUNNING) {
                        running.add(index);
                    }
                }

                row.addProperty("activity", gate.gateActivity);
                row.add("order", order);
                row.add("running", running);
            }

            return row;
        }

        // ServerLevel.tick's entity loop, over the mobs in the order they joined the level (as its tick list holds
        // them), and tickNonPassenger with a player passenger placed on its vehicle rather than ticked.
        private static void tickEntities(java.util.List<Mob> mobs) {
            for (var entity : mobs) {
                if (entity.isRemoved()) {
                    continue;
                }

                entity.checkDespawn();
                var vehicle = entity.getVehicle();
                if (vehicle != null) {
                    if (!vehicle.isRemoved() && vehicle.hasPassenger(entity)) {
                        continue;
                    }

                    entity.stopRiding();
                }

                entity.commonTick();
                entity.tick();
                for (var passenger : entity.getPassengers()) {
                    if (passenger instanceof Player) {
                        entity.positionRider(passenger);
                    } else {
                        passenger.commonTick();
                        passenger.rideTick();
                    }
                }
            }
        }

        private static void act(ServerLevel level, Mob mob, java.util.List<Mob> actors, ServerPlayer player,
            String kind) {
            switch (kind) {
                case "cactus" -> player.setItemSlot(EquipmentSlot.MAINHAND, new ItemStack(Items.CACTUS));
                case "rabbit_foot" -> player.setItemSlot(EquipmentSlot.MAINHAND, new ItemStack(Items.RABBIT_FOOT));
                case "spider_eye" -> player.setItemSlot(EquipmentSlot.MAINHAND, new ItemStack(Items.SPIDER_EYE));

                case "sprint" -> player.setSprinting(true);
                case "walk" -> player.setSprinting(false);
                case "approach" -> player.setPos(4.5, 61, 0.5);
                case "retreat" -> player.setPos(20.5, 61, 0.5);

                case "burn" -> mob.hurtServer(level, mob.damageSources().onFire(), 1);
                case "die" -> player.setHealth(0);

                case "brush" -> {
                    player.setItemSlot(EquipmentSlot.MAINHAND, new ItemStack(Items.BRUSH));
                    mob.interact(player, net.minecraft.world.InteractionHand.MAIN_HAND,
                        new net.minecraft.world.phys.Vec3(mob.getX(), mob.getY(), mob.getZ()));
                }

                case "love_self" -> ((net.minecraft.world.entity.animal.Animal)mob).setInLove(player);
                case "love_actors" -> {
                    for (var actor : actors) {
                        ((net.minecraft.world.entity.animal.Animal)actor).setInLove(player);
                    }
                }

                case "empty_hand" -> player.setItemSlot(EquipmentSlot.MAINHAND, ItemStack.EMPTY);
                case "hit" -> mob.hurtServer(level, mob.damageSources().playerAttack(player), 1);

                case "love" -> {
                    ((net.minecraft.world.entity.animal.Animal)mob).setInLove(player);

                    for (var actor : actors) {
                        ((net.minecraft.world.entity.animal.Animal)actor).setInLove(player);
                    }
                }

                case "mount" -> player.startRiding(mob, true, false);
                case "dismount" -> player.stopRiding();
                case "saddle" -> mob.setItemSlot(EquipmentSlot.SADDLE, new ItemStack(Items.SADDLE));
                case "unsaddle" -> mob.setItemSlot(EquipmentSlot.SADDLE, ItemStack.EMPTY);
                case "turn" -> player.setYRot(90);
                case "forward" -> player.zza = 1;

                case "absorb" -> {
                    // A camel can hold no absorption until its max_absorption allows it.
                    mob.getAttribute(net.minecraft.world.entity.ai.attributes.Attributes.MAX_ABSORPTION)
                        .setBaseValue(4);
                    mob.setAbsorptionAmount(4);
                }

                case "kill" -> mob.hurtServer(level, mob.damageSources().playerAttack(player), 1000);
                case "sleep" -> {
                    // Asleep where it stands, without a bed: the sleeping position isSleeping reads, and the
                    // sleeping pose's box.
                    player.setSleepingPos(player.blockPosition());
                    player.setPose(net.minecraft.world.entity.Pose.SLEEPING);
                }

                case "team_never" -> joinHerd(level, mob, actors, net.minecraft.world.scores.Team.CollisionRule.NEVER);
                case "team_push_own_team" ->
                    joinHerd(level, mob, actors, net.minecraft.world.scores.Team.CollisionRule.PUSH_OWN_TEAM);
                case "team_always" ->
                    joinHerd(level, mob, actors, net.minecraft.world.scores.Team.CollisionRule.ALWAYS);

                case "snowball" -> player.setItemSlot(EquipmentSlot.MAINHAND, new ItemStack(Items.SNOWBALL));
                case "spectator" -> player.setGameMode(net.minecraft.world.level.GameType.SPECTATOR);

                case "teams_never" ->
                    splitTeams(level, mob, actors, net.minecraft.world.scores.Team.CollisionRule.NEVER);
                case "teams_push_own_team" ->
                    splitTeams(level, mob, actors, net.minecraft.world.scores.Team.CollisionRule.PUSH_OWN_TEAM);
                case "teams_push_other_teams" ->
                    splitTeams(level, mob, actors, net.minecraft.world.scores.Team.CollisionRule.PUSH_OTHER_TEAMS);
                case "teams_always" ->
                    splitTeams(level, mob, actors, net.minecraft.world.scores.Team.CollisionRule.ALWAYS);

                case "creative" -> player.setGameMode(net.minecraft.world.level.GameType.CREATIVE);
                case "invisible" -> player.setInvisible(true);

                case "absorb_player" -> {
                    // More than the scenario's hits take, so none reaches the player's health.
                    player.getAttribute(net.minecraft.world.entity.ai.attributes.Attributes.MAX_ABSORPTION)
                        .setBaseValue(40);
                    player.setAbsorptionAmount(40);
                }

                case "ally_actor" -> {
                    // Only the first actor joins the observed mob's team.
                    var board = level.getScoreboard();
                    var herd = teamWithRule(board, "herd", net.minecraft.world.scores.Team.CollisionRule.ALWAYS);
                    board.addPlayerToTeam(mob.getScoreboardName(), herd);
                    board.addPlayerToTeam(actors.get(0).getScoreboardName(), herd);
                }

                case "invulnerable_actor" -> actors.get(0).setPermanentlyInvulnerable(true);
                case "hit_by_actor" -> mob.hurtServer(level, mob.damageSources().mobAttack(actors.get(0)), 1);

                case "camel_to_rivals" -> {
                    // Joining a team takes the camel off the one it's on.
                    var board = level.getScoreboard();
                    board.addPlayerToTeam(mob.getScoreboardName(), board.getPlayerTeam("rivals"));
                }

                default -> throw new IllegalArgumentException("Unknown world mob action " + kind);
            }
        }

        // Another survival player, with the scenario's id, position and rotation. Only the first player's listener is
        // recorded: this one's sounds and events aren't.
        private static ServerPlayer addSecondPlayer(ServerLevel level, JsonObject spec) {
            var profile = new com.mojang.authlib.GameProfile(new UUID(0, 2), "second-player");
            var player = new ServerPlayer(server, level, profile,
                net.minecraft.server.level.ClientInformation.createDefault());

            var connection = new net.minecraft.network.Connection(
                net.minecraft.network.protocol.PacketFlow.SERVERBOUND);
            player.connection = new TickListener(connection, player, profile);
            set(player.connection, "clientLoadedTimeoutTimer", 0);

            player.setId(spec.get("id").getAsInt());
            place(player, spec);

            level.addNewPlayer(player);
            server.getPlayerList().getPlayers().add(player);

            return player;
        }

        // Moves and turns a player to an action's or a spec's position, yaw and pitch, each kept when it's absent.
        // The head turns too: a player's view reads its head's yaw, which only its own tick would copy.
        private static void place(ServerPlayer player, JsonObject spec) {
            if (spec.has("position")) {
                var at = spec.getAsJsonArray("position");
                player.setPos(at.get(0).getAsDouble(), at.get(1).getAsDouble(), at.get(2).getAsDouble());
            }

            if (spec.has("yaw")) {
                player.setYRot(spec.get("yaw").getAsFloat());
                player.setYHeadRot(spec.get("yaw").getAsFloat());
            }

            if (spec.has("pitch")) {
                player.setXRot(spec.get("pitch").getAsFloat());
            }
        }

        // The actions that carry values and name a player by index (the first by default): place, with a position,
        // yaw and pitch, game_mode, with a mode, and equip, with a slot and an item. False for any other kind.
        private static boolean actOnPlayer(java.util.List<ServerPlayer> players, JsonObject action) {
            var player = players.get(action.has("player") ? action.get("player").getAsInt() : 0);
            switch (action.get("kind").getAsString()) {
                case "place" -> place(player, action);
                case "game_mode" -> player.setGameMode(
                    net.minecraft.world.level.GameType.byName(action.get("mode").getAsString(), null));
                case "equip" -> equip(player, action);
                default -> {
                    return false;
                }
            }

            return true;
        }

        // Set one counter before the mob ticks. A null value clears it so the native activity can become eligible.
        private static void actOnGoatCooldown(Goat goat, JsonObject action) {
            var name = action.get("memory").getAsString();
            var type = switch (name) {
                case "long_jump_cooling_down" -> MemoryModuleType.LONG_JUMP_COOLDOWN_TICKS;
                case "ram_cooldown_ticks" -> MemoryModuleType.RAM_COOLDOWN_TICKS;
                default -> throw new IllegalArgumentException("Unknown goat cooldown " + name);
            };

            var value = action.get("value");
            if (value.isJsonNull()) {
                goat.getBrain().eraseMemory(type);
            } else {
                goat.getBrain().setMemory(type, value.getAsInt());
            }
        }

        // Structured action arguments. Actor and player use indices; goats share placement and damage.
        //   mob_health   health, and an actor when it isn't the axolotl's
        //   mob_air      air
        //   mob_hurt     amount, by an actor or a player, or by no entity (generic damage) when neither is named
        //   actor_hurt   actor, amount, by the player (the first by default)
        //   actor_place  actor, position
        //   player_hold  item in the player's main hand
        //   player_effect  effect, duration, amplifier
        private static boolean actOnMob(ServerLevel level, Mob mob, java.util.List<Mob> actors,
            java.util.List<ServerPlayer> players, JsonObject action) {
            var kind = action.get("kind").getAsString();
            var goatAction = mob instanceof Goat && (kind.equals("actor_place") || kind.equals("mob_hurt"));
            if (!goatAction && !(mob instanceof net.minecraft.world.entity.animal.axolotl.Axolotl)) {
                return false;
            }

            var actor = action.has("actor") ? actors.get(action.get("actor").getAsInt()) : null;
            var player = players.get(action.has("player") ? action.get("player").getAsInt() : 0);

            switch (kind) {
                case "mob_health" -> {
                    var healed = actor == null ? mob : actor;
                    healed.setHealth(action.get("health").getAsFloat());
                }

                case "mob_air" -> mob.setAirSupply(action.get("air").getAsInt());
                case "mob_hurt" -> {
                    var source = mob.damageSources().generic();
                    if (actor != null) {
                        source = mob.damageSources().mobAttack(actor);
                    } else if (action.has("player")) {
                        source = mob.damageSources().playerAttack(player);
                    }

                    mob.hurtServer(level, source, action.get("amount").getAsFloat());
                }

                case "actor_hurt" -> actor.hurtServer(level, actor.damageSources().playerAttack(player),
                    action.get("amount").getAsFloat());
                case "actor_place" -> {
                    var at = action.getAsJsonArray("position");
                    actor.setPos(at.get(0).getAsDouble(), at.get(1).getAsDouble(), at.get(2).getAsDouble());
                }

                case "player_hold" -> {
                    var item = BuiltInRegistries.ITEM.getValue(Identifier.parse(action.get("item").getAsString()));
                    player.setItemSlot(EquipmentSlot.MAINHAND, new ItemStack(item));
                }

                case "player_effect" -> {
                    var id = Identifier.parse(action.get("effect").getAsString());
                    var effect = BuiltInRegistries.MOB_EFFECT.get(id).orElseThrow();
                    player.addEffect(new net.minecraft.world.effect.MobEffectInstance(effect,
                        action.get("duration").getAsInt(), action.get("amplifier").getAsInt()));
                }

                default -> {
                    return false;
                }
            }

            return true;
        }

        // Puts one of an action's item in its slot, named as commands name it ("head"). A player that never ticked
        // makes no equip sound.
        private static void equip(LivingEntity player, JsonObject action) {
            var item = BuiltInRegistries.ITEM.getValue(Identifier.parse(action.get("item").getAsString()));
            var count = action.has("count") ? action.get("count").getAsInt() : 1;
            player.setItemSlot(EquipmentSlot.byName(action.get("slot").getAsString()), new ItemStack(item, count));
        }

        // Puts the players a scenario's team lists by index, and the observed mob when its "mob" is true, on the
        // scoreboard team "herd", which the scenario's end removes.
        private static void joinTeam(
            ServerLevel level,
            Mob mob,
            java.util.List<ServerPlayer> players,
            JsonObject spec) {
            var board = level.getScoreboard();
            var team = teamWithRule(board, "herd", net.minecraft.world.scores.Team.CollisionRule.ALWAYS);
            if (spec.get("mob").getAsBoolean()) {
                board.addPlayerToTeam(mob.getScoreboardName(), team);
            }

            for (var member : spec.getAsJsonArray("players")) {
                board.addPlayerToTeam(players.get(member.getAsInt()).getScoreboardName(), team);
            }
        }

        // Puts the camels on the scoreboard team "herd", made on first use, and sets its collision rule.
        private static void joinHerd(ServerLevel level, Mob mob, java.util.List<Mob> actors,
            net.minecraft.world.scores.Team.CollisionRule rule) {
            var board = level.getScoreboard();
            var herd = board.getPlayerTeam("herd");
            if (herd == null) {
                herd = board.addPlayerTeam("herd");
            }

            herd.setCollisionRule(rule);
            board.addPlayerToTeam(mob.getScoreboardName(), herd);
            for (var actor : actors) {
                board.addPlayerToTeam(actor.getScoreboardName(), herd);
            }
        }

        // Puts the observed camel on the scoreboard team "herd" and the other camels on "rivals", each made on first
        // use, and sets both teams' collision rule.
        private static void splitTeams(ServerLevel level, Mob mob, java.util.List<Mob> actors,
            net.minecraft.world.scores.Team.CollisionRule rule) {
            var board = level.getScoreboard();
            var herd = teamWithRule(board, "herd", rule);
            var rivals = teamWithRule(board, "rivals", rule);
            board.addPlayerToTeam(mob.getScoreboardName(), herd);
            for (var actor : actors) {
                board.addPlayerToTeam(actor.getScoreboardName(), rivals);
            }
        }

        // The scoreboard team named name, made on first use, given the collision rule.
        private static net.minecraft.world.scores.PlayerTeam teamWithRule(
            net.minecraft.world.scores.Scoreboard board, String name,
            net.minecraft.world.scores.Team.CollisionRule rule) {
            var team = board.getPlayerTeam(name);
            if (team == null) {
                team = board.addPlayerTeam(name);
            }

            team.setCollisionRule(rule);
            return team;
        }

        // The camel's pose and its breeding state.
        private static JsonObject observeCamel(Mob mob) {
            var row = new JsonObject();
            row.addProperty("pose", mob.getPose().name());
            var camel = (net.minecraft.world.entity.animal.camel.Camel)mob;
            row.addProperty("lastPoseTick", camel.getEntityData().get(
                net.minecraft.world.entity.animal.camel.Camel.LAST_POSE_CHANGE_TICK));
            row.addProperty("dashing", camel.isDashing());
            row.addProperty("age", camel.getAge());
            row.addProperty("inLove", (Number)get(camel, "inLove"));
            return row;
        }

        // A happy ghast's age, the home it keeps itself and its saved NoGravity flag, which its flying move control
        // sets.
        private static JsonObject observeGhast(Mob mob) {
            var row = new JsonObject();
            row.addProperty("age", ((net.minecraft.world.entity.AgeableMob)mob).getAge());
            var home = mob.hasHome() ? mob.getHomePosition() : null;
            row.add("home", home == null ? JsonNull.INSTANCE : vector(home.getX(), home.getY(), home.getZ()));
            row.addProperty("homeRadius", mob.getHomeRadius());
            row.addProperty("noGravity", mob.isNoGravity());
            return row;
        }

        // A zoglin's baby flag, aggressive flag and attack damage, each actor's health, which its hits take, and the
        // player's and each actor's motion, which its knockback and throws change.
        private static JsonObject observeZoglin(Mob mob, java.util.List<Mob> actors, ServerPlayer player) {
            var zoglin = (net.minecraft.world.entity.monster.Zoglin)mob;
            var row = new JsonObject();
            row.addProperty("baby", zoglin.isBaby());
            row.addProperty("aggressive", zoglin.isAggressive());
            row.addProperty("attackDamage", zoglin.getAttributeValue(
                net.minecraft.world.entity.ai.attributes.Attributes.ATTACK_DAMAGE));

            var health = new JsonArray();
            var motions = new JsonArray();
            for (var actor : actors) {
                health.add(actor.getHealth());
                var motion = actor.getDeltaMovement();
                motions.add(vector(motion.x, motion.y, motion.z));
            }

            row.add("actorHealth", health);
            var pushed = player.getDeltaMovement();
            row.add("playerMotion", vector(pushed.x, pushed.y, pushed.z));
            row.add("actorMotion", motions);
            return row;
        }

        // A creaking's own flags, its death and swing, each player's place, rotation, health and motion, which its
        // hits change, and the sounds and entity events the first player was sent, in one order.
        private static JsonObject observeCreaking(net.minecraft.world.entity.monster.creaking.Creaking creaking,
            java.util.List<ServerPlayer> players, TickListener listener) {
            var row = new JsonObject();
            row.addProperty("canMove", creaking.canMove());
            row.addProperty("active", creaking.isActive());
            row.addProperty("tearingDown", creaking.isTearingDown());
            row.addProperty("aggressive", creaking.isAggressive());
            row.addProperty("absorption", creaking.getAbsorptionAmount());
            row.addProperty("deathTime", creaking.deathTime);
            row.addProperty("removed", creaking.isRemoved());
            row.addProperty("inWater", creaking.isInWater());
            row.addProperty("air", creaking.getAirSupply());

            var swing = get(creaking, "swingState");
            var swinging = get(swing, "currentSwing") != null;
            row.add("swingTicks", swinging
                ? new com.google.gson.JsonPrimitive((Number)get(swing, "ticks")) : JsonNull.INSTANCE);
            row.addProperty("attackAnimationTicks", (Number)get(creaking, "attackAnimationRemainingTicks"));

            var playerRows = new JsonArray();
            for (var player : players) {
                var playerRow = new JsonObject();
                playerRow.addProperty("id", player.getId());
                playerRow.add("position", vector(player.getX(), player.getY(), player.getZ()));
                playerRow.addProperty("yaw", player.getYHeadRot());
                playerRow.addProperty("pitch", player.getXRot());
                playerRow.addProperty("gameMode", player.gameMode().getName());
                playerRow.addProperty("health", player.getHealth());
                var motion = player.getDeltaMovement();
                playerRow.add("motion", vector(motion.x, motion.y, motion.z));
                playerRows.add(playerRow);
            }

            row.add("players", playerRows);
            row.add("broadcastOrder", listener.order);
            return row;
        }

        private static boolean actOnFrog(ServerLevel level, Frog frog, java.util.List<Mob> actors,
            java.util.List<ServerPlayer> players, JsonObject action) {
            switch (action.get("kind").getAsString()) {
                case "actor_place" -> moveFrogCaptureEntity(actors.get(action.get("actor").getAsInt()), action);
                case "frog_place" -> moveFrogCaptureEntity(frog, action);
                case "frog_cooldown" -> actOnFrogCooldown(frog, action);
                case "set_block" -> setBlock(level, action);

                case "frog_feed" -> {
                    var player = players.get(action.has("player") ? action.get("player").getAsInt() : 0);
                    var target = action.has("actor") ? actors.get(action.get("actor").getAsInt()) : frog;
                    var hand = net.minecraft.world.InteractionHand.valueOf(action.get("hand").getAsString());
                    target.interact(player, hand, Vec3.ZERO);
                }

                default -> {
                    return false;
                }
            }

            return true;
        }

        private static void moveFrogCaptureEntity(Mob mob, JsonObject action) {
            var at = action.getAsJsonArray("position");
            mob.setPos(at.get(0).getAsDouble(), at.get(1).getAsDouble(), at.get(2).getAsDouble());
            if (action.has("resetMotion") && action.get("resetMotion").getAsBoolean()) {
                mob.setDeltaMovement(Vec3.ZERO);
            }
        }

        private static void actOnFrogCooldown(Frog frog, JsonObject action) {
            var name = action.get("memory").getAsString();
            var type = switch (name) {
                case "long_jump_cooling_down" -> MemoryModuleType.LONG_JUMP_COOLDOWN_TICKS;
                case "temptation_cooldown_ticks" -> MemoryModuleType.TEMPTATION_COOLDOWN_TICKS;
                default -> throw new IllegalArgumentException("Unknown frog cooldown " + name);
            };

            var value = action.get("value");
            if (value.isJsonNull()) {
                frog.getBrain().eraseMemory(type);
            } else {
                frog.getBrain().setMemory(type, value.getAsInt());
            }
        }

        private static JsonObject observeFrogEntity(LivingEntity entity) {
            var row = new JsonObject();
            row.addProperty("id", entity.getId());
            row.addProperty("uuid", entity.getUUID().toString());
            row.addProperty("type", BuiltInRegistries.ENTITY_TYPE.getKey(entity.getType()).toString());

            row.addProperty("alive", entity.isAlive());
            row.addProperty("removed", entity.isRemoved());
            row.addProperty("pose", entity.getPose().name());
            row.addProperty("width", entity.getBbWidth());
            row.addProperty("height", entity.getBbHeight());

            row.addProperty("health", entity.getHealth());
            row.add("position", BrainMobTicks.value(entity.position()));
            row.add("motion", BrainMobTicks.value(entity.getDeltaMovement()));

            return row;
        }

        private static JsonObject observeFrogActor(Mob actor, TickRandom random, java.util.List<TickRandom> gates,
            String canonicalIdentity) {
            var row = observeFrogEntity(actor);
            row.add("randomDraws", random.draws);
            row.addProperty("nextRandom", random.peek());
            if (actor instanceof AbstractCubeMob cube) {
                row.addProperty("size", cube.getSize());
                row.addProperty("maxHealth", cube.getMaxHealth());
            }

            if (actor instanceof Frog frog) {
                var frogState = observeFrog(frog);
                if (canonicalIdentity != null) {
                    // Keep the native, unseeded conversion UUID in the level and use a fixture-local reference.
                    row.addProperty("uuid", canonicalIdentity);
                    frogState.addProperty("uuid", canonicalIdentity);
                }

                row.add("frog", frogState);
                row.add("brain", observeFrogBrain(frog));
                var gateRows = new JsonArray();
                for (var gate : gates) {
                    gateRows.add(observeGate(gate));
                }

                row.add("gates", gateRows);
            }

            return row;
        }

        private static JsonObject observeConversionTadpole(Tadpole tadpole) {
            var row = observeFrogEntity(tadpole);
            row.addProperty("age", (Number)get(tadpole, "age"));
            row.addProperty("ageLocked", tadpole.isAgeLocked());
            row.addProperty("inWater", tadpole.isInWater());
            return row;
        }

        private static JsonObject observeFrogPlayer(ServerPlayer player) {
            var row = observeFrogEntity(player);
            row.addProperty("gameMode", player.gameMode.getGameModeForPlayer().getName());
            row.add("mainHand", observeFrogStack(player.getMainHandItem()));
            row.add("offHand", observeFrogStack(player.getOffhandItem()));
            return row;
        }

        private static JsonObject observeFrogDrop(ItemEntity item) {
            var row = observeFrogStack(item.getItem());
            row.addProperty("id", item.getId());
            row.add("position", BrainMobTicks.value(item.position()));
            return row;
        }

        private static JsonObject observeFrogStack(ItemStack stack) {
            var row = new JsonObject();
            row.addProperty("item", BuiltInRegistries.ITEM.getKey(stack.getItem()).toString());
            row.addProperty("count", stack.getCount());
            return row;
        }

        private static JsonObject observeFrog(Frog frog) {
            var row = new JsonObject();
            row.addProperty("id", frog.getId());
            row.addProperty("uuid", frog.getUUID().toString());
            row.addProperty("variant", frog.getVariant().unwrapKey().orElseThrow().identifier().toString());

            row.addProperty("age", frog.getAge());
            row.addProperty("inLove", (Number)get(frog, "inLove"));
            row.addProperty("pose", frog.getPose().name());
            row.addProperty("width", frog.getBbWidth());
            row.addProperty("height", frog.getBbHeight());

            row.addProperty("discardFriction", frog.shouldDiscardFriction());
            row.addProperty("inWater", frog.isInWater());
            row.addProperty("inLava", frog.isInLava());
            row.addProperty("onGround", frog.onGround());
            row.addProperty("health", frog.getHealth());

            row.addProperty("leftHanded", frog.isLeftHanded());
            row.addProperty("followRange", frog.getAttributeValue(Attributes.FOLLOW_RANGE));
            row.addProperty("speed", frog.getSpeed());
            row.add("inputs", vector(frog.xxa, frog.yya, frog.zza));

            @SuppressWarnings("unchecked")
            var accessor = (net.minecraft.network.syncher.EntityDataAccessor<java.util.OptionalInt>)
                staticField(Frog.class, "DATA_TONGUE_TARGET_ID");
            var rawId = frog.getEntityData().get(accessor);
            row.addProperty("tongueTargetId", rawId.isPresent() ? Integer.valueOf(rawId.getAsInt()) : null);
            row.addProperty("tongueTarget", frog.getTongueTarget().map(Entity::getId).orElse(null));
            return row;
        }

        private static JsonObject observeFrogBrain(Frog frog) {
            var brain = frog.getBrain();
            var row = BrainMobTicks.observeBrain(brain, FROG_OBSERVED);
            var activities = new JsonArray();
            brain.getActiveActivities().stream().map(net.minecraft.world.entity.schedule.Activity::getName)
                .sorted().forEach(activities::add);
            row.add("activities", activities);

            brain.getMemory(MemoryModuleType.WALK_TARGET).ifPresent(walk ->
                row.add("walkTracker", observeFrogTracker(walk.getTarget())));
            brain.getMemory(MemoryModuleType.LOOK_TARGET).ifPresent(look ->
                row.add("lookTracker", observeFrogTracker(look)));
            brain.getMemory(MemoryModuleType.PATH).ifPresent(path -> {
                var state = new JsonObject();
                state.addProperty("next", path.getNextNodeIndex());
                state.addProperty("reached", path.canReach());
                state.addProperty("done", path.isDone());
                var target = path.getTarget();
                state.add("target", vector(target.getX(), target.getY(), target.getZ()));
                row.add("pathState", state);
            });

            for (var behavior : brain.getRunningBehaviors()) {
                if (behavior instanceof ShootTongue tongue) {
                    var state = new JsonObject();
                    state.addProperty("state", get(tongue, "state").toString());
                    state.addProperty("pathCounter", (Number)get(tongue, "calculatePathCounter"));
                    state.addProperty("eatTimer", (Number)get(tongue, "eatAnimationTimer"));
                    row.add("tongue", state);
                } else if (behavior instanceof AnimalMakeLove) {
                    row.addProperty("mateDeadline", (Number)get(behavior, "spawnChildAtTime"));
                } else if (behavior instanceof AnimalPanic) {
                    row.addProperty("panicDeadline", (Number)get(behavior, "endTimestamp"));
                } else if (behavior instanceof LongJumpToPreferredBlock<?> jump) {
                    var state = new JsonObject();
                    state.addProperty("prefersSupport", (Boolean)get(jump, "currentlyWantingPreferredOnes"));
                    state.addProperty("rawRemaining", ((java.util.List<?>)get(jump, "jumpCandidates")).size());

                    var deferred = (java.util.List<?>)get(jump, "notPrefferedJumpCandidates");
                    state.addProperty("deferredRemaining", deferred.size());
                    if (!deferred.isEmpty()) {
                        var first = (BlockPos)get(deferred.getFirst(), "targetPos");
                        state.add("firstDeferred", vector(first.getX(), first.getY(), first.getZ()));
                    }

                    state.addProperty("tries", (Number)get(jump, "findJumpTries"));
                    var launch = (Vec3)get(jump, "chosenJump");
                    if (launch != null) {
                        state.add("chosenVector", BrainMobTicks.value(launch));
                        state.addProperty("prepareStart", (Number)get(jump, "prepareJumpStart"));
                    }

                    row.add("longJump", state);
                }
            }

            return row;
        }

        private static JsonObject observeFrogTracker(net.minecraft.world.entity.ai.behavior.PositionTracker tracker) {
            var row = new JsonObject();
            var cell = tracker.currentBlockPosition();
            row.add("cell", vector(cell.getX(), cell.getY(), cell.getZ()));
            if (tracker instanceof net.minecraft.world.entity.ai.behavior.EntityTracker entityTracker) {
                row.addProperty("entityId", entityTracker.getEntity().getId());
            }

            return row;
        }

        private static JsonObject observeGoat(Goat goat, boolean details) {
            var row = new JsonObject();
            row.addProperty("screaming", goat.isScreamingGoat());
            row.addProperty("leftHorn", goat.hasLeftHorn());
            row.addProperty("rightHorn", goat.hasRightHorn());
            row.addProperty("age", goat.getAge());
            row.addProperty("pose", goat.getPose().name());
            row.addProperty("width", goat.getBbWidth());
            row.addProperty("height", goat.getBbHeight());
            row.addProperty("discardFriction", goat.shouldDiscardFriction());
            if (details) {
                row.addProperty("attackDamage", goat.getAttributeValue(Attributes.ATTACK_DAMAGE));
                row.addProperty("inLove", (Number)get(goat, "inLove"));
            }

            return row;
        }

        private static final List<MemoryModuleType<?>> SNIFFER_OBSERVED = List.of(
            MemoryModuleType.NEAREST_LIVING_ENTITIES, MemoryModuleType.NEAREST_VISIBLE_LIVING_ENTITIES,
            MemoryModuleType.NEAREST_PLAYERS, MemoryModuleType.NEAREST_VISIBLE_PLAYER,
            MemoryModuleType.NEAREST_VISIBLE_ATTACKABLE_PLAYER, MemoryModuleType.NEAREST_VISIBLE_ATTACKABLE_PLAYERS,
            MemoryModuleType.HURT_BY, MemoryModuleType.HURT_BY_ENTITY, MemoryModuleType.TEMPTING_PLAYER,
            MemoryModuleType.TEMPTATION_COOLDOWN_TICKS, MemoryModuleType.WALK_TARGET, MemoryModuleType.LOOK_TARGET,
            MemoryModuleType.PATH, MemoryModuleType.CANT_REACH_WALK_TARGET_SINCE, MemoryModuleType.BREED_TARGET,
            MemoryModuleType.IS_PANICKING, MemoryModuleType.SNIFFER_DIGGING, MemoryModuleType.SNIFFER_HAPPY,
            MemoryModuleType.SNIFF_COOLDOWN);

        private static JsonObject observeSnifferBrain(Sniffer sniffer) {
            var brain = sniffer.getBrain();
            var row = BrainMobTicks.observeBrain(brain, SNIFFER_OBSERVED);

            var active = new JsonArray();
            brain.getActiveActivities().stream()
                .map(net.minecraft.world.entity.schedule.Activity::getName)
                .sorted()
                .forEach(active::add);
            row.add("active", active);

            var memories = row.getAsJsonObject("memories");
            observeSnifferMemory(brain, memories, MemoryModuleType.SNIFFER_SNIFFING_TARGET,
                pos -> vector(pos.getX(), pos.getY(), pos.getZ()));
            observeSnifferMemory(brain, memories, MemoryModuleType.SNIFFER_EXPLORED_POSITIONS, positions -> {
                var entries = new JsonArray();
                for (var position : positions) {
                    var pos = position.pos();
                    var entry = vector(pos.getX(), pos.getY(), pos.getZ());
                    var dimension = position.dimension().identifier();
                    entry.add(dimension.toString());
                    entries.add(entry);
                }

                return entries;
            });

            return row;
        }

        private static <T> void observeSnifferMemory(Brain<Sniffer> brain, JsonObject memories,
            MemoryModuleType<T> type, java.util.function.Function<T, JsonArray> encode) {
            var id = BuiltInRegistries.MEMORY_MODULE_TYPE.getKey(type);
            var key = id.toString();
            var memory = brain.getMemory(type);
            if (memory.isEmpty()) {
                memories.addProperty(key, "absent");
                return;
            }

            var value = encode.apply(memory.get());
            var ttl = brain.getTimeUntilExpiry(type);
            var expiry = ttl == Long.MAX_VALUE ? JsonNull.INSTANCE : new com.google.gson.JsonPrimitive(ttl);

            var row = new JsonObject();
            row.add("value", value);
            row.add("ttl", expiry);
            memories.add(key, row);
        }

        @SuppressWarnings("unchecked")
        private static <T> T snifferData(Sniffer sniffer, String field) {
            var accessor = (net.minecraft.network.syncher.EntityDataAccessor<T>)staticField(Sniffer.class, field);
            return sniffer.getEntityData().get(accessor);
        }

        private static JsonObject observeSniffer(Sniffer sniffer) {
            Sniffer.State state = snifferData(sniffer, "DATA_STATE");
            int dropSeedAt = snifferData(sniffer, "DATA_DROP_SEED_AT_TICK");

            var row = new JsonObject();
            row.addProperty("state", state.id());
            row.addProperty("dropSeedAt", dropSeedAt);
            row.addProperty("entityTick", sniffer.tickCount);

            row.addProperty("age", sniffer.getAge());
            row.addProperty("baby", sniffer.isBaby());
            row.addProperty("inLove", sniffer.getInLoveTime());

            row.addProperty("pose", sniffer.getPose().name());
            row.addProperty("width", sniffer.getBbWidth());
            row.addProperty("height", sniffer.getBbHeight());
            row.addProperty("eyeHeight", sniffer.getEyeHeight());

            row.addProperty("leftHanded", sniffer.isLeftHanded());
            row.addProperty("followRange", sniffer.getAttributeValue(Attributes.FOLLOW_RANGE));
            row.addProperty("water", sniffer.isInWater());
            row.addProperty("lava", sniffer.isInLava());

            row.addProperty("leashed", sniffer.isLeashed());
            var vehicle = sniffer.getVehicle();
            row.addProperty("vehicle", sniffer.isPassenger() ? vehicle.getId() : null);
            return row;
        }

        private static final class SnifferCapture implements GameEventListener {
            private static final Identifier DIG_LOOT = Identifier.parse("minecraft:gameplay/sniffer_digging");

            private final ServerLevel level;
            private final JsonObject input;

            private final BlockPositionSource eventPosition;
            private final List<SnifferActor> actors = new ArrayList<>();
            private final LoggedXoroshiro loot;

            private net.minecraft.world.level.gameevent.GameEventListenerRegistry registry;
            private TickListener listener;
            private int dropsMade;

            private JsonArray drops;
            private JsonArray experience;
            private JsonArray gameEvents;
            private JsonArray levelEvents;
            private JsonArray particles;
            private JsonArray feeding;

            private JsonObject reload;

            private record SnifferActor(Mob entity, TickRandom random, List<TickRandom> gates) {}

            SnifferCapture(ServerLevel level, JsonObject input) {
                this.level = level;
                this.input = input;

                var positionKey = input.has("snifferEventPosition") ? "snifferEventPosition" : "position";
                var at = corner(input.getAsJsonArray(positionKey));
                eventPosition = new BlockPositionSource(at);

                var lootWorldSeed = input.get("lootWorldSeed").getAsLong();
                loot = PiglinCapture.seedSequence(DIG_LOOT, lootWorldSeed);
                input.add("initialLootState", loot.state());
            }

            void addActor(Mob actor, TickRandom random, List<TickRandom> gates) {
                actors.add(new SnifferActor(actor, random, gates));
            }

            void start(TickListener listener) {
                this.listener = listener;
                listener.snifferCapture = this;

                var spawnActors = new JsonArray();
                for (var actor : actors) {
                    var row = observeActor(actor);
                    row.add("constructionDraws", actor.random().draws);
                    spawnActors.add(row);
                }

                input.add("spawnActors", spawnActors);

                var listenerPosition = eventPosition.getPosition(level).orElseThrow();
                var at = BlockPos.containing(listenerPosition);
                var section = net.minecraft.core.SectionPos.blockToSectionCoord(at.getY());
                var chunk = level.getChunkAt(at);
                registry = chunk.getListenerRegistry(section);
                registry.register(this);
            }

            void close() {
                registry.unregister(this);
                listener.snifferCapture = null;
            }

            void beginTick() {
                drops = new JsonArray();
                experience = new JsonArray();
                gameEvents = new JsonArray();
                levelEvents = new JsonArray();
                particles = new JsonArray();
                feeding = new JsonArray();
                reload = null;

                loot.draws = new JsonArray();
                for (var actor : actors) {
                    actor.random().draws = new JsonArray();
                    for (var gate : actor.gates()) {
                        gate.draws = new JsonArray();
                    }
                }
            }

            void tick(List<Mob> order) {
                SNIFFER_TICK_CAPTURE.set(this);
                try {
                    tickEntities(new ArrayList<>(order));
                } finally {
                    SNIFFER_TICK_CAPTURE.remove();
                }
            }

            TickRandom dropRandom() {
                var seed = input.get("dropSeed").getAsLong() + dropsMade;
                dropsMade++;
                return new TickRandom(seed);
            }

            boolean act(Sniffer sniffer, List<Mob> actors, ServerPlayer player, JsonObject action) {
                switch (action.get("kind").getAsString()) {
                    case "set_block" -> setBlock(level, action);
                    case "sniffer_cooldown" -> {
                        var brain = sniffer.getBrain();
                        if (!brain.hasMemoryValue(MemoryModuleType.SNIFF_COOLDOWN)) {
                            throw new IllegalStateException("Expected a native sniff cooldown before shortening it");
                        }

                        var ttl = action.get("ttl").getAsLong();
                        brain.setMemoryWithExpiry(
                            MemoryModuleType.SNIFF_COOLDOWN,
                            net.minecraft.util.Unit.INSTANCE,
                            ttl);
                    }
                    case "sniffer_explored" -> {
                        var positions = new ArrayList<GlobalPos>();
                        var dimension = level.dimension();
                        for (var entry : action.getAsJsonArray("positions")) {
                            var cell = corner(entry.getAsJsonArray());
                            var position = GlobalPos.of(dimension, cell);
                            positions.add(position);
                        }

                        var brain = sniffer.getBrain();
                        brain.setMemory(MemoryModuleType.SNIFFER_EXPLORED_POSITIONS, positions);
                    }
                    case "sniffer_feed" -> {
                        var target = sniffer;
                        if (action.has("actor")) {
                            var index = action.get("actor").getAsInt();
                            target = (Sniffer)actors.get(index);
                        }

                        var row = new JsonObject();
                        row.addProperty("target", target.getId());
                        row.addProperty("before", player.getMainHandItem().getCount());

                        var interaction = target.mobInteract(player, InteractionHand.MAIN_HAND);
                        row.addProperty("consumedAction", interaction.consumesAction());
                        row.addProperty("after", player.getMainHandItem().getCount());
                        feeding.add(row);
                    }

                    case "sniffer_leash" -> sniffer.setLeashedTo(player, true);
                    case "sniffer_unleash" -> sniffer.removeLeash();

                    case "sniffer_ride" -> {
                        var index = action.get("actor").getAsInt();
                        var vehicle = actors.get(index);
                        sniffer.startRiding(vehicle, true, false);
                    }

                    case "sniffer_dismount" -> sniffer.stopRiding();
                    default -> {
                        return false;
                    }
                }

                return true;
            }

            void afterReload(Sniffer sniffer, List<Mob> order, TickRandom random, int firstReloadDraw) {
                reload = new JsonObject();
                reload.add("sniffer", observeSniffer(sniffer));
                reload.add("brain", observeSnifferBrain(sniffer));

                var tickOrder = new JsonArray();
                for (var mob : order) {
                    tickOrder.add(mob.getId());
                }

                reload.add("tickOrder", tickOrder);

                var draws = new JsonArray();
                for (int index = firstReloadDraw; index < random.draws.size(); index++) {
                    draws.add(random.draws.get(index));
                }

                reload.add("loadDraws", draws);
            }

            void observeDrop(Entity entity) {
                if (entity instanceof ItemEntity item) {
                    var row = observeFrogDrop(item);
                    row.addProperty("pickupDelay", (Number)get(item, "pickupDelay"));
                    observeDropMotion(item, row);

                    drops.add(row);
                } else if (entity instanceof ExperienceOrb orb) {
                    var row = new JsonObject();
                    row.addProperty("id", orb.getId());
                    row.addProperty("value", orb.getValue());
                    row.add("position", BrainMobTicks.value(orb.position()));
                    observeDropMotion(orb, row);

                    experience.add(row);
                }
            }

            private static void observeDropMotion(Entity entity, JsonObject row) {
                row.add("motion", BrainMobTicks.value(entity.getDeltaMovement()));
                if (get(entity, "random") instanceof TickRandom random) {
                    row.add("constructionDraws", random.draws);
                    row.addProperty("nextRandom", random.peek());
                }
            }

            private static JsonObject observeActor(SnifferActor actor) {
                var entity = actor.entity();
                var type = BuiltInRegistries.ENTITY_TYPE.getKey(entity.getType());
                var random = actor.random();

                var row = new JsonObject();
                row.addProperty("id", entity.getId());
                row.addProperty("type", type.toString());
                row.add("position", BrainMobTicks.value(entity.position()));
                row.add("motion", BrainMobTicks.value(entity.getDeltaMovement()));
                row.addProperty("health", entity.getHealth());
                row.add("randomDraws", random.draws);
                row.addProperty("nextRandom", random.peek());

                if (entity instanceof Sniffer sniffer) {
                    row.add("sniffer", observeSniffer(sniffer));
                    row.add("brain", observeSnifferBrain(sniffer));
                    var gates = new JsonArray();
                    for (var gate : actor.gates()) {
                        gates.add(observeGate(gate));
                    }

                    row.add("gates", gates);
                }

                return row;
            }

            void observeTick(JsonObject row, Sniffer sniffer) {
                row.add("brain", observeSnifferBrain(sniffer));
                row.add("sniffer", observeSniffer(sniffer));

                var actorRows = new JsonArray();
                for (var actor : actors) {
                    actorRows.add(observeActor(actor));
                }

                row.add("actors", actorRows);

                row.add("drops", drops);
                row.add("experience", experience);
                row.add("gameEvents", gameEvents);
                row.add("levelEvents", levelEvents);
                row.add("particles", particles);
                row.add("broadcastOrder", listener.order);

                if (!feeding.isEmpty()) {
                    row.add("feeding", feeding);
                }

                if (!loot.draws.isEmpty()) {
                    row.add("lootDraws", loot.draws);
                    row.add("lootState", loot.state());
                }

                if (reload != null) {
                    row.add("snifferReload", reload);
                }
            }

            @Override
            public PositionSource getListenerSource() {
                return eventPosition;
            }

            @Override
            public int getListenerRadius() {
                return 24;
            }

            @Override
            public boolean handleGameEvent(ServerLevel level, net.minecraft.core.Holder<GameEvent> event,
                GameEvent.Context context, Vec3 position) {
                if (!(context.sourceEntity() instanceof Sniffer source)) {
                    return false;
                }

                var key = event.unwrapKey().orElseThrow();
                var name = key.identifier().toString();

                var row = new JsonObject();
                row.addProperty("id", name);
                row.addProperty("source", source.getId());
                row.add("position", BrainMobTicks.value(position));
                gameEvents.add(row);
                listener.order.add("gameEvent:" + name);
                return true;
            }

            void observePacket(net.minecraft.network.protocol.Packet<?> packet) {
                if (packet instanceof net.minecraft.network.protocol.game.ClientboundLevelEventPacket event) {
                    var row = new JsonObject();
                    var at = event.getPos();
                    row.addProperty("id", event.getType());
                    row.addProperty("data", event.getData());
                    row.add("position", vector(at.getX(), at.getY(), at.getZ()));

                    levelEvents.add(row);
                    listener.order.add("levelEvent:" + event.getType());
                } else if (packet
                    instanceof net.minecraft.network.protocol.game.ClientboundLevelParticlesPacket particle) {
                    var options = particle.particle();
                    var key = BuiltInRegistries.PARTICLE_TYPE.getKey(options.getType());
                    var name = key.toString();

                    var position = vector(particle.x(), particle.y(), particle.z());
                    var offset = vector(particle.xDist(), particle.yDist(), particle.zDist());

                    var row = new JsonObject();
                    row.addProperty("id", name);
                    row.add("position", position);
                    row.add("offset", offset);
                    row.addProperty("count", particle.count());
                    particles.add(row);
                    listener.order.add("particle:" + name);
                }
            }
        }

        private static JsonObject observeHorn(ItemEntity horn) {
            var row = new JsonObject();
            row.addProperty("id", horn.getId());
            var stack = horn.getItem();
            row.addProperty("item", BuiltInRegistries.ITEM.getKey(stack.getItem()).toString());
            var component = stack.get(DataComponents.INSTRUMENT);
            if (component == null) {
                row.add("instrument", JsonNull.INSTANCE);
            } else {
                var key = component.instrument().unwrapKey().orElseThrow();
                row.addProperty("instrument", key.identifier().toString());
            }

            row.add("position", vector(horn.getX(), horn.getY(), horn.getZ()));
            var motion = horn.getDeltaMovement();
            row.add("motion", vector(motion.x, motion.y, motion.z));
            return row;
        }

        // Only species with a block/item dispatch use this loop. Snapshot order follows EntityTickList.
        private static void tickBlockWorld(ServerLevel level, java.util.Collection<Entity> ordered,
            Runnable afterBlockEvents, java.util.function.Consumer<Entity> tickEntity, Runnable afterEntities) {
            try {
                var method = ServerLevel.class.getDeclaredMethod("runBlockEvents");
                method.setAccessible(true);
                method.invoke(level);
            } catch (ReflectiveOperationException error) {
                throw new IllegalStateException("Cannot tick arena block events", error);
            }

            afterBlockEvents.run();

            for (var entity : new ArrayList<>(ordered)) {
                if (!entity.isRemoved()) {
                    entity.checkDespawn();
                    if (!entity.isRemoved()) {
                        tickEntity.accept(entity);
                    }
                }
            }

            afterEntities.run();
            level.tickBlockEntities();
        }

        private abstract static class CombatCapture {
            record CapturedActor(Mob mob, TickRandom random, List<TickRandom> gates, String identity) {}

            final ServerLevel level;
            final JsonObject input;
            final List<CapturedActor> actors = new ArrayList<>();
            final Map<TickRandom, Integer> actionDraws = new java.util.IdentityHashMap<>();
            private final List<TickRandom> playerRandoms = new ArrayList<>();
            final com.mojang.serialization.DynamicOps<com.google.gson.JsonElement> itemOps;
            TickListener listener;
            JsonArray actionResults;
            JsonArray levelOffsets;
            JsonArray soundOrigins;
            JsonObject reloaded;
            JsonObject conversion;

            CombatCapture(ServerLevel level, JsonObject input) {
                this.level = level;
                this.input = input;
                itemOps = level.registryAccess().createSerializationContext(com.mojang.serialization.JsonOps.INSTANCE);
            }

            static CombatCapture create(ServerLevel level, JsonObject input) {
                return switch (input.get("mob").getAsString()) {
                    case "piglin" -> new PiglinCapture(level, input);
                    case "piglin_brute" -> new PiglinBruteCapture(level, input);
                    case "hoglin" -> new HoglinCapture(level, input);
                    default -> null;
                };
            }

            abstract void observeSpawn(Mob body, JsonObject spec, TickRandom random, TickRandom levelRandom);

            abstract boolean act(Mob mob, List<Mob> actors, List<ServerPlayer> players, JsonObject action);

            abstract void observeTick(JsonObject row, Mob mob, List<ServerPlayer> players, TickListener listener);

            abstract void afterReload(Mob mob, List<Mob> order, TickRandom random, int firstDraw);

            abstract void addNewMob(Mob parent, Mob child, TickRandom random, List<TickRandom> gates);

            void addActor(Mob mob, JsonObject spec, TickRandom random, List<TickRandom> gates, TickRandom levelRandom) {
                spec.add("constructionDraws", random.draws.deepCopy());
                observeSpawn(mob, spec, random, levelRandom);
                actors.add(new CapturedActor(mob, random, gates, null));
            }

            void start(List<ServerPlayer> players, TickListener listener) {
                this.listener = listener;
                listener.combatCapture = this;
                for (int index = 0; index < players.size(); index++) {
                    var random = new TickRandom(input.get("playerSeed").getAsLong() + index);
                    set(players.get(index), "random", random);
                    playerRandoms.add(random);
                }
            }

            void beginTick() {
                actionResults = new JsonArray();
                levelOffsets = new JsonArray();
                soundOrigins = new JsonArray();
                reloaded = null;
                conversion = null;
                actionDraws.clear();
                for (var actor : actors) {
                    actor.random().draws = new JsonArray();
                    for (var gate : actor.gates()) {
                        gate.draws = new JsonArray();
                    }
                }

                for (var random : playerRandoms) {
                    random.draws = new JsonArray();
                }
            }

            void tick(List<Mob> order, TickRandom levelRandom) {
                for (var actor : actors) {
                    actionDraws.put(actor.random(), actor.random().draws.size());
                }

                for (var random : playerRandoms) {
                    actionDraws.put(random, random.draws.size());
                }

                levelOffsets.add(levelRandom.draws.size());
                tickActorOrder(order, body -> {
                    levelOffsets.add(levelRandom.draws.size());
                    afterMobTick(body);
                });
            }

            void tickActorOrder(List<Mob> order, java.util.function.Consumer<Mob> afterActor) {
                for (var body : List.copyOf(order)) {
                    tickEntities(List.of(body));
                    afterActor.accept(body);
                }
            }

            void afterMobTick(Mob mob) {
            }

            void addRandom(JsonObject row, TickRandom random) {
                row.add("randomDraws", random.draws);
                row.addProperty("actionDraws", actionDraws.getOrDefault(random, 0));
                row.addProperty("nextRandom", random.peek());
            }

            JsonArray observePlayers(List<ServerPlayer> players) {
                var rows = new JsonArray();
                for (int index = 0; index < players.size(); index++) {
                    var target = players.get(index);
                    var row = observeLiving(target, null);
                    row.addProperty("mode", target.gameMode.getGameModeForPlayer().getName());
                    row.add("equipment", equipment(target));
                    addRandom(row, playerRandoms.get(index));
                    rows.add(row);
                }

                return rows;
            }

            static ServerPlayer player(List<ServerPlayer> players, JsonObject action) {
                return players.get(action.has("player") ? action.get("player").getAsInt() : 0);
            }

            JsonObject observeState(Mob mob, String identity) {
                var row = observeLiving(mob, identity);
                row.add("equipment", equipment(mob));
                row.addProperty("persistent", mob.isPersistenceRequired());
                row.addProperty("canPickUpLoot", mob.canPickUpLoot());
                row.addProperty("followRange", mob.getAttributeValue(Attributes.FOLLOW_RANGE));
                row.addProperty("attackDamage", mob.getAttributeValue(Attributes.ATTACK_DAMAGE));
                row.addProperty("aggressive", mob.isAggressive());
                row.addProperty("leftHanded", mob.isLeftHanded());
                row.addProperty("noAi", mob.isNoAi());
                row.add("navigationPath", path(mob.getNavigation().getPath()));
                row.addProperty("navigationSpeed", (Number)get(mob.getNavigation(), "speedModifier"));
                return row;
            }

            static JsonObject observeLiving(LivingEntity entity, String identity) {
                var row = new JsonObject();
                row.addProperty("id", entity.getId());
                row.addProperty("uuid", identity == null ? entity.getUUID().toString() : identity);
                row.addProperty("type", BuiltInRegistries.ENTITY_TYPE.getKey(entity.getType()).toString());
                row.addProperty("tickCount", entity.tickCount);

                row.addProperty("health", entity.getHealth());
                row.addProperty("maxHealth", entity.getMaxHealth());
                row.addProperty("absorption", entity.getAbsorptionAmount());
                row.addProperty("alive", entity.isAlive());
                row.addProperty("removed", entity.isRemoved());

                row.addProperty("hurtTime", entity.hurtTime);
                row.addProperty("damageCooldown", entity.damageCooldownTime);
                row.addProperty("swinging", entity.isSwinging());
                row.addProperty("swingAnimation", entity.getSwingAnimation(1));

                row.addProperty("pose", entity.getPose().name());
                row.addProperty("name", entity.hasCustomName() ? entity.getCustomName().getString() : null);

                row.add("position", BrainMobTicks.value(entity.position()));
                row.add("motion", BrainMobTicks.value(entity.getDeltaMovement()));
                row.add("effects", observeEffects(entity));

                return row;
            }

            private JsonObject equipment(LivingEntity entity) {
                var equipment = new JsonObject();
                for (var slot : EquipmentSlot.values()) {
                    var stack = entity.getItemBySlot(slot);
                    if (!stack.isEmpty()) {
                        var entry = new JsonObject();
                        entry.add("stack", ItemStack.CODEC.encodeStart(itemOps, stack).getOrThrow());
                        if (entity instanceof Mob mob) {
                            entry.addProperty("dropChance", mob.getDropChances().byEquipment(slot));
                        }

                        equipment.add(slot.getName(), entry);
                    }
                }

                return equipment;
            }

            CompoundTag packedBrain(Mob mob) {
                var output = net.minecraft.world.level.storage.TagValueOutput.createWithContext(
                    net.minecraft.util.ProblemReporter.DISCARDING, level.registryAccess());
                mob.saveWithoutId(output);
                return output.buildResult().getCompoundOrEmpty("Brain");
            }

            static CompoundTag decodeBrain(String encoded) {
                var bytes = java.util.Base64.getDecoder().decode(encoded);
                try (var input = new java.io.DataInputStream(new java.io.ByteArrayInputStream(bytes))) {
                    return net.minecraft.nbt.NbtIo.read(input);
                } catch (java.io.IOException error) {
                    throw new java.io.UncheckedIOException(error);
                }
            }

            static com.google.gson.JsonElement brainJson(CompoundTag tag) {
                return net.minecraft.nbt.NbtOps.INSTANCE.convertTo(com.mojang.serialization.JsonOps.INSTANCE, tag);
            }

            void observePacket(net.minecraft.network.protocol.Packet<?> packet) {
                if (soundOrigins == null) {
                    return;
                }

                if (packet instanceof net.minecraft.network.protocol.game.ClientboundSoundEntityPacket sound) {
                    var row = new JsonObject();
                    row.addProperty("entity", sound.getId());
                    row.addProperty("category", sound.getSource().getName());
                    soundOrigins.add(row);
                } else if (packet instanceof net.minecraft.network.protocol.game.ClientboundSoundPacket sound) {
                    var row = new JsonObject();
                    row.add("position", vector(sound.getX(), sound.getY(), sound.getZ()));
                    row.addProperty("category", sound.getSource().getName());
                    soundOrigins.add(row);
                }
            }

            static void placeForTick(Mob body, JsonObject action) {
                var at = action.getAsJsonArray("position");
                body.setPos(at.get(0).getAsDouble(), at.get(1).getAsDouble(), at.get(2).getAsDouble());
                body.setDeltaMovement(Vec3.ZERO);
                body.setOnGround(true);
            }

            static void addEffect(Mob body, JsonObject action) {
                var id = Identifier.parse(action.get("effect").getAsString());
                var effect = BuiltInRegistries.MOB_EFFECT.get(id).orElseThrow();
                body.addEffect(new net.minecraft.world.effect.MobEffectInstance(effect,
                    action.get("duration").getAsInt(), action.get("amplifier").getAsInt()));
            }

            static net.minecraft.world.damagesource.DamageSource damageSource(Mob body, Mob actor,
                List<ServerPlayer> players, JsonObject action) {
                var source = body.damageSources().generic();
                if (actor != null) {
                    source = body.damageSources().mobAttack(actor);
                } else if (action.has("player")) {
                    source = body.damageSources().playerAttack(player(players, action));
                }

                return source;
            }

            JsonObject observeReload(Mob mob, List<Mob> order, TickRandom random, int firstDraw, JsonObject brain) {
                var reloaded = new JsonObject();
                reloaded.add("state", observeState(mob, null));
                reloaded.add("brain", brain);
                reloaded.add("savedBrain", brainJson(decodeBrain(lastSave)));
                reloaded.add("loadedBrain", brainJson(decodeBrain(lastLoad)));
                reloaded.add("tickOrder", BrainMobTicks.value(order));
                var draws = new JsonArray();
                for (int index = firstDraw; index < random.draws.size(); index++) {
                    draws.add(random.draws.get(index));
                }

                reloaded.add("loadDraws", draws);
                return reloaded;
            }

            static void observeTrackers(JsonObject memories, Brain<?> brain) {
                AllayCapture.memory(memories, brain, MemoryModuleType.LOOK_TARGET, AllayCapture::tracker);
                AllayCapture.memory(memories, brain, MemoryModuleType.WALK_TARGET, walk -> {
                    var target = AllayCapture.tracker(walk.getTarget());
                    target.addProperty("speed", walk.getSpeedModifier());
                    target.addProperty("closeEnough", walk.getCloseEnoughDist());
                    return target;
                });

                AllayCapture.memory(memories, brain, MemoryModuleType.PATH, CombatCapture::path);
            }

            static void observeBrainStatus(JsonObject row, Brain<?> brain) {
                var activities = new JsonArray();
                brain.getActiveActivities().stream().map(net.minecraft.world.entity.schedule.Activity::getName)
                    .sorted().forEach(activities::add);
                row.add("activities", activities);
                var sensors = new JsonObject();
                var sensorMap = (Map<?, ?>)get(brain, "sensors");
                for (var entry : sensorMap.entrySet()) {
                    var type = (net.minecraft.world.entity.ai.sensing.SensorType<?>)entry.getKey();
                    sensors.addProperty(BuiltInRegistries.SENSOR_TYPE.getKey(type).toString(),
                        (Number)get(entry.getValue(), "timeToTick"));
                }

                row.add("sensors", sensors);
            }

            private static com.google.gson.JsonElement path(net.minecraft.world.level.pathfinder.Path path) {
                if (path == null) {
                    return JsonNull.INSTANCE;
                }

                var row = new JsonObject();
                row.add("nodes", BrainMobTicks.value(path));
                row.add("target", AllayCapture.blockPosition(path.getTarget()));
                row.addProperty("canReach", path.canReach());
                row.addProperty("nextIndex", path.getNextNodeIndex());
                row.addProperty("notStarted", path.notStarted());
                row.addProperty("done", path.isDone());

                var previous = path.getPreviousNode();
                row.add("previous", previous == null ? JsonNull.INSTANCE : vector(previous.x, previous.y, previous.z));
                row.add("next", path.isDone() ? JsonNull.INSTANCE : AllayCapture.blockPosition(path.getNextNodePos()));

                return row;
            }
        }

        private static final class PiglinCapture extends CombatCapture implements GameEventListener {
            private static final List<MemoryModuleType<?>> MEMORIES = List.of(
                MemoryModuleType.NEAREST_LIVING_ENTITIES, MemoryModuleType.NEAREST_VISIBLE_LIVING_ENTITIES,
                MemoryModuleType.NEAREST_PLAYERS, MemoryModuleType.NEAREST_VISIBLE_PLAYER,
                MemoryModuleType.NEAREST_VISIBLE_ATTACKABLE_PLAYER, MemoryModuleType.NEAREST_VISIBLE_ATTACKABLE_PLAYERS,
                MemoryModuleType.NEAREST_VISIBLE_WANTED_ITEM, MemoryModuleType.HURT_BY, MemoryModuleType.HURT_BY_ENTITY,
                MemoryModuleType.NEAREST_VISIBLE_NEMESIS, MemoryModuleType.NEAREST_VISIBLE_ZOMBIFIED,
                MemoryModuleType.NEAREST_TARGETABLE_PLAYER_NOT_WEARING_GOLD,
                MemoryModuleType.NEAREST_PLAYER_HOLDING_WANTED_ITEM, MemoryModuleType.NEAREST_VISIBLE_HUNTABLE_HOGLIN,
                MemoryModuleType.NEAREST_VISIBLE_BABY_HOGLIN, MemoryModuleType.NEARBY_ADULT_PIGLINS,
                MemoryModuleType.NEAREST_VISIBLE_ADULT_PIGLINS, MemoryModuleType.VISIBLE_ADULT_HOGLIN_COUNT,
                MemoryModuleType.VISIBLE_ADULT_PIGLIN_COUNT, MemoryModuleType.ATTACK_TARGET,
                MemoryModuleType.ATTACK_COOLING_DOWN, MemoryModuleType.CANT_REACH_WALK_TARGET_SINCE,
                MemoryModuleType.AVOID_TARGET, MemoryModuleType.INTERACTION_TARGET, MemoryModuleType.ANGRY_AT,
                MemoryModuleType.UNIVERSAL_ANGER, MemoryModuleType.HUNTED_RECENTLY, MemoryModuleType.ADMIRING_ITEM,
                MemoryModuleType.ADMIRING_DISABLED, MemoryModuleType.RIDE_TARGET, MemoryModuleType.DANCING);

            private static final List<MemoryModuleType<?>> STEP_MEMORIES = List.of(
                MemoryModuleType.ATTACK_TARGET, MemoryModuleType.ATTACK_COOLING_DOWN, MemoryModuleType.AVOID_TARGET,
                MemoryModuleType.ANGRY_AT, MemoryModuleType.UNIVERSAL_ANGER, MemoryModuleType.HUNTED_RECENTLY,
                MemoryModuleType.WALK_TARGET);

            private final boolean universalAnger;
            private final boolean forgiveDeadPlayers;
            private final boolean mobGriefing;

            private final BlockPos repellent;
            private final BlockPos door;
            private final Direction doorFacing;
            private final String weaponTrace;

            private final Map<EntityType<?>, Long> birthSeeds = new IdentityHashMap<>();
            private final Map<AbstractArrow, TickRandom> arrows = new LinkedHashMap<>();
            private final Map<ItemEntity, TickRandom> drops = new LinkedHashMap<>();
            private final Map<Mob, Mob> conversionParents = new IdentityHashMap<>();

            private final Map<ChunkPos, Visibility> previousVisibility = new LinkedHashMap<>();
            private net.minecraft.world.level.gameevent.GameEventListenerRegistry doorRegistry;
            private CapturedActor lead;
            private List<ServerPlayer> players;

            private JsonArray steps;
            private JsonArray doorEvents;

            private JsonArray nativeTickOrder;
            private JsonArray arrowBirths;
            private JsonArray arrowHits;
            private JsonArray itemBirths;
            private JsonArray conversions;
            private JsonArray spearContacts;

            private JsonObject preReloadWeapon;
            private ItemStack stowedWeapon = ItemStack.EMPTY;

            // The weapon and item cases tick the level's own entity list, so arrows and loose items move too.
            private final boolean nativeTicks;
            private final ItemTrace itemTrace;
            private final HuntTrace huntTrace;

            PiglinCapture(ServerLevel level, JsonObject input) {
                super(level, input);
                universalAnger = level.getGameRules().get(GameRules.UNIVERSAL_ANGER);
                forgiveDeadPlayers = level.getGameRules().get(GameRules.FORGIVE_DEAD_PLAYERS);
                mobGriefing = level.getGameRules().get(GameRules.MOB_GRIEFING);
                repellent = input.has("repellentSite") ? corner(input.getAsJsonArray("repellentSite")) : null;
                var doorSpec = input.getAsJsonObject("doorSite");
                door = doorSpec == null ? null : corner(doorSpec.getAsJsonArray("position"));
                doorFacing = doorSpec == null ? null : Direction.byName(doorSpec.get("facing").getAsString());
                weaponTrace = input.has("weaponTrace") ? input.get("weaponTrace").getAsString() : "";
                if (!weaponTrace.isEmpty() && !PiglinCaptureAgent.installed()) {
                    throw new IllegalStateException("Run the piglin weapon capture with -PiglinWeapons");
                }

                if (weaponTrace.equals("crossbow")) {
                    birthSeeds.put(EntityTypes.ARROW, input.get("projectileSeed").getAsLong());
                }

                if (weaponTrace.equals("conversion")) {
                    birthSeeds.put(EntityTypes.ZOMBIFIED_PIGLIN, input.get("childSeed").getAsLong());
                    birthSeeds.put(EntityTypes.ITEM, input.get("itemSeed").getAsLong());
                }

                itemTrace = input.has("itemTrace") && input.get("itemTrace").getAsBoolean() ? new ItemTrace() : null;
                nativeTicks = itemTrace != null || !weaponTrace.isEmpty();
                if (itemTrace != null) {
                    if (!PiglinCaptureAgent.installed()) {
                        throw new IllegalStateException("Run the piglin item capture with -PiglinItems");
                    }

                    birthSeeds.put(EntityTypes.ITEM, input.get("itemSeed").getAsLong());
                }

                huntTrace = input.has("huntTrace") && input.get("huntTrace").getAsBoolean() ? new HuntTrace() : null;
                if (huntTrace != null && itemTrace == null) {
                    throw new IllegalArgumentException("A hunt case also needs itemTrace, for the loot it drops");
                }
            }

            void finishConstruction(Mob mob, JsonObject spec, TickRandom random) {
                spec.add("constructionDraws", random.draws);
                spec.add("constructedNbt", brainJson(spawnNbt(mob)));
                random.draws = new JsonArray();
            }

            void setLead(Mob mob, TickRandom random, List<TickRandom> gates) {
                lead = new CapturedActor(mob, random, gates, null);
            }

            @Override
            void addActor(Mob mob, JsonObject spec, TickRandom random, List<TickRandom> gates, TickRandom levelRandom) {
                observeSpawn(mob, spec, random, levelRandom);
                actors.add(new CapturedActor(mob, random, gates, null));
            }

            @Override
            void observeSpawn(Mob mob, JsonObject spec, TickRandom random, TickRandom levelRandom) {
                if (itemTrace != null) {
                    // Placement makes every captured mob persistent. Here the item it takes has to do that.
                    set(mob, "persistenceRequired", false);
                }

                spec.add("spawnState", observeState(mob, null));
                spec.add("spawnBrain", observeBrain(mob.getBrain()));
                var state = spawnNbt(mob);
                spec.add("spawnNbt", brainJson(state));
                var tag = state.getCompoundOrEmpty("Brain");
                spec.add("savedSpawnBrain", brainJson(tag));
                spec.addProperty("spawnBrainNbt", encode(tag));
                spec.add("spawnMobDraws", random.draws);
                spec.addProperty("nextSpawnRandom", random.peek());
                spec.addProperty("nextSpawnLevel", levelRandom.peek());
                spec.addProperty("spawnLevelDrawsEnd", levelRandom.draws.size());

                if (weaponTrace.equals("spear") && spec == input) {
                    var weapon = mob.getMainHandItem();
                    var kinetic = weapon.get(DataComponents.KINETIC_WEAPON);
                    spec.add("kineticWeapon", KineticWeapon.CODEC.encodeStart(itemOps, kinetic).getOrThrow());
                    var range = mob.getAttackRangeWith(weapon);
                    spec.add("kineticAttackRange", AttackRange.CODEC.encodeStart(itemOps, range).getOrThrow());
                }

                if (mob instanceof AbstractPiglin piglin && spec.has("immune")) {
                    piglin.setImmuneToZombification(spec.get("immune").getAsBoolean());
                }

                if (huntTrace != null && mob instanceof Hoglin hoglin && spec.has("immune")) {
                    hoglin.setImmuneToZombification(spec.get("immune").getAsBoolean());
                }
            }

            private CompoundTag spawnNbt(Mob mob) {
                var output = TagValueOutput.createWithContext(
                    net.minecraft.util.ProblemReporter.DISCARDING, level.registryAccess());
                mob.saveWithoutId(output);
                var all = output.buildResult();
                var selected = new CompoundTag();
                for (var key : List.of("Brain", "UUID", "Rotation", "equipment", "drop_chances",
                    "LeftHanded", "CanPickUpLoot", "PersistenceRequired", "IsBaby", "Age", "CannotHunt",
                    "IsImmuneToZombification", "TimeInOverworld")) {
                    if (all.contains(key)) {
                        selected.put(key, all.get(key));
                    }
                }

                if (all.contains("attributes")) {
                    // Attribute instances are mapped by registry id, but vanilla saves them as a list.
                    var attributes = all.getListOrEmpty("attributes");
                    var sorted = new net.minecraft.nbt.ListTag();
                    attributes.compoundStream()
                        .sorted(java.util.Comparator.comparing(tag -> tag.getStringOr("id", "")))
                        .forEach(sorted::add);
                    selected.put("attributes", sorted);
                }

                return selected;
            }

            static TickRandom seedGate(long seed, String activity, int priority, ShufflingList<?> children) {
                var label = activity + ":" + priority;
                var offset = switch (label) {
                    case "idle:15" -> 0;
                    case "idle:16" -> 1;
                    case "avoid:11" -> 2;
                    case "avoid:12" -> 3;
                    case "celebrate:15" -> 4;
                    default -> throw new IllegalArgumentException("Unknown piglin gate " + label);
                };

                var random = new TickRandom(seed + offset);
                random.gateActivity = label;
                random.gateChildren = children;
                random.initialGateOrder = children.stream().toList();
                return random;
            }

            void setRules() {
                if (nativeTicks) {
                    enableArenaEntityTicks();
                }

                if (itemTrace != null) {
                    itemTrace.seedBarter();
                }

                if (huntTrace != null) {
                    huntTrace.seedLoot();
                }

                level.getGameRules().set(GameRules.UNIVERSAL_ANGER, input.get("universalAnger").getAsBoolean(), server);
                level.getGameRules().set(GameRules.FORGIVE_DEAD_PLAYERS, input.get("forgiveDeadPlayers").getAsBoolean(),
                    server);
                level.getGameRules().set(GameRules.MOB_GRIEFING, input.get("mobGriefing").getAsBoolean(), server);
            }

            @SuppressWarnings("unchecked")
            private void enableArenaEntityTicks() {
                var manager = (PersistentEntitySectionManager<?>)get(level, "entityManager");
                var visibility =
                    (it.unimi.dsi.fastutil.longs.Long2ObjectMap<Visibility>)get(manager, "chunkVisibility");
                // The fixed block view loads chunks for queries. Enable their native entity tick callbacks too.
                for (var chunk : ARENA_CHUNKS) {
                    previousVisibility.put(chunk, visibility.get(chunk.pack()));
                    manager.updateChunkStatus(chunk, Visibility.TICKING);
                }
            }

            @Override
            void start(List<ServerPlayer> players, TickListener listener) {
                super.start(players, listener);
                this.players = players;
                if (door != null) {
                    doorRegistry = level.getChunkAt(door)
                        .getListenerRegistry(SectionPos.blockToSectionCoord(door.getY()));
                    doorRegistry.register(this);
                }

                if (huntTrace != null) {
                    huntTrace.start();
                }

                input.add("beforeFirstTick", combatMemories());
            }

            void close() {
                if (doorRegistry != null) {
                    doorRegistry.unregister(this);
                }

                level.getGameRules().set(GameRules.UNIVERSAL_ANGER, universalAnger, server);
                level.getGameRules().set(GameRules.FORGIVE_DEAD_PLAYERS, forgiveDeadPlayers, server);
                level.getGameRules().set(GameRules.MOB_GRIEFING, mobGriefing, server);
                if (!previousVisibility.isEmpty()) {
                    var manager = (PersistentEntitySectionManager<?>)get(level, "entityManager");
                    previousVisibility.forEach(manager::updateChunkStatus);
                }

                if (huntTrace != null) {
                    huntTrace.requireSeededLoot();
                }

                if (itemTrace != null) {
                    server.getRandomSequences().clear();
                }
            }

            @Override
            void beginTick() {
                super.beginTick();
                steps = new JsonArray();
                doorEvents = new JsonArray();

                if (nativeTicks) {
                    nativeTickOrder = new JsonArray();
                    arrowBirths = new JsonArray();
                    arrowHits = new JsonArray();
                    itemBirths = new JsonArray();
                    conversions = new JsonArray();
                    spearContacts = new JsonArray();

                    preReloadWeapon = null;
                    arrows.values().forEach(random -> random.draws = new JsonArray());
                    drops.values().forEach(random -> random.draws = new JsonArray());
                }

                if (itemTrace != null) {
                    itemTrace.beginTick();
                }

                if (huntTrace != null) {
                    huntTrace.beginTick();
                }
            }

            @Override
            boolean act(Mob mob, List<Mob> actors, List<ServerPlayer> players, JsonObject action) {
                if (itemTrace == null) {
                    return applyAction(mob, actors, players, action);
                }

                // An action can make items of its own: a hit piglin throws, a dead one drops.
                itemTrace.acted = true;
                PIGLIN_BIRTH_CAPTURE.set(this);
                try {
                    if (itemTrace.act(action)) {
                        return true;
                    }

                    var applied = huntTrace != null && huntTrace.act(mob, actors, players, action);
                    if (!applied) {
                        applied = applyAction(mob, actors, players, action);
                    }

                    itemTrace.findBirths("action", null);
                    return applied;
                } finally {
                    PIGLIN_BIRTH_CAPTURE.remove();
                }
            }

            private boolean applyAction(Mob mob, List<Mob> actors, List<ServerPlayer> players, JsonObject action) {
                switch (action.get("kind").getAsString()) {
                    case "mob_place" -> placeForTick(recipient(mob, actors, action), action);
                    case "mob_equip" -> equip(recipient(mob, actors, action), action);
                    case "mob_effect" -> addEffect(recipient(mob, actors, action), action);

                    case "piglin_stow_crossbow" -> {
                        stowedWeapon = mob.getMainHandItem();
                        equip(mob, action);
                    }
                    case "piglin_restore_crossbow" -> {
                        mob.setItemInHand(InteractionHand.MAIN_HAND, stowedWeapon);
                        stowedWeapon = ItemStack.EMPTY;
                    }

                    case "piglin_cannot_hunt" -> set(recipient(mob, actors, action), "cannotHunt",
                        action.get("value").getAsBoolean());
                    case "piglin_exposure" -> ((AbstractPiglin)recipient(mob, actors, action))
                        .setTimeInOverworld(action.get("value").getAsInt());
                    case "piglin_immunity" -> ((AbstractPiglin)recipient(mob, actors, action))
                        .setImmuneToZombification(action.get("value").getAsBoolean());
                    case "piglin_no_ai" -> recipient(mob, actors, action).setNoAi(action.get("value").getAsBoolean());
                    case "piglin_can_pick_up_loot" -> recipient(mob, actors, action)
                        .setCanPickUpLoot(action.get("value").getAsBoolean());

                    case "piglin_inventory" -> {
                        var piglin = (Piglin)recipient(mob, actors, action);
                        var item = BuiltInRegistries.ITEM.getValue(Identifier.parse(action.get("item").getAsString()));
                        var stack = new ItemStack(item, action.get("count").getAsInt());
                        piglin.getInventory().setItem(action.get("slot").getAsInt(), stack);
                    }

                    case "piglin_interact" -> {
                        var body = recipient(mob, actors, action);
                        var result = body.interact(player(players, action), InteractionHand.MAIN_HAND, Vec3.ZERO);

                        var row = new JsonObject();
                        row.addProperty("kind", "interact");
                        row.addProperty("actor", body.getId());
                        row.addProperty("consumed", result.consumesAction());
                        actionResults.add(row);
                    }

                    case "piglin_baby" -> ((AbstractPiglin)recipient(mob, actors, action))
                        .setBaby(action.get("value").getAsBoolean());
                    case "hoglin_baby" -> ((Hoglin)recipient(mob, actors, action))
                        .setBaby(action.get("value").getAsBoolean());

                    case "mob_hurt" -> {
                        var from = action.get("attacker");
                        var attacker = from == null ? null : actors.get(from.getAsInt());
                        var body = recipient(mob, actors, action);
                        hurt(body, damageSource(body, attacker, players, action), action);
                    }

                    case "player_max_health" -> {
                        var target = player(players, action);
                        target.getAttribute(Attributes.MAX_HEALTH).setBaseValue(action.get("value").getAsDouble());
                        target.setHealth(target.getMaxHealth());
                    }

                    case "player_hurt" -> {
                        var target = player(players, action);
                        hurt(target, target.damageSources().generic(), action);
                    }

                    case "forgive_dead_players" -> level.getGameRules().set(GameRules.FORGIVE_DEAD_PLAYERS,
                        action.get("value").getAsBoolean(), server);
                    case "mob_griefing" -> level.getGameRules().set(GameRules.MOB_GRIEFING,
                        action.get("value").getAsBoolean(), server);

                    case "set_block" -> setBlock(level, action);
                    case "campfire_lit" -> {
                        var lit = net.minecraft.world.level.block.CampfireBlock.LIT;
                        var state = Blocks.SOUL_CAMPFIRE.defaultBlockState().setValue(lit,
                            action.get("value").getAsBoolean());
                        level.setBlock(repellent, state, 818);
                        level.getPathTypeCache().invalidate(repellent);
                    }

                    case "place_door" -> placeDoor();
                    default -> {
                        return false;
                    }
                }

                return true;
            }

            private static Mob recipient(Mob lead, List<Mob> actors, JsonObject action) {
                var index = action.get("actor");
                return index == null ? lead : actors.get(index.getAsInt());
            }

            private void hurt(LivingEntity body, net.minecraft.world.damagesource.DamageSource source,
                JsonObject action) {
                var result = new JsonObject();
                result.addProperty("kind", "hurt");
                result.addProperty("victim", body.getId());
                result.add("attacker", source.getEntity() == null ? JsonNull.INSTANCE
                    : BrainMobTicks.value(source.getEntity()));
                result.addProperty("healthBefore", body.getHealth());
                result.addProperty("accepted", body.hurtServer(level, source, action.get("amount").getAsFloat()));
                result.addProperty("healthAfter", body.getHealth());
                result.add("combatMemories", combatMemories());
                actionResults.add(result);
            }

            private void placeDoor() {
                var state = Blocks.OAK_DOOR.defaultBlockState().setValue(DoorBlock.FACING, doorFacing);
                level.setBlock(door, state.setValue(DoorBlock.HALF, DoubleBlockHalf.LOWER), 818);
                level.setBlock(door.above(), state.setValue(DoorBlock.HALF, DoubleBlockHalf.UPPER), 818);
                level.getPathTypeCache().invalidate(door);
                level.getPathTypeCache().invalidate(door.above());
            }

            @Override
            void tick(List<Mob> order, TickRandom levelRandom) {
                var before = new JsonObject();
                before.add("combatMemories", combatMemories());
                if (!weaponTrace.isEmpty()) {
                    before.add("weapon", observeWeapon((Piglin)lead.mob()));
                }

                steps.add(before);
                if (itemTrace != null && itemTrace.acted) {
                    itemTrace.afterActions = itemTrace.carried();
                }

                if (huntTrace != null) {
                    huntTrace.beforeMobTicks(before);
                }

                super.tick(order, levelRandom);
            }

            @Override
            void tickActorOrder(List<Mob> order, java.util.function.Consumer<Mob> afterActor) {
                if (!nativeTicks) {
                    super.tickActorOrder(order, afterActor);
                    return;
                }

                // Keep the arena and its hand-controlled players. Use the level's actual snapshot of ticking entities.
                var tickList = (EntityTickList)get(level, "entityTickList");
                PIGLIN_BIRTH_CAPTURE.set(this);
                try {
                    tickList.forEach(entity -> {
                        if (entity.isRemoved() || entity instanceof Player) {
                            return;
                        }

                        entity.checkDespawn();
                        if (entity.isRemoved()) {
                            return;
                        }

                        // As ServerLevel.tick does, leave a rider to the tick of what it rides.
                        var vehicle = entity.getVehicle();
                        if (vehicle != null) {
                            if (!vehicle.isRemoved() && vehicle.hasPassenger(entity)) {
                                return;
                            }

                            entity.stopRiding();
                        }

                        nativeTickOrder.add(entity.getId());
                        if (huntTrace != null) {
                            huntTrace.tickWithRiders(entity);
                        } else {
                            level.tickNonPassenger(entity);
                        }

                        if (entity instanceof Mob mob && order.contains(mob)) {
                            findBirths(mob);
                            afterActor.accept(mob);
                        }
                    });
                } finally {
                    PIGLIN_BIRTH_CAPTURE.remove();
                }
            }

            RandomSource danceRandom(long gameTime, LivingEntity body) {
                return huntTrace == null ? RandomSource.createThreadLocalInstance(gameTime)
                    : huntTrace.danceRandom(gameTime, body);
            }

            RandomSource birthRandom(EntityType<?> type) {
                var seed = birthSeeds.get(type);
                if (seed == null) {
                    return RandomSource.create();
                }

                birthSeeds.put(type, seed + 1);
                return new TickRandom(seed);
            }

            private List<Entity> entitiesById() {
                var entities = new ArrayList<Entity>();
                level.getAllEntities().forEach(entities::add);
                entities.sort(java.util.Comparator.comparingInt(Entity::getId));
                return entities;
            }

            private void findBirths(Mob parent) {
                if (itemTrace != null) {
                    itemTrace.findBirths("tick", parent);
                    return;
                }

                for (var entity : entitiesById()) {
                    if (entity instanceof AbstractArrow arrow && !arrows.containsKey(arrow)) {
                        var random = (TickRandom)get(arrow, "random");
                        arrows.put(arrow, random);
                        arrowBirths.add(observeArrow(arrow, random));
                    } else if (weaponTrace.equals("conversion") && entity instanceof ItemEntity item
                        && !drops.containsKey(item)) {
                        var random = (TickRandom)get(item, "random");
                        drops.put(item, random);

                        var birth = observeDrop(item, random);
                        birth.addProperty("source", parent.getId());
                        itemBirths.add(birth);
                    } else if (weaponTrace.equals("conversion") && entity instanceof ZombifiedPiglin child
                        && child.tickCount == 0) {
                        conversionParents.putIfAbsent(child, parent);
                    }
                }
            }

            @Override
            void afterMobTick(Mob mob) {
                var step = new JsonObject();
                step.addProperty("id", mob.getId());
                step.add("combatMemories", combatMemories());
                step.add("leadStream", stream(lead));
                var actorStreams = new JsonArray();
                for (var actor : actors) {
                    actorStreams.add(stream(actor));
                }

                step.add("actorStreams", actorStreams);
                var playerStreams = new JsonArray();
                for (var player : players) {
                    var random = (TickRandom)get(player, "random");
                    var cursor = new JsonObject();
                    cursor.addProperty("drawsEnd", random.draws.size());
                    cursor.addProperty("next", random.peek());
                    playerStreams.add(cursor);
                }

                step.add("playerStreams", playerStreams);
                var levelRandom = (TickRandom)get(level, "random");
                step.addProperty("levelDrawsEnd", levelRandom.draws.size());
                step.addProperty("nextLevel", levelRandom.peek());
                var soundRandom = (SoundSeedRandom)get(level, "soundSeedGenerator");
                step.addProperty("soundDrawsEnd", soundRandom.draws.size());
                step.addProperty("nextSound", soundRandom.peek());
                step.addProperty("broadcastEnd", listener.order.size());
                if (!weaponTrace.isEmpty() && mob == lead.mob()) {
                    step.add("weapon", observeWeapon((Piglin)mob));
                    if (weaponTrace.equals("spear")) {
                        recordSpearContacts((Piglin)mob);
                    }
                }

                if (huntTrace != null) {
                    huntTrace.addStep(step);
                }

                steps.add(step);
            }

            private static JsonObject stream(CapturedActor actor) {
                var row = new JsonObject();
                row.addProperty("drawsEnd", actor.random().draws.size());
                row.addProperty("next", actor.random().peek());
                var gates = new JsonArray();
                for (var gate : actor.gates()) {
                    var observed = observeGate(gate);
                    observed.remove("draws");
                    observed.addProperty("drawsEnd", gate.draws.size());
                    gates.add(observed);
                }

                row.add("gates", gates);
                return row;
            }

            private JsonArray combatMemories() {
                var snapshots = new JsonArray();
                snapshots.add(combatMemories(lead.mob()));
                for (var actor : actors) {
                    if (actor.mob() instanceof AbstractPiglin) {
                        snapshots.add(combatMemories(actor.mob()));
                    }
                }

                return snapshots;
            }

            private static JsonObject combatMemories(Mob mob) {
                var row = new JsonObject();
                row.addProperty("id", mob.getId());
                var brain = mob.getBrain();
                for (var type : STEP_MEMORIES) {
                    var key = BuiltInRegistries.MEMORY_MODULE_TYPE.getKey(type).getPath();
                    row.add(key, BrainMobTicks.memory(brain, type));
                }

                return row;
            }

            void beforeReload() {
                if (!weaponTrace.isEmpty()) {
                    preReloadWeapon = observeWeapon((Piglin)lead.mob());
                }

                if (itemTrace != null) {
                    itemTrace.acted = true;
                    itemTrace.savedItems = itemTrace.savedTags(lead.mob());
                }
            }

            @Override
            void afterReload(Mob mob, List<Mob> order, TickRandom random, int firstDraw) {
                reloaded = observeReload(mob, order, random, firstDraw, observeBrain(mob.getBrain()));
                if (preReloadWeapon != null) {
                    reloaded.add("weaponBefore", preReloadWeapon);
                    reloaded.add("weaponAfter", observeWeapon((Piglin)mob));
                }

                if (itemTrace != null) {
                    reloaded.add("savedItems", itemTrace.savedItems);
                    reloaded.add("loadedItems", itemTrace.savedTags(mob));
                }
            }

            boolean isConversionChild(Mob child) {
                return conversionParents.containsKey(child);
            }

            @Override
            void addNewMob(Mob parent, Mob child, TickRandom random, List<TickRandom> gates) {
                var source = conversionParents.get(child);
                if (source == null) {
                    throw new IllegalStateException("Unexpected actor birth in piglin capture: " + child.getType());
                }

                actors.add(new CapturedActor(child, random, gates, null));
                var birth = observeState(child, null);
                birth.addProperty("source", source.getId());
                birth.addProperty("sourceRemoved", source.isRemoved());
                birth.addProperty("sourceExposure", (Number)get(source, "timeInOverworld"));
                birth.add("brain", observeBrain(child.getBrain()));
                birth.add("constructionDraws", random.draws.deepCopy());
                birth.addProperty("nextRandom", random.peek());
                conversions.add(birth);
            }

            private JsonObject observeWeapon(Piglin piglin) {
                var row = new JsonObject();
                row.addProperty("using", piglin.isUsingItem());
                row.addProperty("hand", piglin.isUsingItem() ? piglin.getUsedItemHand().name() : null);
                row.addProperty("useTicks", piglin.getTicksUsingItem());
                row.addProperty("remainingUseTicks", piglin.getUseItemRemainingTicks());
                row.add("useItem", observeStack(piglin.getUseItem()));
                row.add("mainhand", observeStack(piglin.getMainHandItem()));
                row.add("offhand", observeStack(piglin.getOffhandItem()));

                if (weaponTrace.equals("crossbow")) {
                    var crossbow = findCrossbow(piglin.getBrain());
                    row.addProperty("crossbowRunning", crossbow.getStatus() == Behavior.Status.RUNNING);
                    row.addProperty("crossbowState", get(crossbow, "crossbowState").toString());
                    row.addProperty("attackDelay", (Number)get(crossbow, "attackDelay"));
                    row.addProperty("charging", piglin.getEntityData().get(CHARGING_CROSSBOW));
                    row.addProperty("strafeForwards", (Number)get(piglin.getMoveControl(), "strafeForwards"));
                    row.addProperty("strafeRight", (Number)get(piglin.getMoveControl(), "strafeRight"));
                    row.addProperty("forwardInput", piglin.zza);
                    row.addProperty("sidewaysInput", piglin.xxa);
                    row.add("stowedWeapon", observeStack(stowedWeapon));
                }

                if (weaponTrace.equals("spear")) {
                    var memories = new JsonObject();
                    var brain = piglin.getBrain();
                    memory(memories, brain, MemoryModuleType.SPEAR_STATUS, status ->
                        new com.google.gson.JsonPrimitive(status.name()));
                    memory(memories, brain, MemoryModuleType.SPEAR_ENGAGE_TIME, BrainMobTicks::value);
                    memory(memories, brain, MemoryModuleType.SPEAR_CHARGE_POSITION, BrainMobTicks::value);
                    memory(memories, brain, MemoryModuleType.SPEAR_FLEEING_TIME, BrainMobTicks::value);
                    memory(memories, brain, MemoryModuleType.SPEAR_FLEEING_POSITION, BrainMobTicks::value);
                    row.add("spearMemories", memories);
                }

                if (weaponTrace.equals("conversion")) {
                    var inventory = new JsonArray();
                    var container = piglin.getInventory();
                    for (int slot = 0; slot < container.getContainerSize(); slot++) {
                        inventory.add(observeStack(container.getItem(slot)));
                    }

                    row.add("inventory", inventory);
                }

                return row;
            }

            @SuppressWarnings("unchecked")
            private static final net.minecraft.network.syncher.EntityDataAccessor<Boolean> CHARGING_CROSSBOW =
                (net.minecraft.network.syncher.EntityDataAccessor<Boolean>)staticField(Piglin.class,
                    "DATA_IS_CHARGING_CROSSBOW");

            @SuppressWarnings("unchecked")
            private static final net.minecraft.network.syncher.EntityDataAccessor<Boolean> IS_DANCING =
                (net.minecraft.network.syncher.EntityDataAccessor<Boolean>)staticField(Piglin.class, "DATA_IS_DANCING");

            @SuppressWarnings("unchecked")
            private static final net.minecraft.network.syncher.EntityDataAccessor<Boolean> ARROW_IN_GROUND =
                (net.minecraft.network.syncher.EntityDataAccessor<Boolean>)staticField(
                    AbstractArrow.class,
                    "IN_GROUND");

            private static CrossbowAttack<?, ?> findCrossbow(Brain<?> brain) {
                var priorities = (Map<?, ?>)get(brain, "availableBehaviorsByPriority");
                for (var activities : priorities.values()) {
                    for (var behaviors : ((Map<?, ?>)activities).values()) {
                        for (var behavior : (Set<?>)behaviors) {
                            if (behavior instanceof CrossbowAttack<?, ?> crossbow) {
                                return crossbow;
                            }
                        }
                    }
                }

                throw new IllegalStateException("Piglin brain has no crossbow behavior");
            }

            private JsonElement observeStack(ItemStack stack) {
                return stack == null || stack.isEmpty() ? JsonNull.INSTANCE
                    : ItemStack.CODEC.encodeStart(itemOps, stack).getOrThrow();
            }

            private void recordSpearContacts(Piglin piglin) {
                var contacts = (Map<?, ?>)get(piglin, "recentKineticEnemies");
                if (contacts == null) return;

                for (var target : players) {
                    if (!Long.valueOf(level.getGameTime()).equals(contacts.get(target))) {
                        continue;
                    }

                    var row = new JsonObject();
                    row.addProperty("source", piglin.getId());
                    row.addProperty("target", target.getId());
                    row.addProperty("useTicks", piglin.getTicksUsingItem());
                    row.addProperty("healthAfter", target.getHealth());
                    row.add("targetMotionAfter", BrainMobTicks.value(target.getDeltaMovement()));
                    row.addProperty("damaged", (long)get(target, "lastDamageStamp") == level.getGameTime());
                    spearContacts.add(row);
                }
            }

            void projectileHit(Projectile projectile, HitResult hit) {
                var row = new JsonObject();
                row.addProperty("id", projectile.getId());
                row.addProperty("kind", hit.getType().name());
                row.add("position", BrainMobTicks.value(hit.getLocation()));

                if (hit instanceof EntityHitResult entityHit) {
                    var target = entityHit.getEntity();
                    row.addProperty("target", target.getId());
                    if (target instanceof LivingEntity living) {
                        row.addProperty("healthBefore", living.getHealth());
                    }
                } else if (hit instanceof BlockHitResult blockHit) {
                    row.add("block", AllayCapture.blockPosition(blockHit.getBlockPos()));
                    row.addProperty("face", blockHit.getDirection().getName());
                }

                arrowHits.add(row);
            }

            private JsonObject observeArrow(AbstractArrow arrow, TickRandom random) {
                var row = observeBirthEntity(arrow, random);
                var owner = arrow.getOwner();
                row.addProperty("owner", owner == null ? null : owner.getId());
                row.add("ammunition", observeStack(arrow.getPickupItemStackOrigin()));
                row.add("weapon", observeStack(arrow.getWeaponItem()));
                row.addProperty("inGround", arrow.getEntityData().get(ARROW_IN_GROUND));
                return row;
            }

            private JsonObject observeDrop(ItemEntity item, TickRandom random) {
                var row = observeBirthEntity(item, random);
                row.add("stack", observeStack(item.getItem()));
                row.addProperty("pickupDelay", (Number)get(item, "pickupDelay"));
                row.addProperty("age", item.getAge());
                return row;
            }

            private static JsonObject observeBirthEntity(Entity entity, TickRandom random) {
                var row = new JsonObject();
                row.addProperty("id", entity.getId());
                row.addProperty("uuid", entity.getUUID().toString());
                row.addProperty("tickCount", entity.tickCount);
                row.addProperty("removed", entity.isRemoved());
                row.add("position", BrainMobTicks.value(entity.position()));
                row.add("motion", BrainMobTicks.value(entity.getDeltaMovement()));
                row.add("randomDraws", random.draws.deepCopy());
                row.addProperty("nextRandom", random.peek());
                return row;
            }

            @Override
            void observeTick(JsonObject row, Mob mob, List<ServerPlayer> players, TickListener listener) {
                row.add("piglin", observeState(mob, null));
                row.add("brain", observeBrain(mob.getBrain()));
                var observedActors = new JsonArray();
                for (var actor : actors) {
                    var body = actor.mob();
                    var state = observeState(body, actor.identity());
                    state.add("brain", huntTrace != null && body instanceof Hoglin
                        ? HoglinCapture.observeBrain(body) : observeBrain(body.getBrain()));
                    if (huntTrace != null && body instanceof Hoglin hoglin) {
                        state.add("hoglin", HuntTrace.observeHoglin(hoglin));
                    }

                    state.add("control", observeControl(body, players.getFirst()));
                    addRandom(state, actor.random());
                    var gates = new JsonArray();
                    for (var gate : actor.gates()) {
                        gates.add(observeGate(gate));
                    }

                    state.add("gates", gates);
                    observedActors.add(state);
                }

                row.add("actors", observedActors);
                row.add("players", observePlayers(players));
                row.add("actionResults", actionResults);
                row.add("actorSteps", steps);
                row.add("levelDrawOffsets", levelOffsets);
                row.add("soundOrigins", soundOrigins);
                row.add("broadcastOrder", listener.order);
                if (repellent != null) {
                    row.addProperty("repellentState", level.getBlockState(repellent).toString());
                }

                if (door != null) {
                    var states = new JsonObject();
                    states.addProperty("lower", level.getBlockState(door).toString());
                    states.addProperty("upper", level.getBlockState(door.above()).toString());
                    row.add("door", states);
                    row.add("doorEvents", doorEvents);
                }

                if (reloaded != null) {
                    row.add("piglinReload", reloaded);
                }

                if (!weaponTrace.isEmpty()) {
                    row.add("weapon", observeWeapon((Piglin)mob));
                    row.add("nativeTickOrder", nativeTickOrder);
                }

                if (itemTrace != null) {
                    row.add("nativeTickOrder", nativeTickOrder);
                    itemTrace.observeTick(row);
                }

                if (huntTrace != null) {
                    huntTrace.observeTick(row);
                }

                if (weaponTrace.equals("crossbow")) {
                    var projectileStates = new JsonArray();
                    arrows.forEach((arrow, random) -> projectileStates.add(observeArrow(arrow, random)));
                    row.add("projectiles", projectileStates);
                    row.add("projectileBirths", arrowBirths);
                    row.add("projectileHits", arrowHits);
                }

                if (weaponTrace.equals("spear")) {
                    row.add("spearContacts", spearContacts);
                }

                if (weaponTrace.equals("conversion")) {
                    var itemStates = new JsonArray();
                    drops.forEach((item, random) -> itemStates.add(observeDrop(item, random)));
                    row.add("conversionBirths", conversions);
                    row.add("itemBirths", itemBirths);
                    row.add("itemEntities", itemStates);
                }
            }

            private static JsonObject observeControl(Mob body, ServerPlayer player) {
                var observed = observe(body, player);
                var control = new JsonObject();
                for (var key : List.of("target", "navigation", "move", "look", "jumpRequested", "jumping",
                    "rotation", "bodyYaw", "onGround", "controller", "passengers", "ambientTime")) {
                    control.add(key, observed.get(key));
                }

                return control;
            }

            @Override
            JsonObject observeState(Mob mob, String identity) {
                var row = super.observeState(mob, identity);
                row.addProperty("baby", mob.isBaby());
                row.addProperty("width", mob.getBbWidth());
                row.addProperty("height", mob.getBbHeight());
                row.addProperty("eyeHeight", mob.getEyeHeight());
                row.addProperty("movementSpeed", mob.getAttributeValue(Attributes.MOVEMENT_SPEED));
                row.addProperty("syncVelocity", mob.syncVelocity);
                if (mob instanceof AbstractPiglin piglin) {
                    row.addProperty("armPose", piglin.getArmPose().name());
                    row.addProperty("immune", piglin.getEntityData().get(PiglinBruteCapture.IMMUNE));
                    row.addProperty("exposure", (Number)get(piglin, "timeInOverworld"));
                }

                if (mob instanceof Piglin piglin) {
                    row.addProperty("cannotHunt", (Boolean)get(piglin, "cannotHunt"));
                }

                var brain = mob.getBrain();
                if (brain.checkMemory(MemoryModuleType.ATTACK_TARGET, MemoryStatus.REGISTERED)) {
                    var target = brain.getMemory(MemoryModuleType.ATTACK_TARGET);
                    row.addProperty("attackTargetLineOfSight", target.map(mob::hasLineOfSight).orElse(null));
                }

                return row;
            }

            private static JsonObject observeBrain(Brain<?> brain) {
                var row = BrainMobTicks.observeBrain(brain, MEMORIES);
                var memories = row.getAsJsonObject("memories");
                if (brain.checkMemory(MemoryModuleType.LOOK_TARGET, MemoryStatus.REGISTERED)
                    && brain.checkMemory(MemoryModuleType.WALK_TARGET, MemoryStatus.REGISTERED)
                    && brain.checkMemory(MemoryModuleType.PATH, MemoryStatus.REGISTERED)) {
                    observeTrackers(memories, brain);
                }

                memory(memories, brain, MemoryModuleType.CELEBRATE_LOCATION, AllayCapture::blockPosition);
                memory(memories, brain, MemoryModuleType.NEAREST_REPELLENT, AllayCapture::blockPosition);
                memory(memories, brain, MemoryModuleType.DOORS_TO_CLOSE, CopperGolemCapture::positions);
                memory(memories, brain, MemoryModuleType.HOME, PiglinBruteCapture::globalPos);
                observeBrainStatus(row, brain);
                return row;
            }

            private static <T> void memory(JsonObject memories, Brain<?> brain, MemoryModuleType<T> type,
                java.util.function.Function<T, JsonElement> encodeValue) {
                if (brain.checkMemory(type, MemoryStatus.REGISTERED)) {
                    AllayCapture.memory(memories, brain, type, encodeValue);
                } else {
                    var key = BuiltInRegistries.MEMORY_MODULE_TYPE.getKey(type).toString();
                    memories.add(key, JsonNull.INSTANCE);
                }
            }

            @Override
            public PositionSource getListenerSource() {
                return new BlockPositionSource(door);
            }

            @Override
            public int getListenerRadius() {
                return 16;
            }

            @Override
            public boolean handleGameEvent(ServerLevel level, Holder<GameEvent> event, GameEvent.Context context,
                Vec3 position) {
                if (doorEvents == null || (event != GameEvent.BLOCK_OPEN && event != GameEvent.BLOCK_CLOSE)) {
                    return false;
                }

                var key = event.unwrapKey().orElseThrow().identifier().toString();
                var row = new JsonObject();
                row.addProperty("event", key);
                row.add("source", context.sourceEntity() == null ? JsonNull.INSTANCE
                    : BrainMobTicks.value(context.sourceEntity()));
                row.add("position", BrainMobTicks.value(position));
                doorEvents.add(row);
                listener.order.add("gameEvent:" + key);
                return true;
            }

            @Override
            void observePacket(net.minecraft.network.protocol.Packet<?> packet) {
                super.observePacket(packet);
                if (itemTrace != null && itemTrace.packets != null) {
                    itemTrace.observePacket(packet);
                }

                if (huntTrace != null && huntTrace.packets != null) {
                    huntTrace.observePacket(packet);
                }
            }

            // Vanilla makes a table's sequence from the world seed and the table's name. A case declares that seed.
            private static LoggedXoroshiro seedSequence(Identifier name, long worldSeed) {
                var sequences = server.getRandomSequences();
                sequences.reset(name, worldSeed);

                var sequence = ((Map<?, ?>)get(sequences, "sequences")).get(name);
                var source = get(sequence, "source");
                var generator = get(source, "randomNumberGenerator");
                var logged = new LoggedXoroshiro((long)get(generator, "seedLo"), (long)get(generator, "seedHi"));
                set(source, "randomNumberGenerator", logged);
                return logged;
            }

            /**
             * The loose items of an item case, what the piglins carry, the packets about both, and the loot table's
             * own random for barter rolls. Item entities are vanilla's own; the agent only seeds their randoms.
             */
            private final class ItemTrace {
                private static final Identifier BARTER_SEQUENCE =
                    Identifier.parse("minecraft:gameplay/piglin_bartering");
                private static final List<MemoryModuleType<?>> ITEM_MEMORIES = List.of(
                    MemoryModuleType.NEAREST_VISIBLE_WANTED_ITEM, MemoryModuleType.ADMIRING_ITEM,
                    MemoryModuleType.ADMIRING_DISABLED, MemoryModuleType.TIME_TRYING_TO_REACH_ADMIRE_ITEM,
                    MemoryModuleType.DISABLE_WALK_TO_ADMIRE_ITEM, MemoryModuleType.ITEM_PICKUP_COOLDOWN_TICKS,
                    MemoryModuleType.ATE_RECENTLY);
                private static final List<String> ITEM_TAGS = List.of("Inventory", "equipment", "drop_chances",
                    "CanPickUpLoot", "PersistenceRequired");

                private LoggedXoroshiro barterRandom;
                private boolean acted;
                private JsonArray afterActions;
                private JsonArray packets;
                private JsonObject savedItems;

                private void seedBarter() {
                    var worldSeed = input.get("barterSeed").getAsLong();
                    barterRandom = seedSequence(BARTER_SEQUENCE, worldSeed);

                    var declared = new JsonObject();
                    declared.addProperty("sequence", BARTER_SEQUENCE.toString());
                    declared.addProperty("worldSeed", worldSeed);
                    declared.add("state", barterRandom.state());
                    input.add("barterSequence", declared);
                }

                private void beginTick() {
                    drops.keySet().removeIf(Entity::isRemoved);
                    acted = false;
                    afterActions = null;
                    packets = new JsonArray();
                    barterRandom.draws = new JsonArray();
                }

                private boolean act(JsonObject action) {
                    switch (action.get("kind").getAsString()) {
                        case "item_drop" -> {
                            drop(action);
                            findBirths("declared", null);
                        }

                        case "item_place" -> {
                            var item = looseItem(action);
                            item.setPos(AllayCapture.readVector(action.getAsJsonArray("position")));
                            item.setDeltaMovement(Vec3.ZERO);
                        }

                        case "item_remove" -> looseItem(action).discard();
                        default -> {
                            return false;
                        }
                    }

                    return true;
                }

                private void drop(JsonObject action) {
                    var position = AllayCapture.readVector(action.getAsJsonArray("position"));
                    var motion = action.has("motion")
                        ? AllayCapture.readVector(action.getAsJsonArray("motion")) : Vec3.ZERO;
                    var stack = ItemStack.CODEC.parse(itemOps, action.get("stack")).getOrThrow();
                    var item = new ItemEntity(level, position.x, position.y, position.z, stack,
                        motion.x, motion.y, motion.z);
                    item.setId(action.get("id").getAsInt());
                    item.setPickUpDelay(action.get("pickupDelay").getAsInt());
                    if (!level.addFreshEntity(item)) {
                        throw new IllegalStateException("Could not register item " + item.getId());
                    }
                }

                private ItemEntity looseItem(JsonObject action) {
                    var id = action.get("id").getAsInt();
                    return drops.keySet().stream()
                        .filter(item -> item.getId() == id && !item.isRemoved())
                        .findFirst()
                        .orElseThrow(() -> new IllegalArgumentException("No loose item " + id));
                }

                // An item's phase says who made it: a declared drop, an action, or the tick of its source.
                private void findBirths(String phase, Mob source) {
                    for (var entity : entitiesById()) {
                        if (!(entity instanceof ItemEntity item) || drops.containsKey(item)) {
                            continue;
                        }

                        var random = (TickRandom)get(item, "random");
                        drops.put(item, random);
                        var birth = observeItem(item, random);
                        birth.addProperty("phase", phase);
                        birth.addProperty("source", source == null ? null : source.getId());
                        itemBirths.add(birth);
                    }
                }

                private JsonObject observeItem(ItemEntity item, TickRandom random) {
                    var row = observeDrop(item, random);
                    var thrower = item.getOwner();
                    row.addProperty("onGround", item.onGround());
                    row.addProperty("thrower", thrower == null ? null : thrower.getId());
                    if (item.isRemoved()) {
                        row.addProperty("removalReason", item.getRemovalReason().name());
                    }

                    return row;
                }

                private void observePacket(net.minecraft.network.protocol.Packet<?> packet) {
                    var row = new JsonObject();

                    switch (packet) {
                        case net.minecraft.network.protocol.game.ClientboundTakeItemEntityPacket take -> {
                            row.addProperty("kind", "takeItem");
                            row.addProperty("collector", take.getPlayerId());
                            row.addProperty("item", take.getItemId());
                            row.addProperty("count", take.getAmount());
                        }

                        case net.minecraft.network.protocol.game.ClientboundSwingAnimationPacket swing -> {
                            row.addProperty("kind", "swing");
                            row.addProperty("entity", swing.entityId());
                            row.addProperty("hand", swing.hand().name());
                            row.addProperty("animation", swing.animation().type().name());
                            row.addProperty("duration", swing.animation().duration());
                        }

                        case net.minecraft.network.protocol.game.ClientboundSetEquipmentPacket equipment -> {
                            row.addProperty("kind", "equipment");
                            row.addProperty("entity", equipment.getEntity());

                            var slots = new JsonObject();
                            for (var slot : equipment.getSlots()) {
                                slots.add(slot.getFirst().getName(), observeStack(slot.getSecond()));
                            }

                            row.add("slots", slots);
                        }
                        default -> {
                            return;
                        }
                    }

                    packets.add(row);
                    listener.order.add(row.get("kind").getAsString());
                }

                private JsonArray carried() {
                    var rows = new JsonArray();
                    rows.add(carried((Piglin)lead.mob()));
                    for (var actor : actors) {
                        if (actor.mob() instanceof Piglin piglin) {
                            rows.add(carried(piglin));
                        }
                    }

                    return rows;
                }

                private JsonObject carried(Piglin piglin) {
                    var row = new JsonObject();
                    row.addProperty("id", piglin.getId());
                    row.add("mainhand", observeStack(piglin.getMainHandItem()));
                    row.add("offhand", observeStack(piglin.getOffhandItem()));

                    var inventory = new JsonArray();
                    for (var stack : piglin.getInventory().getItems()) {
                        inventory.add(observeStack(stack));
                    }

                    row.add("inventory", inventory);

                    var memories = new JsonObject();
                    for (var type : ITEM_MEMORIES) {
                        var key = BuiltInRegistries.MEMORY_MODULE_TYPE.getKey(type).getPath();
                        memories.add(key, BrainMobTicks.memory(piglin.getBrain(), type));
                    }

                    row.add("memories", memories);
                    return row;
                }

                private JsonObject savedTags(Mob mob) {
                    var output = TagValueOutput.createWithContext(
                        net.minecraft.util.ProblemReporter.DISCARDING, level.registryAccess());
                    mob.saveWithoutId(output);
                    var all = output.buildResult();
                    var selected = new CompoundTag();
                    for (var key : ITEM_TAGS) {
                        if (all.contains(key)) {
                            selected.put(key, all.get(key));
                        }
                    }

                    return brainJson(selected).getAsJsonObject();
                }

                private void observeTick(JsonObject row) {
                    var loose = new JsonArray();
                    drops.forEach((item, random) -> loose.add(observeItem(item, random)));

                    row.add("itemBirths", itemBirths);
                    row.add("itemEntities", loose);
                    row.add("itemPackets", packets);
                    row.add("carriedAfterActions", afterActions == null ? JsonNull.INSTANCE : afterActions);
                    row.add("carried", carried());
                    row.add("barterDraws", barterRandom.draws);
                    row.add("barterState", barterRandom.state());
                }
            }

            /**
             * What a hunt case adds to an item case: the celebration and its dance roll, riding with its two hidden
             * random sources, the hoglins' own state, loot sequences, and players breaking and opening blocks.
             */
            private final class HuntTrace {
                private static final int RIDE_GATE_OFFSET = 5;
                private static final int SEEK_RIDE_PRIORITY = 14;
                private static final int RIDE_LOOK_PRIORITY = 12;

                // The packages whose closures and wrappers can hold a captured random.
                private static final List<String> CAPTURED_PACKAGES = List.of(
                    "net.minecraft.world.entity.ai.behavior.", "net.minecraft.world.entity.monster.piglin.",
                    "com.mojang.datafixers.");

                private record Rider(Piglin piglin, SetEntityLookTargetSometimes.Ticker ticker, TickRandom gate) {
                }

                private record DanceRoll(LivingEntity body, long gameTime, TickRandom random) {
                }

                private final Map<Identifier, LoggedXoroshiro> loot = new LinkedHashMap<>();
                private final List<Rider> riders = new ArrayList<>();
                private List<DanceRoll> danceRolls;
                private JsonArray packets;
                private JsonArray afterActions;
                private JsonArray tickedRiders;
                private JsonElement lastCombatMemories;
                private JsonElement lastHunt;

                private void seedLoot() {
                    var worldSeed = input.get("lootSeed").getAsLong();
                    var states = new JsonObject();
                    for (var entry : input.getAsJsonArray("lootTables")) {
                        var name = Identifier.parse(entry.getAsString());
                        var sequence = seedSequence(name, worldSeed);
                        loot.put(name, sequence);
                        states.add(name.toString(), sequence.state());
                    }

                    input.add("lootSequences", states);
                }

                // A roll from a sequence the case didn't declare would depend on the capture server's own seed.
                private void requireSeededLoot() {
                    var used = new java.util.HashSet<Object>(
                        ((Map<?, ?>)get(server.getRandomSequences(), "sequences")).keySet());
                    used.removeAll(loot.keySet());
                    used.remove(ItemTrace.BARTER_SEQUENCE);
                    if (!used.isEmpty()) {
                        throw new IllegalStateException("The case rolled undeclared loot sequences: " + used);
                    }
                }

                // Both randoms are captured by the behaviours' own closures, so they are found by walking those.
                private void start() {
                    addRider(lead.mob(), input);
                    var specs = input.has("actors") ? input.getAsJsonArray("actors") : new JsonArray();
                    for (int index = 0; index < specs.size(); index++) {
                        addRider(actors.get(index).mob(), specs.get(index).getAsJsonObject());
                    }
                }

                private void addRider(Mob mob, JsonObject spec) {
                    if (!(mob instanceof Piglin piglin)) {
                        return;
                    }

                    var ticker = findCaptured(
                        behaviors(piglin, SEEK_RIDE_PRIORITY, net.minecraft.world.entity.schedule.Activity.IDLE),
                        SetEntityLookTargetSometimes.Ticker.class);
                    var children = findCaptured(
                        behaviors(piglin, RIDE_LOOK_PRIORITY, net.minecraft.world.entity.schedule.Activity.RIDE),
                        ShufflingList.class);
                    var gate = new TickRandom(spec.get("gateSeed").getAsLong() + RIDE_GATE_OFFSET);
                    gate.gateActivity = "ride:" + RIDE_LOOK_PRIORITY;
                    gate.gateChildren = children;
                    gate.initialGateOrder = children.stream().toList();
                    set(children, "random", gate);
                    riders.add(new Rider(piglin, ticker, gate));
                }

                private static Object behaviors(Piglin piglin, int priority,
                    net.minecraft.world.entity.schedule.Activity activity) {
                    var priorities = (Map<?, ?>)get(piglin.getBrain(), "availableBehaviorsByPriority");
                    return ((Map<?, ?>)priorities.get(priority)).get(activity);
                }

                private static <T> T findCaptured(Object root, Class<T> type) {
                    var seen = java.util.Collections.newSetFromMap(new IdentityHashMap<Object, Boolean>());
                    var pending = new java.util.ArrayDeque<Object>();
                    pending.add(root);
                    while (!pending.isEmpty()) {
                        var value = pending.poll();
                        if (type.isInstance(value)) {
                            return type.cast(value);
                        }

                        if (!seen.add(value)) {
                            continue;
                        }

                        if (value instanceof java.util.Collection<?> collection) {
                            pending.addAll(collection);
                        } else if (CAPTURED_PACKAGES.stream().anyMatch(value.getClass().getName()::startsWith)) {
                            addFields(value, pending);
                        }
                    }

                    throw new IllegalStateException("No " + type.getSimpleName() + " below " + root);
                }

                private static void addFields(Object value, java.util.Queue<Object> pending) {
                    for (Class<?> type = value.getClass(); type != Object.class; type = type.getSuperclass()) {
                        for (var field : type.getDeclaredFields()) {
                            if (java.lang.reflect.Modifier.isStatic(field.getModifiers())
                                || field.getType().isPrimitive()) {
                                continue;
                            }

                            try {
                                field.setAccessible(true);
                                var child = field.get(value);
                                if (child != null) {
                                    pending.add(child);
                                }
                            } catch (IllegalAccessException error) {
                                throw new IllegalStateException(error);
                            }
                        }
                    }
                }

                private void beginTick() {
                    danceRolls = new ArrayList<>();
                    packets = new JsonArray();
                    afterActions = null;
                    tickedRiders = new JsonArray();
                    loot.values().forEach(sequence -> sequence.draws = new JsonArray());
                    riders.forEach(rider -> rider.gate().draws = new JsonArray());
                }

                private RandomSource danceRandom(long gameTime, LivingEntity body) {
                    // Vanilla's thread-local random is the same generator as TickRandom, seeded with the game time.
                    var random = new TickRandom(gameTime);
                    danceRolls.add(new DanceRoll(body, gameTime, random));
                    return random;
                }

                private boolean act(Mob mob, List<Mob> actors, List<ServerPlayer> players, JsonObject action) {
                    switch (action.get("kind").getAsString()) {
                        case "piglin_hunt_cooldown" -> setHuntCooldown(recipient(mob, actors, action), action);
                        case "piglin_ride_ticker" -> set(rider(recipient(mob, actors, action)).ticker(),
                            "ticksUntilNextStart", action.get("value").getAsInt());
                        case "hoglin_cannot_be_hunted" -> set(recipient(mob, actors, action), "cannotBeHunted",
                            action.get("value").getAsBoolean());
                        case "block_break" -> breakBlock(player(players, action), action);
                        case "block_use" -> useBlock(player(players, action), action);
                        case "container_close" -> player(players, action).doCloseContainer();
                        default -> {
                            return false;
                        }
                    }

                    return true;
                }

                private static void setHuntCooldown(Mob mob, JsonObject action) {
                    var ticks = action.get("ticks").getAsInt();
                    if (ticks == 0) {
                        mob.getBrain().eraseMemory(MemoryModuleType.HUNTED_RECENTLY);
                    } else {
                        mob.getBrain().setMemoryWithExpiry(MemoryModuleType.HUNTED_RECENTLY, true, ticks);
                    }
                }

                private Rider rider(Mob mob) {
                    return riders.stream()
                        .filter(rider -> rider.piglin() == mob)
                        .findFirst()
                        .orElseThrow(() -> new IllegalArgumentException("Not a piglin: " + mob));
                }

                private void breakBlock(ServerPlayer player, JsonObject action) {
                    var pos = corner(action.getAsJsonArray("position"));
                    var result = blockResult("blockBreak", player, pos);
                    result.addProperty("broken", player.gameMode.destroyBlock(pos));
                    finishBlockResult(result, pos);
                }

                private void useBlock(ServerPlayer player, JsonObject action) {
                    var pos = corner(action.getAsJsonArray("position"));
                    var hit = new BlockHitResult(Vec3.atCenterOf(pos), Direction.UP, pos, false);
                    var result = blockResult("blockUse", player, pos);
                    var used = player.gameMode.useItemOn(
                        player, level, player.getMainHandItem(), InteractionHand.MAIN_HAND, hit);
                    result.addProperty("consumed", used.consumesAction());
                    result.addProperty("menuOpen", player.containerMenu != player.inventoryMenu);
                    finishBlockResult(result, pos);
                }

                private JsonObject blockResult(String kind, ServerPlayer player, BlockPos pos) {
                    var result = new JsonObject();
                    result.addProperty("kind", kind);
                    result.addProperty("player", player.getId());
                    result.add("position", AllayCapture.blockPosition(pos));
                    result.addProperty("stateBefore", level.getBlockState(pos).toString());
                    return result;
                }

                private void finishBlockResult(JsonObject result, BlockPos pos) {
                    result.addProperty("stateAfter", level.getBlockState(pos).toString());
                    result.add("combatMemories", combatMemories());
                    actionResults.add(result);
                }

                private void beforeMobTicks(JsonObject step) {
                    if (itemTrace.acted) {
                        afterActions = observeMobs();
                    }

                    step.add("hunt", huntMemories());
                    lastCombatMemories = step.get("combatMemories");
                    lastHunt = step.get("hunt");
                    sendTrackedChanges();
                }

                // Vanilla sends entity changes at the start of a level tick, before the entities tick. The tick
                // clears syncVelocity as it sends; that is undone, so the flag means what it does in other captures.
                private void sendTrackedChanges() {
                    var tracked = (Map<?, ?>)get(level.getChunkSource().chunkMap, "entityMap");
                    for (var mob : mobs()) {
                        var entry = tracked.get(mob.getId());
                        if (entry == null) {
                            continue;
                        }

                        var syncVelocity = mob.syncVelocity;
                        ((net.minecraft.server.level.ServerEntity)get(entry, "serverEntity")).sendChanges();
                        mob.syncVelocity = syncVelocity;
                    }
                }

                private List<Mob> mobs() {
                    var mobs = new ArrayList<Mob>();
                    mobs.add(lead.mob());
                    actors.forEach(actor -> mobs.add(actor.mob()));
                    return mobs;
                }

                private void observePacket(net.minecraft.network.protocol.Packet<?> packet) {
                    if (packet instanceof net.minecraft.network.protocol.game.ClientboundSetPassengersPacket riding) {
                        var row = new JsonObject();
                        row.addProperty("kind", "passengers");
                        row.addProperty("vehicle", riding.getVehicle());
                        var passengers = new JsonArray();
                        for (var id : riding.getPassengers()) {
                            passengers.add(id);
                        }

                        row.add("passengers", passengers);
                        addPacket(row);
                    } else if (packet instanceof
                        net.minecraft.network.protocol.game.ClientboundSetEntityDataPacket data) {
                        observeDancing(data);
                    }
                }

                private void observeDancing(net.minecraft.network.protocol.game.ClientboundSetEntityDataPacket data) {
                    if (!(level.getEntity(data.id()) instanceof Piglin)) {
                        return;
                    }

                    for (var item : data.packedItems()) {
                        if (item.id() == IS_DANCING.id()) {
                            var row = new JsonObject();
                            row.addProperty("kind", "dancing");
                            row.addProperty("entity", data.id());
                            row.addProperty("index", item.id());
                            row.addProperty("value", (Boolean)item.value());
                            addPacket(row);
                        }
                    }
                }

                private void addPacket(JsonObject row) {
                    packets.add(row);
                    listener.order.add(row.get("kind").getAsString());
                }

                // Riders tick inside the tick of what they ride. The tick order lists them right after it.
                private void tickWithRiders(Entity entity) {
                    var before = new LinkedHashMap<Entity, Integer>();
                    entity.getIndirectPassengers().forEach(rider -> before.put(rider, rider.tickCount));
                    level.tickNonPassenger(entity);

                    tickedRiders = new JsonArray();
                    before.forEach((rider, ticks) -> {
                        if (rider.tickCount != ticks) {
                            nativeTickOrder.add(rider.getId());
                            tickedRiders.add(rider.getId());
                        }
                    });
                }

                // Hunts have many mobs, so a step leaves out what the frame or an earlier step already shows: the
                // gates, and memories that are the same as after the step before it.
                private void addStep(JsonObject step) {
                    step.getAsJsonObject("leadStream").remove("gates");
                    for (var stream : step.getAsJsonArray("actorStreams")) {
                        stream.getAsJsonObject().remove("gates");
                    }

                    step.add("riders", tickedRiders);

                    var hunt = huntMemories();
                    var combat = step.get("combatMemories");
                    step.add("hunt", hunt.equals(lastHunt) ? JsonNull.INSTANCE : hunt);
                    step.add("combatMemories", combat.equals(lastCombatMemories) ? JsonNull.INSTANCE : combat);
                    lastHunt = hunt;
                    lastCombatMemories = combat;
                }

                private JsonArray huntMemories() {
                    var rows = new JsonArray();
                    for (var mob : mobs()) {
                        var memories = new JsonObject();
                        var brain = mob.getBrain();
                        memories.addProperty("id", mob.getId());
                        memories.add("vehicle", id(mob.getVehicle()));

                        if (mob instanceof Piglin) {
                            memory(memories, brain, MemoryModuleType.CELEBRATE_LOCATION, AllayCapture::blockPosition);
                            memory(memories, brain, MemoryModuleType.DANCING, BrainMobTicks::value);
                            memory(memories, brain, MemoryModuleType.RIDE_TARGET, BrainMobTicks::value);
                        } else if (mob instanceof Hoglin) {
                            memory(memories, brain, MemoryModuleType.ATTACK_TARGET, BrainMobTicks::value);
                            memory(memories, brain, MemoryModuleType.AVOID_TARGET, BrainMobTicks::value);
                        }

                        rows.add(memories);
                    }

                    return rows;
                }

                private static JsonElement id(Entity entity) {
                    return entity == null ? JsonNull.INSTANCE : new com.google.gson.JsonPrimitive(entity.getId());
                }

                private JsonArray observeMobs() {
                    var rows = new JsonArray();
                    for (var mob : mobs()) {
                        var row = new JsonObject();
                        row.addProperty("id", mob.getId());
                        row.add("vehicle", id(mob.getVehicle()));

                        var passengers = new JsonArray();
                        mob.getPassengers().forEach(passenger -> passengers.add(passenger.getId()));
                        row.add("passengers", passengers);
                        row.addProperty("boardingCooldown", (Number)get(mob, "boardingCooldown"));

                        if (mob instanceof Piglin piglin) {
                            var rider = rider(piglin);
                            row.addProperty("dancing", piglin.isDancing());
                            row.addProperty("rideTicker", (Number)get(rider.ticker(), "ticksUntilNextStart"));
                            row.add("rideGate", observeGate(rider.gate()));
                        }

                        rows.add(row);
                    }

                    return rows;
                }

                private static JsonObject observeHoglin(Hoglin hoglin) {
                    var row = new JsonObject();
                    row.addProperty("attackKnockback", hoglin.getAttributeValue(Attributes.ATTACK_KNOCKBACK));
                    row.addProperty("knockbackResistance", hoglin.getAttributeValue(Attributes.KNOCKBACK_RESISTANCE));
                    row.addProperty("lastHurt", (Number)get(hoglin, "lastHurt"));
                    row.addProperty("deathTime", hoglin.deathTime);
                    HoglinCapture.addSpeciesState(row, hoglin);
                    return row;
                }

                private void observeTick(JsonObject row) {
                    var rolls = new JsonArray();
                    for (var roll : danceRolls) {
                        var rolled = new JsonObject();
                        rolled.addProperty("piglin", roll.body().getId());
                        rolled.addProperty("gameTime", roll.gameTime());
                        rolled.add("draws", roll.random().draws);
                        rolls.add(rolled);
                    }

                    row.add("danceRolls", rolls);
                    row.add("huntPackets", packets);
                    row.add("huntAfterActions", afterActions == null ? JsonNull.INSTANCE : afterActions);
                    row.add("huntMobs", observeMobs());

                    var draws = new JsonObject();
                    var states = new JsonObject();
                    loot.forEach((name, sequence) -> {
                        draws.add(name.toString(), sequence.draws);
                        states.add(name.toString(), sequence.state());
                    });

                    row.add("lootDraws", draws);
                    row.add("lootStates", states);
                }
            }
        }

        // The generator below a loot table's random sequence, one 64-bit value per draw.
        private static final class LoggedXoroshiro extends Xoroshiro128PlusPlus {
            private JsonArray draws = new JsonArray();

            LoggedXoroshiro(long seedLo, long seedHi) {
                super(seedLo, seedHi);
            }

            @Override
            public long nextLong() {
                var value = super.nextLong();
                draws.add(value);
                return value;
            }

            private JsonArray state() {
                var state = new JsonArray();
                state.add((long)get(this, "seedLo"));
                state.add((long)get(this, "seedHi"));
                return state;
            }
        }

        private static final class PiglinBruteCapture extends CombatCapture implements GameEventListener {
            @SuppressWarnings("unchecked")
            private static final net.minecraft.network.syncher.EntityDataAccessor<Boolean> IMMUNE =
                (net.minecraft.network.syncher.EntityDataAccessor<Boolean>)staticField(
                    AbstractPiglin.class, "DATA_IMMUNE_TO_ZOMBIFICATION");

            private static final List<MemoryModuleType<?>> MEMORIES = List.of(
                MemoryModuleType.NEAREST_LIVING_ENTITIES, MemoryModuleType.NEAREST_VISIBLE_LIVING_ENTITIES,
                MemoryModuleType.NEAREST_PLAYERS, MemoryModuleType.NEAREST_VISIBLE_PLAYER,
                MemoryModuleType.NEAREST_VISIBLE_ATTACKABLE_PLAYER, MemoryModuleType.NEAREST_VISIBLE_ATTACKABLE_PLAYERS,
                MemoryModuleType.NEAREST_VISIBLE_WANTED_ITEM, MemoryModuleType.HURT_BY, MemoryModuleType.HURT_BY_ENTITY,
                MemoryModuleType.NEAREST_VISIBLE_NEMESIS, MemoryModuleType.NEARBY_ADULT_PIGLINS,
                MemoryModuleType.NEAREST_VISIBLE_ADULT_PIGLINS, MemoryModuleType.ATTACK_TARGET,
                MemoryModuleType.ATTACK_COOLING_DOWN, MemoryModuleType.CANT_REACH_WALK_TARGET_SINCE,
                MemoryModuleType.INTERACTION_TARGET, MemoryModuleType.ANGRY_AT, MemoryModuleType.UNIVERSAL_ANGER,
                MemoryModuleType.HUNTED_RECENTLY, MemoryModuleType.AVOID_TARGET);

            private final List<BlockPos> doors = new ArrayList<>();
            private final boolean universalAnger;
            private final boolean forgiveDeadPlayers;
            private net.minecraft.world.level.gameevent.GameEventListenerRegistry eventsRegistry;
            private JsonArray doorEvents;

            PiglinBruteCapture(ServerLevel level, JsonObject input) {
                super(level, input);
                universalAnger = level.getGameRules().get(GameRules.UNIVERSAL_ANGER);
                forgiveDeadPlayers = level.getGameRules().get(GameRules.FORGIVE_DEAD_PLAYERS);
            }

            void buildDoors() {
                if (!input.has("doors")) {
                    return;
                }

                for (var entry : input.getAsJsonArray("doors")) {
                    var spec = entry.getAsJsonObject();
                    var pos = corner(spec.getAsJsonArray("position"));
                    var id = Identifier.parse(spec.get("block").getAsString());
                    var block = (DoorBlock)BuiltInRegistries.BLOCK.getValue(id);

                    var state = block.defaultBlockState()
                        .setValue(DoorBlock.FACING, Direction.byName(spec.get("facing").getAsString()))
                        .setValue(DoorBlock.HINGE, DoorHingeSide.valueOf(spec.get("hinge").getAsString()))
                        .setValue(DoorBlock.OPEN, spec.get("open").getAsBoolean())
                        .setValue(DoorBlock.POWERED, spec.get("powered").getAsBoolean());

                    level.setBlock(pos, state.setValue(DoorBlock.HALF, DoubleBlockHalf.LOWER), 818);
                    level.setBlock(pos.above(), state.setValue(DoorBlock.HALF, DoubleBlockHalf.UPPER), 818);

                    level.getPathTypeCache().invalidate(pos);
                    level.getPathTypeCache().invalidate(pos.above());
                    doors.add(pos);
                }

                input.add("spawnDoors", observeDoors());
            }

            @Override
            void observeSpawn(Mob mob, JsonObject spec, TickRandom random, TickRandom levelRandom) {
                if (mob instanceof AbstractPiglin piglin && spec.has("immune")) {
                    piglin.setImmuneToZombification(spec.get("immune").getAsBoolean());
                }

                spec.add("spawnState", observeState(mob, null));
                spec.addProperty("nextSpawnRandom", random.peek());
                spec.addProperty("nextSpawnLevel", levelRandom.peek());
                spec.addProperty("spawnLevelDrawsEnd", levelRandom.draws.size());
                if (mob instanceof PiglinBrute) {
                    spec.add("spawnBrain", observeBrain(mob.getBrain()));
                    var tag = packedBrain(mob);
                    spec.add("savedSpawnBrain", brainJson(tag));
                    spec.addProperty("spawnBrainNbt", encode(tag));
                }
            }

            @Override
            void start(List<ServerPlayer> players, TickListener listener) {
                super.start(players, listener);
                if (!doors.isEmpty()) {
                    var pos = doors.getFirst();
                    eventsRegistry = level.getChunkAt(pos)
                        .getListenerRegistry(SectionPos.blockToSectionCoord(pos.getY()));
                    eventsRegistry.register(this);
                }
            }

            void close() {
                if (eventsRegistry != null) {
                    eventsRegistry.unregister(this);
                }

                level.getGameRules().set(GameRules.UNIVERSAL_ANGER, universalAnger, server);
                level.getGameRules().set(GameRules.FORGIVE_DEAD_PLAYERS, forgiveDeadPlayers, server);
            }

            @Override
            void beginTick() {
                super.beginTick();
                doorEvents = new JsonArray();
            }

            static TickRandom seedGate(long seed, int priority,
                net.minecraft.world.entity.ai.behavior.ShufflingList<?> children) {
                var random = new TickRandom(seed + priority - 11);
                random.gateActivity = priority == 11 ? "idle:look" : "idle:movement";
                random.gateChildren = children;
                random.initialGateOrder = children.stream().toList();
                return random;
            }

            @Override
            boolean act(Mob mob, List<Mob> actors, List<ServerPlayer> players, JsonObject action) {
                var brute = (PiglinBrute)mob;
                var actor = action.has("actor") ? actors.get(action.get("actor").getAsInt()) : null;
                var body = actor == null ? mob : actor;

                switch (action.get("kind").getAsString()) {
                    case "brute_place" -> placeForTick(body, action);
                    case "brute_hurt" -> hurt(brute, actor, players, action);

                    case "brute_exposure" -> brute.setTimeInOverworld(action.get("value").getAsInt());
                    case "brute_immunity" -> brute.setImmuneToZombification(action.get("value").getAsBoolean());

                    case "brute_health" -> body.setHealth(action.get("value").getAsFloat());
                    case "brute_player_health" -> player(players, action).setHealth(action.get("value").getAsFloat());
                    case "brute_name" -> brute.setCustomName(Component.literal(action.get("value").getAsString()));
                    case "brute_drop_chance" -> brute.setDropChance(EquipmentSlot.MAINHAND,
                        action.get("value").getAsFloat());
                    case "brute_effect" -> addEffect(brute, action);

                    case "brute_anger_ttl" -> {
                        var target = brute.getBrain().getMemory(MemoryModuleType.ANGRY_AT).orElseThrow();
                        brute.getBrain().setMemoryWithExpiry(MemoryModuleType.ANGRY_AT, target,
                            action.get("value").getAsLong());
                    }

                    case "brute_universal_anger" -> level.getGameRules().set(GameRules.UNIVERSAL_ANGER,
                        action.get("value").getAsBoolean(), server);
                    case "brute_forgive" -> level.getGameRules().set(GameRules.FORGIVE_DEAD_PLAYERS,
                        action.get("value").getAsBoolean(), server);
                    case "brute_hold_path" -> holdPath(body, action);

                    default -> {
                        return false;
                    }
                }

                return true;
            }

            // The hold case fixes the follower's unfinished path at the threshold while the lead brute ticks normally.
            private static void holdPath(Mob follower, JsonObject action) {
                if (!(follower instanceof PiglinBrute) || !follower.isNoAi()) {
                    throw new IllegalArgumentException("The declared door path requires an inert brute actor");
                }

                var nodes = new ArrayList<net.minecraft.world.level.pathfinder.Node>();
                for (var entry : action.getAsJsonArray("nodes")) {
                    var pos = corner(entry.getAsJsonArray());
                    nodes.add(new net.minecraft.world.level.pathfinder.Node(pos.getX(), pos.getY(), pos.getZ()));
                }

                var path = new net.minecraft.world.level.pathfinder.Path(nodes, nodes.getLast().asBlockPos(), true);
                path.setNextNodeIndex(action.get("nextIndex").getAsInt());
                follower.getBrain().setMemory(MemoryModuleType.PATH, path);
            }

            private void hurt(PiglinBrute brute, Mob actor, List<ServerPlayer> players, JsonObject action) {
                var source = damageSource(brute, actor, players, action);
                var result = new JsonObject();
                result.addProperty("healthBefore", brute.getHealth());
                result.addProperty("accepted", brute.hurtServer(level, source, action.get("amount").getAsFloat()));
                result.addProperty("healthAfter", brute.getHealth());
                var brains = new JsonArray();
                brains.add(anger(brute));
                for (var recipient : actors) {
                    if (recipient.mob() instanceof PiglinBrute other) {
                        brains.add(anger(other));
                    }
                }

                result.add("anger", brains);
                actionResults.add(result);
            }

            private static JsonObject anger(PiglinBrute brute) {
                var row = new JsonObject();
                var brain = brute.getBrain();
                row.addProperty("id", brute.getId());
                row.add("angryAt", BrainMobTicks.memory(brain, MemoryModuleType.ANGRY_AT));
                row.add("attackTarget", BrainMobTicks.memory(brain, MemoryModuleType.ATTACK_TARGET));
                return row;
            }

            @Override
            void afterReload(Mob mob, List<Mob> order, TickRandom random, int firstDraw) {
                reloaded = observeReload(mob, order, random, firstDraw, observeBrain(mob.getBrain()));
            }

            @Override
            void addNewMob(Mob from, Mob to, TickRandom random, List<TickRandom> gates) {
                if (!from.isRemoved() || !(to instanceof ZombifiedPiglin)) {
                    throw new IllegalStateException("Unexpected actor birth in brute capture: " + to.getType());
                }

                var identity = "conversion:" + to.getId();
                var state = observeState(to, identity);
                conversion = new JsonObject();
                conversion.addProperty("fromId", from.getId());
                conversion.addProperty("toId", to.getId());
                conversion.addProperty("uuidTransferred", from.getUUID().equals(to.getUUID()));
                conversion.add("state", state);
                conversion.add("packedBrain", brainJson(packedBrain(to)));
                actors.add(new CapturedActor(to, random, List.of(), identity));
            }

            @Override
            void observeTick(JsonObject row, Mob mob, List<ServerPlayer> players, TickListener listener) {
                row.add("brute", observeState(mob, null));
                row.add("brain", observeBrain(mob.getBrain()));
                var observedActors = new JsonArray();
                for (var actor : actors) {
                    var actorRow = observeState(actor.mob(), actor.identity());
                    addRandom(actorRow, actor.random());
                    if (actor.mob() instanceof PiglinBrute) {
                        actorRow.add("brain", observeBrain(actor.mob().getBrain()));
                        var gates = new JsonArray();
                        for (var gate : actor.gates()) {
                            gates.add(observeGate(gate));
                        }

                        actorRow.add("gates", gates);
                    }

                    observedActors.add(actorRow);
                }

                row.add("actors", observedActors);
                row.add("players", observePlayers(players));
                row.add("actionResults", actionResults);
                row.add("levelDrawOffsets", levelOffsets);
                row.add("soundOrigins", soundOrigins);
                row.add("broadcastOrder", listener.order);
                if (!doors.isEmpty()) {
                    row.add("doors", observeDoors());
                    row.add("doorEvents", doorEvents);
                }

                if (reloaded != null) {
                    row.add("bruteReload", reloaded);
                }

                if (conversion != null) {
                    row.add("conversion", conversion);
                }
            }

            @Override
            JsonObject observeState(Mob mob, String identity) {
                var row = super.observeState(mob, identity);
                if (mob instanceof AbstractPiglin piglin) {
                    row.addProperty("armPose", piglin.getArmPose().name());
                    row.addProperty("immune", piglin.getEntityData().get(IMMUNE));
                    row.addProperty("exposure", (Number)get(piglin, "timeInOverworld"));
                }

                if (mob instanceof ZombifiedPiglin zombified) {
                    row.addProperty("angerEndTime", zombified.getPersistentAngerEndTime());
                    var target = zombified.getPersistentAngerTarget();
                    row.addProperty("angerTarget", target == null ? null : target.getUUID().toString());
                }

                return row;
            }

            private static JsonObject observeBrain(Brain<?> brain) {
                var row = BrainMobTicks.observeBrain(brain, MEMORIES);
                var memories = row.getAsJsonObject("memories");
                AllayCapture.memory(memories, brain, MemoryModuleType.HOME, PiglinBruteCapture::globalPos);
                observeTrackers(memories, brain);
                AllayCapture.memory(memories, brain, MemoryModuleType.DOORS_TO_CLOSE, CopperGolemCapture::positions);
                observeBrainStatus(row, brain);
                return row;
            }

            private static JsonObject globalPos(GlobalPos pos) {
                var row = new JsonObject();
                row.addProperty("dimension", pos.dimension().identifier().toString());
                row.add("position", AllayCapture.blockPosition(pos.pos()));
                return row;
            }

            static String savedState(CompoundTag tag) {
                var state = new CompoundTag();
                for (var key : List.of("IsImmuneToZombification", "TimeInOverworld", "CanPickUpLoot",
                    "PersistenceRequired", "LeftHanded", "equipment", "drop_chances")) {
                    if (tag.contains(key)) {
                        state.put(key, tag.get(key));
                    }
                }

                return encode(state);
            }

            private JsonArray observeDoors() {
                var rows = new JsonArray();
                for (var pos : doors) {
                    var row = new JsonObject();
                    row.add("position", AllayCapture.blockPosition(pos));
                    row.addProperty("lower", level.getBlockState(pos).toString());
                    row.addProperty("upper", level.getBlockState(pos.above()).toString());
                    rows.add(row);
                }

                return rows;
            }

            @Override
            public PositionSource getListenerSource() {
                return new BlockPositionSource(doors.getFirst());
            }

            @Override
            public int getListenerRadius() {
                return 16;
            }

            @Override
            public boolean handleGameEvent(ServerLevel level, Holder<GameEvent> event, GameEvent.Context context,
                Vec3 position) {
                if (doorEvents == null || (event != GameEvent.BLOCK_OPEN && event != GameEvent.BLOCK_CLOSE)) {
                    return false;
                }

                var key = event.unwrapKey().orElseThrow().identifier().toString();
                var row = new JsonObject();
                row.addProperty("event", key);
                var source = context.sourceEntity();
                row.add("source", source == null ? JsonNull.INSTANCE : BrainMobTicks.value(source));
                row.add("position", BrainMobTicks.value(position));
                doorEvents.add(row);
                listener.order.add("gameEvent:" + key);
                return true;
            }
        }

        private static final class HoglinCapture extends CombatCapture {
            @SuppressWarnings("unchecked")
            private static final net.minecraft.network.syncher.EntityDataAccessor<Boolean> IMMUNE =
                (net.minecraft.network.syncher.EntityDataAccessor<Boolean>)staticField(
                    Hoglin.class, "DATA_IMMUNE_TO_ZOMBIFICATION");

            private static final List<MemoryModuleType<?>> MEMORIES = List.of(
                MemoryModuleType.NEAREST_LIVING_ENTITIES, MemoryModuleType.NEAREST_VISIBLE_LIVING_ENTITIES,
                MemoryModuleType.NEAREST_PLAYERS, MemoryModuleType.NEAREST_VISIBLE_PLAYER,
                MemoryModuleType.NEAREST_VISIBLE_ATTACKABLE_PLAYER, MemoryModuleType.NEAREST_VISIBLE_ATTACKABLE_PLAYERS,
                MemoryModuleType.NEAREST_VISIBLE_ADULT, MemoryModuleType.NEAREST_VISIBLE_ADULT_PIGLIN,
                MemoryModuleType.NEAREST_VISIBLE_ADULT_HOGLINS, MemoryModuleType.VISIBLE_ADULT_PIGLIN_COUNT,
                MemoryModuleType.VISIBLE_ADULT_HOGLIN_COUNT, MemoryModuleType.ATTACK_TARGET,
                MemoryModuleType.ATTACK_COOLING_DOWN, MemoryModuleType.CANT_REACH_WALK_TARGET_SINCE,
                MemoryModuleType.PACIFIED, MemoryModuleType.AVOID_TARGET, MemoryModuleType.BREED_TARGET,
                MemoryModuleType.IS_PANICKING, MemoryModuleType.HUNTED_RECENTLY,
                MemoryModuleType.HURT_BY, MemoryModuleType.HURT_BY_ENTITY);

            private final List<BlockPos> repellentSites = new ArrayList<>();
            private final boolean observeHerdSteps;
            private JsonObject birth;
            private JsonObject nativeNewMob;
            private JsonArray experience;
            private JsonArray herdSteps;
            private Mob subject;

            HoglinCapture(ServerLevel level, JsonObject input) {
                super(level, input);
                observeHerdSteps = input.has("observeHerdSteps") && input.get("observeHerdSteps").getAsBoolean();
                if (input.has("repellentSites")) {
                    for (var site : input.getAsJsonArray("repellentSites")) {
                        repellentSites.add(corner(site.getAsJsonArray()));
                    }
                }
            }

            @Override
            void beginTick() {
                super.beginTick();
                birth = null;
                nativeNewMob = null;
                experience = new JsonArray();
                herdSteps = new JsonArray();
            }

            static TickRandom seedGate(long seed, String activity, ShufflingList<?> children) {
                var offset = switch (activity) {
                    case "idle" -> 0;
                    case "avoid" -> 1;
                    default -> throw new IllegalArgumentException("Unexpected hoglin gate " + activity);
                };

                var random = new TickRandom(seed + offset);
                random.gateActivity = activity + ":movement";
                random.gateChildren = children;
                random.initialGateOrder = children.stream().toList();
                return random;
            }

            @Override
            void observeSpawn(Mob mob, JsonObject spec, TickRandom random, TickRandom levelRandom) {
                if (spec == input) {
                    subject = mob;
                }

                if (mob instanceof Hoglin hoglin) {
                    if (spec.has("immune")) {
                        hoglin.setImmuneToZombification(spec.get("immune").getAsBoolean());
                    }

                    if (spec.has("cannotBeHunted")) {
                        set(hoglin, "cannotBeHunted", spec.get("cannotBeHunted").getAsBoolean());
                    }

                    if (spec.has("persistent")) {
                        set(hoglin, "persistenceRequired", spec.get("persistent").getAsBoolean());
                    }

                    spec.add("spawnBrain", observeBrain(hoglin));
                    var tag = packedBrain(hoglin);
                    spec.add("savedSpawnBrain", brainJson(tag));
                    spec.addProperty("spawnBrainNbt", encode(tag));
                } else if (mob instanceof AbstractPiglin piglin) {
                    if (spec.has("immune")) {
                        piglin.setImmuneToZombification(spec.get("immune").getAsBoolean());
                    }

                    if (spec.has("baby")) {
                        piglin.setBaby(spec.get("baby").getAsBoolean());
                    }
                }

                spec.add("spawnState", observeState(mob, null));
                spec.addProperty("nextSpawnRandom", random.peek());
                spec.addProperty("nextSpawnLevel", levelRandom.peek());
                spec.addProperty("spawnLevelDrawsEnd", levelRandom.draws.size());
            }

            @Override
            boolean act(Mob mob, List<Mob> actors, List<ServerPlayer> players, JsonObject action) {
                var actor = action.has("actor") ? actors.get(action.get("actor").getAsInt()) : null;
                var body = actor == null ? mob : actor;

                switch (action.get("kind").getAsString()) {
                    case "mob_place", "actor_place" -> placeForTick(body, action);

                    case "mob_hurt" -> hurt((Hoglin)mob, actor, players, action);
                    case "mob_health" -> body.setHealth(action.get("value").getAsFloat());
                    case "player_health" -> player(players, action).setHealth(action.get("value").getAsFloat());
                    case "mob_damage_cooldown" -> {
                        body.damageCooldownTime = action.get("ticks").getAsInt();
                        set(body, "lastHurt", action.get("lastHurt").getAsFloat());
                    }

                    case "mob_equip" -> equip(body, action);
                    case "mob_name" -> body.setCustomName(Component.literal(action.get("value").getAsString()));
                    case "mob_drop_chance" -> body.setDropChance(
                        EquipmentSlot.MAINHAND,
                        action.get("value").getAsFloat());
                    case "mob_effect" -> addEffect(body, action);

                    case "hoglin_exposure" -> ((Hoglin)body).setTimeInOverworld(action.get("value").getAsInt());
                    case "hoglin_immunity" ->
                        ((Hoglin)body).setImmuneToZombification(action.get("value").getAsBoolean());
                    case "hoglin_pacified_ttl" -> shorten(body.getBrain(), MemoryModuleType.PACIFIED, action);
                    case "hoglin_avoid_ttl" -> shorten(body.getBrain(), MemoryModuleType.AVOID_TARGET, action);
                    case "hoglin_feed" -> feed((Hoglin)body, player(players, action));

                    case "set_block" -> setBlock(level, action);
                    default -> {
                        return false;
                    }
                }

                return true;
            }

            private static <T> void shorten(Brain<?> brain, MemoryModuleType<T> type, JsonObject action) {
                var value = brain.getMemory(type).orElseThrow();
                brain.setMemoryWithExpiry(type, value, action.get("value").getAsLong());
            }

            private void feed(Hoglin hoglin, ServerPlayer player) {
                var result = new JsonObject();
                result.addProperty("kind", "feed");
                result.addProperty("id", hoglin.getId());
                result.addProperty("heldBefore", player.getMainHandItem().getCount());
                result.addProperty("loveBefore", hoglin.getInLoveTime());
                var interaction = hoglin.interact(player, InteractionHand.MAIN_HAND, hoglin.position());
                result.addProperty("result", interaction.getClass().getSimpleName());
                result.addProperty("consumesAction", interaction.consumesAction());
                result.addProperty("heldAfter", player.getMainHandItem().getCount());
                result.addProperty("loveAfter", hoglin.getInLoveTime());
                result.addProperty("persistent", hoglin.isPersistenceRequired());
                actionResults.add(result);
            }

            private void hurt(Hoglin hoglin, Mob actor, List<ServerPlayer> players, JsonObject action) {
                var source = damageSource(hoglin, actor, players, action);
                var result = new JsonObject();
                result.addProperty("kind", "hurt");
                result.addProperty("healthBefore", hoglin.getHealth());
                result.addProperty("accepted", hoglin.hurtServer(level, source, action.get("amount").getAsFloat()));
                result.addProperty("healthAfter", hoglin.getHealth());
                result.add("herd", observeHerd());
                actionResults.add(result);
            }

            @Override
            void afterMobTick(Mob mob) {
                if (observeHerdSteps) {
                    var step = new JsonObject();
                    step.addProperty("id", mob.getId());
                    step.add("herd", observeHerd());
                    herdSteps.add(step);
                }
            }

            private JsonArray observeHerd() {
                var rows = new JsonArray();
                rows.add(herdState(subject));
                for (var actor : actors) {
                    rows.add(herdState(actor.mob()));
                }

                return rows;
            }

            private static JsonObject herdState(Mob mob) {
                var row = new JsonObject();
                row.addProperty("id", mob.getId());
                row.addProperty("health", mob.getHealth());
                row.addProperty("syncVelocity", mob.syncVelocity);
                row.add("motion", BrainMobTicks.value(mob.getDeltaMovement()));
                if (mob instanceof Hoglin) {
                    var brain = mob.getBrain();
                    row.add("attack", BrainMobTicks.memory(brain, MemoryModuleType.ATTACK_TARGET));
                    row.add("avoid", BrainMobTicks.memory(brain, MemoryModuleType.AVOID_TARGET));
                    row.add("pacified", BrainMobTicks.memory(brain, MemoryModuleType.PACIFIED));
                    row.add("breed", BrainMobTicks.memory(brain, MemoryModuleType.BREED_TARGET));
                }

                return row;
            }

            @Override
            void afterReload(Mob mob, List<Mob> order, TickRandom random, int firstDraw) {
                subject = mob;
                reloaded = observeReload(mob, order, random, firstDraw, observeBrain(mob));
            }

            void observeNativeNewMob(Mob mob) {
                var identity = newMobIdentity(mob);
                nativeNewMob = new JsonObject();
                nativeNewMob.add("state", observeState(mob, identity));
                nativeNewMob.add("packedBrain", brainJson(packedBrain(mob)));
            }

            private static String newMobIdentity(Mob mob) {
                return (mob instanceof Zoglin ? "conversion:" : "birth:") + mob.getId();
            }

            @Override
            void addNewMob(Mob parent, Mob child, TickRandom random, List<TickRandom> gates) {
                var identity = newMobIdentity(child);
                if (parent.isRemoved() && child instanceof Zoglin) {
                    conversion = nativeNewMob;
                    conversion.addProperty("fromId", parent.getId());
                    conversion.addProperty("toId", child.getId());
                    conversion.addProperty("uuidTransferred", parent.getUUID().equals(child.getUUID()));
                } else if (child instanceof Hoglin) {
                    birth = nativeNewMob;
                } else {
                    throw new IllegalStateException("Unexpected actor birth in hoglin capture: " + child.getType());
                }

                nativeNewMob.add("seededBrain", observeBrain(child));
                nativeNewMob.add("seededDraws", random.draws.deepCopy());
                actors.add(new CapturedActor(child, random, gates, identity));
            }

            void observeExperience(ExperienceOrb orb) {
                var row = new JsonObject();
                row.addProperty("id", orb.getId());
                row.addProperty("value", orb.getValue());
                row.add("position", BrainMobTicks.value(orb.position()));
                experience.add(row);
            }

            @Override
            void observeTick(JsonObject row, Mob mob, List<ServerPlayer> players, TickListener listener) {
                row.add("hoglin", observeState(mob, null));
                row.add("brain", observeBrain(mob));
                var observedActors = new JsonArray();
                for (var actor : actors) {
                    var actorRow = observeState(actor.mob(), actor.identity());
                    addRandom(actorRow, actor.random());
                    if (actor.mob() instanceof Hoglin || actor.mob() instanceof Zoglin) {
                        actorRow.add("brain", observeBrain(actor.mob()));
                        var gates = new JsonArray();
                        for (var gate : actor.gates()) {
                            gates.add(observeGate(gate));
                        }

                        actorRow.add("gates", gates);
                    }

                    observedActors.add(actorRow);
                }

                row.add("actors", observedActors);
                row.add("players", observePlayers(players));
                row.add("actionResults", actionResults);
                row.add("levelDrawOffsets", levelOffsets);
                row.add("soundOrigins", soundOrigins);
                row.add("broadcastOrder", listener.order);
                if (observeHerdSteps) {
                    row.add("herdSteps", herdSteps);
                }

                if (!repellentSites.isEmpty()) {
                    var sites = new JsonArray();
                    for (var site : repellentSites) {
                        var state = new JsonObject();
                        state.add("position", AllayCapture.blockPosition(site));
                        state.addProperty("state", level.getBlockState(site).toString());
                        sites.add(state);
                    }

                    row.add("repellentSites", sites);
                }

                if (reloaded != null) {
                    row.add("hoglinReload", reloaded);
                }

                if (birth != null) {
                    row.add("birth", birth);
                }

                if (!experience.isEmpty()) {
                    row.add("experience", experience);
                }

                if (conversion != null) {
                    row.add("conversion", conversion);
                }
            }

            @Override
            JsonObject observeState(Mob mob, String identity) {
                var row = super.observeState(mob, identity);
                row.addProperty("baby", mob.isBaby());
                row.addProperty("width", mob.getBbWidth());
                row.addProperty("height", mob.getBbHeight());
                row.addProperty("eyeHeight", mob.getEyeHeight());

                row.addProperty("attackKnockback", mob.getAttributeValue(Attributes.ATTACK_KNOCKBACK));
                row.addProperty("knockbackResistance", mob.getAttributeValue(Attributes.KNOCKBACK_RESISTANCE));
                row.addProperty("syncVelocity", mob.syncVelocity);
                row.addProperty("lastHurt", (Number)get(mob, "lastHurt"));

                if (mob instanceof Hoglin hoglin) {
                    addSpeciesState(row, hoglin);
                } else if (mob instanceof Zoglin zoglin) {
                    row.addProperty("attackAnimation", zoglin.getAttackAnimationRemainingTicks());
                }

                return row;
            }

            private static void addSpeciesState(JsonObject row, Hoglin hoglin) {
                row.addProperty("age", hoglin.getAge());
                row.addProperty("forcedAge", (Number)get(hoglin, "forcedAge"));
                row.addProperty("ageLocked", hoglin.isAgeLocked());
                row.addProperty("love", hoglin.getInLoveTime());
                var cause = hoglin.getLoveCause();
                row.add("loveCause", cause == null ? JsonNull.INSTANCE : BrainMobTicks.value(cause));
                row.addProperty("attackAnimation", hoglin.getAttackAnimationRemainingTicks());
                row.addProperty("immune", hoglin.getEntityData().get(IMMUNE));
                row.addProperty("exposure", (Number)get(hoglin, "timeInOverworld"));
                row.addProperty("cannotBeHunted", (Boolean)get(hoglin, "cannotBeHunted"));
                row.addProperty("canBeHunted", hoglin.canBeHunted());
            }

            private static JsonObject observeBrain(Mob mob) {
                var brain = mob.getBrain();
                var row = BrainMobTicks.observeBrain(brain, mob instanceof Zoglin ? ZOGLIN_OBSERVED : MEMORIES);
                var memories = row.getAsJsonObject("memories");
                if (mob instanceof Hoglin) {
                    AllayCapture.memory(
                        memories,
                        brain,
                        MemoryModuleType.NEAREST_REPELLENT,
                        AllayCapture::blockPosition);
                }

                observeTrackers(memories, brain);
                observeBrainStatus(row, brain);
                return row;
            }

            static String savedState(CompoundTag tag) {
                var state = new CompoundTag();
                for (var key : List.of("IsImmuneToZombification", "TimeInOverworld", "CannotBeHunted",
                    "Age", "ForcedAge", "AgeLocked", "InLove", "LoveCause", "PersistenceRequired")) {
                    if (tag.contains(key)) {
                        state.put(key, tag.get(key));
                    }
                }

                return encode(state);
            }
        }

        private static final class AllayCapture {
            private static final java.util.List<MemoryModuleType<?>> MEMORIES = java.util.List.of(
                MemoryModuleType.NEAREST_LIVING_ENTITIES, MemoryModuleType.NEAREST_PLAYERS,
                MemoryModuleType.NEAREST_VISIBLE_PLAYER, MemoryModuleType.NEAREST_VISIBLE_ATTACKABLE_PLAYER,
                MemoryModuleType.NEAREST_VISIBLE_ATTACKABLE_PLAYERS, MemoryModuleType.PATH, MemoryModuleType.HURT_BY,
                MemoryModuleType.HURT_BY_ENTITY, MemoryModuleType.CANT_REACH_WALK_TARGET_SINCE,
                MemoryModuleType.NEAREST_VISIBLE_WANTED_ITEM, MemoryModuleType.IS_PANICKING,
                MemoryModuleType.ITEM_PICKUP_COOLDOWN_TICKS, MemoryModuleType.LIKED_NOTEBLOCK_COOLDOWN_TICKS);

            private final ServerLevel level;
            private final com.mojang.serialization.DynamicOps<com.google.gson.JsonElement> itemOps;
            private final long itemSeed;
            private final JsonObject input;

            private final java.util.Set<Entity> ordered = new java.util.LinkedHashSet<>();
            private final java.util.List<ChunkPos> forcedChunks = new ArrayList<>();
            private final Map<Allay, Child> children = new java.util.LinkedHashMap<>();

            private net.minecraft.world.level.block.entity.JukeboxBlockEntity jukebox;

            private JsonArray packets = new JsonArray();
            private JsonArray allayBirths;
            private JsonArray itemBirths;
            private JsonArray interactions;
            private JsonArray pickups;
            private JsonObject reload;

            private int actionLevelDraws;
            private int beforeEntityLevelDraws;
            private int afterEntityLevelDraws;

            AllayCapture(ServerLevel level, JsonObject input) {
                this.level = level;
                this.input = input;
                itemOps = level.registryAccess().createSerializationContext(com.mojang.serialization.JsonOps.INSTANCE);
                itemSeed = input.get("itemSeed").getAsLong();

                if (input.has("blockTickChunks")) {
                    for (var chunk : input.getAsJsonArray("blockTickChunks")) {
                        var coordinate = chunk.getAsJsonArray();
                        var position = new ChunkPos(coordinate.get(0).getAsInt(), coordinate.get(1).getAsInt());
                        forceChunk(position);
                    }
                }

                // Scenario players bypass the login and movement ticks that keep their chunks visible to sensors.
                forcePlayerChunk(input.getAsJsonArray("playerPosition"));
                if (input.has("secondPlayer")) {
                    forcePlayerChunk(input.getAsJsonObject("secondPlayer").getAsJsonArray("position"));
                }

                for (var entry : input.getAsJsonArray("actions")) {
                    var action = entry.getAsJsonObject();
                    if (action.get("kind").getAsString().equals("place") && action.has("position")) {
                        forcePlayerChunk(action.getAsJsonArray("position"));
                    }
                }

                level.getChunkSource().tick(() -> false, false);
                awaitForcedChunks();
            }

            private void forcePlayerChunk(JsonArray position) {
                int x = net.minecraft.core.SectionPos.posToSectionCoord(position.get(0).getAsDouble());
                int z = net.minecraft.core.SectionPos.posToSectionCoord(position.get(2).getAsDouble());
                forceChunk(new ChunkPos(x, z));
            }

            private void forceChunk(ChunkPos position) {
                if (level.setChunkForced(position.x(), position.z(), true)) {
                    forcedChunks.add(position);
                }
            }

            private void awaitForcedChunks() {
                // The native ticket update schedules section visibility changes on the server thread.
                var entities = (PersistentEntitySectionManager<?>)get(level, "entityManager");
                var deadline = System.nanoTime() + 60_000_000_000L;
                server.managedBlock(() -> {
                    entities.processPendingLoads();
                    if (forcedChunks.stream().allMatch(level::areEntitiesActuallyLoadedAndTicking)) {
                        return true;
                    }

                    if (System.nanoTime() - deadline >= 0) {
                        throw new IllegalStateException("Forced allay chunks did not finish loading: " + forcedChunks);
                    }

                    return false;
                });
            }

            void releaseBlockChunks() {
                for (var chunk : forcedChunks) {
                    level.setChunkForced(chunk.x(), chunk.z(), false);
                }

                if (!forcedChunks.isEmpty()) {
                    level.getChunkSource().tick(() -> false, false);
                }
            }

            void beginTick(java.util.List<Mob> mobs) {
                // Entity pairing waits for the client to receive its chunk. Run the native sender before actions.
                for (var player : level.players()) {
                    var sender = player.connection.chunkSender;
                    sender.sendNextChunks(player);
                    sender.onChunkBatchReceivedByClient(9.0F);
                    level.getChunkSource().move(player);
                }

                ordered.removeIf(Entity::isRemoved);
                ordered.addAll(mobs);
                for (var child : children.values()) {
                    child.random.draws = new JsonArray();
                    for (var gate : child.gates) {
                        gate.draws = new JsonArray();
                    }
                }

                packets = new JsonArray();
                allayBirths = new JsonArray();
                itemBirths = new JsonArray();
                interactions = new JsonArray();
                pickups = new JsonArray();
                reload = null;
            }

            boolean act(Allay allay, java.util.List<ServerPlayer> players, JsonObject action) {
                var player = players.get(action.has("player") ? action.get("player").getAsInt() : 0);
                var hand = action.has("hand") && action.get("hand").getAsString().equals("off")
                    ? InteractionHand.OFF_HAND : InteractionHand.MAIN_HAND;

                switch (action.get("kind").getAsString()) {
                    case "allay_player_hold" -> player.setItemInHand(hand, readStack(action));

                    case "allay_interact" -> {
                        var result = allay.interact(player, hand, allay.position());

                        var interaction = new JsonObject();
                        interaction.addProperty("player", player.getId());
                        interaction.addProperty("hand", hand.name());
                        interaction.addProperty("result", result.getClass().getSimpleName());
                        interaction.addProperty("consumesAction", result.consumesAction());
                        interactions.add(interaction);
                        findBirths("action");
                    }

                    case "allay_drop" -> drop(action);
                    case "allay_set_block" -> setBlock(level, action);

                    case "allay_play_note" -> {
                        var position = corner(action.getAsJsonArray("position"));
                        var state = level.getBlockState(position);
                        if (!state.is(Blocks.NOTE_BLOCK) || !level.shouldTickBlocksAt(position)) {
                            throw new IllegalStateException("Note block cannot tick at " + position);
                        }

                        state.attack(level, position, player);
                    }

                    case "allay_note_cooldown" -> allay.getBrain().setMemory(
                        MemoryModuleType.LIKED_NOTEBLOCK_COOLDOWN_TICKS, action.get("value").getAsInt());
                    case "allay_place" -> {
                        allay.setPos(readVector(action.getAsJsonArray("position")));
                        allay.setDeltaMovement(Vec3.ZERO);
                    }

                    case "allay_jukebox_start" -> {
                        var position = corner(action.getAsJsonArray("position"));
                        if (!(level.getBlockEntity(position)
                            instanceof net.minecraft.world.level.block.entity.JukeboxBlockEntity box)
                            || !level.shouldTickBlocksAt(position)) {
                            throw new IllegalStateException("Jukebox cannot tick at " + position);
                        }

                        jukebox = box;
                        jukebox.setTheItem(readStack(action));
                    }
                    case "allay_jukebox_stop" -> jukebox.getSongPlayer().stop(level, jukebox.getBlockState());
                    default -> {
                        return false;
                    }
                }

                return true;
            }

            private void drop(JsonObject action) {
                var position = readVector(action.getAsJsonArray("position"));
                var velocity = action.has("motion") ? readVector(action.getAsJsonArray("motion")) : Vec3.ZERO;
                var item = new ItemEntity(level, position.x, position.y, position.z, readStack(action),
                    velocity.x, velocity.y, velocity.z);
                item.setId(action.get("id").getAsInt());
                item.setPickUpDelay(action.get("pickupDelay").getAsInt());

                var random = new TickRandom(itemSeed + item.getId());
                item.setUUID(net.minecraft.util.Mth.createInsecureUUID(random));
                set(item, "bobOffs", random.nextFloat() * (float)Math.PI * 2.0F);
                item.setYRot(random.nextFloat() * 360.0F);
                set(item, "random", random);
                if (!level.addFreshEntity(item)) {
                    throw new IllegalStateException("Could not register item " + item.getId());
                }

                recordItemBirth(item, "drop", random);
            }

            private void findBirths(String phase) {
                for (var entity : level.getAllEntities()) {
                    if (ordered.contains(entity)) {
                        continue;
                    }

                    if (entity instanceof ItemEntity item) {
                        var random = new TickRandom(itemSeed + item.getId());
                        set(item, "random", random);
                        recordItemBirth(item, phase, random);
                    } else if (entity instanceof Allay child) {
                        recordAllayBirth(child, phase);
                    }
                }
            }

            private record Child(TickRandom random, java.util.List<TickRandom> gates) {}

            private void recordAllayBirth(Allay child, String phase) {
                var random = new TickRandom(input.get("childSeed").getAsLong());
                set(child, "random", random);
                // The already registered child retains its native UUID. Replay the construction prefix to seed
                // its initial yaw, sensors and idle gate before its first native tick.
                net.minecraft.util.Mth.createInsecureUUID(random);
                float yaw = random.nextFloat() * (float)(Math.PI * 2);
                child.snapTo(child.position(), yaw, child.getXRot());
                child.setYHeadRot(yaw);
                BrainMobTicks.rebuildBrain(child, Brain.Packed.EMPTY);
                var gates = seedGates(child, input.get("childGateSeed").getAsLong());
                children.put(child, new Child(random, gates));
                ordered.add(child);

                var birth = observeAllay(child);
                birth.remove("uuid");
                birth.addProperty("phase", phase);
                birth.addProperty("yaw", yaw);
                birth.add("position", coordinates(child.position()));
                birth.add("brain", observeBrain(child));
                birth.add("constructionDraws", random.draws);
                birth.addProperty("nextRandom", random.peek());
                allayBirths.add(birth);
                random.draws = new JsonArray();
            }

            private void recordItemBirth(ItemEntity item, String phase, TickRandom random) {
                ordered.add(item);
                var birth = observeItem(item);
                birth.addProperty("phase", phase);
                birth.add("constructionDraws", random.draws.deepCopy());
                birth.addProperty("nextRandom", random.peek());
                itemBirths.add(birth);
            }

            void tick(TickRandom levelRandom, java.util.Set<Entity> known) {
                actionLevelDraws = levelRandom.draws.size();
                tickBlockWorld(level, ordered, () -> beforeEntityLevelDraws = levelRandom.draws.size(), entity -> {
                    if (entity instanceof Allay allay) {
                        tickAllay(allay);
                    } else {
                        level.tickNonPassenger(entity);
                    }

                    findBirths("entity");
                }, () -> {
                    known.addAll(children.keySet());
                    afterEntityLevelDraws = levelRandom.draws.size();
                });
            }

            private void tickAllay(Allay allay) {
                var counts = new java.util.LinkedHashMap<ItemEntity, Integer>();
                for (var entity : ordered) {
                    if (entity instanceof ItemEntity item && !item.isRemoved()) {
                        counts.put(item, item.getItem().getCount());
                    }
                }

                level.tickNonPassenger(allay);

                // Measure the carrier's transfers before any later item ticks can merge or discard stacks.
                for (var entry : counts.entrySet()) {
                    var item = entry.getKey();
                    int remaining = item.isRemoved() ? 0 : item.getItem().getCount();
                    if (remaining < entry.getValue()) {
                        var pickup = new JsonObject();
                        pickup.addProperty("collector", allay.getId());
                        pickup.addProperty("item", item.getId());
                        pickup.addProperty("count", entry.getValue() - remaining);
                        pickup.addProperty("remaining", remaining);
                        pickups.add(pickup);
                    }
                }
            }

            void observeTick(JsonObject row, Allay allay, java.util.List<ServerPlayer> players, TickListener listener) {
                row.addProperty("gameTime", level.getGameTime());
                row.addProperty("actionLevelDraws", actionLevelDraws);
                row.addProperty("beforeEntityLevelDraws", beforeEntityLevelDraws);
                row.addProperty("afterEntityLevelDraws", afterEntityLevelDraws);

                row.add("allay", observeAllay(allay));
                row.add("brain", observeBrain(allay));

                row.add("interactions", interactions);
                row.add("itemBirths", itemBirths);
                row.add("pickups", pickups);

                row.add("allayPackets", packets);
                row.add("broadcastOrder", listener.order);

                if (!children.isEmpty()) {
                    row.add("allayBirths", allayBirths);
                    row.add("allayChildren", observeChildren(players.get(0)));
                }

                if (jukebox != null) {
                    var box = new JsonObject();
                    box.add("position", blockPosition(jukebox.getBlockPos()));
                    box.add("disc", observeStack(jukebox.getTheItem()));
                    box.addProperty("playing", jukebox.getSongPlayer().getSong() != null);
                    box.addProperty("songTick", jukebox.getSongPlayer().getTicksSinceSongStarted());
                    row.add("jukebox", box);
                }

                if (reload != null) {
                    row.add("reload", reload);
                }

                var items = new JsonArray();
                for (var entity : ordered) {
                    if (entity instanceof ItemEntity item) {
                        items.add(observeItem(item));
                    }
                }

                row.add("items", items);

                var playerRows = new JsonArray();
                for (var player : players) {
                    playerRows.add(observePlayer(player));
                }

                row.add("players", playerRows);
            }

            private JsonArray observeChildren(ServerPlayer player) {
                var rows = new JsonArray();
                for (var entry : children.entrySet()) {
                    var child = entry.getKey();
                    var randoms = entry.getValue();
                    var row = observe(child, player);
                    var state = observeAllay(child);
                    state.remove("uuid");
                    row.add("allay", state);
                    row.add("brain", observeBrain(child));
                    row.add("randomDraws", randoms.random.draws);
                    row.addProperty("nextRandom", randoms.random.peek());

                    var gateRows = new JsonArray();
                    for (var gate : randoms.gates) {
                        var gateRow = new JsonObject();
                        gateRow.add("draws", gate.draws);
                        gateRow.addProperty("next", gate.peek());
                        gateRows.add(gateRow);
                    }

                    row.add("gates", gateRows);
                    rows.add(row);
                }

                return rows;
            }

            net.minecraft.server.network.ServerGamePacketListenerImpl listen(
                net.minecraft.network.Connection connection, ServerPlayer player,
                com.mojang.authlib.GameProfile profile, TickListener delegate
            ) {
                return new net.minecraft.server.network.ServerGamePacketListenerImpl(server, connection, player,
                    net.minecraft.server.network.CommonListenerCookie.createInitial(profile, false)) {
                    @Override
                    public void send(net.minecraft.network.protocol.Packet<?> packet) {
                        delegate.send(packet);
                        observePacket(packet, delegate.order);
                    }
                };
            }

            private void observePacket(net.minecraft.network.protocol.Packet<?> packet, JsonArray order) {
                var row = new JsonObject();

                switch (packet) {
                    case net.minecraft.network.protocol.game.ClientboundTakeItemEntityPacket take -> {
                        row.addProperty("kind", "takeItem");
                        row.addProperty("collector", take.getPlayerId());
                        row.addProperty("item", take.getItemId());
                        row.addProperty("count", take.getAmount());
                        order.add("takeItem:" + take.getItemId());
                    }

                    case net.minecraft.network.protocol.game.ClientboundLevelEventPacket event -> {
                        row.addProperty("kind", "levelEvent");
                        row.addProperty("event", event.getType());
                        row.addProperty("data", event.getData());
                        row.add("position", blockPosition(event.getPos()));
                        order.add("levelEvent:" + event.getType());
                    }

                    case net.minecraft.network.protocol.game.ClientboundBlockEventPacket event -> {
                        row.addProperty("kind", "blockEvent");
                        row.addProperty("block", BuiltInRegistries.BLOCK.getKey(event.getBlock()).toString());
                        row.add("position", blockPosition(event.getPos()));
                        row.addProperty("a", event.getB0());
                        row.addProperty("b", event.getB1());
                        order.add("blockEvent:" + row.get("block").getAsString());
                    }

                    case net.minecraft.network.protocol.game.ClientboundLevelParticlesPacket particle -> {
                        var id = BuiltInRegistries.PARTICLE_TYPE.getKey(particle.particle().getType()).toString();
                        row.addProperty("kind", "particle");
                        row.addProperty("particle", id);
                        row.add("position", vector(particle.x(), particle.y(), particle.z()));
                        row.add("offset", vector(particle.xDist(), particle.yDist(), particle.zDist()));
                        row.addProperty("count", particle.count());
                        order.add("particle:" + id);
                    }

                    default -> {
                        return;
                    }
                }

                packets.add(row);
            }

            void beforeReload(Allay allay) {
                reload = new JsonObject();
                reload.add("before", observeReload(allay));
                ordered.remove(allay);
            }

            void afterReload(Allay allay) {
                ordered.add(allay);
                reload.add("after", observeReload(allay));
            }

            private JsonObject observeReload(Allay allay) {
                var row = new JsonObject();
                row.add("allay", observeAllay(allay));
                row.add("brain", observeBrain(allay));
                row.add("position", coordinates(allay.position()));
                row.add("motion", coordinates(allay.getDeltaMovement()));
                row.add("rotation", vector(allay.getYRot(), allay.getXRot(), allay.getYHeadRot()));

                var output = net.minecraft.world.level.storage.TagValueOutput.createWithContext(
                    net.minecraft.util.ProblemReporter.DISCARDING, level.registryAccess());
                allay.saveWithoutId(output);
                var tag = output.buildResult();
                var state = new CompoundTag();
                for (var key : java.util.List.of(
                    "Brain", "equipment", "Inventory", "listener", "DuplicationCooldown", "NoGravity", "CanPickUpLoot"
                )) {
                    var value = tag.get(key);
                    if (value != null) {
                        state.put(key, value);
                    }
                }

                row.addProperty("state", encode(state));
                row.addProperty("stateSnbt", state.toString());
                return row;
            }

            JsonObject observeAllay(Allay allay) {
                var row = new JsonObject();
                row.addProperty("id", allay.getId());
                row.addProperty("uuid", allay.getUUID().toString());
                row.addProperty("tickCount", allay.tickCount);
                row.addProperty("noGravity", allay.isNoGravity());

                row.addProperty("dancing", allay.isDancing());
                row.addProperty("duplicationCooldown", (Number)get(allay, "duplicationCooldown"));
                row.addProperty("canDuplicate", allay.getEntityData().get(allayDuplicationAccessor()));
                row.add("jukebox", blockPosition((BlockPos)get(allay, "jukeboxPos")));

                var vibration = net.minecraft.world.level.gameevent.vibrations.VibrationSystem.Data.CODEC
                    .encodeStart(itemOps, allay.getVibrationData()).getOrThrow();
                row.add("vibration", vibration);
                row.addProperty("reloadVibrationParticle", allay.getVibrationData().shouldReloadVibrationParticle());

                row.add("mainHand", observeStack(allay.getMainHandItem()));
                row.add("offHand", observeStack(allay.getOffhandItem()));
                row.add("inventory", observeStack(allay.getInventory().getItem(0)));

                row.add("flightInput", vector(allay.xxa, allay.yya, allay.zza));
                var move = allay.getMoveControl();
                // The flying control consumes MOVE_TO in its own tick but retains the waypoint coordinates.
                row.add("lastFlightWaypoint", vector(move.getWantedX(), move.getWantedY(), move.getWantedZ()));
                row.addProperty("navigationSpeed", (Number)get(allay.getNavigation(), "speedModifier"));

                return row;
            }

            @SuppressWarnings("unchecked")
            private static net.minecraft.network.syncher.EntityDataAccessor<Boolean> allayDuplicationAccessor() {
                return (net.minecraft.network.syncher.EntityDataAccessor<Boolean>)staticField(
                    Allay.class, "DATA_CAN_DUPLICATE");
            }

            @SuppressWarnings("unchecked")
            static JsonObject observeActivityOrder(Allay allay) {
                var row = new JsonObject();
                var priorities = (Map<Integer, Map<net.minecraft.world.entity.schedule.Activity, ?>>)
                    get(allay.getBrain(), "availableBehaviorsByPriority");
                for (var priority : priorities.entrySet()) {
                    var activities = new JsonArray();
                    for (var activity : priority.getValue().keySet()) {
                        activities.add(activity.getName());
                    }

                    row.add(priority.getKey().toString(), activities);
                }

                return row;
            }

            static JsonObject observeBrain(Allay allay) {
                var brain = allay.getBrain();
                var row = BrainMobTicks.observeBrain(brain, MEMORIES);
                var memories = row.getAsJsonObject("memories");
                memory(memories, brain, MemoryModuleType.LIKED_PLAYER,
                    uuid -> new com.google.gson.JsonPrimitive(uuid.toString()));
                memory(memories, brain, MemoryModuleType.LIKED_NOTEBLOCK_POSITION, position -> {
                    var value = new JsonObject();
                    value.addProperty("dimension", position.dimension().identifier().toString());
                    value.add("position", blockPosition(position.pos()));
                    return value;
                });

                memory(memories, brain, MemoryModuleType.NEAREST_VISIBLE_LIVING_ENTITIES, visible -> {
                    var ids = new JsonArray();
                    for (var entity : visible.nearbyEntities()) {
                        ids.add(entity.getId());
                    }

                    return ids;
                });

                memory(memories, brain, MemoryModuleType.LOOK_TARGET, AllayCapture::tracker);
                memory(memories, brain, MemoryModuleType.WALK_TARGET, walk -> {
                    var value = tracker(walk.getTarget());
                    value.addProperty("speed", walk.getSpeedModifier());
                    value.addProperty("closeEnough", walk.getCloseEnoughDist());
                    return value;
                });

                var activities = new JsonArray();
                brain.getActiveActivities().stream().map(net.minecraft.world.entity.schedule.Activity::getName)
                    .sorted().forEach(activities::add);
                row.add("activities", activities);

                var sensors = new JsonObject();
                var sensorMap = (Map<?, ?>)get(brain, "sensors");
                for (var entry : sensorMap.entrySet()) {
                    var key = BuiltInRegistries.SENSOR_TYPE.getKey(
                        (net.minecraft.world.entity.ai.sensing.SensorType<?>)entry.getKey());
                    sensors.addProperty(key.toString(), (Number)get(entry.getValue(), "timeToTick"));
                }

                row.add("sensors", sensors);
                return row;
            }

            private static <T> void memory(JsonObject memories, Brain<?> brain, MemoryModuleType<T> type,
                java.util.function.Function<T, com.google.gson.JsonElement> encodeValue) {
                var value = brain.getMemory(type);
                var key = BuiltInRegistries.MEMORY_MODULE_TYPE.getKey(type).toString();
                if (value.isEmpty()) {
                    memories.addProperty(key, "absent");
                    return;
                }

                var row = new JsonObject();
                row.add("value", encodeValue.apply(value.get()));
                var ttl = brain.getTimeUntilExpiry(type);
                row.add("ttl", ttl == Long.MAX_VALUE ? JsonNull.INSTANCE : new com.google.gson.JsonPrimitive(ttl));
                memories.add(key, row);
            }

            private static JsonObject tracker(net.minecraft.world.entity.ai.behavior.PositionTracker tracker) {
                var row = new JsonObject();
                if (tracker instanceof net.minecraft.world.entity.ai.behavior.EntityTracker entity) {
                    row.addProperty("kind", "entity");
                    row.addProperty("entity", entity.getEntity().getId());
                    row.addProperty("trackEyeHeight", (Boolean)get(entity, "trackEyeHeight"));
                } else {
                    row.addProperty("kind", "block");
                }

                row.add("block", blockPosition(tracker.currentBlockPosition()));
                row.add("position", coordinates(tracker.currentPosition()));
                return row;
            }

            private JsonObject observeItem(ItemEntity item) {
                var row = new JsonObject();
                row.addProperty("id", item.getId());
                row.add("stack", observeStack(item.getItem()));

                row.add("position", coordinates(item.position()));
                row.add("motion", coordinates(item.getDeltaMovement()));

                row.addProperty("pickupDelay", (Number)get(item, "pickupDelay"));
                row.addProperty("age", item.getAge());
                row.addProperty("tickCount", item.tickCount);
                row.addProperty("removed", item.isRemoved());

                var thrower = (net.minecraft.world.entity.EntityReference<?>)get(item, "thrower");
                row.addProperty("thrower", thrower == null ? null : thrower.getUUID().toString());
                var pickupTarget = (UUID)get(item, "target");
                row.addProperty("pickupTarget", pickupTarget == null ? null : pickupTarget.toString());

                return row;
            }

            private JsonObject observePlayer(ServerPlayer player) {
                var row = new JsonObject();
                row.addProperty("id", player.getId());
                row.addProperty("uuid", player.getUUID().toString());
                row.addProperty("mode", player.gameMode.getGameModeForPlayer().getName());

                row.add("position", coordinates(player.position()));
                row.add("eyes", coordinates(player.getEyePosition()));

                row.add("mainHand", observeStack(player.getMainHandItem()));
                row.add("offHand", observeStack(player.getOffhandItem()));

                var inventory = new JsonArray();
                for (int slot = 0; slot < player.getInventory().getContainerSize(); slot++) {
                    var stack = player.getInventory().getItem(slot);
                    if (!stack.isEmpty()) {
                        var entry = new JsonObject();
                        entry.addProperty("slot", slot);
                        entry.add("stack", observeStack(stack));
                        inventory.add(entry);
                    }
                }

                row.add("inventory", inventory);
                return row;
            }

            private ItemStack readStack(JsonObject action) {
                if (!action.has("stack") || action.get("stack").isJsonNull()) {
                    return ItemStack.EMPTY;
                }

                return ItemStack.CODEC.parse(itemOps, action.get("stack")).getOrThrow();
            }

            private com.google.gson.JsonElement observeStack(ItemStack stack) {
                if (stack.isEmpty()) {
                    return JsonNull.INSTANCE;
                }

                return ItemStack.CODEC.encodeStart(itemOps, stack).getOrThrow();
            }

            private static Vec3 readVector(JsonArray point) {
                return new Vec3(point.get(0).getAsDouble(), point.get(1).getAsDouble(), point.get(2).getAsDouble());
            }

            private static JsonArray coordinates(Vec3 point) {
                return vector(point.x, point.y, point.z);
            }

            private static com.google.gson.JsonElement blockPosition(BlockPos point) {
                return point == null ? JsonNull.INSTANCE : vector(point.getX(), point.getY(), point.getZ());
            }
        }

        private static final class CopperGolemCapture implements GameEventListener {
            private static final List<MemoryModuleType<?>> MEMORIES = List.of(
                MemoryModuleType.NEAREST_LIVING_ENTITIES, MemoryModuleType.HURT_BY, MemoryModuleType.HURT_BY_ENTITY,
                MemoryModuleType.CANT_REACH_WALK_TARGET_SINCE, MemoryModuleType.GAZE_COOLDOWN_TICKS,
                MemoryModuleType.IS_PANICKING, MemoryModuleType.TRANSPORT_ITEMS_COOLDOWN_TICKS);

            private static final BoundingBox ARENA = new BoundingBox(-24, 59, -24, 24, 90, 24);
            private static final BlockPos EVENT_RECEIVER = new BlockPos(0, 61, 0);

            private final ServerLevel level;
            private final JsonObject input;
            private final com.mojang.serialization.DynamicOps<JsonElement> itemOps;

            private final List<ChunkPos> forcedChunks = new ArrayList<>();
            private final Set<Entity> ordered = new LinkedHashSet<>();
            private final Map<BlockPos, JsonArray> containerSlots = new LinkedHashMap<>();
            private final Map<BlockEntity, Integer> containerIds = new IdentityHashMap<>();
            private final Map<ItemEntity, TickRandom> itemRandoms = new LinkedHashMap<>();
            private final java.lang.reflect.Method tickBlock;
            private final BlockPos statuePosition;

            private TickListener listener;
            private JsonArray packets;
            private JsonArray gameEvents;
            private JsonArray itemBirths;
            private JsonArray interactions;
            private JsonArray scheduledBlocks;

            private JsonObject golemReload;
            private JsonObject storageReload;
            private JsonObject pendingBlockEvents;
            private JsonObject levelDrawOffsets;

            CopperGolemCapture(ServerLevel level, JsonObject input) {
                this.level = level;
                this.input = input;
                statuePosition = input.has("statuePosition") ? corner(input.getAsJsonArray("statuePosition")) : null;
                itemOps = level.registryAccess().createSerializationContext(com.mojang.serialization.JsonOps.INSTANCE);
                try {
                    tickBlock = ServerLevel.class.getDeclaredMethod("tickBlock", BlockPos.class, Block.class);
                    tickBlock.setAccessible(true);
                } catch (ReflectiveOperationException error) {
                    throw new IllegalStateException("Cannot access the vanilla scheduled block tick", error);
                }

                var requiredChunks = new ArrayList<ChunkPos>();
                for (var entry : input.getAsJsonArray("blockTickChunks")) {
                    var chunk = entry.getAsJsonArray();
                    var pos = new ChunkPos(chunk.get(0).getAsInt(), chunk.get(1).getAsInt());
                    requiredChunks.add(pos);
                    if (level.setChunkForced(pos.x(), pos.z(), true)) {
                        forcedChunks.add(pos);
                    }
                }

                level.getChunkSource().tick(() -> false, false);
                var deadline = System.nanoTime() + 60_000_000_000L;
                server.managedBlock(() -> {
                    var ready = requiredChunks.stream()
                        .allMatch(chunk -> level.isPositionTickingWithEntitiesLoaded(chunk.pack()));
                    if (ready) {
                        return true;
                    }

                    if (System.nanoTime() >= deadline) {
                        throw new IllegalStateException(
                            "Copper golem chunks did not become eligible for scheduled ticks");
                    }

                    return false;
                });

                level.getChunkAt(EVENT_RECEIVER).getListenerRegistry(
                    SectionPos.blockToSectionCoord(EVENT_RECEIVER.getY())).register(this);
            }

            void close() {
                level.getChunkAt(EVENT_RECEIVER).getListenerRegistry(
                    SectionPos.blockToSectionCoord(EVENT_RECEIVER.getY())).unregister(this);
                level.getBlockTicks().clearArea(ARENA);
                level.clearBlockEvents(ARENA);
                for (var chunk : forcedChunks) {
                    level.setChunkForced(chunk.x(), chunk.z(), false);
                }

                if (!forcedChunks.isEmpty()) {
                    level.getChunkSource().tick(() -> false, false);
                }
            }

            void buildContainers() {
                for (var entry : input.getAsJsonArray("containers")) {
                    var spec = entry.getAsJsonObject();
                    var pos = corner(spec.getAsJsonArray("position"));
                    containerSlots.put(pos, new JsonArray());
                    placeBlock(pos, spec, 818);
                    if (spec.has("slots")) {
                        var chest = (ChestBlockEntity)level.getBlockEntity(pos);
                        for (var field : spec.getAsJsonObject("slots").entrySet()) {
                            chest.setItem(Integer.parseInt(field.getKey()), readStack(field.getValue()));
                        }
                    }
                }
            }

            private void placeBlock(BlockPos pos, JsonObject spec, int flags) {
                var block = BuiltInRegistries.BLOCK.getValue(Identifier.parse(spec.get("block").getAsString()));
                var state = block.defaultBlockState();
                if (spec.has("facing")) {
                    state = state.setValue(ChestBlock.FACING, Direction.byName(spec.get("facing").getAsString()));
                }

                if (spec.has("type")) {
                    state = state.setValue(ChestBlock.TYPE, ChestType.valueOf(spec.get("type").getAsString()));
                }

                level.setBlock(pos, state, flags);
                level.getPathTypeCache().invalidate(pos);
            }

            void finishConstruction(CopperGolem golem, TickRandom random) {
                // The common constructor replay ends after the two sensor offsets.
                golem.getBrain().setMemory(MemoryModuleType.TRANSPORT_ITEMS_COOLDOWN_TICKS,
                    random.nextInt(60, 100));
            }

            void observeSpawn(CopperGolem golem, SoundSeedRandom sounds) {
                if (input.has("noAi")) {
                    golem.setNoAi(input.get("noAi").getAsBoolean());
                }

                if (input.has("customName")) {
                    golem.setCustomName(Component.literal(input.get("customName").getAsString()));
                }

                if (input.has("yaw")) {
                    var yaw = input.get("yaw").getAsFloat();
                    golem.setYRot(yaw);
                    golem.setYHeadRot(yaw);
                    golem.yBodyRot = yaw;
                }

                if (input.has("mainHand")) {
                    golem.setItemSlot(EquipmentSlot.MAINHAND, readStack(input.get("mainHand")));
                    golem.setGuaranteedDrop(EquipmentSlot.MAINHAND);
                }

                input.add("spawnGolem", observeGolem(golem));
                input.add("spawnBrain", observeBrain(golem));
                input.add("activityOrder", observeActivityOrder(golem.getBrain()));
                input.add("spawnContainers", observeContainers(true));
                input.add("spawnSoundDraws", sounds.draws);
            }

            void beginTick(List<Mob> mobs) {
                ordered.removeIf(Entity::isRemoved);
                ordered.addAll(mobs);
                itemRandoms.keySet().removeIf(Entity::isRemoved);
                for (var random : itemRandoms.values()) {
                    random.draws = new JsonArray();
                }

                packets = new JsonArray();
                gameEvents = new JsonArray();
                itemBirths = new JsonArray();
                interactions = new JsonArray();
                scheduledBlocks = new JsonArray();
                golemReload = null;
                storageReload = null;
                pendingBlockEvents = new JsonObject();
                levelDrawOffsets = new JsonObject();
            }

            boolean act(CopperGolem golem, List<ServerPlayer> players, JsonObject action) {
                var kind = action.get("kind").getAsString();
                if (!kind.startsWith("golem_")) {
                    return false;
                }

                var player = players.get(action.has("player") ? action.get("player").getAsInt() : 0);

                switch (kind) {
                    case "golem_cooldown" -> golem.getBrain().setMemory(
                        MemoryModuleType.TRANSPORT_ITEMS_COOLDOWN_TICKS, action.get("value").getAsInt());

                    case "golem_weather" -> {
                        golem.setWeatherState(WeatherState.valueOf(action.get("state").getAsString()));
                        set(golem, "nextWeatheringTick", action.get("deadline").getAsLong());
                    }

                    case "golem_set_block" -> placeBlock(corner(action.getAsJsonArray("position")), action,
                        Block.UPDATE_ALL);
                    case "golem_break" -> {
                        var pos = corner(action.getAsJsonArray("position"));
                        level.destroyBlock(pos, action.get("dropBlockItem").getAsBoolean(), player);
                    }
                    case "golem_storage_reload" -> reloadStorage(action);

                    case "golem_open_chest" -> {
                        var pos = corner(action.getAsJsonArray("position"));
                        var hit = new BlockHitResult(Vec3.atCenterOf(pos), Direction.UP, pos, false);
                        var result = level.getBlockState(pos).useWithoutItem(level, player, hit);

                        var row = new JsonObject();
                        row.addProperty("kind", kind);
                        row.addProperty("player", player.getId());
                        row.add("position", point(pos));
                        row.addProperty("result", result.getClass().getSimpleName());
                        interactions.add(row);
                    }

                    case "golem_close_chest" -> {
                        player.closeContainer();
                        var row = new JsonObject();
                        row.addProperty("kind", kind);
                        row.addProperty("player", player.getId());
                        interactions.add(row);
                    }

                    case "golem_hurt" -> {
                        var applied = golem.hurtServer(level, golem.damageSources().playerAttack(player),
                            action.get("amount").getAsFloat());

                        var row = new JsonObject();
                        row.addProperty("kind", kind);
                        row.addProperty("player", player.getId());
                        row.addProperty("applied", applied);
                        row.addProperty("health", golem.getHealth());
                        row.addProperty("state", golem.getState().getSerializedName());
                        interactions.add(row);
                    }

                    case "golem_interact" -> {
                        var hand = action.has("hand") && action.get("hand").getAsString().equals("off")
                            ? InteractionHand.OFF_HAND : InteractionHand.MAIN_HAND;
                        var result = golem.interact(player, hand, golem.position());

                        var interaction = new JsonObject();
                        interaction.addProperty("kind", kind);
                        interaction.addProperty("player", player.getId());
                        interaction.addProperty("hand", hand.name());
                        interaction.addProperty("result", result.getClass().getSimpleName());

                        interaction.add("mainHand", observeStack(golem.getMainHandItem()));
                        interaction.add("playerHand", observeStack(player.getItemInHand(hand)));
                        interaction.addProperty("weatherState", golem.getWeatherState().getSerializedName());
                        interaction.addProperty("nextWeatheringTick", (Number)get(golem, "nextWeatheringTick"));
                        interactions.add(interaction);
                    }

                    default -> throw new IllegalArgumentException("Unknown copper golem action " + kind);
                }

                findItems("action");
                return true;
            }

            CopperGolem reload(CopperGolem golem, TickRandom random) {
                golemReload = new JsonObject();
                var saved = saveEntity(golem);
                golemReload.add("before", observeReload(golem, saved));
                lastSave = encode(saved.getCompoundOrEmpty("Brain"));
                lastSaveState = null;
                lastLoadState = null;

                var fresh = EntityTypes.COPPER_GOLEM.create(level, EntitySpawnReason.LOAD);
                fresh.setId(golem.getId());
                set(fresh, "random", random);

                var constructionStart = random.draws.size();
                fresh.setUUID(net.minecraft.util.Mth.createInsecureUUID(random));
                fresh.setYRot(random.nextFloat() * (float)(Math.PI * 2));
                BrainMobTicks.rebuildBrain(fresh, Brain.Packed.EMPTY);
                finishConstruction(fresh, random);

                golemReload.addProperty("constructorCooldown", fresh.getBrain()
                    .getMemory(MemoryModuleType.TRANSPORT_ITEMS_COOLDOWN_TICKS).orElseThrow());
                golemReload.addProperty("constructionDrawStart", constructionStart);

                golemReload.addProperty("loadDrawStart", random.draws.size());
                fresh.load(readTag(saved));
                golemReload.addProperty("loadDrawEnd", random.draws.size());

                var loaded = saveEntity(fresh);
                lastLoad = encode(loaded.getCompoundOrEmpty("Brain"));

                golem.discard();
                ordered.remove(golem);
                level.addFreshEntity(fresh);
                ordered.add(fresh);
                golemReload.add("after", observeReload(fresh, loaded));
                return fresh;
            }

            private JsonObject observeReload(CopperGolem golem, CompoundTag saved) {
                var row = new JsonObject();
                row.add("golem", observeGolem(golem));
                row.add("brain", observeBrain(golem));
                row.add("position", coordinates(golem.position()));
                row.add("motion", coordinates(golem.getDeltaMovement()));
                row.add("rotation", vector(golem.getYRot(), golem.getXRot(), golem.getYHeadRot()));
                var persisted = new CompoundTag();
                for (var key : List.of("Brain", "equipment", "drop_chances", "weather_state", "next_weather_age")) {
                    var tag = saved.get(key);
                    if (tag != null) {
                        persisted.put(key, tag);
                    }
                }

                row.addProperty("stateSnbt", persisted.toString());
                return row;
            }

            private void reloadStorage(JsonObject action) {
                storageReload = new JsonObject();
                var pos = corner(action.getAsJsonArray("position"));
                var state = level.getBlockState(pos);
                var chest = (ChestBlockEntity)level.getBlockEntity(pos);
                var savedChest = chest.saveWithFullMetadata(level.registryAccess());
                storageReload.addProperty("chestBefore", containerId(chest));
                storageReload.addProperty("chestNbt", savedChest.toString());
                level.removeBlockEntity(pos);
                var loadedChest = BlockEntity.loadStatic(pos, state, savedChest, level.registryAccess());
                level.setBlockEntity(loadedChest);
                storageReload.addProperty("chestAfter", containerId(loadedChest));
                var resavedChest = loadedChest.saveWithFullMetadata(level.registryAccess());
                storageReload.addProperty("chestNbtMatches", savedChest.equals(resavedChest));

                var item = (ItemEntity)level.getEntity(action.get("item").getAsInt());
                var savedItem = saveEntity(item);
                storageReload.add("itemBefore", observeItem(item));

                var fresh = EntityTypes.ITEM.create(level, EntitySpawnReason.LOAD);
                fresh.setId(item.getId());
                fresh.load(readTag(savedItem));

                var random = itemRandoms.remove(item);
                set(fresh, "random", random);

                item.discard();
                ordered.remove(item);
                level.addFreshEntity(fresh);
                ordered.add(fresh);
                itemRandoms.put(fresh, random);

                storageReload.add("itemAfter", observeItem(fresh));
                storageReload.addProperty("itemNbtMatches", savedItem.equals(saveEntity(fresh)));
            }

            private CompoundTag saveEntity(Entity entity) {
                var output = TagValueOutput.createWithContext(net.minecraft.util.ProblemReporter.DISCARDING,
                    level.registryAccess());
                entity.saveWithoutId(output);
                return output.buildResult();
            }

            private ValueInput readTag(CompoundTag tag) {
                return TagValueInput.create(net.minecraft.util.ProblemReporter.DISCARDING, level.registryAccess(), tag);
            }

            private void findItems(String phase) {
                var births = new ArrayList<ItemEntity>();
                for (var entity : level.getAllEntities()) {
                    if (entity instanceof ItemEntity item && !itemRandoms.containsKey(item)) {
                        births.add(item);
                    }
                }

                births.sort(java.util.Comparator.comparingInt(Entity::getId));
                for (var item : births) {
                    var random = new TickRandom(input.get("itemSeed").getAsLong() + item.getId());
                    set(item, "random", random);
                    ordered.add(item);
                    itemRandoms.put(item, random);
                    var row = observeItem(item);
                    row.addProperty("phase", phase);
                    itemBirths.add(row);
                }
            }

            void tick(TickRandom random) {
                levelDrawOffsets.addProperty("actions", random.draws.size());
                pendingBlockEvents.add("beforeScheduledBlocks", observePendingBlockEvents());
                level.getBlockTicks().tick(level.getGameTime(), 65536, (pos, block) -> {
                    var row = new JsonObject();
                    row.add("position", point(pos));
                    row.addProperty("block", BuiltInRegistries.BLOCK.getKey(block).toString());
                    scheduledBlocks.add(row);
                    try {
                        tickBlock.invoke(level, pos, block);
                    } catch (ReflectiveOperationException error) {
                        throw new IllegalStateException("Cannot run scheduled block tick at " + pos, error);
                    }

                    findItems("scheduledBlock");
                });

                levelDrawOffsets.addProperty("scheduledBlocks", random.draws.size());
                pendingBlockEvents.add("beforeBlockEvents", observePendingBlockEvents());
                tickBlockWorld(level, ordered, () -> {
                    levelDrawOffsets.addProperty("blockEvents", random.draws.size());
                    findItems("blockEvent");
                }, entity -> {
                    level.tickNonPassenger(entity);
                    findItems("entity");
                }, () -> levelDrawOffsets.addProperty("entities", random.draws.size()));
                findItems("blockEntity");
                pendingBlockEvents.add("end", observePendingBlockEvents());
            }

            void observeTick(JsonObject row, CopperGolem golem, List<ServerPlayer> players, TickListener listener) {
                row.add("golem", observeGolem(golem));
                row.add("brain", observeBrain(golem));
                if (statuePosition != null) {
                    var statue = new JsonObject();
                    statue.add("position", point(statuePosition));
                    statue.addProperty("state", level.getBlockState(statuePosition).toString());
                    if (level.getBlockEntity(statuePosition) instanceof CopperGolemStatueBlockEntity entity) {
                        var name = entity.components().get(DataComponents.CUSTOM_NAME);
                        statue.addProperty("customName", name == null ? null : name.getString());
                    }

                    row.add("statue", statue);
                }

                row.addProperty("gameTime", level.getGameTime());
                row.add("containers", observeContainers(false));
                row.add("scheduledBlocks", scheduledBlocks);
                row.add("pendingBlockEvents", pendingBlockEvents);
                row.add("gameEvents", gameEvents);
                row.add("golemPackets", packets);
                row.add("broadcastOrder", listener.order);
                row.add("interactions", interactions);
                if (golemReload != null) {
                    row.add("golemReload", golemReload);
                }

                if (storageReload != null) {
                    row.add("storageReload", storageReload);
                }

                row.add("levelDrawOffsets", levelDrawOffsets);
                row.add("itemBirths", itemBirths);
                var items = new JsonArray();
                for (var item : itemRandoms.keySet()) {
                    items.add(observeItem(item));
                }

                row.add("items", items);
                var playerRows = new JsonArray();
                for (var player : players) {
                    playerRows.add(observePlayer(player));
                }

                row.add("players", playerRows);
            }

            private JsonObject observeGolem(CopperGolem golem) {
                var row = new JsonObject();
                row.addProperty("id", golem.getId());
                row.addProperty("tickCount", golem.tickCount);
                row.addProperty("removed", golem.isRemoved());
                if (golem.hasCustomName()) {
                    row.addProperty("customName", golem.getCustomName().getString());
                }

                row.addProperty("pose", golem.getPose().name());
                row.addProperty("state", golem.getState().getSerializedName());
                row.addProperty("weatherState", golem.getWeatherState().getSerializedName());
                row.addProperty("nextWeatheringTick", (Number)get(golem, "nextWeatheringTick"));
                row.add("mainHand", observeStack(golem.getMainHandItem()));
                row.add("antenna", observeStack(golem.getItemBySlot(EquipmentSlot.SADDLE)));
                row.addProperty("mainHandDropChance", golem.getDropChances().byEquipment(EquipmentSlot.MAINHAND));
                row.add("openedChest", point((BlockPos)get(golem, "openedChestPos")));
                var panic = behavior(golem.getBrain(), AnimalPanic.class);
                if (panic.getStatus() == Behavior.Status.RUNNING) {
                    row.addProperty("panicEndTime", (Number)get(panic, "endTimestamp"));
                }

                row.add("idleGate", observeIdleGate(golem.getBrain()));

                var transport = behavior(golem.getBrain(), TransportItemsBetweenContainers.class);
                var state = new JsonObject();
                state.addProperty("status", transport.getStatus().name());
                state.addProperty("mode", enumName(get(transport, "state")));
                state.addProperty("interaction", enumName(get(transport, "interactionState")));
                state.addProperty("frame", (Number)get(transport, "ticksSinceReachingTarget"));
                var target = (TransportItemsBetweenContainers.TransportItemTarget)get(transport, "target");
                if (target != null) {
                    state.add("target", point(target.pos()));
                    state.addProperty("targetState", target.state().toString());
                    state.addProperty("targetContainer", containerId(target.blockEntity()));
                }

                row.add("transport", state);
                return row;
            }

            private static JsonArray observeIdleGate(Brain<?> brain) {
                var gate = behavior(brain, GateBehavior.class);
                var children = new JsonArray();
                for (var child : (ShufflingList<?>)get(gate, "behaviors")) {
                    var control = (BehaviorControl<?>)child;
                    var row = new JsonObject();
                    if (control instanceof DoNothing) {
                        row.addProperty("behavior", "DoNothing");
                        if (control.getStatus() == Behavior.Status.RUNNING) {
                            row.addProperty("endTime", (Number)get(control, "endTimestamp"));
                        }
                    } else {
                        row.addProperty("behavior", "RandomStroll");
                    }

                    row.addProperty("status", control.getStatus().name());
                    children.add(row);
                }

                return children;
            }

            private static String enumName(Object value) {
                return value instanceof Enum<?> entry ? entry.name() : null;
            }

            @SuppressWarnings("unchecked")
            private static Map<Integer, Map<net.minecraft.world.entity.schedule.Activity, Set<?>>> priorities(
                Brain<?> brain) {
                return (Map<Integer, Map<net.minecraft.world.entity.schedule.Activity, Set<?>>>)
                    get(brain, "availableBehaviorsByPriority");
            }

            private static <T> T behavior(Brain<?> brain, Class<T> type) {
                for (var priority : priorities(brain).values()) {
                    for (var behaviors : priority.values()) {
                        for (var behavior : behaviors) {
                            if (type.isInstance(behavior)) {
                                return type.cast(behavior);
                            }
                        }
                    }
                }

                throw new IllegalArgumentException("Missing copper golem behavior " + type.getSimpleName());
            }

            private static JsonObject observeActivityOrder(Brain<?> brain) {
                var row = new JsonObject();
                for (var priority : priorities(brain).entrySet()) {
                    var activities = new JsonArray();
                    for (var activity : priority.getValue().keySet()) {
                        activities.add(activity.getName());
                    }

                    row.add(priority.getKey().toString(), activities);
                }

                return row;
            }

            private static JsonObject observeBrain(CopperGolem golem) {
                var brain = golem.getBrain();
                var row = BrainMobTicks.observeBrain(brain, MEMORIES);
                var memories = row.getAsJsonObject("memories");
                AllayCapture.memory(memories, brain, MemoryModuleType.LOOK_TARGET, AllayCapture::tracker);
                AllayCapture.memory(memories, brain, MemoryModuleType.WALK_TARGET, walk -> {
                    var value = AllayCapture.tracker(walk.getTarget());
                    value.addProperty("speed", walk.getSpeedModifier());
                    value.addProperty("closeEnough", walk.getCloseEnoughDist());
                    return value;
                });

                AllayCapture.memory(memories, brain, MemoryModuleType.PATH, path -> {
                    var value = new JsonObject();
                    var nodes = new JsonArray();
                    for (int index = 0; index < path.getNodeCount(); index++) {
                        nodes.add(point(path.getNodePos(index)));
                    }

                    value.add("nodes", nodes);
                    value.addProperty("next", path.getNextNodeIndex());
                    value.addProperty("reached", path.canReach());
                    value.add("target", point(path.getTarget()));
                    return value;
                });

                AllayCapture.memory(memories, brain, MemoryModuleType.NEAREST_VISIBLE_LIVING_ENTITIES, visible -> {
                    var ids = new JsonArray();
                    visible.nearbyEntities().forEach(entity -> ids.add(entity.getId()));
                    return ids;
                });

                AllayCapture.memory(memories, brain, MemoryModuleType.DOORS_TO_CLOSE, CopperGolemCapture::positions);
                AllayCapture.memory(memories, brain, MemoryModuleType.VISITED_BLOCK_POSITIONS,
                    CopperGolemCapture::positions);
                AllayCapture.memory(memories, brain, MemoryModuleType.UNREACHABLE_TRANSPORT_BLOCK_POSITIONS,
                    CopperGolemCapture::positions);
                var activities = new JsonArray();
                brain.getActiveActivities().stream().map(net.minecraft.world.entity.schedule.Activity::getName)
                    .sorted().forEach(activities::add);
                row.add("activities", activities);

                var sensors = new JsonObject();
                var sensorMap = (Map<?, ?>)get(brain, "sensors");
                for (var entry : sensorMap.entrySet()) {
                    var type = (net.minecraft.world.entity.ai.sensing.SensorType<?>)entry.getKey();
                    sensors.addProperty(BuiltInRegistries.SENSOR_TYPE.getKey(type).toString(),
                        (Number)get(entry.getValue(), "timeToTick"));
                }

                row.add("sensors", sensors);
                return row;
            }

            private static JsonArray positions(Set<GlobalPos> positions) {
                var rows = new JsonArray();
                // A hash set can iterate differently across JVMs. Only the observation needs a stable order.
                var order = java.util.Comparator.comparing((GlobalPos pos) -> pos.dimension().identifier().toString())
                    .thenComparing(GlobalPos::pos);
                for (var position : positions.stream().sorted(order).toList()) {
                    var row = new JsonObject();
                    row.addProperty("dimension", position.dimension().identifier().toString());
                    row.add("position", point(position.pos()));
                    rows.add(row);
                }

                return rows;
            }

            private int containerId(BlockEntity entity) {
                return containerIds.computeIfAbsent(entity, ignored -> containerIds.size() + 1);
            }

            private JsonArray observeContainers(boolean initial) {
                var rows = new JsonArray();

                for (var entry : containerSlots.entrySet()) {
                    var pos = entry.getKey();
                    var state = level.getBlockState(pos);

                    var row = new JsonObject();
                    row.add("position", point(pos));
                    row.addProperty("state", state.toString());

                    var slots = new JsonArray();
                    if (level.getBlockEntity(pos) instanceof ChestBlockEntity chest) {
                        row.addProperty("id", containerId(chest));
                        row.addProperty("openers", ChestBlockEntity.getOpenCount(level, pos));
                        row.addProperty("lidOpen", (Boolean)get(get(chest, "chestLidController"), "shouldBeOpen"));
                        row.addProperty("locked", chest.isLocked());

                        var raw = (List<?>)get(chest, "items");
                        for (var stack : raw) {
                            slots.add(observeStack((ItemStack)stack));
                        }
                    }

                    if (state.is(Blocks.TRAPPED_CHEST)) {
                        row.addProperty("signal", state.getSignal(level, pos, Direction.NORTH));
                        row.addProperty("directSignalUp", state.getDirectSignal(level, pos, Direction.UP));
                    }

                    if (initial) {
                        row.add("slots", slots);
                    } else if (!slots.equals(entry.getValue())) {
                        var changed = new JsonObject();
                        for (int slot = 0; slot < Math.max(slots.size(), entry.getValue().size()); slot++) {
                            var before = slot < entry.getValue().size()
                                ? entry.getValue().get(slot)
                                : JsonNull.INSTANCE;
                            var after = slot < slots.size() ? slots.get(slot) : JsonNull.INSTANCE;
                            if (!before.equals(after)) {
                                changed.add(Integer.toString(slot), after);
                            }
                        }

                        row.add("changedSlots", changed);
                    }

                    entry.setValue(slots);
                    rows.add(row);
                }

                return rows;
            }

            private JsonObject observeItem(ItemEntity item) {
                var row = new JsonObject();
                row.addProperty("id", item.getId());
                row.add("stack", observeStack(item.getItem()));
                row.add("position", coordinates(item.position()));
                row.add("motion", coordinates(item.getDeltaMovement()));
                row.addProperty("age", item.getAge());
                row.addProperty("pickupDelay", (Number)get(item, "pickupDelay"));
                row.addProperty("removed", item.isRemoved());
                var random = itemRandoms.get(item);
                row.add("randomDraws", random.draws.deepCopy());
                row.addProperty("nextRandom", random.peek());
                return row;
            }

            private JsonObject observePlayer(ServerPlayer player) {
                var row = new JsonObject();
                row.addProperty("id", player.getId());
                row.addProperty("mode", player.gameMode.getGameModeForPlayer().getName());

                row.add("position", coordinates(player.position()));
                row.add("rotation", vector(player.getYRot(), player.getXRot(), player.getYHeadRot()));

                row.add("mainHand", observeStack(player.getMainHandItem()));
                row.add("offHand", observeStack(player.getOffhandItem()));
                row.addProperty("menu", player.containerMenu.getClass().getSimpleName());

                var inventory = new JsonObject();
                for (int slot = 0; slot < player.getInventory().getContainerSize(); slot++) {
                    var stack = player.getInventory().getItem(slot);
                    if (!stack.isEmpty()) {
                        inventory.add(Integer.toString(slot), observeStack(stack));
                    }
                }

                row.add("inventory", inventory);
                return row;
            }

            private ItemStack readStack(JsonElement stack) {
                return stack.isJsonNull() ? ItemStack.EMPTY : ItemStack.CODEC.parse(itemOps, stack).getOrThrow();
            }

            private JsonElement observeStack(ItemStack stack) {
                return stack.isEmpty() ? JsonNull.INSTANCE : ItemStack.CODEC.encodeStart(itemOps, stack).getOrThrow();
            }

            private static JsonArray coordinates(Vec3 point) {
                return vector(point.x, point.y, point.z);
            }

            private static JsonElement point(BlockPos pos) {
                return pos == null ? JsonNull.INSTANCE : vector(pos.getX(), pos.getY(), pos.getZ());
            }

            private JsonArray observePendingBlockEvents() {
                var rows = new JsonArray();
                for (var value : (Set<?>)get(level, "blockEvents")) {
                    var event = (BlockEventData)value;
                    rows.add(blockEvent(event.pos(), event.block(), event.paramA(), event.paramB()));
                }

                return rows;
            }

            private static JsonObject blockEvent(BlockPos pos, Block block, int event, int data) {
                var row = new JsonObject();
                row.addProperty("kind", "blockEvent");
                row.addProperty("block", BuiltInRegistries.BLOCK.getKey(block).toString());
                row.add("position", point(pos));
                row.addProperty("event", event);
                row.addProperty("data", data);
                return row;
            }

            net.minecraft.server.network.ServerGamePacketListenerImpl listen(
                net.minecraft.network.Connection connection, ServerPlayer player,
                com.mojang.authlib.GameProfile profile, TickListener delegate) {
                listener = delegate;
                return new net.minecraft.server.network.ServerGamePacketListenerImpl(server, connection, player,
                    net.minecraft.server.network.CommonListenerCookie.createInitial(profile, false)) {
                    @Override
                    public void send(net.minecraft.network.protocol.Packet<?> packet) {
                        if (packets == null) {
                            return;
                        }

                        delegate.send(packet);
                        observePacket(packet);
                    }
                };
            }

            private void observePacket(net.minecraft.network.protocol.Packet<?> packet) {
                switch (packet) {
                    case net.minecraft.network.protocol.game.ClientboundSoundPacket sound -> {
                        var row = listener.sounds.get(listener.sounds.size() - 1).getAsJsonObject();
                        row.add("position", vector(sound.getX(), sound.getY(), sound.getZ()));
                        row.addProperty("source", sound.getSource().getName());
                    }

                    case net.minecraft.network.protocol.game.ClientboundSoundEntityPacket sound -> {
                        var row = listener.sounds.get(listener.sounds.size() - 1).getAsJsonObject();
                        row.addProperty("entity", sound.getId());
                        row.addProperty("source", sound.getSource().getName());
                    }

                    case net.minecraft.network.protocol.game.ClientboundBlockEventPacket event ->
                        addPacket(blockEvent(event.getPos(), event.getBlock(), event.getB0(), event.getB1()));
                    case net.minecraft.network.protocol.game.ClientboundLevelEventPacket event -> {
                        var row = new JsonObject();
                        row.addProperty("kind", "levelEvent");
                        row.addProperty("event", event.getType());
                        row.addProperty("data", event.getData());
                        row.add("position", point(event.getPos()));
                        addPacket(row);
                    }

                    default -> {
                        // The common listener records sounds and entity events.
                    }
                }
            }

            private void addPacket(JsonObject row) {
                listener.order.add(row.get("kind").getAsString() + ":" + packets.size());
                packets.add(row);
            }

            @Override
            public PositionSource getListenerSource() {
                return new BlockPositionSource(EVENT_RECEIVER);
            }

            @Override
            public int getListenerRadius() {
                return 32;
            }

            @Override
            public boolean handleGameEvent(ServerLevel level, Holder<GameEvent> event, GameEvent.Context context,
                Vec3 position) {
                if (gameEvents != null) {
                    var row = new JsonObject();
                    row.addProperty("event", event.unwrapKey().orElseThrow().identifier().toString());
                    row.add("position", coordinates(position));
                    var source = context.sourceEntity();
                    row.addProperty("actor", source == null ? null : source.getId());
                    listener.order.add("gameEvent:" + gameEvents.size());
                    gameEvents.add(row);
                }

                return false;
            }
        }

        // An axolotl's own state, its move input, its swing and effects, every active activity, what each actor and
        // player has that the axolotl or its attackers change, and the sounds and entity events the first player was
        // sent, in one order.
        private static JsonObject observeAxolotl(net.minecraft.world.entity.animal.axolotl.Axolotl axolotl,
            java.util.List<Mob> actors, java.util.List<ServerPlayer> players, TickListener listener) {
            var row = new JsonObject();
            row.addProperty("playingDead", axolotl.isPlayingDead());
            row.addProperty("air", axolotl.getAirSupply());
            row.addProperty("inWater", axolotl.isInWater());

            row.addProperty("variant", axolotl.getVariant().getId());
            row.addProperty("age", axolotl.getAge());
            row.addProperty("inLove", (Number)get(axolotl, "inLove"));
            row.addProperty("deathTime", axolotl.deathTime);
            row.addProperty("removed", axolotl.isRemoved());

            row.add("input", vector(axolotl.xxa, axolotl.yya, axolotl.zza));
            row.addProperty("speed", axolotl.getSpeed());
            row.addProperty("damageCooldown", axolotl.damageCooldownTime);

            var swing = get(axolotl, "swingState");
            var swinging = get(swing, "currentSwing") != null;
            row.add("swingTicks", swinging
                ? new com.google.gson.JsonPrimitive((Number)get(swing, "ticks")) : JsonNull.INSTANCE);

            var activities = new ArrayList<String>();
            for (var activity : (java.util.Set<?>)get(axolotl.getBrain(), "activeActivities")) {
                activities.add(((net.minecraft.world.entity.schedule.Activity)activity).getName());
            }

            // The set has no order of its own.
            java.util.Collections.sort(activities);
            var activityRows = new JsonArray();
            activities.forEach(activityRows::add);
            row.add("activities", activityRows);
            row.add("effects", observeEffects(axolotl));

            var actorRows = new JsonArray();
            for (var actor : actors) {
                var actorRow = new JsonObject();
                actorRow.addProperty("id", actor.getId());
                actorRow.addProperty("alive", actor.isAlive());
                actorRow.addProperty("health", actor.getHealth());
                actorRow.addProperty("inWater", actor.isInWater());

                actorRow.addProperty("yaw", actor.getYRot());
                var motion = actor.getDeltaMovement();
                actorRow.add("motion", vector(motion.x, motion.y, motion.z));

                var target = actor.getTarget();
                actorRow.add("target", target == null
                    ? JsonNull.INSTANCE : new com.google.gson.JsonPrimitive(target.getId()));
                actorRows.add(actorRow);
            }

            row.add("actors", actorRows);

            var playerRows = new JsonArray();
            for (var player : players) {
                var playerRow = new JsonObject();
                playerRow.addProperty("id", player.getId());
                playerRow.add("position", vector(player.getX(), player.getY(), player.getZ()));
                playerRow.addProperty("health", player.getHealth());
                playerRow.add("effects", observeEffects(player));
                playerRows.add(playerRow);
            }

            row.add("players", playerRows);
            row.add("broadcastOrder", listener.order);
            return row;
        }

        // A nautilus's rows, and a zombie nautilus's, add its attack target and its two attack cooldowns. As for an
        // axolotl, the nearest visible mobs are left out: asking for them would change what the brain sees later.
        private static final java.util.List<MemoryModuleType<?>> NAUTILUS_OBSERVED = java.util.stream.Stream.concat(
            OBSERVED.stream(),
            java.util.stream.Stream.of(
                MemoryModuleType.ATTACK_TARGET, MemoryModuleType.ATTACK_TARGET_COOLDOWN,
                MemoryModuleType.CHARGE_COOLDOWN_TICKS)).toList();

        // The observed memories and angry_at, whose value is the attacker's UUID as text.
        private static JsonObject observeNautilusBrain(
            net.minecraft.world.entity.animal.nautilus.AbstractNautilus nautilus) {
            var brain = nautilus.getBrain();
            var row = BrainMobTicks.observeBrain(brain, NAUTILUS_OBSERVED);
            var angryAt = brain.getMemory(MemoryModuleType.ANGRY_AT);
            com.google.gson.JsonElement memory = new com.google.gson.JsonPrimitive("absent");
            if (angryAt.isPresent()) {
                var held = new JsonObject();
                held.addProperty("value", angryAt.get().toString());
                held.addProperty("ttl", brain.getTimeUntilExpiry(MemoryModuleType.ANGRY_AT));
                memory = held;
            }

            row.getAsJsonObject("memories").add("minecraft:angry_at", memory);
            return row;
        }

        // A nautilus scenario's actions that carry values, for either species. An actor and a player are named by
        // index. False for any other kind, and for any other observed mob:
        //   attack_cooldown  ticks to hold in attack_target_cooldown
        //   mob_health       health
        //   mob_hurt         amount, by an actor or a player, or by no entity (generic damage) when neither is named
        //   mob_place        position
        //   actor_place      actor, position
        //   player_hold      item in the player's main hand, and count (1 by default)
        //   player_interact  the player uses its main hand on the mob
        //   player_fluids    the player looks for the fluid it stands in, as its tick would: no player here is
        //                    ticked, so until then none is in water
        private static boolean actOnNautilus(ServerLevel level, Mob mob, java.util.List<Mob> actors,
            java.util.List<ServerPlayer> players, JsonObject action) {
            if (!(mob instanceof net.minecraft.world.entity.animal.nautilus.AbstractNautilus nautilus)) {
                return false;
            }

            var actor = action.has("actor") ? actors.get(action.get("actor").getAsInt()) : null;
            var player = players.get(action.has("player") ? action.get("player").getAsInt() : 0);
            switch (action.get("kind").getAsString()) {
                case "attack_cooldown" -> nautilus.getBrain().setMemory(MemoryModuleType.ATTACK_TARGET_COOLDOWN,
                    action.get("ticks").getAsInt());
                case "mob_health" -> mob.setHealth(action.get("health").getAsFloat());
                case "mob_hurt" -> {
                    var source = mob.damageSources().generic();
                    if (actor != null) {
                        source = mob.damageSources().mobAttack(actor);
                    } else if (action.has("player")) {
                        source = mob.damageSources().playerAttack(player);
                    }

                    mob.hurtServer(level, source, action.get("amount").getAsFloat());
                }

                case "mob_place", "actor_place" -> {
                    var at = action.getAsJsonArray("position");
                    var moved = actor == null ? mob : actor;
                    moved.setPos(at.get(0).getAsDouble(), at.get(1).getAsDouble(), at.get(2).getAsDouble());
                }

                case "player_hold" -> {
                    var item = BuiltInRegistries.ITEM.getValue(Identifier.parse(action.get("item").getAsString()));
                    var count = action.has("count") ? action.get("count").getAsInt() : 1;
                    player.setItemSlot(EquipmentSlot.MAINHAND, new ItemStack(item, count));
                }
                case "player_interact" -> mob.interact(player, net.minecraft.world.InteractionHand.MAIN_HAND,
                    new net.minecraft.world.phys.Vec3(mob.getX(), mob.getY(), mob.getZ()));

                case "player_fluids" -> {
                    try {
                        var update = Entity.class.getDeclaredMethod("updateFluidInteraction");
                        update.setAccessible(true);
                        update.invoke(player);
                    } catch (ReflectiveOperationException error) {
                        throw new RuntimeException(error);
                    }
                }

                default -> {
                    return false;
                }
            }

            return true;
        }

        // A nautilus's own state, its owner and home, its move input, every active activity, what each actor and player
        // has that a charge changes, and the sounds and entity events the first player was sent, in one order.
        private static JsonObject observeNautilus(
            net.minecraft.world.entity.animal.nautilus.AbstractNautilus nautilus, java.util.List<Mob> actors,
            java.util.List<ServerPlayer> players, TickListener listener) {
            var row = new JsonObject();
            row.addProperty("tame", nautilus.isTame());
            var owner = nautilus.getOwnerReference();
            row.add("owner", owner == null
                ? JsonNull.INSTANCE : new com.google.gson.JsonPrimitive(owner.getUUID().toString()));

            var home = nautilus.getHomePosition();
            row.add("home", nautilus.hasHome() ? vector(home.getX(), home.getY(), home.getZ()) : JsonNull.INSTANCE);
            row.addProperty("homeRadius", nautilus.getHomeRadius());

            row.addProperty("saddled", nautilus.isSaddled());
            row.addProperty("persistent", nautilus.isPersistenceRequired());
            row.addProperty("dashing", nautilus.isDashing());
            row.addProperty("dashCooldown", nautilus.getJumpCooldown());

            row.addProperty("air", nautilus.getAirSupply());
            row.addProperty("inWater", nautilus.isInWater());
            row.addProperty("age", nautilus.getAge());
            row.addProperty("inLove", (Number)get(nautilus, "inLove"));
            row.addProperty("removed", nautilus.isRemoved());

            row.add("input", vector(nautilus.xxa, nautilus.yya, nautilus.zza));
            row.addProperty("speed", nautilus.getSpeed());
            row.addProperty("damageCooldown", nautilus.damageCooldownTime);

            var activities = new ArrayList<String>();
            for (var activity : (java.util.Set<?>)get(nautilus.getBrain(), "activeActivities")) {
                activities.add(((net.minecraft.world.entity.schedule.Activity)activity).getName());
            }

            // The set has no order of its own.
            java.util.Collections.sort(activities);
            var activityRows = new JsonArray();
            activities.forEach(activityRows::add);
            row.add("activities", activityRows);
            row.add("effects", observeEffects(nautilus));

            var actorRows = new JsonArray();
            for (var actor : actors) {
                var actorRow = new JsonObject();
                actorRow.addProperty("id", actor.getId());
                actorRow.addProperty("alive", actor.isAlive());
                actorRow.addProperty("health", actor.getHealth());
                actorRow.addProperty("inWater", actor.isInWater());
                var motion = actor.getDeltaMovement();
                actorRow.add("motion", vector(motion.x, motion.y, motion.z));
                if (actor instanceof net.minecraft.world.entity.TamableAnimal tamable) {
                    var actorOwner = tamable.getOwnerReference();
                    actorRow.add("owner", actorOwner == null
                        ? JsonNull.INSTANCE : new com.google.gson.JsonPrimitive(actorOwner.getUUID().toString()));
                }

                actorRows.add(actorRow);
            }

            row.add("actors", actorRows);

            var playerRows = new JsonArray();

            for (var player : players) {
                var playerRow = new JsonObject();
                playerRow.addProperty("id", player.getId());
                playerRow.addProperty("uuid", player.getUUID().toString());

                playerRow.add("position", vector(player.getX(), player.getY(), player.getZ()));
                var motion = player.getDeltaMovement();
                playerRow.add("motion", vector(motion.x, motion.y, motion.z));

                playerRow.addProperty("health", player.getHealth());
                playerRow.addProperty("inWater", player.isInWater());

                playerRow.addProperty("held", BuiltInRegistries.ITEM.getKey(player.getMainHandItem().getItem())
                    .toString());
                playerRow.addProperty("heldCount", player.getMainHandItem().getCount());
                playerRow.add("effects", observeEffects(player));
                playerRows.add(playerRow);
            }

            row.add("players", playerRows);
            row.add("broadcastOrder", listener.order);
            return row;
        }

        // A mob's effects as [id, duration, amplifier], by id.
        private static JsonArray observeEffects(LivingEntity entity) {
            var effects = new java.util.TreeMap<String, JsonArray>();
            for (var instance : entity.getActiveEffects()) {
                var id = instance.getEffect().unwrapKey().orElseThrow().identifier().toString();
                var effect = new JsonArray();
                effect.add(id);
                effect.add(instance.getDuration());
                effect.add(instance.getAmplifier());
                effects.put(id, effect);
            }

            var rows = new JsonArray();
            effects.values().forEach(rows::add);
            return rows;
        }

        /*
         * Fails the capture, before anything is written, unless the level's entity query finds the player and every
         * mob around the arena. The mobs' nearest-living scans use that query: one earlier run recorded empty scans
         * from the first tick, which a fixture must never keep.
         */
        private static void requireVisible(ServerLevel level, ServerPlayer player, java.util.List<Mob> mobs,
            String when) {
            var area = new net.minecraft.world.phys.AABB(-32, 40, -32, 32, 90, 32);
            var found = level.getEntitiesOfClass(net.minecraft.world.entity.LivingEntity.class, area, entity -> true);

            var expected = new ArrayList<net.minecraft.world.entity.LivingEntity>(mobs);
            expected.add(player);

            for (var entity : expected) {
                // A mob the scenario killed and removed is rightly gone from the query.
                if (entity.isRemoved()) {
                    continue;
                }

                if (!found.contains(entity)) {
                    throw new IllegalStateException("The level's entity query doesn't find " + entity
                        + " " + when + "; it found " + found);
                }
            }
        }

        // The armadillo's state, the ticks it has been in it, its breeding state and its scute time.
        private static JsonObject observeArmadillo(Mob mob) {
            var armadillo = (net.minecraft.world.entity.animal.armadillo.Armadillo)mob;
            var row = new JsonObject();
            row.addProperty("state", armadillo.getState().getSerializedName());
            row.addProperty("stateTicks", (Number)get(armadillo, "inStateTicks"));
            row.addProperty("age", armadillo.getAge());
            row.addProperty("inLove", (Number)get(armadillo, "inLove"));
            row.addProperty("scuteTime", (Number)get(armadillo, "scuteTime"));
            return row;
        }

        // Actor state in tick order. The detailed goat capture also needs the ram victim's state and newborn brain.
        private static JsonArray observeActors(java.util.List<Mob> actors, java.util.List<TickRandom> randoms,
            boolean goatDetails) {
            var rows = new JsonArray();
            for (int index = 0; index < actors.size(); index++) {
                var actor = actors.get(index);
                var row = new JsonObject();
                row.addProperty("id", actor.getId());
                row.addProperty("removed", actor.isRemoved());
                row.add("position", vector(actor.getX(), actor.getY(), actor.getZ()));
                // Only an ageable actor has an age.
                if (actor instanceof net.minecraft.world.entity.AgeableMob ageable) {
                    row.addProperty("age", ageable.getAge());
                }

                row.addProperty("pose", actor.getPose().name());
                if (actor instanceof net.minecraft.world.entity.animal.camel.Camel) {
                    row.addProperty("lastPoseTick", actor.getEntityData().get(
                        net.minecraft.world.entity.animal.camel.Camel.LAST_POSE_CHANGE_TICK));
                }

                row.addProperty("nextRandom", randoms.get(index).peek());
                if (goatDetails) {
                    row.addProperty("health", actor.getHealth());
                    var motion = actor.getDeltaMovement();
                    row.add("motion", vector(motion.x, motion.y, motion.z));
                    if (actor instanceof Goat goat) {
                        row.add("goat", observeGoat(goat, true));
                        row.add("brain", BrainMobTicks.observeBrain(goat.getBrain(), GOAT_OBSERVED));
                    }
                }

                rows.add(row);
            }

            return rows;
        }

        /**
         * The level's sound seed random: records each draw as TickRandom does, and which of them seeded a step sound
         * (drawn within a playStepSound call, or the muffled and combined step sounds), heard or not, by index.
         */
        private static final class SoundSeedRandom extends LegacyRandomSource {
            JsonArray draws = new JsonArray();
            JsonArray stepDraws = new JsonArray();
            boolean farmTrace;

            SoundSeedRandom(long seed) {
                super(seed);
            }

            @Override
            public int next(int bits) {
                int value = super.next(bits);
                if (inStepSound()) {
                    stepDraws.add(draws.size());
                }

                var draw = new JsonArray();
                draw.add(bits);
                draw.add(value);
                draws.add(draw);
                if (farmTrace) {
                    VillagerPoiCapture.ACTIVE.get().farm.draw("sound", draw);
                }
                return value;
            }

            private static boolean inStepSound() {
                return StackWalker.getInstance().walk(frames -> frames.anyMatch(frame ->
                    frame.getMethodName().equals("playStepSound")
                        || frame.getMethodName().equals("playMuffledStepSound")
                        || frame.getMethodName().equals("playCombinationStepSounds")));
            }

            int peek() {
                long state = ((AtomicLong)get(this, "seed")).get();
                return new java.util.Random(state ^ 0x5DEECE66DL).nextInt();
            }
        }

        private static Object staticField(Class<?> type, String name) {
            try {
                var field = type.getDeclaredField(name);
                field.setAccessible(true);
                return field.get(null);
            } catch (ReflectiveOperationException error) {
                throw new RuntimeException(error);
            }
        }
    }

    /** Runs native entity ticks for the actors and projectiles in a scripted Breeze arena. */
    private static final class BreezeCapture implements GameEventListener {
        private static final ThreadLocal<BreezeCapture> ACTIVE = new ThreadLocal<>();

        private static final List<MemoryModuleType<?>> MEMORIES = List.of(
            MemoryModuleType.NEAREST_LIVING_ENTITIES, MemoryModuleType.NEAREST_VISIBLE_LIVING_ENTITIES,
            MemoryModuleType.HURT_BY, MemoryModuleType.HURT_BY_ENTITY, MemoryModuleType.NEAREST_PLAYERS,
            MemoryModuleType.NEAREST_VISIBLE_PLAYER, MemoryModuleType.NEAREST_VISIBLE_ATTACKABLE_PLAYER,
            MemoryModuleType.NEAREST_VISIBLE_ATTACKABLE_PLAYERS, MemoryModuleType.NEAREST_ATTACKABLE,
            MemoryModuleType.ATTACK_TARGET, MemoryModuleType.WALK_TARGET, MemoryModuleType.LOOK_TARGET,
            MemoryModuleType.PATH, MemoryModuleType.CANT_REACH_WALK_TARGET_SINCE,
            MemoryModuleType.BREEZE_JUMP_INHALING,
            MemoryModuleType.BREEZE_JUMP_COOLDOWN, MemoryModuleType.BREEZE_SHOOT,
            MemoryModuleType.BREEZE_SHOOT_CHARGING,
            MemoryModuleType.BREEZE_SHOOT_RECOVERING, MemoryModuleType.BREEZE_SHOOT_COOLDOWN,
            MemoryModuleType.BREEZE_LEAVING_WATER
        );

        private final ServerLevel level;
        private final JsonObject input;
        private final TickRandom mobRandom;
        private final TickRandom levelRandom;
        private final WorldMobTicks.SoundSeedRandom soundRandom;
        private final long gateSeed;
        private final List<ServerPlayer> players = new ArrayList<>();
        private final List<Mob> actors = new ArrayList<>();
        private final List<Projectile> projectiles = new ArrayList<>();
        private final Set<Entity> previousEntities = Collections.newSetFromMap(new IdentityHashMap<>());
        private final BlockPositionSource eventPosition;
        private final Map<ChunkPos, Visibility> previousVisibility = new LinkedHashMap<>();

        private final Map<EntityType<?>, Long> nextEntitySeeds = new IdentityHashMap<>();
        private TickRandom breezeConstructionRandom;
        private long gameTimeOffset;
        private Breeze breeze;
        private List<TickRandom> gates;
        private TickListener listener;

        private JsonArray gameEvents;
        private JsonArray packets;
        private JsonArray impacts;
        private JsonArray births;
        private List<JsonObject> soundOrigins;

        private BreezeCapture(ServerLevel level, JsonObject root, JsonObject input) {
            this.level = level;
            this.input = input;
            mobRandom = new TickRandom(input.get("seed").getAsLong());
            breezeConstructionRandom = mobRandom;
            levelRandom = new TickRandom(input.get("levelSeed").getAsLong());
            soundRandom = new WorldMobTicks.SoundSeedRandom(root.get("soundSeed").getAsLong());
            gateSeed = input.get("gateSeed").getAsLong();
            eventPosition = new BlockPositionSource(WorldMobTicks.corner(root.getAsJsonArray("eventPosition")));

            nextEntitySeeds.put(EntityTypes.PLAYER, root.get("playerSeed").getAsLong());
            nextEntitySeeds.put(EntityTypes.IRON_GOLEM, root.get("actorSeed").getAsLong());
            nextEntitySeeds.put(EntityTypes.ARROW, root.get("arrowSeed").getAsLong());
            nextEntitySeeds.put(EntityTypes.BREEZE_WIND_CHARGE, root.get("chargeSeed").getAsLong());
            if (root.has("playerChargeSeed")) {
                nextEntitySeeds.put(EntityTypes.WIND_CHARGE, root.get("playerChargeSeed").getAsLong());
            }
        }

        static void capture(ServerLevel level, JsonObject root, JsonObject input) {
            if (!PiglinCaptureAgent.installed()) {
                throw new IllegalStateException("Run CaptureMobAiTicks.ps1 with -Breeze for Breeze scenarios");
            }

            System.out.println("Capturing Breeze ticks: " + input.get("name").getAsString());
            var capture = new BreezeCapture(level, root, input);

            var originalRandom = get(level, "random");
            var originalSound = get(level, "soundSeedGenerator");
            var difficulty = level.getDifficulty();
            var mobGriefing = level.getGameRules().get(GameRules.MOB_GRIEFING);
            var gameTime = level.getGameTime();
            var counter = (java.util.concurrent.atomic.AtomicInteger)WorldMobTicks.staticField(
                ServerLevel.class, "ENTITY_COUNTER");
            var originalEntityId = counter.get();

            ACTIVE.set(capture);
            try {
                capture.run(root, counter);
            } finally {
                ACTIVE.remove();
                capture.removeEntities();
                capture.restoreArenaVisibility();

                counter.set(originalEntityId);
                setTime(level, gameTime);
                set(level, "random", originalRandom);
                set(level, "soundSeedGenerator", originalSound);

                if (level.getDifficulty() != difficulty) {
                    server.setDifficulty(difficulty, true);
                }

                if (level.getGameRules().get(GameRules.MOB_GRIEFING) != mobGriefing) {
                    level.getGameRules().set(GameRules.MOB_GRIEFING, mobGriefing, server);
                }
            }
        }

        RandomSource entityRandom(EntityType<?> type) {
            if (type == EntityTypes.BREEZE) {
                return breezeConstructionRandom;
            }

            var seed = nextEntitySeeds.get(type);
            if (seed == null) {
                throw new IllegalStateException("Unseeded Breeze scenario entity " + type);
            }

            nextEntitySeeds.put(type, seed + 1);
            return new TickRandom(seed);
        }

        private void run(JsonObject root, java.util.concurrent.atomic.AtomicInteger counter) {
            WorldMobTicks.buildArena(level, false);
            WorldMobTicks.buildBlocks(level, input);
            WorldMobTicks.buildFills(level, input);
            WorldMobTicks.settleLight(level);
            enableArenaTicks();
            level.getAllEntities().forEach(previousEntities::add);
            var start = root.get("startGameTime").getAsLong();
            setTime(level, start);
            counter.set(root.get("entityCounter").getAsInt());
            set(level, "random", levelRandom);
            set(level, "soundSeedGenerator", soundRandom);

            breeze = EntityTypes.BREEZE.create(level, WorldMobTicks.spawnReason(input));
            breeze.setId(root.get("entityId").getAsInt());
            input.add("constructed", snapshot());
            input.add("constructionDraws", mobRandom.draws);
            WorldMobTicks.place(breeze, input.getAsJsonArray("position"));
            if (input.has("airborne")) {
                breeze.setOnGround(!input.get("airborne").getAsBoolean());
            }

            WorldMobTicks.finalizeSpawn(level, breeze, input);
            gates = WorldMobTicks.seedGates(breeze, gateSeed);
            input.add("spawn", snapshot());
            input.add("spawnDraws", levelRandom.draws.deepCopy());

            var playerSpecs = input.getAsJsonArray("players");
            for (int index = 0; index < playerSpecs.size(); index++) {
                addPlayer(playerSpecs.get(index).getAsJsonObject(), index);
            }

            level.addFreshEntity(breeze);
            if (input.has("golem")) {
                var spec = input.getAsJsonObject("golem");
                var golem = EntityTypes.IRON_GOLEM.create(level, WorldMobTicks.spawnReason(spec));
                golem.setId(spec.get("id").getAsInt());
                WorldMobTicks.place(golem, spec.getAsJsonArray("position"));
                WorldMobTicks.finalizeSpawn(level, golem, spec);
                golem.setNoAi(true);
                actors.add(golem);
                level.addFreshEntity(golem);
                input.add("golemSpawn", describeEntity(golem));
                input.add("golemConstructionDraws", ((TickRandom)get(golem, "random")).draws);
                input.add("spawnDraws", levelRandom.draws.deepCopy());
            }

            if (input.has("secondBreeze")) {
                addSecondBreeze(input.getAsJsonObject("secondBreeze"));
                input.add("spawnDraws", levelRandom.draws.deepCopy());
            }

            var expected = new ArrayList<>(actors);
            expected.add(breeze);
            WorldMobTicks.requireVisible(level, players.getFirst(), expected, "before the first Breeze tick");
            var tickList = (EntityTickList)get(level, "entityTickList");
            if (!tickList.contains(breeze)) {
                throw new IllegalStateException("The Breeze did not join the level's entity tick list");
            }

            var anchor = BlockPos.containing(eventPosition.getPosition(level).orElseThrow());
            var registry = level.getChunkAt(anchor).getListenerRegistry(SectionPos.blockToSectionCoord(anchor.getY()));
            registry.register(this);
            try {
                var observations = new JsonArray();
                var actionList = input.getAsJsonArray("actions");
                for (int tick = 1; tick <= input.get("ticks").getAsInt(); tick++) {
                    observations.add(tick(start, tick, actionList));
                }

                input.add("observations", observations);
            } finally {
                registry.unregister(this);
            }
        }

        private void addPlayer(JsonObject spec, int index) {
            var profile = new com.mojang.authlib.GameProfile(new UUID(0, index + 1), "breeze-player-" + index);
            var player = new ServerPlayer(server, level, profile,
                net.minecraft.server.level.ClientInformation.createDefault());
            var connection = new net.minecraft.network.Connection(
                net.minecraft.network.protocol.PacketFlow.SERVERBOUND);
            var playerListener = new TickListener(connection, player, profile);
            if (index == 0) {
                listener = playerListener;
            }

            player.connection = playerListener;
            set(player.connection, "clientLoadedTimeoutTimer", 0);
            player.setId(spec.get("id").getAsInt());
            player.setYRot(0);
            player.setXRot(0);
            player.setYHeadRot(0);
            WorldMobTicks.place(player, spec);
            level.addNewPlayer(player);
            server.getPlayerList().getPlayers().add(player);
            players.add(player);
            if (spec.has("mode")) {
                player.setGameMode(net.minecraft.world.level.GameType.valueOf(spec.get("mode").getAsString()));
            }
        }

        private void addSecondBreeze(JsonObject spec) {
            var random = new TickRandom(spec.get("seed").getAsLong());
            breezeConstructionRandom = random;
            Breeze actor;
            try {
                actor = EntityTypes.BREEZE.create(level, WorldMobTicks.spawnReason(spec));
            } finally {
                breezeConstructionRandom = mobRandom;
            }

            actor.setId(spec.get("id").getAsInt());
            WorldMobTicks.place(actor, spec.getAsJsonArray("position"));
            WorldMobTicks.finalizeSpawn(level, actor, spec);
            actor.setNoAi(true);
            actors.add(actor);
            level.addFreshEntity(actor);
            input.add("secondBreezeSpawn", describeEntity(actor));
        }

        @SuppressWarnings("unchecked")
        private void enableArenaTicks() {
            var manager = (PersistentEntitySectionManager<?>)get(level, "entityManager");
            var visibility = (it.unimi.dsi.fastutil.longs.Long2ObjectMap<Visibility>)get(manager, "chunkVisibility");
            for (var chunk : ARENA_CHUNKS) {
                previousVisibility.put(chunk, visibility.get(chunk.pack()));
                manager.updateChunkStatus(chunk, Visibility.TICKING);
            }
        }

        private void restoreArenaVisibility() {
            var manager = (PersistentEntitySectionManager<?>)get(level, "entityManager");
            previousVisibility.forEach(manager::updateChunkStatus);
        }

        private void removeEntities() {
            for (var player : players) {
                level.removePlayerImmediately(player, Entity.RemovalReason.DISCARDED);
                server.getPlayerList().getPlayers().remove(player);
            }

            if (breeze != null) {
                breeze.discard();
            }

            actors.forEach(Entity::discard);
            projectiles.forEach(Entity::discard);
        }

        private JsonObject tick(long start, int tick, JsonArray actionList) {
            setTime(level, start + tick + gameTimeOffset);
            resetObservations();

            var effects = new JsonArray();
            for (var entry : actionList) {
                var action = entry.getAsJsonObject();
                if (action.get("tick").getAsInt() == tick) {
                    act(action, effects);
                }
            }

            int actionDraws = mobRandom.draws.size();

            var tickOrder = new JsonArray();
            var tickList = (EntityTickList)get(level, "entityTickList");
            trackBirths();
            tickList.forEach(entity -> {
                if (entity.isRemoved() || entity instanceof Player || previousEntities.contains(entity)) {
                    return;
                }

                entity.checkDespawn();
                tickOrder.add(entity.getId());
                level.tickNonPassenger(entity);
                trackBirths();
            });

            var row = observe(breeze, players.getFirst());
            row.addProperty("tick", tick);
            row.addProperty("actionDraws", actionDraws);

            row.add("brain", observeBrain());
            row.add("breeze", observeState());
            row.add("tickOrder", tickOrder);
            row.add("actors", describeActors());
            row.add("projectiles", describeProjectiles());

            row.add("born", births);
            row.add("impacts", impacts);
            row.add("blocks", observeBlocks());
            row.add("actionResults", effects);

            row.add("randomDraws", mobRandom.draws);
            row.addProperty("nextRandom", mobRandom.peek());
            row.add("levelDraws", levelRandom.draws);
            row.addProperty("nextLevel", levelRandom.peek());

            var gateRows = new JsonArray();
            for (var gate : gates) {
                gateRows.add(WorldMobTicks.observeGate(gate));
            }

            row.add("gates", gateRows);
            row.add("soundRandomDraws", soundRandom.draws);
            row.add("sounds", observeSounds());
            row.add("events", listener.events);
            row.add("gameEvents", gameEvents);
            row.add("packets", packets);
            row.add("broadcastOrder", listener.order);
            return row;
        }

        private void resetObservations() {
            mobRandom.draws = new JsonArray();
            levelRandom.draws = new JsonArray();
            soundRandom.draws = new JsonArray();
            soundRandom.stepDraws = new JsonArray();

            listener.sounds = new JsonArray();
            listener.events = new JsonArray();
            listener.order = new JsonArray();

            gameEvents = new JsonArray();
            packets = new JsonArray();
            impacts = new JsonArray();
            births = new JsonArray();
            soundOrigins = new ArrayList<>();

            for (var gate : gates) {
                gate.draws = new JsonArray();
            }

            for (var projectile : projectiles) {
                ((TickRandom)get(projectile, "random")).draws = new JsonArray();
            }

            for (var actor : actors) {
                ((TickRandom)get(actor, "random")).draws = new JsonArray();
            }

            for (var player : players) {
                ((TickRandom)get(player, "random")).draws = new JsonArray();
                player.damageCooldownTime = Math.max(0, player.damageCooldownTime - 1);
            }
        }

        private void act(JsonObject action, JsonArray effects) {
            var kind = action.get("kind").getAsString();

            switch (kind) {
                case "reload" -> effects.add(reload(action));
                case "set_block" -> WorldMobTicks.setBlock(level, action);
                case "fill" -> WorldMobTicks.buildFills(level, action);
                case "difficulty" -> server.setDifficulty(
                    Difficulty.byName(action.get("difficulty").getAsString()), true);

                case "kill_player" -> players.get(action.get("player").getAsInt()).setHealth(0);
                case "hurt" -> effects.add(hurt(action));
                case "arrow" -> launchArrow(action);
                case "wind_charge" -> launchCharge(action);

                case "mob_griefing" -> level.getGameRules().set(GameRules.MOB_GRIEFING,
                    action.get("value").getAsBoolean(), server);

                case "advance_game_time" -> {
                    long elapsed = action.get("ticks").getAsLong();
                    gameTimeOffset += elapsed;
                    setTime(level, level.getGameTime() + elapsed);
                }

                case "levitation" -> breeze.addEffect(new net.minecraft.world.effect.MobEffectInstance(
                    net.minecraft.world.effect.MobEffects.LEVITATION, action.get("duration").getAsInt()));
                case "breeze_gravity" -> breeze.getAttribute(Attributes.GRAVITY)
                    .setBaseValue(action.get("value").getAsDouble());

                default -> {
                    if (!WorldMobTicks.actOnPlayer(players, action)) {
                        throw new IllegalArgumentException("Unknown Breeze action " + kind);
                    }
                }
            }
        }

        private JsonObject hurt(JsonObject action) {
            var player = players.get(action.get("player").getAsInt());
            var damage = action.get("damage").getAsFloat();
            var row = new JsonObject();
            row.addProperty("kind", "hurt");
            row.addProperty("source", player.getId());
            row.addProperty("healthBefore", breeze.getHealth());
            row.addProperty("accepted", breeze.hurtServer(level, breeze.damageSources().playerAttack(player), damage));
            row.addProperty("healthAfter", breeze.getHealth());
            return row;
        }

        private void launchArrow(JsonObject action) {
            var from = point(action.getAsJsonArray("position"));
            var velocity = point(action.getAsJsonArray("motion"));
            var player = players.get(action.get("player").getAsInt());
            var arrow = new Arrow(level, from.x, from.y, from.z, new ItemStack(Items.ARROW), null);
            arrow.setOwner(player);
            Projectile.spawnProjectileUsingShoot(arrow, level, ItemStack.EMPTY,
                velocity.x, velocity.y, velocity.z, (float)velocity.length(), 0);
        }

        private void launchCharge(JsonObject action) {
            var from = point(action.getAsJsonArray("position"));
            var velocity = point(action.getAsJsonArray("motion"));
            var owner = level.getEntity(action.get("owner").getAsInt());
            var charge = switch (owner) {
                case Breeze shooter ->
                    new net.minecraft.world.entity.projectile.hurtingprojectile.windcharge.BreezeWindCharge(
                        shooter, level);
                case Player shooter ->
                    new net.minecraft.world.entity.projectile.hurtingprojectile.windcharge.WindCharge(
                        shooter, level, from.x, from.y, from.z);
                case null, default -> throw new IllegalArgumentException("Wind charge needs a Breeze or player owner");
            };

            charge.setPos(from);
            Projectile.spawnProjectileUsingShoot(charge, level, ItemStack.EMPTY,
                velocity.x, velocity.y, velocity.z, (float)velocity.length(), 0);
        }

        private JsonObject reload(JsonObject action) {
            var saved = saveEntity(breeze);
            var from = saved.getCompoundOrEmpty("Brain");
            var unknown = action.get("unknownBrainEntry");
            if (unknown != null) {
                from.getCompoundOrEmpty("memories").putInt(unknown.getAsString(), 1);
            }

            var before = snapshot();
            var firstDraw = mobRandom.draws.size();
            var replacement = EntityTypes.BREEZE.create(level, EntitySpawnReason.LOAD);
            replacement.setId(breeze.getId());
            var firstLoadDraw = mobRandom.draws.size();
            var inputTag = TagValueInput.create(net.minecraft.util.ProblemReporter.DISCARDING,
                level.registryAccess(), saved);
            replacement.load(inputTag);
            var to = saveEntity(replacement).getCompoundOrEmpty("Brain");
            if (unknown == null && !from.equals(to)) {
                throw new IllegalStateException("Breeze Brain changed on entity load: " + from + " -> " + to);
            }

            breeze.discard();
            breeze = replacement;
            level.addFreshEntity(breeze);
            gates = WorldMobTicks.seedGates(breeze, gateSeed);

            var row = new JsonObject();
            row.addProperty("kind", "reload");
            row.add("before", before);
            row.add("after", snapshot());
            row.addProperty("saved", WorldMobTicks.encode(from));
            row.addProperty("loaded", WorldMobTicks.encode(to));
            row.addProperty("constructorDrawStart", firstDraw);
            row.addProperty("loadDrawStart", firstLoadDraw);
            row.addProperty("loadDrawEnd", mobRandom.draws.size());
            return row;
        }

        private CompoundTag saveEntity(Breeze entity) {
            var output = TagValueOutput.createWithContext(
                net.minecraft.util.ProblemReporter.DISCARDING, level.registryAccess());
            entity.saveWithoutId(output);
            return output.buildResult();
        }

        private JsonObject snapshot() {
            var row = describeEntity(breeze);
            row.add("brain", observeBrain());
            row.add("breeze", observeState());
            row.addProperty("nextRandom", mobRandom.peek());
            row.addProperty("nextLevel", levelRandom.peek());
            return row;
        }

        private JsonObject observeBrain() {
            var brain = breeze.getBrain();
            var row = BrainMobTicks.observeBrain(brain, MEMORIES);
            var memories = row.getAsJsonObject("memories");

            var jumpTarget = brain.getMemory(MemoryModuleType.BREEZE_JUMP_TARGET);
            if (jumpTarget.isPresent()) {
                var pos = jumpTarget.get();
                var memory = new JsonObject();
                memory.add("value", vector(pos.getX(), pos.getY(), pos.getZ()));
                var ttl = brain.getTimeUntilExpiry(MemoryModuleType.BREEZE_JUMP_TARGET);
                memory.add("ttl", ttl == Long.MAX_VALUE ? JsonNull.INSTANCE : BrainMobTicks.value(ttl));
                memories.add("minecraft:breeze_jump_target", memory);
            } else {
                memories.addProperty("minecraft:breeze_jump_target", "absent");
            }

            brain.getMemory(MemoryModuleType.HURT_BY).ifPresent(source -> {
                var damage = memories.getAsJsonObject("minecraft:hurt_by");
                var causing = source.getEntity();
                var direct = source.getDirectEntity();
                damage.addProperty("source", causing == null ? null : causing.getId());
                damage.addProperty("direct", direct == null ? null : direct.getId());
            });

            var sensors = new JsonObject();
            var instances = (Map<?, ?>)get(brain, "sensors");
            for (var sensor : instances.entrySet()) {
                var type = (net.minecraft.world.entity.ai.sensing.SensorType<?>)sensor.getKey();
                var key = BuiltInRegistries.SENSOR_TYPE.getKey(type);
                sensors.addProperty(key.toString(), (Number)get(sensor.getValue(), "timeToTick"));
            }

            row.add("sensors", sensors);

            var active = new JsonArray();
            brain.getActiveActivities().stream()
                .map(net.minecraft.world.entity.schedule.Activity::getName)
                .sorted()
                .forEach(active::add);
            row.add("active", active);
            return row;
        }

        private JsonObject observeState() {
            var row = new JsonObject();
            row.addProperty("pose", breeze.getPose().name());
            row.addProperty("entityTick", breeze.tickCount);
            row.addProperty("removed", breeze.isRemoved());

            row.addProperty("water", breeze.isInWater());
            row.addProperty("lava", breeze.isInLava());
            row.addProperty("waterHeight", breeze.getFluidHeight(net.minecraft.tags.FluidTags.WATER));

            row.addProperty("horizontalCollision", breeze.horizontalCollision);
            row.addProperty("verticalCollision", breeze.verticalCollision);
            row.addProperty("discardFriction", breeze.shouldDiscardFriction());
            row.addProperty("fallDistance", breeze.fallDistance);

            row.addProperty("whirlTimer", (Number)get(breeze, "soundTick"));
            row.addProperty("trailTicks", (Number)get(breeze, "jumpTrailStartedTick"));

            row.addProperty("leftHanded", breeze.isLeftHanded());
            row.addProperty("followRange", breeze.getAttributeValue(Attributes.FOLLOW_RANGE));
            row.addProperty("eyeHeight", breeze.getEyeHeight());
            row.addProperty("firingY", breeze.getFiringYPosition());

            return row;
        }

        private JsonArray describeActors() {
            var rows = new JsonArray();
            for (var actor : actors) {
                rows.add(describeEntity(actor));
            }

            for (var player : players) {
                var row = describeEntity(player);
                row.addProperty("mode", player.gameMode().getName());
                rows.add(row);
            }

            return rows;
        }

        private static JsonObject describeEntity(LivingEntity entity) {
            var row = new JsonObject();
            row.addProperty("id", entity.getId());
            row.addProperty("type", BuiltInRegistries.ENTITY_TYPE.getKey(entity.getType()).toString());

            row.add("position", BrainMobTicks.value(entity.position()));
            row.add("motion", BrainMobTicks.value(entity.getDeltaMovement()));
            row.add("rotation", vector(entity.getYRot(), entity.getXRot(), entity.getYHeadRot()));
            row.addProperty("onGround", entity.onGround());

            row.addProperty("health", entity.getHealth());
            row.addProperty("damageCooldown", entity.damageCooldownTime);

            var random = (TickRandom)get(entity, "random");
            row.add("randomDraws", random.draws.deepCopy());
            row.addProperty("nextRandom", random.peek());

            return row;
        }

        private static Vec3 point(JsonArray xyz) {
            return new Vec3(xyz.get(0).getAsDouble(), xyz.get(1).getAsDouble(), xyz.get(2).getAsDouble());
        }

        private void trackBirths() {
            for (var entity : level.getAllEntities()) {
                if (entity instanceof Projectile projectile
                    && !previousEntities.contains(projectile) && !projectiles.contains(projectile)) {
                    projectiles.add(projectile);
                    births.add(describeProjectile(projectile));
                }
            }
        }

        private JsonArray describeProjectiles() {
            var rows = new JsonArray();
            for (var projectile : projectiles) {
                rows.add(describeProjectile(projectile));
            }

            projectiles.removeIf(Entity::isRemoved);
            return rows;
        }

        private static JsonObject describeProjectile(Projectile projectile) {
            var row = new JsonObject();
            row.addProperty("id", projectile.getId());
            row.addProperty("type", BuiltInRegistries.ENTITY_TYPE.getKey(projectile.getType()).toString());
            row.addProperty("tick", projectile.tickCount);

            row.add("position", BrainMobTicks.value(projectile.position()));
            row.add("motion", BrainMobTicks.value(projectile.getDeltaMovement()));
            row.add("rotation", vector(projectile.getYRot(), projectile.getXRot(), 0));

            row.addProperty("removed", projectile.isRemoved());
            row.addProperty("leftOwner", (Boolean)get(projectile, "leftOwner"));

            var reference = (net.minecraft.world.entity.EntityReference<?>)get(projectile, "owner");
            var owner = peekOwner(projectile, reference);
            row.addProperty("owner", owner == null ? null : owner.getId());
            row.addProperty("ownerUuid", reference == null ? null : reference.getUUID().toString());
            var deflectedBy = (Entity)get(projectile, "lastDeflectedBy");
            row.addProperty("deflectedBy", deflectedBy == null ? null : deflectedBy.getId());

            var random = (TickRandom)get(projectile, "random");
            row.add("randomDraws", random.draws.deepCopy());
            row.addProperty("nextRandom", random.peek());

            return row;
        }

        private static Entity peekOwner(
            Projectile projectile,
            net.minecraft.world.entity.EntityReference<?> reference) {
            if (reference == null) {
                return null;
            }

            // Keep the live-ID field without letting the observer refresh the reference's cached entity.
            var stored = (com.mojang.datafixers.util.Either<?, ?>)get(reference, "entity");
            var cached = (Entity)stored.right().orElse(null);
            if (cached != null && !cached.isRemoved()) {
                return cached;
            }

            var live = projectile.level().getEntityInAnyDimension(reference.getUUID());
            return live != null && !live.isRemoved() ? live : null;
        }

        private JsonArray observeSounds() {
            if (listener.sounds.size() != soundOrigins.size()) {
                throw new IllegalStateException("Breeze sound trace lost its packet origin");
            }

            for (int index = 0; index < soundOrigins.size(); index++) {
                var sound = listener.sounds.get(index).getAsJsonObject();
                soundOrigins.get(index).entrySet().forEach(field -> sound.add(field.getKey(), field.getValue()));
            }

            return listener.sounds;
        }

        void projectileHit(Projectile projectile, HitResult hit) {
            var row = new JsonObject();
            row.addProperty("id", projectile.getId());
            row.addProperty("type", hit.getType().name());
            row.add("position", BrainMobTicks.value(hit.getLocation()));
            if (hit instanceof EntityHitResult entity) {
                row.addProperty("entity", entity.getEntity().getId());
            } else if (hit instanceof BlockHitResult block) {
                var pos = block.getBlockPos();
                row.add("block", vector(pos.getX(), pos.getY(), pos.getZ()));
                row.addProperty("face", block.getDirection().getName());
            }

            impacts.add(row);
            listener.order.add("impact:" + projectile.getId());
        }

        private JsonArray observeBlocks() {
            var rows = new JsonArray();
            if (input.has("watchBlocks")) {
                for (var entry : input.getAsJsonArray("watchBlocks")) {
                    var at = WorldMobTicks.corner(entry.getAsJsonArray());
                    rows.add(level.getBlockState(at).toString());
                }
            }

            return rows;
        }

        @Override
        public PositionSource getListenerSource() {
            return eventPosition;
        }

        @Override
        public int getListenerRadius() {
            return 24;
        }

        @Override
        public boolean handleGameEvent(ServerLevel level, Holder<GameEvent> event, GameEvent.Context context,
            Vec3 position) {
            var key = event.unwrapKey().orElseThrow().identifier().toString();

            var row = new JsonObject();
            row.addProperty("id", key);
            row.add("position", BrainMobTicks.value(position));

            var source = context.sourceEntity();
            row.addProperty("source", source == null ? null : source.getId());
            var state = context.affectedState();
            row.addProperty("block", state == null ? null : state.toString());

            gameEvents.add(row);
            listener.order.add("gameEvent:" + key);

            return true;
        }

        void observePacket(net.minecraft.network.protocol.Packet<?> packet) {
            // The listener can receive setup packets before the first captured tick.
            if (packets == null) {
                return;
            }

            var row = new JsonObject();

            switch (packet) {
                case net.minecraft.network.protocol.game.ClientboundSoundPacket sound -> {
                    row.addProperty("kind", "position");
                    row.add("position", vector(sound.getX(), sound.getY(), sound.getZ()));
                    soundOrigins.add(row);
                    return;
                }

                case net.minecraft.network.protocol.game.ClientboundSoundEntityPacket sound -> {
                    row.addProperty("kind", "entity");
                    row.addProperty("entity", sound.getId());
                    soundOrigins.add(row);
                    return;
                }

                case net.minecraft.network.protocol.game.ClientboundExplodePacket explosion -> {
                    row.addProperty("kind", "explosion");
                    row.add("position", BrainMobTicks.value(explosion.center()));
                    row.addProperty("radius", explosion.radius());
                    row.addProperty("blockCount", explosion.blockCount());
                    row.add("knockback", explosion.playerKnockback().map(BrainMobTicks::value)
                        .orElse(JsonNull.INSTANCE));

                    var particle = BuiltInRegistries.PARTICLE_TYPE.getKey(explosion.explosionParticle().getType());
                    row.addProperty("particle", particle.toString());
                    row.addProperty("sound", explosion.explosionSound().value().location().toString());
                    row.addProperty("playSound", explosion.playSound());
                }

                case net.minecraft.network.protocol.game.ClientboundDamageEventPacket damage -> {
                    row.addProperty("kind", "damage");
                    row.addProperty("victim", damage.entityId());
                    row.addProperty("source", damage.sourceCauseId());
                    row.addProperty("direct", damage.sourceDirectId());
                    row.addProperty("type", damage.sourceType().unwrapKey().orElseThrow().identifier().toString());
                }

                case net.minecraft.network.protocol.game.ClientboundLevelEventPacket event -> {
                    row.addProperty("kind", "levelEvent");
                    row.addProperty("id", event.getType());
                    row.addProperty("data", event.getData());
                    var at = event.getPos();
                    row.add("position", vector(at.getX(), at.getY(), at.getZ()));
                }

                case net.minecraft.network.protocol.game.ClientboundLevelParticlesPacket particle -> {
                    row.addProperty("kind", "particles");
                    var key = BuiltInRegistries.PARTICLE_TYPE.getKey(particle.particle().getType());
                    row.addProperty("id", key.toString());
                    row.addProperty("count", particle.count());
                    row.add("position", vector(particle.x(), particle.y(), particle.z()));
                    row.add("offset", vector(particle.xDist(), particle.yDist(), particle.zDist()));
                }

                default -> {
                    return;
                }
            }

            packets.add(row);
            listener.order.add("packet:" + row.get("kind").getAsString());
        }
    }

    /** Native villager ticks with block edits and the resulting reservations in the same trace. */
    private static final class VillagerPoiCapture implements GameEventListener {
        private static final ThreadLocal<VillagerPoiCapture> ACTIVE = new ThreadLocal<>();
        private static final PositionSource LISTENER_POSITION = new BlockPositionSource(new BlockPos(0, 64, 0));

        private static final List<MemoryModuleType<?>> MEMORIES = List.of(
            MemoryModuleType.NEAREST_LIVING_ENTITIES, MemoryModuleType.NEAREST_VISIBLE_LIVING_ENTITIES,
            MemoryModuleType.NEAREST_PLAYERS, MemoryModuleType.NEAREST_VISIBLE_PLAYER,
            MemoryModuleType.NEAREST_VISIBLE_ATTACKABLE_PLAYER, MemoryModuleType.NEAREST_VISIBLE_ATTACKABLE_PLAYERS,
            MemoryModuleType.NEAREST_VISIBLE_WANTED_ITEM, MemoryModuleType.HURT_BY, MemoryModuleType.HURT_BY_ENTITY,
            MemoryModuleType.NEAREST_HOSTILE, MemoryModuleType.VISIBLE_VILLAGER_BABIES,
            MemoryModuleType.GOLEM_DETECTED_RECENTLY,
            MemoryModuleType.WALK_TARGET, MemoryModuleType.LOOK_TARGET, MemoryModuleType.PATH,
            MemoryModuleType.CANT_REACH_WALK_TARGET_SINCE, MemoryModuleType.LAST_SLEPT,
            MemoryModuleType.LAST_WOKEN, MemoryModuleType.LAST_WORKED_AT_POI, MemoryModuleType.HEARD_BELL_TIME,
            MemoryModuleType.INTERACTION_TARGET, MemoryModuleType.BREED_TARGET
        );

        private static final List<MemoryModuleType<GlobalPos>> POSITIONS = List.of(
            MemoryModuleType.HOME, MemoryModuleType.JOB_SITE, MemoryModuleType.POTENTIAL_JOB_SITE,
            MemoryModuleType.MEETING_POINT, MemoryModuleType.HIDING_PLACE
        );

        private static final List<String> SAVED_KEYS = List.of("Brain", "VillagerData", "VillagerDataFinalized",
            "Xp", "Age", "FoodLevel", "LastRestock", "LastGossipDecay", "RestocksToday", "Gossips", "Offers");

        private final ServerLevel level;
        private final JsonObject input;
        private final boolean rest;
        private final FarmTrace farm;
        private final TradeTrace trade;
        private final JdkShuffle brownianShuffle;

        private final TickRandom levelRandom;
        private final WorldMobTicks.SoundSeedRandom soundRandom;

        private final List<VillagerActor> actors = new ArrayList<>();
        private final List<BlockPos> watched = new ArrayList<>();
        private final Set<Entity> previousEntities = Collections.newSetFromMap(new IdentityHashMap<>());
        private final Map<ChunkPos, Visibility> previousVisibility = new LinkedHashMap<>();

        private TickRandom constructingRandom;
        private long nextDropSeed;
        private JsonArray gameEvents;
        private JsonArray levelEvents;
        private JsonObject restockAtComposterEvent;
        private Villager dispatchingVillager;
        private TradeSequenceTrace tradeSequence;

        private ServerPlayer player;
        private TickListener listener;

        private Path poiDirectory;
        private PoiManager casePoi;
        private ServerLevel remoteLevel;
        private PoiManager previousRemotePoi;
        private BlockPos remoteHomePos;

        private VillagerPoiCapture(ServerLevel level, JsonObject root, JsonObject input, JdkShuffle brownianShuffle) {
            this.level = level;
            this.input = input;
            this.rest = isVillagerRest(root);
            this.brownianShuffle = brownianShuffle;
            levelRandom = new TickRandom(input.get("levelSeed").getAsLong());
            soundRandom = new WorldMobTicks.SoundSeedRandom(root.get("soundSeed").getAsLong());
            nextDropSeed = root.get("dropSeed").getAsLong();
            trade = isVillagerTrade(root) ? new TradeTrace(this) : null;
            farm = isVillagerFarm(root) || trade != null ? new FarmTrace(this) : null;
            if (farm != null) {
                levelRandom.farmStream = "level";
                soundRandom.farmTrace = true;
            }
        }

        static void capture(ServerLevel level, JsonObject root, JsonObject input) {
            if (!PiglinCaptureAgent.installed()) {
                var mode = "-VillagerPoi";
                if (isVillagerRest(root)) {
                    mode = "-VillagerRest";
                } else if (isVillagerFarm(root)) {
                    mode = "-VillagerFarm";
                } else if (isVillagerTrade(root)) {
                    mode = "-VillagerTrade";
                }
                throw new IllegalStateException("Run CaptureMobAiTicks.ps1 with " + mode);
            }

            if (isVillagerRest(root) && input.has("brownianSeed")) {
                captureBrownian(level, root, input);
            } else {
                capture(level, root, input, null);
            }
        }

        private static void captureBrownian(ServerLevel level, JsonObject root, JsonObject input) {
            try {
                var field = Collections.class.getDeclaredField("r");
                field.setAccessible(true);
                var original = (Random)field.get(null);
                var shuffle = new JdkShuffle(input.get("brownianSeed").getAsLong(), original,
                    InsideBrownianWalk.class, "lambda$create$2");
                field.set(null, shuffle);
                try {
                    capture(level, root, input, shuffle);
                } finally {
                    field.set(null, original);
                }
            } catch (ReflectiveOperationException error) {
                throw new IllegalStateException("Cannot install the Brownian walk shuffle random", error);
            }
        }

        private static void capture(ServerLevel level, JsonObject root, JsonObject input, JdkShuffle brownianShuffle) {
            var capture = new VillagerPoiCapture(level, root, input, brownianShuffle);
            var group = "POI";
            if (capture.rest) {
                group = "rest";
            } else if (capture.trade != null) {
                group = "trade";
            } else if (capture.farm != null) {
                group = "farm";
            }
            System.out.println("Capturing villager " + group + " ticks: " + input.get("name").getAsString());
            var originalRandom = get(level, "random");
            var originalSound = get(level, "soundSeedGenerator");
            var clock = level.registryAccess().lookupOrThrow(Registries.WORLD_CLOCK).getOrThrow(WorldClocks.OVERWORLD);
            long originalDayTime = server.clockManager().getInstance(clock).totalTicks();
            long originalGameTime = level.getGameTime();
            var counter = (java.util.concurrent.atomic.AtomicInteger)WorldMobTicks.staticField(
                ServerLevel.class, "ENTITY_COUNTER");
            int originalId = counter.get();

            // Clear the reused blocks before installing the case's fresh POI records and distance graph.
            WorldMobTicks.buildArena(level, false);
            finishPoiUpdates();

            var chunkMap = level.getChunkSource().chunkMap;
            var originalPoi = level.getPoiManager();
            level.getAllEntities().forEach(capture.previousEntities::add);

            ACTIVE.set(capture);
            try {
                capture.poiDirectory = Files.createTempDirectory(Path.of("."), "villager-poi-");
                capture.installPoiManager();

                capture.openRemoteHome();
                capture.openArena();

                set(level, "random", capture.levelRandom);
                set(level, "soundSeedGenerator", capture.soundRandom);

                long dayTime = input.get("dayTime").getAsLong();
                long gameTime = root.get("startGameTime").getAsLong();
                capture.setTime(clock, dayTime, gameTime);
                try (var farm = capture.farm; var tradeSequence = capture.openTradeSequence()) {
                    if (farm != null) {
                        farm.open(root);
                    }
                    capture.tradeSequence = tradeSequence;
                    capture.run(root, clock, dayTime, gameTime);
                }
            } catch (java.io.IOException error) {
                throw new java.io.UncheckedIOException("Could not isolate the villager POI store", error);
            } finally {
                set(chunkMap, "poiManager", originalPoi);
                ACTIVE.remove();

                try {
                    capture.close();
                    try {
                        capture.closeRemoteHome();
                    } finally {
                        capture.closePoiManager();
                    }
                } catch (java.io.IOException error) {
                    throw new java.io.UncheckedIOException("Could not close the villager POI store", error);
                }

                counter.set(originalId);
                capture.setTime(clock, originalDayTime, originalGameTime);
                set(level, "random", originalRandom);
                set(level, "soundSeedGenerator", originalSound);
            }
        }

        private TradeSequenceTrace openTradeSequence() {
            if (!rest || !input.has("tradeSequence")) {
                return null;
            }

            var key = Identifier.parse(input.get("tradeSequence").getAsString());
            long worldSeed = input.get("tradeWorldSeed").getAsLong();
            return new TradeSequenceTrace(key, worldSeed);
        }

        // Seed the real server sequence for each case and record draws below the bounded sampling API.
        private static final class TradeSequenceTrace extends Xoroshiro128PlusPlus implements AutoCloseable {
            private final Map<Identifier, RandomSequence> sequences;
            private final Identifier key;
            private final RandomSequence previous;
            private JsonArray draws = new JsonArray();

            TradeSequenceTrace(Identifier key, long worldSeed) {
                this(key, new RandomSequence(worldSeed, key));
            }

            @SuppressWarnings("unchecked")
            private TradeSequenceTrace(Identifier key, RandomSequence sequence) {
                super(0, 0);
                this.key = key;
                var random = sequence.random();
                var generator = get(random, "randomNumberGenerator");
                set(this, "seedLo", get(generator, "seedLo"));
                set(this, "seedHi", get(generator, "seedHi"));
                set(random, "randomNumberGenerator", this);

                sequences = (Map<Identifier, RandomSequence>)get(server.getRandomSequences(), "sequences");
                previous = sequences.put(key, sequence);
            }

            @Override
            public long nextLong() {
                long value = super.nextLong();
                draws.add(value);
                var capture = ACTIVE.get();
                if (capture != null && capture.farm != null) {
                    capture.farm.draw(key.toString(), new com.google.gson.JsonPrimitive(value));
                }
                return value;
            }

            @Override
            public void close() {
                if (previous == null) {
                    sequences.remove(key);
                } else {
                    sequences.put(key, previous);
                }
            }
        }

        private void installPoiManager() {
            if (input.has("traceJobBatch") && input.get("traceJobBatch").getAsBoolean()) {
                var info = new RegionStorageInfo("villager-poi", level.dimension(), "poi");
                casePoi = new JobBatchTrace(info, poiDirectory, level);
            } else {
                casePoi = createPoiManager(level, poiDirectory);
            }
            set(level.getChunkSource().chunkMap, "poiManager", casePoi);
        }

        private static PoiManager createPoiManager(ServerLevel level, Path directory) {
            var info = new RegionStorageInfo("villager-poi", level.dimension(), "poi");
            return new PoiManager(
                info,
                directory,
                server.getFixerUpper(),
                false,
                level.registryAccess(),
                server,
                level);
        }

        private void openRemoteHome() {
            var home = input.getAsJsonObject("remoteHome");
            if (home == null) {
                return;
            }

            var dimension = ResourceKey.create(Registries.DIMENSION,
                Identifier.parse(home.get("dimension").getAsString()));
            remoteLevel = server.getLevel(dimension);
            if (remoteLevel == null || remoteLevel == level) {
                throw new IllegalArgumentException("Expected a loaded remote dimension: " + dimension);
            }

            var manager = createPoiManager(remoteLevel, poiDirectory.resolve("remote"));
            previousRemotePoi = remoteLevel.getPoiManager();
            set(remoteLevel.getChunkSource().chunkMap, "poiManager", manager);
            remoteHomePos = blockPosition(home.getAsJsonArray("pos"));
            var type = BuiltInRegistries.POINT_OF_INTEREST_TYPE.getOrThrow(PoiTypes.HOME);
            manager.add(remoteHomePos, type);
            takeAt(manager, remoteHomePos);
        }

        private void closeRemoteHome() throws java.io.IOException {
            if (previousRemotePoi != null) {
                var manager = remoteLevel.getPoiManager();
                set(remoteLevel.getChunkSource().chunkMap, "poiManager", previousRemotePoi);
                manager.close();
            }
        }

        private void closePoiManager() throws java.io.IOException {
            if (casePoi != null) {
                var manager = casePoi;
                casePoi = null;
                manager.close();
            }
        }

        private RandomSource entityRandom(EntityType<?> type) {
            if (constructingRandom != null) {
                return constructingRandom;
            }

            if (type == EntityTypes.ITEM || type == EntityTypes.EXPERIENCE_ORB) {
                long seed = nextDropSeed++;
                var random = new TickRandom(seed);
                if (farm != null) {
                    random.farmStream = "drop:" + seed;
                }
                return random;
            }

            throw new IllegalStateException("Unseeded villager scenario entity " + type);
        }

        @SuppressWarnings("unchecked")
        private void openArena() {
            WorldMobTicks.buildBlocks(level, input);
            WorldMobTicks.buildFills(level, input);
            for (var entry : input.getAsJsonArray("states")) {
                var spec = entry.getAsJsonObject();
                var pos = blockPosition(spec.getAsJsonArray("pos"));
                putBlock(pos, spec.get("state").getAsString());
                if (spec.has("watch") && spec.get("watch").getAsBoolean()) {
                    watched.add(pos);
                }
            }

            finishPoiUpdates();
            for (var entry : input.getAsJsonArray("states")) {
                var spec = entry.getAsJsonObject();
                if (spec.has("taken")) {
                    var pos = blockPosition(spec.getAsJsonArray("pos"));
                    for (int index = 0; index < spec.get("taken").getAsInt(); index++) {
                        takeAt(casePoi, pos);
                    }
                }
            }

            WorldMobTicks.settleLight(level);

            var manager = (PersistentEntitySectionManager<?>)get(level, "entityManager");
            var visibility = (it.unimi.dsi.fastutil.longs.Long2ObjectMap<Visibility>)get(manager, "chunkVisibility");
            for (var chunk : ARENA_CHUNKS) {
                previousVisibility.put(chunk, visibility.get(chunk.pack()));
                manager.updateChunkStatus(chunk, Visibility.TICKING);
            }
        }

        private void close() {
            if (player != null) {
                level.removePlayerImmediately(player, Entity.RemovalReason.DISCARDED);
                server.getPlayerList().getPlayers().remove(player);
            }

            var added = new ArrayList<Entity>();
            for (var entity : level.getAllEntities()) {
                if (!previousEntities.contains(entity)) {
                    added.add(entity);
                }
            }

            added.forEach(Entity::discard);
            var manager = (PersistentEntitySectionManager<?>)get(level, "entityManager");
            previousVisibility.forEach(manager::updateChunkStatus);
        }

        private void setTime(Holder<net.minecraft.world.clock.WorldClock> clock, long dayTime, long gameTime) {
            server.clockManager().setTotalTicks(clock, dayTime);
            level.environmentAttributes().invalidateTickCache();
            level.updateSkyBrightness();
            MobAiTickFixtures.setTime(level, gameTime);
        }

        private void run(JsonObject root, Holder<net.minecraft.world.clock.WorldClock> clock,
            long dayTime, long gameTime) {
            var profile = new com.mojang.authlib.GameProfile(new UUID(0, 2100), "villager-poi-observer");
            constructingRandom = new TickRandom(root.get("playerSeed").getAsLong());
            if (farm != null) {
                constructingRandom.farmStream = "player";
            }
            player = new WardenCapture.ArenaPlayer(level, profile);
            constructingRandom = null;

            var direction = net.minecraft.network.protocol.PacketFlow.SERVERBOUND;
            var connection = new net.minecraft.network.Connection(direction);
            listener = new TickListener(connection, player, profile);
            player.connection = listener;
            set(player.connection, "clientLoadedTimeoutTimer", 0);

            player.setId(2100);
            // Keep the observer within 16 blocks of the work-site sound in the rest arena.
            double observerZ = rest || farm != null ? 12.5 : 18.5;
            player.snapTo(new Vec3(0.5, 61, observerZ), 0, 0);

            level.addNewPlayer(player);
            server.getPlayerList().getPlayers().add(player);
            player.setGameMode(net.minecraft.world.level.GameType.SPECTATOR);
            if (trade != null) {
                trade.setupCustomer();
            }

            var registry = level.getChunkAt(new BlockPos(0, 64, 0)).getListenerRegistry(4);
            registry.register(this);
            try {
                beginTrace();

                for (var entry : input.getAsJsonArray("actors")) {
                    var spec = entry.getAsJsonObject();
                    var actor = new VillagerActor(spec.get("id").getAsInt(), spec.get("seed").getAsLong(),
                        spec.get("gateSeed").getAsLong());
                    if (farm != null) {
                        actor.random.farmStream = "mob:" + actor.id;
                    }
                    actor.mob = construct(actor, EntitySpawnReason.COMMAND);

                    actor.mob.snapTo(BreezeCapture.point(spec.getAsJsonArray("position")), 0, 0);
                    actor.mob.setYHeadRot(0);
                    actor.mob.yBodyRot = 0;
                    actor.mob.setOnGround(true);

                    WorldMobTicks.finalizeSpawn(level, actor.mob, spec);
                    if ((rest || farm != null) && spec.has("motion")) {
                        actor.mob.setDeltaMovement(BreezeCapture.point(spec.getAsJsonArray("motion")));
                    }
                    if (spec.has("profession") || spec.has("villagerLevel")) {
                        var data = actor.mob.getVillagerData();
                        if (spec.has("profession")) {
                            data = withProfession(actor.mob, spec.get("profession").getAsString());
                        }

                        if (spec.has("villagerLevel")) {
                            data = data.withLevel(spec.get("villagerLevel").getAsInt());
                        }

                        actor.mob.setVillagerData(data);
                        actor.mob.refreshBrain(level);
                    }

                    if (spec.has("xp")) {
                        actor.mob.setVillagerXp(spec.get("xp").getAsInt());
                    }

                    if (rest && spec.has("offers")) {
                        installOffers(actor.mob, spec.getAsJsonArray("offers"));
                    }
                    if (farm != null) {
                        farm.setupActor(actor.mob, spec);
                    }
                    if (trade != null) {
                        trade.setupActor(actor.mob, spec);
                    }

                    actor.seedGates();
                    join(actor.mob);
                    actors.add(actor);
                }

                if (farm != null) {
                    farm.dropInitialItems();
                }
                input.add("spawn", snapshot());
                var observations = new JsonArray();
                long timeOffset = 0;
                for (int tick = 1; tick <= input.get("ticks").getAsInt(); tick++) {
                    var actions = actionsAt(tick);
                    for (var action : actions) {
                        if (action.has("skipGameTicks")) {
                            timeOffset += action.get("skipGameTicks").getAsLong();
                        }

                        if (action.has("dayTime")) {
                            dayTime = action.get("dayTime").getAsLong() - tick;
                        }
                    }

                    setTime(clock, dayTime + tick, gameTime + tick + timeOffset);
                    observations.add(tick(tick, dayTime + tick, actions));
                }

                input.add("observations", observations);
            } finally {
                registry.unregister(this);
            }
        }

        private static void installOffers(Villager mob, JsonArray specs) {
            var offers = new MerchantOffers();
            for (var entry : specs) {
                var spec = entry.getAsJsonObject();
                var cost = spec.has("cost") ? readCost(spec.getAsJsonObject("cost")) : new ItemCost(Items.WHEAT, 20);
                var second = Optional.<ItemCost>empty();
                if (spec.has("secondCost")) {
                    second = Optional.of(readCost(spec.getAsJsonObject("secondCost")));
                }

                var result = new ItemStack(Items.EMERALD);
                if (spec.has("result")) {
                    result = FarmTrace.readStack(spec.getAsJsonObject("result"));
                }

                float multiplier = spec.has("multiplier") ? spec.get("multiplier").getAsFloat() : 0.05f;
                int uses = spec.get("uses").getAsInt();
                int maxUses = spec.get("maxUses").getAsInt();
                int demand = spec.get("demand").getAsInt();

                offers.add(new MerchantOffer(cost, second, result, uses, maxUses, 2, multiplier, demand));
            }
            set(mob, "offers", offers);
        }

        private static ItemCost readCost(JsonObject spec) {
            var stack = FarmTrace.readStack(spec);
            return new ItemCost(stack.getItem(), stack.getCount());
        }

        private Villager construct(VillagerActor actor, EntitySpawnReason reason) {
            constructingRandom = actor.random;
            try {
                var mob = EntityTypes.VILLAGER.create(level, reason);
                mob.setId(actor.id);
                return mob;
            } finally {
                constructingRandom = null;
            }
        }

        private void join(Villager mob) {
            if (!level.addFreshEntity(mob) || !((EntityTickList)get(level, "entityTickList")).contains(mob)) {
                throw new IllegalStateException("Villager did not join the ticking arena: " + mob.getId());
            }
        }

        private List<JsonObject> actionsAt(int tick) {
            var actions = new ArrayList<JsonObject>();
            for (var entry : input.getAsJsonArray("actions")) {
                var action = entry.getAsJsonObject();
                if (action.get("tick").getAsInt() == tick) {
                    actions.add(action);
                }
            }

            return actions;
        }

        private JsonObject tick(int tick, long dayTime, List<JsonObject> actions) {
            beginTrace();
            if (farm != null) {
                farm.beginRow();
            }
            if (trade != null) {
                trade.beginRow();
            }

            if (casePoi instanceof JobBatchTrace trace) {
                trace.clear();
            }

            for (var actor : actors) {
                actor.random.draws = new JsonArray();
                for (var gate : actor.gates) {
                    gate.random().draws = new JsonArray();
                }
            }

            var results = new JsonArray();
            for (var action : actions) {
                apply(action, results);
            }

            var afterActions = actions.isEmpty() ? null : poiSnapshot();
            var remoteAfterActions = afterActions != null && remoteLevel != null ? remoteHomeSnapshot() : null;
            var bedsAfterActions = afterActions != null && rest && input.has("watchBedValidation")
                && input.get("watchBedValidation").getAsBoolean() ? sleepSnapshots() : null;
            var brownianBeforeDispatch = tick == 1 && rest && input.has("brownianProbes") ? brownianProbes() : null;
            var dispatch = new JsonArray();
            var levelDrawOffsets = new JsonArray();
            levelDrawOffsets.add(levelRandom.draws.size());
            for (var actor : actors) {
                actor.actionMobDraws = actor.random.draws.size();
            }

            var tickList = (EntityTickList)get(level, "entityTickList");
            tickList.forEach(entity -> {
                if (farm != null && entity instanceof ItemEntity item) {
                    farm.tickItem(item);
                    return;
                }
                if (trade != null && entity == player) {
                    trade.tickPlayer();
                    return;
                }
                for (var actor : actors) {
                    if (entity == actor.mob && !entity.isRemoved()) {
                        entity.checkDespawn();
                        if (!entity.isRemoved() && !entity.isPassenger()) {
                            dispatch.add(entity.getId());
                            dispatchingVillager = actor.mob;
                            if (farm != null) {
                                farm.recordDispatch("villager", entity);
                            }
                            level.tickNonPassenger(entity);
                            dispatchingVillager = null;
                            levelDrawOffsets.add(levelRandom.draws.size());
                        }

                        actor.finishTick();
                        break;
                    }
                }
            });

            var row = snapshot();
            row.addProperty("tick", tick);
            row.addProperty("gameTime", level.getGameTime());
            row.addProperty("dayTime", dayTime);
            row.add("dispatch", dispatch);
            row.add("levelDrawOffsets", levelDrawOffsets);
            row.add("results", results);
            if (casePoi instanceof JobBatchTrace trace && !trace.checked.isEmpty()) {
                row.add("jobBatch", trace.observe());
            }

            if (afterActions != null) {
                row.add("poisAfterActions", afterActions);
            }

            if (remoteAfterActions != null) {
                row.add("remoteHomeAfterActions", remoteAfterActions);
            }

            if (bedsAfterActions != null) {
                row.add("bedsAfterActions", bedsAfterActions);
            }

            if (brownianBeforeDispatch != null) {
                row.add("brownianBeforeDispatch", brownianBeforeDispatch);
            }

            if (trade != null && trade.isQuiet(tick)) {
                return TradeTrace.quietRow(row);
            }
            return row;
        }

        private void apply(JsonObject action, JsonArray results) {
            var kind = action.get("kind").getAsString();
            if (farm != null && farm.apply(kind, action)) {
                return;
            }
            if (trade != null && trade.apply(kind, action, results)) {
                return;
            }
            if (kind.equals("block")) {
                putBlock(blockPosition(action.getAsJsonArray("pos")), action.get("state").getAsString());
                finishPoiUpdates();
                return;
            }

            if (kind.equals("fill")) {
                var from = blockPosition(action.getAsJsonArray("from"));
                var to = blockPosition(action.getAsJsonArray("to"));
                var state = action.get("state").getAsString();
                for (var pos : BlockPos.betweenClosed(from, to)) {
                    putBlock(pos, state);
                }

                finishPoiUpdates();
                return;
            }

            if (kind.equals("clock")) {
                return;
            }

            if (kind.equals("flush_poi")) {
                flushPoi();
                return;
            }

            if (kind.equals("poi_ticket")) {
                var pos = blockPosition(action.getAsJsonArray("pos"));
                if (action.get("take").getAsBoolean()) {
                    takeAt(casePoi, pos);
                } else {
                    casePoi.release(pos);
                }

                return;
            }

            if (kind.equals("sleep_player")) {
                player.setGameMode(net.minecraft.world.level.GameType.SURVIVAL);
                if (!player.startSleeping(blockPosition(action.getAsJsonArray("pos")))) {
                    throw new IllegalStateException("Could not start sleeping the arena player");
                }

                var result = new JsonObject();
                result.addProperty("kind", kind);
                result.addProperty("actor", player.getId());
                result.addProperty("pose", player.getPose().name());
                results.add(result);
                return;
            }

            if (kind.equals("unload_poi_chunk") || kind.equals("load_poi_chunk")) {
                var pos = blockPosition(action.getAsJsonArray("pos"));
                var chunk = ChunkPos.containing(pos);
                if (kind.equals("unload_poi_chunk")) {
                    unloadPoiChunk(chunk);
                } else {
                    casePoi.getType(pos);
                }

                return;
            }

            int id = action.get("actor").getAsInt();
            var actor = actors.stream().filter(candidate -> candidate.id == id).findFirst().orElseThrow();
            if (rest && applyRestAction(kind, actor.mob, action)) {
                return;
            }
            switch (kind) {
                case "kill" -> actor.mob.kill(level);
                case "discard" -> actor.mob.discard();
                case "sleep_villager" -> actor.mob.startSleeping(blockPosition(action.getAsJsonArray("pos")));
                case "snap" -> {
                    var position = BreezeCapture.point(action.getAsJsonArray("position"));
                    actor.mob.snapTo(position, actor.mob.getYRot(), actor.mob.getXRot());
                    actor.mob.setDeltaMovement(Vec3.ZERO);
                }

                case "age" -> {
                    actor.mob.setAge(action.get("age").getAsInt());
                    if (actor.seededBrain != actor.mob.getBrain()) {
                        actor.seedGates();
                    }
                }

                case "refresh_profession" -> {
                    actor.mob.setVillagerData(withProfession(actor.mob, action.get("profession").getAsString()));
                    actor.mob.refreshBrain(level);
                    actor.seedGates();
                }

                case "blocked_since" -> {
                    var brain = actor.mob.getBrain();
                    brain.eraseMemory(MemoryModuleType.WALK_TARGET);
                    long failedAt = level.getGameTime() - action.get("elapsed").getAsLong();
                    brain.setMemory(MemoryModuleType.CANT_REACH_WALK_TARGET_SINCE, failedAt);
                }

                case "completed_trade" -> {
                    var cost = new net.minecraft.world.item.trading.ItemCost(Items.WHEAT, 20);
                    var offer = new net.minecraft.world.item.trading.MerchantOffer(
                        cost, new ItemStack(Items.EMERALD), 16, 2, 0.05f);
                    actor.mob.notifyTrade(offer);

                    var result = new JsonObject();
                    result.addProperty("kind", kind);
                    result.addProperty("actor", id);
                    result.addProperty("uses", offer.getUses());
                    result.addProperty("xp", actor.mob.getVillagerXp());
                    results.add(result);
                }

                case "job_memory", "potential_memory", "home_memory" -> {
                    var pos = blockPosition(action.getAsJsonArray("pos"));
                    var dimension = level.dimension();
                    if (action.has("dimension")) {
                        dimension = ResourceKey.create(Registries.DIMENSION,
                            Identifier.parse(action.get("dimension").getAsString()));
                    }

                    var memory = switch (kind) {
                        case "job_memory" -> MemoryModuleType.JOB_SITE;
                        case "potential_memory" -> MemoryModuleType.POTENTIAL_JOB_SITE;
                        default -> MemoryModuleType.HOME;
                    };

                    actor.mob.getBrain().setMemory(memory, GlobalPos.of(dimension, pos));
                }
                case "reload" -> results.add(reload(actor));
                case "reopen_poi" -> results.add(reopenPoi(actor, action));
                default -> throw new IllegalArgumentException("Unknown villager POI action " + kind);
            }
        }

        private boolean applyRestAction(String kind, Villager mob, JsonObject action) {
            switch (kind) {
                case "hurt" -> mob.hurtServer(level, mob.damageSources().generic(), action.get("amount").getAsFloat());
                case "last_woken" -> {
                    long wokenAt = level.getGameTime() - action.get("elapsed").getAsLong();
                    mob.getBrain().setMemory(MemoryModuleType.LAST_WOKEN, wokenAt);
                }
                case "use_offer" -> {
                    var offer = mob.getOffers().get(action.get("offer").getAsInt());
                    for (int count = 0; count < action.get("count").getAsInt(); count++) {
                        offer.increaseUses();
                    }
                }
                default -> {
                    return false;
                }
            }
            return true;
        }

        private net.minecraft.world.entity.npc.villager.VillagerData withProfession(Villager mob, String profession) {
            var key = net.minecraft.resources.ResourceKey.create(Registries.VILLAGER_PROFESSION,
                Identifier.parse(profession));
            return mob.getVillagerData().withProfession(level.registryAccess(), key);
        }

        private static void takeAt(PoiManager manager, BlockPos pos) {
            manager.take(type -> true, (type, candidate) -> candidate.equals(pos), pos, 1)
                .orElseThrow(() -> new IllegalStateException("Could not reserve ticket at " + pos));
        }

        private void unloadPoiChunk(ChunkPos chunk) {
            casePoi.flush(chunk);
            poiRegion().synchronize(true).join();

            var loaded = (it.unimi.dsi.fastutil.longs.LongSet)getStorageField("loadedChunks");
            loaded.remove(chunk.pack());

            // SectionStorage keeps its POI cache for the level's lifetime. Evict and notify the real graph here.
            try {
                var notify = PoiManager.class.getDeclaredMethod("onSectionLoad", long.class);
                notify.setAccessible(true);

                for (int y = level.getMinSectionY(); y <= level.getMaxSectionY(); y++) {
                    long key = SectionPos.asLong(chunk.x(), y, chunk.z());
                    if (poiCache().remove(key) != null) {
                        notify.invoke(casePoi, key);
                    }
                }
            } catch (ReflectiveOperationException error) {
                throw new IllegalStateException("Could not evict the native POI chunk", error);
            }
        }

        private Object getStorageField(String name) {
            try {
                var field = PoiManager.class.getSuperclass().getDeclaredField(name);
                field.setAccessible(true);
                return field.get(casePoi);
            } catch (ReflectiveOperationException error) {
                throw new IllegalStateException("Cannot inspect the POI section store", error);
            }
        }

        private SimpleRegionStorage poiRegion() {
            return (SimpleRegionStorage)getStorageField("simpleRegionStorage");
        }

        private void flushPoi() {
            casePoi.flushAll();
            // Flush enqueues native chunk writes. Wait for the region worker before closing it or editing again.
            poiRegion().synchronize(true).join();
        }

        private void putBlock(BlockPos pos, String state) {
            try {
                var parsed = net.minecraft.commands.arguments.blocks.BlockStateParser.parseForBlock(
                    BuiltInRegistries.BLOCK, state, false);
                // Bed halves and sealed pathing cells are placed literally, while the level updates its POI index.
                level.setBlock(pos, parsed.blockState(), Block.UPDATE_SKIP_ALL_SIDEEFFECTS | Block.UPDATE_CLIENTS);
                level.getPathTypeCache().invalidate(pos);
            } catch (com.mojang.brigadier.exceptions.CommandSyntaxException error) {
                throw new IllegalArgumentException("Bad arena block " + state, error);
            }
        }

        private static void finishPoiUpdates() {
            // The normal block setter schedules POI adds/removes on the level thread.
            var complete = new java.util.concurrent.atomic.AtomicBoolean();
            server.execute(() -> complete.set(true));
            server.managedBlock(complete::get);
        }

        private JsonObject reload(VillagerActor actor) {
            var saved = save(actor.mob);
            var savedPois = packedPoiSections();
            unload(actor);
            load(actor, saved);

            var reloaded = save(actor.mob);
            if (!java.util.Objects.equals(saved.get("Brain"), reloaded.get("Brain"))) {
                throw new IllegalStateException("Villager reload changed its saved Brain");
            }

            if (!savedPois.equals(packedPoiSections())) {
                throw new IllegalStateException("Villager reload changed its POI records");
            }

            var result = new JsonObject();
            result.addProperty("kind", "reload");
            result.addProperty("actor", actor.id);
            result.add("saved", savedState(saved));
            result.add("loaded", savedState(reloaded));
            result.add("poiSections", savedPois);
            return result;
        }

        private void unload(VillagerActor actor) {
            actor.mob.setRemoved(Entity.RemovalReason.UNLOADED_TO_CHUNK);
        }

        private void load(VillagerActor actor, CompoundTag saved) {
            actor.mob = construct(actor, EntitySpawnReason.LOAD);
            actor.mob.load(TagValueInput.create(net.minecraft.util.ProblemReporter.DISCARDING,
                level.registryAccess(), saved));
            actor.seedGates();
            join(actor.mob);
        }

        private JsonObject reopenPoi(VillagerActor actor, JsonObject action) {
            var saved = save(actor.mob);
            unload(actor);
            var invalidate = action.getAsJsonArray("invalidate");
            SectionPos invalidSection = null;
            if (invalidate != null) {
                var pos = blockPosition(invalidate);
                var type = casePoi.getType(pos).orElseThrow();
                invalidSection = SectionPos.of(pos);
                // Insert a record with no backing block to make reconciliation observable on disk reload.
                casePoi.add(pos.above(), type);
                var section = (PoiSection)poiCache().get(invalidSection.asLong()).orElseThrow();
                set(section, "isValid", false);
            }

            var result = new JsonObject();
            result.addProperty("kind", "reopen_poi");
            result.addProperty("actor", actor.id);
            result.add("saved", savedState(saved));
            var writtenSections = packedPoiSections();
            result.add("writtenSections", writtenSections);
            flushPoi();
            try {
                closePoiManager();
            } catch (java.io.IOException error) {
                throw new java.io.UncheckedIOException("Could not flush and reopen the villager POI store", error);
            }

            installPoiManager();
            result.addProperty("coldSections", poiCache().size());
            result.addProperty("coldDistance", casePoi.sectionsToVillage(SectionPos.of(watched.getFirst())));

            boolean entityFirst = action.get("entityFirst").getAsBoolean();
            if (entityFirst) {
                load(actor, saved);
                result.addProperty("sectionsAfterEntity", poiCache().size());
            }

            var rawChunks = new JsonArray();
            var region = poiRegion();
            for (var chunk : watched.stream().map(ChunkPos::containing).distinct().toList()) {
                var disk = region.read(chunk).join();
                if (disk.isPresent()) {
                    var raw = new JsonObject();
                    var coords = new JsonArray();
                    coords.add(chunk.x());
                    coords.add(chunk.z());
                    raw.add("chunk", coords);
                    raw.add("nbt", WardenCapture.typedNbt(disk.orElseThrow()));
                    rawChunks.add(raw);
                }
            }

            result.add("diskChunks", rawChunks);
            result.add("regionPois", poiSnapshot());
            var readSections = packedPoiSections();
            if (!writtenSections.equals(readSections)) {
                throw new IllegalStateException("Reopened POI region differs from the flushed sections");
            }

            result.add("readSections", readSections);
            if (!entityFirst) {
                load(actor, saved);
                result.addProperty("sectionsAfterEntity", poiCache().size());
            }

            if (invalidSection != null) {
                var chunk = level.getChunk(invalidSection.x(), invalidSection.z());
                var blocks = chunk.getSection(level.getSectionIndexFromSectionY(invalidSection.y()));
                casePoi.checkConsistencyWithBlocks(invalidSection, blocks);
                result.add("reconciledSections", packedPoiSections());
            }

            result.add("loaded", savedState(save(actor.mob)));
            return result;
        }

        @SuppressWarnings("unchecked")
        private it.unimi.dsi.fastutil.longs.Long2ObjectMap<Optional<?>> poiCache() {
            return (it.unimi.dsi.fastutil.longs.Long2ObjectMap<Optional<?>>)get(casePoi, "storage");
        }

        private JsonArray packedPoiSections() {
            var sections = new JsonArray();
            for (var section : watched.stream().map(SectionPos::of).distinct().toList()) {
                var saved = poiCache().get(section.asLong());
                if (saved == null || saved.isEmpty()) {
                    continue;
                }

                var output = TagValueOutput.createWithContext(
                    net.minecraft.util.ProblemReporter.DISCARDING, level.registryAccess());
                output.store("section", PoiSection.Packed.CODEC, ((PoiSection)saved.get()).pack());
                var row = new JsonObject();
                row.add("section", vector(section.x(), section.y(), section.z()));
                row.add("nbt", WardenCapture.typedNbt(output.buildResult().get("section")));
                sections.add(row);
            }

            return sections;
        }

        private CompoundTag save(Villager mob) {
            var output = TagValueOutput.createWithContext(
                net.minecraft.util.ProblemReporter.DISCARDING, level.registryAccess());
            mob.saveWithoutId(output);
            return output.buildResult();
        }

        private JsonObject savedState(CompoundTag tag) {
            var row = new JsonObject();
            for (var key : SAVED_KEYS) {
                row.add(key, WardenCapture.typedNbt(tag.get(key)));
            }

            if (rest) {
                row.add("sleeping_pos", WardenCapture.typedNbt(tag.get("sleeping_pos")));
            }
            if (farm != null) {
                row.add("Inventory", WardenCapture.typedNbt(tag.get("Inventory")));
            }
            if (trade != null && row.get("Gossips") instanceof JsonArray saved) {
                row.add("Gossips", TradeTrace.sortSavedGossips(saved));
            }

            return row;
        }

        private void beginTrace() {
            levelRandom.draws = new JsonArray();
            soundRandom.draws = new JsonArray();
            soundRandom.stepDraws = new JsonArray();
            listener.sounds = new JsonArray();
            listener.events = new JsonArray();
            listener.order = new JsonArray();
            gameEvents = new JsonArray();

            if (rest || farm != null) {
                levelEvents = new JsonArray();
                restockAtComposterEvent = null;
            }
            if (tradeSequence != null) {
                tradeSequence.draws = new JsonArray();
            }
            if (brownianShuffle != null) {
                brownianShuffle.draws = new JsonArray();
            }
        }

        private void observeLevelEvent(net.minecraft.network.protocol.game.ClientboundLevelEventPacket event) {
            var row = new JsonObject();
            row.addProperty("type", event.getType());
            row.addProperty("data", event.getData());
            row.add("position", blockVector(event.getPos()));
            levelEvents.add(row);
            listener.order.add("levelEvent:" + event.getType());
            if (farm != null) {
                farm.emit("levelEvent:" + (levelEvents.size() - 1));
            }

            if (event.getType() == 1500 && dispatchingVillager != null) {
                var worker = dispatchingVillager;
                restockAtComposterEvent = new JsonObject();
                restockAtComposterEvent.addProperty("actor", worker.getId());
                restockAtComposterEvent.addProperty("restocksToday", (Number)get(worker, "numberOfRestocksToday"));
                if (get(worker, "offers") instanceof MerchantOffers offers) {
                    var uses = new JsonArray();
                    offers.forEach(offer -> uses.add(offer.getUses()));
                    restockAtComposterEvent.add("uses", uses);
                }
            }
        }

        private JsonObject brownianProbes() {
            var mob = actors.getFirst().mob;
            var row = new JsonObject();
            row.addProperty("bodyClear", level.noCollision(mob));
            var candidates = new JsonArray();
            for (var entry : input.getAsJsonArray("brownianProbes")) {
                var pos = blockPosition(entry.getAsJsonArray());
                var candidate = new JsonObject();
                candidate.add("pos", blockVector(pos));
                candidate.addProperty("seesSky", level.canSeeSky(pos));
                candidate.addProperty("standable", level.loadedAndEntityCanStandOn(pos, mob));
                candidates.add(candidate);
            }

            row.add("candidates", candidates);
            return row;
        }

        private JsonObject snapshot() {
            var row = actorSnapshot(actors.getFirst());
            var additional = new JsonArray();
            for (int index = 1; index < actors.size(); index++) {
                additional.add(actorSnapshot(actors.get(index)));
            }

            row.add("actors", additional);
            row.add("pois", poiSnapshot());
            if (remoteLevel != null) {
                row.add("remoteHome", remoteHomeSnapshot());
            }

            if (input.has("graphSections")) {
                var distances = new JsonArray();
                for (var entry : input.getAsJsonArray("graphSections")) {
                    var section = blockPosition(entry.getAsJsonArray());
                    var location = SectionPos.of(section.getX(), section.getY(), section.getZ());
                    distances.add(casePoi.sectionsToVillage(location));
                }

                row.add("graphDistances", distances);
            }

            row.add("levelDraws", levelRandom.draws);
            row.addProperty("nextLevel", levelRandom.peek());
            row.add("soundDraws", soundRandom.draws);
            row.add("sounds", listener.sounds);
            row.add("events", listener.events);
            if (rest || farm != null) {
                row.add("levelEvents", levelEvents);
                if (restockAtComposterEvent != null) {
                    row.add("restockAtComposterEvent", restockAtComposterEvent);
                }
            }
            if (tradeSequence != null) {
                row.add("tradeSequenceDraws", tradeSequence.draws);
            }
            if (brownianShuffle != null) {
                row.add("brownianDraws", brownianShuffle.draws);
            }
            row.add("gameEvents", gameEvents);
            row.add("emissionOrder", listener.order);
            if (farm != null) {
                farm.snapshot(row);
            }
            if (trade != null) {
                trade.snapshot(row);
            }
            return row;
        }

        private JsonArray poiSnapshot() {
            var result = new JsonArray();
            var manager = level.getPoiManager();
            for (var pos : watched) {
                var row = new JsonObject();
                row.add("pos", blockVector(pos));
                var state = level.getBlockState(pos);
                row.addProperty("block", state.toString());
                if (state.hasProperty(BedBlock.OCCUPIED)) {
                    row.addProperty("bedOccupied", state.getValue(BedBlock.OCCUPIED));
                }

                var record = manager.getDebugPoiInfo(pos);
                if (record != null) {
                    row.addProperty("type", record.poiType().getRegisteredName());
                    row.addProperty("capacity", record.poiType().value().maxTickets());
                    row.addProperty("freeTickets", record.freeTicketCount());
                }

                var section = SectionPos.of(pos);
                row.addProperty("sectionsToVillage", manager.sectionsToVillage(section));
                row.addProperty("adjacentSectionsToVillage", manager.sectionsToVillage(SectionPos.of(
                    section.x(), section.y(), section.z() + 1)));
                result.add(row);
            }

            return result;
        }

        private JsonObject remoteHomeSnapshot() {
            var row = globalPosition(GlobalPos.of(remoteLevel.dimension(), remoteHomePos));
            var record = remoteLevel.getPoiManager().getDebugPoiInfo(remoteHomePos);
            if (record != null) {
                row.addProperty("type", record.poiType().getRegisteredName());
                row.addProperty("capacity", record.poiType().value().maxTickets());
                row.addProperty("freeTickets", record.freeTicketCount());
            }

            return row;
        }

        private JsonObject actorSnapshot(VillagerActor actor) {
            var mob = actor.mob;
            var row = observe(mob, player);
            row.addProperty("id", mob.getId());
            row.addProperty("tickCount", mob.tickCount);

            row.addProperty("age", mob.getAge());
            row.addProperty("xp", mob.getVillagerXp());
            row.addProperty("villagerType", mob.getVillagerData().type().getRegisteredName());
            row.addProperty("profession", mob.getVillagerData().profession().getRegisteredName());
            row.addProperty("villagerLevel", mob.getVillagerData().level());

            row.addProperty("pose", mob.getPose().name());
            row.addProperty("removalReason", mob.isRemoved() ? mob.getRemovalReason().name() : null);

            row.add("brain", brainSnapshot(mob));
            if (rest || farm != null && get(mob, "offers") instanceof MerchantOffers offers && !offers.isEmpty()) {
                addRestSnapshot(row, actor);
            }
            if (farm != null) {
                farm.actorSnapshot(row, mob);
            }
            if (trade != null) {
                trade.actorSnapshot(row, mob);
            }
            if (input.has("watchJobRetry") && input.get("watchJobRetry").getAsBoolean()) {
                row.add("jobRetry", jobRetrySnapshot(mob));
            }

            row.add("mobDraws", actor.random.draws);
            row.addProperty("actionMobDraws", actor.actionMobDraws);
            row.addProperty("nextMob", actor.random.peek());
            var gates = new JsonArray();
            for (var gate : actor.frameGates) {
                gates.add(gate.observe());
            }

            row.add("gates", gates);
            return row;
        }

        private JsonArray sleepSnapshots() {
            var snapshots = new JsonArray();
            for (var actor : actors) {
                var row = new JsonObject();
                row.addProperty("id", actor.id);
                addSleepSnapshot(row, actor.mob);
                snapshots.add(row);
            }
            return snapshots;
        }

        private static void addSleepSnapshot(JsonObject row, Villager mob) {
            row.add("sleepingPos", mob.getSleepingPos().map(VillagerPoiCapture::blockVector).orElse(null));
            var box = mob.getBoundingBox();
            var bounds = new JsonArray();
            bounds.add(vector(box.minX, box.minY, box.minZ));
            bounds.add(vector(box.maxX, box.maxY, box.maxZ));
            row.add("boundingBox", bounds);
        }

        private void addRestSnapshot(JsonObject row, VillagerActor actor) {
            var mob = actor.mob;
            addSleepSnapshot(row, mob);
            var nativeOffers = get(mob, "offers");
            if (tradeSequence != null) {
                JsonElement projection = JsonNull.INSTANCE;
                if (nativeOffers instanceof MerchantOffers offers) {
                    var ops = level.registryAccess()
                        .createSerializationContext(com.mojang.serialization.JsonOps.INSTANCE);
                    projection = MerchantOffers.CODEC.encodeStart(ops, offers).getOrThrow();
                }
                row.add("generatedOffers", projection);
            }

            if (nativeOffers instanceof MerchantOffers offers) {
                var values = new JsonArray();
                for (var offer : offers) {
                    var value = new JsonObject();
                    value.addProperty("uses", offer.getUses());
                    value.addProperty("maxUses", offer.getMaxUses());
                    value.addProperty("demand", offer.getDemand());
                    values.add(value);
                }
                row.add("offers", values);
                row.addProperty("lastRestock", (Number)get(mob, "lastRestockGameTime"));
                row.addProperty("restocksToday", (Number)get(mob, "numberOfRestocksToday"));
                row.addProperty("lastRestockCheckDay", (Number)get(mob, "lastRestockCheckDay"));
                for (var gate : actor.gates) {
                    for (var child : gate.random().initialGateOrder) {
                        var nativeChild = child instanceof FarmControl<?> trace ? trace.delegate() : child;
                        if (nativeChild instanceof WorkAtPoi work) {
                            row.addProperty("lastWorkCheck", (Number)get(work, "lastCheck"));
                        }
                    }
                }
            }

            if (input.has("watchBedJump") && input.get("watchBedJump").getAsBoolean()) {
                var jumps = new JsonObject();
                for (var gate : actor.gates) {
                    for (var child : gate.random().initialGateOrder) {
                        if (child instanceof JumpOnBed jump && jump.getStatus() == Behavior.Status.RUNNING) {
                            var value = new JsonObject();
                            value.add("bed", blockVector((BlockPos)get(jump, "targetBed")));
                            value.addProperty("reachTicks", (Number)get(jump, "remainingTimeToReachBed"));
                            value.addProperty("jumps", (Number)get(jump, "remainingJumps"));
                            value.addProperty("cooldown", (Number)get(jump, "remainingCooldownUntilNextJump"));
                            jumps.add(gate.id(), value);
                        }
                    }
                }
                row.add("bedJump", jumps);
            }
        }

        private static JsonObject jobRetrySnapshot(Villager mob) {
            var priorities = (Map<?, ?>)get(mob.getBrain(), "availableBehaviorsByPriority");
            var packages = (Map<?, ?>)priorities.get(6);
            var core = (Set<?>)packages.get(net.minecraft.world.entity.schedule.Activity.CORE);

            var pending = new java.util.ArrayDeque<Object>();
            pending.add(core.iterator().next());
            var visited = Collections.newSetFromMap(new IdentityHashMap<Object, Boolean>());

            org.apache.commons.lang3.mutable.MutableLong nextScan = null;
            it.unimi.dsi.fastutil.longs.Long2ObjectMap<?> retries = null;
            while (!pending.isEmpty() && (nextScan == null || retries == null)) {
                var object = pending.remove();

                if (object instanceof org.apache.commons.lang3.mutable.MutableLong time) {
                    nextScan = time;
                } else if (object instanceof it.unimi.dsi.fastutil.longs.Long2ObjectMap<?> markers) {
                    retries = markers;
                } else if (visited.add(object)
                    && object.getClass().getName().startsWith("net.minecraft.world.entity.ai.behavior.")) {
                    enqueueBehaviorFields(object, pending);
                }
            }

            if (nextScan == null || retries == null) {
                throw new IllegalStateException("Could not find the villager job acquisition clock and retry markers");
            }

            var row = new JsonObject();
            row.addProperty("nextScan", nextScan.longValue());
            var markers = new JsonArray();
            for (var entry : retries.long2ObjectEntrySet()) {
                var marker = entry.getValue();
                var state = new JsonObject();
                state.add("pos", blockVector(BlockPos.of(entry.getLongKey())));
                state.addProperty("previous", (Number)get(marker, "previousAttemptTimestamp"));
                state.addProperty("next", (Number)get(marker, "nextScheduledAttemptTimestamp"));
                state.addProperty("delay", (Number)get(marker, "currentDelay"));
                markers.add(state);
            }

            row.add("markers", markers);
            return row;
        }

        private static void enqueueBehaviorFields(Object object, java.util.ArrayDeque<Object> pending) {
            for (var field : object.getClass().getDeclaredFields()) {
                if (java.lang.reflect.Modifier.isStatic(field.getModifiers()) || field.getType().isPrimitive()) {
                    continue;
                }

                try {
                    field.setAccessible(true);
                    var value = field.get(object);
                    if (value != null) {
                        pending.add(value);
                    }
                } catch (IllegalAccessException error) {
                    throw new IllegalStateException("Could not read native behavior capture " + field, error);
                }
            }
        }

        private static JsonObject brainSnapshot(Villager mob) {
            var brain = mob.getBrain();
            var row = BrainMobTicks.observeBrain(brain, MEMORIES);
            var memories = row.getAsJsonObject("memories");
            for (var key : POSITIONS) {
                WorldMobTicks.AllayCapture.memory(memories, brain, key, VillagerPoiCapture::globalPosition);
            }

            WorldMobTicks.AllayCapture.memory(memories, brain, MemoryModuleType.NEAREST_BED,
                VillagerPoiCapture::blockVector);
            WorldMobTicks.AllayCapture.memory(memories, brain, MemoryModuleType.SECONDARY_JOB_SITE, positions -> {
                var values = new JsonArray();
                positions.forEach(position -> values.add(globalPosition(position)));
                return values;
            });

            WorldMobTicks.AllayCapture.memory(memories, brain, MemoryModuleType.DOORS_TO_CLOSE, doors -> {
                var values = new JsonArray();
                doors.stream().map(VillagerPoiCapture::globalPosition)
                    .sorted(java.util.Comparator.comparing(JsonObject::toString)).forEach(values::add);
                return values;
            });

            var sensors = new JsonObject();
            var instances = (Map<?, ?>)get(brain, "sensors");
            for (var entry : instances.entrySet()) {
                var type = (net.minecraft.world.entity.ai.sensing.SensorType<?>)entry.getKey();
                sensors.addProperty(BuiltInRegistries.SENSOR_TYPE.getKey(type).toString(),
                    (Number)get(entry.getValue(), "timeToTick"));
            }

            row.add("sensors", sensors);
            return row;
        }

        private static JsonObject globalPosition(GlobalPos position) {
            var result = new JsonObject();
            result.addProperty("dimension", position.dimension().identifier().toString());
            result.add("pos", blockVector(position.pos()));
            return result;
        }

        private static BlockPos blockPosition(JsonArray position) {
            return new BlockPos(position.get(0).getAsInt(), position.get(1).getAsInt(), position.get(2).getAsInt());
        }

        private static JsonArray blockVector(BlockPos position) {
            return vector(position.getX(), position.getY(), position.getZ());
        }

        private static final class JobBatchTrace extends PoiManager {
            private final Holder<PoiType> farmer = PoiTypes.forState(Blocks.COMPOSTER.defaultBlockState())
                .orElseThrow();
            private final List<BlockPos> checked = new ArrayList<>();
            private final List<Pair<Holder<PoiType>, BlockPos>> batch = new ArrayList<>();

            private JobBatchTrace(RegionStorageInfo info, Path directory, ServerLevel level) {
                super(info, directory, server.getFixerUpper(), false, level.registryAccess(), server, level);
            }

            @Override
            public Stream<Pair<Holder<PoiType>, BlockPos>> findAllClosestFirstWithType(
                Predicate<Holder<PoiType>> type, Predicate<BlockPos> filter, BlockPos origin, int radius,
                Occupancy occupancy) {
                if (!type.test(farmer)) {
                    return super.findAllClosestFirstWithType(type, filter, origin, radius, occupancy);
                }

                return super.findAllClosestFirstWithType(type, pos -> {
                    checked.add(pos);
                    return filter.test(pos);
                }, origin, radius, occupancy).peek(batch::add);
            }

            private void clear() {
                checked.clear();
                batch.clear();
            }

            private JsonObject observe() {
                var row = new JsonObject();
                row.add("checked", positions(checked.stream()));
                row.add("batch", positions(batch.stream().map(Pair::getSecond)));
                // The job predicate accepts every limited pair. Iterate the same collector over the observed pairs.
                var pairs = batch.stream().collect(Collectors.toSet());
                row.add("failureOrder", positions(pairs.stream().map(Pair::getSecond)));
                return row;
            }

            private static JsonArray positions(Stream<BlockPos> positions) {
                var result = new JsonArray();
                positions.forEach(pos -> result.add(blockVector(pos)));
                return result;
            }
        }

        @Override
        public PositionSource getListenerSource() {
            return LISTENER_POSITION;
        }

        @Override
        public int getListenerRadius() {
            return 48;
        }

        @Override
        public boolean handleGameEvent(ServerLevel level, Holder<GameEvent> event, GameEvent.Context context,
            Vec3 position) {
            var row = new JsonObject();
            row.addProperty("id", event.getRegisteredName());
            row.add("position", BrainMobTicks.value(position));
            var source = context.sourceEntity();
            row.addProperty("source", source == null ? null : source.getId());
            var state = context.affectedState();
            row.addProperty("block", state == null ? null : state.toString());
            if (rest && event.is(GameEvent.BLOCK_CLOSE) && source instanceof Villager villager) {
                row.addProperty("sourcePose", villager.getPose().name());
            }

            listener.order.add("gameEvent:" + gameEvents.size());
            if (farm != null) {
                farm.emit("gameEvent:" + gameEvents.size());
            }
            gameEvents.add(row);
            return true;
        }

        private record VillagerGate(String id, TickRandom random) {
            private JsonObject observe() {
                var row = WorldMobTicks.observeGate(random);
                row.addProperty("id", id);
                boolean shuffled = !random.draws.isEmpty();
                var order = new JsonArray();
                var running = new JsonArray();
                var runningNames = new JsonArray();
                for (var child : random.gateChildren) {
                    var behavior = (net.minecraft.world.entity.ai.behavior.BehaviorControl<?>)child;
                    int index = random.initialGateOrder.indexOf(child);
                    if (shuffled) {
                        order.add(index);
                    }

                    if (behavior.getStatus() == Behavior.Status.RUNNING) {
                        running.add(index);
                        runningNames.add(behavior instanceof FarmControl<?> trace
                            ? trace.delegate().getClass().getSimpleName()
                            : behavior.getClass().getSimpleName());
                    }
                }

                if (shuffled) {
                    row.add("order", order);
                }

                if (!running.isEmpty()) {
                    row.add("running", running);
                    row.add("runningChildren", runningNames);
                }

                return row;
            }
        }

        /** The farm cases add loose item ticks and trace the native WORK and wanted-item controls in place. */
        private static final class FarmTrace implements AutoCloseable {
            private static final StackWalker STACK = StackWalker.getInstance();
            private static final Set<String> DRAW_SITES = Set.of(
                "HarvestFarmland", "UseBonemeal", "WorkAtPoi", "StrollToPoiList", "ComposterBlock", "CropBlock",
                "Block", "BoneMealItem");

            private final VillagerPoiCapture capture;
            private final ServerLevel level;
            private final boolean originalMobGriefing;
            private final Set<?> originalSequences;
            private final List<TradeSequenceTrace> loot = new ArrayList<>();

            private List<JsonArray> timeline = new ArrayList<>();
            private JsonArray takes = new JsonArray();
            private JsonArray itemDispatch = new JsonArray();
            private String starting;

            FarmTrace(VillagerPoiCapture capture) {
                this.capture = capture;
                level = capture.level;
                originalMobGriefing = level.getGameRules().get(GameRules.MOB_GRIEFING);
                originalSequences = Set.copyOf(sequenceKeys());
            }

            private static Set<?> sequenceKeys() {
                var sequences = (Map<?, ?>)get(server.getRandomSequences(), "sequences");
                return sequences.keySet();
            }

            void open(JsonObject root) {
                boolean mobGriefing = !capture.input.has("mobGriefing")
                    || capture.input.get("mobGriefing").getAsBoolean();
                level.getGameRules().set(GameRules.MOB_GRIEFING, mobGriefing, server);

                var tables = capture.input.getAsJsonArray("lootTables");
                if (tables != null) {
                    long seed = root.get("lootSeed").getAsLong();
                    for (var entry : tables) {
                        loot.add(new TradeSequenceTrace(Identifier.parse(entry.getAsString()), seed));
                    }
                }
            }

            @Override
            public void close() {
                loot.forEach(TradeSequenceTrace::close);
                level.getGameRules().set(GameRules.MOB_GRIEFING, originalMobGriefing, server);

                var unseeded = new java.util.HashSet<>(sequenceKeys());
                unseeded.removeAll(originalSequences);
                if (!unseeded.isEmpty()) {
                    throw new IllegalStateException("Farm case used undeclared random sequences: " + unseeded);
                }
            }

            void beginRow() {
                timeline = new ArrayList<>();
                takes = new JsonArray();
                itemDispatch = new JsonArray();
                for (var sequence : loot) {
                    sequence.draws = new JsonArray();
                }
            }

            void draw(String stream, JsonElement draw) {
                var entry = new JsonArray();
                entry.add("draw");
                entry.add(stream);
                entry.add(draw);

                if (stream.equals("level")) {
                    var site = STACK.walk(frames -> frames
                        .filter(frame -> isDrawSite(simpleName(frame.getClassName())))
                        .findFirst());
                    site.ifPresent(frame -> entry.add(simpleName(frame.getClassName()) + "." + frame.getMethodName()));

                    if (capture.trade != null && site.isEmpty() && starting != null) {
                        entry.add(starting + ".start");
                    }
                }

                timeline.add(entry);
            }

            private boolean isDrawSite(String className) {
                return DRAW_SITES.contains(className)
                    || capture.trade != null && TradeTrace.DRAW_SITES.contains(className);
            }

            private static String simpleName(String className) {
                return className.substring(className.lastIndexOf('.') + 1);
            }

            void emit(String emission) {
                var entry = new JsonArray();
                entry.add("emit");
                entry.add(emission);
                timeline.add(entry);
            }

            void observeTake(net.minecraft.network.protocol.game.ClientboundTakeItemEntityPacket packet) {
                var take = new JsonArray();
                take.add(packet.getItemId());
                take.add(packet.getPlayerId());
                take.add(packet.getAmount());

                emit("takeItem:" + takes.size());
                takes.add(take);
            }

            void recordDispatch(String kind, Entity entity) {
                var entry = new JsonArray();
                entry.add("dispatch");
                entry.add(kind);
                entry.add(entity.getId());
                timeline.add(entry);
            }

            void setupActor(Villager mob, JsonObject spec) {
                if (spec.has("inventory")) {
                    for (var entry : spec.getAsJsonArray("inventory")) {
                        var slot = entry.getAsJsonObject();
                        mob.getInventory().setItem(slot.get("slot").getAsInt(), readStack(slot));
                    }
                }

                // Supply offers so the work-site cases isolate the inventory from lazy trade generation.
                var offers = spec.getAsJsonArray("offers");
                if (offers != null) {
                    installOffers(mob, offers);
                }
            }

            void dropInitialItems() {
                var items = capture.input.getAsJsonArray("items");
                if (items != null) {
                    for (var entry : items) {
                        drop(entry.getAsJsonObject());
                    }
                }
            }

            private static ItemStack readStack(JsonObject spec) {
                var key = Identifier.parse(spec.get("item").getAsString());
                var item = BuiltInRegistries.ITEM.getValue(key);
                if (item == null || item == Items.AIR) {
                    throw new IllegalArgumentException("Unknown farm item " + key);
                }
                return new ItemStack(item, spec.get("count").getAsInt());
            }

            private void drop(JsonObject spec) {
                var position = BreezeCapture.point(spec.getAsJsonArray("position"));
                var stack = readStack(spec);
                var item = new ItemEntity(level, position.x, position.y, position.z, stack, 0.0, 0.0, 0.0);

                item.setId(spec.get("id").getAsInt());
                if (spec.has("pickupDelay")) {
                    item.setPickUpDelay(spec.get("pickupDelay").getAsInt());
                }

                if (!level.addFreshEntity(item)) {
                    throw new IllegalStateException("Could not add farm item " + item.getId());
                }
            }

            boolean apply(String kind, JsonObject action) {
                switch (kind) {
                    case "secondary_memory" -> {
                        var actor = actor(action);
                        var sites = new ArrayList<GlobalPos>();
                        for (var entry : action.getAsJsonArray("sites")) {
                            var site = entry.getAsJsonObject();
                            var key = Identifier.parse(site.get("dimension").getAsString());
                            var dimension = ResourceKey.create(Registries.DIMENSION, key);
                            var pos = blockPosition(site.getAsJsonArray("pos"));
                            sites.add(GlobalPos.of(dimension, pos));
                        }

                        actor.getBrain().setMemory(MemoryModuleType.SECONDARY_JOB_SITE, sites);
                    }
                    case "item_cooldown" -> {
                        var brain = actor(action).getBrain();
                        int ttl = action.get("ttl").getAsInt();
                        brain.setMemoryWithExpiry(MemoryModuleType.ITEM_PICKUP_COOLDOWN_TICKS, ttl, ttl);
                    }
                    case "clear_targets" -> {
                        var brain = actor(action).getBrain();
                        brain.eraseMemory(MemoryModuleType.LOOK_TARGET);
                        brain.eraseMemory(MemoryModuleType.WALK_TARGET);
                    }
                    default -> {
                        return false;
                    }
                }
                return true;
            }

            private Villager actor(JsonObject action) {
                int id = action.get("actor").getAsInt();
                return capture.actors.stream().filter(actor -> actor.id == id).findFirst().orElseThrow().mob;
            }

            void tickItem(ItemEntity item) {
                if (capture.previousEntities.contains(item) || item.isRemoved() || item.isPassenger()) {
                    return;
                }

                item.checkDespawn();

                itemDispatch.add(item.getId());
                recordDispatch("item", item);

                level.tickNonPassenger(item);
            }

            void snapshot(JsonObject row) {
                var items = new ArrayList<ItemEntity>();
                for (var entity : level.getAllEntities()) {
                    if (entity instanceof ItemEntity item && !capture.previousEntities.contains(item)) {
                        items.add(item);
                    }
                }

                items.sort(java.util.Comparator.comparingInt(Entity::getId));

                var ground = new JsonArray();
                for (var item : items) {
                    var entry = new JsonObject();
                    entry.addProperty("id", item.getId());
                    entry.add("stack", stack(item.getItem()));
                    entry.add("position", BrainMobTicks.value(item.position()));
                    entry.add("motion", BrainMobTicks.value(item.getDeltaMovement()));
                    entry.addProperty("pickupDelay", (Number)get(item, "pickupDelay"));
                    entry.addProperty("age", item.getAge());
                    ground.add(entry);
                }

                var ordered = new JsonArray();
                timeline.forEach(ordered::add);
                row.add("farmTimeline", ordered);
                row.add("items", ground);
                row.add("itemTakes", takes);
                row.add("itemDispatch", itemDispatch);
            }

            void actorSnapshot(JsonObject row, Villager mob) {
                var inventory = new JsonArray();
                mob.getInventory().getItems().forEach(item -> inventory.add(stack(item)));
                row.add("inventory", inventory);
                row.add("mainHand", stack(mob.getMainHandItem()));

                var memories = row.getAsJsonObject("brain").getAsJsonObject("memories");
                var cooldown = MemoryModuleType.ITEM_PICKUP_COOLDOWN_TICKS;
                memories.add("minecraft:item_pickup_cooldown_ticks", BrainMobTicks.memory(mob.getBrain(), cooldown));
            }

            private static JsonElement stack(ItemStack item) {
                if (item.isEmpty()) {
                    return JsonNull.INSTANCE;
                }
                var result = new JsonObject();
                result.addProperty("item", BuiltInRegistries.ITEM.getKey(item.getItem()).toString());
                result.addProperty("count", item.getCount());
                return result;
            }

            @SuppressWarnings("unchecked")
            void installControls(Villager mob) {
                var brain = mob.getBrain();
                var packages = (Map<Integer, Map<Activity,
                    Set<BehaviorControl<? super Villager>>>>)get(brain, "availableBehaviorsByPriority");
                var core = packages.get(5).get(Activity.CORE);
                var coreControls = new ArrayList<>(core);
                coreControls.replaceAll(control -> {
                    if (control.getRequiredMemories().contains(MemoryModuleType.NEAREST_VISIBLE_WANTED_ITEM)) {
                        return new FarmControl<>(this, "go_to_wanted_item", control);
                    }
                    return control;
                });

                core.clear();
                core.addAll(coreControls);

                var work = packages.get(5).get(Activity.WORK);
                if (work == null) {
                    return;
                }
                for (var control : work) {
                    if (control instanceof GateBehavior<?> gate) {
                        instrumentWorkGate(gate);
                    }
                }
            }

            @SuppressWarnings("unchecked")
            private void instrumentWorkGate(GateBehavior<?> gate) {
                var children = (ShufflingList<?>)get(gate, "behaviors");
                var entries = (List<ShufflingList.WeightedEntry<BehaviorControl<? super Villager>>>)
                    get(children, "entries");

                for (var entry : entries) {
                    var control = entry.getData();
                    String name = switch (control.getClass().getSimpleName()) {
                        case "HarvestFarmland" -> "harvest_farmland";
                        case "UseBonemeal" -> "use_bonemeal";
                        case "WorkAtComposter" -> "work_at_composter";
                        default -> null;
                    };
                    if (control.getRequiredMemories().contains(MemoryModuleType.SECONDARY_JOB_SITE)
                        && control.getRequiredMemories().contains(MemoryModuleType.JOB_SITE)) {
                        name = "stroll_to_secondary_job_site";
                    }

                    if (name != null) {
                        set(entry, "data", new FarmControl<>(this, name, control));
                    }
                }
            }

            void transition(int index, LivingEntity mob, String name, String phase) {
                var entry = new JsonArray();
                entry.add(phase);
                entry.add(name);
                entry.add(mob.getId());
                timeline.add(index, entry);
            }
        }

        /** The trade cases add a customer, the villagers' gossip and the trade controls to the farm trace. */
        private static final class TradeTrace {
            private static final Set<String> DRAW_SITES = Set.of(
                "SocializeAtBell", "StrollAroundPoi", "SetWalkTargetFromBlockMemory");
            private static final Map<String, String> CONTROLS = Map.of(
                "LookAndFollowTradingPlayerSink", "look_and_follow_trading_player_sink",
                "ShowTradesToPlayer", "show_trades_to_player",
                "TradeWithVillager", "trade_with_villager");

            private final VillagerPoiCapture capture;
            private JsonArray offerPackets = new JsonArray();

            TradeTrace(VillagerPoiCapture capture) {
                this.capture = capture;
            }

            void beginRow() {
                offerPackets = new JsonArray();
            }

            /** A case's quietRows [first, last] keep only what a long unchanged stretch needs to be compared. */
            boolean isQuiet(int tick) {
                var range = capture.input.getAsJsonArray("quietRows");
                return range != null && tick >= range.get(0).getAsInt() && tick <= range.get(1).getAsInt();
            }

            static JsonObject quietRow(JsonObject row) {
                var quiet = new JsonObject();
                for (var key : List.of("tick", "position", "mainHand", "nextMob", "nextLevel", "farmTimeline")) {
                    quiet.add(key, row.get(key));
                }

                // The timeline names each game event by its index in this list.
                var gameEvents = row.getAsJsonArray("gameEvents");
                if (!gameEvents.isEmpty()) {
                    quiet.add("gameEvents", gameEvents);
                }

                return quiet;
            }

            void setupCustomer() {
                var spec = capture.input.getAsJsonObject("customer");
                if (spec == null) {
                    return;
                }

                var customer = capture.player;
                customer.setGameMode(net.minecraft.world.level.GameType.SURVIVAL);
                customer.snapTo(BreezeCapture.point(spec.getAsJsonArray("position")), 0, 0);

                hold(spec);
                if (spec.has("heroAmplifier")) {
                    int amplifier = spec.get("heroAmplifier").getAsInt();
                    customer.addEffect(new MobEffectInstance(MobEffects.HERO_OF_THE_VILLAGE, 6000, amplifier));
                }
            }

            private void hold(JsonObject spec) {
                var stack = spec.has("item") ? FarmTrace.readStack(spec) : ItemStack.EMPTY;
                capture.player.setItemInHand(InteractionHand.MAIN_HAND, stack);
            }

            void setupActor(Villager mob, JsonObject spec) {
                var gossips = spec.getAsJsonArray("gossips");
                if (gossips != null) {
                    for (var entry : gossips) {
                        var gossip = entry.getAsJsonObject();
                        var target = new UUID(0, gossip.get("target").getAsLong());
                        var type = gossipType(gossip.get("type").getAsString());
                        mob.getGossips().add(target, type, gossip.get("value").getAsInt());
                    }
                }

                if (spec.has("lastGossipDecay")) {
                    set(mob, "lastGossipDecayTime", spec.get("lastGossipDecay").getAsLong());
                }
            }

            private static net.minecraft.world.entity.ai.gossip.GossipType gossipType(String name) {
                for (var type : net.minecraft.world.entity.ai.gossip.GossipType.values()) {
                    if (type.getSerializedName().equals(name)) {
                        return type;
                    }
                }
                throw new IllegalArgumentException("Unknown gossip type " + name);
            }

            void installControls(Villager mob) {
                var packages = (Map<?, ?>)get(mob.getBrain(), "availableBehaviorsByPriority");
                for (var priority : packages.values()) {
                    for (var controls : ((Map<?, ?>)priority).values()) {
                        wrapControls((Set<?>)controls);
                    }
                }
            }

            @SuppressWarnings("unchecked")
            private void wrapControls(Set<?> packageControls) {
                var controls = (Set<BehaviorControl<? super Villager>>)packageControls;
                var ordered = new ArrayList<>(controls);
                ordered.replaceAll(this::wrap);

                for (var control : ordered) {
                    if (control instanceof GateBehavior<?> gate) {
                        wrapChildren(gate);
                    }
                }

                controls.clear();
                controls.addAll(ordered);
            }

            @SuppressWarnings("unchecked")
            private void wrapChildren(GateBehavior<?> gate) {
                var children = (ShufflingList<?>)get(gate, "behaviors");
                var entries = (List<ShufflingList.WeightedEntry<BehaviorControl<? super Villager>>>)
                    get(children, "entries");

                for (var entry : entries) {
                    set(entry, "data", wrap(entry.getData()));
                }
            }

            private BehaviorControl<? super Villager> wrap(BehaviorControl<? super Villager> control) {
                var name = CONTROLS.get(control.getClass().getSimpleName());
                return name == null ? control : new FarmControl<>(capture.farm, name, control);
            }

            /** MEET's shuffled one-shots sit in captured lambdas, below the behavior the brain holds. */
            private static ShufflingList<?> findTriggerList(Object behavior) {
                var pending = new java.util.ArrayDeque<Object>();
                var visited = Collections.newSetFromMap(new IdentityHashMap<Object, Boolean>());
                pending.add(behavior);

                while (!pending.isEmpty()) {
                    var value = pending.remove();
                    if (value instanceof ShufflingList<?> list) {
                        return list;
                    }

                    for (var child : behaviorFields(value)) {
                        if (visited.add(child)) {
                            pending.add(child);
                        }
                    }
                }

                return null;
            }

            private static List<Object> behaviorFields(Object value) {
                var children = new ArrayList<Object>();
                for (var field : value.getClass().getDeclaredFields()) {
                    if (field.getType().isPrimitive() || java.lang.reflect.Modifier.isStatic(field.getModifiers())) {
                        continue;
                    }

                    try {
                        field.setAccessible(true);
                        var child = field.get(value);
                        if (child != null && !(child instanceof Enum<?>)
                            && child.getClass().getName().startsWith("net.minecraft.world.entity.ai.behavior.")) {
                            children.add(child);
                        }
                    } catch (IllegalAccessException error) {
                        throw new IllegalStateException("Cannot read behavior field " + field, error);
                    }
                }

                return children;
            }

            boolean apply(String kind, JsonObject action, JsonArray results) {
                var customer = capture.player;
                switch (kind) {
                    case "open_trade" -> results.add(openTrade(action));
                    case "close_menu" -> customer.closeContainer();
                    case "player_hold" -> hold(action);
                    case "player_move" -> {
                        customer.snapTo(BreezeCapture.point(action.getAsJsonArray("position")), 0, 0);
                    }
                    case "player_trade" -> results.add(completeTrade(action));
                    case "player_hurt" -> {
                        var source = capture.level.damageSources().playerAttack(customer);
                        capture.farm.actor(action).hurtServer(capture.level, source, action.get("amount").getAsFloat());
                    }
                    case "cure_reputation" -> {
                        var event = net.minecraft.world.entity.ai.village.ReputationEventType.ZOMBIE_VILLAGER_CURED;
                        capture.level.onReputationEvent(event, customer, capture.farm.actor(action));
                    }
                    case "interaction_target" -> {
                        var brain = capture.farm.actor(action).getBrain();
                        brain.setMemory(MemoryModuleType.INTERACTION_TARGET, target(action));
                    }
                    case "meeting_memory" -> {
                        var position = GlobalPos.of(capture.level.dimension(),
                            blockPosition(action.getAsJsonArray("pos")));
                        capture.farm.actor(action).getBrain().setMemory(MemoryModuleType.MEETING_POINT, position);
                    }
                    default -> {
                        return false;
                    }
                }
                return true;
            }

            private LivingEntity target(JsonObject action) {
                int id = action.get("target").getAsInt();
                if (id == capture.player.getId()) {
                    return capture.player;
                }

                return capture.actors.stream().filter(actor -> actor.id == id).findFirst().orElseThrow().mob;
            }

            private JsonObject openTrade(JsonObject action) {
                var mob = capture.farm.actor(action);
                var outcome = capture.player.interactOn(mob, InteractionHand.MAIN_HAND, Vec3.ZERO);

                var result = new JsonObject();
                result.addProperty("kind", "open_trade");
                result.addProperty("actor", mob.getId());
                result.addProperty("outcome", outcome.getClass().getSimpleName());
                result.addProperty("consumesAction", outcome.consumesAction());
                result.addProperty("menu", menuName());
                return result;
            }

            private JsonObject completeTrade(JsonObject action) {
                var menu = capture.player.containerMenu;
                menu.getSlot(0).set(FarmTrace.readStack(action));
                menu.clicked(2, 0, net.minecraft.world.inventory.ContainerInput.PICKUP, capture.player);

                var result = new JsonObject();
                result.addProperty("kind", "player_trade");
                result.add("carried", FarmTrace.stack(menu.getCarried()));
                result.add("payment", FarmTrace.stack(menu.getSlot(0).getItem()));
                return result;
            }

            private String menuName() {
                var menu = capture.player.containerMenu;
                return menu == capture.player.inventoryMenu ? null : menu.getClass().getSimpleName();
            }

            void tickPlayer() {
                var spec = capture.input.getAsJsonObject("customer");
                if (spec == null || !spec.has("ticks") || !spec.get("ticks").getAsBoolean()) {
                    return;
                }

                capture.farm.recordDispatch("player", capture.player);
                capture.level.tickNonPassenger(capture.player);
            }

            void observePacket(net.minecraft.network.protocol.Packet<?> packet) {
                if (packet instanceof net.minecraft.network.protocol.game.ClientboundMerchantOffersPacket offers) {
                    capture.farm.emit("merchantOffers:" + offerPackets.size());
                    offerPackets.add(prices(offers.getOffers()));
                } else if (packet instanceof net.minecraft.network.protocol.game.ClientboundOpenScreenPacket) {
                    capture.farm.emit("openScreen");
                } else if (packet instanceof net.minecraft.network.protocol.game.ClientboundContainerClosePacket) {
                    capture.farm.emit("closeScreen");
                }
            }

            /** Each offer's special price and the first cost's count after it. */
            private static JsonArray prices(MerchantOffers offers) {
                var values = new JsonArray();
                for (var offer : offers) {
                    var price = new JsonArray();
                    price.add(offer.getSpecialPriceDiff());
                    price.add(offer.getCostA().getCount());
                    values.add(price);
                }
                return values;
            }

            void snapshot(JsonObject row) {
                row.addProperty("menu", menuName());
                row.add("customerMainHand", FarmTrace.stack(capture.player.getMainHandItem()));
                row.add("customerPosition", BrainMobTicks.value(capture.player.position()));
                row.add("offerPackets", offerPackets);

                var orbs = experienceOrbs();
                if (!orbs.isEmpty()) {
                    row.add("experienceOrbs", orbs);
                }
            }

            /** Orbs are listed where they appeared: this capture does not tick them. */
            private JsonArray experienceOrbs() {
                var orbs = new JsonArray();
                for (var entity : capture.level.getAllEntities()) {
                    if (!(entity instanceof net.minecraft.world.entity.ExperienceOrb orb)
                        || capture.previousEntities.contains(orb)) {
                        continue;
                    }

                    var entry = new JsonObject();
                    entry.addProperty("value", orb.getValue());
                    entry.add("position", BrainMobTicks.value(orb.position()));
                    orbs.add(entry);
                }

                return orbs;
            }

            void actorSnapshot(JsonObject row, Villager mob) {
                row.add("gossips", gossips(mob));
                row.addProperty("reputation", mob.getPlayerReputation(capture.player));
                row.addProperty("lastGossip", (Number)get(mob, "lastGossipTime"));
                row.addProperty("lastGossipDecay", (Number)get(mob, "lastGossipDecayTime"));
                row.addProperty("unhappy", mob.getUnhappyCounter());

                var customer = mob.getTradingPlayer();
                row.addProperty("tradingPlayer", customer == null ? null : customer.getId());
                if (get(mob, "offers") instanceof MerchantOffers offers) {
                    row.add("prices", prices(offers));
                }
            }

            /** The saved list has the same unfixed order as the live one below. */
            private static JsonArray sortSavedGossips(JsonArray saved) {
                var entries = new ArrayList<>(saved.asList());
                entries.sort(java.util.Comparator
                    .comparing((JsonElement entry) -> entry.getAsJsonObject().get("Target").toString())
                    .thenComparing(entry -> entry.getAsJsonObject().get("Type").toString()));

                var sorted = new JsonArray();
                entries.forEach(sorted::add);
                return sorted;
            }

            /** Vanilla keeps no fixed order between the types, so the rows are sorted by target, then type. */
            private static JsonArray gossips(Villager mob) {
                var rows = new ArrayList<JsonArray>();
                mob.getGossips().getGossipEntries().forEach((target, values) -> {
                    values.forEach((type, value) -> {
                        var row = new JsonArray();
                        row.add(target.getLeastSignificantBits());
                        row.add(type.getSerializedName());
                        row.add(value);
                        rows.add(row);
                    });
                });

                rows.sort(java.util.Comparator
                    .comparingLong((JsonArray row) -> row.get(0).getAsLong())
                    .thenComparing(row -> row.get(1).getAsString()));

                var sorted = new JsonArray();
                rows.forEach(sorted::add);
                return sorted;
            }
        }

        private record FarmControl<E extends LivingEntity>(
            FarmTrace trace, String name, BehaviorControl<? super E> delegate) implements BehaviorControl<E> {
            @Override
            public Behavior.Status getStatus() {
                return delegate.getStatus();
            }

            @Override
            public Set<MemoryModuleType<?>> getRequiredMemories() {
                return delegate.getRequiredMemories();
            }

            @Override
            public boolean tryStart(ServerLevel level, E mob, long timestamp) {
                int index = trace.timeline.size();
                trace.starting = name;
                boolean started = delegate.tryStart(level, mob, timestamp);
                trace.starting = null;
                if (!started) {
                    return false;
                }

                trace.transition(index, mob, name, "start");
                return true;
            }

            @Override
            public void tickOrStop(ServerLevel level, E mob, long timestamp) {
                int index = trace.timeline.size();
                delegate.tickOrStop(level, mob, timestamp);
                if (getStatus() == Behavior.Status.STOPPED) {
                    trace.transition(index, mob, name, "stop");
                }
            }

            @Override
            public void doStop(ServerLevel level, E mob, long timestamp) {
                int index = trace.timeline.size();
                delegate.doStop(level, mob, timestamp);
                trace.transition(index, mob, name, "stop");
            }

            @Override
            public String debugString() {
                return delegate.debugString();
            }
        }

        private static final class VillagerActor {
            private final int id;
            private final TickRandom random;
            private final long gateSeed;
            private Villager mob;
            private Brain<?> seededBrain;
            private List<VillagerGate> gates;
            private List<VillagerGate> frameGates;
            private int actionMobDraws;

            private VillagerActor(int id, long seed, long gateSeed) {
                this.id = id;
                this.random = new TickRandom(seed);
                this.gateSeed = gateSeed;
            }

            @SuppressWarnings("unchecked")
            private void seedGates() {
                seededBrain = mob.getBrain();
                var farm = ACTIVE.get().farm;
                if (farm != null) {
                    farm.installControls(mob);
                }

                var trade = ACTIVE.get().trade;
                if (trade != null) {
                    trade.installControls(mob);
                }

                gates = new ArrayList<>();
                var byPriority = (Map<Integer, Map<net.minecraft.world.entity.schedule.Activity, Set<?>>>)get(
                    seededBrain, "availableBehaviorsByPriority");

                // PRE_RAID and RAID have shuffled one-shots too. This capture stays out of those packages.
                // Only the trade cases enter MEET, whose one-shots are seeded after the gates.
                for (var priority : byPriority.entrySet()) {
                    for (var activity : priority.getValue().entrySet()) {
                        int index = 0;
                        for (var behavior : activity.getValue()) {
                            if (behavior instanceof GateBehavior<?> gate) {
                                var random = new TickRandom(gateSeed + gates.size());
                                random.gateChildren = (ShufflingList<?>)get(gate, "behaviors");
                                random.initialGateOrder = random.gateChildren.stream().toList();
                                set(random.gateChildren, "random", random);

                                var id = priority.getKey() + ":" + activity.getKey().getName() + ":" + index;
                                if (farm != null) {
                                    random.farmStream = "gate:" + this.id + ":" + id;
                                }
                                gates.add(new VillagerGate(id, random));
                            }

                            index++;
                        }
                    }
                }

                if (trade != null && byPriority.get(2).containsKey(Activity.MEET)) {
                    seedMeetTrigger(byPriority.get(2).get(Activity.MEET));
                }

                frameGates = gates;
            }

            private void seedMeetTrigger(Set<?> controls) {
                var children = controls.stream()
                    .map(TradeTrace::findTriggerList)
                    .filter(java.util.Objects::nonNull)
                    .findFirst()
                    .orElseThrow();

                var id = "2:meet:trigger";
                var random = new TickRandom(gateSeed + gates.size());

                random.farmStream = "gate:" + this.id + ":" + id;
                random.gateChildren = children;
                random.initialGateOrder = children.stream().toList();
                set(children, "random", random);
                gates.add(new VillagerGate(id, random));
            }

            private void finishTick() {
                if (seededBrain != mob.getBrain()) {
                    // The old brain finishes this dispatch. Seed the replacement before its first tick.
                    var oldGates = gates;
                    seedGates();
                    frameGates = oldGates;
                } else {
                    frameGates = gates;
                }
            }
        }
    }

    /** Runs the Warden and its actors through the level's native entity dispatcher. */
    private static final class WardenCapture implements GameEventListener {
        private static final ThreadLocal<WardenCapture> ACTIVE = new ThreadLocal<>();

        private static final List<MemoryModuleType<?>> MEMORIES = List.of(
            MemoryModuleType.NEAREST_LIVING_ENTITIES, MemoryModuleType.NEAREST_VISIBLE_LIVING_ENTITIES,
            MemoryModuleType.NEAREST_PLAYERS, MemoryModuleType.NEAREST_VISIBLE_PLAYER,
            MemoryModuleType.NEAREST_VISIBLE_ATTACKABLE_PLAYER, MemoryModuleType.NEAREST_VISIBLE_ATTACKABLE_PLAYERS,
            MemoryModuleType.NEAREST_VISIBLE_NEMESIS, MemoryModuleType.NEAREST_ATTACKABLE,
            MemoryModuleType.ROAR_TARGET, MemoryModuleType.ATTACK_TARGET, MemoryModuleType.ATTACK_COOLING_DOWN,
            MemoryModuleType.WALK_TARGET, MemoryModuleType.LOOK_TARGET, MemoryModuleType.PATH,
            MemoryModuleType.CANT_REACH_WALK_TARGET_SINCE,
            MemoryModuleType.IS_EMERGING, MemoryModuleType.IS_SNIFFING, MemoryModuleType.DIG_COOLDOWN,
            MemoryModuleType.SNIFF_COOLDOWN, MemoryModuleType.ROAR_SOUND_DELAY, MemoryModuleType.ROAR_SOUND_COOLDOWN,
            MemoryModuleType.TOUCH_COOLDOWN, MemoryModuleType.VIBRATION_COOLDOWN, MemoryModuleType.RECENT_PROJECTILE,
            MemoryModuleType.SONIC_BOOM_COOLDOWN, MemoryModuleType.SONIC_BOOM_SOUND_DELAY,
            MemoryModuleType.SONIC_BOOM_SOUND_COOLDOWN
        );

        private static final List<String> SAVED_KEYS = List.of("Brain", "anger", "listener", "Pose",
            "PersistenceRequired");

        private static final java.lang.reflect.Method ITEM_USE_TICK =
            wardenMethod(LivingEntity.class, "updatingUsingItem");
        private static final java.lang.reflect.Method EQUIPMENT_TICK =
            wardenMethod(LivingEntity.class, "detectEquipmentUpdates");
        private static final java.lang.reflect.Method PASSENGER_TICK =
            wardenMethod(ServerLevel.class, "tickPassenger", Entity.class, Entity.class);
        private static final java.lang.reflect.Method UNSET_REMOVED =
            wardenMethod(Entity.class, "unsetRemoved");

        private final ServerLevel level;
        private final JsonObject input;

        private final TickRandom mobRandom;
        private final TickRandom levelRandom;
        private final WorldMobTicks.SoundSeedRandom soundRandom;
        private final long gateSeed;
        private final int id;
        private final int conversionDelay;

        private final List<ServerPlayer> players = new ArrayList<>();
        private final Map<Integer, Entity> actors = new LinkedHashMap<>();
        private final Set<Entity> previousEntities = Collections.newSetFromMap(new IdentityHashMap<>());
        private final Map<ChunkPos, Visibility> previousVisibility = new LinkedHashMap<>();
        private final PositionSource eventPosition = new BlockPositionSource(new BlockPos(0, 64, 0));

        private Warden warden;
        private TickRandom constructingRandom;
        private TickRandom gateRandom;

        private long projectileSeed;
        private long dropSeed;
        private JsonArray emissionOrder;

        private WardenCapture(ServerLevel level, JsonObject root, JsonObject input) {
            this.level = level;
            this.input = input;
            mobRandom = new TickRandom(input.get("seed").getAsLong());
            levelRandom = new TickRandom(input.get("levelSeed").getAsLong());
            soundRandom = new WorldMobTicks.SoundSeedRandom(root.get("soundSeed").getAsLong());
            gateSeed = input.get("gateSeed").getAsLong();
            id = root.get("entityId").getAsInt();
            var phase = input.has("angerConversionDelay") ? input : root;
            conversionDelay = phase.get("angerConversionDelay").getAsInt();
            projectileSeed = root.get("projectileSeed").getAsLong();
            dropSeed = root.get("actorSeed").getAsLong() + 100_000;
        }

        static void capture(ServerLevel level, JsonObject root, JsonObject input) {
            if (!PiglinCaptureAgent.installed()) {
                throw new IllegalStateException("Run CaptureMobAiTicks.ps1 with -Warden for Warden scenarios");
            }

            System.out.println("Capturing Warden ticks: " + input.get("name").getAsString());
            var capture = new WardenCapture(level, root, input);

            var originalRandom = get(level, "random");
            var originalSound = get(level, "soundSeedGenerator");
            var border = level.getWorldBorder();
            var originalBorderSize = border.getSize();
            var gameTime = level.getGameTime();
            var counter = (java.util.concurrent.atomic.AtomicInteger)WorldMobTicks.staticField(
                ServerLevel.class, "ENTITY_COUNTER");
            var originalId = counter.get();

            ACTIVE.set(capture);
            try {
                capture.run(root, counter);
            } finally {
                ACTIVE.remove();
                capture.close();

                if (input.has("borderSize")) {
                    border.setSize(originalBorderSize);
                }

                counter.set(originalId);
                setTime(level, gameTime);
                set(level, "random", originalRandom);
                set(level, "soundSeedGenerator", originalSound);
            }
        }

        private RandomSource entityRandom(EntityType<?> type) {
            if (constructingRandom != null) {
                return constructingRandom;
            }

            if (type == EntityTypes.ITEM || type == EntityTypes.EXPERIENCE_ORB) {
                return new TickRandom(dropSeed++);
            }

            throw new IllegalStateException("Unseeded Warden scenario entity " + type);
        }

        @SuppressWarnings("unchecked")
        private void openArena() {
            WorldMobTicks.buildArena(level, false);
            WorldMobTicks.buildBlocks(level, input);
            WorldMobTicks.buildFills(level, input);
            WorldMobTicks.settleLight(level);

            var manager = (PersistentEntitySectionManager<?>)get(level, "entityManager");
            var visibility = (it.unimi.dsi.fastutil.longs.Long2ObjectMap<Visibility>)get(manager, "chunkVisibility");
            for (var chunk : ARENA_CHUNKS) {
                previousVisibility.put(chunk, visibility.get(chunk.pack()));
                manager.updateChunkStatus(chunk, Visibility.TICKING);
            }

            level.getAllEntities().forEach(previousEntities::add);
        }

        private void close() {
            for (var player : players) {
                level.removePlayerImmediately(player, Entity.RemovalReason.DISCARDED);
                server.getPlayerList().getPlayers().remove(player);
            }

            if (warden != null) {
                warden.discard();
            }

            actors.values().forEach(Entity::discard);
            var manager = (PersistentEntitySectionManager<?>)get(level, "entityManager");
            previousVisibility.forEach(manager::updateChunkStatus);
        }

        private void run(JsonObject root, java.util.concurrent.atomic.AtomicInteger counter) {
            openArena();
            if (input.has("borderSize")) {
                level.getWorldBorder().setSize(input.get("borderSize").getAsDouble());
            }

            var start = root.get("startGameTime").getAsLong();
            setTime(level, start);
            set(level, "random", levelRandom);
            set(level, "soundSeedGenerator", soundRandom);
            addPlayers(root);

            var at = new BlockPos(0, 64, 0);
            var registry = level.getChunkAt(at).getListenerRegistry(SectionPos.blockToSectionCoord(at.getY()));
            registry.register(this);

            try {
                counter.set(id - 1);
                beginTrace();
                spawn();

                input.add("spawn", snapshot());
                input.add("spawnEmissions", emissionsFor(players.getFirst().getId()));
                input.add("spawnOtherEmissions", otherEmissions());

                input.add("constructionAndSpawnMobDraws", mobRandom.draws);
                input.add("spawnLevelDraws", levelRandom.draws.deepCopy());
                input.add("spawnSoundDraws", soundRandom.draws);
                input.add("spawnNbt", savedState(save(warden)));

                var tickList = (EntityTickList)get(level, "entityTickList");
                if (!tickList.contains(warden) || level.getEntity(warden.getUUID()) != warden) {
                    throw new IllegalStateException("The Warden did not join the arena");
                }

                addActors(root);
                configureStart();

                var observations = new JsonArray();
                for (int tick = 1; tick <= input.get("ticks").getAsInt(); tick++) {
                    setTime(level, start + tick);
                    observations.add(tick(tick, tickList));
                }

                input.add("observations", observations);
            } finally {
                registry.unregister(this);
            }
        }

        private void spawn() {
            constructingRandom = mobRandom;

            try {
                if (input.has("triggerAt")) {
                    var at = WorldMobTicks.corner(input.getAsJsonArray("triggerAt"));
                    warden = net.minecraft.util.SpawnUtil.trySpawnMob(EntityTypes.WARDEN,
                        EntitySpawnReason.TRIGGERED, level, at, 20, 5, 6,
                        net.minecraft.util.SpawnUtil.Strategy.ON_TOP_OF_COLLIDER, false).orElseThrow();
                    input.remove("constructed");
                } else {
                    warden = EntityTypes.WARDEN.create(level, EntitySpawnReason.COMMAND);
                    setAngerConversionPhase();
                    input.add("constructed", snapshot());

                    var position = BreezeCapture.point(input.getAsJsonArray("position"));
                    warden.snapTo(position, 0, 0);
                    warden.setYHeadRot(0);
                    warden.yBodyRot = 0;
                    warden.setOnGround(true);

                    WorldMobTicks.finalizeSpawn(level, warden, input);
                    level.addFreshEntity(warden);
                }
            } finally {
                constructingRandom = null;
            }

            prepareBrain();
        }

        private void prepareBrain() {
            setAngerConversionPhase();
            var seededGates = WorldMobTicks.seedGates(warden, gateSeed);
            if (seededGates.size() != 1) {
                throw new IllegalStateException("Expected a single Warden idle gate");
            }

            gateRandom = seededGates.getFirst();
            var byPriority = (Map<?, ?>)get(warden.getBrain(), "availableBehaviorsByPriority");
            var idle = (Map<?, ?>)byPriority.get(12);
            var controls = (Set<?>)idle.get(net.minecraft.world.entity.schedule.Activity.IDLE);
            var gate = (GateBehavior<?>)controls.iterator().next();
            gateRandom.gateActivity = "idle";
            gateRandom.gateChildren = (ShufflingList<?>)get(gate, "behaviors");
            gateRandom.initialGateOrder = gateRandom.gateChildren.stream().toList();
        }

        private void setAngerConversionPhase() {
            // Anger uses an independent thread-local initial phase. Select a native phase for reproducible reloads.
            set(warden.getAngerManagement(), "conversionDelay", conversionDelay);
        }

        private void addPlayers(JsonObject root) {
            int index = 0;
            for (var entry : input.getAsJsonArray("players")) {
                var spec = entry.getAsJsonObject();
                int actorId = spec.get("id").getAsInt();
                var profile = new com.mojang.authlib.GameProfile(new UUID(0, actorId), "warden-player-" + index);
                constructingRandom = new TickRandom(root.get("playerSeed").getAsLong() + index);
                var player = new ArenaPlayer(level, profile);
                constructingRandom = null;

                var connection = new net.minecraft.network.Connection(
                    net.minecraft.network.protocol.PacketFlow.SERVERBOUND);
                player.connection = new Observer(connection, player, profile);
                set(player.connection, "clientLoadedTimeoutTimer", 0);
                player.setId(actorId);
                WorldMobTicks.place(player, spec);
                player.setYHeadRot(player.getYRot());
                if (spec.has("maxHealth")) {
                    var maxHealth = spec.get("maxHealth").getAsInt();
                    player.getAttribute(Attributes.MAX_HEALTH).setBaseValue(maxHealth);
                    player.setHealth(maxHealth);
                }

                level.addNewPlayer(player);
                server.getPlayerList().getPlayers().add(player);
                player.setGameMode(net.minecraft.world.level.GameType.valueOf(spec.get("mode").getAsString()));
                players.add(player);
                actors.put(actorId, player);
                index++;
            }
        }

        private void addActors(JsonObject root) {
            if (!input.has("actors")) {
                return;
            }

            var initial = new JsonArray();
            for (var entry : input.getAsJsonArray("actors")) {
                var spec = entry.getAsJsonObject();
                var type = BuiltInRegistries.ENTITY_TYPE.getValue(Identifier.parse(spec.get("type").getAsString()));
                int actorId = spec.get("id").getAsInt();

                constructingRandom = new TickRandom(root.get("actorSeed").getAsLong() + actorId);
                var actor = (LivingEntity)type.create(level, EntitySpawnReason.COMMAND);
                constructingRandom = null;

                actor.setId(actorId);
                actor.snapTo(BreezeCapture.point(spec.getAsJsonArray("position")), 0, 0);
                actor.setYHeadRot(0);
                actor.setOnGround(true);

                if (spec.has("maxHealth")) {
                    var maxHealth = spec.get("maxHealth").getAsInt();
                    actor.getAttribute(Attributes.MAX_HEALTH).setBaseValue(maxHealth);
                    actor.setHealth(maxHealth);
                }

                if (actor instanceof Mob mob) {
                    mob.setNoAi(true);
                    mob.setPersistenceRequired();
                }

                level.addFreshEntity(actor);
                actors.put(actorId, actor);
                initial.add(actorState(actor));
            }

            input.add("actorSpawns", initial);
        }

        private void configureStart() {
            if (input.has("digTtl")) {
                warden.getBrain().setMemoryWithExpiry(MemoryModuleType.DIG_COOLDOWN, net.minecraft.util.Unit.INSTANCE,
                    input.get("digTtl").getAsInt());
            }

            if (input.has("persistent")) {
                warden.setPersistenceRequired();
            }
        }

        private void beginTrace() {
            emissionOrder = new JsonArray();
        }

        private JsonArray emissionsFor(int recipient) {
            // A connection observes the order of its own packets, independently of other tracking connections.
            var ordered = new JsonArray();
            for (var entry : emissionOrder) {
                var current = entry.getAsJsonObject();
                if (!current.has("to") || current.get("to").getAsInt() == recipient) {
                    ordered.add(current);
                }
            }

            return ordered;
        }

        private JsonObject otherEmissions() {
            var others = new JsonObject();
            for (var observer : players.subList(1, players.size())) {
                var observerId = observer.getId();
                others.add(Integer.toString(observerId), emissionsFor(observerId));
            }

            return others;
        }

        private static java.lang.reflect.Method wardenMethod(Class<?> type, String name, Class<?>... parameters) {
            try {
                var method = type.getDeclaredMethod(name, parameters);
                method.setAccessible(true);
                return method;
            } catch (ReflectiveOperationException error) {
                throw new IllegalStateException(error);
            }
        }

        private static void invoke(java.lang.reflect.Method method, Object target, Object... arguments) {
            try {
                method.invoke(target, arguments);
            } catch (ReflectiveOperationException error) {
                throw new IllegalStateException(error);
            }
        }

        private JsonObject tick(int tick, EntityTickList tickList) {
            beginTrace();
            mobRandom.draws = new JsonArray();
            levelRandom.draws = new JsonArray();
            gateRandom.draws = new JsonArray();
            soundRandom.draws = new JsonArray();
            soundRandom.stepDraws = new JsonArray();
            for (var actor : actors.values()) {
                ((TickRandom)get(actor, "random")).draws = new JsonArray();
            }

            for (var player : players) {
                if (player.isRemoved()) {
                    continue;
                }

                // Player clocks run before actions, including for players dispatched below as passengers.
                player.damageCooldownTime = Math.max(0, player.damageCooldownTime - 1);
                player.getCooldowns().tick();
                invoke(ITEM_USE_TICK, player);
                var darkness = player.getEffect(net.minecraft.world.effect.MobEffects.DARKNESS);
                if (darkness != null) {
                    darkness.tickServer(level, player, () -> {});
                }
            }

            var results = new JsonArray();
            for (var entry : input.getAsJsonArray("actions")) {
                var action = entry.getAsJsonObject();
                if (action.get("tick").getAsInt() == tick) {
                    act(action, results);
                }
            }

            int actionMobDraws = mobRandom.draws.size();
            int actionLevelDraws = levelRandom.draws.size();
            sendTrackedChanges();
            var order = new JsonArray();
            tickList.forEach(entity -> {
                if (entity.isRemoved() || previousEntities.contains(entity)) {
                    return;
                }

                if (entity instanceof Player) {
                    tickWardenPassenger(entity, order);
                    return;
                }

                if (entity instanceof Mob) {
                    entity.checkDespawn();
                }

                if (!entity.isRemoved() && !entity.isPassenger()) {
                    order.add(entity.getId());
                    level.tickNonPassenger(entity);
                }
            });

            var row = snapshot();
            row.addProperty("tick", tick);
            row.addProperty("gameTime", level.getGameTime());
            row.add("dispatch", order);
            row.add("results", results);

            row.addProperty("actionMobDraws", actionMobDraws);
            row.addProperty("actionLevelDraws", actionLevelDraws);
            row.add("mobDraws", mobRandom.draws);
            row.add("levelDraws", levelRandom.draws);
            row.add("gate", WorldMobTicks.observeGate(gateRandom));
            row.add("soundDraws", soundRandom.draws);

            row.add("emissions", emissionsFor(players.getFirst().getId()));
            if (players.size() > 1) {
                row.add("otherEmissions", otherEmissions());
            }

            for (var entity : level.getAllEntities()) {
                if (entity != warden && !previousEntities.contains(entity)) {
                    actors.putIfAbsent(entity.getId(), entity);
                }
            }

            var actorRows = new JsonArray();
            for (var actor : actors.values()) {
                actorRows.add(actorState(actor));
            }

            row.add("actors", actorRows);
            return row;
        }

        private void tickWardenPassenger(Entity vehicle, JsonArray order) {
            if (!warden.isRemoved() && warden.getVehicle() == vehicle) {
                order.add(warden.getId());
                invoke(PASSENGER_TICK, level, vehicle, warden);
            }
        }

        private void sendTrackedChanges() {
            // Sample vanilla's pre-entity tracking phase without running asynchronous chunk IO.
            var tracked = (Map<?, ?>)get(level.getChunkSource().chunkMap, "entityMap");
            var entry = tracked.get(warden.getId());
            if (entry != null) {
                ((net.minecraft.server.level.ServerEntity)get(entry, "serverEntity")).sendChanges();
            }
        }

        private void act(JsonObject action, JsonArray results) {
            var kind = action.get("kind").getAsString();

            switch (kind) {
                case "reload" -> results.add(reload(action));
                case "event" -> results.add(emitEvent(action));
                case "snowball" -> launchSnowball(action);
                case "hurt" -> results.add(hurt(action));

                case "set_block" -> WorldMobTicks.setBlock(level, action);
                case "move_actor" -> actor(action).setPos(BreezeCapture.point(action.getAsJsonArray("position")));
                case "move_warden" -> {
                    warden.setPos(BreezeCapture.point(action.getAsJsonArray("position")));
                    warden.setDeltaMovement(Vec3.ZERO);
                    warden.setOnGround(action.get("ground").getAsBoolean());
                    warden.getNavigation().stop();
                }

                case "sneak" -> actor(action).setShiftKeyDown(action.get("value").getAsBoolean());
                case "invulnerable" -> actor(action).setPermanentlyInvulnerable(action.get("value").getAsBoolean());
                case "no_ai" -> warden.setNoAi(action.get("value").getAsBoolean());
                case "anger" -> warden.increaseAngerAt(actor(action), action.get("amount").getAsInt(), false);

                case "kill" -> ((LivingEntity)actor(action)).setHealth(0);
                case "unload" -> unload(actor(action));
                case "return_mob" -> returnMob((Mob)actor(action));
                case "difficulty" -> server.setDifficulty(
                    Difficulty.byName(action.get("difficulty").getAsString()), true);

                case "block_with_shield" -> {
                    var player = (ServerPlayer)actor(action);
                    player.setItemInHand(InteractionHand.MAIN_HAND, new ItemStack(Items.SHIELD));
                    player.startUsingItem(InteractionHand.MAIN_HAND);
                }

                case "armour" -> equipArmour((LivingEntity)actor(action), action);
                case "resistance" -> ((LivingEntity)actor(action)).addEffect(new MobEffectInstance(
                    MobEffects.RESISTANCE, action.get("duration").getAsInt(), action.get("amplifier").getAsInt()));
                case "sonic_sound_cooldown" -> warden.getBrain().setMemoryWithExpiry(
                    MemoryModuleType.SONIC_BOOM_SOUND_COOLDOWN, net.minecraft.util.Unit.INSTANCE,
                    action.get("ttl").getAsLong());

                case "ride" -> {
                    var rider = action.get("wardenRides").getAsBoolean() ? warden : actor(action);
                    var mount = rider == warden ? actor(action) : warden;

                    var row = new JsonObject();
                    row.addProperty("kind", "ride");
                    row.addProperty("rider", rider.getId());
                    row.addProperty("mount", mount.getId());
                    row.addProperty("accepted", rider.startRiding(mount, true, false));
                    results.add(row);
                }

                default -> {
                    if (!WorldMobTicks.actOnPlayer(players, action)) {
                        throw new IllegalArgumentException("Unknown Warden action " + kind);
                    }
                }
            }
        }

        private void unload(Entity entity) {
            if (entity instanceof ServerPlayer player) {
                level.removePlayerImmediately(player, Entity.RemovalReason.UNLOADED_WITH_PLAYER);
                server.getPlayerList().getPlayers().remove(player);
            } else {
                entity.setRemoved(Entity.RemovalReason.UNLOADED_TO_CHUNK);
            }
        }

        private void returnMob(Mob mob) {
            if (mob.getRemovalReason() != Entity.RemovalReason.UNLOADED_TO_CHUNK) {
                throw new IllegalStateException("Scripted return requires an unloaded actor");
            }

            invoke(UNSET_REMOVED, mob);
            if (!level.addFreshEntity(mob)) {
                throw new IllegalStateException("Could not return actor " + mob.getId());
            }
        }

        private void equipArmour(LivingEntity living, JsonObject action) {
            var pieces = Map.of(
                EquipmentSlot.HEAD, Items.NETHERITE_HELMET, EquipmentSlot.CHEST, Items.NETHERITE_CHESTPLATE,
                EquipmentSlot.LEGS, Items.NETHERITE_LEGGINGS, EquipmentSlot.FEET, Items.NETHERITE_BOOTS
            );
            var protection = action.get("protection");
            var enchantments = level.registryAccess().lookupOrThrow(Registries.ENCHANTMENT);
            for (var slot : EquipmentSlot.values()) {
                var item = pieces.get(slot);
                if (item == null) {
                    continue;
                }

                var stack = new ItemStack(item);
                if (protection != null) {
                    var enchantment = enchantments.getOrThrow(Enchantments.PROTECTION);
                    stack.enchant(enchantment, protection.getAsInt());
                }

                living.setItemSlot(slot, stack);
            }

            // Mock players skip LivingEntity.tick, which normally applies the equipment modifiers.
            invoke(EQUIPMENT_TICK, living);
        }

        private Entity actor(JsonObject action) {
            int actorId = action.get("actor").getAsInt();
            if (actorId == id) {
                return warden;
            }

            return java.util.Objects.requireNonNull(actors.get(actorId), "Unknown actor " + actorId);
        }

        private JsonObject emitEvent(JsonObject action) {
            var registries = level.registryAccess();
            var registry = registries.lookupOrThrow(net.minecraft.core.registries.Registries.GAME_EVENT);
            var key = net.minecraft.resources.ResourceKey.create(net.minecraft.core.registries.Registries.GAME_EVENT,
                Identifier.parse(action.get("event").getAsString()));
            var event = registry.getOrThrow(key);
            var entity = action.has("actor") ? actor(action) : null;
            var pos = action.has("position") ? BreezeCapture.point(action.getAsJsonArray("position"))
                : java.util.Objects.requireNonNull(entity).position();
            var block = action.has("affectedBlock")
                ? BuiltInRegistries.BLOCK.getValue(Identifier.parse(action.get("affectedBlock").getAsString()))
                    .defaultBlockState() : null;
            level.gameEvent(event, pos, new GameEvent.Context(entity, block));

            var row = new JsonObject();
            row.addProperty("kind", "offer");
            row.addProperty("id", key.identifier().toString());
            row.add("selector", selector());
            return row;
        }

        private void launchSnowball(JsonObject action) {
            var from = BreezeCapture.point(action.getAsJsonArray("position"));
            var motion = BreezeCapture.point(action.getAsJsonArray("motion"));
            constructingRandom = new TickRandom(projectileSeed++);
            var snowball = new net.minecraft.world.entity.projectile.throwableitemprojectile.Snowball(
                level, from.x, from.y, from.z, new ItemStack(Items.SNOWBALL));
            constructingRandom = null;
            snowball.setOwner(actor(action));
            if (action.has("alreadyShot") && action.get("alreadyShot").getAsBoolean()) {
                // Start in flight for landing cases so the earlier shoot event cannot take the listener slot.
                set(snowball, "hasBeenShot", true);
            }

            var random = (TickRandom)get(snowball, "random");
            var launch = new JsonObject();
            launch.addProperty("kind", "launch");
            launch.addProperty("entity", snowball.getId());
            launch.add("constructionDraws", random.draws.deepCopy());
            emissionOrder.add(launch);
            Projectile.spawnProjectileUsingShoot(snowball, level, ItemStack.EMPTY,
                motion.x, motion.y, motion.z, (float)motion.length(), 0);
            launch.add("launchDraws", random.draws.deepCopy());
            actors.put(snowball.getId(), snowball);
        }

        private JsonObject hurt(JsonObject action) {
            var source = (LivingEntity)actor(action);
            var damage = action.get("damage").getAsFloat();
            var sources = level.damageSources();
            var type = sources.mobAttack(source);

            if (action.has("indirect")) {
                // Construct a direct projectile solely for native damage attribution.
                constructingRandom = new TickRandom(projectileSeed++);
                var arrow = new Arrow(level, source.getX(), source.getY(), source.getZ(),
                    new ItemStack(Items.ARROW), null);
                constructingRandom = null;

                arrow.setOwner(source);
                type = sources.arrow(arrow, source);
            } else if (source instanceof Player player) {
                type = sources.playerAttack(player);
            }

            var row = new JsonObject();
            row.addProperty("kind", "hurt");
            row.addProperty("source", source.getId());
            row.addProperty("healthBefore", warden.getHealth());
            row.addProperty("accepted", warden.hurtServer(level, type, damage));
            row.addProperty("healthAfter", warden.getHealth());
            return row;
        }

        private CompoundTag save(Warden entity) {
            var output = TagValueOutput.createWithContext(
                net.minecraft.util.ProblemReporter.DISCARDING, level.registryAccess());
            entity.saveWithoutId(output);
            return output.buildResult();
        }

        private JsonObject reload(JsonObject action) {
            var row = new JsonObject();
            row.addProperty("kind", "reload");
            row.add("before", snapshot());
            var saved = save(warden);
            if (action.has("savedSuspects")) {
                setSavedSuspects(saved, action.getAsJsonArray("savedSuspects"));
            }

            var expectedBrain = saved.get("Brain");
            if (action.has("unknownBrainEntry")) {
                var brain = saved.getCompoundOrEmpty("Brain");
                expectedBrain = brain.copy();
                brain.getCompoundOrEmpty("memories").putInt(action.get("unknownBrainEntry").getAsString(), 1);
            }

            row.add("saved", savedState(saved));

            row.addProperty("constructorDrawStart", mobRandom.draws.size());
            constructingRandom = mobRandom;
            var replacement = EntityTypes.WARDEN.create(level, EntitySpawnReason.LOAD);
            constructingRandom = null;
            replacement.setId(id);

            row.addProperty("loadDrawStart", mobRandom.draws.size());
            replacement.load(TagValueInput.create(net.minecraft.util.ProblemReporter.DISCARDING,
                level.registryAccess(), saved));
            row.addProperty("loadDrawEnd", mobRandom.draws.size());

            var loaded = save(replacement);
            if (!java.util.Objects.equals(expectedBrain, loaded.get("Brain"))) {
                throw new IllegalStateException("Warden reload changed Brain: " + expectedBrain
                    + " -> " + loaded.get("Brain"));
            }

            if (!java.util.Objects.equals(saved.get("listener"), loaded.get("listener"))) {
                throw new IllegalStateException("Warden reload changed listener: " + saved.get("listener")
                    + " -> " + loaded.get("listener"));
            }

            if (!savedAnger(saved).equals(savedAnger(loaded))) {
                throw new IllegalStateException("Warden reload changed the saved suspect amounts");
            }

            warden.discard();
            warden = replacement;
            prepareBrain();
            level.addFreshEntity(warden);
            row.add("loaded", savedState(loaded));
            row.add("after", snapshot());
            return row;
        }

        private static JsonObject savedState(CompoundTag tag) {
            var row = new JsonObject();
            for (var key : SAVED_KEYS) {
                row.add(key, typedNbt(tag.get(key)));
            }

            return row;
        }

        private void setSavedSuspects(CompoundTag saved, JsonArray entries) {
            var suspects = new net.minecraft.nbt.ListTag();
            for (var entry : entries) {
                var spec = entry.getAsJsonObject();
                var suspect = new CompoundTag();
                suspect.putIntArray("uuid", net.minecraft.core.UUIDUtil.uuidToIntArray(actor(spec).getUUID()));
                suspect.putInt("anger", spec.get("amount").getAsInt());
                suspects.add(suspect);
            }

            var anger = new CompoundTag();
            anger.put("suspects", suspects);
            saved.put("anger", anger);
        }

        private static Map<JsonElement, Integer> savedAnger(CompoundTag saved) {
            var suspects = saved.getCompoundOrEmpty("anger").getListOrEmpty("suspects");
            var result = new LinkedHashMap<JsonElement, Integer>();
            for (var suspect : suspects) {
                result.merge(typedNbt(suspect), 1, Integer::sum);
            }

            return result;
        }

        // Preserve NBT leaf types and list order while making compound key order irrelevant.
        private static JsonElement typedNbt(net.minecraft.nbt.Tag tag) {
            if (tag == null) {
                return JsonNull.INSTANCE;
            }

            if (tag instanceof CompoundTag compound) {
                var row = new JsonObject();
                for (var key : new java.util.TreeSet<>(compound.keySet())) {
                    row.add(key, typedNbt(compound.get(key)));
                }

                return row;
            }

            if (tag instanceof net.minecraft.nbt.ListTag list) {
                var row = new JsonArray();
                for (var item : list) {
                    row.add(typedNbt(item));
                }

                return row;
            }

            return new com.google.gson.JsonPrimitive(tag.toString());
        }

        private JsonObject snapshot() {
            var row = observe(warden, players.getFirst());
            row.add("brain", brain());
            row.add("anger", anger());
            row.add("vibration", vibration());

            row.addProperty("pose", warden.getPose().name());
            row.addProperty("tickCount", warden.tickCount);
            row.addProperty("removed", warden.isRemoved());
            row.addProperty("removalReason", warden.isRemoved() ? warden.getRemovalReason().name() : null);

            row.addProperty("water", warden.isInWater());
            row.addProperty("waterHeight", warden.getFluidHeight(net.minecraft.tags.FluidTags.WATER));
            row.addProperty("lava", warden.isInLava());
            row.addProperty("horizontalCollision", warden.horizontalCollision);
            row.addProperty("verticalCollision", warden.verticalCollision);

            row.addProperty("vehicle", warden.isPassenger() ? warden.getVehicle().getId() : null);
            row.addProperty("leftHanded", warden.isLeftHanded());
            row.addProperty("followRange", warden.getAttributeValue(Attributes.FOLLOW_RANGE));
            row.addProperty("eyeHeight", warden.getEyeHeight());

            row.addProperty("nextMob", mobRandom.peek());
            row.addProperty("nextLevel", levelRandom.peek());

            return row;
        }

        private JsonObject brain() {
            var brain = warden.getBrain();
            var row = BrainMobTicks.observeBrain(brain, MEMORIES);
            var memories = row.getAsJsonObject("memories");
            WorldMobTicks.AllayCapture.memory(memories, brain, MemoryModuleType.DISTURBANCE_LOCATION,
                pos -> vector(pos.getX(), pos.getY(), pos.getZ()));
            WorldMobTicks.AllayCapture.memory(memories, brain, MemoryModuleType.LOOK_TARGET,
                WorldMobTicks.AllayCapture::tracker);
            WorldMobTicks.AllayCapture.memory(memories, brain, MemoryModuleType.WALK_TARGET, walk -> {
                var tracker = WorldMobTicks.AllayCapture.tracker(walk.getTarget());
                tracker.addProperty("speed", walk.getSpeedModifier());
                tracker.addProperty("closeEnough", walk.getCloseEnoughDist());
                return tracker;
            });

            var activities = new JsonArray();
            brain.getActiveActivities().stream().map(net.minecraft.world.entity.schedule.Activity::getName)
                .sorted().forEach(activities::add);
            row.add("active", activities);
            var sensors = new JsonObject();
            var instances = (Map<?, ?>)get(brain, "sensors");
            for (var sensor : instances.entrySet()) {
                var type = (net.minecraft.world.entity.ai.sensing.SensorType<?>)sensor.getKey();
                sensors.addProperty(BuiltInRegistries.SENSOR_TYPE.getKey(type).toString(),
                    (Number)get(sensor.getValue(), "timeToTick"));
            }

            row.add("sensors", sensors);
            return row;
        }

        private JsonObject anger() {
            var manager = warden.getAngerManagement();
            var row = new JsonObject();
            row.addProperty("active", manager.getActiveAnger(warden.getTarget()));
            row.addProperty("level", warden.getAngerLevel().name());
            row.addProperty("client", warden.getClientAngerLevel());
            row.addProperty("conversionDelay", (Number)get(manager, "conversionDelay"));

            var suspects = new JsonArray();
            var amounts = (Map<?, ?>)get(manager, "angerBySuspect");
            for (var suspect : (List<?>)get(manager, "suspects")) {
                var entity = (Entity)suspect;
                var value = new JsonObject();
                value.addProperty("id", entity.getId());
                value.addProperty("uuid", entity.getUUID().toString());
                value.addProperty("amount", (Number)amounts.get(entity));
                suspects.add(value);
            }

            row.add("suspects", suspects);
            var uuids = new JsonObject();
            ((Map<?, ?>)get(manager, "angerByUuid")).entrySet().stream()
                .sorted(java.util.Comparator.comparing(entry -> entry.getKey().toString()))
                .forEach(entry -> uuids.addProperty(entry.getKey().toString(), (Number)entry.getValue()));
            row.add("unresolved", uuids);
            return row;
        }

        private JsonObject vibration() {
            var data = warden.getVibrationData();
            var row = new JsonObject();
            var destination = warden.getVibrationUser().getPositionSource().getPosition(level);
            row.add("destination", destination.map(BrainMobTicks::value).orElse(JsonNull.INSTANCE));
            row.add("event", vibrationEvent(data.getCurrentVibration()));
            row.addProperty("travel", data.getTravelTimeInTicks());
            row.addProperty("reloadParticle", data.shouldReloadVibrationParticle());
            row.add("selector", selector());
            return row;
        }

        private JsonObject selector() {
            var data = warden.getVibrationData();
            var candidate = (java.util.Optional<?>)get(data.getSelectionStrategy(), "currentVibrationData");
            var selector = new JsonObject();
            if (candidate.isPresent()) {
                var event = candidate.get();
                selector.addProperty("gameTime", (Number)get(event, "tick"));
                selector.add("event", vibrationEvent(
                    (net.minecraft.world.level.gameevent.vibrations.VibrationInfo)get(event, "event")));
            }

            return selector;
        }

        private static JsonElement vibrationEvent(net.minecraft.world.level.gameevent.vibrations.VibrationInfo event) {
            if (event == null) {
                return JsonNull.INSTANCE;
            }

            var row = new JsonObject();
            row.addProperty("id", event.gameEvent().unwrapKey().orElseThrow().identifier().toString());
            row.add("position", BrainMobTicks.value(event.pos()));
            row.addProperty("distance", event.distance());
            row.addProperty("source", event.uuid() == null ? null : event.uuid().toString());
            row.addProperty(
                "owner",
                event.projectileOwnerUuid() == null ? null : event.projectileOwnerUuid().toString());

            return row;
        }

        private JsonObject actorState(Entity entity) {
            var row = new JsonObject();
            row.addProperty("id", entity.getId());
            row.addProperty("uuid", entity.getUUID().toString());
            row.addProperty("type", BuiltInRegistries.ENTITY_TYPE.getKey(entity.getType()).toString());

            row.add("position", BrainMobTicks.value(entity.position()));
            row.add("motion", BrainMobTicks.value(entity.getDeltaMovement()));
            row.add("rotation", vector(entity.getYRot(), entity.getXRot(), entity.getYHeadRot()));
            row.addProperty("removed", entity.isRemoved());
            row.addProperty("vehicle", entity.isPassenger() ? entity.getVehicle().getId() : null);

            if (entity instanceof LivingEntity living) {
                row.addProperty("health", living.getHealth());
                row.addProperty("armour", living.getArmorValue());
                row.addProperty("knockbackResistance", living.getAttributeValue(Attributes.KNOCKBACK_RESISTANCE));
                row.addProperty("damageCooldown", living.damageCooldownTime);
                row.addProperty("blocking", living.isBlocking());

                var darkness = living.getEffect(MobEffects.DARKNESS);
                row.addProperty("darkness", darkness == null ? null : darkness.getDuration());
                var resistance = living.getEffect(MobEffects.RESISTANCE);
                if (resistance != null) {
                    row.addProperty("resistanceAmplifier", resistance.getAmplifier());
                }
            }

            if (entity instanceof ServerPlayer player) {
                row.addProperty("mode", player.gameMode().getName());
                row.addProperty("sneaking", player.isShiftKeyDown());
                row.addProperty("shieldCooldown", player.getCooldowns()
                    .getCooldownPercent(new ItemStack(Items.SHIELD), 0));
            }

            if (entity instanceof Projectile projectile) {
                var owner = projectile.getOwner();
                row.addProperty("owner", owner == null ? null : owner.getId());
            }

            if (entity instanceof ItemEntity item) {
                row.addProperty("item", BuiltInRegistries.ITEM.getKey(item.getItem().getItem()).toString());
                row.addProperty("count", item.getItem().getCount());
            }

            var random = (TickRandom)get(entity, "random");
            row.add("draws", random.draws.deepCopy());
            row.addProperty("next", random.peek());
            return row;
        }

        @Override
        public PositionSource getListenerSource() {
            return eventPosition;
        }

        @Override
        public int getListenerRadius() {
            return 48;
        }

        @Override
        public boolean handleGameEvent(ServerLevel level, Holder<GameEvent> event, GameEvent.Context context,
            Vec3 position) {
            var row = new JsonObject();
            row.addProperty("kind", "gameEvent");
            row.addProperty("id", event.unwrapKey().orElseThrow().identifier().toString());
            row.add("position", BrainMobTicks.value(position));
            var source = context.sourceEntity();
            row.addProperty("source", source == null ? null : source.getId());
            var state = context.affectedState();
            row.addProperty("block", state == null ? null : state.toString());
            emissionOrder.add(row);
            return true;
        }

        private static final class ArenaPlayer extends ServerPlayer {
            ArenaPlayer(ServerLevel level, com.mojang.authlib.GameProfile profile) {
                super(server, level, profile, net.minecraft.server.level.ClientInformation.createDefault());
            }

            @Override
            public void tick() {
                // Native passenger dispatch still calls this tick. Its damage clock already ran before the actions.
                if (damageCooldownTime > 0) {
                    damageCooldownTime++;
                }

                super.tick();
            }
        }

        private final class Observer extends net.minecraft.server.network.ServerGamePacketListenerImpl {
            Observer(net.minecraft.network.Connection connection, ServerPlayer player,
                com.mojang.authlib.GameProfile profile) {
                super(MobAiTickFixtures.server, connection, player,
                    net.minecraft.server.network.CommonListenerCookie.createInitial(profile, false));
            }

            @Override
            public void send(net.minecraft.network.protocol.Packet<?> packet) {
                if (emissionOrder == null) {
                    return;
                }

                if (packet instanceof net.minecraft.network.protocol.game.ClientboundBundlePacket bundle) {
                    bundle.subPackets().forEach(this::send);
                    return;
                }

                var row = new JsonObject();
                switch (packet) {
                    case net.minecraft.network.protocol.game.ClientboundSoundPacket sound -> {
                        addSound(row, sound.getSound().value(), sound.getSource(), sound.getVolume(),
                            sound.getPitch(), sound.getSeed());
                        row.add("position", vector(sound.getX(), sound.getY(), sound.getZ()));
                    }

                    case net.minecraft.network.protocol.game.ClientboundSoundEntityPacket sound -> {
                        addSound(row, sound.getSound().value(), sound.getSource(), sound.getVolume(),
                            sound.getPitch(), sound.getSeed());
                        row.addProperty("entity", sound.getId());
                    }

                    case net.minecraft.network.protocol.game.ClientboundEntityEventPacket event -> {
                        row.addProperty("kind", "entityEvent");
                        row.addProperty("entity", (Number)get(event, "entityId"));
                        row.addProperty("id", event.getEventId());
                    }

                    case net.minecraft.network.protocol.game.ClientboundDamageEventPacket damage -> {
                        row.addProperty("kind", "damage");
                        row.addProperty("victim", damage.entityId());
                        row.addProperty("source", damage.sourceCauseId());
                        row.addProperty("direct", damage.sourceDirectId());
                        row.addProperty("id", damage.sourceType().unwrapKey().orElseThrow().identifier().toString());
                    }

                    case net.minecraft.network.protocol.game.ClientboundLevelParticlesPacket particle -> {
                        row.addProperty("kind", "particles");
                        row.addProperty("id", BuiltInRegistries.PARTICLE_TYPE.getKey(particle.particle().getType())
                            .toString());
                        row.addProperty("count", particle.count());

                        row.add("position", vector(particle.x(), particle.y(), particle.z()));
                        row.add("offset", vector(particle.xDist(), particle.yDist(), particle.zDist()));
                        row.add("speed", vector(particle.xMaxSpeed(), particle.yMaxSpeed(), particle.zMaxSpeed()));
                        row.addProperty("overrideLimiter", particle.overrideLimiter());
                        row.addProperty("alwaysShow", particle.alwaysShow());

                        if (particle.particle() instanceof net.minecraft.core.particles.VibrationParticleOption data) {
                            row.addProperty("arrivalTicks", data.getArrivalInTicks());
                            row.add("destination", data.getDestination().getPosition(level).map(BrainMobTicks::value)
                                .orElse(JsonNull.INSTANCE));
                        }
                    }

                    case net.minecraft.network.protocol.game.ClientboundUpdateMobEffectPacket effect -> {
                        row.addProperty("kind", "effect");
                        row.addProperty("entity", effect.getEntityId());
                        row.addProperty("id", effect.getEffect().unwrapKey().orElseThrow().identifier().toString());
                        row.addProperty("amplifier", effect.getEffectAmplifier());
                        row.addProperty("duration", effect.getEffectDurationTicks());
                    }

                    case net.minecraft.network.protocol.game.ClientboundSetEntityDataPacket data -> {
                        if (data.id() != id) {
                            return;
                        }

                        row.addProperty("kind", "metadata");
                        row.addProperty("entity", id);
                        for (var value : data.packedItems()) {
                            row.addProperty(Integer.toString(value.id()), value.value().toString());
                        }
                    }
                    case net.minecraft.network.protocol.game.ClientboundAddEntityPacket add -> {
                        if (add.getType() != EntityTypes.WARDEN) {
                            return;
                        }

                        row.addProperty("kind", "addWarden");
                        row.addProperty("entity", add.getId());
                        row.addProperty("data", add.getData());
                    }

                    case net.minecraft.network.protocol.game.ClientboundSetEntityMotionPacket motion -> {
                        row.addProperty("kind", "motion");
                        row.addProperty("entity", motion.id());
                        row.add("motion", BrainMobTicks.value(motion.movement()));
                    }

                    case net.minecraft.network.protocol.game.ClientboundRemoveEntitiesPacket remove -> {
                        row.addProperty("kind", "remove");
                        var ids = new JsonArray();
                        remove.entityIds().forEach((int entityId) -> ids.add(entityId));
                        row.add("entities", ids);
                    }

                    default -> {
                        return;
                    }
                }

                row.addProperty("to", player.getId());
                emissionOrder.add(row);
            }

            private void addSound(JsonObject row, net.minecraft.sounds.SoundEvent sound,
                net.minecraft.sounds.SoundSource category, float volume, float pitch, long seed) {
                row.addProperty("kind", "sound");
                row.addProperty("id", sound.location().toString());
                row.addProperty("category", category.getName());
                row.addProperty("volume", volume);
                row.addProperty("pitch", pitch);
                row.addProperty("seed", seed);
            }
        }
    }

    /** Records bounded JDK shuffle draws made by one native control on the capture thread. */
    private static final class JdkShuffle extends Random {
        private static final StackWalker STACK = StackWalker.getInstance(StackWalker.Option.RETAIN_CLASS_REFERENCE);

        private final Thread captureThread = Thread.currentThread();
        private final Random original;
        private final Class<?> owner;
        private final String method;
        private JsonArray draws = new JsonArray();

        JdkShuffle(long seed, Random original, Class<?> owner, String method) {
            super(seed);
            this.original = original == null ? new Random() : original;
            this.owner = owner;
            this.method = method;
        }

        @Override
        public int nextInt(int bound) {
            if (Thread.currentThread() != captureThread || !STACK.walk(frames -> frames.anyMatch(frame ->
                frame.getDeclaringClass() == owner && frame.getMethodName().equals(method)))) {
                return original.nextInt(bound);
            }

            var result = super.nextInt(bound);
            var draw = new JsonArray();
            draw.add(bound);
            draw.add(result);
            draws.add(draw);
            return result;
        }
    }

    /** A test sensor: scans every interval ticks, writing the game time to its memory if it has one. */
    private static final class TestSensor extends net.minecraft.world.entity.ai.sensing.Sensor<LivingEntity> {
        private final java.util.Set<MemoryModuleType<?>> memories;
        private final MemoryModuleType<Long> clock;

        TestSensor(int interval, java.util.Set<MemoryModuleType<?>> memories, MemoryModuleType<Long> clock) {
            super(interval);
            this.memories = memories;
            this.clock = clock;
        }

        @Override
        protected void doTick(ServerLevel level, LivingEntity body) {
            if (clock != null) {
                body.getBrain().setMemory(clock, level.getGameTime());
            }
        }

        @Override
        public java.util.Set<MemoryModuleType<?>> requires() {
            return memories;
        }
    }

    /** A test timed behaviour: optional extra start check, start and tick actions, and whether it keeps running. */
    private static class TestTimed extends Behavior<LivingEntity> {
        private final boolean keepsRunning;
        private final java.util.function.Predicate<LivingEntity> check;
        private final java.util.function.Consumer<LivingEntity> onStart;
        private final java.util.function.Consumer<LivingEntity> onTick;

        TestTimed(Map<MemoryModuleType<?>, MemoryStatus> conditions, int min, int max, boolean keepsRunning,
            java.util.function.Predicate<LivingEntity> check, java.util.function.Consumer<LivingEntity> onStart,
            java.util.function.Consumer<LivingEntity> onTick) {
            super(conditions, min, max);
            this.keepsRunning = keepsRunning;
            this.check = check;
            this.onStart = onStart;
            this.onTick = onTick;
        }

        @Override
        protected boolean checkExtraStartConditions(ServerLevel level, LivingEntity body) {
            return check == null || check.test(body);
        }

        @Override
        protected void start(ServerLevel level, LivingEntity body, long timestamp) {
            if (onStart != null) {
                onStart.accept(body);
            }
        }

        @Override
        protected boolean canStillUse(ServerLevel level, LivingEntity body, long timestamp) {
            return keepsRunning;
        }

        @Override
        protected void tick(ServerLevel level, LivingEntity body, long timestamp) {
            if (onTick != null) {
                onTick.accept(body);
            }
        }
    }

    private static boolean hasArray(JsonObject root, String key) {
        return root.has(key) && root.get(key).isJsonArray();
    }

    // The arena's block data can load before its entities become visible to the level's spatial queries.
    private static void prepareArenaChunks(ServerLevel level) {
        for (int x = -2; x <= 2; x++) {
            for (int z = -2; z <= 2; z++) {
                level.getChunk(x, z);
            }
        }

        var entities = (PersistentEntitySectionManager<?>)get(level, "entityManager");
        var deadline = System.nanoTime() + 60_000_000_000L;
        server.managedBlock(() -> {
            entities.processPendingLoads();
            if (ARENA_CHUNKS.stream().allMatch(chunk -> level.areEntitiesLoaded(chunk.pack()))) {
                return true;
            }

            if (System.nanoTime() - deadline >= 0) {
                throw new IllegalStateException("Arena chunks did not load their entities");
            }

            return false;
        });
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
