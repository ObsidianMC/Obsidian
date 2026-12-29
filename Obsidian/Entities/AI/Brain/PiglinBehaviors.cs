using Obsidian.API.AI;

namespace Obsidian.Entities.AI.Brain;

/// <summary>
/// The brain behaviours the ordinary piglin brought: fearing what a sensor found for a while, celebrating a dead target
/// and gathering where it died. Each matches vanilla's behaviour of the same job and its memory conditions.
/// </summary>
internal static class PiglinBehaviors
{
    /// <summary>
    /// Vanilla's <c>CopyMemoryWithExpiry</c> into the avoid target: while the mob avoids nothing and
    /// <paramref name="condition"/> holds, it avoids what <paramref name="source"/> remembers for
    /// <paramref name="minTicks"/> to <paramref name="maxTicks"/> ticks, drawn from the level's random.
    /// </summary>
    public static OneShotBehavior Avoid<T>(
        MemoryKey<T> source,
        Func<Mob, bool> condition,
        int minTicks,
        int maxTicks) where T : class, ILiving => new(
        "copy_memory_with_expiry",
        [(source, MemoryState.Present), (VanillaMemories.AvoidTarget, MemoryState.Absent)],
        context =>
        {
            if (!condition(context.Mob) || !context.Memories.TryGet(source, out var threat))
                return false;

            var duration = minTicks + context.NextLevelInt(maxTicks - minTicks + 1);
            context.Memories.Set(VanillaMemories.AvoidTarget, threat, duration);
            return true;
        });

    /// <summary>
    /// Vanilla's <c>StartCelebratingIfTargetDead</c>: once the target is dead, remembers where for
    /// <paramref name="duration"/> ticks, and forgets it and the anger at it, but a player only while the
    /// <c>forgive_dead_players</c> rule is on. It dances for as long if <paramref name="wantsToDance"/>, asked once for
    /// the mob and its dead target, says so.
    /// </summary>
    public static OneShotBehavior CelebrateDeadTarget(int duration, Func<Mob, ILiving, bool> wantsToDance) => new(
        "start_celebrating_if_target_dead",
        [
            (VanillaMemories.AttackTarget, MemoryState.Present),
            (VanillaMemories.AngryAt, MemoryState.Registered),
            (VanillaMemories.CelebrateLocation, MemoryState.Absent),
            (VanillaMemories.Dancing, MemoryState.Registered),
        ],
        context =>
        {
            context.Memories.TryGet(VanillaMemories.AttackTarget, out var target);
            if (target!.Health > 0)
                return false;

            if (wantsToDance(context.Mob, target))
                context.Memories.Set(VanillaMemories.Dancing, true, duration);

            context.Memories.Set(VanillaMemories.CelebrateLocation, (Vector)target.Position.Floor(), duration);
            if (target is not IPlayer || context.Level.LevelData.GetBooleanRule("forgive_dead_players"))
                context.Mob.Brain!.ChangeTarget(null, TargetReason.Forgotten, VanillaMemories.AngryAt);

            return true;
        });

    /// <summary>
    /// Vanilla's <c>GoToTargetLocation</c> for the place it celebrates at: without a target or a walk, looks at and
    /// walks to a block next to it, picked by two draws from the level's random, unless it's near enough already.
    /// </summary>
    public static OneShotBehavior GoToCelebration(float speed, int closeEnough) => new(
        "go_to_target_location",
        [
            (VanillaMemories.CelebrateLocation, MemoryState.Present),
            (VanillaMemories.AttackTarget, MemoryState.Absent),
            (VanillaMemories.WalkTarget, MemoryState.Absent),
            (VanillaMemories.LookTarget, MemoryState.Registered),
        ],
        context =>
        {
            context.Memories.TryGet(VanillaMemories.CelebrateLocation, out var place);
            var feet = (Vector)context.Mob.Position.Floor();
            if (((VectorD)place - (VectorD)feet).MagnitudeSquared() < closeEnough * closeEnough)
                return true;

            var offsetX = context.NextLevelInt(3) - 1;
            var offsetZ = context.NextLevelInt(3) - 1;
            var target = new PositionTarget.Block(place + new Vector(offsetX, 0, offsetZ));
            context.Memories.Set(VanillaMemories.LookTarget, target);
            context.Memories.Set(VanillaMemories.WalkTarget, new WalkTarget(target, speed, closeEnough));
            return true;
        });

    /// <summary>
    /// Vanilla's <c>RandomStroll.stroll</c> with its own reach: <see cref="AnimalBehaviors.LandStroll"/> to a place
    /// within <paramref name="horizontal"/> and <paramref name="vertical"/> blocks.
    /// </summary>
    public static OneShotBehavior StrollNearby(float speed, int horizontal, int vertical) => new(
        "land_stroll",
        [(VanillaMemories.WalkTarget, MemoryState.Absent)],
        context =>
        {
            if (context.Mob is not PathfinderMob mob)
                return false;

            var position = RandomPosition.Find(mob, horizontal, vertical, land: true);
            context.Memories.Set(
                VanillaMemories.WalkTarget,
                position is VectorD point ? AnimalBehaviors.WalkToBlock(point, speed, 0) : null);
            return true;
        });
}