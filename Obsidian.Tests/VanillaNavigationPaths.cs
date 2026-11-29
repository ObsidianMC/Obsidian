using Obsidian.API;
using Obsidian.API.ChunkData;
using Obsidian.Entities;
using Obsidian.Entities.AI;
using Obsidian.Registries;
using Obsidian.Tests.Fakes;
using Obsidian.Tests.Utilities;
using Obsidian.WorldData;
using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;
using Xunit.Abstractions;

namespace Obsidian.Tests;

public sealed class VanillaNavigationPaths(ITestOutputHelper output)
{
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

        var cases = root.GetProperty("cases").EnumerateArray().ToArray();
        FixtureCases.AssertAll(cases, row => row.GetProperty("name").GetString()!, row => Replay(world, row));
        await ReplayUpdates(world, root.GetProperty("updates"));
        output.WriteLine($"Replayed {cases.Length} native path searches (nodes, reached flag and visited count).");
    }

    private static void Replay(World world, JsonElement row)
    {
        // Reset the same small terrain between cases; no generation, AI ticking or spawn randomness participates.
        Fill(world, new Vector(-24, 63, -24), new Vector(80, 71, 24), BlocksRegistry.Air);
        Fill(world, new Vector(-24, 64, -24), new Vector(80, 64, 24), BlocksRegistry.Stone);
        foreach (var fill in row.GetProperty("fills").EnumerateArray())
        {
            var block = fill.GetProperty("block").GetString() == "water" ? BlocksRegistry.Water : BlocksRegistry.Stone;
            Fill(world, Position(fill.GetProperty("min")), Position(fill.GetProperty("max")), block);
        }
        var start = row.GetProperty("start");
        var mob = new Zombie
        {
            Level = world,
            Position = new VectorD(start[0].GetDouble(), start[1].GetDouble(), start[2].GetDouble())
        };
        mob.InitializeAi(false);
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
            }

            var path = Assert.IsType<MobPath>(navigation.CurrentPath);
            var expected = row.GetProperty("nodes").EnumerateArray().Select(Position).ToArray();
            Assert.True(expected.SequenceEqual(path.Nodes.Select(node => (Vector)node.Floor())),
                $"{name}: block-change path differs");
            Assert.Equal(row.GetProperty("reached").GetBoolean(), path.ReachedTarget);
            Assert.Equal(row.GetProperty("next").GetInt32(), navigation.NextNodeIndex);
            Assert.Equal(Position(row.GetProperty("target")), (Vector)navigation.TargetLocation.Floor());
        }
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
