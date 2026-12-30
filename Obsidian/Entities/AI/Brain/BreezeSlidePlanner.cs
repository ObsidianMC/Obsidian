using Obsidian.API.AI;
using Obsidian.API.World.Generator.RandomSources;

namespace Obsidian.Entities.AI.Brain;

/// <summary>
/// Vanilla's breeze <c>Slide</c>: gives a breeze that has a target and stands on the ground a block to slide to, which
/// ends its fight activity until <see cref="BreezeSlideBehavior"/> has walked it there. One too near its target backs
/// off if it can. Any other goes behind the target or to a middle distance from it.
/// </summary>
internal sealed class BreezeSlidePlanner() : TimedBehavior(
    "breeze_slide",
    [
        (VanillaMemories.AttackTarget, MemoryState.Present),
        (VanillaMemories.WalkTarget, MemoryState.Absent),
        (VanillaMemories.BreezeJumpCooldown, MemoryState.Absent),
        (VanillaMemories.BreezeShoot, MemoryState.Absent),
    ],
    60,
    60)
{
    private const float SlideSpeed = 0.6f;
    private const int CloseEnough = 1;

    // The cylinder around the middle of the breeze's block in which a target is too near.
    private const double NearRadius = 4;
    private const double NearHeight = 10;

    private const int BackOffRange = 5;

    // How far from the target the middle distance may be.
    private const double FarthestMiddle = 8;
    private const double NearestMiddle = 4;

    protected override bool CanStart(in BrainContext context)
    {
        var breeze = (Breeze)context.Mob;
        return breeze.MovementFlags.HasFlag(MovementFlags.OnGround)
            && !breeze.InWater
            && breeze.Pose == Pose.Standing;
    }

    protected override void Start(in BrainContext context)
    {
        if (!context.Memories.TryGet(VanillaMemories.AttackTarget, out var target))
            return;

        var breeze = (Breeze)context.Mob;
        var destination = PointAway(breeze, target) ?? PointAround(breeze, target);

        var block = new PositionTarget.Block((Vector)destination.Floor());
        context.Memories.Set(VanillaMemories.WalkTarget, new WalkTarget(block, SlideSpeed, CloseEnough));
    }

    // Away from a target that is too near, unless a wall is in between or the place is no farther from the target.
    private static VectorD? PointAway(Breeze breeze, ILiving target)
    {
        if (!IsNear(breeze, target))
            return null;

        if (RandomPosition.FindAway(breeze, BackOffRange, BackOffRange, target.Position) is not VectorD away)
            return null;

        if (breeze.Terrain.RaycastCollisions(breeze.Position, away) is not null)
            return null;

        var distance = (breeze.Position - target.Position).MagnitudeSquared();
        return (away - target.Position).MagnitudeSquared() > distance ? away : null;
    }

    private static bool IsNear(Breeze breeze, ILiving target)
    {
        var center = breeze.Position.Floor() + new VectorD(0.5, 0.5, 0.5);
        var offset = target.Position - center;
        return offset.X * offset.X + offset.Z * offset.Z < NearRadius * NearRadius
            && Math.Abs(offset.Y) < NearHeight;
    }

    // Vanilla's draws in their order: the choice, and then those of the place chosen.
    private static VectorD PointAround(Breeze breeze, ILiving target)
    {
        var random = (MobRandom)breeze.Random;
        if (random.NextBoolean())
            return BreezeLongJumpBehavior.PointBehind(target, breeze);

        var toTarget = target.Position - breeze.Position;
        var fromTarget = FarthestMiddle + random.NextDouble() * (NearestMiddle - FarthestMiddle);
        return breeze.Position + LongJumpFlight.Direction(toTarget) * (toTarget.Magnitude - fromTarget);
    }
}
