using Obsidian.API.AI;

namespace Obsidian.Entities.AI.Brain;

/// <summary>
/// Vanilla's <c>SleepInBed</c>: puts a villager beside its free bed to sleep there, closing the doors it left open
/// first, and has it lie there while it rests, unless something wakes it or moves it out of the bed. Its fixed run
/// time takes a draw from the level's random, but doesn't end it.
/// </summary>
internal sealed class SleepInBedBehavior() : TimedBehavior(
    "sleep_in_bed",
    [
        (VanillaMemories.Home, MemoryState.Present),
        (VanillaMemories.LastWoken, MemoryState.Registered),
        (VanillaMemories.LastSlept, MemoryState.Registered),
        (VanillaMemories.WalkTarget, MemoryState.Registered),
        (VanillaMemories.CantReachWalkTargetSince, MemoryState.Registered),
    ],
    1,
    1)
{
    // How long a villager stays up after something woke it, and after this control stopped with it asleep.
    private const int AwakeAfterWaking = 100;
    private const int AwakeAfterStopping = 40;

    // How near the middle of the bed's block it lies down, and stays lying, and how far above the block's bottom.
    private const double ReachDistance = 2;
    private const double LyingDistance = 1.14;
    private const double LyingHeight = 0.4;

    private long earliestSleep;

    protected override bool TimesOut => false;

    protected override bool CanStart(in BrainContext context)
    {
        context.Memories.TryGet(VanillaMemories.Home, out var home);
        if (context.Mob.Vehicle is not null || home!.Dimension != context.Level.DimensionName)
            return false;

        // A time still to come, as after the clock was set back, doesn't count.
        if (context.Memories.TryGet(VanillaMemories.LastWoken, out var woken)
            && context.GameTime - woken is > 0 and < AwakeAfterWaking)
        {
            return false;
        }

        return VillagerPoiBehaviors.IsNear(context.Mob, home.Pos, ReachDistance)
            && context.Level.GetLoadedBlock(home.Pos) is IBlock block
            && VillagerPoiBehaviors.IsBed(block)
            && !VillagerPoiBehaviors.IsOccupied(block);
    }

    protected override void Start(in BrainContext context)
    {
        if (context.GameTime <= this.earliestSleep)
            return;

        InteractWithDoorBehavior.CloseRemembered(context);

        context.Memories.TryGet(VanillaMemories.Home, out var home);
        if (context.Mob.StartSleeping(home!.Pos))
            context.Memories.Set(VanillaMemories.LastSlept, context.GameTime);

        context.Memories.Erase(VanillaMemories.WalkTarget);
        context.Memories.Erase(VanillaMemories.CantReachWalkTargetSince);
    }

    protected override bool CanContinue(in BrainContext context) =>
        context.Memories.TryGet(VanillaMemories.Home, out var home)
        && context.Mob.Brain!.Activity == VillagerAi.Rest
        && context.Mob.Position.Y > home.Pos.Y + LyingHeight
        && VillagerPoiBehaviors.IsNear(context.Mob, home.Pos, LyingDistance);

    protected override void Finish(in BrainContext context)
    {
        if (!context.Mob.IsAsleep)
            return;

        context.Mob.StopSleeping();
        this.earliestSleep = context.GameTime + AwakeAfterStopping;
    }
}
