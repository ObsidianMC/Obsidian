using Obsidian.API.AI;
using Obsidian.API.World.Generator.RandomSources;

namespace Obsidian.Entities.AI.Brain;

/// <summary>
/// Vanilla's brain behaviours for fliers: strolls through the air, and following toward an entity's eyes.
/// </summary>
internal static class FlyingBehaviors
{
    /// <summary>
    /// Vanilla's <c>RandomStroll.fly</c>: without a walk target, picks a position in the air within a quarter turn of
    /// where the mob looks, up to 10 blocks across and 7 up or down, lowered by 2, or erases the walk target when
    /// there's none. Its search draws from the mob's random.
    /// </summary>
    public static OneShotBehavior FlyStroll(float speed) => new(
        "fly_stroll",
        [(VanillaMemories.WalkTarget, MemoryState.Absent)],
        context =>
        {
            if (context.Mob is not PathfinderMob mob)
                return false;

            var position = AirPosition(mob, 10, 7, -2);
            context.Memories.Set(
                VanillaMemories.WalkTarget,
                position is VectorD point ? AnimalBehaviors.WalkToBlock(point, speed, 0) : null);
            return true;
        });

    /// <summary>
    /// Vanilla's <c>BabyFollowAdult</c> over any nearest-entity memory: a baby looks at the entity
    /// <paramref name="nearest"/> holds and walks to it, when it's nearer than <paramref name="maxDistance"/> + 1
    /// blocks and no nearer than <paramref name="minDistance"/>, stopping within <paramref name="minDistance"/> - 1.
    /// With <paramref name="targetEyes"/>, as a flier follows, it walks to the entity's eyes.
    /// </summary>
    public static OneShotBehavior FollowWhenBaby<T>(
        MemoryKey<T> nearest,
        int minDistance,
        int maxDistance,
        float speed,
        bool targetEyes)
        where T : class, IEntity => new(
        "baby_follow_adult",
        [
            (nearest, MemoryState.Present),
            (VanillaMemories.LookTarget, MemoryState.Registered),
            (VanillaMemories.WalkTarget, MemoryState.Absent),
        ],
        context =>
        {
            if (context.Mob is not IAgeable { IsBaby: true })
                return false;

            context.Memories.TryGet(nearest, out var followed);
            var distance = (followed!.Position - context.Mob.Position).MagnitudeSquared();
            var reach = maxDistance + 1.0;
            if (distance >= reach * reach || distance < (double)minDistance * minDistance)
                return false;

            var look = new PositionTarget.Entity(followed, true) { TargetEyeHeight = targetEyes };
            var walk = new PositionTarget.Entity(followed, targetEyes) { TargetEyeHeight = targetEyes };
            context.Memories.Set(VanillaMemories.LookTarget, look);
            context.Memories.Set(VanillaMemories.WalkTarget, new WalkTarget(walk, speed, minDistance - 1));
            return true;
        });

    /// <summary>
    /// Vanilla's <c>AirAndWaterRandomPos.getPos</c> toward where the mob looks, within a quarter turn either side.
    /// </summary>
    public static VectorD? AirPosition(PathfinderMob mob, int horizontal, int vertical, int flyingHeight)
    {
        var (x, z) = ViewDirection(mob);
        return RandomPosition.FindInAir(mob, horizontal, vertical, flyingHeight, x, z, (float)(Math.PI / 2));
    }

    // Entity.getViewVector(0)'s horizontal part, from the pitch and head yaw the mob had as the tick began. The brain
    // runs before this tick's controls turn the mob, so they're its pitch and head yaw now. Vanilla works it out in
    // floats with its sine table, and the direction's angle depends on it exactly.
    private static (double X, double Z) ViewDirection(Mob mob)
    {
        var pitch = mob.Pitch * (float)(Math.PI / 180.0);
        var yaw = -mob.LookControl.HeadYaw * (float)(Math.PI / 180.0);
        var pitchCos = Mth.Cos(pitch);
        return (Mth.Sin(yaw) * pitchCos, Mth.Cos(yaw) * pitchCos);
    }
}

/// <summary>
/// Vanilla's <c>AnimalPanic</c> for a flier: it runs to random positions in the air within 5 blocks across and 4 up
/// or down, raised by <paramref name="flyHeight"/>, toward where it looks.
/// </summary>
internal sealed class FlyingPanicBehavior(float speed, int flyHeight) : AnimalPanicBehavior(speed)
{
    private readonly float speed = speed;

    // A burning mob's search for water isn't modelled (docs/known-gaps/happy-ghasts.md).
    protected override void Tick(in BrainContext context)
    {
        if (context.Mob is not PathfinderMob mob || mob.NavigationBackend.IsNavigating)
            return;

        if (FlyingBehaviors.AirPosition(mob, 5, 4, flyHeight) is VectorD position)
            context.Memories.Set(VanillaMemories.WalkTarget, AnimalBehaviors.WalkToBlock(position, this.speed, 0));
    }
}

/// <summary>
/// Vanilla's <c>nearest_adult_any_type</c> sensor: from the mob's last scan of visible living entities, the nearest
/// followable friendly mob of any type that isn't a baby.
/// </summary>
internal sealed class AdultAnyTypeSensor() : VanillaSensor("minecraft:nearest_adult_any_type")
{
    protected override void Scan(in BrainContext context)
    {
        if (!context.Memories.TryGet(VanillaMemories.VisibleMobs, out var visible))
            return;

        var adult = visible.FindClosest(entity =>
            entity.Type is EntityType type
            && TagsRegistry.EntityType.FollowableFriendlyMobs.Entries.Contains((int)type)
            && entity is not IAgeable { IsBaby: true });
        context.Memories.Set(VanillaMemories.NearestVisibleAdult, adult);
    }
}
