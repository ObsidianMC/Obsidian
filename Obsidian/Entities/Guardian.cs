using Obsidian.API.AI;
using Obsidian.Entities.AI;
using Obsidian.Net.Packets.Play.Clientbound;

namespace Obsidian.Entities;

[MinecraftEntity("minecraft:guardian")]
public partial class Guardian : PathfinderMob
{
    // Vanilla's Guardian.getMaxHeadXRot, the elder guardian's too.
    internal override int MaxHeadPitch => 180;

    internal override float GetWalkTargetValue(Vector position) =>
        AI.RandomPosition.IsWater(this, position)
            ? 10 + WalkLightValue(position) : -WalkLightValue(position);

    public Guardian()
    {
        Type = EntityType.Guardian;
        SetPathfindingMalus(PathType.WATER, 0);
    }
    protected override bool UsesAi => true;
    internal override bool Hostile => true;
    internal override bool SwimmingNavigation => true;
    protected override string? SoundName => this is ElderGuardian ? "elder_guardian" : "guardian";
    protected override SoundCategory MobSoundCategory => SoundCategory.Hostile;
    protected override int GetExperienceReward() => 10;
    internal virtual int AttackDuration => 80;
    internal int BeamTarget { get; set; }
    private bool moving;

    // Vanilla's Guardian.randomStrollGoal, which a hurt attempt or the end of an attack triggers.
    internal RandomStrollGoal? StrollGoal { get; private set; }
    protected override VectorD Travel() => VolumeMovement.Travel(this, InWater);

    protected override ValueTask TickAirSupplyAsync()
    {
        Air = 300;
        return default;
    }

    protected override void ConfigureAi(IAiBuilder ai)
    {
        ai.Goals.Add(4, "minecraft:guardian_attack", new GuardianAttackGoal(this));
        StrollGoal = new RandomStrollGoal(this, 1, 80) { StrollControls = GoalControls.Move | GoalControls.Look };
        ai.Goals.Add(7, "minecraft:random_stroll", StrollGoal);
        ai.Goals.Add(8, "minecraft:look_at_player", new LookAtPlayerGoal(this, 8));
        ai.Goals.Add(9, "minecraft:random_look_around", new RandomLookAroundGoal(this));
        ai.TargetGoals.Add(
            1,
            "minecraft:nearest_attackable_target",
            new NearestAttackableTargetGoal(
                this,
                target => (target.Type is EntityType.Player or EntityType.Squid or EntityType.GlowSquid or EntityType.Axolotl) &&
                    (target.Position - Position).MagnitudeSquared() > 9));
    }

    protected override ValueTask TickMobAsync()
    {
        var swimming = InWater && BeamTarget == 0 && Navigator is Navigator { IsNavigating: true };
        if (moving != swimming)
        {
            moving = swimming;
            SynchronizeMetadata();
        }
        if (!MobBitMask.HasFlag(MobBitmask.NoAi) && !InWater && MovementFlags.HasFlag(MovementFlags.OnGround))
        {
            Motion += new VectorD((Random.NextSingle() - 0.5f) * 0.8f, 0.5f, (Random.NextSingle() - 0.5f) * 0.8f);
            Yaw = Random.NextSingle() * 360;
            PlayMobSound("flop");
        }
        return default;
    }

    // Vanilla's Guardian.hurtServer triggers the stroll before the hit is tested, so a refused hit triggers it too.
    private protected override void OnHurtAttempted() => StrollGoal?.Trigger();

    // Vanilla's Guardian.hurtServer deals its thorns before the hit is tested, so one that an immunity or the hurt
    // cooldown refuses is answered too, and the attacker is hurt before the guardian.
    private protected override async ValueTask OnHurtAttemptedAsync(IEntity source)
    {
        if (!moving && !ReferenceEquals(source, this) && (IncomingDirectSource ?? source) is Living attacker && IsValidTarget(attacker) &&
            IncomingDamageKind is not (CombatDamageKind.Magic or CombatDamageKind.Explosion or CombatDamageKind.Thorns))
        {
            await attacker.DamageCombatAsync(this, 2, CombatDamageKind.Thorns);
        }
    }

    protected override ValueTask OnDeathAsync(IEntity source)
    {
        DropItem(ItemsRegistry.PrismarineShard, Random.Next(3));
        var bonus = Random.Next(5);
        if (bonus < 2)
            DropItem(Burning ? ItemsRegistry.CookedCod : ItemsRegistry.Cod);
        else if (bonus < 4)
            DropItem(ItemsRegistry.PrismarineCrystals);
        if (source is IPlayer && Random.NextSingle() < 0.025f)
        {
            var fish = Random.Next(100);
            DropItem(fish < 60 ? Burning ? ItemsRegistry.CookedCod : ItemsRegistry.Cod
                : fish < 85 ? Burning ? ItemsRegistry.CookedSalmon : ItemsRegistry.Salmon
                : fish < 87 ? ItemsRegistry.TropicalFish
                : ItemsRegistry.Pufferfish);
        }
        return default;
    }

    public override void Write(INetStreamWriter writer)
    {
        base.Write(writer);
        writer.WriteEntityMetadataType(16, EntityMetadataType.Boolean);
        writer.WriteBoolean(moving);
        writer.WriteEntityMetadataType(17, EntityMetadataType.VarInt);
        writer.WriteVarInt(BeamTarget);
    }
}

internal sealed class GuardianAttackGoal(Guardian guardian) : Goal
{
    private int chargeTicks;
    public override GoalControls Controls => GoalControls.Move | GoalControls.Look;
    public override bool TickEveryTick => true;
    public override bool CanStart() => guardian.AttackTarget is { } target && guardian.IsValidTarget(target);

    public override bool CanContinue() => CanStart() && (guardian is ElderGuardian ||
        (guardian.AttackTarget!.Position - guardian.Position).MagnitudeSquared() > 9);

    public override ValueTask StartAsync()
    {
        chargeTicks = -10;
        ((Navigator)guardian.Navigator!).Stop();
        guardian.MoveControl.Stop();
        return default;
    }

    public override async ValueTask TickAsync()
    {
        if (guardian.AttackTarget is not IEntity target)
            return;

        guardian.LookControl.LookAt(target);
        guardian.MoveControl.Stop();
        if (!guardian.CanSee(target))
        {
            await guardian.ForgetTargetAsync();
            return;
        }
        if (++chargeTicks == 0)
        {
            guardian.BeamTarget = target.EntityId;
            guardian.SynchronizeMetadata();
            guardian.SendEntityEvent(21);
        }
        if (chargeTicks < guardian.AttackDuration)
            return;
        if (target is Living living)
        {
            var magicDamage = 1 + (guardian.Level.LevelData.Difficulty == Difficulty.Hard ? 2 : 0) + (guardian is ElderGuardian ? 2 : 0);
            await living.DamageCombatAsync(guardian, magicDamage, CombatDamageKind.Magic);
        }
        var damage = guardian.AttackDamage;
        if (target is IPlayer)
        {
            damage = guardian.Level.LevelData.Difficulty switch
            {
                Difficulty.Peaceful => 0,
                Difficulty.Easy => MathF.Min(damage / 2 + 1, damage),
                Difficulty.Hard => damage * 1.5f,
                _ => damage
            };
        }

        await target.DamageAsync(guardian, damage);
        guardian.AttackTarget = null;
    }

    // Vanilla's GuardianAttackGoal.stop clears the target: through the event, once the goals have ticked. It also
    // triggers the guardian's stroll.
    public override void Stop()
    {
        guardian.BeamTarget = 0;
        guardian.ClearTarget();
        guardian.SynchronizeMetadata();
        guardian.StrollGoal?.Trigger();
    }
}

[MinecraftEntity("minecraft:elder_guardian")]
public sealed partial class ElderGuardian : Guardian
{
    public ElderGuardian() => Type = EntityType.ElderGuardian;
    protected override bool CanDespawn => false;
    internal override int AttackDuration => 60;
    protected override void FinalizeSpawn() => PersistenceRequired = true;

    protected override async ValueTask TickMobAsync()
    {
        await base.TickMobAsync();

        // Vanilla's ElderGuardian.customServerAiStep keeps it within 16 blocks of where it first finds itself homeless.
        if (!MobBitMask.HasFlag(MobBitmask.NoAi) && !HasHome)
            SetHomeTo((Vector)Position.Floor(), 16);

        if (MobBitMask.HasFlag(MobBitmask.NoAi) || (AiTick + EntityId) % 1200 != 0)
            return;
        foreach (var player in Level.GetPlayersInRange(Position, 50).Where(player =>
            player.GameMode is GameMode.Survival or GameMode.Adventure))
        {
            if (player.ActivePotionEffects.TryGetValue((int)PotionEffect.MiningFatigue - 1, out var effect) &&
                effect.EffectData.Amplifier >= 2 && effect.CurrentDuration >= 1200)
            {
                continue;
            }

            player.AddPotionEffect((int)PotionEffect.MiningFatigue - 1, 6000, 2, EntityEffectFlags.ShowParticles | EntityEffectFlags.ShowIcon);
            await player.QueuePacketAsync(new GameEventPacket(ChangeGameStateReason.PlayElderGuardianMobAppearance, Silent ? 0 : 1));
        }
    }

    protected override async ValueTask OnDeathAsync(IEntity source)
    {
        await base.OnDeathAsync(source);
        if (source is IPlayer)
            DropItem(ItemsRegistry.WetSponge);
        if (Random.Next(5) == 0)
            DropItem(ItemsRegistry.TideArmorTrimSmithingTemplate);
    }
}
