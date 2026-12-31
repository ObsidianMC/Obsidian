using Obsidian.API.AI;
using Obsidian.API.Inventory;

namespace Obsidian.Entities.AI.Brain;

/// <summary>
/// Vanilla's <c>TradeWithVillager</c>: two villagers walk up to each other, and once they're close, the one that runs
/// this hears the other's gossip and throws it food and crops it has too much of. Its fixed run time still draws from
/// the level's random.
/// </summary>
internal sealed class TradeWithVillagerBehavior(float speed) : TimedBehavior(
    "trade_with_villager",
    [
        (VanillaMemories.InteractionTarget, MemoryState.Present),
        (VanillaMemories.VisibleMobs, MemoryState.Present),
    ],
    RunTicks,
    RunTicks)
{
    private const int RunTicks = 60;
    private const int StopDistance = 2;
    private const double ReachSquared = 5;

    // A farmer keeps this much wheat to itself, half a stack.
    private const int WheatKept = 32;

    // What the partner's profession asks for and the villager's own doesn't, as it was when they met.
    private int[] partnersItems = [];

    protected override bool CanStart(in BrainContext context) => FindPartner(context) is not null;

    protected override bool CanContinue(in BrainContext context) => FindPartner(context) is not null;

    protected override void Start(in BrainContext context)
    {
        if (context.Mob is not Villager villager || FindPartner(context) is not Villager partner)
            return;

        AnimalBehaviors.LockGazeAndWalkToEachOther(villager, partner, speed, StopDistance);
        this.partnersItems = [.. partner.RequestedItems.Except(villager.RequestedItems)];
    }

    protected override void Tick(in BrainContext context)
    {
        if (context.Mob is not Villager villager || FindPartner(context) is not Villager partner)
            return;

        if ((partner.Position - villager.Position).MagnitudeSquared() > ReachSquared)
            return;

        AnimalBehaviors.LockGazeAndWalkToEachOther(villager, partner, speed, StopDistance);
        if (villager.HearGossipOf(partner))
            villager.Brain!.Defer(villager.RefreshCustomerPricesAsync);

        this.Share(villager, partner);
    }

    protected override void Finish(in BrainContext context) =>
        context.Memories.Erase(VanillaMemories.InteractionTarget);

    // Up to three throws, one for each reason to give something away. Nothing keeps them from coming again next tick.
    private void Share(Villager villager, Villager partner)
    {
        var isFarmer = villager.VillagerProfession == Villager.Farmer;
        if (villager.HasExcessFood && (isFarmer || partner.WantsMoreFood))
            villager.ThrowSurplus(stack => VillagerFood.NutritionOf(stack) is not null, partner);

        if (isFarmer && villager.Inventory.Count(ItemIds.Wheat) > WheatKept)
            villager.ThrowSurplus(stack => stack.Holder.Id == ItemIds.Wheat, partner);

        if (this.partnersItems.Length > 0)
            villager.ThrowSurplus(stack => this.partnersItems.Contains(stack.Holder.Id), partner);
    }

    // The villager it's about, while it lives and is in sight.
    private static Villager? FindPartner(in BrainContext context)
    {
        if (!context.Memories.TryGet(VanillaMemories.InteractionTarget, out var target)
            || target is not Villager { Alive: true, IsRemoved: false } partner
            || !context.Memories.TryGet(VanillaMemories.VisibleMobs, out var visible))
        {
            return null;
        }

        return visible.Contains(partner) ? partner : null;
    }
}
