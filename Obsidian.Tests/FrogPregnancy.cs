using System;
using System.Linq;
using System.Threading.Tasks;
using Obsidian.API;
using Obsidian.API.AI;
using Obsidian.Entities;
using Obsidian.Entities.AI.Brain;
using Obsidian.Entities.Factories;
using Obsidian.Nbt;
using Obsidian.Tests.Fakes;
using Obsidian.WorldData;
using Xunit;

namespace Obsidian.Tests;

/// <summary>
/// A frog's pregnancy outside vanilla's own format: in Obsidian's older saves, whose tags must not come back once they
/// were read, and in the property plugins read.
/// </summary>
public sealed class FrogPregnancy
{
    // What older saves had: the pregnancy under its own key, and an age frogs don't have.
    private static readonly string[] LegacyKeys = ["ObsidianPregnant", "Age", "ForcedAge", "AgeLocked"];

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task LegacyTagsAreGoneFromTheNextSave()
    {
        await using var context = TestServerFactory.CreateServer($"frog-legacy-{Guid.NewGuid():N}");
        var world = context.World;

        // An older save of a pregnant frog.
        var legacy = EntityNbt.Save(CreateFrog(world))!;
        legacy.Set(new NbtTag<bool>("ObsidianPregnant", true));
        legacy.Set(new NbtTag<int>("Age", -100));
        legacy.Set(new NbtTag<int>("ForcedAge", 40));
        legacy.Set(new NbtTag<bool>("AgeLocked", true));
        var frog = Assert.IsType<Frog>(EntityNbt.Load(legacy, world));
        Assert.True(frog.MemoryStore.Has(VanillaMemories.IsPregnant));

        // It lays its spawn, then the chunk saves it.
        frog.MemoryStore.Erase(VanillaMemories.IsPregnant);
        var saved = EntityNbt.Save(frog)!;
        Assert.Empty(LegacyKeys.Where(saved.HasTag));

        var reloaded = Assert.IsType<Frog>(EntityNbt.Load(saved, world));
        Assert.False(reloaded.MemoryStore.Has(VanillaMemories.IsPregnant));
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task LegacyTagsAMobReaderTookAreGoneFromTheNextSave()
    {
        await using var context = TestServerFactory.CreateServer($"frog-legacy-reader-{Guid.NewGuid():N}");

        // A spawner or a bucket hands a mob its saved tags through the mob's own reader, which keeps them to write back
        // what it doesn't understand.
        var frog = CreateFrog(context.World);
        var legacy = EntityNbt.Save(frog)!;
        legacy.Set(new NbtTag<bool>("ObsidianPregnant", true));
        legacy.Set(new NbtTag<int>("Age", -100));
        legacy.Set(new NbtTag<int>("ForcedAge", 40));
        legacy.Set(new NbtTag<bool>("AgeLocked", true));
        frog.ReadSave(legacy);

        var saved = EntityNbt.Save(frog)!;
        Assert.Empty(LegacyKeys.Where(saved.HasTag));
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task PregnantReadsTheBrainMemory()
    {
        await using var context = TestServerFactory.CreateServer($"frog-pregnant-{Guid.NewGuid():N}");
        var frog = CreateFrog(context.World);
        Assert.False(frog.Pregnant);

        frog.MemoryStore.Set(VanillaMemories.IsPregnant, new MemoryFlag());
        Assert.True(frog.Pregnant);

        frog.MemoryStore.Erase(VanillaMemories.IsPregnant);
        Assert.False(frog.Pregnant);
    }

    private static Frog CreateFrog(World world)
    {
        var frog = Assert.IsType<Frog>(EntitySpawner.CreateMob(world, EntityType.Frog));
        frog.InitializeAi(false);
        frog.Position = new VectorD(0.5, 120, 0.5);
        return frog;
    }
}
