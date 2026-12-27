using Obsidian.API.Inventory;
using Obsidian.Nbt;
using Obsidian.Nbt.Interfaces;
using Obsidian.WorldData;

namespace Obsidian.Entities;

[MinecraftEntity("minecraft:zombie_nautilus")]
public sealed partial class ZombieNautilus : Nautilus
{
    public int Variant { get; set; }
    public ZombieNautilus() => Type = EntityType.ZombieNautilus;
    public override bool IsBaby { get => false; set { } }
    internal override bool CanBreed => false;
    internal override bool Hostile => true;
    internal override bool PanicsWhenHurt => false;
    protected override string? SoundName => "zombie_nautilus";
    private protected override string SwimSound => "minecraft:entity.zombie_nautilus.swim";

    // Vanilla's ZombieNautilus.finalizeSpawn picks the variant before the rest. It picks among the variants whose
    // conditions share the highest priority, which is only ever one, but still draws for it from the level's random.
    protected override void FinalizeSpawn()
    {
        if (Level is not AbstractLevel level)
            return;

        Variant = SpawnsWarm(level) ? 1 : 0;

        // Held through the base's draws too, so no other thread's come between them.
        var random = level.GrowthRandom;
        lock (random)
        {
            random.NextInt(1);
            base.FinalizeSpawn();
        }
    }

    private bool SpawnsWarm(AbstractLevel level)
    {
        var block = (Vector)Position.Floor();
        var (x, z) = Position.ToChunkCoord();
        if (level.GetLoadedChunk(x, z) is not IChunk chunk)
            return false;

        var biome = level.BiomeAt(chunk, block.X, block.Y, block.Z);
        return TagsRegistry.Worldgen.Biome.SpawnsCoralVariantZombieNautilus.Entries.Contains(biome.Id);
    }

    // Vanilla's zombie nautilus breathes in water and out of it, and doesn't dry out.
    protected override ValueTask TickAirSupplyAsync()
    {
        Air = MaxAir;
        return default;
    }

    protected override async ValueTask TickMobAsync()
    {
        await base.TickMobAsync();
        if (Level.LevelData.Difficulty == Difficulty.Peaceful && Owner == Guid.Empty)
        {
            await RemoveAsync();
            return;
        }
        if (!InWater && Level.MonstersBurn((Vector)Position.Floor()) &&
            !Level.LevelData.Raining && Terrain.GetSkyLight((Vector)EyePosition.Floor()) == 15 && GetEquipment(EquipmentSlot.Body).IsAir)
        {
            Ignite(8);
        }
    }

    public override void Write(INetStreamWriter writer)
    {
        base.Write(writer);
        writer.WriteEntityMetadataType(NautilusMetadataCount, EntityMetadataType.ZombieNautilusVariant);
        writer.WriteVarInt(Variant);
    }

    protected override void WriteAdditionalSave(INbtWriter writer)
    {
        base.WriteAdditionalSave(writer);
        writer.WriteString("variant", Variant == 1 ? "minecraft:warm" : "minecraft:temperate");
    }

    protected override void ReadAdditionalSave(NbtCompound tag)
    {
        base.ReadAdditionalSave(tag);
        Variant = tag.TryGetTagValue<string>("variant", out var variant) && variant == "minecraft:warm" ? 1 : 0;
    }
}
