using Obsidian.API.Inventory;
using Obsidian.Nbt;
using Obsidian.Nbt.Interfaces;
using Obsidian.Net;
using System.Runtime.CompilerServices;

namespace Obsidian.Entities;

/// <summary>Saves a merchant's offers as vanilla does, and loads those and Obsidian's older saves.</summary>
/// <remarks>
/// Older saves have the costs and results in their network form (<c>ObsidianOffers</c>). Those saved before costs kept
/// components (<c>FirstId</c>/<c>FirstCount</c>) still load too, without cost components.
/// </remarks>
internal static class MerchantOffers
{
    // MerchantOffer.CODEC's defaults, which a save leaves out.
    private const int DefaultMaxUses = 4;
    private const int DefaultXp = 1;

    // A region save writes each entity twice, and the second time takes only the NBT recorded for the very same stacks
    // (see InventorySnapshot). So a cost is saved as one stack for as long as it stays the same.
    private static readonly ConditionalWeakTable<TradeItem, SavedCost> savedCosts = new();

    internal static void Write(INbtWriter writer, ImmutableArray<TradeEntry> offers) =>
        writer.WriteTag(ToNbt(offers));

    /// <summary>
    /// The offers as vanilla's <c>MerchantOffers</c> codec saves them, which leaves out the recipes of an empty list.
    /// </summary>
    internal static NbtCompound ToNbt(ImmutableArray<TradeEntry> offers)
    {
        if (offers.IsEmpty)
            return new NbtCompound("Offers");

        var recipes = new NbtList(NbtTagType.Compound, "Recipes");
        foreach (var offer in offers)
        {
            recipes.Add(ToRecipe(offer));
        }

        return new NbtCompound("Offers") { recipes };
    }

    private static NbtCompound ToRecipe(TradeEntry offer)
    {
        var recipe = new NbtCompound { CostToNbt("buy", offer.FirstInput) };
        if (offer.SecondInput.Count > 0)
            recipe.Add(CostToNbt("buyB", offer.SecondInput));

        recipe.Add(offer.Output.ToNbt("sell"));

        AddUnlessDefault("uses", offer.UsedCount, 0);
        AddUnlessDefault("maxUses", offer.MaxCount, DefaultMaxUses);
        if (!offer.RewardExp)
            recipe.Add(new NbtTag<bool>("rewardExp", false));

        AddUnlessDefault("specialPrice", offer.Discount, 0);
        AddUnlessDefault("demand", offer.Demand, 0);
        if (offer.Multiplier != 0)
            recipe.Add(new NbtTag<float>("priceMultiplier", offer.Multiplier));

        AddUnlessDefault("xp", offer.XP, DefaultXp);
        return recipe;

        void AddUnlessDefault(string name, int value, int byDefault)
        {
            if (value != byDefault)
                recipe.Add(new NbtTag<int>(name, value));
        }
    }

    private static NbtCompound CostToNbt(string name, TradeItem cost) => StackOf(cost).ToNbt(name);

    // A cost can be changed in place, and then gets a new stack.
    private static ItemStack StackOf(TradeItem cost)
    {
        if (savedCosts.TryGetValue(cost, out var saved) && saved.IsFor(cost))
            return saved.Stack;

        // Read only once, so that a change meanwhile can't have the stack kept for values it wasn't made from.
        var id = cost.ID;
        var count = cost.Count;
        var components = cost.Components;

        var item = ItemsRegistry.Get(id);
        var stack = new ItemStack(item, count, components);
        var entry = new SavedCost(id, count, components, stack);
        savedCosts.AddOrUpdate(cost, entry);

        return stack;
    }

    internal static ImmutableArray<TradeEntry> Read(NbtCompound tag)
    {
        if (!tag.TryGetTag<NbtList>("ObsidianOffers", out var saved))
            return ReadVanilla(tag);

        List<TradeEntry> offers = [];
        foreach (var entry in saved.OfType<NbtCompound>())
        {
            if (ReadOffer(entry) is TradeEntry offer)
                offers.Add(offer);
        }

        return offers.ToImmutableArray();
    }

    private static TradeEntry? ReadOffer(NbtCompound entry)
    {
        if (!entry.TryGetTag<NbtArray<byte>>("Output", out var bytes))
            return null;

        var output = new NetworkBuffer(bytes.GetArray()).ReadItemStack();
        if (output == null || output.IsAir || output.Count <= 0)
            return null;

        var first = ReadCost(entry, "First", minimum: 1);
        var second = ReadCost(entry, "Second", minimum: 0);
        if (first is null || second is null)
            return null;

        var multiplier = entry.TryGetNumber<float>("Multiplier", out var saved) && float.IsFinite(saved)
            ? saved
            : 0.05f;
        var offer = new TradeEntry
        {
            FirstInput = first,
            SecondInput = second,
            Output = output,
            MaxCount = Math.Max(1, entry.GetInt("MaxUses")),
            UsedCount = Math.Max(0, entry.GetInt("Uses")),
            XP = Math.Max(0, entry.GetInt("Xp")),
            RewardExp = !entry.TryGetBool("RewardExp", out var reward) || reward,
            Demand = entry.GetInt("Demand"),
            Discount = entry.GetInt("Discount"),
            Multiplier = multiplier
        };
        offer.IsDisabled = offer.UsedCount >= offer.MaxCount;
        return offer;
    }

    private static ImmutableArray<TradeEntry> ReadVanilla(NbtCompound tag)
    {
        if (!tag.TryGetTag<NbtCompound>("Offers", out var saved)
            || !saved.TryGetTag<NbtList>("Recipes", out var recipes))
        {
            return [];
        }

        var offers = ImmutableArray.CreateBuilder<TradeEntry>();
        foreach (var recipe in recipes.OfType<NbtCompound>())
        {
            if (!recipe.TryGetTag<NbtCompound>("buy", out var buy)
                || buy.ItemFromNbt() is not ItemStack first
                || !recipe.TryGetTag<NbtCompound>("sell", out var sell)
                || sell.ItemFromNbt() is not ItemStack output)
            {
                continue;
            }

            var second = recipe.TryGetTag<NbtCompound>("buyB", out var buyB) ? buyB.ItemFromNbt() : null;
            var offer = new TradeEntry
            {
                FirstInput = new TradeItem(first.Holder.Id, first.Count, [.. first.Patch]),
                SecondInput = second is null
                    ? new TradeItem(ItemsRegistry.Air.Id, 0, [])
                    : new TradeItem(second.Holder.Id, second.Count, [.. second.Patch]),
                Output = output,
                UsedCount = recipe.TryGetNumber<int>("uses", out var uses) ? uses : 0,
                MaxCount = recipe.TryGetNumber<int>("maxUses", out var maximum) ? maximum : DefaultMaxUses,
                XP = recipe.TryGetNumber<int>("xp", out var xp) ? xp : DefaultXp,
                RewardExp = !recipe.TryGetBool("rewardExp", out var reward) || reward,
                Demand = recipe.TryGetNumber<int>("demand", out var demand) ? demand : 0,
                Discount = recipe.TryGetNumber<int>("specialPrice", out var specialPrice) ? specialPrice : 0,
                Multiplier = recipe.TryGetNumber<float>("priceMultiplier", out var multiplier) ? multiplier : 0
            };
            offer.IsDisabled = offer.UsedCount >= offer.MaxCount;
            offers.Add(offer);
        }

        return offers.ToImmutable();
    }

    // A saved cost (prefix "First" or "Second"), within its item's stack size; null for an unknown item.
    private static TradeItem? ReadCost(NbtCompound entry, string prefix, int minimum)
    {
        TradeItem cost;
        if (entry.TryGetTag<NbtArray<byte>>(prefix + "Cost", out var bytes))
            cost = new NetworkBuffer(bytes.GetArray()).ReadItemCost();
        else
            cost = new TradeItem(entry.GetInt(prefix + "Id"), entry.GetInt(prefix + "Count"), []);

        if ((uint)cost.ID >= ItemsRegistry.All.Count)
            return null;

        var maximum = Math.Max(minimum, ItemsRegistry.Get(cost.ID).MaxStackSize);
        cost.Count = Math.Clamp(cost.Count, minimum, maximum);
        return cost;
    }

    /// <summary>The stack a cost is saved as, with what the cost was when the stack was made.</summary>
    private sealed record SavedCost(int Id, int Count, ImmutableArray<DataComponent> Components, ItemStack Stack)
    {
        /// <summary>Whether <paramref name="cost"/> is still what the stack was made from.</summary>
        internal bool IsFor(TradeItem cost) =>
            cost.ID == Id && cost.Count == Count && cost.Components == Components;
    }
}
