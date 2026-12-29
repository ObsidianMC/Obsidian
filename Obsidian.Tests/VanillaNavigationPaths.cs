using Obsidian.API;
using Obsidian.API.ChunkData;
using Obsidian.Entities;
using Obsidian.Entities.AI;
using Obsidian.Entities.Factories;
using Obsidian.Registries;
using Obsidian.Tests.Fakes;
using Obsidian.Tests.Utilities;
using Obsidian.WorldData;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;
using Xunit.Abstractions;

namespace Obsidian.Tests;

public sealed class VanillaNavigationPaths(ITestOutputHelper output)
{
    [Fact]
    public async Task LifecycleResetDiscardsDeferredDestinations()
    {
        string[] boundaries = ["unload", "level_change", "removal"];
        await FixtureCases.AssertAllAsync(boundaries, boundary => boundary, async boundary =>
        {
            await using var context = TestServerFactory.CreateServer($"navigation-reset-{Guid.NewGuid():N}");
            await using var destination = TestServerFactory.CreateServer($"navigation-next-{Guid.NewGuid():N}");
            var world = context.World;
            for (var x = -2; x <= 5; x++)
            {
                for (var z = -2; z <= 1; z++)
                {
                    var chunk = new Chunk(x, z);
                    chunk.SetChunkStatus(ChunkGenStage.full);
                    world.LoadRegionByChunk(x, z).SetChunk(chunk);
                }
            }
            Fill(world, new Vector(-24, 64, -24), new Vector(80, 64, 24), BlocksRegistry.Stone);
            var mob = new Zombie { Level = world, Position = new VectorD(0.5, 65, 0.5) };
            mob.InitializeAi(false);
            mob.MovementFlags = MovementFlags.OnGround;
            Assert.True(mob.TryUpdateAttribute("minecraft:generic.follow_range", 16));
            Assert.True(world.TrySpawnEntity(mob, hostOwned: true));
            var target = new Zombie { Level = world, Position = new VectorD(9.5, 65, 0.5) };
            var navigation = Assert.IsType<Navigator>(mob.Navigator);
            Assert.True(navigation.MoveTo(target, 0));
            world.LevelData.GameTime = 100;
            await ChangeBarrier(world, BlocksRegistry.Stone);
            world.LevelData.GameTime = 110;
            await ChangeBarrier(world, BlocksRegistry.Air);

            // These host lifecycle operations cancel ownership of a request, beyond an ordinary goal stop.
            switch (boundary)
            {
                case "unload":
                    navigation.ClearForUnload();
                    break;
                case "level_change":
                    mob.Level = destination.World;
                    mob.InitializeAi(false);
                    break;
                case "removal":
                    await mob.RemoveAsync();
                    break;
            }
            mob.Level.LevelData.GameTime = 121;
            navigation.Tick();

            Assert.Null(navigation.Target);
            Assert.Equal(default, navigation.TargetLocation);
            Assert.Null(navigation.CurrentPath);
            Assert.False(navigation.IsNavigating);
        });
    }

    [Fact]
    public async Task ReplayNativePathSearches()
    {
        using var stream = typeof(VanillaNavigationPaths).Assembly
            .GetManifestResourceStream("Obsidian.Tests.Assets.navigation_paths.json")!;
        using var fixture = JsonDocument.Parse(stream);
        var root = fixture.RootElement;
        Assert.Equal(ServerConstants.ProtocolDescription, root.GetProperty("version").GetString());
        await using var context = TestServerFactory.CreateServer($"navigation-{Guid.NewGuid():N}");
        var world = context.World;
        for (var x = -2; x <= 5; x++)
        {
            for (var z = -2; z <= 1; z++)
            {
                var chunk = new Chunk(x, z);
                chunk.SetChunkStatus(ChunkGenStage.full);
                world.LoadRegionByChunk(x, z).SetChunk(chunk);
            }
        }

        // Mobs are only told of a block change in a chunk that ticks blocks. This covers every block that changes, the
        // distant one too, so that one is left out for its distance.
        using var simulation = world.AddChunkTicket(0, 0, radius: 1);

        // Every captured reference replays and reports together: raw searches, navigation checkpoints, navigation
        // requests, stuck detection and mounted malus.
        var cases = root.GetProperty("cases").EnumerateArray().ToArray();
        var requests = root.GetProperty("navigation").EnumerateArray().ToArray();
        var mounts = root.GetProperty("mounts").EnumerateArray().ToArray();
        var checks = new List<(string Name, Func<Task> Check)>();
        checks.AddRange(cases.Select(row => Check($"search {Name(row)}", () => Replay(world, row))));
        checks.Add(("updates", () => ReplayUpdates(world, root.GetProperty("updates"))));
        checks.Add(("stops", () => ReplayStops(world, root.GetProperty("stops"))));
        checks.AddRange(requests.Select(row =>
            ($"request {Name(row)}", (Func<Task>)(() => ReplayRequest(world, row)))));
        checks.Add(("stuck", () => ReplayStuck(world, root.GetProperty("stuck"))));
        checks.AddRange(mounts.Select(row => ($"mount {Name(row)}", (Func<Task>)(() => ReplayMount(world, row)))));

        await FixtureCases.AssertAllAsync(checks, check => check.Name, check => check.Check());
        output.WriteLine($"Replayed {cases.Length} native path searches, {requests.Length} navigation requests, "
            + $"stuck detection and {mounts.Length} mounts.");
    }

    private static (string, Func<Task>) Check(string name, Action check) => (name, () =>
    {
        check();
        return Task.CompletedTask;
    });

    private static string Name(JsonElement row) => row.GetProperty("name").GetString()!;

    private static void Replay(World world, JsonElement row)
    {
        // Reset the same small terrain between cases; no generation, AI ticking or spawn randomness participates.
        PrepareTerrain(world, row);
        var mob = CreateMob(world, row);
        Assert.True(mob.TryUpdateAttribute("minecraft:generic.follow_range", 16));
        var finder = new PathFinder(mob.PathBody);
        var target = (VectorD)Position(row.GetProperty("target"));
        var reach = row.GetProperty("reach").GetInt32();

        // Reuse the searcher across changes, so a cached follow range or visit budget cannot hide behind construction.
        finder.FindPath(target, reach);
        var followRange = row.GetProperty("followRange").GetSingle();
        Assert.True(mob.TryUpdateAttribute("minecraft:generic.follow_range", followRange));
        finder.RequiredPathLength = row.GetProperty("requiredLength").GetSingle();
        finder.MaxVisitedNodesMultiplier = row.GetProperty("multiplier").GetSingle();

        var path = finder.FindPath(target, reach);

        Assert.NotNull(path);
        var expected = row.GetProperty("nodes").EnumerateArray().Select(Position).ToArray();
        Assert.Equal(expected, path.Nodes.Select(node => (Vector)node.Floor()).ToArray());
        Assert.Equal(row.GetProperty("reached").GetBoolean(), path.ReachedTarget);
        Assert.Equal(row.GetProperty("visited").GetInt32(), finder.VisitedNodes);
    }

    private static Vector Position(JsonElement row) => new(row[0].GetInt32(), row[1].GetInt32(), row[2].GetInt32());

    private static VectorD Point(JsonElement row) => new(row[0].GetDouble(), row[1].GetDouble(), row[2].GetDouble());

    // The base terrain, then the case's ordered fills and block states, as the probe places them.
    private static void PrepareTerrain(World world, JsonElement row)
    {
        Fill(world, new Vector(-24, 63, -24), new Vector(80, 71, 24), BlocksRegistry.Air);
        Fill(world, new Vector(-24, 64, -24), new Vector(80, 64, 24), BlocksRegistry.Stone);
        foreach (var fill in row.GetProperty("fills").EnumerateArray())
        {
            var block = State(fill.GetProperty("block").GetString()!);
            Fill(world, Position(fill.GetProperty("min")), Position(fill.GetProperty("max")), block);
        }
        if (!row.TryGetProperty("blocks", out var blocks))
            return;

        foreach (var placement in blocks.EnumerateArray())
        {
            var position = Position(placement.GetProperty("pos"));
            Fill(world, position, position, State(placement.GetProperty("state").GetString()!));
        }
    }

    private static IBlock State(string text) => BlockProbes.ParseState(text.Contains(':') ? text : $"minecraft:{text}");

    // The case's mob (an adult zombie unless named) with the case's door and floating rules, grounded unless airborne.
    private static PathfinderMob CreateMob(World world, JsonElement row)
    {
        var name = row.TryGetProperty("mob", out var mobName) ? mobName.GetString()! : "zombie";
        var type = Enum.Parse<EntityType>(name.Replace("_", ""), true);
        var mob = Assert.IsAssignableFrom<PathfinderMob>(EntitySpawner.CreateMob(world, type));
        mob.Position = Point(row.GetProperty("start"));
        mob.InitializeAi(false);
        ApplyRules(mob, row);
        Assert.Equal(Flag(row, "inWater"), mob.InWater);
        return mob;
    }

    private static void ApplyRules(PathfinderMob mob, JsonElement row)
    {
        mob.MovementFlags = Flag(row, "airborne") ? MovementFlags.None : MovementFlags.OnGround;
        mob.NavigationBackend.CanOpenDoors = Flag(row, "canOpenDoors");
        mob.NavigationBackend.CanFloat = Flag(row, "canFloat");
    }

    private static bool Flag(JsonElement row, string name) =>
        row.TryGetProperty(name, out var value) && value.GetBoolean();

    // A navigation request through the mob's own navigator, which moves the target onto the terrain surface.
    private static async Task ReplayRequest(World world, JsonElement row)
    {
        PrepareTerrain(world, row);
        var mob = await SpawnNavigatingMob(world, row);
        var navigation = mob.NavigationBackend;
        var reach = row.GetProperty("reach").GetInt32();

        if (row.TryGetProperty("targetEntity", out var entityPosition))
        {
            var target = new Zombie { Level = world, Position = Point(entityPosition) };
            navigation.MoveTo(target, reach);
        }
        else
        {
            navigation.MoveTo(Point(row.GetProperty("request")), reach);
        }

        AssertCheckpoint(navigation, row);
        await world.DestroyEntityAsync(mob);
    }

    private static async Task<PathfinderMob> SpawnNavigatingMob(World world, JsonElement row)
    {
        var mob = CreateMob(world, row);
        mob.EntityId = Obsidian.Server.GetNextEntityId();
        Assert.True(mob.TryUpdateAttribute("minecraft:generic.follow_range", 16));
        Assert.True(world.TrySpawnEntity(mob, hostOwned: true));
        // Spawning initializes the mob's goals again, which can change its path rules.
        ApplyRules(mob, row);
        await world.RunQueuedEntityActionsAsync();
        return mob;
    }

    // Stuck detection's steps: game time, position and the move control's speed are set between navigation ticks.
    private static async Task ReplayStuck(World world, JsonElement scenario)
    {
        PrepareTerrain(world, scenario);
        var mob = await SpawnNavigatingMob(world, scenario);
        var navigation = mob.NavigationBackend;

        await FixtureCases.AssertAllAsync(scenario.GetProperty("steps").EnumerateArray().ToArray(), Name, step =>
        {
            if (step.TryGetProperty("time", out var time))
                world.LevelData.GameTime = time.GetInt64();
            if (step.TryGetProperty("position", out var position))
                mob.Position = Point(position);
            if (step.TryGetProperty("speed", out var speed))
                mob.MoveControl.Speed = speed.GetSingle();
            if (step.TryGetProperty("moveTo", out var destination))
                navigation.MoveTo(Point(destination), 1);

            var ticks = step.TryGetProperty("ticks", out var count) ? count.GetInt32() : 0;
            for (var tick = 0; tick < ticks; tick++)
                navigation.Tick();

            AssertCheckpoint(navigation, step);
            return Task.CompletedTask;
        });
        await world.DestroyEntityAsync(mob);
    }

    // The malus a passenger reads for each path type while riding the case's vehicle.
    private static async Task ReplayMount(World world, JsonElement row)
    {
        var vehicle = Spawn(world, row.GetProperty("vehicle").GetString()!, new VectorD(0.5, 65, 0.5));
        vehicle.AiEnabled = !Flag(row, "vehicleNoAi");
        var passenger = Spawn(world, row.GetProperty("passenger").GetString()!, new VectorD(0.5, 66, 0.5));
        await world.RunQueuedEntityActionsAsync();
        Assert.True(passenger.StartRiding(vehicle));

        var controlled = ReferenceEquals(vehicle.ControllingPassenger, passenger);
        Assert.Equal(row.GetProperty("controlled").GetBoolean(), controlled);
        var differences = row.GetProperty("malus").EnumerateObject()
            .Where(entry => entry.Value.GetSingle() != passenger.GetPathfindingMalus(Enum.Parse<PathType>(entry.Name)))
            .Select(entry => $"{entry.Name}: vanilla {entry.Value.GetSingle()}, Obsidian "
                + passenger.GetPathfindingMalus(Enum.Parse<PathType>(entry.Name)))
            .ToArray();
        Assert.True(differences.Length == 0, string.Join("; ", differences));

        passenger.StopRiding();
        await world.DestroyEntityAsync(passenger);
        await world.DestroyEntityAsync(vehicle);
    }

    private static PathfinderMob Spawn(World world, string name, VectorD position)
    {
        var type = Enum.Parse<EntityType>(name.Replace("_", ""), true);
        var mob = Assert.IsAssignableFrom<PathfinderMob>(EntitySpawner.CreateMob(world, type));
        mob.EntityId = Obsidian.Server.GetNextEntityId();
        mob.Position = position;
        mob.InitializeAi(false);
        Assert.True(world.TrySpawnEntity(mob, hostOwned: true));
        return mob;
    }

    private static async Task ReplayUpdates(World world, JsonElement observations)
    {
        Fill(world, new Vector(-24, 63, -24), new Vector(80, 71, 24), BlocksRegistry.Air);
        Fill(world, new Vector(-24, 64, -24), new Vector(80, 64, 24), BlocksRegistry.Stone);
        var mob = new Zombie { Level = world, Position = new VectorD(0.5, 65, 0.5) };
        mob.InitializeAi(false);
        mob.MovementFlags = MovementFlags.OnGround;
        Assert.True(mob.TryUpdateAttribute("minecraft:generic.follow_range", 16));
        Assert.True(world.TrySpawnEntity(mob, hostOwned: true));
        var target = new Zombie { Level = world, Position = new VectorD(9.5, 65, 0.5) };
        var navigation = Assert.IsType<Navigator>(mob.Navigator);
        Assert.True(navigation.MoveTo(target, 0));

        foreach (var row in observations.EnumerateArray())
        {
            var name = row.GetProperty("name").GetString();
            switch (name)
            {
                case "initial":
                    break;
                case "target_moved":
                    target.Position = new VectorD(12.5, 65, 0.5);
                    navigation.Tick();
                    break;
                case "blocked_100":
                    world.LevelData.GameTime = 100;
                    await ChangeWall(world, BlocksRegistry.Stone);
                    break;
                case "removed_110":
                    world.LevelData.GameTime = 110;
                    await ChangeWall(world, BlocksRegistry.Air);
                    break;
                case "deferred_120":
                    world.LevelData.GameTime = 120;
                    navigation.Tick();
                    break;
                case "recomputed_121":
                    world.LevelData.GameTime = 121;
                    navigation.Tick();
                    break;
                case "same_shape_150":
                    world.LevelData.GameTime = 150;
                    await world.SetBlockAsync(new Vector(4, 64, 0), BlocksRegistry.Dirt);
                    await world.RunQueuedEntityActionsAsync();
                    break;
                case "distant_160":
                    world.LevelData.GameTime = 160;
                    await world.SetBlockAsync(new Vector(40, 65, 0), BlocksRegistry.Stone);
                    await world.RunQueuedEntityActionsAsync();
                    break;
                case "overshot_corner":
                    mob.Position = new VectorD(2.1, 65, 0.5);
                    navigation.Tick();
                    break;
                default:
                    throw new InvalidOperationException($"Unknown navigation update checkpoint: {name}");
            }

            AssertCheckpoint(navigation, row);
        }
        await world.DestroyEntityAsync(mob);
    }

    private static async Task ReplayStops(World world, JsonElement observations)
    {
        Fill(world, new Vector(-24, 63, -24), new Vector(80, 71, 24), BlocksRegistry.Air);
        Fill(world, new Vector(-24, 64, -24), new Vector(80, 64, 24), BlocksRegistry.Stone);
        var mob = new Zombie { Level = world, Position = new VectorD(0.5, 65, 0.5) };
        mob.InitializeAi(false);
        mob.MovementFlags = MovementFlags.OnGround;
        Assert.True(mob.TryUpdateAttribute("minecraft:generic.follow_range", 16));
        Assert.True(world.TrySpawnEntity(mob, hostOwned: true));
        var navigation = Assert.IsType<Navigator>(mob.Navigator);
        var target = new VectorD(9.5, 65, 0.5);
        Assert.True(navigation.MoveTo(target, 0));

        await FixtureCases.AssertAllAsync(observations.EnumerateArray().ToArray(),
            row => row.GetProperty("name").GetString()!, async row =>
            {
                switch (row.GetProperty("name").GetString())
                {
                    case "partial_100":
                        world.LevelData.GameTime = 100;
                        await ChangeBarrier(world, BlocksRegistry.Stone);
                        break;
                    case "opened_110":
                        world.LevelData.GameTime = 110;
                        await ChangeBarrier(world, BlocksRegistry.Air);
                        break;
                    case "partial_finished_114":
                        var partial = Assert.IsType<MobPath>(navigation.CurrentPath);
                        for (var i = 0; i < partial.Nodes.Count; i++)
                        {
                            mob.Position = partial.Nodes[i];
                            world.LevelData.GameTime = 111 + i;
                            navigation.Tick();
                        }
                        break;
                    case "finished_deferred_120":
                        world.LevelData.GameTime = 120;
                        navigation.Tick();
                        break;
                    case "finished_recomputed_121":
                        world.LevelData.GameTime = 121;
                        navigation.Tick();
                        break;
                    case "partial_200":
                        mob.Position = new VectorD(0.5, 65, 0.5);
                        world.LevelData.GameTime = 200;
                        Assert.True(navigation.MoveTo(target, 0));
                        await ChangeBarrier(world, BlocksRegistry.Stone);
                        break;
                    case "explicit_stop_210":
                        world.LevelData.GameTime = 210;
                        await ChangeBarrier(world, BlocksRegistry.Air);
                        navigation.Stop();
                        break;
                    case "stopped_deferred_220":
                        world.LevelData.GameTime = 220;
                        navigation.Tick();
                        break;
                    case "stopped_recomputed_221":
                        world.LevelData.GameTime = 221;
                        navigation.Tick();
                        break;
                    default:
                        var name = row.GetProperty("name").GetString();
                        throw new InvalidOperationException($"Unknown navigation stop checkpoint: {name}");
                }

                AssertCheckpoint(navigation, row);
            });
        await world.DestroyEntityAsync(mob);
    }

    private static void AssertCheckpoint(Navigator navigation, JsonElement row)
    {
        if (row.GetProperty("nodes").ValueKind == JsonValueKind.Null)
        {
            Assert.Null(navigation.CurrentPath);
        }
        else
        {
            var path = Assert.IsType<MobPath>(navigation.CurrentPath);
            var expected = row.GetProperty("nodes").EnumerateArray().Select(Position).ToArray();
            Assert.Equal(expected, path.Nodes.Select(node => (Vector)node.Floor()).ToArray());
            Assert.Equal(row.GetProperty("reached").GetBoolean(), path.ReachedTarget);
            Assert.Equal(row.GetProperty("next").GetInt32(), navigation.NextNodeIndex);
        }
        Assert.Equal(!row.GetProperty("done").GetBoolean(), navigation.IsNavigating);
        var target = row.GetProperty("target");
        Assert.Equal(target.ValueKind == JsonValueKind.Null ? null : Position(target), navigation.TargetCell);
    }

    private static async Task ChangeBarrier(World world, IBlock block)
    {
        for (var y = 65; y <= 67; y++)
        {
            for (var z = -24; z <= 24; z++)
                await world.SetBlockAsync(new Vector(4, y, z), block);
        }
        await world.RunQueuedEntityActionsAsync();
    }

    private static async Task ChangeWall(World world, IBlock block)
    {
        for (var y = 65; y <= 67; y++)
            await world.SetBlockAsync(new Vector(4, y, 0), block);
        await world.RunQueuedEntityActionsAsync();
    }

    private static void Fill(World world, Vector min, Vector max, IBlock block)
    {
        for (var x = min.X; x <= max.X; x++)
        {
            for (var z = min.Z; z <= max.Z; z++)
            {
                var chunk = world.GetLoadedChunk(x >> 4, z >> 4)!;
                for (var y = min.Y; y <= max.Y; y++)
                    chunk.SetBlock(x & 15, y, z & 15, block);
            }
        }
    }
}
