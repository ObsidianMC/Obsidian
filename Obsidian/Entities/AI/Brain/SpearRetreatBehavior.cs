using Obsidian.API.AI;

namespace Obsidian.Entities.AI.Brain;

/// <summary>
/// Vanilla's <c>SpearRetreat</c>: after a charge, backs off to a place away from the target for up to 100 ticks. Then
/// the attack starts over.
/// </summary>
internal sealed class SpearRetreatBehavior(double speed) : TimedBehavior(
    "spear_retreat",
    [(VanillaMemories.SpearStatus, MemoryState.Present)],
    MaxFleeingTicks,
    MaxFleeingTicks)
{
    // Vanilla's MIN_COOLDOWN_DISTANCE, MAX_COOLDOWN_DISTANCE and MAX_FLEEING_TIME.
    private const int MinDistance = 9;
    private const int MaxDistance = 11;
    private const int MaxFleeingTicks = 100;
    private const int RetreatHeight = 7;

    // The place is drawn in the check, so a mob that finds none draws again every tick until it does.
    protected override bool CanStart(in BrainContext context)
    {
        var mob = context.Mob;
        if (!SpearCombat.TryGetTarget(context, out var target)
            || mob.IsUsingItem
            || !SpearCombat.IsAt(context, SpearStatus.Retreat))
        {
            return false;
        }

        var distance = Math.Sqrt(SpearCombat.DistanceSquared(mob, target));
        var mountDistance = SpearCombat.MountDistance(mob);
        var place = RandomPosition.FindAwayOnLand(
            (PathfinderMob)mob,
            Math.Max(0, MinDistance + mountDistance - distance),
            Math.Max(1, MaxDistance + mountDistance - distance),
            RetreatHeight,
            target.Position);
        if (place is not VectorD found)
            return false;

        context.Memories.Set(VanillaMemories.SpearFleeingPosition, found);
        return true;
    }

    protected override void Start(in BrainContext context)
    {
        context.Mob.SetAggressive(true);
        context.Memories.Set(VanillaMemories.SpearFleeingTime, 0);
    }

    protected override bool CanContinue(in BrainContext context) =>
        context.Memories.TryGet(VanillaMemories.SpearFleeingTime, out var ticks)
        && ticks < MaxFleeingTicks
        && context.Memories.Has(VanillaMemories.SpearFleeingPosition)
        && context.Mob.NavigationBackend.IsNavigating
        && SpearCombat.TryGetTarget(context, out _);

    protected override void Tick(in BrainContext context)
    {
        if (!SpearCombat.TryGetTarget(context, out var target))
            return;

        var memories = context.Memories;
        SpearCombat.LookAt(context, target);
        memories.TryGet(VanillaMemories.SpearFleeingTime, out var ticks);
        memories.Set(VanillaMemories.SpearFleeingTime, ticks + 1);

        if (memories.TryGet(VanillaMemories.SpearFleeingPosition, out var place))
            SpearCombat.MoveTo(context.Mob, place, speed);
    }

    protected override void Finish(in BrainContext context)
    {
        var mob = context.Mob;
        mob.NavigationBackend.Stop();
        mob.SetAggressive(false);
        mob.StopUsingItem();
        context.Memories.Erase(VanillaMemories.SpearFleeingTime);
        context.Memories.Erase(VanillaMemories.SpearFleeingPosition);
        context.Memories.Erase(VanillaMemories.SpearStatus);
    }
}
