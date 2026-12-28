using System;
using System.Linq;
using System.Threading.Tasks;
using Obsidian.API;
using Obsidian.API.AI;
using Obsidian.API.ChunkData;
using Obsidian.API.Inventory;
using Obsidian.API.Registries;
using Obsidian.API.Utilities;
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
/// Loading Obsidian's own older allay saves, which vanilla never wrote: their owner, item, note block and cooldowns
/// move to the brain and inventory once, and don't come back after the allay loses them. Nor does the item an allay
/// was loaded holding, once it gives that back.
/// </summary>
public sealed class AllayLegacySave
{
    private static readonly string[] legacyTags =
    [
        "ObsidianLikedPlayer",
        "ObsidianCollected",
        "ObsidianThrowCooldown",
        "ObsidianNoteBlock",
        "ObsidianNoteBlockTicks",
    ];

    [Fact]
    public async Task ClearedLegacyStateStaysGoneAfterSaveAndReload()
    {
        await using var context = TestServerFactory.CreateServer($"allay-legacy-{Guid.NewGuid():N}");
        var world = context.World;
        LoadEmptyChunk(world);

        // An older save arrives in the brain and the inventory.
        var owner = Guid.NewGuid();
        var allay = Assert.IsType<Allay>(EntityNbt.Load(LegacySave(world, owner), world));
        var memories = allay.MemoryStore;
        Assert.True(memories.TryGet(VanillaMemories.LikedPlayer, out var liked));
        Assert.Equal(owner, liked);
        Assert.True(memories.TryGet(VanillaMemories.LikedNoteblock, out var note));
        Assert.Equal(new Vector(3, 120, 4), note.Pos);
        Assert.True(memories.Has(VanillaMemories.LikedNoteblockCooldownTicks));
        Assert.True(memories.Has(VanillaMemories.ItemPickupCooldownTicks));
        Assert.Equal(1, allay.Carried.Count);

        // It loses all of it.
        memories.Erase(VanillaMemories.LikedPlayer);
        memories.Erase(VanillaMemories.LikedNoteblock);
        memories.Erase(VanillaMemories.LikedNoteblockCooldownTicks);
        memories.Erase(VanillaMemories.ItemPickupCooldownTicks);
        Assert.True(allay.TryThrowCarried(1, allay.Position + VectorD.One));

        // The next save holds none of the older tags, so the reloaded allay is still without.
        var saved = EntityNbt.Save(allay)!;
        Assert.Empty(legacyTags.Where(saved.HasTag));

        var reloaded = Assert.IsType<Allay>(EntityNbt.Load(saved, world));
        Assert.False(reloaded.MemoryStore.Has(VanillaMemories.LikedPlayer));
        Assert.False(reloaded.MemoryStore.Has(VanillaMemories.LikedNoteblock));
        Assert.False(reloaded.MemoryStore.Has(VanillaMemories.LikedNoteblockCooldownTicks));
        Assert.False(reloaded.MemoryStore.Has(VanillaMemories.ItemPickupCooldownTicks));
        Assert.True(reloaded.Carried.IsAir);
    }

    [Fact]
    public async Task AnEmptiedHandSavesNoEquipment()
    {
        await using var context = TestServerFactory.CreateServer($"allay-equipment-{Guid.NewGuid():N}");
        var world = context.World;
        LoadEmptyChunk(world);

        var template = Assert.IsType<Allay>(EntitySpawner.CreateMob(world, EntityType.Allay));
        template.InitializeAi(false);
        template.Position = new VectorD(0.5, 120, 0.5);
        template.SetEquipment(EquipmentSlot.MainHand, new ItemStack(ItemsRegistry.AmethystShard, 1));
        var holding = EntityNbt.Save(template)!;
        Assert.True(holding.HasTag("equipment"));

        // The loaded allay gives its item back, so its next save doesn't repeat the one it was loaded from.
        var allay = Assert.IsType<Allay>(EntityNbt.Load(holding, world));
        allay.SetEquipment(EquipmentSlot.MainHand, ItemStack.Air);

        Assert.False(EntityNbt.Save(allay)!.HasTag("equipment"));
    }

    // The chunk the allay is in, loaded so the level takes the item it throws.
    private static void LoadEmptyChunk(World world)
    {
        var chunk = new Chunk(0, 0);
        chunk.SetChunkStatus(ChunkGenStage.full);
        world.LoadRegionByChunk(0, 0).SetChunk(chunk);
    }

    // A new allay's save with the older tags in place of the brain and inventory that replaced them.
    private static NbtCompound LegacySave(World world, Guid owner)
    {
        var template = Assert.IsType<Allay>(EntitySpawner.CreateMob(world, EntityType.Allay));
        template.InitializeAi(false);
        template.Position = new VectorD(0.5, 120, 0.5);

        var save = EntityNbt.Save(template)!;
        save.Remove("Brain");
        save.Remove("Inventory");
        save.Add(new NbtArray<int>("ObsidianLikedPlayer", EntityNbt.UuidToInts(owner)));
        save.Add(new ItemStack(ItemsRegistry.AmethystShard, 1).ToNbt("ObsidianCollected"));
        save.Add(new NbtTag<int>("ObsidianThrowCooldown", 40));
        save.Add(new NbtArray<int>("ObsidianNoteBlock", [3, 120, 4]));
        save.Add(new NbtTag<int>("ObsidianNoteBlockTicks", 300));
        return save;
    }
}
