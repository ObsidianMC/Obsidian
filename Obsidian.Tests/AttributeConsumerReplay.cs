#nullable enable

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Tasks;
using Obsidian.API;
using Obsidian.API.ChunkData;
using Obsidian.API.Inventory;
using Obsidian.API.Inventory.DataComponents;
using Obsidian.API.Registries;
using Obsidian.Entities;
using Obsidian.Entities.AI;
using Obsidian.Entities.Factories;
using Obsidian.Nbt;
using Obsidian.Net.Packets.Play.Serverbound;
using Obsidian.Registries;
using Obsidian.Tests.Fakes;
using Obsidian.WorldData;
using Xunit;
using Xunit.Abstractions;
using ServerPlayer = Obsidian.Entities.Player;

namespace Obsidian.Tests;

public sealed class AttributeConsumerReplay(ITestOutputHelper output)
{
    private const string Resistance = "minecraft:knockback_resistance";
    private const string LegacyResistance = "minecraft:generic.knockback_resistance";
    private const string ExplosionResistance = "minecraft:explosion_knockback_resistance";
    private const string Gravity = "minecraft:gravity";
    private const string InteractionRange = "minecraft:entity_interaction_range";
    private const string MovementSpeed = "minecraft:movement_speed";

    private static readonly VectorD Origin = new(8.5, 64, 8.5);

    // Re-record with Obsidian.AssetGenerator/Captures/CaptureAttributeConsumers.ps1.
    [Fact]
    public async Task ReplaysCapturedAttributeConsumers()
    {
        using var fixture = ReadFixture();
        var root = fixture.RootElement;
        Assert.Equal("26.3", root.GetProperty("version").GetString());
        Assert.Matches("^[0-9A-Fa-f]{64}$", root.GetProperty("jarSha256").GetString()!);

        await using var context = TestServerFactory.CreateServer($"attribute-consumers-{Guid.NewGuid():N}");
        var chunk = WorldBlockEntities.AddEmptyChunk(context.World);
        WorldBlockEntities.AddEmptyChunk(context.World, -1, 0);
        var player = TestServerFactory.CreateConnectedPlayer(context.Server, context.World, "capture-player",
            Origin - new VectorD(6, 0, 0));
        Assert.True(context.Server.AddPlayer(player));
        Assert.True(context.World.TryAddPlayer(player));

        var failures = new List<string>();
        foreach (var scenario in root.GetProperty("cases").EnumerateArray())
        {
            var name = scenario.GetProperty("name").GetString()!;
            var differences = await ReplayAsync(context, chunk, player, scenario);
            if (differences.Count == 0)
            {
                output.WriteLine($"MATCH: {name}");
                continue;
            }

            var message = $"{name}: {string.Join(", ", differences)}";
            output.WriteLine($"DIFF: {message}");
            failures.Add(message);
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public async Task BabySpeedFollowsTheLastAgeWrite()
    {
        const string modifierId = "minecraft:baby";
        await using var context = TestServerFactory.CreateServer($"baby-speed-writes-{Guid.NewGuid():N}");
        var zombie = new AgeChangeZombie { Level = context.World };
        zombie.BeforeAttributeLookup = () => zombie.IsBaby = false;

        // Interrupt the first write between publishing its flag and applying its modifier.
        zombie.IsBaby = true;

        Assert.False(zombie.IsBaby);
        Assert.False(zombie.HasModifier(MovementSpeed, modifierId));
    }

    [Fact]
    public async Task ReloadKeepsPermanentSpeedModifiersOnIdleMobs()
    {
        await using var context = TestServerFactory.CreateServer($"saved-mob-speed-{Guid.NewGuid():N}");
        var world = context.World;
        var cases = new[]
        {
            (EntityType.Witch, "minecraft:drinking"),
            (EntityType.Strider, "minecraft:suffocating")
        };

        Assert.All(cases, entry =>
        {
            var (type, modifierId) = entry;
            var mob = CreateMob<Mob>(world, type, Origin);
            mob.MobBitMask |= MobBitmask.NoAi;
            Assert.True(mob.SetAttributeModifier(MovementSpeed, modifierId, 0.125, AttributeOperation.Add));
            var speed = mob.GetAttributeValueDouble(MovementSpeed);

            var restored = CreateMob<Mob>(world, type, Origin);
            restored.ReadSave(SaveMob(mob));

            Assert.True(restored.HasModifier(MovementSpeed, modifierId), $"{type} lost {modifierId} on load");
            Assert.Equal(speed, restored.GetAttributeValueDouble(MovementSpeed));
        });
    }

    private static async Task<List<string>> ReplayAsync(RealServerContext context, Chunk chunk, ServerPlayer player,
        JsonElement scenario)
    {
        var world = context.World;
        var observed = scenario.GetProperty("observed");
        var differences = new List<string>();
        var kind = scenario.GetProperty("kind").GetString();

        switch (kind)
        {
            case "breeze":
                var unresistedBreeze = await BreezeAsync(world, 0, 0);
                var breeze = await BreezeAsync(world, Number(scenario, "resistance"),
                    Number(scenario, "explosionResistance"));
                CompareKnockbackScale(observed, unresistedBreeze, breeze, differences);
                break;
            case "sonic":
                var unresistedSonic = await SonicAsync(world, 0);
                var sonic = await SonicAsync(world, Number(scenario, "resistance"));
                CompareKnockbackScale(observed, unresistedSonic, sonic, differences);
                break;
            case "roar":
                var roar = await RoarAsync(world, Number(scenario, "resistance"),
                    OptionalNumber(scenario, "distance", 1));
                CompareMotion(observed, roar, differences);
                break;
            case "ravager_melee":
                var (extraMotionZ, ravagerMotion) = await RavagerMeleeAsync(world, scenario);
                Compare("extra melee motion Z", Number(observed, "extraMotionZ"), extraMotionZ, differences);
                CompareMotion(observed.GetProperty("ravagerMotion"), ravagerMotion, differences);
                break;
            case "mob_melee":
                CompareMotion(observed, await MobMeleeAsync(world, scenario), differences);
                break;
            case "walking_speed":
                await ReplayWalkingSpeedAsync(world, chunk, scenario, observed.GetProperty("ticks"), differences);
                break;
            case "speed_lifecycle":
                await ReplaySpeedLifecycleAsync(world, observed, differences);
                break;
            case "species_speed":
                await ReplaySpeciesSpeedAsync(world, chunk, scenario, observed, differences);
                break;
            case "ordinary":
                var ordinary = Ordinary(world, scenario);
                CompareMotion(observed, ordinary, differences);
                break;
            case "water":
            case "lava":
                var fluidMotion = FluidMotion(world, chunk, scenario, kind == "lava");
                CompareMotion(observed, fluidMotion, differences);
                break;
            case "squid":
                var (position, motion) = SquidMotion(world, chunk, scenario);
                Compare("y", Number(observed, "y"), position.Y, differences);
                CompareMotion(observed, motion, differences);
                break;
            case "interact":
                var expected = observed.GetProperty("accepted").GetBoolean();
                var actual = await InteractAsync(context, player, scenario);
                if (expected != actual)
                    differences.Add($"accepted expected {expected}, got {actual}");
                break;
            default:
                throw new InvalidDataException($"Unknown scenario kind {kind}");
        }

        return differences;
    }

    private static async Task<double> BreezeAsync(World world, double resistance, double explosionResistance)
    {
        var charge = new BreezeWindCharge(world) { Position = Origin };
        var target = CreateMob<Cow>(world, EntityType.Cow, Origin + new VectorD(1, 0, 0));

        SetAttribute(target, Resistance, resistance);
        SetAttribute(target, ExplosionResistance, explosionResistance);
        Assert.True(world.TryAddEntity(target));

        try
        {
            await (ValueTask)Method<BreezeWindCharge>("BurstAsync").Invoke(charge, [new MobTerrain(world), Origin])!;
            return target.Motion.X;
        }
        finally
        {
            await world.DestroyEntityAsync(target);
        }
    }

    private static async Task<double> SonicAsync(World world, double resistance)
    {
        var warden = CreateMob<Warden>(world, EntityType.Warden, Origin);
        var cow = CreateMob<Cow>(world, EntityType.Cow, Origin + new VectorD(4, 0, 0));

        SetAttribute(cow, Resistance, resistance);
        Assert.True(world.TryAddEntity(cow));

        try
        {
            await (ValueTask)Method<Warden>("FireSonicBoomAsync").Invoke(warden, [cow])!;
            return cow.Motion.X;
        }
        finally
        {
            await world.DestroyEntityAsync(cow);
        }
    }

    private static async Task<VectorD> RoarAsync(World world, double resistance, double distance)
    {
        var ravager = CreateMob<Ravager>(world, EntityType.Ravager, Origin);
        var pillager = CreateMob<Mob>(world, EntityType.Pillager, Origin + new VectorD(distance, 0, 0));

        SetAttribute(pillager, Resistance, resistance);
        DisableGoals(ravager);
        Assert.True(world.TryAddEntity(ravager));
        Assert.True(world.TryAddEntity(pillager));

        try
        {
            // Enter the native roar tick without simulating the preceding stun and unrelated AI.
            SetRavagerTimer(ravager, "roarTicks", 11);
            await ravager.TickAsync();
            return pillager.Motion;
        }
        finally
        {
            await world.DestroyEntityAsync(pillager);
            await world.DestroyEntityAsync(ravager);
        }
    }

    private static async Task<(double ExtraMotionZ, VectorD RavagerMotion)> RavagerMeleeAsync(
        World world, JsonElement scenario)
    {
        var ravager = CreateMob<Ravager>(world, EntityType.Ravager, Origin);
        ravager.Motion = new VectorD(Number(scenario, "motionX"), Number(scenario, "motionY"),
            Number(scenario, "motionZ"));

        var pillager = CreateMob<Mob>(world, EntityType.Pillager, Origin + new VectorD(1, 0, 0));
        SetAttribute(pillager, Resistance, Number(scenario, "resistance"));
        Assert.True(world.TryAddEntity(pillager));

        try
        {
            var health = pillager.Health;

            await ravager.PerformMeleeAttackAsync(pillager);

            Assert.True(pillager.Health < health);

            // At yaw zero the extra knockback is along Z. The damage hit pushes along X.
            return (pillager.Motion.Z, ravager.Motion);
        }
        finally
        {
            await world.DestroyEntityAsync(pillager);
        }
    }

    private static async Task<VectorD> MobMeleeAsync(World world, JsonElement scenario)
    {
        var grounded = Flag(scenario, "grounded");
        var position = grounded ? Origin : Origin + new VectorD(0, 2, 0);
        var attackerOffset = new VectorD(Number(scenario, "attackerX"), 0, OptionalNumber(scenario, "attackerZ", 0));

        var zombie = CreateMob<Zombie>(world, EntityType.Zombie, position + attackerOffset);
        var cow = InitializeCow(new ReplayCow { Level = world }, position);

        if (grounded)
            cow.MovementFlags = MovementFlags.OnGround;
        cow.Motion = new VectorD(Number(scenario, "motionX"), Number(scenario, "motionY"), Number(scenario, "motionZ"));

        var resistance = Number(scenario, "resistance");
        if (scenario.TryGetProperty("canonicalResistance", out var canonical))
        {
            SetAttribute(cow, Resistance, canonical.GetDouble());
            cow.SetLegacyResistance(resistance);
        }
        else
        {
            SetAttribute(cow, Resistance, resistance);
        }

        Assert.IsType<MobRandom>(cow.Random).SetSeed(scenario.GetProperty("seed").GetInt64());
        Assert.True(world.TryAddEntity(cow));

        try
        {
            var health = cow.Health;

            if (Flag(scenario, "rejectedHit"))
            {
                var other = CreateMob<Zombie>(world, EntityType.Zombie, position);
                // Let the winning hit commit while the smaller hit is between its first cooldown check and commit.
                cow.BeforeAbsorb = () => zombie.PerformMeleeAttackAsync(cow).AsTask().GetAwaiter().GetResult();
                await Task.Run(() => cow.DamageCombatAsync(other, 1, CombatDamageKind.Melee).AsTask());
            }
            else
            {
                await zombie.PerformMeleeAttackAsync(cow);
            }

            Assert.True(cow.Health < health);
            return cow.Motion;
        }
        finally
        {
            await world.DestroyEntityAsync(cow);
        }
    }

    private static async Task ReplayWalkingSpeedAsync(World world, Chunk chunk, JsonElement scenario,
        JsonElement observations, List<string> differences)
    {
        var powderSnow = Flag(scenario, "powderSnow");
        var frostEdge = Flag(scenario, "frostEdge");
        if (frostEdge)
            chunk.SetBlock(7, 63, 8, BlocksRegistry.Stone);
        else
            SetWalkway(chunk, BlocksRegistry.Stone, powderSnow ? BlocksRegistry.PowderSnow : BlocksRegistry.Air);

        var start = frostEdge ? Origin + new VectorD(-0.4, 0, 0) : Origin;
        var cow = Flag(scenario, "privateSpeedProperty")
            ? InitializeCow(new ShadowSpeedCow { Level = world }, start)
            : CreateMob<Cow>(world, EntityType.Cow, start);
        cow.MovementFlags = MovementFlags.OnGround;
        cow.Yaw = 270;
        cow.PowderedSnowTicks = (int)OptionalNumber(scenario, "initialFrozenTicks", 0);
        if (frostEdge)
            cow.Motion = new VectorD(0, -0.08, 0);

        foreach (var entry in cow.ActionGoals.Entries)
        {
            cow.ActionGoals.Remove(entry.Id);
        }

        ConfigureWalkingSpeed(cow, scenario);

        Assert.True(world.TryAddEntity(cow));
        try
        {
            var destination = Origin + new VectorD(2, 0, 0);
            var speedModifier = Number(scenario, "speedModifier");
            Assert.Equal(scenario.GetProperty("ticks").GetInt32(), observations.GetArrayLength());
            foreach (var row in observations.EnumerateArray())
            {
                cow.MoveControl.MoveTo(destination, speedModifier);
                await cow.TickAsync();

                var tick = row.GetProperty("tick").GetInt32();
                var expectedSpeed = row.GetProperty("controlSpeed").GetSingle();
                Compare($"tick {tick} control speed", expectedSpeed, cow.MoveControl.Speed, differences);
                Compare($"tick {tick} movement speed attribute", Number(row, "movementSpeedAttribute"),
                    cow.GetAttributeValueDouble(MovementSpeed), differences);
                Compare($"tick {tick} frozen ticks", Number(row, "frozenTicks"), cow.PowderedSnowTicks, differences);
            }
        }
        finally
        {
            await world.DestroyEntityAsync(cow);
            SetWalkway(chunk, BlocksRegistry.Air, BlocksRegistry.Air);
        }
    }

    private static async Task ReplaySpeedLifecycleAsync(World world, JsonElement observed, List<string> differences)
    {
        const int speed = (int)PotionEffect.Speed - 1;
        const int slowness = (int)PotionEffect.Slowness - 1;
        void Check(string phase, Cow mob) => Compare(phase, Number(observed, phase), mob.ControlSpeed, differences);

        var cow = CreateMob<Cow>(world, EntityType.Cow, Origin);
        cow.MobBitMask |= MobBitmask.NoAi;
        cow.AddPotionEffect(speed, 12);
        Check("added", cow);
        cow.AddPotionEffect(speed, 1, 1);
        Check("strengthened", cow);
        await cow.TickAsync();
        Check("hiddenResumed", cow);

        var restored = Assert.IsType<Cow>(EntitySpawner.CreateMob(world, EntityType.Cow));
        restored.ReadSave(SaveMob(cow));
        Check("restored", restored);

        Assert.True(VanillaAttributes.TryGetProtocolId(MovementSpeed, out var protocolId));
        var packet = restored.CreateAttributesPacket(changedOnly: false);
        var attribute = Assert.Single(packet!.Attributes, entry => entry.ProtocolId == protocolId);
        var modifier = attribute.Modifiers.FirstOrDefault(entry => entry.Id == "minecraft:effect.speed");
        Compare("restoredModifierAmount", Number(observed, "restoredModifierAmount"), modifier.Amount, differences);

        restored.AddPotionEffect(slowness, 10);
        Check("slowed", restored);
        restored.RemovePotionEffect(slowness);
        Check("removedSlowness", restored);
        restored.ClearPotionEffects();
        Check("cleared", restored);

        restored.AddPotionEffect(speed, 1);
        restored.Health = 0;
        await restored.TickAsync();
        Check("expiredWhileDead", restored);
    }

    private static async Task ReplaySpeciesSpeedAsync(
        World world, Chunk chunk, JsonElement scenario, JsonElement observed, List<string> differences)
    {
        var species = scenario.GetProperty("species").GetString();
        var type = species switch
        {
            "zombie" => EntityType.Zombie,
            "husk" => EntityType.Husk,
            "drowned" => EntityType.Drowned,
            "zombie_villager" => EntityType.ZombieVillager,
            "piglin" => EntityType.Piglin,
            "zombified_piglin" => EntityType.ZombifiedPiglin,
            "witch" => EntityType.Witch,
            "strider" => EntityType.Strider,
            "ravager" => EntityType.Ravager,
            _ => throw new InvalidDataException($"Unknown species {species}")
        };

        var mob = CreateMob<Mob>(world, type, Origin);
        DisableGoals(mob);
        ConfigureWalkingSpeed(mob, scenario);

        void Check(string phase, string? modifierId = null) =>
            CompareSpeciesSpeed(mob, phase, modifierId, observed.GetProperty(phase), differences);

        Assert.True(world.TryAddEntity(mob));
        try
        {
            switch ((object)mob)
            {
                case ZombifiedPiglin piglin:
                    await ReplayAngerSpeedAsync(piglin, scenario, observed, differences);
                    break;
                case Zombie or Piglin:
                    var ageable = (IAgeable)mob;
                    ageable.IsBaby = true;
                    Check("baby", "minecraft:baby");
                    ageable.IsBaby = false;
                    Check("adult", "minecraft:baby");
                    break;
                case Witch witch:
                    // Run the potion decision with the same random stream as the native aiStep capture.
                    var tick = Method<Witch>("TickMobAsync");
                    witch.Health = 10;
                    Assert.IsType<MobRandom>(witch.Random).SetSeed(scenario.GetProperty("seed").GetInt64());

                    await (ValueTask)tick.Invoke(witch, null)!;
                    Check("drinking", "minecraft:drinking");

                    for (var elapsed = 0; elapsed < 32; elapsed++)
                    {
                        await (ValueTask)tick.Invoke(witch, null)!;
                    }

                    Check("lastDrinkingTick", "minecraft:drinking");

                    await (ValueTask)tick.Invoke(witch, null)!;
                    Check("finished", "minecraft:drinking");
                    break;
                case Strider strider:
                    chunk.SetBlock(8, 63, 8, BlocksRegistry.Stone);

                    try
                    {
                        await strider.TickAsync();
                        Check("cold", "minecraft:suffocating");

                        strider.Position = Origin;
                        strider.Motion = VectorD.Zero;
                        chunk.SetBlock(8, 63, 8, BlocksRegistry.Lava);

                        await strider.TickAsync();
                        Check("warm", "minecraft:suffocating");
                    }
                    finally
                    {
                        chunk.SetBlock(8, 63, 8, BlocksRegistry.Air);
                    }

                    break;
                case Ravager ravager:
                    await ReplayRavagerSpeedAsync(world, ravager, scenario, observed, differences);
                    break;
            }
        }
        finally
        {
            await world.DestroyEntityAsync(mob);
        }
    }

    private static async Task ReplayAngerSpeedAsync(
        ZombifiedPiglin piglin, JsonElement scenario, JsonElement observed, List<string> differences)
    {
        var expires = Flag(scenario, "angerExpires");
        var destination = Origin + new VectorD(2, 0, 0);

        piglin.IsBaby = Flag(scenario, "baby");
        piglin.AngerTicks = expires ? 2 : 40;

        foreach (var phase in new[] { "angry", "calm" })
        {
            if (expires)
            {
                piglin.MoveControl.MoveTo(destination, 1);
            }
            else if (phase == "calm")
            {
                piglin.AngerTicks = 0;
            }

            await piglin.TickAsync();

            var row = observed.GetProperty(phase);
            CompareSpeciesSpeed(piglin, phase, "minecraft:attacking", row, differences);
            if (row.TryGetProperty("moveControlSpeed", out var controlSpeed))
            {
                Compare($"{phase} move control speed", controlSpeed.GetSingle(), piglin.MoveControl.Speed, differences);
            }
        }
    }

    private static async Task ReplayRavagerSpeedAsync(
        World world, Ravager ravager, JsonElement scenario, JsonElement observed, List<string> differences)
    {
        if (Flag(scenario, "hasTarget"))
        {
            ravager.AttackTarget = CreateMob<Cow>(world, EntityType.Cow, Origin + new VectorD(3, 0, 0));
        }

        if (scenario.TryGetProperty("timer", out var timer))
        {
            SetRavagerTimer(ravager, timer.GetString() + "Ticks", 1);
        }

        if (!Flag(scenario, "riding"))
        {
            await TickRavagerAsync(ravager, "firstTick", observed, differences);
            await TickRavagerAsync(ravager, "secondTick", observed, differences);
            return;
        }

        var vehicle = CreateMob<Cow>(world, EntityType.Cow, Origin);
        Assert.True(world.TryAddEntity(vehicle));
        try
        {
            Assert.True(ravager.Ride(vehicle, force: true));
            // A passenger skips travel but still commits its position. An absent region rejects that commit.
            var rejectedPosition = Origin + new VectorD(Region.CubicRegionSize * 16, 0, 0);
            Assert.Null(world.GetRegionForLocation(rejectedPosition));
            ravager.Position = rejectedPosition;
            await TickRavagerAsync(ravager, "firstTick", observed, differences);

            ravager.Position = Origin;
            await TickRavagerAsync(ravager, "secondTick", observed, differences);
        }
        finally
        {
            ravager.Position = Origin;
            ravager.LeaveVehicle();
            await world.DestroyEntityAsync(vehicle);
        }
    }

    private static async Task TickRavagerAsync(
        Ravager ravager, string phase, JsonElement observed, List<string> differences)
    {
        await ravager.TickAsync();
        CompareSpeciesSpeed(ravager, phase, null, observed.GetProperty(phase), differences);
    }

    private static void CompareSpeciesSpeed(
        Mob mob, string phase, string? modifierId, JsonElement observed, List<string> differences)
    {
        Assert.True(VanillaAttributes.TryGetProtocolId(MovementSpeed, out var protocolId));
        var packet = mob.CreateAttributesPacket(changedOnly: false);
        var attribute = Assert.Single(packet!.Attributes, entry => entry.ProtocolId == protocolId);
        Compare($"{phase} base", Number(observed, "base"), attribute.Base, differences);
        Compare($"{phase} value", Number(observed, "value"), mob.GetAttributeValueDouble(MovementSpeed), differences);
        Compare($"{phase} control speed", Number(observed, "value"), mob.ControlSpeed, differences);
        if (modifierId is null)
            return;

        var modifier = attribute.Modifiers.FirstOrDefault(entry => entry.Id == modifierId);
        var expectedModifier = observed.TryGetProperty("modifier", out var expected);
        var hasModifier = modifier.Id is not null;
        if (hasModifier != expectedModifier)
        {
            differences.Add($"{phase} {modifierId} presence expected {expectedModifier}, got {hasModifier}");
        }
        else if (expectedModifier)
        {
            var expectedId = expected.GetProperty("id").GetString();
            if (modifier.Id != expectedId)
            {
                differences.Add($"{phase} modifier id expected {expectedId}, got {modifier.Id}");
            }

            Compare($"{phase} {modifierId} amount", Number(expected, "amount"), modifier.Amount, differences);
            var operation = modifier.Operation switch
            {
                AttributeOperation.Add => "add_value",
                AttributeOperation.MulBase => "add_multiplied_base",
                AttributeOperation.MulTotal => "add_multiplied_total",
                _ => throw new InvalidDataException($"Unknown attribute operation {modifier.Operation}")
            };

            var expectedOperation = expected.GetProperty("operation").GetString();
            if (operation != expectedOperation)
            {
                differences.Add($"{phase} {modifierId} operation expected {expectedOperation}, got {operation}");
            }
        }

        var savedAttribute = Assert.Single(mob.SaveAttributes().OfType<NbtCompound>(),
            entry => entry.TryGetTagValue<string>("id", out var id) && id == MovementSpeed);
        var saved = savedAttribute.TryGetTag<NbtList>("modifiers", out var modifiers)
            && modifiers.OfType<NbtCompound>().Any(entry => entry.TryGetTagValue<string>("id", out var id)
                && id == modifierId);
        var expectedSaved = Flag(observed, "saved");
        if (saved != expectedSaved)
        {
            differences.Add($"{phase} {modifierId} saved expected {expectedSaved}, got {saved}");
        }
    }

    private static void DisableGoals(Mob mob)
    {
        foreach (var entry in mob.ActionGoals.Entries)
        {
            mob.ActionGoals.Remove(entry.Id);
        }

        foreach (var entry in mob.TargetGoals.Entries)
        {
            mob.TargetGoals.Remove(entry.Id);
        }
    }

    private static void SetRavagerTimer(Ravager ravager, string field, int ticks) =>
        typeof(Ravager).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(ravager, ticks);

    private static NbtCompound SaveMob(Mob mob)
    {
        using var writer = new RawNbtWriter("");
        mob.WriteSave(writer, writeCompound: false);
        writer.EndCompound();
        return Assert.IsType<NbtCompound>(NbtReader.ReadTag(writer.Data, true, out _));
    }

    private static void ConfigureWalkingSpeed(Mob mob, JsonElement scenario)
    {
        if (scenario.TryGetProperty("baseSpeed", out var baseSpeed))
            Assert.True(mob.TryUpdateAttribute(MovementSpeed, baseSpeed.GetSingle()));
        if (scenario.TryGetProperty("baseMultiplier", out var multiplier))
        {
            Assert.True(mob.SetAttributeModifier(MovementSpeed, "capture:base_multiplier",
                multiplier.GetDouble(), AttributeOperation.MulBase));
        }

        if (scenario.TryGetProperty("speedAmplifier", out var speed))
        {
            mob.AddPotionEffect((int)PotionEffect.Speed - 1, scenario.GetProperty("duration").GetInt32(),
                speed.GetInt32());
        }

        if (scenario.TryGetProperty("slownessAmplifier", out var slowness))
        {
            mob.AddPotionEffect((int)PotionEffect.Slowness - 1, scenario.GetProperty("duration").GetInt32(),
                slowness.GetInt32());
        }
    }

    private static void SetWalkway(Chunk chunk, IBlock floor, IBlock feet)
    {
        for (var x = 7; x <= 12; x++)
        {
            for (var z = 7; z <= 9; z++)
            {
                chunk.SetBlock(x, 63, z, floor);
                chunk.SetBlock(x, 64, z, feet);
            }
        }
    }

    private static VectorD Ordinary(World world, JsonElement scenario)
    {
        var cow = InitializeCow(new ReplayCow { Level = world }, Origin);
        cow.MovementFlags = MovementFlags.OnGround;
        Assert.True(cow.TryUpdateAttribute(Resistance, scenario.GetProperty("resistance").GetSingle()));

        if (scenario.TryGetProperty("legacyResistance", out var legacy))
            cow.SetLegacyResistance(legacy.GetDouble());

        if (scenario.TryGetProperty("bootResistance", out var bootResistance))
        {
            var modifier = new AttributeModifier
            {
                Id = AttributeIds.KnockbackResistance,
                Name = "capture:boot_resistance",
                Value = bootResistance.GetDouble(),
                Operation = AttributeOperation.Add,
                Slot = AttributeSlot.Feet
            };

            var boots = new ItemStack(ItemsRegistry.IronBoots, 1, ComponentBuilder.AttributeModifiers with
            {
                Value = [modifier]
            });

            cow.SetEquipment(EquipmentSlot.Boots, boots);
        }

        CombatEffects.Knockback(cow, new VectorD(1, 0, 0), 0.5);
        return cow.Motion;
    }

    private static VectorD FluidMotion(World world, Chunk chunk, JsonElement scenario, bool lava)
    {
        FillPool(chunk, lava ? BlocksRegistry.Lava : BlocksRegistry.Water);

        var slimeFloor = Flag(scenario, "slimeFloor");
        if (slimeFloor)
            chunk.SetBlock(8, 63, 8, BlocksRegistry.SlimeBlock);

        try
        {
            var position = new VectorD(Origin.X, Number(scenario, "y"), Origin.Z);
            var type = scenario.TryGetProperty("mob", out var traveler) ? traveler.GetString() : "cow";
            var mob = type switch
            {
                "cow" => CreateMob<Mob>(world, EntityType.Cow, position),
                "ghast" => CreateMob<Mob>(world, EntityType.Ghast, position),
                "happy_ghast" => CreateMob<Mob>(world, EntityType.HappyGhast, position),
                _ => throw new InvalidDataException($"Unknown fluid traveler {type}")
            };

            SetAttribute(mob, Gravity, Number(scenario, "gravity"));
            mob.Motion = new VectorD(OptionalNumber(scenario, "motionX", 0), Number(scenario, "motionY"), 0);
            mob.NoGravity = Flag(scenario, "noGravity");
            mob.Sprinting = Flag(scenario, "sprinting");
            if (Flag(scenario, "slowFalling"))
                mob.AddPotionEffect((int)PotionEffect.SlowFalling - 1, 100);
            Assert.True(lava ? mob.InLava : mob.InWater);

            // MoveControl supplies an acceleration. The vanilla capture passes raw fluid travel input.
            var inputY = OptionalNumber(scenario, "inputY", 0);
            mob.MoveControl.Acceleration = new VectorD(0, inputY * 0.02f, 0);

            Method<Mob>("Travel").Invoke(mob, null);
            return mob.Motion;
        }
        finally
        {
            FillPool(chunk, BlocksRegistry.Air);
            if (slimeFloor)
                chunk.SetBlock(8, 63, 8, BlocksRegistry.Air);
        }
    }

    private static (VectorD Position, VectorD Motion) SquidMotion(World world, Chunk chunk, JsonElement scenario)
    {
        var lava = Flag(scenario, "lava");
        if (lava)
            FillPool(chunk, BlocksRegistry.Lava);
        try
        {
            var start = lava ? Origin + new VectorD(0, 0.5, 0) : Origin;
            var squid = CreateMob<Squid>(world, EntityType.Squid, start);
            SetAttribute(squid, Gravity, Number(scenario, "gravity"));
            squid.NoGravity = Flag(scenario, "noGravity");
            squid.Motion = new VectorD(OptionalNumber(scenario, "motionX", 0), Number(scenario, "motionY"), 0);
            if (Flag(scenario, "slowFalling"))
                squid.AddPotionEffect((int)PotionEffect.SlowFalling - 1, 100);

            var position = (VectorD)Method<Squid>("Travel").Invoke(squid, null)!;
            return (position, squid.Motion);
        }
        finally
        {
            if (lava)
                FillPool(chunk, BlocksRegistry.Air);
        }
    }

    private static async Task<bool> InteractAsync(RealServerContext context, ServerPlayer player, JsonElement scenario)
    {
        player.GameMode = Flag(scenario, "creative") ? GameMode.Creative : GameMode.Survival;
        player.Inventory.SetItem(player.CurrentHeldItemSlot, new ItemStack(ItemsRegistry.IronHelmet));
        player.RemoveAttributeModifier(InteractionRange, "capture:base");
        player.RemoveAttributeModifier(InteractionRange, "capture:reach");
        SetAttribute(player, InteractionRange, Number(scenario, "reach"));
        if (scenario.TryGetProperty("reachMultiplier", out var multiplier))
        {
            Assert.True(player.SetAttributeModifier(InteractionRange, "capture:reach",
                multiplier.GetDouble(), AttributeOperation.MulTotal));
        }

        var stand = new ArmorStand { Level = context.World, EntityId = Server.GetNextEntityId() };
        var offset = Number(scenario, "gap") + stand.Dimension.Width / 2.0;
        var crossRegion = Flag(scenario, "crossRegion");
        if (crossRegion)
            offset = -offset;

        stand.Position = player.Position + new VectorD(offset, 0, 0);
        Assert.True(context.World.TryAddEntity(stand));
        if (!crossRegion)
            ((IPlayer)player).TrackEntity(stand);

        try
        {
            await SendInteractionAsync(context, player, stand.EntityId);
            return stand.GetEquipment(EquipmentSlot.Helmet).Is(ItemsRegistry.IronHelmet);
        }
        finally
        {
            ((IPlayer)player).UntrackEntity(stand.EntityId);
            await context.World.DestroyEntityAsync(stand);
        }
    }

    private static async Task SendInteractionAsync(RealServerContext context, ServerPlayer player, int entityId)
    {
        var packet = new InteractPacket();
        typeof(InteractPacket).GetProperty(nameof(InteractPacket.EntityId))!.SetValue(packet, entityId);
        typeof(InteractPacket).GetProperty(nameof(InteractPacket.Hand))!.SetValue(packet, InteractionHand.MainHand);
        typeof(InteractPacket).GetProperty(nameof(InteractPacket.Location))!.SetValue(packet, new VectorF(0, 1, 0));
        await packet.HandleAsync(context.Server, player);
        await context.World.RunQueuedEntityActionsAsync();
    }

    private static T CreateMob<T>(World world, EntityType type, VectorD position) where T : Mob
    {
        var mob = Assert.IsAssignableFrom<T>(EntitySpawner.CreateMob(world, type));
        mob.EntityId = Server.GetNextEntityId();
        mob.Position = position;
        mob.InitializeAi(false);
        return mob;
    }

    private static T InitializeCow<T>(T mob, VectorD position) where T : Cow
    {
        mob.EntityId = Server.GetNextEntityId();
        mob.Position = position;
        mob.InitializeAi(false);
        return mob;
    }

    private sealed class ReplayCow : Cow
    {
        internal Action? BeforeAbsorb { get; set; }

        internal void SetLegacyResistance(double resistance) => Attributes[LegacyResistance] = resistance;

        private protected override bool TryAbsorbDamage(float amount, CombatDamageKind kind)
        {
            var before = BeforeAbsorb;
            BeforeAbsorb = null;
            before?.Invoke();
            return base.TryAbsorbDamage(amount, kind);
        }
    }

    private sealed class ShadowSpeedCow : Cow
    {
        private new float MovementSpeed => 1;
    }

    private sealed class AgeChangeZombie : Zombie
    {
        internal Action? BeforeAttributeLookup { get; set; }

        protected override ConcurrentDictionary<string, double> Attributes
        {
            get
            {
                var before = BeforeAttributeLookup;
                BeforeAttributeLookup = null;
                before?.Invoke();
                return base.Attributes;
            }
        }
    }

    private static void SetAttribute(Entity entity, string attribute, double value)
    {
        var amount = value - entity.GetAttributeValueDouble(attribute);
        Assert.True(entity.SetAttributeModifier(attribute, "capture:base", amount, AttributeOperation.Add));
    }

    private static void FillPool(Chunk chunk, IBlock block)
    {
        for (var x = 7; x <= 9; x++)
        {
            for (var y = 64; y <= 66; y++)
            {
                for (var z = 7; z <= 9; z++)
                {
                    chunk.SetBlock(x, y, z, block);
                }
            }
        }
    }

    private static void CompareKnockbackScale(JsonElement observed, double baseline, double actual,
        List<string> differences)
    {
        // Burst exposure and sonic aim affect absolute motion. The paired hits isolate the resistance multiplier.
        if (baseline <= 0)
        {
            differences.Add($"unresisted motion X must be positive, got {baseline:R}");
            return;
        }

        var expected = Number(observed, "motionX") / Number(observed, "unresistedMotionX");
        Compare("knockback scale", expected, actual / baseline, differences);
    }

    private static void CompareMotion(JsonElement observed, VectorD actual, List<string> differences)
    {
        Compare("motion X", Number(observed, "motionX"), actual.X, differences);
        Compare("motion Y", Number(observed, "motionY"), actual.Y, differences);
        Compare("motion Z", Number(observed, "motionZ"), actual.Z, differences);
    }

    private static void Compare(string field, double expected, double actual, List<string> differences)
    {
        if (!double.IsFinite(actual) || Math.Abs(expected - actual) > 1e-12)
            differences.Add($"{field} expected {expected:R}, got {actual:R}");
    }

    private static MethodInfo Method<T>(string name) =>
        typeof(T).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!;

    private static double Number(JsonElement row, string key) => row.GetProperty(key).GetDouble();

    private static double OptionalNumber(JsonElement row, string key, double fallback) =>
        row.TryGetProperty(key, out var value) ? value.GetDouble() : fallback;

    private static bool Flag(JsonElement row, string key) =>
        row.TryGetProperty(key, out var value) && value.GetBoolean();

    private static JsonDocument ReadFixture([CallerFilePath] string source = "") =>
        JsonDocument.Parse(File.ReadAllText(
            Path.Combine(Path.GetDirectoryName(source)!, "Assets", "attribute_consumers.json")));
}
