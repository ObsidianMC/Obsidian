using Obsidian.API;
using Obsidian.API.AI;
using Obsidian.API.Blocks;
using Obsidian.API.Inventory;
using Obsidian.API.Registries;
using Obsidian.Entities;
using Obsidian.Entities.AI;
using Obsidian.Nbt;
using Obsidian.Registries;
using Obsidian.Tests.Fakes;
using Obsidian.Tests.Utilities;
using Obsidian.WorldData;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace Obsidian.Tests;

/// <summary>
/// Replays <c>mob_target_acquisition.json</c>, recorded from vanilla 26.3 by
/// <c>Obsidian.AssetGenerator/Captures/TargetAcquisitionFixtures.java</c>: a hurt mob's hurt-by goal and whom it
/// alerts, a hive harvest's targets and anger, and a phantom's target as it spawns and as its goal picks one.
/// </summary>
public sealed class MobTargetAcquisitionReplay
{
    private const BlockUpdateFlags Quiet = BlockUpdateFlags.KnownShape | BlockUpdateFlags.SkipOnPlace;

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task HurtByGoalsTargetAndAlertAsVanillasDo()
    {
        using var fixture = ReadFixture();
        var origin = Origin(fixture);

        await FixtureCases.AssertAllAsync(Cases(fixture, "hurtBy"), Name, async input =>
        {
            await using var context = CreateServer("hurt-by");
            var world = context.World;
            var mob = Spawn<Mob>(world, input.GetProperty("mob").GetString()!, origin, [0, 0, 0]);

            var attackerInput = input.GetProperty("attacker");
            var attacker = Spawn<Mob>(world, attackerInput.GetProperty("mob").GetString()!, origin,
                Offset(attackerInput.GetProperty("offset")));
            var prior = Spawn<Mob>(world, "pig", origin, [0, 0, -8]);

            var allies = new List<Mob>();
            foreach (var ally in input.GetProperty("allies").EnumerateArray())
            {
                var spawned = Spawn<Mob>(world, ally.GetProperty("mob").GetString()!, origin,
                    Offset(ally.GetProperty("offset")));
                if (Flag(ally, "hasTarget"))
                    spawned.AttackTarget = prior;

                allies.Add(spawned);
            }

            if (Flag(input, "hiddenAttacker"))
            {
                for (var y = 0; y <= 2; y++)
                {
                    for (var z = -1; z <= 1; z++)
                        world.BlockUpdates.SetBlock(origin + new Vector(2, y, z), BlocksRegistry.Stone, Quiet);
                }
            }

            var observed = input.GetProperty("observed");
            var labels = new Labels(attacker, prior, null);
            // Probe allies first: Bee.hurtServer does not pre-alert them before the hurt bee's goal starts.
            await mob.DamageAsync(attacker, 1);
            if (Flag(input, "probeBeeAlerts"))
            {
                foreach (var ally in allies)
                {
                    var allyGoal = Goal(ally, "minecraft:hurt_by_target");
                    if (allyGoal.CanStart())
                        await allyGoal.StartAsync();
                }

                Assert.Equal(
                    observed.GetProperty("alliesBeforeStart").EnumerateArray().Select(Text),
                    allies.Select(ally => labels.Of(ally.AttackTarget)));
            }

            // The mob's own registered goal decides and starts, as the capture calls vanilla's.
            var goal = Goal(mob, "minecraft:hurt_by_target");
            var canUse = goal.CanStart();
            if (canUse)
                await goal.StartAsync();

            Assert.Equal(observed.GetProperty("canUse").GetBoolean(), canUse);
            Assert.Equal(Text(observed.GetProperty("target")), labels.Of(mob.AttackTarget));
            Assert.Equal(
                observed.GetProperty("allies").EnumerateArray().Select(Text).ToArray(),
                allies.Select(ally => labels.Of(ally.AttackTarget)).ToArray());
            if (Flag(input, "probeBeeAlerts"))
                Assert.Equal(States(observed.GetProperty("allyStates")), await StatesAsync(allies.Cast<Bee>(), labels));
        });
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task HiveHarvestsTargetAndAngerBeesAsVanillasDo()
    {
        using var fixture = ReadFixture();
        var origin = Origin(fixture);

        await FixtureCases.AssertAllAsync(Cases(fixture, "hiveHarvest"), Name, async input =>
        {
            await using var context = CreateServer("hive-harvest");
            var world = context.World;
            PrepareHive(world, origin, input.GetProperty("occupants").GetInt32());

            var prior = Spawn<Mob>(world, "pig", origin, [0, 0, -8]);
            var bees = new List<Bee>();
            foreach (var bee in input.GetProperty("bees").EnumerateArray())
            {
                var spawned = Spawn<Bee>(world, "bee", origin, Offset(bee.GetProperty("offset")));
                if (Flag(bee, "hasTarget"))
                {
                    // Already angry at its target, as the capture's bee is.
                    spawned.AttackTarget = prior;
                    spawned.AngerTicks = 400;
                }

                bees.Add(spawned);
            }

            var player = Player(context, origin, Offset(input.GetProperty("player")));
            player.Inventory.SetItem(36, new ItemStack(ItemsRegistry.Shears, 1));
            await HarvestAsync(context, player, origin);
            var released = world.GetEntitiesInRange((VectorD)origin, 4).OfType<Bee>().Except(bees).ToArray();

            // Targets must already exist when the harvest returns; the next AI step only updates persistent anger.
            var observed = input.GetProperty("observed");
            var labels = new Labels(null, prior, player);
            Assert.Equal(Targets(observed.GetProperty("bees")), bees.Select(bee => labels.Of(bee.AttackTarget)));
            Assert.Equal(
                Targets(observed.GetProperty("released")),
                released.Select(bee => labels.Of(bee.AttackTarget)));
            Assert.Equal(States(observed.GetProperty("bees")), await StatesAsync(bees, labels));
            Assert.Equal(States(observed.GetProperty("released")), await StatesAsync(released, labels));
        });
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task PhantomsSpawnWithoutATargetAndPickOneAsVanillasDo()
    {
        using var fixture = ReadFixture();
        var origin = Origin(fixture);

        await FixtureCases.AssertAllAsync(Cases(fixture, "phantom"), Name, async input =>
        {
            await using var context = CreateServer("phantom");
            var world = context.World;
            var player = Player(context, origin, Offset(input.GetProperty("player")));
            var phantom = SpawnPhantom(world, player);
            var spawn = Offset(input.GetProperty("spawn"));
            phantom.Position = new VectorD(origin.X + spawn[0] + 0.5, origin.Y + spawn[1], origin.Z + spawn[2] + 0.5);
            player.Invisible = Flag(input, "invisible");
            if (Flag(input, "helmet"))
                player.Inventory.SetItem(5, new ItemStack(ItemsRegistry.LeatherHelmet, 1));
            var labels = new Labels(null, null, player);
            var observed = input.GetProperty("observed");
            Assert.Equal(Text(observed.GetProperty("afterInsertion")), labels.Of(phantom.AttackTarget));

            // The phantom's target goal decides on each selector update, as the capture calls vanilla's.
            var goal = Goal(phantom, "minecraft:phantom_attack_player_target");
            var selectedAt = -1;
            for (var update = 1; update <= input.GetProperty("updates").GetInt32() && selectedAt < 0; update++)
            {
                if (!goal.CanStart())
                    continue;

                await goal.StartAsync();
                selectedAt = update;
            }

            Assert.Equal(observed.GetProperty("selectedAtUpdate").GetInt32(), selectedAt);
            Assert.Equal(Text(observed.GetProperty("selected")), labels.Of(phantom.AttackTarget));
            Assert.Equal(observed.GetProperty("controls").GetString(), goal.Controls.ToString().ToLowerInvariant());
        });
    }

    // The spawner's phantom pass, with a random whose draws always spawn: the player's rest timer passes, the group is
    // the largest, and the difficulty check never stops it.
    private static Phantom SpawnPhantom(World world, Entities.Player player)
    {
        world.LevelData.Difficulty = Difficulty.Normal;
        world.DayTime = 18000;
        player.Statistics.Increment("minecraft:time_since_rest", 1_000_000);
        var light = (Vector)player.Position.Floor();
        world.GetLoadedChunk(light.X >> 4, light.Z >> 4)!.SetLightLevel(light.X, light.Y, light.Z, LightType.Sky, 15);

        var spawner = new MobSpawner(world);
        typeof(MobSpawner).GetField("random", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(spawner, new AlwaysSpawns());
        typeof(MobSpawner).GetMethod("TickPhantoms", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(spawner, [new IPlayer[] { player }]);

        return world.GetEntitiesInRange(player.Position, 64).OfType<Phantom>().First();
    }

    private sealed class AlwaysSpawns : Random
    {
        public override int Next(int maxValue) => maxValue - 1;

        public override int Next(int minValue, int maxValue) => minValue;

        public override float NextSingle() => 0;
    }

    private static async Task<string[]> StatesAsync(IEnumerable<Bee> bees, Labels labels)
    {
        var states = new List<string>();
        var step = typeof(Bee).GetMethod("TickMobAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
        foreach (var bee in bees)
        {
            bee.InitializeAi(finalizeSpawn: false);
            await (ValueTask)step.Invoke(bee, null)!;
            states.Add($"{labels.Of(bee.AttackTarget) ?? "null"} angry={bee.AngerTicks > 0}");
        }

        return [.. states];
    }

    private static string[] States(JsonElement rows) =>
    [
        .. rows.EnumerateArray().Select(row =>
            $"{Text(row.GetProperty("target")) ?? "null"} angry={row.GetProperty("angry").GetBoolean()}")
    ];

    private static string?[] Targets(JsonElement rows) =>
        [.. rows.EnumerateArray().Select(row => Text(row.GetProperty("target")))];

    private static void PrepareHive(World world, Vector origin, int occupants)
    {
        var block = BlocksRegistry.Beehive.WithProperty("facing", "south").WithProperty("honey_level", 5);
        world.BlockUpdates.SetBlock(origin, block, Quiet);

        var hive = Assert.IsType<DataBlockEntity>(world.GetResidentBlockEntity(origin));
        var bees = new NbtList(NbtTagType.Compound, "bees");
        for (var i = 0; i < occupants; i++)
        {
            bees.Add(new NbtCompound
            {
                new NbtCompound("entity_data") { new NbtTag<string>("id", "minecraft:bee") },
                new NbtTag<int>("ticks_in_hive", 0),
                new NbtTag<int>("min_ticks_in_hive", 600)
            });
        }

        hive.Set(bees);
    }

    private static async Task HarvestAsync(RealServerContext context, Entities.Player player, Vector origin)
    {
        var world = context.World;
        var use = new BlockUse
        {
            Server = context.Server,
            Level = world,
            Player = player,
            Position = origin,
            Block = world.BlockUpdates.GetBlock(origin),
            BlockEntity = world.GetResidentBlockEntity(origin),
            Face = BlockFace.South,
            Cursor = new VectorD(0.5, 0.5, 0.5),
            Hand = InteractionHand.MainHand,
            HandSlot = player.CurrentHeldItemSlot,
            Item = player.GetHeldItem(),
            UsedItem = player.GetHeldItem() is ItemStack item ? new ItemStack(item, item.Count) : null,
            Sequence = 1
        };

        var behavior = BlocksRegistry.GetUseItemOnBehavior(use.Block.RegistryId);
        Assert.NotNull(behavior);
        Assert.Equal(UseResult.Success, await behavior.UseItemOnAsync(use));
        await world.RunQueuedEntityActionsAsync();
    }

    // How the fixture names a target: the case's attacker, player or prior target, or null.
    private sealed class Labels(IEntity? attacker, IEntity? prior, IEntity? player)
    {
        public string? Of(IEntity? target)
        {
            if (target is null)
                return null;

            if (ReferenceEquals(target, attacker))
                return "attacker";

            if (ReferenceEquals(target, prior))
                return "prior";

            return ReferenceEquals(target, player) ? "player" : "other";
        }
    }

    private static MobGoal Goal(Mob mob, string id) =>
        ((IMob)mob).TargetGoals.Entries.Single(entry => entry.Id == id).Goal;

    private static T Spawn<T>(World world, string name, Vector origin, int[] offset) where T : Mob
    {
        Assert.True(EntityNbt.TryParseType("minecraft:" + name, out var type), name);
        var position = new VectorD(origin.X + offset[0] + 0.5, origin.Y + offset[1], origin.Z + offset[2] + 0.5);
        var mob = Assert.IsAssignableFrom<T>(world.SpawnEntity(position, type));
        mob.PersistenceRequired = true;
        return mob;
    }

    private static Entities.Player Player(RealServerContext context, Vector origin, int[] offset)
    {
        var position = new VectorD(origin.X + offset[0] + 0.5, origin.Y + offset[1], origin.Z + offset[2] + 0.5);
        var player = TestServerFactory.CreateConnectedPlayer(context.Server, context.World, "Harvester", position);
        context.World.TryAddPlayer(player);
        player.GameMode = GameMode.Survival;
        return player;
    }

    // A test server whose chunks around the origin are loaded and empty, enough for every case's mobs.
    private static RealServerContext CreateServer(string name)
    {
        var context = TestServerFactory.CreateServer($"target-acquisition-{name}-{Guid.NewGuid():N}");
        var world = context.World;
        for (var x = -1; x <= 3; x++)
        {
            for (var z = -1; z <= 2; z++)
                world.LoadRegionByChunk(x, z).SetChunk(new Chunk(x, z, world.MinY, world.Height, ChunkGenStage.full));
        }

        return context;
    }

    private static string? Text(JsonElement value) => value.ValueKind == JsonValueKind.Null ? null : value.GetString();

    private static int[] Offset(JsonElement value) => [.. value.EnumerateArray().Select(axis => axis.GetInt32())];

    private static bool Flag(JsonElement input, string name) =>
        input.TryGetProperty(name, out var value) && value.GetBoolean();

    private static string Name(JsonElement input) => input.GetProperty("name").GetString()!;

    private static IEnumerable<JsonElement> Cases(JsonDocument fixture, string group) =>
        fixture.RootElement.GetProperty(group).EnumerateArray();

    private static Vector Origin(JsonDocument fixture)
    {
        var origin = Offset(fixture.RootElement.GetProperty("origin"));
        return new Vector(origin[0], origin[1], origin[2]);
    }

    // Found above the build output, or beside this source file when the output is outside the checkout.
    private static JsonDocument ReadFixture([CallerFilePath] string source = "")
    {
        var beside = Path.Join(Path.GetDirectoryName(source), "Assets", "mob_target_acquisition.json");
        if (File.Exists(beside))
            return JsonDocument.Parse(File.ReadAllText(beside));

        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null;
            directory = directory.Parent)
        {
            var fixture = Path.Join(directory.FullName, "Obsidian.Tests", "Assets", "mob_target_acquisition.json");
            if (File.Exists(fixture))
                return JsonDocument.Parse(File.ReadAllText(fixture));
        }

        throw new FileNotFoundException("Cannot find captured mob_target_acquisition.json within this checkout.");
    }
}
