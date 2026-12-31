using Obsidian.API.AI;
using Obsidian.API.Inventory;

namespace Obsidian.Entities.AI.Brain;

/// <summary>
/// Vanilla's <c>ShowTradesToPlayer</c>: looks at the player it turned to, and holds up what it would give for the item
/// in their hand, one result after another. Its run time draws from the level's random.
/// </summary>
/// <remarks>It starts beside a player with nothing to trade too, and gives up on them after a while.</remarks>
internal sealed class ShowTradesBehavior() : TimedBehavior(
    "show_trades_to_player",
    [(VanillaMemories.InteractionTarget, MemoryState.Present)],
    400,
    1600)
{
    private const double MaxDistanceSquared = 17;

    // How long it goes on with something to show, and without.
    private const int ShowingTicks = 900;
    private const int IdleTicks = 40;

    // How long it holds up one of several results.
    private const int TicksPerResult = 40;

    private readonly List<ItemStack> results = [];

    // The item in the player's hand that the results are for.
    private Item? wanted;
    private int shown;
    private int shownTicks;
    private int remainingTicks;

    protected override bool CanStart(in BrainContext context) => FindPlayer(context) is not null;

    protected override bool CanContinue(in BrainContext context) =>
        this.remainingTicks > 0 && FindPlayer(context) is not null;

    protected override void Start(in BrainContext context)
    {
        LookAt(context, FindPlayer(context)!);
        this.shown = 0;
        this.shownTicks = 0;
        this.remainingTicks = IdleTicks;
    }

    protected override void Tick(in BrainContext context)
    {
        var villager = (Villager)context.Mob;
        var player = FindPlayer(context)!;
        LookAt(context, player);

        this.NoticeHeldItem(villager, player);
        if (this.results.Count == 0)
        {
            villager.ClearShownTrade();
            this.remainingTicks = Math.Min(this.remainingTicks, IdleTicks);
        }
        else
        {
            this.ShowNextResult(villager);
        }

        this.remainingTicks--;
    }

    protected override void Finish(in BrainContext context)
    {
        context.Memories.Erase(VanillaMemories.InteractionTarget);
        ((Villager)context.Mob).ClearShownTrade();
        this.wanted = null;
        this.results.Clear();
    }

    // Another item, whatever its count and components, brings other results, the first of them at once. The count of
    // ticks and the place among the results go on from where they were, as in vanilla.
    private void NoticeHeldItem(Villager villager, IPlayer player)
    {
        var held = player.GetHeldItem() is { IsAir: false, Count: > 0 } stack ? stack.Holder : null;
        if (held == this.wanted)
            return;

        this.wanted = held;
        this.results.Clear();
        if (held is null)
            return;

        foreach (var offer in villager.GetOffers())
        {
            var isPaidWithIt = offer.FirstInput.ID == held.Id
                || offer.SecondInput.Count > 0 && offer.SecondInput.ID == held.Id;
            if (isPaidWithIt && offer.UsedCount < offer.MaxCount)
                this.results.Add(new ItemStack(offer.Output, offer.Output.Count));
        }

        if (this.results.Count == 0)
            return;

        this.remainingTicks = ShowingTicks;
        villager.ShowTrade(this.results[0]);
    }

    private void ShowNextResult(Villager villager)
    {
        if (this.results.Count < 2 || ++this.shownTicks < TicksPerResult)
            return;

        this.shownTicks = 0;
        this.shown++;
        if (this.shown >= this.results.Count)
            this.shown = 0;

        villager.ShowTrade(this.results[this.shown]);
    }

    private static void LookAt(in BrainContext context, IPlayer player) =>
        context.Memories.Set(VanillaMemories.LookTarget, new PositionTarget.Entity(player, true));

    // The player it turned to, if the villager can show them its trades now.
    private static IPlayer? FindPlayer(in BrainContext context)
    {
        if (context.Mob is not Villager { Alive: true, IsBaby: false } villager
            || !context.Memories.TryGet(VanillaMemories.InteractionTarget, out var target)
            || target is not IPlayer { Health: > 0 } player)
        {
            return null;
        }

        var distanceSquared = (player.Position - villager.Position).MagnitudeSquared();
        return distanceSquared <= MaxDistanceSquared ? player : null;
    }
}