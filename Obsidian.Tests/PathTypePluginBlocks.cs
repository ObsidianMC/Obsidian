using Obsidian.API;
using Obsidian.API.Blocks;
using Obsidian.API.ChunkData;
using Obsidian.Entities;
using Obsidian.Entities.AI;
using Obsidian.Registries;
using Obsidian.Tests.Fakes;
using Obsidian.Tests.Utilities;
using Obsidian.WorldData;
using System;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace Obsidian.Tests;

/// <summary>
/// Path searches next to a plugin's blocks, whose state ids lie past vanilla's path type table: each block paths like
/// the vanilla template its shapes come from (<see cref="BlocksRegistry.TemplateStateOf"/>).
/// </summary>
public sealed class PathTypePluginBlocks
{
    private static readonly Vector Start = new(0, 65, 0);
    private static readonly Vector Target = new(8, 65, 0);

    private sealed record Case(string Name, BlockProperties Properties, IBlock Template);

    [Fact]
    public async Task PathsBesidePluginBlocksMatchTheirTemplates()
    {
        Case[] blocks =
        [
            new("opaque", new BlockProperties(), BlocksRegistry.Stone),
            new("see_through", new BlockProperties { Opaque = false }, BlocksRegistry.Glass),
            new("no_collision", new BlockProperties { Opaque = false, HasCollision = false }, BlocksRegistry.Cobweb),
        ];
        await using var context = TestServerFactory.CreateServer($"path-plugin-blocks-{Guid.NewGuid():N}");
        var world = context.World;
        PrepareGround(world);

        // A ground search and a flying one each pass a wall with a gap: the plugin block's wall must give the path
        // its template's wall gives.
        var searches = blocks.SelectMany(block => new[] { (block, Mob: "zombie"), (block, Mob: "parrot") });
        await FixtureCases.AssertAllAsync(searches, search => $"{search.Mob} beside {search.block.Name}", search =>
        {
            var plugin = Register(search.block);

            var expected = PathPast(world, search.block.Template, search.Mob);
            var actual = PathPast(world, plugin, search.Mob);

            Assert.Equal(expected, actual);
            return Task.CompletedTask;
        });
    }

    private static IBlock Register(Case block)
    {
        var type = BlocksRegistry.Register($"pathprobe:{block.Name}", block.Properties);
        BlocksRegistry.TryBind(type, block.Properties, new FakePluginContainer(), () => false);
        return BlocksRegistry.Get(type.DefaultState.GetHashCode());
    }

    // The nodes of a search from the start to the target past a wall of the block, open at its middle.
    private static Vector[] PathPast(World world, IBlock wall, string mobName)
    {
        Fill(world, new Vector(-8, 65, -8), new Vector(24, 70, 8), BlocksRegistry.Air);
        Fill(world, new Vector(4, 65, -3), new Vector(4, 67, 3), wall);
        Fill(world, new Vector(4, 65, 0), new Vector(4, 65, 0), BlocksRegistry.Air);

        PathfinderMob mob = mobName == "parrot"
            ? new Parrot { Level = world }
            : new Zombie { Level = world };
        mob.Position = new VectorD(Start.X + 0.5, Start.Y, Start.Z + 0.5);
        mob.InitializeAi(false);
        mob.MovementFlags = MovementFlags.OnGround;

        var path = new PathFinder(mob.PathBody).FindPath((VectorD)Target);

        Assert.NotNull(path);
        return path.Nodes.Select(node => (Vector)node.Floor()).ToArray();
    }

    private static void PrepareGround(World world)
    {
        for (var x = -1; x <= 1; x++)
        {
            for (var z = -1; z <= 1; z++)
            {
                var chunk = new Chunk(x, z);
                chunk.SetChunkStatus(ChunkGenStage.full);
                world.LoadRegionByChunk(x, z).SetChunk(chunk);
            }
        }

        Fill(world, new Vector(-8, 64, -8), new Vector(24, 64, 8), BlocksRegistry.Stone);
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

    private sealed class FakePluginContainer : API.Plugins.IPluginContainer
    {
        public API.Plugins.PluginBase Plugin => null!;

        public Microsoft.Extensions.DependencyInjection.IServiceScope ServiceScope => null!;

        public System.Reflection.Assembly PluginAssembly => typeof(PathTypePluginBlocks).Assembly;

        public void InjectServices(Microsoft.Extensions.Logging.ILogger? logger, object? module) { }

        public byte[]? GetFileData(string fileName) => null;
    }
}
