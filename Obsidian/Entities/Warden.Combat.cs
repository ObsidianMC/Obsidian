using Obsidian.API.AI;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.Entities.AI;
using Obsidian.Entities.AI.Brain;
using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.WorldData;

namespace Obsidian.Entities;

// How the warden takes a hit, whom it attacks and how it hits.
public sealed partial class Warden
{
    private const int HurtAngerIncrease = WardenAnger.AngryThreshold + 20;

    // An attacker nearer than this is attacked at once even if it hit from afar, in blocks.
    private const double CloseAttackerRange = 5;

    // How long the warden waits for its next sonic boom, in ticks: once it has a new target, and once it hit it or its
    // last boom is over.
    private const long NewTargetSonicCooldownTicks = 200;
    private const long SonicCooldownTicks = 40;

    // Loud enough to be heard past the usual 16 blocks.
    private const float AttackVolume = 10;
    internal const float SonicVolume = 3;

    private const float SonicDamage = 10;

    // Where on the warden a sonic boom comes from, in blocks above its feet (vanilla's WARDEN_CHEST attachment). It's a
    // float widened to a double, which vanilla scales as a double.
    private const double ChestHeight = 1.6f;

    // How far a sonic boom is seen past its target, in blocks.
    private const int SonicOvershoot = 6;

    // How hard a sonic boom throws what it hurts, along the ground and up or down.
    private const double SonicHorizontalPush = 2.5;
    private const double SonicVerticalPush = 0.5;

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

    /// <summary>
    /// Fires a sonic boom from the warden's chest at <paramref name="target"/>'s eyes: it's seen and heard, and then
    /// hurts the target and throws it along the beam. A hit that is refused throws nobody.
    /// </summary>
    internal async ValueTask FireSonicBoomAsync(ILiving target)
    {
        var level = Level;
        var origin = Position + new VectorD(0, ChestHeight * AttributeScale, 0);
        var beam = LookControl.EyePosition(target) - origin;
        var length = beam.Magnitude;

        // Vanilla's Vec3.normalize: too short a beam has no direction.
        var direction = length < 1.0e-5f ? VectorD.Zero : beam / length;
        ShowSonicBeam(origin, direction, (int)Math.Floor(length) + SonicOvershoot);
        PlaySound("minecraft:entity.warden.sonic_boom", SonicVolume);

        if (target is not Living living)
            return;

        var result = new HitResult();
        await living.DamageCombatAsync(this, GetSonicDamage(living), CombatDamageKind.SonicBoom, result: result);

        // A plugin may have moved the target to another level while it was being hurt.
        if (result.Accepted && ReferenceEquals(living.Level, level))
            PushAlongBeam(living, direction);
    }

    /// <summary>Has the warden wait before its next sonic boom, now that the last is over.</summary>
    internal void RecoverFromSonicBoom() => SetSonicCooldown(SonicCooldownTicks);

    private void ShowSonicBeam(VectorD origin, VectorD direction, int blocks)
    {
        if (Level is not AbstractLevel level)
            return;

        for (var step = 1; step <= blocks; step++)
        {
            level.SpawnParticles(new SonicParticle(), origin + direction * step);
        }
    }

    // Vanilla scales a sonic boom by the difficulty in Player.hurtServer, so for players alone.
    private float GetSonicDamage(Living target)
    {
        if (target is not IPlayer)
            return SonicDamage;

        return Level.LevelData.Difficulty switch
        {
            Difficulty.Peaceful => 0,
            Difficulty.Easy => Math.Min(SonicDamage / 2 + 1, SonicDamage),
            Difficulty.Hard => SonicDamage * 1.5f,
            _ => SonicDamage,
        };
    }

    // It adds to the motion the hit itself left. A player's client moves the player, so it has to be told.
    private static void PushAlongBeam(Living target, VectorD direction)
    {
        var factor = 1 - target.GetAttributeValueDouble("minecraft:knockback_resistance");
        var horizontal = SonicHorizontalPush * factor;
        var vertical = SonicVerticalPush * factor;
        target.Motion += new VectorD(direction.X * horizontal, direction.Y * vertical, direction.Z * horizontal);

        var motion = target.Motion;
        target.PacketBroadcaster.QueuePacketToLevelInRange(target.Level, target.Position, new SetEntityMotionPacket
        {
            EntityId = target.EntityId,
            Velocity = new Velocity(motion.X, motion.Y, motion.Z),
        });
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

    private sealed class SonicParticle : ParticleData
    {
        public override ParticleType ParticleType => ParticleType.SonicBoom;
    }
}
