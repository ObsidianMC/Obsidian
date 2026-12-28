using System;
using System.Linq;
using System.Threading.Tasks;
using Obsidian.API;
using Obsidian.API.ChunkData;
using Obsidian.API.Inventory;
using Obsidian.API.Registries;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.ChunkData;
using Obsidian.Entities;
using Obsidian.Entities.Factories;
using Obsidian.Nbt;
using Obsidian.Registries;
using Obsidian.Tests.Fakes;
using Obsidian.WorldData;
using Xunit;

namespace Obsidian.Tests;

public sealed class CopperGolemLegacySave
{
    [Fact]
    public async Task LegacyCarriedStackSurvivesStatueConversionAfterReload()
    {
        await using var context = TestServerFactory.CreateServer($"golem-legacy-{Guid.NewGuid():N}");
        var world = context.World;
        var chunk = new Chunk(0, 0);
        chunk.SetChunkStatus(ChunkGenStage.full);
        world.LoadRegionByChunk(0, 0).SetChunk(chunk);

        var position = new Vector(2, 120, 2);
        var template = Assert.IsType<CopperGolem>(EntitySpawner.CreateMob(world, EntityType.CopperGolem));
        template.InitializeAi(false);
        template.AiEnabled = false;
        template.NoGravity = true;
        template.Position = (VectorD)position + new VectorD(0.5, 0, 0.5);
        template.Weather = 3;
        template.WeatherDeadline = 0;
        template.SetCarried(new ItemStack(ItemsRegistry.CopperIngot, 7));

        // Current saves explicitly store the default chance in ObsidianEquipment alongside vanilla equipment.
        var current = Assert.IsType<NbtCompound>(EntityNbt.Save(template));
        var currentGolem = Assert.IsType<CopperGolem>(EntityNbt.Load(current, world));
        Assert.Equal(0.085f, currentGolem.GetEquipmentDropChance(EquipmentSlot.MainHand));

        // The older format only stored ObsidianEquipment. Load it and exercise one more save/load cycle.
        Assert.True(current.Remove("equipment"));
        var legacy = Assert.IsType<CopperGolem>(EntityNbt.Load(current, world));
        var upgradedSave = Assert.IsType<NbtCompound>(EntityNbt.Save(legacy));
        var reloaded = Assert.IsType<CopperGolem>(EntityNbt.Load(upgradedSave, world));
        Assert.True(world.TrySpawnEntity(reloaded));

        // This seed succeeds on the first statue roll, so the test can check the saved stack's fate immediately.
        world.GrowthRandom = new LegacyRandomSource(5125);
        await reloaded.TickAsync();

        Assert.True(reloaded.IsRemoved);
        Assert.Equal(BlocksRegistry.OxidizedCopperGolemStatue.RegistryId, world.GetLoadedBlock(position)?.RegistryId);
        var drop = Assert.Single(world.GetNonPlayerEntitiesInRange(reloaded.Position, 2).OfType<ItemEntity>());
        Assert.True(drop.Item.Is(ItemsRegistry.CopperIngot));
        Assert.Equal(7, drop.Item.Count);
    }
}
