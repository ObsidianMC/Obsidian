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

/// <summary>
/// Replays vanilla 26.3's flying, swimming and amphibious navigation from <c>volume_navigation_paths.json</c>
/// (captured by <c>CaptureVolumeNavigation.ps1</c>): each mob type's navigation setup, raw searches through its own
/// evaluator, requests followed tick by tick, and the speed swimming controls store for stuck detection.
/// </summary>
public sealed class VanillaVolumeNavigationPaths(ITestOutputHelper output)
{
    private static readonly Vector ResetMin = new(-24, 60, -24);
    private static readonly Vector ResetMax = new(48, 80, 24);

    [Fact]
    public async Task ReplayVolumeNavigation()
    {
        using var stream = typeof(VanillaVolumeNavigationPaths).Assembly
            .GetManifestResourceStream("Obsidian.Tests.Assets.volume_navigation_paths.json")!;
        using var fixture = JsonDocument.Parse(stream);
        var root = fixture.RootElement;
        Assert.Equal(ServerConstants.ProtocolDescription, root.GetProperty("version").GetString());
        await using var context = TestServerFactory.CreateServer($"volume-navigation-{Guid.NewGuid():N}");
        var world = context.World;
        for (var x = -2; x <= 3; x++)
        {
            for (var z = -2; z <= 1; z++)
            {
                var chunk = new Chunk(x, z);
                chunk.SetChunkStatus(ChunkGenStage.full);
                world.LoadRegionByChunk(x, z).SetChunk(chunk);
            }
        }

        var setup = root.GetProperty("setup").EnumerateArray().ToArray();
        var searches = root.GetProperty("searches").EnumerateArray().ToArray();
        var requests = root.GetProperty("requests").EnumerateArray().ToArray();
        var controls = root.GetProperty("controls").EnumerateArray().ToArray();
        var checks = new List<(string Name, Func<Task> Check)>();
        checks.AddRange(setup.Select(row => Check($"setup {SetupName(row)}", () => ReplaySetup(world, row))));
        checks.AddRange(searches.Select(row => Check($"search {Name(row)}", () => ReplaySearch(world, row))));
        checks.AddRange(requests.Select(row =>
            ($"request {Name(row)}", (Func<Task>)(() => ReplayRequest(world, row)))));
        checks.AddRange(controls.Select(row =>
            ($"control {Name(row)}", (Func<Task>)(() => ReplayControl(world, row)))));

        await FixtureCases.AssertAllAsync(checks, check => check.Name, check => check.Check());
        output.WriteLine($"Replayed {setup.Length} navigation setups, {searches.Length} searches, "
            + $"{requests.Length} requests and {controls.Length} swimming controls.");
    }

    private static (string, Func<Task>) Check(string name, Action check) => (name, () =>
    {
        check();
        return Task.CompletedTask;
    });

    private static string Name(JsonElement row) => row.GetProperty("name").GetString()!;

    private static string SetupName(JsonElement row) =>
        Flag(row, "baby") ? $"baby {row.GetProperty("mob").GetString()}" : row.GetProperty("mob").GetString()!;

    // The navigation a mob type's constructor gives it, before its goals run, and its constructor's malus.
    private static void ReplaySetup(World world, JsonElement row)
    {
        var mob = NewMob(world, row);
        var navigation = mob.NavigationBackend;

        Assert.Equal(row.GetProperty("kind").GetString(), navigation.Kind.ToString());
        Assert.Equal(row.GetProperty("canFloat").GetBoolean(), navigation.CanFloat);
        Assert.Equal(row.GetProperty("canOpenDoors").GetBoolean(), navigation.CanOpenDoors);
        Assert.Equal(row.GetProperty("requiredPathLength").GetSingle(), navigation.RequiredPathLength);
        AssertMalus(mob, row.GetProperty("malus"));
    }

    private static void AssertMalus(PathfinderMob mob, JsonElement malus)
    {
        var differences = malus.EnumerateObject()
            .Where(entry => entry.Value.GetSingle() != mob.GetPathfindingMalus(Enum.Parse<PathType>(entry.Name)))
            .Select(entry => $"{entry.Name}: vanilla {entry.Value.GetSingle()}, Obsidian "
                + mob.GetPathfindingMalus(Enum.Parse<PathType>(entry.Name)))
            .ToArray();
        Assert.True(differences.Length == 0, string.Join("; ", differences));
    }

    // One raw search with the mob's own evaluator, after the flags vanilla's evaluator searched with (set through
    // the mob's path rules) and the case's malus.
    private static void ReplaySearch(World world, JsonElement row)
    {
        PrepareTerrain(world, row);
        var mob = CreateMob(world, row);
        var rules = mob.NavigationBackend.Rules;
        rules.CanFloat = row.GetProperty("effectiveCanFloat").GetBoolean();
        rules.CanOpenDoors = row.GetProperty("effectiveCanOpenDoors").GetBoolean();
        ApplyMalus(mob, row);
        Seed(mob, row);
        Assert.True(mob.TryUpdateAttribute("minecraft:generic.follow_range", row.GetProperty("followRange").GetSingle()));
        var finder = new PathFinder(mob.PathBody)
        {
            RequiredPathLength = row.GetProperty("requiredLength").GetSingle(),
        };

        var path = finder.FindPath((VectorD)Position(row.GetProperty("target")), row.GetProperty("reach").GetInt32());

        if (row.GetProperty("nodes").ValueKind == JsonValueKind.Null)
        {
            Assert.Null(path);
            return;
        }

        Assert.NotNull(path);
        var expected = row.GetProperty("nodes").EnumerateArray().Select(Position).ToArray();
        Assert.Equal(expected, path.Nodes.Select(node => (Vector)node.Floor()).ToArray());
        var types = row.GetProperty("types").EnumerateArray().Select(type => type.GetString()).ToArray();
        Assert.Equal(types, path.Types!.Select(type => type.ToString()).ToArray());
        Assert.Equal(row.GetProperty("reached").GetBoolean(), path.ReachedTarget);
        Assert.Equal(row.GetProperty("visited").GetInt32(), finder.VisitedNodes);
        Assert.Equal(row.GetProperty("waterMalusAfter").GetSingle(), mob.GetPathfindingMalus(PathType.WATER));
    }

    // A request through the mob's own navigator, then each step's position and navigation ticks.
    private static async Task ReplayRequest(World world, JsonElement row)
    {
        PrepareTerrain(world, row);
        var mob = await SpawnNavigatingMob(world, row);
        var navigation = mob.NavigationBackend;
        Seed(mob, row);
        navigation.MoveTo(Point(row.GetProperty("request")), row.GetProperty("reach").GetInt32());
        AssertCheckpoint(mob, row);

        await FixtureCases.AssertAllAsync(row.GetProperty("steps").EnumerateArray().ToArray(), Name, step =>
        {
            if (step.TryGetProperty("position", out var position))
                mob.Position = Point(position);
            if (step.TryGetProperty("onGround", out var onGround))
                mob.MovementFlags = onGround.GetBoolean() ? MovementFlags.OnGround : MovementFlags.None;

            var ticks = step.TryGetProperty("ticks", out var count) ? count.GetInt32() : 0;
            for (var tick = 0; tick < ticks; tick++)
                navigation.Tick();

            AssertCheckpoint(mob, step);
            return Task.CompletedTask;
        });
        await world.DestroyEntityAsync(mob);
    }

    // Stuck timing: each tick runs navigation, then the move control, at the next game time, without moving the mob.
    // Obsidian's volume control forgets the position it was sent once it has moved toward it, where vanilla's keeps
    // it, so these checkpoints leave the wanted position out; the requests above compare it.
    private static async Task ReplayControl(World world, JsonElement row)
    {
        PrepareTerrain(world, row);
        var mob = await SpawnNavigatingMob(world, row);
        var navigation = mob.NavigationBackend;
        world.LevelData.GameTime = 1000;
        navigation.MoveTo(Point(row.GetProperty("request")), row.GetProperty("reach").GetInt32());
        var observations = row.GetProperty("observations").EnumerateArray()
            .ToDictionary(observation => observation.GetProperty("tick").GetInt32());

        var results = new List<(int Tick, float Speed, string? Failure)>();
        for (var tick = 1; tick <= row.GetProperty("ticks").GetInt32(); tick++)
        {
            world.LevelData.GameTime = 1000 + tick;
            navigation.Tick();
            mob.MoveControl.Tick();
            if (!observations.TryGetValue(tick, out var observation))
                continue;

            string? failure = null;
            try
            {
                AssertCheckpoint(mob, observation, compareWanted: false);
            }
            catch (Exception error)
            {
                failure = error.Message;
            }
            results.Add((tick, mob.MoveControl.Speed, failure));
        }

        // Every checkpoint is compared before reporting, so one run shows each tick that differs.
        var differences = results
            .Where(result => result.Failure is not null
                || result.Speed != observations[result.Tick].GetProperty("speed").GetSingle())
            .Select(result => $"tick {result.Tick}: vanilla speed "
                + $"{observations[result.Tick].GetProperty("speed").GetSingle()}, Obsidian {result.Speed}"
                + (result.Failure is null ? "" : $"; {result.Failure}"))
            .ToArray();
        Assert.True(differences.Length == 0, string.Join("\n", differences));
        await world.DestroyEntityAsync(mob);
    }

    private static async Task<PathfinderMob> SpawnNavigatingMob(World world, JsonElement row)
    {
        var mob = CreateMob(world, row);
        mob.EntityId = Obsidian.Server.GetNextEntityId();
        Assert.True(mob.TryUpdateAttribute("minecraft:generic.follow_range", 16));
        Assert.True(world.TrySpawnEntity(mob, hostOwned: true));
        // Spawning initializes the mob's goals again, which can change how it stands.
        mob.MovementFlags = Flag(row, "airborne") ? MovementFlags.None : MovementFlags.OnGround;
        await world.RunQueuedEntityActionsAsync();
        return mob;
    }

    private static void ApplyMalus(PathfinderMob mob, JsonElement row)
    {
        if (!row.TryGetProperty("malus", out var malus))
            return;

        foreach (var entry in malus.EnumerateObject())
        {
            var type = PathNodeMapping.ToPublic(Enum.Parse<PathType>(entry.Name));
            mob.NavigationBackend.Rules.SetMalus(type, entry.Value.GetSingle());
        }
    }

    // The navigation's path, progress, completion, stored target and the position it last sent the move control.
    private static void AssertCheckpoint(PathfinderMob mob, JsonElement row, bool compareWanted = true)
    {
        var navigation = mob.NavigationBackend;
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
        if (!compareWanted)
            return;

        var wanted = row.GetProperty("wanted");
        Assert.Equal(wanted.ValueKind == JsonValueKind.Null ? null : Point(wanted), mob.MoveControl.WantedPosition);
    }

    private static PathfinderMob NewMob(World world, JsonElement row)
    {
        var name = row.GetProperty("mob").GetString()!;
        var type = Enum.Parse<EntityType>(name.Replace("_", ""), true);
        var mob = Assert.IsAssignableFrom<PathfinderMob>(EntitySpawner.CreateMob(world, type));
        if (Flag(row, "baby"))
            Assert.IsAssignableFrom<AgeableMob>(mob).IsBaby = true;

        return mob;
    }

    // A small flier that can't start in its own cell draws its start from its random, seeded as vanilla's was.
    private static void Seed(PathfinderMob mob, JsonElement row)
    {
        if (row.TryGetProperty("seed", out var seed))
            Assert.IsType<MobRandom>(mob.Random).SetSeed(seed.GetInt64());
    }

    // The case's mob at its start, a baby if asked, grounded unless airborne.
    private static PathfinderMob CreateMob(World world, JsonElement row)
    {
        var mob = NewMob(world, row);
        mob.Position = Point(row.GetProperty("start"));
        mob.InitializeAi(false);
        mob.MovementFlags = Flag(row, "airborne") ? MovementFlags.None : MovementFlags.OnGround;
        Assert.Equal(Flag(row, "inWater"), mob.InWater);
        return mob;
    }

    private static bool Flag(JsonElement row, string name) =>
        row.TryGetProperty(name, out var value) && value.GetBoolean();

    private static Vector Position(JsonElement row) => new(row[0].GetInt32(), row[1].GetInt32(), row[2].GetInt32());

    private static VectorD Point(JsonElement row) => new(row[0].GetDouble(), row[1].GetDouble(), row[2].GetDouble());

    // The base terrain (a stone floor at y 64 under air), then the case's ordered fills, as the probe places them.
    private static void PrepareTerrain(World world, JsonElement row)
    {
        Fill(world, ResetMin, ResetMax, BlocksRegistry.Air);
        Fill(world, ResetMin with { Y = 64 }, ResetMax with { Y = 64 }, BlocksRegistry.Stone);
        foreach (var fill in row.GetProperty("fills").EnumerateArray())
        {
            var block = State(fill.GetProperty("block").GetString()!);
            Fill(world, Position(fill.GetProperty("min")), Position(fill.GetProperty("max")), block);
        }
    }

    private static IBlock State(string text) => BlockProbes.ParseState(text.Contains(':') ? text : $"minecraft:{text}");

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
