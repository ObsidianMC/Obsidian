using Microsoft.Extensions.Logging.Abstractions;
using Obsidian.API;
using Obsidian.ChunkData;
using Obsidian.Registries;
using Obsidian.Tests.Fakes;
using Obsidian.WorldData;
using Obsidian.WorldData.Features;
using System;
using System.Threading.Tasks;
using Xunit;

namespace Obsidian.Tests;

/// <summary>
/// A level keeps its points of interest in step with its chunks: they're loaded, let go of and saved with them, and
/// follow what features place.
/// </summary>
/// <remarks>
/// A query reads and scans what the index doesn't have yet, which would hide a level that never told it. So what's in
/// memory is checked with <see cref="PoiIndex.SaveSection"/>, which reads nothing, before anything is queried. A claimed
/// ticket tells a saved record from one made anew from its block, whose tickets are all free.
/// </remarks>
public sealed class PoiStorageLifecycle
{
    private static readonly Vector bedHead = new(4, 70, 3);
    private static readonly Vector bedFoot = new(4, 70, 4);
    private static readonly Vector bell = new(8, 70, 8);
    private static readonly Vector lectern = new(12, 70, 12);

    // The blocks above that are points of interest. Only the head of a bed is one.
    private static readonly (Vector Position, string Type)[] pois =
    [
        (bedHead, "minecraft:home"),
        (bell, "minecraft:meeting"),
        (lectern, "minecraft:librarian")
    ];

    // In another region than the points of interest above.
    private static readonly Vector farBell = new(64 * 16 + 8, 70, 64 * 16 + 8);

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task AChunkLoadsWithItsPointsOfInterest()
    {
        await using var context = CreateServer("load");
        var world = context.World;
        await AddClaimedPoisAsync(world);

        // Neither the chunk nor its records are in memory any more, only on the disk.
        await world.FlushRegionsAsync();
        await world.UnloadRegionAsync(0, 0);
        await world.Pois.EvictAsync(0, 0);
        Assert.Null(world.GetLoadedChunk(0, 0));
        Assert.Null(world.Pois.SaveSection(bell));

        var chunk = await world.GetChunkAsync(0, 0, scheduleGeneration: false);

        Assert.True(world.Pois.HasCompared(chunk), "The chunk loaded without its points of interest.");
        Assert.NotNull(world.Pois.SaveSection(bell));
        AssertClaimed(world.Pois);
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task AnUnloadedChunksPointsOfInterestAreLetGoOfOnceSaved()
    {
        await using var context = CreateServer("unload");
        var world = context.World;
        await AddClaimedPoisAsync(world);
        AddChunk(world, farBell.X >> 4, farBell.Z >> 4);
        await world.SetBlockAsync(farBell, BlocksRegistry.Bell);

        await world.UnloadRegionAsync(0, 0);
        await world.FlushRegionsAsync();

        // Only the chunk that's still loaded keeps its records in memory.
        Assert.Null(world.Pois.SaveSection(bell));
        Assert.NotNull(world.Pois.SaveSection(farBell));

        // They were saved before they went.
        await world.GetChunkAsync(0, 0, scheduleGeneration: false);
        AssertClaimed(world.Pois);
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task PointsOfInterestSurviveASaveAndRestart()
    {
        await using var context = CreateServer("restart");
        await AddClaimedPoisAsync(context.World);

        await context.World.FlushAsync();
        await context.World.DisposeAsync();

        await using var restarted = TestServerFactory.CreateServer(context.WorldName);
        await restarted.World.GetChunkAsync(0, 0, scheduleGeneration: false);

        AssertClaimed(restarted.World.Pois);
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task ATicketTakenAfterTheLastSaveSurvivesDisposal()
    {
        await using var context = CreateServer("dispose");
        await AddPoisAsync(context.World);
        await context.World.FlushAsync();

        // Only the points of interest changed since the save, and nothing saves the level before it goes.
        ClaimPois(context.World);
        await context.World.DisposeAsync();

        await using var restarted = TestServerFactory.CreateServer(context.WorldName);
        await restarted.World.GetChunkAsync(0, 0, scheduleGeneration: false);

        AssertClaimed(restarted.World.Pois);
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task AnUnloadedChunksPointsOfInterestAreSavedWithIt()
    {
        await using var context = CreateServer("unload-save");
        var world = context.World;
        await AddPoisAsync(world);
        await world.FlushRegionsAsync();

        // No save of the level follows the unload.
        ClaimPois(world);
        await world.UnloadRegionAsync(0, 0);
        await world.EagerSavesWrittenAsync();

        // Read past the level's own index, from the files alone.
        var saved = new PoiIndex(world.MinY, world.Height, (_, _) => null);
        saved.Open(() => world.FolderPath, NullLogger.Instance);
        AssertClaimed(saved);
        await saved.CloseAsync();
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task AQueuedChunkLoadsWithItsPointsOfInterest()
    {
        await using var context = CreateServer("queue");
        var world = context.World;
        await AddClaimedPoisAsync(world);
        await world.FlushRegionsAsync();
        await world.UnloadRegionAsync(0, 0);
        await world.Pois.EvictAsync(0, 0);

        // Pregeneration takes its chunks from the queue, and waits for them. A known spawn keeps it from looking for
        // one.
        world.Configuration.PregenerateChunkRange = 1;
        world.LevelData.SpawnPosition = new VectorD(8, 70, 8);
        await world.GenerateAsync();

        var chunk = world.GetLoadedChunk(0, 0);
        Assert.NotNull(chunk);
        Assert.True(world.Pois.HasCompared(chunk), "The chunk loaded without its points of interest.");
        Assert.Equal(0, world.Pois.SectionsToVillage(bell));
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task AFeatureInALoadedChunkChangesItsPointsOfInterest()
    {
        await using var context = CreateServer("feature");
        var world = context.World;
        AddChunk(world, 0, 0);
        await world.SetBlockAsync(bell, BlocksRegistry.Bell);

        // The chunk's blocks are looked through once, so what the feature places isn't found that way later.
        var chunk = await world.GetChunkAsync(0, 0, scheduleGeneration: false);
        Assert.True(world.Pois.HasCompared(chunk));
        Assert.NotNull(world.Pois.Find(bell));

        lock (world.Fluids.TickLock)
        {
            var feature = new LiveFeatureLevel(world);
            Assert.True(feature.SetBlock(bedHead, Bed("head")));
            Assert.True(feature.SetBlock(bedFoot, Bed("foot")));
            Assert.True(feature.SetBlock(lectern, BlocksRegistry.Lectern));
            Assert.True(feature.SetBlock(bell, BlocksRegistry.Stone));
            feature.Commit();
        }

        Assert.Equal("minecraft:home", world.Pois.Find(bedHead)?.Type.Id);
        Assert.Equal("minecraft:librarian", world.Pois.Find(lectern)?.Type.Id);
        Assert.Null(world.Pois.Find(bell));
    }

    private static RealServerContext CreateServer(string name) =>
        TestServerFactory.CreateServer($"poi-storage-{name}-{Guid.NewGuid():N}");

    private static void AddChunk(World world, int x, int z)
    {
        var chunk = new Chunk(x, z);
        chunk.SetChunkStatus(ChunkGenStage.full);
        ((Region)world.LoadRegionByChunk(x, z)).SetChunk(chunk);
    }

    // Places the points of interest in a new chunk at (0, 0), and takes a ticket of each.
    private static async Task AddClaimedPoisAsync(World world)
    {
        await AddPoisAsync(world);
        ClaimPois(world);
    }

    private static async Task AddPoisAsync(World world)
    {
        AddChunk(world, 0, 0);
        await world.SetBlockAsync(bedHead, Bed("head"));
        await world.SetBlockAsync(bedFoot, Bed("foot"));
        await world.SetBlockAsync(bell, BlocksRegistry.Bell);
        await world.SetBlockAsync(lectern, BlocksRegistry.Lectern);
    }

    private static void ClaimPois(World world)
    {
        foreach (var (position, type) in pois)
        {
            Assert.True(world.Pois.TryTake(position), $"There's no {type} to claim at {position}.");
        }
    }

    // Checks that the points of interest are there, each with the one ticket taken.
    private static void AssertClaimed(PoiIndex index)
    {
        foreach (var (position, id) in pois)
        {
            var type = PoiType.Get(id);
            var claimed = new Poi(position, type, type.MaxTickets - 1);
            Assert.Equal(claimed, index.Find(position));
        }
    }

    private static IBlock Bed(string part) =>
        BlocksRegistry.RedBed.WithProperty("part", part).WithProperty("facing", "north");
}
