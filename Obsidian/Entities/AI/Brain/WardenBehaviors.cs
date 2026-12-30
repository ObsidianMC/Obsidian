using Obsidian.API.AI;

namespace Obsidian.Entities.AI.Brain;

/// <summary>The brain behaviours only the warden has that act once.</summary>
internal static class WardenBehaviors
{
    // How long the warden waits between two sniffs, in ticks, both ends included.
    private const int MinSniffCooldown = 100;
    private const int MaxSniffCooldown = 200;

    /// <summary>
    /// Vanilla's <c>SetWardenLookTarget</c>: without a target, looks at the block its roar target stands in, or else at
    /// the last disturbance.
    /// </summary>
    public static OneShotBehavior LookAtSuspicion() => new(
        "look_at_suspicion",
        [
            (VanillaMemories.LookTarget, MemoryState.Registered),
            (VanillaMemories.DisturbanceLocation, MemoryState.Registered),
            (VanillaMemories.RoarTarget, MemoryState.Registered),
            (VanillaMemories.AttackTarget, MemoryState.Absent),
        ],
        context =>
        {
            var memories = context.Memories;
            Vector suspicion;
            if (memories.TryGet(VanillaMemories.RoarTarget, out var roarTarget))
                suspicion = (Vector)roarTarget.Position.Floor();
            else if (!memories.TryGet(VanillaMemories.DisturbanceLocation, out suspicion))
                return false;

            memories.Set(VanillaMemories.LookTarget, new PositionTarget.Block(suspicion));
            return true;
        });

    /// <summary>
    /// Vanilla's <c>SetRoarTarget</c>: with nobody to roar at or attack yet, an angry warden chooses the suspect it
    /// turns on, and forgets since when it couldn't reach its walk target.
    /// </summary>
    public static OneShotBehavior ChooseRoarTarget() => new(
        "choose_roar_target",
        [
            (VanillaMemories.RoarTarget, MemoryState.Absent),
            (VanillaMemories.AttackTarget, MemoryState.Absent),
            (VanillaMemories.CantReachWalkTargetSince, MemoryState.Registered),
        ],
        context =>
        {
            var warden = (Warden)context.Mob;
            if (warden.AngryAt is not ILiving suspect || !warden.CanTarget(suspect))
                return false;

            context.Memories.Set(VanillaMemories.RoarTarget, suspect);
            context.Memories.Erase(VanillaMemories.CantReachWalkTargetSince);
            return true;
        });

    /// <summary>
    /// Vanilla's <c>TryToSniff</c>: with somebody to find near and nothing heard, stops and starts to sniff. The time
    /// until it may sniff again draws from the level's random.
    /// </summary>
    public static OneShotBehavior TryToSniff() => new(
        "try_to_sniff",
        [
            (VanillaMemories.IsSniffing, MemoryState.Registered),
            (VanillaMemories.WalkTarget, MemoryState.Registered),
            (VanillaMemories.SniffCooldown, MemoryState.Absent),
            (VanillaMemories.NearestAttackable, MemoryState.Present),
            (VanillaMemories.DisturbanceLocation, MemoryState.Absent),
        ],
        context =>
        {
            var memories = context.Memories;
            var cooldown = MinSniffCooldown + context.NextLevelInt(MaxSniffCooldown - MinSniffCooldown + 1);
            memories.Set(VanillaMemories.IsSniffing, MemoryFlag.Value);
            memories.Set(VanillaMemories.SniffCooldown, MemoryFlag.Value, cooldown);
            memories.Erase(VanillaMemories.WalkTarget);
            ((Warden)context.Mob).SetPose(Pose.Sniffing);
            return true;
        });
}
