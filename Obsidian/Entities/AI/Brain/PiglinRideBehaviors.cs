using Obsidian.API.AI;

namespace Obsidian.Entities.AI.Brain;

/// <summary>
/// The brain behaviours with which a baby piglin rides baby hoglins: wanting to, getting on and getting off. Each matches
/// vanilla's behaviour of the same job, its memory conditions and the order of its draws from the level's random.
/// </summary>
internal static class PiglinRideBehaviors
{
    // Vanilla's PiglinAi.RIDE_START_INTERVAL, 10 to 40 seconds.
    private const int MinSeekTicks = 200;
    private const int MaxSeekTicks = 800;

    // Vanilla's PiglinAi.RIDE_DURATION, 10 to 30 seconds.
    private const int MinRideTicks = 200;
    private const int MaxRideTicks = 600;

    // Vanilla's Mount.CLOSE_ENOUGH_TO_START_RIDING_DIST, also how near the walk to the mount ends.
    private const int BoardingDistance = 1;

    /// <summary>
    /// Vanilla's <c>PiglinAi.babySometimesRideBabyHoglin</c>: a baby that sees a baby hoglin waits for a drawn time,
    /// counted only while it sees one, then wants to ride it for another.
    /// </summary>
    public static OneShotBehavior SeekRide() => new(
        "copy_memory_with_expiry",
        [
            (VanillaMemories.NearestVisibleBabyHoglin, MemoryState.Present),
            (VanillaMemories.RideTarget, MemoryState.Absent),
        ],
        context =>
        {
            if (context.Mob is not Piglin { IsBaby: true } piglin || !IsTimeToRide(piglin, context))
                return false;

            context.Memories.TryGet(VanillaMemories.NearestVisibleBabyHoglin, out var hoglin);
            var duration = MinRideTicks + context.NextLevelInt(MaxRideTicks - MinRideTicks + 1);
            context.Memories.Set(VanillaMemories.RideTarget, hoglin, duration);
            return true;
        });

    // Vanilla's SetEntityLookTargetSometimes.Ticker: the tick that draws the wait counts as its first.
    private static bool IsTimeToRide(Piglin piglin, in BrainContext context)
    {
        if (piglin.RideTicker == 0)
        {
            piglin.RideTicker = MinSeekTicks + context.NextLevelInt(MaxSeekTicks - MinSeekTicks + 1) - 1;
            return false;
        }

        return --piglin.RideTicker == 0;
    }

    /// <summary>
    /// Vanilla's <c>Mount</c>: without a walk target, a mob that rides nothing gets on what it wants to ride once it's
    /// within a block, and looks at and walks to it until then.
    /// </summary>
    public static OneShotBehavior Mount(float speed) => new(
        "mount",
        [
            (VanillaMemories.LookTarget, MemoryState.Registered),
            (VanillaMemories.WalkTarget, MemoryState.Absent),
            (VanillaMemories.RideTarget, MemoryState.Present),
        ],
        context =>
        {
            var mob = context.Mob;
            if (mob.Vehicle is not null || !context.Memories.TryGet(VanillaMemories.RideTarget, out var ride))
                return false;

            if (IsWithin(mob, ride, BoardingDistance))
            {
                if (ride is Entity mount)
                    mob.TryBoard(mount);

                return true;
            }

            var feet = new PositionTarget.Entity(ride, false);
            context.Memories.Set(VanillaMemories.LookTarget, new PositionTarget.Entity(ride, true));
            context.Memories.Set(VanillaMemories.WalkTarget, new WalkTarget(feet, speed, BoardingDistance));
            return true;
        });

    /// <summary>
    /// Vanilla's <c>DismountOrSkipMounting</c> with <c>PiglinAi.wantsToStopRiding</c>: gets off what the mob rides, or
    /// gives up on what it wants to, once that's dead, in another level or <paramref name="maxDistance"/> or more away,
    /// or once it no longer suits the mob.
    /// </summary>
    public static OneShotBehavior StopRiding(int maxDistance) => new(
        "dismount_or_skip_mounting",
        [(VanillaMemories.RideTarget, MemoryState.Registered)],
        context =>
        {
            var mob = context.Mob;
            context.Memories.TryGet(VanillaMemories.RideTarget, out var wanted);
            var ride = mob.Vehicle ?? wanted;
            if (ride is null)
                return false;

            var valid = IsAlive(ride) && IsWithin(mob, ride, maxDistance) && ReferenceEquals(ride.Level, mob.Level);
            if (valid && !WantsToStopRiding(mob, ride))
                return false;

            mob.StopRiding();
            context.Memories.Erase(VanillaMemories.RideTarget);
            return true;
        });

    /// <summary>Vanilla's <c>PiglinAi.isBabyRidingBaby</c>: whether a baby piglin rides a baby piglin or hoglin.</summary>
    public static bool IsBabyRidingBaby(Piglin piglin) =>
        piglin is { IsBaby: true, Vehicle: Piglin { IsBaby: true } or Hoglin { IsBaby: true } };

    // A piglin that rides nothing carries nobody either: the riders above one that got off follow it.
    private static bool WantsToStopRiding(Mob mob, IEntity ride)
    {
        if (ride is not Mob mount)
            return false;

        return mount is not IAgeable { IsBaby: true }
            || WasHurtRecently(mob)
            || WasHurtRecently(mount)
            || mount is Piglin { Vehicle: null };
    }

    // A hoglin's brain has no such memory, so a hit on it throws nobody off.
    private static bool WasHurtRecently(Mob mob) => mob.MemoryStore.Has(VanillaMemories.HurtBy);

    private static bool IsAlive(IEntity entity) => entity is Entity { IsActive: true };

    private static bool IsWithin(Mob mob, IEntity entity, double range) =>
        (entity.Position - mob.Position).MagnitudeSquared() < range * range;
}
