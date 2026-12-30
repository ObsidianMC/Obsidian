using Obsidian.API.AI;

namespace Obsidian.Entities.AI.Brain;

/// <summary>The behaviours of a fighting warden that it doesn't share with other mobs.</summary>
internal static class WardenFightBehaviors
{
    /// <summary>
    /// Vanilla's <c>DIG_COOLDOWN_SETTER</c>: a warden that fights puts off digging down, if it remembers when it last
    /// had something to do.
    /// </summary>
    public static OneShotBehavior PutOffDigging() => new(
        "put_off_digging",
        [(VanillaMemories.DigCooldown, MemoryState.Registered)],
        context =>
        {
            ((Warden)context.Mob).RefreshDigCooldown();
            return true;
        });

    /// <summary>
    /// Vanilla's <c>StopAttackingIfTargetInvalid</c> as the warden uses it: drops a target it's no longer angry enough
    /// for, may no longer attack, or that left the level. It forgets its anger at one it may not attack, and puts off
    /// digging down.
    /// </summary>
    /// <remarks>
    /// Unlike in <see cref="CombatBehaviors.StopAttackingIfTargetInvalid"/>, the warden never tires of a target it
    /// can't reach, and its own rule of whom it may attack replaces the one of other mobs.
    /// </remarks>
    public static OneShotBehavior StopAttackingInvalidTarget() => new(
        "stop_attacking_if_target_invalid",
        [
            (VanillaMemories.AttackTarget, MemoryState.Present),
            (VanillaMemories.CantReachWalkTargetSince, MemoryState.Registered),
        ],
        context =>
        {
            var warden = (Warden)context.Mob;
            context.Memories.TryGet(VanillaMemories.AttackTarget, out var target);
            var mayAttack = warden.CanTarget(target);
            var isPresent = target is not null && ReferenceEquals(context.Level.FindEntity(target.Uuid), target);
            if (mayAttack && isPresent && warden.ActiveAnger >= WardenAnger.AngryThreshold)
                return true;

            var brain = warden.Brain!;
            brain.ChangeTarget(null, TargetReason.Forgotten);
            brain.Defer(() =>
            {
                // A handler of the event may have kept the target.
                if (ReferenceEquals(warden.Target, target))
                    return default;

                if (!mayAttack)
                    warden.Anger.Clear(target!);

                warden.RefreshDigCooldown();
                return default;
            });
            return true;
        });

    /// <summary>
    /// Vanilla's <c>SetEntityLookTarget</c> for the attack target: looks at its eyes when it looks at nothing else,
    /// sees it within <see cref="Warden.FightLookRange"/> and isn't ridden by it.
    /// </summary>
    public static OneShotBehavior LookAtTarget() => new(
        "look_at_attack_target",
        [
            (VanillaMemories.LookTarget, MemoryState.Absent),
            (VanillaMemories.VisibleMobs, MemoryState.Present),
        ],
        context =>
        {
            var warden = (Warden)context.Mob;
            context.Memories.TryGet(VanillaMemories.VisibleMobs, out var visible);
            var range = warden.FightLookRange * warden.FightLookRange;
            var found = visible!.FindClosest(entity =>
                ReferenceEquals(entity, warden.Target)
                && (entity.Position - warden.Position).MagnitudeSquared() <= range
                && !ReferenceEquals((entity as Entity)?.Vehicle, warden));
            if (found is null)
                return false;

            context.Memories.Set(VanillaMemories.LookTarget, new PositionTarget.Entity(found, true));
            return true;
        });
}
