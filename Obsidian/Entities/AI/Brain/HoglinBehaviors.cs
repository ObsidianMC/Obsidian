using Obsidian.API.AI;

namespace Obsidian.Entities.AI.Brain;

/// <summary>
/// The brain behaviours the hoglin brought: calming down near something that repels it, and walking away from a
/// remembered place or entity. Each matches vanilla's behaviour of the same job and its memory conditions.
/// </summary>
internal static class HoglinBehaviors
{
    // How far a walk away may lead, and how many searches for a place it gets, as vanilla's SetWalkTargetAwayFrom has.
    private const int AwayHorizontal = 16;
    private const int AwayVertical = 7;
    private const int AwaySearches = 10;

    /// <summary>
    /// Vanilla's <c>BecomePassiveIfMemoryPresent</c>: once <paramref name="pacifying"/> is there and the mob isn't
    /// pacified yet, pacifies it for <paramref name="duration"/> ticks and drops its target.
    /// </summary>
    /// <remarks>The target is dropped through the mob's target path, so a plugin that cancels the change keeps it.
    /// </remarks>
    public static OneShotBehavior BecomePassiveIf(MemoryKey pacifying, int duration) => new(
        "become_passive_if_memory_present",
        [
            (VanillaMemories.AttackTarget, MemoryState.Registered),
            (VanillaMemories.Pacified, MemoryState.Absent),
            (pacifying, MemoryState.Present),
        ],
        context =>
        {
            context.Memories.Set(VanillaMemories.Pacified, true, duration);
            if (context.Mob.Target is not null)
                context.Mob.Brain!.ChangeTarget(null, TargetReason.Forgotten);

            return true;
        });

    /// <summary>
    /// Vanilla's <c>SetWalkTargetAwayFrom.pos</c>: <see cref="WalkAwayFrom{TEntity}"/> for a remembered block, measured
    /// from the middle of its floor.
    /// </summary>
    public static OneShotBehavior WalkAwayFrom(
        MemoryKey<Vector> source,
        float speed,
        int desiredDistance,
        bool interruptsWalk) => WalkAwayFrom(
        source,
        block => new VectorD(block.X + 0.5, block.Y, block.Z + 0.5),
        speed,
        desiredDistance,
        interruptsWalk);

    /// <summary>
    /// Vanilla's <c>SetWalkTargetAwayFrom.entity</c>: while the mob is nearer than <paramref name="desiredDistance"/>
    /// to the remembered entity, picks a place on land away from it and walks there at <paramref name="speed"/>. A mob
    /// already walking goes on, unless <paramref name="interruptsWalk"/> is set and that walk isn't one at this speed
    /// that leads away. The searches draw from the mob's random; when none finds a place the walk target stays.
    /// </summary>
    public static OneShotBehavior WalkAwayFrom<TEntity>(
        MemoryKey<TEntity> source,
        float speed,
        int desiredDistance,
        bool interruptsWalk) where TEntity : class, IEntity => WalkAwayFrom(
        source,
        entity => entity.Position,
        speed,
        desiredDistance,
        interruptsWalk);

    private static OneShotBehavior WalkAwayFrom<T>(
        MemoryKey<T> source,
        Func<T, VectorD> positionOf,
        float speed,
        int desiredDistance,
        bool interruptsWalk) => new(
        "set_walk_target_away_from",
        [(VanillaMemories.WalkTarget, MemoryState.Registered), (source, MemoryState.Present)],
        context =>
        {
            if (context.Mob is not PathfinderMob mob || !context.Memories.TryGet(source, out var value))
                return false;

            var walks = context.Memories.TryGet(VanillaMemories.WalkTarget, out var walk);
            if (walks && !interruptsWalk)
                return false;

            var avoided = positionOf(value!);
            var toAvoided = avoided - mob.Position;
            if (toAvoided.MagnitudeSquared() >= desiredDistance * desiredDistance)
                return false;

            if (walks && walk!.Speed == speed)
            {
                var toWalkTarget = AnimalBehaviors.PositionOf(walk.Target) - mob.Position;
                if (Dot(toWalkTarget, toAvoided) < 0)
                    return false;
            }

            for (var search = 0; search < AwaySearches; search++)
            {
                if (RandomPosition.FindAwayOnLand(mob, 0, AwayHorizontal, AwayVertical, avoided) is VectorD place)
                {
                    context.Memories.Set(
                        VanillaMemories.WalkTarget,
                        AnimalBehaviors.WalkToBlock(place, speed, 0));
                    break;
                }
            }

            return true;
        });

    private static double Dot(VectorD left, VectorD right) =>
        left.X * right.X + left.Y * right.Y + left.Z * right.Z;
}
