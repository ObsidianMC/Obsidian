import com.google.gson.GsonBuilder;
import com.google.gson.JsonArray;
import com.google.gson.JsonObject;
import com.google.gson.JsonParser;
import com.mojang.authlib.GameProfile;
import java.nio.file.Files;
import java.nio.file.Path;
import java.nio.file.StandardCopyOption;
import java.util.UUID;
import net.minecraft.core.BlockPos;
import net.minecraft.core.component.DataComponents;
import net.minecraft.network.Connection;
import net.minecraft.network.protocol.Packet;
import net.minecraft.network.protocol.PacketFlow;
import net.minecraft.network.protocol.game.ServerboundInteractPacket;
import net.minecraft.resources.Identifier;
import net.minecraft.server.Main;
import net.minecraft.server.MinecraftServer;
import net.minecraft.server.level.ClientInformation;
import net.minecraft.server.level.ServerLevel;
import net.minecraft.server.level.ServerPlayer;
import net.minecraft.server.network.CommonListenerCookie;
import net.minecraft.server.network.ServerGamePacketListenerImpl;
import net.minecraft.util.ProblemReporter;
import net.minecraft.world.InteractionHand;
import net.minecraft.world.effect.MobEffectInstance;
import net.minecraft.world.effect.MobEffects;
import net.minecraft.world.entity.Entity;
import net.minecraft.world.entity.EntitySpawnReason;
import net.minecraft.world.entity.EntityTypes;
import net.minecraft.world.entity.EquipmentSlot;
import net.minecraft.world.entity.EquipmentSlotGroup;
import net.minecraft.world.entity.LivingEntity;
import net.minecraft.world.entity.Mob;
import net.minecraft.world.entity.ai.attributes.AttributeInstance;
import net.minecraft.world.entity.ai.attributes.AttributeModifier;
import net.minecraft.world.entity.ai.attributes.Attributes;
import net.minecraft.world.entity.ai.behavior.warden.SonicBoom;
import net.minecraft.world.entity.ai.memory.MemoryModuleType;
import net.minecraft.world.entity.monster.Ravager;
import net.minecraft.world.entity.monster.warden.Warden;
import net.minecraft.world.entity.monster.zombie.ZombifiedPiglin;
import net.minecraft.world.entity.projectile.hurtingprojectile.windcharge.BreezeWindCharge;
import net.minecraft.world.item.ItemStack;
import net.minecraft.world.item.Items;
import net.minecraft.world.item.component.ItemAttributeModifiers;
import net.minecraft.world.level.GameType;
import net.minecraft.world.level.block.Blocks;
import net.minecraft.world.level.block.state.BlockState;
import net.minecraft.world.level.storage.TagValueInput;
import net.minecraft.world.level.storage.TagValueOutput;
import net.minecraft.world.phys.Vec3;

/** Captures motion and interaction outcomes from native 26.3 gameplay on the server thread. */
public final class AttributeConsumerFixtures {
    private static final Vec3 ORIGIN = new Vec3(8.5, 64, 8.5);

    public static void main(String[] args) throws Exception {
        var fixture = Path.of(args[0]);
        var root = JsonParser.parseString(Files.readString(fixture)).getAsJsonObject();
        var kind = args.length > 2 ? args[2] : null;
        try {
            if (kind != null && !args[1].equalsIgnoreCase(root.get("jarSha256").getAsString())) {
                throw new IllegalArgumentException("Capture every case when replacing the vanilla jar");
            }

            var server = startServer();
            var level = server.overworld();
            server.submit(() -> level.setChunkForced(0, 0, true)).join();
            server.submit(() -> level.setChunkForced(-1, 0, true)).join();
            var originBlock = BlockPos.containing(ORIGIN);
            var adjacentBlock = new BlockPos(-1, originBlock.getY(), originBlock.getZ());
            var deadline = System.nanoTime() + java.util.concurrent.TimeUnit.SECONDS.toNanos(15);
            while (!server.submit(() -> level.isPositionEntityTicking(originBlock)
                && level.isPositionEntityTicking(adjacentBlock)).join()) {
                if (System.nanoTime() > deadline) {
                    throw new IllegalStateException("The capture chunk did not start ticking entities");
                }

                Thread.sleep(50);
            }

            server.submit(() -> {
                int captured = 0;
                for (var entry : root.getAsJsonArray("cases")) {
                    var input = entry.getAsJsonObject();
                    if (kind != null && !kind.equals(input.get("kind").getAsString())) {
                        continue;
                    }

                    var name = input.get("name").getAsString();
                    try {
                        input.add("observed", capture(level, input));
                        captured++;
                        System.out.println("Captured " + name + ": " + input.get("observed"));
                    } catch (ReflectiveOperationException error) {
                        throw new IllegalStateException(name, error);
                    }
                }

                if (captured == 0) {
                    throw new IllegalArgumentException("No capture cases of kind " + kind);
                }
            }).join();

            root.addProperty("version", server.getServerVersion());
            root.addProperty("jarSha256", args[1]);
            var temporary = Files.createTempFile(fixture.toAbsolutePath().getParent(), "attribute-consumers-", ".tmp");
            try {
                var json = new GsonBuilder().setPrettyPrinting().create().toJson(root);
                Files.writeString(temporary, json + "\n");
                Files.move(temporary, fixture, StandardCopyOption.ATOMIC_MOVE, StandardCopyOption.REPLACE_EXISTING);
            } finally {
                Files.deleteIfExists(temporary);
            }

            Runtime.getRuntime().halt(0);
        } catch (Throwable error) {
            error.printStackTrace();
            Runtime.getRuntime().halt(1);
        }
    }

    private static JsonObject capture(ServerLevel level, JsonObject input) throws ReflectiveOperationException {
        return switch (input.get("kind").getAsString()) {
            case "breeze" -> knockback(breeze(level, 0, 0),
                breeze(level, number(input, "resistance"), number(input, "explosionResistance")));
            case "sonic" -> knockback(sonic(level, 0), sonic(level, number(input, "resistance")));
            case "roar" -> motion(roar(level, number(input, "resistance"), optionalNumber(input, "distance", 1)));
            case "ravager_melee" -> ravagerMelee(level, input);
            case "mob_melee" -> motion(mobMelee(level, input));
            case "walking_speed" -> walkingSpeed(level, input);
            case "speed_lifecycle" -> speedLifecycle(level);
            case "species_speed" -> speciesSpeed(level, input);
            case "ordinary" -> motion(ordinary(level, input));
            case "water" -> movement(level, input, false);
            case "lava" -> movement(level, input, true);
            case "squid" -> squid(level, input);
            case "interact" -> interaction(level, input);
            default -> throw new IllegalArgumentException("Unknown case " + input);
        };
    }

    private static double breeze(ServerLevel level, double resistance, double explosionResistance)
        throws ReflectiveOperationException {
        var charge = EntityTypes.BREEZE_WIND_CHARGE.create(level, EntitySpawnReason.COMMAND);

        var target = EntityTypes.COW.create(level, EntitySpawnReason.COMMAND);
        target.setPos(ORIGIN.add(1, 0, 0));
        target.getAttribute(Attributes.KNOCKBACK_RESISTANCE).setBaseValue(resistance);
        target.getAttribute(Attributes.EXPLOSION_KNOCKBACK_RESISTANCE).setBaseValue(explosionResistance);
        add(level, target);

        try {
            var explode = BreezeWindCharge.class.getDeclaredMethod("explode", Vec3.class);
            explode.setAccessible(true);
            explode.invoke(charge, ORIGIN);

            return target.getDeltaMovement().x;
        } finally {
            target.discard();
        }
    }

    private static double sonic(ServerLevel level, double resistance) throws ReflectiveOperationException {
        var warden = EntityTypes.WARDEN.create(level, EntitySpawnReason.COMMAND);
        warden.setPos(ORIGIN);
        var target = EntityTypes.COW.create(level, EntitySpawnReason.COMMAND);
        target.setPos(ORIGIN.add(4, 0, 0));
        target.getAttribute(Attributes.KNOCKBACK_RESISTANCE).setBaseValue(resistance);
        warden.getBrain().setMemory(MemoryModuleType.ATTACK_TARGET, target);
        var tick = SonicBoom.class.getDeclaredMethod("tick", ServerLevel.class, Warden.class, long.class);
        tick.setAccessible(true);
        tick.invoke(new SonicBoom(), level, warden, level.getGameTime());
        return target.getDeltaMovement().x;
    }

    private static Vec3 roar(ServerLevel level, double resistance, double distance)
        throws ReflectiveOperationException {
        var ravager = EntityTypes.RAVAGER.create(level, EntitySpawnReason.COMMAND);
        ravager.setPos(ORIGIN);

        // An illager takes the roar's push without the damage hit's own knockback.
        var target = EntityTypes.PILLAGER.create(level, EntitySpawnReason.COMMAND);
        target.setPos(ORIGIN.add(distance, 0, 0));
        target.getAttribute(Attributes.KNOCKBACK_RESISTANCE).setBaseValue(resistance);
        add(level, target);

        try {
            var roar = Ravager.class.getDeclaredMethod("roar");
            roar.setAccessible(true);
            roar.invoke(ravager);

            return target.getDeltaMovement();
        } finally {
            target.discard();
        }
    }

    private static JsonObject ravagerMelee(ServerLevel level, JsonObject input) {
        var ravager = EntityTypes.RAVAGER.create(level, EntitySpawnReason.COMMAND);
        ravager.setPos(ORIGIN);
        ravager.setYRot(0);
        ravager.setDeltaMovement(number(input, "motionX"), number(input, "motionY"), number(input, "motionZ"));
        var target = EntityTypes.PILLAGER.create(level, EntitySpawnReason.COMMAND);
        target.setPos(ORIGIN.add(1, 0, 0));
        target.getAttribute(Attributes.KNOCKBACK_RESISTANCE).setBaseValue(number(input, "resistance"));

        if (!ravager.doHurtTarget(level, target)) {
            throw new IllegalStateException("The ravager failed to land its melee attack");
        }

        // At yaw zero the extra knockback is along Z. The damage hit pushes along X.
        var result = new JsonObject();
        result.addProperty("extraMotionZ", target.getDeltaMovement().z);
        result.add("ravagerMotion", motion(ravager.getDeltaMovement()));
        return result;
    }

    private static Vec3 mobMelee(ServerLevel level, JsonObject input) {
        var attacker = EntityTypes.ZOMBIE.create(level, EntitySpawnReason.COMMAND);
        var target = EntityTypes.COW.create(level, EntitySpawnReason.COMMAND);
        var position = flag(input, "grounded") ? ORIGIN : ORIGIN.add(0, 2, 0);
        attacker.setPos(position.add(number(input, "attackerX"), 0, optionalNumber(input, "attackerZ", 0)));
        target.setPos(position);
        target.setOnGround(flag(input, "grounded"));
        target.setDeltaMovement(number(input, "motionX"), number(input, "motionY"), number(input, "motionZ"));
        target.getAttribute(Attributes.KNOCKBACK_RESISTANCE).setBaseValue(number(input, "resistance"));
        target.getRandom().setSeed(input.get("seed").getAsLong());

        if (!attacker.doHurtTarget(level, target)) {
            throw new IllegalStateException("The zombie failed to land its melee attack");
        }

        if (flag(input, "rejectedHit")) {
            var second = EntityTypes.ZOMBIE.create(level, EntitySpawnReason.COMMAND);
            second.setPos(position);
            if (target.hurtServer(level, level.damageSources().mobAttack(second), 1)) {
                throw new IllegalStateException("The smaller hit must be rejected by the hurt cooldown");
            }
        }

        return target.getDeltaMovement();
    }

    private static JsonObject walkingSpeed(ServerLevel level, JsonObject input) {
        var powderSnow = flag(input, "powderSnow");
        var frostEdge = flag(input, "frostEdge");
        var edge = new BlockPos(7, 63, 8);
        if (frostEdge) {
            level.setBlock(edge, Blocks.STONE.defaultBlockState(), 818);
        } else {
            setWalkway(level, Blocks.STONE.defaultBlockState(),
                powderSnow ? Blocks.POWDER_SNOW.defaultBlockState() : Blocks.AIR.defaultBlockState());
        }

        try {
            var cow = EntityTypes.COW.create(level, EntitySpawnReason.COMMAND);
            cow.removeFreeWill();
            var start = frostEdge ? ORIGIN.add(-0.4, 0, 0) : ORIGIN;
            cow.setPos(start);
            cow.setOnGround(true);
            cow.setYRot(270);
            cow.setTicksFrozen((int)optionalNumber(input, "initialFrozenTicks", 0));
            if (frostEdge) {
                cow.setDeltaMovement(0, -0.08, 0);
            }

            var speed = cow.getAttribute(Attributes.MOVEMENT_SPEED);
            configureWalkingSpeed(input, cow, speed);

            var observations = new JsonArray();
            var destination = ORIGIN.add(2, 0, 0);
            var speedModifier = number(input, "speedModifier");
            var ticks = input.get("ticks").getAsInt();
            for (int tick = 1; tick <= ticks; tick++) {
                cow.getMoveControl().setWantedPosition(destination.x, destination.y, destination.z, speedModifier);
                cow.commonTick();
                cow.tick();

                if (frostEdge && (!cow.isSupportedBy(edge) || cow.getBlockX() != 8)) {
                    throw new IllegalStateException("The thawing cow left the edge of its support at tick " + tick);
                }

                var row = new JsonObject();
                row.addProperty("tick", tick);
                row.addProperty("controlSpeed", cow.getSpeed());
                row.addProperty("movementSpeedAttribute", speed.getValue());
                row.addProperty("frozenTicks", cow.getTicksFrozen());
                observations.add(row);
            }

            var result = new JsonObject();
            result.add("ticks", observations);
            return result;
        } finally {
            setWalkway(level, Blocks.AIR.defaultBlockState(), Blocks.AIR.defaultBlockState());
        }
    }

    private static JsonObject speedLifecycle(ServerLevel level) {
        var cow = EntityTypes.COW.create(level, EntitySpawnReason.COMMAND);
        cow.setPos(ORIGIN);
        cow.setNoAi(true);
        var result = new JsonObject();

        cow.addEffect(new MobEffectInstance(MobEffects.SPEED, 12));
        recordSpeed(result, "added", cow);
        cow.addEffect(new MobEffectInstance(MobEffects.SPEED, 1, 1));
        recordSpeed(result, "strengthened", cow);
        cow.tick();
        recordSpeed(result, "hiddenResumed", cow);

        var saved = TagValueOutput.createWithContext(ProblemReporter.DISCARDING, level.registryAccess());
        cow.saveWithoutId(saved);
        var restored = EntityTypes.COW.create(level, EntitySpawnReason.LOAD);
        restored.load(TagValueInput.create(ProblemReporter.DISCARDING, level.registryAccess(), saved.buildResult()));
        recordSpeed(result, "restored", restored);
        var speedModifier = restored.getAttribute(Attributes.MOVEMENT_SPEED).getModifier(
            Identifier.withDefaultNamespace("effect.speed"));
        result.addProperty("restoredModifierAmount", speedModifier.amount());

        restored.addEffect(new MobEffectInstance(MobEffects.SLOWNESS, 10));
        recordSpeed(result, "slowed", restored);
        restored.removeEffect(MobEffects.SLOWNESS);
        recordSpeed(result, "removedSlowness", restored);
        restored.removeAllEffects();
        recordSpeed(result, "cleared", restored);

        restored.addEffect(new MobEffectInstance(MobEffects.SPEED, 1));
        restored.setHealth(0);
        restored.tick();
        recordSpeed(result, "expiredWhileDead", restored);
        return result;
    }

    private static void recordSpeed(JsonObject result, String key, LivingEntity entity) {
        result.addProperty(key, entity.getAttributeValue(Attributes.MOVEMENT_SPEED));
    }

    private static JsonObject speciesSpeed(ServerLevel level, JsonObject input) throws ReflectiveOperationException {
        var result = new JsonObject();
        var species = input.get("species").getAsString();
        switch (species) {
            case "zombie", "husk", "drowned", "zombie_villager", "piglin" -> {
                var mob = switch (species) {
                    case "zombie" -> EntityTypes.ZOMBIE.create(level, EntitySpawnReason.COMMAND);
                    case "husk" -> EntityTypes.HUSK.create(level, EntitySpawnReason.COMMAND);
                    case "drowned" -> EntityTypes.DROWNED.create(level, EntitySpawnReason.COMMAND);
                    case "zombie_villager" -> EntityTypes.ZOMBIE_VILLAGER.create(level, EntitySpawnReason.COMMAND);
                    default -> EntityTypes.PIGLIN.create(level, EntitySpawnReason.COMMAND);
                };

                var speed = mob.getAttribute(Attributes.MOVEMENT_SPEED);
                configureWalkingSpeed(input, mob, speed);

                mob.setBaby(true);
                result.add("baby", observeSpeed(speed, "baby"));

                mob.setBaby(false);
                result.add("adult", observeSpeed(speed, "baby"));
            }

            case "zombified_piglin" -> {
                var mob = EntityTypes.ZOMBIFIED_PIGLIN.create(level, EntitySpawnReason.COMMAND);
                var speed = mob.getAttribute(Attributes.MOVEMENT_SPEED);
                configureWalkingSpeed(input, mob, speed);
                mob.setBaby(flag(input, "baby"));

                if (flag(input, "angerExpires")) {
                    return captureAngerExpiry(level, mob, speed);
                }

                var aiStep = ZombifiedPiglin.class.getDeclaredMethod("customServerAiStep", ServerLevel.class);
                aiStep.setAccessible(true);

                mob.setTimeToRemainAngry(40);
                aiStep.invoke(mob, level);
                result.add("angry", observeSpeed(speed, "attacking"));

                mob.setPersistentAngerEndTime(-1);
                aiStep.invoke(mob, level);
                result.add("calm", observeSpeed(speed, "attacking"));
            }

            case "witch" -> {
                var mob = EntityTypes.WITCH.create(level, EntitySpawnReason.COMMAND);
                var speed = mob.getAttribute(Attributes.MOVEMENT_SPEED);
                configureWalkingSpeed(input, mob, speed);
                mob.setPos(ORIGIN);
                mob.removeFreeWill();
                mob.setHealth(10);
                mob.getRandom().setSeed(input.get("seed").getAsLong());

                mob.aiStep();
                result.add("drinking", observeSpeed(speed, "drinking"));
                for (int tick = 0; tick < 32; tick++) {
                    mob.aiStep();
                }

                result.add("lastDrinkingTick", observeSpeed(speed, "drinking"));
                mob.aiStep();
                result.add("finished", observeSpeed(speed, "drinking"));
            }
            case "strider" -> {
                var mob = EntityTypes.STRIDER.create(level, EntitySpawnReason.COMMAND);
                var speed = mob.getAttribute(Attributes.MOVEMENT_SPEED);
                configureWalkingSpeed(input, mob, speed);
                mob.removeFreeWill();
                mob.setPos(ORIGIN);

                var below = BlockPos.containing(ORIGIN).below();
                level.setBlock(below, Blocks.STONE.defaultBlockState(), 818);

                try {
                    mob.tick();
                    result.add("cold", observeSpeed(speed, "suffocating"));

                    mob.setPos(ORIGIN);
                    mob.setDeltaMovement(Vec3.ZERO);
                    level.setBlock(below, Blocks.LAVA.defaultBlockState(), 818);
                    mob.tick();
                    result.add("warm", observeSpeed(speed, "suffocating"));
                } finally {
                    level.setBlock(below, Blocks.AIR.defaultBlockState(), 818);
                }
            }

            case "ravager" -> {
                var mob = EntityTypes.RAVAGER.create(level, EntitySpawnReason.COMMAND);
                var speed = mob.getAttribute(Attributes.MOVEMENT_SPEED);
                configureWalkingSpeed(input, mob, speed);
                mob.removeFreeWill();
                mob.setPos(ORIGIN);

                if (flag(input, "hasTarget")) {
                    var target = EntityTypes.COW.create(level, EntitySpawnReason.COMMAND);
                    target.setPos(ORIGIN.add(3, 0, 0));
                    mob.setTarget(target);
                }

                if (input.has("timer")) {
                    var field = switch (input.get("timer").getAsString()) {
                        case "attack" -> "attackTick";
                        case "stun" -> "stunnedTick";
                        case "roar" -> "roarTick";
                        default -> throw new IllegalArgumentException("Unknown ravager timer");
                    };

                    var timer = Ravager.class.getDeclaredField(field);
                    timer.setAccessible(true);
                    timer.setInt(mob, 1);
                }

                var riding = flag(input, "riding");
                if (riding) {
                    var vehicle = EntityTypes.COW.create(level, EntitySpawnReason.COMMAND);
                    vehicle.setPos(ORIGIN);
                    if (!mob.startRiding(vehicle, true, false)) {
                        throw new IllegalStateException("Ravager did not board its vehicle");
                    }
                }

                for (var phase : new String[] {"firstTick", "secondTick"}) {
                    if (riding) {
                        mob.rideTick();
                    } else {
                        mob.aiStep();
                    }

                    result.add(phase, observeSpeed(speed, null));
                }
            }
            default -> throw new IllegalArgumentException("Unknown species " + species);
        }

        return result;
    }

    private static JsonObject captureAngerExpiry(ServerLevel level, ZombifiedPiglin mob, AttributeInstance speed)
        throws ReflectiveOperationException {
        mob.setPos(ORIGIN);
        mob.removeFreeWill();
        var aiStep = Mob.class.getDeclaredMethod("serverAiStep");
        aiStep.setAccessible(true);
        var destination = ORIGIN.add(2, 0, 0);
        var levelData = level.getServer().getWorldData().overworldData();
        var initialTime = level.getGameTime();
        mob.setTimeToRemainAngry(1);

        var result = new JsonObject();
        try {
            for (var phase : new String[] {"angry", "calm"}) {
                mob.getMoveControl().setWantedPosition(destination.x, destination.y, destination.z, 1);
                aiStep.invoke(mob);
                var observed = observeSpeed(speed, "attacking");
                observed.addProperty("moveControlSpeed", mob.getSpeed());
                result.add(phase, observed);
                levelData.setGameTime(initialTime + 1);
            }
        } finally {
            levelData.setGameTime(initialTime);
        }

        return result;
    }

    private static JsonObject observeSpeed(AttributeInstance speed, String modifierPath) {
        var result = new JsonObject();
        result.addProperty("base", speed.getBaseValue());
        result.addProperty("value", speed.getValue());
        if (modifierPath == null) {
            return result;
        }

        var id = Identifier.withDefaultNamespace(modifierPath);
        var modifier = speed.getModifier(id);
        if (modifier != null) {
            var observed = new JsonObject();
            observed.addProperty("id", modifier.id().toString());
            observed.addProperty("amount", modifier.amount());
            observed.addProperty("operation", modifier.operation().getSerializedName());
            result.add("modifier", observed);
        }

        result.addProperty("saved", speed.pack().modifiers().stream().anyMatch(entry -> entry.id().equals(id)));
        return result;
    }

    private static void configureWalkingSpeed(JsonObject input, LivingEntity mob, AttributeInstance speed) {
        if (input.has("baseSpeed")) {
            speed.setBaseValue(number(input, "baseSpeed"));
        }

        if (input.has("baseMultiplier")) {
            speed.addTransientModifier(new AttributeModifier(Identifier.parse("capture:base_multiplier"),
                number(input, "baseMultiplier"), AttributeModifier.Operation.ADD_MULTIPLIED_BASE));
        }

        if (input.has("speedAmplifier")) {
            mob.addEffect(new MobEffectInstance(MobEffects.SPEED, input.get("duration").getAsInt(),
                input.get("speedAmplifier").getAsInt()));
        }

        if (input.has("slownessAmplifier")) {
            mob.addEffect(new MobEffectInstance(MobEffects.SLOWNESS, input.get("duration").getAsInt(),
                input.get("slownessAmplifier").getAsInt()));
        }
    }

    private static void setWalkway(ServerLevel level, BlockState floor, BlockState feet) {
        for (var pos : BlockPos.betweenClosed(new BlockPos(7, 63, 7), new BlockPos(12, 63, 9))) {
            level.setBlock(pos, floor, 818);
            level.setBlock(pos.above(), feet, 818);
        }
    }

    private static Vec3 ordinary(ServerLevel level, JsonObject input) throws ReflectiveOperationException {
        var target = EntityTypes.COW.create(level, EntitySpawnReason.COMMAND);
        target.setPos(ORIGIN);
        target.setOnGround(true);
        var resistance = target.getAttribute(Attributes.KNOCKBACK_RESISTANCE);
        resistance.setBaseValue(number(input, "resistance"));
        if (input.has("bootResistance")) {
            var id = Identifier.parse("capture:boot_resistance");
            var modifier = new AttributeModifier(id, number(input, "bootResistance"),
                AttributeModifier.Operation.ADD_VALUE);
            var boots = new ItemStack(Items.IRON_BOOTS);
            boots.set(DataComponents.ATTRIBUTE_MODIFIERS, ItemAttributeModifiers.EMPTY.withModifierAdded(
                Attributes.KNOCKBACK_RESISTANCE, modifier, EquipmentSlotGroup.FEET));
            target.setItemSlot(EquipmentSlot.FEET, boots);

            var updateEquipment = LivingEntity.class.getDeclaredMethod("detectEquipmentUpdates");
            updateEquipment.setAccessible(true);
            updateEquipment.invoke(target);
            if (!resistance.hasModifier(id)) {
                throw new IllegalStateException("The boots did not contribute their resistance modifier");
            }
        }

        target.knockback(0.5, -1, 0, level.damageSources().generic(), 1);
        return target.getDeltaMovement();
    }

    private static JsonObject movement(ServerLevel level, JsonObject input, boolean lava) {
        var fluid = (lava ? Blocks.LAVA : Blocks.WATER).defaultBlockState();
        fillPool(level, fluid);
        var floor = BlockPos.containing(ORIGIN).below();
        var slimeFloor = flag(input, "slimeFloor");
        if (slimeFloor) {
            level.setBlock(floor, Blocks.SLIME_BLOCK.defaultBlockState(), 818);
        }

        try {
            var mobType = input.has("mob") ? input.get("mob").getAsString() : "cow";
            var mob = switch (mobType) {
                case "ghast" -> EntityTypes.GHAST.create(level, EntitySpawnReason.COMMAND);
                case "happy_ghast" -> EntityTypes.HAPPY_GHAST.create(level, EntitySpawnReason.COMMAND);
                case "cow" -> EntityTypes.COW.create(level, EntitySpawnReason.COMMAND);
                default -> throw new IllegalArgumentException("Unknown fluid traveler " + mobType);
            };

            mob.setPos(ORIGIN.x, number(input, "y"), ORIGIN.z);
            mob.setDeltaMovement(optionalNumber(input, "motionX", 0), number(input, "motionY"), 0);
            mob.setNoGravity(flag(input, "noGravity"));
            mob.setSprinting(flag(input, "sprinting"));
            mob.getAttribute(Attributes.GRAVITY).setBaseValue(number(input, "gravity"));
            if (flag(input, "slowFalling")) {
                mob.addEffect(new MobEffectInstance(MobEffects.SLOW_FALLING, 100));
            }

            mob.baseTick();
            if (!(lava ? mob.isInLava() : mob.isInWater())) {
                throw new IllegalStateException(mobType + " did not enter the capture fluid");
            }

            mob.travel(new Vec3(0, optionalNumber(input, "inputY", 0), 0));
            return motion(mob.getDeltaMovement());
        } finally {
            fillPool(level, Blocks.AIR.defaultBlockState());
            if (slimeFloor) {
                level.setBlock(floor, Blocks.AIR.defaultBlockState(), 818);
            }
        }
    }

    private static JsonObject squid(ServerLevel level, JsonObject input) {
        var lava = flag(input, "lava");
        if (lava) {
            fillPool(level, Blocks.LAVA.defaultBlockState());
        }

        var squid = EntityTypes.SQUID.create(level, EntitySpawnReason.COMMAND);
        try {
            squid.setPos(lava ? ORIGIN.add(0, 0.5, 0) : ORIGIN);
            squid.setDeltaMovement(optionalNumber(input, "motionX", 0), number(input, "motionY"), 0);
            squid.setNoGravity(flag(input, "noGravity"));
            squid.getAttribute(Attributes.GRAVITY).setBaseValue(number(input, "gravity"));
            if (flag(input, "slowFalling")) {
                squid.addEffect(new MobEffectInstance(MobEffects.SLOW_FALLING, 100));
            }

            if (lava) {
                squid.baseTick();
                if (!squid.isInLava()) {
                    throw new IllegalStateException("Squid did not enter the capture lava");
                }
            }

            squid.aiStep();
            var result = motion(squid.getDeltaMovement());
            result.addProperty("y", squid.getY());
            return result;
        } finally {
            if (lava) {
                fillPool(level, Blocks.AIR.defaultBlockState());
            }
        }
    }

    private static void fillPool(ServerLevel level, BlockState block) {
        for (var pos : BlockPos.betweenClosed(new BlockPos(7, 64, 7), new BlockPos(9, 66, 9))) {
            level.setBlock(pos, block, 818);
        }
    }

    private static JsonObject interaction(ServerLevel level, JsonObject input) throws ReflectiveOperationException {
        var server = level.getServer();
        var profile = new GameProfile(new UUID(0, 1), "capture-player");
        var player = new ServerPlayer(server, level, profile, ClientInformation.createDefault());
        var connection = new Connection(PacketFlow.SERVERBOUND);
        var listener = new ServerGamePacketListenerImpl(server, connection, player,
            CommonListenerCookie.createInitial(profile, false)) {
            @Override
            public void send(Packet<?> packet) {
                // The packet listener needs no socket to process the incoming click.
            }
        };

        player.connection = listener;
        var timeout = ServerGamePacketListenerImpl.class.getDeclaredField("clientLoadedTimeoutTimer");
        timeout.setAccessible(true);
        timeout.setInt(listener, 0);
        var playerPosition = ORIGIN.add(-6, 0, 0);
        player.setPos(playerPosition);
        player.setGameMode(flag(input, "creative") ? GameType.CREATIVE : GameType.SURVIVAL);
        player.setItemInHand(InteractionHand.MAIN_HAND, new ItemStack(Items.IRON_HELMET));
        var reach = player.getAttribute(Attributes.ENTITY_INTERACTION_RANGE);
        reach.setBaseValue(number(input, "reach"));
        if (input.has("reachMultiplier")) {
            reach.addTransientModifier(new AttributeModifier(Identifier.parse("capture:reach"),
                number(input, "reachMultiplier"), AttributeModifier.Operation.ADD_MULTIPLIED_TOTAL));
        }

        var target = EntityTypes.ARMOR_STAND.create(level, EntitySpawnReason.COMMAND);
        var offset = number(input, "gap") + target.getBbWidth() / 2.0;
        target.setPos(playerPosition.add(flag(input, "crossRegion") ? -offset : offset, 0, 0));
        add(level, target);
        try {
            if (level.getEntity(target.getId()) != target) {
                throw new IllegalStateException("The packet listener cannot find the stand");
            }

            listener.handleInteract(new ServerboundInteractPacket(target.getId(), InteractionHand.MAIN_HAND,
                new Vec3(0, 1, 0), false));
            var result = new JsonObject();
            result.addProperty("accepted", target.getItemBySlot(EquipmentSlot.HEAD).is(Items.IRON_HELMET));
            return result;
        } finally {
            target.discard();
        }
    }

    private static void add(ServerLevel level, Entity entity) {
        if (!level.addFreshEntity(entity)) {
            throw new IllegalStateException("Cannot add " + entity);
        }
    }

    private static JsonObject knockback(double baseline, double actual) {
        if (baseline <= 0) {
            throw new IllegalStateException("The unresisted hit did not push the entity");
        }

        var result = new JsonObject();
        result.addProperty("unresistedMotionX", baseline);
        result.addProperty("motionX", actual);
        return result;
    }

    private static JsonObject motion(Vec3 motion) {
        var result = new JsonObject();
        result.addProperty("motionX", motion.x);
        result.addProperty("motionY", motion.y);
        result.addProperty("motionZ", motion.z);
        return result;
    }

    private static boolean flag(JsonObject input, String key) {
        return input.has(key) && input.get(key).getAsBoolean();
    }

    private static double number(JsonObject input, String key) {
        return input.get(key).getAsDouble();
    }

    private static double optionalNumber(JsonObject input, String key, double fallback) {
        return input.has(key) ? number(input, key) : fallback;
    }

    private static MinecraftServer startServer() throws Exception {
        Files.writeString(Path.of("eula.txt"), "eula=true\n");
        Files.writeString(Path.of("server.properties"), String.join("\n",
            "level-type=minecraft\\:flat",
            "generator-settings={\"layers\"\\:[{\"block\"\\:\"minecraft\\:air\",\"height\"\\:1}],"
                + "\"biome\"\\:\"minecraft\\:plains\"}",
            "generate-structures=false", "online-mode=false", "server-port=0", "max-tick-time=-1",
            "pause-when-empty-seconds=-1", "view-distance=2", "simulation-distance=2", ""));

        Main.main(new String[] {"--nogui"});

        var hooks = Class.forName("java.lang.ApplicationShutdownHooks").getDeclaredField("hooks");
        hooks.setAccessible(true);
        var threads = (java.util.Map<?, ?>)hooks.get(null);

        for (var hook : threads.keySet()) {
            if (hook.getClass().getName().equals("net.minecraft.server.Main$1")) {
                var reference = hook.getClass().getDeclaredField("val$dedicatedServer");
                reference.setAccessible(true);
                var server = (MinecraftServer)reference.get(hook);
                while (!server.isReady()) {
                    Thread.sleep(50);
                }

                return server;
            }
        }

        throw new IllegalStateException("Dedicated server not found");
    }
}
