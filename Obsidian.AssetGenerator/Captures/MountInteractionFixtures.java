import com.google.gson.GsonBuilder;
import com.google.gson.JsonArray;
import com.google.gson.JsonObject;
import com.google.gson.JsonParser;
import com.mojang.serialization.JsonOps;
import com.mojang.authlib.GameProfile;
import java.lang.reflect.Field;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.List;
import java.util.Map;
import java.util.UUID;
import net.minecraft.advancements.Advancement;
import net.minecraft.advancements.AdvancementHolder;
import net.minecraft.core.BlockPos;
import net.minecraft.core.Holder;
import net.minecraft.core.SectionPos;
import net.minecraft.core.registries.BuiltInRegistries;
import net.minecraft.network.Connection;
import net.minecraft.network.protocol.Packet;
import net.minecraft.network.protocol.PacketFlow;
import net.minecraft.network.protocol.game.ClientboundSoundPacket;
import net.minecraft.network.protocol.game.ClientboundSwingAnimationPacket;
import net.minecraft.network.protocol.game.ServerboundInteractPacket;
import net.minecraft.resources.Identifier;
import net.minecraft.server.MinecraftServer;
import net.minecraft.server.level.ClientInformation;
import net.minecraft.server.level.ChunkMap;
import net.minecraft.server.level.ServerLevel;
import net.minecraft.server.level.ServerPlayer;
import net.minecraft.server.network.CommonListenerCookie;
import net.minecraft.server.network.ServerGamePacketListenerImpl;
import net.minecraft.server.players.PlayerList;
import net.minecraft.util.RandomSource;
import net.minecraft.world.InteractionHand;
import net.minecraft.world.entity.Entity;
import net.minecraft.world.entity.AgeableMob;
import net.minecraft.world.entity.EntitySpawnReason;
import net.minecraft.world.entity.EquipmentSlot;
import net.minecraft.world.entity.LivingEntity;
import net.minecraft.world.entity.Leashable;
import net.minecraft.world.entity.Mob;
import net.minecraft.world.entity.Pose;
import net.minecraft.world.entity.ai.attributes.Attributes;
import net.minecraft.world.entity.ai.goal.SpearUseGoal;
import net.minecraft.world.entity.ai.navigation.PathNavigation;
import net.minecraft.world.entity.animal.camel.Camel;
import net.minecraft.world.entity.animal.nautilus.AbstractNautilus;
import net.minecraft.world.entity.animal.wolf.Wolf;
import net.minecraft.world.entity.animal.equine.Llama;
import net.minecraft.world.entity.animal.happyghast.HappyGhast;
import net.minecraft.world.entity.decoration.ArmorStand;
import net.minecraft.world.entity.item.ItemEntity;
import net.minecraft.world.entity.EntityTypes;
import net.minecraft.world.item.ItemStack;
import net.minecraft.world.item.Items;
import net.minecraft.world.level.GameType;
import net.minecraft.world.level.Level;
import net.minecraft.world.level.block.Blocks;
import net.minecraft.world.level.gameevent.BlockPositionSource;
import net.minecraft.world.level.gameevent.GameEvent;
import net.minecraft.world.level.gameevent.GameEventListener;
import net.minecraft.world.phys.Vec3;

/** Captures saddle sounds, mounted charge, stand swaps, and cow milking on a native server. */
public final class MountInteractionFixtures {
    private static final Vec3 TARGET = new Vec3(8.5, 64, 8.5);
    private static final BlockPos BLOCK = BlockPos.containing(TARGET);

    public static void main(String[] args) throws Exception {
        try {
            var fixture = Path.of(args[0]);
            var root = JsonParser.parseString(Files.readString(fixture)).getAsJsonObject();
            var server = startServer();
            var level = server.overworld();
            server.submit(() -> level.setChunkForced(0, 0, true)).join();
            var deadline = System.nanoTime() + java.util.concurrent.TimeUnit.SECONDS.toNanos(20);
            while (!server.submit(() -> level.isPositionEntityTicking(BLOCK)).join()) {
                if (System.nanoTime() > deadline) {
                    throw new IllegalStateException("Capture chunk did not start ticking");
                }

                Thread.sleep(50);
            }

            server.submit(() -> capture(level, root)).join();
            root.addProperty("version", server.getServerVersion());
            root.addProperty("jarSha256", args[1]);
            var json = new GsonBuilder().setPrettyPrinting().create().toJson(root);
            Files.writeString(fixture, (json + "\n").replace("\n", "\r\n"));
            Runtime.getRuntime().halt(0);
        } catch (Throwable error) {
            error.printStackTrace();
            Runtime.getRuntime().halt(1);
        }
    }

    @SuppressWarnings("unchecked")
    private static void capture(ServerLevel level, JsonObject root) {
        var packets = new ArrayList<Packet<?>>();
        var observerPackets = new ArrayList<Packet<?>>();
        var events = new JsonArray();
        var server = level.getServer();

        try {
            var user = player(level, 1, "CaptureUser", packets);
            var observer = player(level, 2, "Observer", observerPackets);
            observer.setPos(TARGET.add(0, 0, 3));

            var players = (List<ServerPlayer>) field(PlayerList.class, "players").get(server.getPlayerList());
            players.add(user);
            players.add(observer);
            trackUser(level, user, observer);

            var section = SectionPos.blockToSectionCoord(BLOCK.getY());
            level.getChunkAt(BLOCK).getListenerRegistry(section).register(new EventRecorder(events));

            for (var entry : root.getAsJsonArray("cases")) {
                var input = entry.getAsJsonObject();
                var name = input.get("name").getAsString();
                events.asList().clear();
                observerPackets.clear();
                var observed = captureCase(level, user, observer, packets, events, root, input);
                if (flag(input, "successEffects")) {
                    observed.addProperty("observerSwing",
                        observerPackets.stream().anyMatch(ClientboundSwingAnimationPacket.class::isInstance));
                    observed.addProperty("selfSwing",
                        packets.stream().anyMatch(ClientboundSwingAnimationPacket.class::isInstance));
                }

                input.add("observed", observed);
                System.out.println("Captured " + name + ": " + observed);
            }
        } catch (ReflectiveOperationException error) {
            throw new IllegalStateException(error);
        }
    }

    private static ServerPlayer player(ServerLevel level, int id, String name, List<Packet<?>> packets)
        throws ReflectiveOperationException {
        var server = level.getServer();
        var profile = new GameProfile(new UUID(0, id), name);
        var user = new ServerPlayer(server, level, profile, ClientInformation.createDefault());
        var connection = new Connection(PacketFlow.SERVERBOUND);
        var listener = new ServerGamePacketListenerImpl(server, connection, user,
            CommonListenerCookie.createInitial(profile, false)) {
            @Override
            public void send(Packet<?> packet) {
                packets.add(packet);
            }
        };

        user.connection = listener;
        user.setGameMode(GameType.SURVIVAL);
        field(ServerGamePacketListenerImpl.class, "clientLoadedTimeoutTimer").setInt(listener, 0);
        return user;
    }

    @SuppressWarnings("unchecked")
    private static void trackUser(ServerLevel level, ServerPlayer user, ServerPlayer observer)
        throws ReflectiveOperationException {
        var chunkMap = level.getChunkSource().chunkMap;
        var trackedClass = Class.forName("net.minecraft.server.level.ChunkMap$TrackedEntity");
        var constructor = trackedClass.getDeclaredConstructors()[0];
        constructor.setAccessible(true);
        var interval = constructor.getParameterTypes()[3].getField("NEVER").get(null);
        var tracked = constructor.newInstance(chunkMap, user, 160, interval, true);
        var seenBy = (java.util.Set<ServerGamePacketListenerImpl>) field(trackedClass, "seenBy").get(tracked);
        seenBy.add(observer.connection);
        var entities = (Map<Integer, Object>) field(ChunkMap.class, "entityMap").get(chunkMap);
        entities.put(user.getId(), tracked);
    }

    private static JsonObject captureCase(
        ServerLevel level,
        ServerPlayer user,
        ServerPlayer observer,
        List<Packet<?>> packets,
        JsonArray events,
        JsonObject root,
        JsonObject input) throws ReflectiveOperationException {
        var kind = input.get("kind").getAsString();

        var typeName = Identifier.withDefaultNamespace(input.get("entity").getAsString());
        var type = BuiltInRegistries.ENTITY_TYPE.getValue(typeName);
        var target = (LivingEntity) type.create(level, EntitySpawnReason.COMMAND);

        target.setPos(TARGET);
        target.setSilent(flag(input, "silent"));

        if (flag(input, "sitting")) {
            target.setPose(Pose.SITTING);
        }

        if (flag(input, "baby")) {
            ((AgeableMob) target).setBaby(true);
        }

        if (target instanceof Wolf wolf) {
            wolf.tame(flag(input, "owner") ? user : observer);
        }

        if (target instanceof AbstractNautilus nautilus && kind.equals("equip_click")) {
            nautilus.tame(user);
        }

        if (flag(input, "water")) {
            pool(level, true);
            var waterTicks = input.has("waterTicks") ? input.get("waterTicks").getAsInt() : 2;
            for (var tick = 0; tick < waterTicks; tick++) {
                target.baseTick();
            }
        }

        field(Entity.class, "firstTick").setBoolean(target, false);
        if (!level.addFreshEntity(target)) {
            throw new IllegalStateException("Cannot add " + typeName);
        }

        user.stopRiding();
        user.setShiftKeyDown(false);
        var distance = input.has("distance") ? input.get("distance").getAsDouble() : 2;
        user.setPos(TARGET.add(-distance, 0, 0));
        user.setItemInHand(InteractionHand.MAIN_HAND, ItemStack.EMPTY);

        try {
            var entityRandom = (RandomSource) field(Entity.class, "random").get(target);
            var soundRandom = (RandomSource) field(Level.class, "soundSeedGenerator").get(level);
            entityRandom.setSeed(root.get("entitySeed").getAsLong());
            soundRandom.setSeed(root.get("soundSeed").getAsLong());
            packets.clear();

            return switch (kind) {
                case "equip", "equip_click", "clear", "shear" ->
                    saddle(level, user, observer, target, packets, events, input, entityRandom, soundRandom);
                case "charge" -> charge((Camel) target);
                case "spear_goal" -> spearGoal(level, (Camel) target, input);
                case "stand_take", "stand_equip" -> stand(user, (ArmorStand) target, packets, input, entityRandom);
                case "milk" -> milk(user, target);
                default -> throw new IllegalArgumentException(kind);
            };
        } finally {
            target.discard();

            if (flag(input, "water")) {
                pool(level, false);
            }
        }
    }

    private static JsonObject saddle(ServerLevel level, ServerPlayer user, ServerPlayer observer, LivingEntity target,
        List<Packet<?>> packets, JsonArray events, JsonObject input, RandomSource entityRandom,
        RandomSource soundRandom) throws ReflectiveOperationException {
        var kind = input.get("kind").getAsString();
        if (kind.equals("shear") || kind.equals("clear")) {
            if (!(target instanceof Wolf || target instanceof HappyGhast || target instanceof Llama)) {
                target.setItemSlot(EquipmentSlot.SADDLE, new ItemStack(Items.SADDLE));
            }

            if (flag(input, "bodyArmor")) {
                target.setItemSlot(EquipmentSlot.BODY, new ItemStack(Items.IRON_NAUTILUS_ARMOR));
            } else if (target instanceof Wolf) {
                target.setItemSlot(EquipmentSlot.BODY, new ItemStack(Items.WOLF_ARMOR));
            } else if (target instanceof HappyGhast) {
                var harness = BuiltInRegistries.ITEM.getValue(Identifier.withDefaultNamespace("white_harness"));
                target.setItemSlot(EquipmentSlot.BODY, new ItemStack(harness));
            } else if (target instanceof Llama) {
                var carpet = BuiltInRegistries.ITEM.getValue(Identifier.withDefaultNamespace("white_carpet"));
                target.setItemSlot(EquipmentSlot.BODY, new ItemStack(carpet));
            }

            packets.clear();
            events.asList().clear();
            // Setup saddling does not count toward the observed draw.
            entityRandom.setSeed(input.get("resetSeed").getAsLong());
        }

        var leadFollower = setLeash(level, observer, target, input);
        var clickCriterion = flag(input, "successEffects") ? registerInteractCriterion(level, user, input) : null;

        switch (kind) {
            case "equip" -> target.setItemSlot(EquipmentSlot.SADDLE, new ItemStack(Items.SADDLE));
            case "equip_click" -> {
                user.setItemInHand(InteractionHand.MAIN_HAND, new ItemStack(Items.SADDLE));
                click(user, target, 1, false);
            }
            case "clear" -> target.setItemSlot(EquipmentSlot.SADDLE, ItemStack.EMPTY);
            case "shear" -> {
                user.setItemInHand(InteractionHand.MAIN_HAND, new ItemStack(Items.SHEARS));

                if (input.has("queueGuard")) {
                    if (input.get("queueGuard").getAsString().equals("removed")) {
                        target.discard();
                    } else {
                        // Vanilla has no queued hand transition. An out-of-reach click supplies the refused outcome.
                        user.setPos(TARGET.add(-7, 0, 0));
                    }
                }

                click(user, target, 1, flag(input, "secondaryAction"));
            }
            default -> throw new IllegalArgumentException(kind);
        }

        var result = new JsonObject();
        result.addProperty("saddle", item(target.getItemBySlot(EquipmentSlot.SADDLE)));
        result.add("sounds", sounds(packets));
        result.addProperty("nextEntityInt", entityRandom.nextInt());
        result.addProperty("nextSoundInt", soundRandom.nextInt());
        if (kind.equals("equip_click")) {
            result.addProperty("hand", item(user.getMainHandItem()));
            result.addProperty("rider", user.getVehicle() == target);
        }

        if (kind.equals("shear")) {
            result.addProperty("body", item(target.getItemBySlot(EquipmentSlot.BODY)));
            result.addProperty("toolDamage", user.getMainHandItem().getDamageValue());
            result.addProperty("rider", user.getVehicle() == target);
            result.addProperty("persistent", ((Mob) target).isPersistenceRequired());
            result.add("drops", drops(level, target, Math.max(5, leashDistance(input) + 1)));
            result.add("events", events.deepCopy());
            if (input.has("leash")) {
                result.addProperty("leashed", ((Leashable) target).isLeashed()
                    || leadFollower instanceof Leashable follower && follower.isLeashed());
            }

            if (clickCriterion != null) {
                result.addProperty("interacted",
                    user.getAdvancements().getOrStartProgress(clickCriterion).isDone());
                var wolfCriterion = level.getServer().getAdvancements().get(
                    Identifier.withDefaultNamespace("husbandry/remove_wolf_armor"));
                result.addProperty("wolfAdvancement",
                    user.getAdvancements().getOrStartProgress(wolfCriterion).isDone());
            }
        }

        if (leadFollower != null) {
            leadFollower.discard();
        }

        return result;
    }

    private static Entity setLeash(ServerLevel level, ServerPlayer observer, LivingEntity target, JsonObject input) {
        if (!input.has("leash")) {
            return null;
        }

        if (input.get("leash").getAsString().equals("incoming")) {
            ((Leashable) target).setLeashedTo(observer, true);
            return null;
        }

        var follower = EntityTypes.COW.create(level, EntitySpawnReason.COMMAND);
        follower.setPos(TARGET.add(leashDistance(input), 0, 0));
        level.addFreshEntity(follower);
        follower.setLeashedTo(target, true);
        return follower;
    }

    private static double leashDistance(JsonObject input) {
        return input.has("leashDistance") ? input.get("leashDistance").getAsDouble() : 1;
    }

    private static AdvancementHolder registerInteractCriterion(ServerLevel level, ServerPlayer user, JsonObject input)
        throws ReflectiveOperationException {
        var definition = JsonParser.parseString("""
            {"criteria":{"click":{"trigger":"minecraft:player_interacted_with_entity",
              "conditions":{"item":{"items":"minecraft:shears"}}}}}
            """);

        var ops = level.getServer().reloadableRegistries().lookup().createSerializationContext(JsonOps.INSTANCE);
        var advancement = Advancement.CODEC.parse(ops, definition).getOrThrow();
        var holder = new AdvancementHolder(Identifier.fromNamespaceAndPath("probe", input.get("name").getAsString()),
            advancement);
        user.getAdvancements().getOrStartProgress(holder);

        var register = net.minecraft.server.PlayerAdvancements.class.getDeclaredMethod(
            "registerListeners", AdvancementHolder.class);
        register.setAccessible(true);
        register.invoke(user.getAdvancements(), holder);

        return holder;
    }

    private static JsonArray drops(ServerLevel level, LivingEntity target, double radius) {
        var drops = level.getEntitiesOfClass(ItemEntity.class, target.getBoundingBox().inflate(radius));
        drops.sort(java.util.Comparator.comparing((ItemEntity drop) -> item(drop.getItem()))
            .thenComparingDouble(Entity::getX).thenComparingDouble(Entity::getY).thenComparingDouble(Entity::getZ));

        var result = new JsonArray();
        for (var drop : drops) {
            var stack = new JsonObject();
            stack.addProperty("id", item(drop.getItem()));
            stack.addProperty("count", drop.getItem().getCount());

            stack.addProperty("x", drop.getX());
            stack.addProperty("y", drop.getY());
            stack.addProperty("z", drop.getZ());

            result.add(stack);
            drop.discard();
        }

        return result;
    }

    private static JsonObject spearGoal(ServerLevel level, Camel mount, JsonObject input)
        throws ReflectiveOperationException {
        for (var pos : BlockPos.betweenClosed(BLOCK.offset(-2, -1, -2), BLOCK.offset(6, -1, 2))) {
            level.setBlock(pos, Blocks.STONE.defaultBlockState(), 818);
        }

        var rider = EntityTypes.HUSK.create(level, EntitySpawnReason.COMMAND);
        var victim = EntityTypes.COW.create(level, EntitySpawnReason.COMMAND);
        try {
            rider.setPos(TARGET);
            rider.startRiding(mount, true, true);
            rider.setOnGround(true);
            mount.setOnGround(true);
            victim.setPos(TARGET.add(4, 0, 0));
            rider.setTarget(victim);
            rider.setItemSlot(EquipmentSlot.MAINHAND, new ItemStack(Items.IRON_SPEAR));

            var chargeSpeed = input.get("chargeSpeed").getAsDouble();
            var goal = new SpearUseGoal<>(rider, chargeSpeed, 1, 6, 2);
            goal.start();
            goal.tick();

            var navigation = rider.getNavigation();
            if (!navigation.isInProgress()) {
                throw new IllegalStateException("The mounted goal did not start navigation");
            }

            var result = new JsonObject();
            result.addProperty("navigationSpeed", field(PathNavigation.class, "speedModifier").getDouble(navigation));
            return result;
        } finally {
            rider.discard();
            victim.discard();
            for (var pos : BlockPos.betweenClosed(BLOCK.offset(-2, -1, -2), BLOCK.offset(6, -1, 2))) {
                level.setBlock(pos, Blocks.AIR.defaultBlockState(), 818);
            }
        }
    }

    private static JsonObject charge(Camel mount) throws ReflectiveOperationException {
        mount.getAttribute(Attributes.MOVEMENT_SPEED).setBaseValue(0.1);
        mount.setYRot(0);
        mount.setXRot(0);
        var dash = Camel.class.getDeclaredMethod("executeRidersJump", float.class, Vec3.class);
        dash.setAccessible(true);
        dash.invoke(mount, 1.0f, Vec3.ZERO);
        var result = new JsonObject();
        result.addProperty("spearSpeed", mount.chargeSpeedModifier());
        result.addProperty("dashZ", mount.getDeltaMovement().z);
        return result;
    }

    private static JsonObject stand(ServerPlayer user, ArmorStand stand, List<Packet<?>> packets,
        JsonObject input, RandomSource random) {
        stand.setShowArms(true);
        stand.getAttribute(Attributes.SCALE).setBaseValue(input.get("scale").getAsDouble());
        if (input.get("kind").getAsString().equals("stand_take")) {
            stand.setItemSlot(EquipmentSlot.HEAD, new ItemStack(Items.IRON_HELMET));
            stand.setItemSlot(EquipmentSlot.CHEST, new ItemStack(Items.IRON_CHESTPLATE));
        } else {
            user.setItemInHand(InteractionHand.MAIN_HAND, new ItemStack(Items.IRON_HELMET));
        }

        random.setSeed(input.get("resetSeed").getAsLong());
        packets.clear();

        click(user, stand, input.get("height").getAsDouble(), false);
        var result = new JsonObject();
        result.addProperty("hand", item(user.getMainHandItem()));
        result.addProperty("head", item(stand.getItemBySlot(EquipmentSlot.HEAD)));
        result.addProperty("chest", item(stand.getItemBySlot(EquipmentSlot.CHEST)));
        result.add("sounds", sounds(packets));
        result.addProperty("nextEntityInt", random.nextInt());
        return result;
    }

    private static JsonObject milk(ServerPlayer user, LivingEntity cow) {
        user.setItemInHand(InteractionHand.MAIN_HAND, new ItemStack(Items.BUCKET));
        click(user, cow, 1, false);
        var result = new JsonObject();
        result.addProperty("hand", item(user.getMainHandItem()));
        return result;
    }

    private static void click(ServerPlayer user, LivingEntity target, double height, boolean secondaryAction) {
        user.connection.handleInteract(new ServerboundInteractPacket(target.getId(), InteractionHand.MAIN_HAND,
            new Vec3(0, height, 0), secondaryAction));
    }

    private static JsonArray sounds(List<Packet<?>> packets) {
        var result = new JsonArray();
        for (var packet : packets) {
            if (packet instanceof ClientboundSoundPacket sound) {
                var observed = new JsonObject();
                observed.addProperty("id", sound.getSound().value().location().toString());
                observed.addProperty("source", sound.getSource().getName());

                observed.addProperty("x", (int) (sound.getX() * 8));
                observed.addProperty("y", (int) (sound.getY() * 8));
                observed.addProperty("z", (int) (sound.getZ() * 8));

                observed.addProperty("volume", sound.getVolume());
                observed.addProperty("pitch", sound.getPitch());
                observed.addProperty("seed", sound.getSeed());

                result.add(observed);
            }
        }

        return result;
    }

    private static String item(ItemStack stack) {
        return BuiltInRegistries.ITEM.getKey(stack.getItem()).toString();
    }

    private static boolean flag(JsonObject input, String name) {
        return input.has(name) && input.get(name).getAsBoolean();
    }

    private static void pool(ServerLevel level, boolean fill) {
        var block = fill ? Blocks.WATER : Blocks.AIR;
        for (var pos : BlockPos.betweenClosed(BLOCK.offset(-1, 0, -1), BLOCK.offset(1, 2, 1))) {
            level.setBlock(pos, block.defaultBlockState(), 818);
        }
    }

    private static Field field(Class<?> owner, String name) throws ReflectiveOperationException {
        var field = owner.getDeclaredField(name);
        field.setAccessible(true);
        return field;
    }

    private static MinecraftServer startServer() throws Exception {
        // The attribute-consumer probe already provides the dedicated void server setup.
        var start = AttributeConsumerFixtures.class.getDeclaredMethod("startServer");
        start.setAccessible(true);
        return (MinecraftServer) start.invoke(null);
    }

    private record EventRecorder(JsonArray events) implements GameEventListener {
        @Override
        public BlockPositionSource getListenerSource() {
            return new BlockPositionSource(BLOCK);
        }

        @Override
        public int getListenerRadius() {
            return 16;
        }

        @Override
        public boolean handleGameEvent(ServerLevel level, Holder<GameEvent> event, GameEvent.Context context,
            Vec3 position) {
            events.add(event.unwrapKey().orElseThrow().identifier().toString());
            return true;
        }
    }
}
