using Obsidian.API.AI;

namespace Obsidian.Entities.AI.Brain;

/// <summary>
/// Vanilla's <c>LookAndFollowTradingPlayerSink</c>: stays with the player the villager trades with and looks at them,
/// for as long as they trade and are near. Its endless run time still draws from the level's random.
/// </summary>
internal sealed class FollowCustomerBehavior(float speed) : TimedBehavior(
    "look_and_follow_trading_player_sink",
    [
        (VanillaMemories.WalkTarget, MemoryState.Registered),
        (VanillaMemories.LookTarget, MemoryState.Registered),
    ],
    int.MaxValue,
    int.MaxValue)
{
    private const double MaxDistanceSquared = 16;
    private const int StopDistance = 2;

    protected override bool TimesOut => false;

    protected override bool CanStart(in BrainContext context) => FindCustomer(context.Mob) is not null;

    protected override bool CanContinue(in BrainContext context) => FindCustomer(context.Mob) is not null;

    protected override void Start(in BrainContext context) => this.Tick(context);

    protected override void Tick(in BrainContext context)
    {
        if (FindCustomer(context.Mob) is not IPlayer customer)
            return;

        var feet = new PositionTarget.Entity(customer, false);
        context.Memories.Set(VanillaMemories.WalkTarget, new WalkTarget(feet, speed, StopDistance));
        context.Memories.Set(VanillaMemories.LookTarget, new PositionTarget.Entity(customer, true));
    }

    protected override void Finish(in BrainContext context)
    {
        context.Memories.Erase(VanillaMemories.WalkTarget);
        context.Memories.Erase(VanillaMemories.LookTarget);
    }

    // The trading player, if the villager can follow them now.
    private static IPlayer? FindCustomer(Mob mob)
    {
        if (mob is not Villager { Alive: true, TradingPlayer: IPlayer customer } || mob.InWater || mob.WasHurtThisTick)
            return null;

        var distanceSquared = (customer.Position - mob.Position).MagnitudeSquared();
        return distanceSquared <= MaxDistanceSquared ? customer : null;
    }
}