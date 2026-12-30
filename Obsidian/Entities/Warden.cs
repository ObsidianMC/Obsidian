using Obsidian.API.AI;
using Obsidian.Entities.AI;
using Obsidian.Entities.AI.Brain;
using Obsidian.Net.Packets.Play.Clientbound;

namespace Obsidian.Entities;

[MinecraftEntity("minecraft:warden")]
public sealed partial class Warden : PathfinderMob
{
    // Vanilla's Warden.getAmbientSound: none while roaring, digging or emerging; otherwise its anger level's sound,
    // agitated from 40 anger and angry from 80.
    protected internal override string? AmbientSound => Pose is Pose.Roaring or Pose.Digging or Pose.Emerging
        ? null
        : ActiveAnger switch
        {
            >= WardenAnger.AngryThreshold => "minecraft:entity.warden.angry",
            >= WardenAnger.AgitatedThreshold => "minecraft:entity.warden.agitated",
            _ => "minecraft:entity.warden.ambient"
        };

    internal override float GetWalkTargetValue(Vector position) =>
        0;

    // Darkness spreads from the warden this often, in ticks, to the players this near, in blocks, and lasts this long.
    private const int DarknessInterval = 120;
    private const double DarknessRange = 20;
    private const int DarknessTicks = 260;

    // A player whose darkness lasts at least this long isn't given it anew.
    private const int LastingDarknessTicks = 200;

    // How long a sonic boom takes, its charge included, in ticks.
    private const int SonicBoomTicks = 60;

    private int sonicTicks;
    private int clientAnger;

    public Warden()
    {
        Type = EntityType.Warden;
        IsFireImmune = true;
        Anger = new WardenAnger(CanTarget);
        Vibrations = new WardenVibrations(this);

        // Vanilla's Warden constructor lets its paths through these, at a cost for what would hurt or slow others.
        SetPathfindingMalus(PathType.UNPASSABLE_RAIL, 0);
        SetPathfindingMalus(PathType.DAMAGING, 8);
        SetPathfindingMalus(PathType.POWDER_SNOW, 8);
        SetPathfindingMalus(PathType.LAVA, 8);
        SetPathfindingMalus(PathType.FIRE, 0);
        SetPathfindingMalus(PathType.FIRE_IN_NEIGHBOR, 0);
    }

    protected override bool UsesAi => true;
    internal override bool Hostile => true;
    protected override bool CanDespawn => false;
    protected override string? SoundName => "warden";
    protected override SoundCategory MobSoundCategory => SoundCategory.Hostile;
    protected override int GetExperienceReward() => 5;
    internal override float MovementSpeed => sonicTicks > 0 ? 0 : base.MovementSpeed;

    protected override void ConfigureAi(IAiBuilder ai)
    {
        // Vanilla's Warden constructor sets canFloat directly, and its navigation has no speed until its first path.
        NavigationBackend.CanFloat = true;
        NavigationBackend.Speed = 0;
        FightLookRange = FollowRange;
        Brain = WardenAi.CreateBrain(this);
    }

    // Vanilla's Warden.customServerAiStep: after the brain ran, and before the warden chooses its activity, darkness
    // spreads around it and its anger fades.
    private protected override void UpdateBrainActivity(MobBrain brain)
    {
        if ((AiTick + EntityId) % DarknessInterval == 0)
            SpreadDarkness();

        DecayAnger();
        WardenAi.UpdateActivity(brain);
    }

    protected override bool CanTakeDamage(IEntity? source) => Pose is not (Pose.Digging or Pose.Emerging);

    // The sonic boom the brain has no behaviour for yet. It charges at a target the brain's fight kept.
    protected override async ValueTask TickMobAsync()
    {
        if (!AiEnabled || AttackTarget is not IEntity target || !CanTarget(target))
        {
            sonicTicks = 0;
            return;
        }

        if (sonicTicks > 0)
        {
            LookControl.LookAt(GetAimPoint(target), 30, 30);
            await TickSonicBoomAsync(target);
            return;
        }

        if (!MemoryStore.Has(VanillaMemories.SonicBoomCooldown) && InSonicRange(target))
            ChargeSonicBoom();
    }

    // It hits nobody while it charges.
    private void ChargeSonicBoom()
    {
        sonicTicks = SonicBoomTicks;
        MemoryStore.Set(VanillaMemories.AttackCoolingDown, true, SonicBoomTicks);
        SendEntityEvent(62);
        PlayMobSound("sonic_charge");
    }

    /// <summary>
    /// Vanilla's <c>Warden.applyDarknessAround</c>: darkens the sight of the survival and adventure players near, but
    /// for teammates and those it stays dark for anyway.
    /// </summary>
    private void SpreadDarkness()
    {
        const int darkness = (int)PotionEffect.Darkness - 1;
        foreach (var player in Level.GetPlayersInRange(Position, (float)DarknessRange))
        {
            var isNear = (player.Position - Position).MagnitudeSquared() < DarknessRange * DarknessRange;
            var isPlaying = player.GameMode is GameMode.Survival or GameMode.Adventure;
            if (!isNear || !isPlaying || VanillaSensor.IsTeammate(this, player))
                continue;

            // A duration of -1 never ends.
            var staysDark = player.ActivePotionEffects.TryGetValue(darkness, out var active)
                && active.CurrentDuration is -1 or >= LastingDarknessTicks;
            if (!staysDark)
                player.AddPotionEffect(darkness, DarknessTicks);
        }
    }

    private static VectorD GetAimPoint(IEntity target) =>
        target.Position + new VectorD(0, target.Dimension.Height * 0.85f, 0);

    private async ValueTask TickSonicBoomAsync(IEntity target)
    {
        sonicTicks--;
        if (sonicTicks == 0)
            SetSonicCooldown(SonicCooldownTicks);

        if (sonicTicks == 26)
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
