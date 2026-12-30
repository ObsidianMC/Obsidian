using Obsidian.WorldData;

namespace Obsidian.Entities;

/// <summary>The villager types of the biomes, for villagers and zombie villagers.</summary>
internal static class VillagerBiomes
{
    /// <summary>
    /// The number in <see cref="Villager.BiomeTypes"/> of the type vanilla's <c>VillagerType.byBiome</c> gives where
    /// the mob stands, or null if its chunk isn't loaded.
    /// </summary>
    public static int? TypeAt(Mob mob)
    {
        var feet = (Vector)mob.Position.Floor();
        if (mob.Level is not AbstractLevel level || level.GetLoadedChunk(feet.X >> 4, feet.Z >> 4) is not IChunk chunk)
            return null;

        var type = TypeOf(level.BiomeAt(chunk, feet.X, feet.Y, feet.Z).Name);
        return Array.IndexOf(Villager.BiomeTypes, type);
    }

    /// <summary>
    /// The number in <see cref="Villager.BiomeTypes"/> of a saved type, or of plains for one that isn't known, as
    /// vanilla's <c>VillagerData</c> reads it.
    /// </summary>
    public static int TypeNamed(string identifier)
    {
        var type = ResourceLocation.TryParse(identifier, out var name)
            && name.Value.Namespace == ResourceLocation.DefaultNamespace
                ? Array.IndexOf(Villager.BiomeTypes, name.Value.Path)
                : -1;
        return type >= 0 ? type : Array.IndexOf(Villager.BiomeTypes, "plains");
    }

    private static string TypeOf(string biome) => biome switch
    {
        "minecraft:badlands"
            or "minecraft:desert"
            or "minecraft:eroded_badlands"
            or "minecraft:wooded_badlands" => "desert",

        "minecraft:bamboo_jungle"
            or "minecraft:jungle"
            or "minecraft:sparse_jungle" => "jungle",

        "minecraft:savanna"
            or "minecraft:savanna_plateau"
            or "minecraft:windswept_savanna" => "savanna",

        "minecraft:deep_frozen_ocean"
            or "minecraft:frozen_ocean"
            or "minecraft:frozen_peaks"
            or "minecraft:frozen_river"
            or "minecraft:grove"
            or "minecraft:ice_spikes"
            or "minecraft:jagged_peaks"
            or "minecraft:snowy_beach"
            or "minecraft:snowy_plains"
            or "minecraft:snowy_slopes"
            or "minecraft:snowy_taiga" => "snow",

        "minecraft:mangrove_swamp"
            or "minecraft:swamp" => "swamp",

        "minecraft:old_growth_pine_taiga"
            or "minecraft:old_growth_spruce_taiga"
            or "minecraft:taiga"
            or "minecraft:windswept_forest"
            or "minecraft:windswept_gravelly_hills"
            or "minecraft:windswept_hills" => "taiga",

        _ => "plains",
    };
}
