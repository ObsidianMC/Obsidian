using Obsidian.API.AI;
using Obsidian.Entities.AI.Brain;
using Obsidian.WorldData;
using Obsidian.WorldData.Portals;

namespace Obsidian.Entities;

/// <summary>
/// Vanilla's <c>ChargeAttack</c>: swims in a straight line at where its target was, hits the first living entity in
/// its way, then forgets the target and rests for <paramref name="cooldown"/> ticks, as it does after a miss.
/// </summary>
internal sealed class ChargeAttackBehavior(
    int cooldown,
    float speed,
    float knockback,
    double maxChargeDistance,
    double maxTargetDistance,
    string sound) : TimedBehavior(
    "charge_attack",
    [
        (VanillaMemories.ChargeCooldownTicks, MemoryState.Absent),
        (VanillaMemories.AttackTarget, MemoryState.Present),
    ],
    60,
    60)
{
    private const int QuarterTurn = 16384;

    private VectorD startPosition;
    private VectorD velocity;

    // The target of the charge's latest step, which its end forgets.
    private ILiving? chargeTarget;

    protected override void Start(in BrainContext context)
    {
        var mob = context.Mob;
        context.Memories.TryGet(VanillaMemories.AttackTarget, out var target);
        this.chargeTarget = target;
        this.startPosition = mob.Position;

        // Vanilla's Vec3.normalize gives zero below a length of 1.0E-5.
        var offset = target!.Position - mob.Position;
        var length = Math.Sqrt(offset.MagnitudeSquared());
        this.velocity = length < 1.0E-5f ? VectorD.Zero : offset / length * speed;

        if (this.CanContinue(context))
            mob.PlaySound(sound);
    }

    protected override bool CanContinue(in BrainContext context)
    {
        var mob = context.Mob;
        return context.Memories.TryGet(VanillaMemories.AttackTarget, out var target)
            && (mob is not Nautilus nautilus || nautilus.Owner == Guid.Empty)
            && (mob.Position - this.startPosition).MagnitudeSquared() < maxChargeDistance * maxChargeDistance
            && (target.Position - mob.Position).MagnitudeSquared() < maxTargetDistance * maxTargetDistance
            && mob.CanSee(target)
            && !context.Memories.Has(VanillaMemories.ChargeCooldownTicks);
    }

    protected override void Tick(in BrainContext context)
    {
        var mob = context.Mob;
        context.Memories.TryGet(VanillaMemories.AttackTarget, out var target);
        this.chargeTarget = target;
        mob.TurnTowards(target!, 360, 360);
        mob.Motion = this.velocity;

        var box = mob.BoundingBox;
        var hit = context.Level.EntitiesIn(box.Min, box.Max)
            .OfType<Living>()
            .FirstOrDefault(entity => CanHit(mob, entity));
        if (hit is null || mob.Passengers.Contains(hit))
            return;

        // As in vanilla, the hit ends the charge but not the behaviour, which stops, and so rests, again next tick. A
        // plugin's code in the hit may take either of them out of the level.
        var charge = context;
        mob.Brain!.Defer(async () =>
        {
            await mob.PerformBrainMeleeAttackAsync(hit);
            if (!mob.Alive || !IsIn(charge.Level, mob))
                return;

            if (IsIn(charge.Level, hit))
                this.PushAway(mob, hit);

            this.Rest(charge);
        });
    }

    protected override void Finish(in BrainContext context)
    {
        this.Rest(context);
        this.chargeTarget = null;
    }

    // Forgets only the target it charged at: one a plugin set since, as from the hit, stays.
    private void Rest(in BrainContext context)
    {
        context.Memories.Set(VanillaMemories.ChargeCooldownTicks, cooldown);
        if (context.Memories.TryGet(VanillaMemories.AttackTarget, out var target)
            && ReferenceEquals(target, this.chargeTarget))
        {
            context.Mob.Brain!.ChangeTarget(null, TargetReason.Forgotten);
        }
    }

    private static bool IsIn(AbstractLevel level, Living entity) =>
        ReferenceEquals(entity.Level, level) && ReferenceEquals(level.FindEntity(entity.Uuid), entity);

    // Vanilla's NautilusAi.ATTACK_TARGET_CONDITIONS.
    private static bool CanHit(Mob mob, Living entity)
    {
        if (ReferenceEquals(entity, mob) || !CombatBehaviors.CanAttack(mob, entity))
            return false;

        if (entity.Type == EntityType.ArmorStand && !mob.Level.LevelData.GetBooleanRule("mob_griefing"))
            return false;

        return IsInsideBorder(entity.BoundingBox) && !VanillaSensor.IsTeammate(mob, entity) && mob.CanSee(entity);
    }

    private static bool IsInsideBorder(BoundingBox box) =>
        box.Min.X >= -LevelPortals.WorldBorderLimit && box.Max.X <= LevelPortals.WorldBorderLimit
        && box.Min.Z >= -LevelPortals.WorldBorderLimit && box.Max.Z <= LevelPortals.WorldBorderLimit;

    // Vanilla pushes the target the way the mob faces, whether or not the hit landed, and slows the mob.
    private void PushAway(Mob mob, Living target)
    {
        var levels = EffectLevel(mob, PotionEffect.Speed) - EffectLevel(mob, PotionEffect.Slowness);
        var pace = speed * mob.GetAttributeValue("minecraft:generic.movement_speed");
        var strength = (Math.Clamp(pace, 0.2f, 2.0f) + 0.25f * levels) * knockback;
        if (strength <= 0)
            return;

        var yaw = mob.Yaw * (float)(Math.PI / 180);
        var facing = new VectorD(-TableSine(yaw, 0), 0, TableSine(yaw, QuarterTurn));
        CombatEffects.Knockback(target, facing, strength);
        mob.Motion = new VectorD(mob.Motion.X * 0.6, mob.Motion.Y, mob.Motion.Z * 0.6);
    }

    // Vanilla's Mth.sin and Mth.cos read a table of 65536 steps a turn, so the angle is cut down to a step. Clients see
    // the motion this decides.
    private static float TableSine(float radians, int offset)
    {
        const double stepsPerRadian = 65536 / (Math.PI * 2);
        var step = (long)(radians * stepsPerRadian + offset) & 65535;
        return (float)Math.Sin(step / stepsPerRadian);
    }

    private static int EffectLevel(Mob mob, PotionEffect effect) =>
        mob.ActivePotionEffects.TryGetValue((int)effect - 1, out var active) ? active.EffectData.Amplifier + 1 : 0;
}
