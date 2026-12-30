using Obsidian.API.AI;
using Obsidian.API.Inventory;

namespace Obsidian.Entities.AI.Brain;

/// <summary>
/// The brain behaviours fighting mobs share: picking a target, walking to it, hitting it on a cooldown and dropping it
/// once it's no longer one. Each matches vanilla's behaviour of the same job and its memory conditions. They draw
/// nothing themselves; a mob's attack draws what its own <see cref="Mob.PerformBrainMeleeAttackAsync"/> draws.
/// </summary>
/// <remarks>
/// The attack-target memory is the mob's target, so a behaviour changes it through <see cref="MobBrain.ChangeTarget"/>,
/// the mob's cancellable target path, which runs right after the behaviour returns; an attack runs there too.
/// </remarks>
internal static class CombatBehaviors
{
    // Vanilla's StopAttackingIfTargetInvalid.TIMEOUT_TO_GET_WITHIN_ATTACK_RANGE.
    private const long TiredOfReachingTicks = 200;

    /// <summary>
    /// Vanilla's <c>Mob.canAttack</c>: a target the mob may attack, alive, in its level and seen as an enemy (not
    /// invulnerable, nor a creative or spectating player), no ghast, and no player on peaceful.
    /// </summary>
    public static bool CanAttack(Mob mob, ILiving target)
    {
        if (target.Type == EntityType.Ghast)
            return false;

        if (target is IPlayer && mob.Level.LevelData.Difficulty == Difficulty.Peaceful)
            return false;

        return mob.IsValidTarget(target) && !IsInvulnerable(target);
    }

    // Vanilla's canBeSeenAsEnemy leaves out a player whose abilities make it invulnerable, and any entity with the
    // saved Invulnerable flag, which Obsidian keeps as it was loaded.
    internal static bool IsInvulnerable(ILiving target)
    {
        if (target is IPlayer player && player.Abilities.HasFlag(PlayerAbility.Invulnerable))
            return true;

        return target is Entity entity
            && entity.UnmodeledData.TryGetBool("Invulnerable", out var invulnerable)
            && invulnerable;
    }

    /// <summary>
    /// Vanilla's <c>StartAttacking</c>: without a target, attacks the one <paramref name="findTarget"/> picks, if the
    /// mob may attack it, and once the change went through forgets since when it couldn't reach its walk target.
    /// </summary>
    public static OneShotBehavior StartAttacking(Func<BrainContext, ILiving?> findTarget) => new(
        "start_attacking",
        [
            (VanillaMemories.AttackTarget, MemoryState.Absent),
            (VanillaMemories.CantReachWalkTargetSince, MemoryState.Registered),
        ],
        context =>
        {
            var target = findTarget(context);
            if (target is null || !CanAttack(context.Mob, target))
                return false;

            context.Mob.Brain!.ChangeTarget(
                target,
                TargetReason.NearestTarget,
                VanillaMemories.CantReachWalkTargetSince);
            return true;
        });

    /// <summary>
    /// Vanilla's <c>StopAttackingIfTargetInvalid</c>: drops the target once the mob may no longer attack it, it died
    /// or left the mob's level, the mob has tried to reach its walk target for over 200 ticks, or the species' own
    /// <paramref name="keepsTarget"/>, if any, no longer holds. <paramref name="onStopped"/>, if any, gets the target
    /// once it's dropped, so not when a handler keeps it.
    /// </summary>
    public static OneShotBehavior StopAttackingIfTargetInvalid(
        Func<BrainContext, ILiving, bool>? keepsTarget = null,
        Action<BrainContext, ILiving>? onStopped = null) => new(
        "stop_attacking_if_target_invalid",
        [
            (VanillaMemories.AttackTarget, MemoryState.Present),
            (VanillaMemories.CantReachWalkTargetSince, MemoryState.Registered),
        ],
        context =>
        {
            context.Memories.TryGet(VanillaMemories.AttackTarget, out var target);
            var valid = CanAttack(context.Mob, target!)
                && !IsTiredOfReaching(context)
                && target!.Health > 0
                && target.Level == context.Mob.Level
                && (keepsTarget is null || keepsTarget(context, target));
            if (valid)
                return true;

            var brain = context.Mob.Brain!;
            brain.ChangeTarget(null, TargetReason.Forgotten);
            if (onStopped is null)
                return true;

            var stopped = context;
            brain.Defer(() =>
            {
                if (!ReferenceEquals(stopped.Mob.Target, target))
                    onStopped(stopped, target!);

                return default;
            });
            return true;
        });

    /// <summary>
    /// Vanilla's <c>EraseMemoryIf</c> for the attack target: drops it once <paramref name="condition"/> holds.
    /// </summary>
    public static OneShotBehavior ForgetTargetIf(Func<Mob, bool> condition) => new(
        "erase_memory_if",
        [(VanillaMemories.AttackTarget, MemoryState.Present)],
        context =>
        {
            if (!condition(context.Mob))
                return false;

            context.Mob.Brain!.ChangeTarget(null, TargetReason.Forgotten);
            return true;
        });

    /// <summary>
    /// Vanilla's <c>SetWalkTargetFromAttackTargetIfTargetOutOfReach</c>: with the target seen and within melee reach,
    /// stops walking; otherwise looks at the target's eyes and walks to it at <paramref name="speed"/>.
    /// </summary>
    /// <remarks>
    /// A mob with a crossbow it can use needn't come so near: within a block less than the crossbow's range is enough.
    /// </remarks>
    public static OneShotBehavior WalkToAttackTargetOutOfReach(float speed) =>
        WalkToAttackTargetOutOfReach(_ => speed);

    /// <summary>
    /// <see cref="WalkToAttackTargetOutOfReach(float)"/> at a speed the mob's state decides, as an amphibian's.
    /// </summary>
    public static OneShotBehavior WalkToAttackTargetOutOfReach(Func<Mob, float> speedOf) => new(
        "set_walk_target_from_attack_target_if_target_out_of_reach",
        [
            (VanillaMemories.WalkTarget, MemoryState.Registered),
            (VanillaMemories.LookTarget, MemoryState.Registered),
            (VanillaMemories.AttackTarget, MemoryState.Present),
            (VanillaMemories.VisibleMobs, MemoryState.Registered),
        ],
        context =>
        {
            var memories = context.Memories;
            memories.TryGet(VanillaMemories.AttackTarget, out var target);
            var seen = memories.TryGet(VanillaMemories.VisibleMobs, out var visible) && visible.Contains(target!);
            if (seen && IsWithinAttackRange(context.Mob, target!, 1))
            {
                memories.Erase(VanillaMemories.WalkTarget);
                return true;
            }

            memories.Set(VanillaMemories.LookTarget, new PositionTarget.Entity(target!, true));
            var walk = new WalkTarget(new PositionTarget.Entity(target!, false), speedOf(context.Mob), 0);
            memories.Set(VanillaMemories.WalkTarget, walk);
            return true;
        });

    /// <summary>
    /// Vanilla's <c>MeleeAttack</c>: off cooldown, with the target seen and within melee reach, looks at its eyes,
    /// swings the main hand and hits it (the mob's <see cref="Mob.PerformBrainMeleeAttackAsync"/>, vanilla's
    /// <c>doHurtTarget</c>), then cools down for <paramref name="cooldown"/> ticks.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The cooldown starts once the hit is done, as in vanilla, so what the hit runs sees none. It starts even when
    /// the hit throws, a plugin's damage override for one: the exception still ends the brain's tick, but the mob
    /// doesn't repeat the failing hit every tick.
    /// </para>
    /// <para>
    /// The behaviour owns the arm swing, as vanilla's does: a species whose attack runs from it must override
    /// <see cref="Mob.PerformBrainMeleeAttackAsync"/> without swinging, or the <see cref="Mob.PerformMeleeAttackAsync"/>
    /// it calls by default, since the base attack swings for the goals that call it, and the mob would swing twice.
    /// </para>
    /// <para>A mob holding a non-melee weapon it can use, in either hand, doesn't hit with it.</para>
    /// </remarks>
    public static OneShotBehavior MeleeAttack(int cooldown) => new(
        "melee_attack",
        [
            (VanillaMemories.LookTarget, MemoryState.Registered),
            (VanillaMemories.AttackTarget, MemoryState.Present),
            (VanillaMemories.AttackCoolingDown, MemoryState.Absent),
            (VanillaMemories.VisibleMobs, MemoryState.Present),
        ],
        context =>
        {
            var mob = context.Mob;
            var memories = context.Memories;
            memories.TryGet(VanillaMemories.AttackTarget, out var target);
            memories.TryGet(VanillaMemories.VisibleMobs, out var visible);
            if (mob.IsHolding(mob.CanUseNonMeleeWeapon)
                || !mob.IsWithinMeleeRange(target!)
                || !visible!.Contains(target!))
            {
                return false;
            }

            memories.Set(VanillaMemories.LookTarget, new PositionTarget.Entity(target!, true));
            mob.SwingForAttack(InteractionHand.MainHand);
            mob.Brain!.Defer(async () =>
            {
                try
                {
                    await mob.PerformBrainMeleeAttackAsync(target!);
                }
                finally
                {
                    memories.Set(VanillaMemories.AttackCoolingDown, true, cooldown);
                }
            });
            return true;
        });

    /// <summary>
    /// Vanilla's <c>BackUpIfTooClose</c>: not walking, with the target seen and nearer than
    /// <paramref name="distance"/>, faces the way it looks and strafes back at <paramref name="speed"/>.
    /// </summary>
    public static OneShotBehavior BackUpIfTooClose(double distance, float speed) => new(
        "back_up_if_too_close",
        [
            (VanillaMemories.WalkTarget, MemoryState.Absent),
            (VanillaMemories.LookTarget, MemoryState.Registered),
            (VanillaMemories.AttackTarget, MemoryState.Present),
            (VanillaMemories.VisibleMobs, MemoryState.Present),
        ],
        context =>
        {
            var mob = context.Mob;
            var memories = context.Memories;
            memories.TryGet(VanillaMemories.AttackTarget, out var target);
            memories.TryGet(VanillaMemories.VisibleMobs, out var visible);
            if (!IsCloserThan(mob, target!, distance) || !visible!.Contains(target!))
                return false;

            memories.Set(VanillaMemories.LookTarget, new PositionTarget.Entity(target!, true));
            mob.MoveControl.Strafe(-speed, 0);
            mob.Yaw = LookControl.RotateIfNecessary(mob.Yaw, mob.LookControl.HeadYaw, 0);
            return true;
        });

    /// <summary>
    /// Vanilla's <c>BehaviorUtils.isWithinAttackRange</c>: nearer than the range of the crossbow in its main hand, less
    /// <paramref name="margin"/> blocks, if the mob can use one, and otherwise within melee reach.
    /// </summary>
    public static bool IsWithinAttackRange(Mob mob, ILiving target, int margin)
    {
        var weapon = mob.GetEquipment(EquipmentSlot.MainHand);
        return weapon.Is(ItemsRegistry.Crossbow) && mob.CanUseNonMeleeWeapon(weapon)
            ? IsCloserThan(mob, target, MobCrossbow.Range - margin)
            : mob.IsWithinMeleeRange(target);
    }

    private static bool IsCloserThan(Mob mob, ILiving target, double distance) =>
        (target.Position - mob.Position).MagnitudeSquared() < distance * distance;

    /// <summary>
    /// Vanilla's <c>BehaviorUtils.isOtherTargetMuchFurtherAwayThanCurrentAttackTarget</c>: whether
    /// <paramref name="other"/> is further than the current target by more than <paramref name="margin"/> blocks, in
    /// squared distance; false without a target.
    /// </summary>
    public static bool IsMuchFurtherThanTarget(Mob mob, IEntity other, double margin)
    {
        if (mob.Target is not ILiving current)
            return false;

        var toCurrent = (current.Position - mob.Position).MagnitudeSquared();
        var toOther = (other.Position - mob.Position).MagnitudeSquared();
        return toOther > toCurrent + margin * margin;
    }

    // Whether the mob has been unable to reach its walk target for over 200 ticks.
    private static bool IsTiredOfReaching(in BrainContext context) =>
        context.Memories.TryGet(VanillaMemories.CantReachWalkTargetSince, out var since)
        && context.GameTime - since > TiredOfReachingTicks;
}
