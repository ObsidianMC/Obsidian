using System;
using System.Threading.Tasks;
using Obsidian.API;
using Obsidian.API.AI;
using Obsidian.API.ChunkData;
using Obsidian.ChunkData;
using Obsidian.Entities;
using Obsidian.Entities.AI.Brain;
using Obsidian.Entities.Factories;
using Obsidian.Nbt;
using Obsidian.Tests.Fakes;
using Obsidian.WorldData;
using Xunit;

namespace Obsidian.Tests;

/// <summary>
/// Loading Obsidian's own older armadillo saves, which vanilla never wrote: their danger timer becomes the brain's
/// danger memory once, and doesn't come back after it runs out.
/// </summary>
public sealed class ArmadilloLegacySave
{
    private const string ScaredTicks = "ObsidianScaredTicks";

    private const string StateTicks = "ObsidianStateTicks";

    [Fact]
    public async Task ExpiredLegacyDangerStaysGoneAfterSaveAndReload()
    {
        await using var context = TestServerFactory.CreateServer($"armadillo-legacy-{Guid.NewGuid():N}");
        var world = context.World;
        LoadEmptyChunk(world);

        // An older save, scared for 10 more ticks.
        var legacy = SaveOfNewArmadillo(world);
        legacy.Add(new NbtTag<long>(ScaredTicks, 10));
        legacy.Add(new NbtTag<long>(StateTicks, 5));
        var armadillo = Assert.IsType<Armadillo>(EntityNbt.Load(legacy, world));
        Assert.True(armadillo.MemoryStore.Has(VanillaMemories.DangerDetectedRecently));

        // The danger runs out.
        Assert.True(world.TrySpawnEntity(armadillo));
        for (var tick = 0; tick < 20; tick++)
        {
            world.LevelData.GameTime++;
            await armadillo.TickAsync();
        }
        Assert.False(armadillo.MemoryStore.Has(VanillaMemories.DangerDetectedRecently));

        // The next save drops both legacy tags, so the reloaded armadillo isn't scared again.
        var saved = EntityNbt.Save(armadillo)!;
        Assert.False(saved.HasTag(ScaredTicks));
        Assert.False(saved.HasTag(StateTicks));

        var reloaded = Assert.IsType<Armadillo>(EntityNbt.Load(saved, world));
        Assert.False(reloaded.MemoryStore.Has(VanillaMemories.DangerDetectedRecently));
    }

    // The chunk the armadillo stands in, loaded so the level ticks it.
    private static void LoadEmptyChunk(World world)
    {
        var chunk = new Chunk(0, 0);
        chunk.SetChunkStatus(ChunkGenStage.full);
        world.LoadRegionByChunk(0, 0).SetChunk(chunk);
    }

    // A new armadillo's save, as the base of an older one.
    private static NbtCompound SaveOfNewArmadillo(World world)
    {
        var template = Assert.IsType<Armadillo>(EntitySpawner.CreateMob(world, EntityType.Armadillo));
        template.InitializeAi(false);
        template.Position = new VectorD(0.5, 120, 0.5);
        return EntityNbt.Save(template)!;
    }
}
