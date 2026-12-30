using Obsidian.API.AI;

namespace Obsidian.Entities.AI.Brain;

/// <summary>
/// Vanilla's <c>Emerging</c>: a summoned warden takes its time to come out of the ground, heard from afar, and then
/// stands up. Once started it runs to its end, even after the warden's emerging memory ran out.
/// </summary>
internal sealed class WardenEmergeBehavior() : TimedBehavior(
    "emerge",
    [
        (VanillaMemories.IsEmerging, MemoryState.Present),
        (VanillaMemories.WalkTarget, MemoryState.Absent),
        (VanillaMemories.LookTarget, MemoryState.Registered),
    ],
    (int)Warden.EmergingTicks,
    (int)Warden.EmergingTicks)
{
    protected override void Start(in BrainContext context)
    {
        var warden = (Warden)context.Mob;
        warden.SetPose(Pose.Emerging);
        warden.PlaySound("minecraft:entity.warden.emerge", Warden.BurrowVolume);
    }

    protected override bool CanContinue(in BrainContext context) => true;

    protected override void Finish(in BrainContext context)
    {
        var warden = (Warden)context.Mob;
        if (warden.Pose == Pose.Emerging)
            warden.SetPose(Pose.Standing);
    }
}

/// <summary>
/// Vanilla's <c>ForceUnmount</c>: a warden about to dig that rides something first takes off whoever rides it, and then
/// gets off itself.
/// </summary>
internal sealed class ForceUnmountBehavior() : TimedBehavior("force_unmount", [], DefaultTicks, DefaultTicks)
{
    // The run time of vanilla's behaviours that name none. It stops on the tick it starts, but the time is still drawn.
    private const int DefaultTicks = 60;

    protected override bool CanStart(in BrainContext context) => context.Mob.Vehicle is not null;

    protected override void Start(in BrainContext context)
    {
        context.Mob.EjectPassengers();
        context.Mob.StopRiding();
    }
}

/// <summary>
/// Vanilla's <c>Digging</c>: a warden with nothing left to do digs into the ground and is gone once it's down, whatever
/// it turned to meanwhile. One that floats in water or lava can't dig, and is gone at once.
/// </summary>
internal sealed class WardenDigBehavior() : TimedBehavior(
    "dig",
    [
        (VanillaMemories.AttackTarget, MemoryState.Absent),
        (VanillaMemories.WalkTarget, MemoryState.Absent),
    ],
    DiggingTicks,
    DiggingTicks)
{
    private const int DiggingTicks = 100;

    protected override bool CanStart(in BrainContext context)
    {
        var mob = context.Mob;
        return IsOnGround(mob) || mob.InWater || mob.InLava;
    }

    protected override void Start(in BrainContext context)
    {
        var warden = (Warden)context.Mob;
        if (IsOnGround(warden))
        {
            warden.SetPose(Pose.Digging);
            warden.PlaySound("minecraft:entity.warden.dig", Warden.BurrowVolume);
            return;
        }

        warden.PlaySound("minecraft:entity.warden.agitated", Warden.BurrowVolume);
        this.Stop(context);
    }

    protected override bool CanContinue(in BrainContext context) => !((Warden)context.Mob).IsLeaving;

    protected override void Finish(in BrainContext context) => ((Warden)context.Mob).Leave();

    private static bool IsOnGround(Mob mob) => mob.MovementFlags.HasFlag(MovementFlags.OnGround);
}
