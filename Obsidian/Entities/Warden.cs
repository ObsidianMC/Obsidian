using Obsidian.API.AI;
using Obsidian.Entities.AI;
using Obsidian.Net.Packets.Play.Clientbound;

namespace Obsidian.Entities;

[MinecraftEntity("minecraft:warden")]
public sealed partial class Warden : PathfinderMob
{
    // Vanilla's Warden.getAmbientSound: none while roaring, digging or emerging; otherwise its anger level's sound,
    // agitated from 40 anger and angry from 80.
    protected internal override string? AmbientSound => Pose is Pose.Roaring or Pose.Digging or Pose.Emerging
        ? null
        : clientAnger switch
        {
            >= WardenAnger.AngryThreshold => "minecraft:entity.warden.angry",
            >= WardenAnger.AgitatedThreshold => "minecraft:entity.warden.agitated",
            _ => "minecraft:entity.warden.ambient"
        };

    internal override float GetWalkTargetValue(Vector position) =>
        0;

    private int idleTicks;
    private int poseTicks;
    private int sniffCooldown = 100;
    private int meleeCooldown;
    private int sonicCooldown = 200;
    private int sonicTicks;
    private int clientAnger;
    private int touchCooldown;

    internal void BeginEmerging()
    {
        Pose = Pose.Emerging;
        poseTicks = 134;
    }

    public Warden()
    {
        Type = EntityType.Warden;
        IsFireImmune = true;
        Anger = new WardenAnger(CanTarget);
        Vibrations = new WardenVibrations(this);
    }

    protected override bool UsesAi => true;
    internal override bool Hostile => true;
    protected override bool CanDespawn => false;
    protected override bool TakesFallDamage => false;
    protected override string? SoundName => "warden";
    protected override SoundCategory MobSoundCategory => SoundCategory.Hostile;
    protected override int GetExperienceReward() => 5;
    internal override float MovementSpeed => poseTicks > 0 || sonicTicks > 0 ? 0 : base.MovementSpeed;

    protected override void ConfigureAi(IAiBuilder ai)
    {
        // Vanilla's Warden constructor sets canFloat directly.
        ((Navigator)Navigator!).CanFloat = true;
        WardenAi.RegisterMemories(this);
        ai.Goals.Add(8, "minecraft:warden_stroll", new WardenStrollGoal(this));
    }

    protected override bool CanTakeDamage(IEntity? source) => Pose is not (Pose.Digging or Pose.Emerging);

    protected override async ValueTask OnHurtAsync(IEntity source)
    {
        await IncreaseAngerAsync(source, 100, playSound: false);

        // Vanilla's hurtServer: a direct or close attacker becomes the target at once, skipping the roar.
        var direct = IncomingDirectSource == null || ReferenceEquals(IncomingDirectSource, source);
        var targets = AttackTarget == null && CanTarget(source) && (direct || IsInRange(source, 5));
        if (targets && await ChangeTargetAsync(source, TargetReason.HurtBy))
        {
            if (Pose is Pose.Sniffing or Pose.Roaring)
            {
                poseTicks = 0;
                SetPose(Pose.Standing);
            }
        }

        if (Pose is Pose.Digging or Pose.Sniffing)
        {
            poseTicks = 0;
            SetPose(Pose.Standing);
        }
    }

    private void SetPose(Pose pose)
    {
        if (Pose == pose)
            return;

        Pose = pose;
        SynchronizeMetadata();
    }

    protected override async ValueTask TickMobAsync()
    {
        if (MobBitMask.HasFlag(MobBitmask.NoAi))
            return;

        TickCooldowns();
        var nearby = GetEntitiesNear(32).Where(CanTarget).ToArray();
        var level = Level;
        await TouchNearbyAsync(nearby);
        if (IsStillIn(level))
            await ChooseTargetAsync();

        // A handler of the target event may have killed the warden or moved it; then it doesn't act here.
        if (!IsStillIn(level))
            return;

        if (AiTick % 120 == 0)
            SpreadDarkness();

        if (poseTicks > 0)
        {
            await TickPoseAsync(nearby);
            return;
        }

        if (AttackTarget is { } target)
        {
            await TickAttackAsync(target);
            return;
        }

        TickIdle();
    }

    private void TickCooldowns()
    {
        if (meleeCooldown > 0)
            meleeCooldown--;

        if (sonicCooldown > 0)
            sonicCooldown--;

        if (touchCooldown > 0)
            touchCooldown--;

        if (sniffCooldown > 0)
            sniffCooldown--;
    }

    /// <summary>An entity touching the warden angers it, at most once a second.</summary>
    private async ValueTask TouchNearbyAsync(IEntity[] nearby)
    {
        if (touchCooldown == 0 && nearby.FirstOrDefault(entity => IsInRange(entity, 1.5f)) is { } touching)
        {
            touchCooldown = 20;
            await IncreaseAngerAsync(touching);
        }
    }

    /// <summary>Drops a target it can no longer sense, and roars at the angriest entity when it has none.</summary>
    private async ValueTask ChooseTargetAsync()
    {
        if (AttackTarget != null && (!CanTarget(AttackTarget) || !IsInRange(AttackTarget, 32)))
            AttackTarget = null;

        var mostAngry = AngryAt is { } suspect && IsInRange(suspect, 32) ? suspect : null;

        // A handler cancelling the target spares the entity the roar; the warden may try again next tick.
        var roars = AttackTarget == null && mostAngry != null && poseTicks == 0;
        if (roars && await ChangeTargetAsync(mostAngry, TargetReason.Provoked))
        {
            poseTicks = 84;
            SetPose(Pose.Roaring);
            PlayMobSound("roar");
            sonicCooldown = 200;
        }
    }

    private void SpreadDarkness()
    {
        var players = Level.GetPlayersInRange(Position, 20)
            .Where(player => player.GameMode is GameMode.Survival or GameMode.Adventure);
        foreach (var player in players)
            player.AddPotionEffect((int)PotionEffect.Darkness - 1, 260);
    }

    /// <summary>Holds still through a roar, sniff, dig or emergence, then acts on how it ended.</summary>
    private async ValueTask TickPoseAsync(IEntity[] nearby)
    {
        (Navigator as Navigator)?.Stop();
        if (--poseTicks == 0)
        {
            if (Pose == Pose.Digging)
            {
                await RemoveAsync();
                return;
            }

            if (Pose == Pose.Sniffing)
                await FollowScentAsync(nearby);

            SetPose(Pose.Standing);
        }
    }

    /// <summary>
    /// A sniff angers the warden at, and sends it toward, the nearest entity within six blocks horizontally and
    /// twenty vertically.
    /// </summary>
    private async ValueTask FollowScentAsync(IEntity[] nearby)
    {
        var smelled = nearby
            .Where(entity => Math.Abs(entity.Position.Y - Position.Y) <= 20
                && Math.Pow(entity.Position.X - Position.X, 2) + Math.Pow(entity.Position.Z - Position.Z, 2) <= 36)
            .MinBy(entity => (entity.Position - Position).MagnitudeSquared());
        if (smelled != null)
        {
            await IncreaseAngerAsync(smelled);
            Navigator?.NavigateTo(smelled.Position);
        }
    }

    private async ValueTask TickAttackAsync(IEntity target)
    {
        idleTicks = 0;
        LookControl.LookAt(GetAimPoint(target), 30, 30);
        if (sonicTicks > 0)
        {
            await TickSonicBoomAsync(target);
            return;
        }

        if (IsWithinMeleeRange(target) && meleeCooldown == 0)
        {
            await MeleeAttackAsync(target);
        }
        else if (sonicCooldown == 0 && InSonicRange(target))
        {
            sonicTicks = 60;
            sonicCooldown = 100;
            SendEntityEvent(62);
            PlayMobSound("sonic_charge");
        }
        else
        {
            if (Navigator is Navigator navigation)
                navigation.Speed = 1.2;

            Navigator?.NavigateTo(target);
        }
    }

    private static VectorD GetAimPoint(IEntity target) =>
        target.Position + new VectorD(0, target.Dimension.Height * 0.85f, 0);

    private async ValueTask TickSonicBoomAsync(IEntity target)
    {
        (Navigator as Navigator)?.Stop();
        if (--sonicTicks == 26)
            await FireSonicBoomAsync(target);
    }

    private async ValueTask FireSonicBoomAsync(IEntity target)
    {
        PlayMobSound("sonic_boom");
        var beam = GetAimPoint(target) - EyePosition;
        var beamLength = beam.Magnitude;
        if (beamLength > 0)
            ShowSonicBeam(beam, beamLength);

        if (!InSonicRange(target))
            return;

        var damage = GetSonicBoomDamage(target);
        if (target is Living living)
        {
            var accepted = living.AcceptedDamageCount;
            await living.DamageCombatAsync(this, damage, CombatDamageKind.SonicBoom);
            if (living.AcceptedDamageCount != accepted && beamLength > 0)
                KnockBackSonicBoom(living, beam, beamLength);
        }
    }

    private void ShowSonicBeam(VectorD beam, double beamLength)
    {
        for (var step = 1; step < beamLength + 7; step++)
        {
            var particle = new LevelParticlesPacket
            {
                Position = EyePosition + beam / beamLength * step,
                ParticleCount = 1,
                Data = new SonicParticle(),
            };

            PacketBroadcaster.QueuePacketToLevelInRange(Level, Position, particle);
        }
    }

    private int GetSonicBoomDamage(IEntity target)
    {
        if (target is not IPlayer)
            return 10;

        return Level.LevelData.Difficulty switch
        {
            Difficulty.Easy => 6,
            Difficulty.Hard => 15,
            Difficulty.Peaceful => 0,
            _ => 10,
        };
    }

    private static void KnockBackSonicBoom(Living living, VectorD beam, double beamLength)
    {
        var factor = 1 - living.GetAttributeValueDouble("minecraft:knockback_resistance");
        var direction = beam / beamLength;
        var horizontal = 2.5 * factor;
        var vertical = 0.5 * factor;
        living.Motion += new VectorD(direction.X * horizontal, direction.Y * vertical, direction.Z * horizontal);
    }

    private async ValueTask MeleeAttackAsync(IEntity target)
    {
        meleeCooldown = 18;
        sonicCooldown = 40;
        SendEntityEvent(4);
        PlayMobSound("attack_impact");
        var health = target.Health;
        await base.PerformMeleeAttackAsync(target);
        if (target.Health < health && target is Entity hit)
            KnockBackMelee(target, hit);
    }

    private void KnockBackMelee(IEntity target, Entity hit)
    {
        var delta = target.Position - Position;
        var horizontal = Math.Sqrt(delta.X * delta.X + delta.Z * delta.Z);
        var knockbackResistance = hit.GetAttributeValueDouble("minecraft:generic.knockback_resistance");
        var strength = GetAttributeValue("minecraft:generic.attack_knockback")
            * (1 - Math.Clamp(knockbackResistance, 0, 1));
        if (horizontal > 0 && strength > 0)
            hit.Motion += new VectorD(delta.X / horizontal * strength, 0.1, delta.Z / horizontal * strength);
    }

    /// <summary>A warden left alone long enough digs back down; otherwise it sniffs around now and then.</summary>
    private void TickIdle()
    {
        sonicTicks = 0;
        if (++idleTicks >= 1200 && !PersistenceRequired && CustomName == null && !InWater && !InLava)
        {
            poseTicks = 100;
            SetPose(Pose.Digging);
            PlayMobSound("dig");
        }
        else if (sniffCooldown == 0)
        {
            sniffCooldown = 100 + Random.Next(100);
            poseTicks = 84;
            SetPose(Pose.Sniffing);
            PlayMobSound("sniff");
        }
    }

    private sealed class SonicParticle : ParticleData
    {
        public override ParticleType ParticleType => ParticleType.SonicBoom;
    }

    private bool InSonicRange(IEntity target)
    {
        var delta = target.Position - Position;
        return delta.X * delta.X + delta.Z * delta.Z <= 225 && Math.Abs(delta.Y) <= 20;
    }

    protected override ValueTask OnDeathAsync(IEntity source)
    {
        DropItem(ItemsRegistry.SculkCatalyst);
        return default;
    }

    public override void Write(INetStreamWriter writer)
    {
        base.Write(writer);
        writer.WriteEntityMetadataType(16, EntityMetadataType.VarInt);
        writer.WriteVarInt(clientAnger);
    }
}

internal sealed class WardenStrollGoal(Warden warden) : NavigationGoal(warden, 0.5)
{
    private VectorD destination;

    public override bool CanStart()
    {
        if (warden.Pose != Pose.Standing
            || warden.AttackTarget != null
            || warden.Random.Next(60) != 0
            || RandomPosition.Find(warden, 10) is not VectorD point)
        {
            return false;
        }

        destination = point;
        return true;
    }

    public override ValueTask StartAsync()
    {
        MoveTo(destination);
        return default;
    }

    public override bool CanContinue() =>
        warden.Pose == Pose.Standing && warden.AttackTarget == null && Navigation.IsNavigating;
}
