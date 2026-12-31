using Obsidian.WorldData;

namespace Obsidian.Entities.AI.Brain;

/// <summary>
/// What a farmer does at its composter, vanilla's <c>WorkAtComposter</c>: bakes bread from its wheat, takes the bone
/// meal of a ready composter and puts in the seeds it has too many of.
/// </summary>
internal static class VillagerComposting
{
    // It bakes up to three loaves at a time, unless it has more than these.
    private const int EnoughBread = 36;
    private const int MaxLoaves = 3;
    private const int WheatPerLoaf = 3;

    // Of each kind of seed it keeps ten, and it puts in up to twenty at a time.
    private const int SeedsKept = 10;
    private const int MaxSeeds = 20;

    private static readonly int[] seeds = [ItemIds.WheatSeeds, ItemIds.BeetrootSeeds];

    /// <summary>Works at the composter, or does nothing where there's none.</summary>
    public static void WorkAt(AbstractLevel level, Villager farmer, Vector position)
    {
        if (level.ComposterLevel(position) < 0)
            return;

        BakeBread(farmer);
        level.TakeBoneMealAs(farmer, position);

        // One fill event follows whatever went in, even if nothing did.
        var before = level.ComposterLevel(position);
        PutSeedsIn(level, farmer, position);
        level.ShowComposterFilled(position, rose: level.ComposterLevel(position) != before);
    }

    private static void BakeBread(Villager farmer)
    {
        var inventory = farmer.Inventory;
        if (inventory.Count(ItemIds.Bread) > EnoughBread)
            return;

        var loaves = Math.Min(MaxLoaves, inventory.Count(ItemIds.Wheat) / WheatPerLoaf);
        if (loaves == 0)
            return;

        inventory.TakeFromLast(ItemIds.Wheat, loaves * WheatPerLoaf);

        var bread = ItemsRegistry.GetSingleItem("minecraft:bread");
        bread.Count = loaves;
        if (inventory.Add(bread) is { } left)
            farmer.DropCarried(left);
    }

    // From the last slot to the first, so that the first ones keep theirs last. A full composter ends it.
    private static void PutSeedsIn(AbstractLevel level, Villager farmer, Vector position)
    {
        var inventory = farmer.Inventory;
        var left = MaxSeeds;
        var seen = new int[seeds.Length];
        for (var slot = VillagerInventory.SlotCount - 1; slot >= 0 && left > 0; slot--)
        {
            var stack = inventory[slot];
            var kind = Array.IndexOf(seeds, stack.Holder.Id);
            if (stack.IsAir || kind < 0)
                continue;

            seen[kind] += stack.Count;
            var spare = Math.Min(Math.Min(seen[kind] - SeedsKept, left), stack.Count);
            for (var seed = 0; seed < spare; seed++)
            {
                if (!level.PutInComposterAs(farmer, position, stack))
                    return;

                inventory.Take(slot, 1);
                left--;
            }
        }
    }
}
