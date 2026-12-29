using Obsidian.API.AI;

namespace Obsidian.Entities.AI.Brain;

/// <summary>
/// Vanilla's <c>SpearApproach</c>: closes in on the target until it's within <paramref name="distance"/> blocks, then
/// leaves the charge to <see cref="SpearAttackBehavior"/>.
/// </summary>
internal sealed class SpearApproachBehavior(double speed, float distance) : TimedBehavior(
    "spear_approach",
    [(VanillaMemories.SpearStatus, MemoryState.Absent)],
    60,
    60)
{
    protected override bool TimesOut => false;

    protected override bool CanStart(in BrainContext context) =>
        SpearCombat.TryGetTarget(context, out _) && !context.Mob.IsUsingItem;

    protected override void Start(in BrainContext context)
    {
        context.Mob.SetAggressive(true);
        context.Memories.Set(VanillaMemories.SpearStatus, SpearStatus.Approach);
    }

    protected override bool CanContinue(in BrainContext context) =>
        SpearCombat.TryGetTarget(context, out var target)
        && SpearCombat.DistanceSquared(context.Mob, target) > distance * distance;

    protected override void Tick(in BrainContext context)
    {
        if (!SpearCombat.TryGetTarget(context, out var target))
            return;

        SpearCombat.LookAt(context, target);
        SpearCombat.MoveTo(context.Mob, target, speed);
    }

    protected override void Finish(in BrainContext context)
    {
        context.Mob.NavigationBackend.Stop();
        context.Memories.Set(VanillaMemories.SpearStatus, SpearStatus.Charging);
    }
}
