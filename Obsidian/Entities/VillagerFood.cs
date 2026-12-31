using System.Collections.Frozen;
using System.Text.Json;
using Obsidian.API.Inventory;
using Obsidian.API.Inventory.DataComponents;

namespace Obsidian.Entities;

/// <summary>
/// What an item is worth as food to a villager, 26.3's <c>minecraft:villager_food</c>. A stack has its own when it sets
/// one, none when it removes it, and its item's default otherwise (from <c>item_components.json</c>).
/// </summary>
internal static class VillagerFood
{
    private static readonly Lazy<FrozenDictionary<string, int>> defaults = new(LoadDefaults);

    /// <summary>The nutrition of one item of the stack, or null for what villagers don't eat.</summary>
    public static int? NutritionOf(ItemStack item)
    {
        if (item.IsAir || item.RemoveComponents.Contains(DataComponentType.VillagerFood))
            return null;

        var own = item.GetComponent<SimpleDataComponent<int>>(DataComponentType.VillagerFood);
        if (own is not null)
            return own.Value;

        return defaults.Value.TryGetValue(item.Holder.UnlocalizedName, out var nutrition) ? nutrition : null;
    }

    private static FrozenDictionary<string, int> LoadDefaults()
    {
        var assembly = typeof(VillagerFood).Assembly;
        using var stream = assembly.GetManifestResourceStream("Obsidian.Assets.item_components.json")!;
        using var document = JsonDocument.Parse(stream);

        var foods = new Dictionary<string, int>();
        foreach (var item in document.RootElement.EnumerateObject())
        {
            var components = item.Value.GetProperty("components");
            if (components.TryGetProperty("minecraft:villager_food", out var food))
                foods.Add(item.Name, food.GetProperty("nutrition").GetInt32());
        }

        return foods.ToFrozenDictionary();
    }
}
