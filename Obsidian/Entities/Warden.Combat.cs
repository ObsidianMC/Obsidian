using Obsidian.API.AI;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.Entities.AI;
using Obsidian.Entities.AI.Brain;

namespace Obsidian.Entities;

// How the warden takes a hit, whom it attacks and how it hits.
public sealed partial class Warden
{
    private const int HurtAngerIncrease = WardenAnger.AngryThreshold + 20;

    // An attacker nearer than this is attacked at once even if it hit from afar, in blocks.
    private const double CloseAttackerRange = 5;

    // How long the warden waits for its next sonic boom, in ticks: once it has a new target, and once it hit it.
    private const long NewTargetSonicCooldownTicks = 200;
    private const long SonicCooldownTicks = 40;

    // Loud enough to be heard past the usual 16 blocks.
    private const float AttackVolume = 10;

    /// <summary>
    /// How far the warden sees a target it turns to look at, in blocks: its follow range as its brain was built, as in
    /// vanilla, so before the bonus it spawns with but with a loaded one's.
    /// </summary>
    internal float FightLookRange { get; private set; }

    internal override int ShieldDisableTicks => 100;

    /// <summary>
    /// Vanilla's <c>Warden.hurtServer</c>: every hit angers the warden at whoever is behind it, even one that did
    /// nothing. Without a target it attacks one who hit it directly or from close by at once, and skips the roar.
    /// </summary>
    private protected override async ValueTask OnHurtReturnedAsync(
        IEntity? attacker,
        IEntity? directSource,
        ILevel level)
    {
        if (!AiEnabled || Pose is Pose.Digging or Pose.Emerging || !IsStillIn(level))
            return;

        await IncreaseAngerAsync(attacker, HurtAngerIncrease, playSound: false);
        if (!IsStillIn(level) || AttackTarget is not null || attacker is not ILiving living)
            return;

        var isDirect = directSource is null || ReferenceEquals(directSource, attacker);
        var isClose = (living.Position - Position).MagnitudeSquared() < CloseAttackerRange * CloseAttackerRange;
        if (isDirect || isClose)
            await StartAttackingAsync(living, TargetReason.HurtBy, level);
    }

    /// <summary>
    /// Vanilla's <c>Warden.setAttackTarget</c>: turns on <paramref name="target"/> without asking whether it still
    /// may, which its fight does. It roars at nobody then, and waits before its first sonic boom. A handler of the
    /// target event can prevent all of it, and so does the warden leaving <paramref name="level"/>, the level it
    /// decided in (its current one if none is given).
    /// </summary>
    internal async ValueTask StartAttackingAsync(ILiving target, TargetReason reason, ILevel? level = null)
    {
        if (!await TakeUncheckedTargetAsync(target, reason, level ?? Level))
            return;

        MemoryStore.Erase(VanillaMemories.RoarTarget);
        MemoryStore.Erase(VanillaMemories.CantReachWalkTargetSince);
        SetSonicCooldown(NewTargetSonicCooldownTicks);
    }

    // Vanilla's Warden.doHurtTarget. The brain swings the arm.
    internal override async ValueTask PerformBrainMeleeAttackAsync(IEntity target)
    {
        SendEntityEvent(4);
        PlaySound("minecraft:entity.warden.attack_impact", AttackVolume, VoicePitch);
        SetSonicCooldown(SonicCooldownTicks);

        if (await HurtTargetAsync(target) && target is Living living)
            KnockBackFurther(living);
    }

    // Vanilla's causeExtraKnockback: a hit that landed throws its victim the way the warden faces, which slows it.
    private void KnockBackFurther(Living target)
    {
        var strength = GetAttributeValue("minecraft:generic.attack_knockback") / 2;
        if (strength <= 0)
            return;

        var radians = Yaw * (float)(Math.PI / 180);
        CombatEffects.Knockback(target, new VectorD(-Mth.Sin(radians), 0, Mth.Cos(radians)), strength);
        Motion = new VectorD(Motion.X * 0.6, Motion.Y, Motion.Z * 0.6);
    }

    private void SetSonicCooldown(long ticks) =>
        MemoryStore.Set(VanillaMemories.SonicBoomCooldown, MemoryFlag.Value, ticks);
}
