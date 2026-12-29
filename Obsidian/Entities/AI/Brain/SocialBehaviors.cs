using Obsidian.API.AI;

namespace Obsidian.Entities.AI.Brain;

/// <summary>
/// The brain behaviours that notice, look at and walk to the living entities a mob's last scan saw. None draws.
/// </summary>
internal static class SocialBehaviors
{
    /// <summary>
    /// Vanilla's <c>SetEntityLookTarget</c> for one type: looks at the nearest visible one within
    /// <paramref name="maxDistance"/> that doesn't ride the mob.
    /// </summary>
    public static OneShotBehavior LookAt(EntityType type, float maxDistance) =>
        LookAt(entity => entity.Type == type, maxDistance);

    /// <summary><see cref="LookAt(EntityType, float)"/> for a living entity of any type.</summary>
    public static OneShotBehavior LookAtAny(float maxDistance) => LookAt(_ => true, maxDistance);

    /// <summary>
    /// Vanilla's <c>InteractWith</c>: without a walk target, looks at and walks to the nearest visible entity of the
    /// type within <paramref name="range"/>. It succeeds, doing nothing, when it sees one only further away.
    /// </summary>
    public static OneShotBehavior InteractWith(EntityType type, int range, float speed, int stopDistance) => new(
        "interact_with",
        [
            (VanillaMemories.InteractionTarget, MemoryState.Registered),
            (VanillaMemories.LookTarget, MemoryState.Registered),
            (VanillaMemories.WalkTarget, MemoryState.Absent),
            (VanillaMemories.VisibleMobs, MemoryState.Present),
        ],
        context =>
        {
            context.Memories.TryGet(VanillaMemories.VisibleMobs, out var visible);
            if (visible!.FindClosest(entity => entity.Type == type) is null)
                return false;

            var closest = visible.FindClosest(entity => IsWithin(context.Mob, entity, range) && entity.Type == type);
            if (closest is null)
                return true;

            var feet = new PositionTarget.Entity(closest, false);
            context.Memories.Set(VanillaMemories.InteractionTarget, closest);
            context.Memories.Set(VanillaMemories.LookTarget, new PositionTarget.Entity(closest, true));
            context.Memories.Set(VanillaMemories.WalkTarget, new WalkTarget(feet, speed, stopDistance));
            return true;
        });

    /// <summary>
    /// Vanilla's <c>SetLookAndInteract</c>: without an interaction target, takes and looks at the nearest visible
    /// entity of the type within <paramref name="range"/>.
    /// </summary>
    public static OneShotBehavior LookAndInteract(EntityType type, int range) => new(
        "look_and_interact",
        [
            (VanillaMemories.LookTarget, MemoryState.Registered),
            (VanillaMemories.InteractionTarget, MemoryState.Absent),
            (VanillaMemories.VisibleMobs, MemoryState.Present),
        ],
        context =>
        {
            context.Memories.TryGet(VanillaMemories.VisibleMobs, out var visible);
            var closest = visible!.FindClosest(entity => IsWithin(context.Mob, entity, range) && entity.Type == type);
            if (closest is null)
                return false;

            context.Memories.Set(VanillaMemories.InteractionTarget, closest);
            context.Memories.Set(VanillaMemories.LookTarget, new PositionTarget.Entity(closest, true));
            return true;
        });

    /// <summary>
    /// Vanilla's <c>StopBeingAngryIfTargetDead</c>: forgets whom the mob is angry at once they're dead, but a player
    /// only while the <c>forgive_dead_players</c> rule is on. One that isn't in the level stays remembered.
    /// </summary>
    public static OneShotBehavior StopBeingAngryIfTargetDead() => new(
        "stop_being_angry_if_target_dead",
        [(VanillaMemories.AngryAt, MemoryState.Present)],
        context =>
        {
            context.Memories.TryGet(VanillaMemories.AngryAt, out var uuid);
            var isDead = context.Level.FindEntity(uuid) is ILiving { Health: <= 0 } dead
                && (dead is not IPlayer || context.Level.LevelData.GetBooleanRule("forgive_dead_players"));
            if (isDead)
                context.Memories.Erase(VanillaMemories.AngryAt);

            return true;
        });

    /// <summary><see cref="LookAt(EntityType, float)"/> for those <paramref name="accepts"/> says yes to.</summary>
    public static OneShotBehavior LookAt(Func<ILiving, bool> accepts, float maxDistance) => new(
        "look_at",
        [(VanillaMemories.LookTarget, MemoryState.Absent), (VanillaMemories.VisibleMobs, MemoryState.Present)],
        context =>
        {
            var mob = context.Mob;
            context.Memories.TryGet(VanillaMemories.VisibleMobs, out var visible);
            var closest = visible!.FindClosest(entity =>
                accepts(entity)
                && IsWithin(mob, entity, maxDistance)
                && !mob.Passengers.Any(passenger => ReferenceEquals(passenger, entity)));
            if (closest is null)
                return false;

            context.Memories.Set(VanillaMemories.LookTarget, new PositionTarget.Entity(closest, true));
            return true;
        });

    private static bool IsWithin(Mob mob, ILiving entity, float range) =>
        (entity.Position - mob.Position).MagnitudeSquared() <= range * range;
}
