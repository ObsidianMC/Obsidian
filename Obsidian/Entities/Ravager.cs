using Obsidian.API.AI;
using Obsidian.Entities.AI;
using Obsidian.Nbt;
using Obsidian.Nbt.Interfaces;

namespace Obsidian.Entities;

[MinecraftEntity("minecraft:ravager")]
public sealed partial class Ravager : PathfinderMob
{
    // Vanilla's Ravager.getMaxHeadYRot.
    internal override int MaxHeadYawOffset => 45;

    internal override float GetWalkTargetValue(Vector position) =>
        -WalkLightValue(position);

    private int attackTicks;
    private int stunTicks;
    private int roarTicks;
    public Ravager() => Type = EntityType.Ravager;
    protected override bool UsesAi => true;
    internal override bool Hostile => true;
    protected override string? SoundName => "ravager";
    protected override SoundCategory MobSoundCategory => SoundCategory.Hostile;
    protected override int GetExperienceReward() => 20;
    private protected override bool Immobile => attackTicks > 0 || stunTicks > 0 || roarTicks > 0;

    protected override void ConfigureAi(IAiBuilder ai)
    {
        ai.Goals.Add(0, "minecraft:float", new FloatGoal(this));
        ai.Goals.Add(4, "minecraft:ravager_melee", new RavagerMeleeGoal(this));
        ai.Goals.Add(5, "minecraft:water_avoiding_random_stroll", new WaterAvoidingRandomStrollGoal(this, 0.4));
        ai.Goals.Add(6, "minecraft:look_at_player", new LookAtPlayerGoal(this, 6));
        ai.Goals.Add(10, "minecraft:random_look_around", new RandomLookAroundGoal(this));
        // Vanilla's Ravager.registerGoals: HurtByTargetGoal(Raider.class) with setAlertOthers().
        ai.TargetGoals.Add(
            1,
            "minecraft:hurt_by_target",
            new HurtByTargetGoal(this) { AlertsOthers = true, IgnoresDamageFrom = HurtByTargetGoal.Raiders });
        ai.TargetGoals.Add(
            2,
            "minecraft:nearest_attackable_target",
            new NearestAttackableTargetGoal(this, target => target is IPlayer));
        ai.TargetGoals.Add(
            3,
            "minecraft:nearest_attackable_target_villager",
            new NearestAttackableTargetGoal(
                this,
                target => target.Type is EntityType.Villager or EntityType.IronGolem or EntityType.WanderingTrader));
    }

    internal bool CanAttack => stunTicks == 0 && roarTicks == 0;

    private protected override async ValueTask AfterTravelAsync()
    {
        if (!Alive) return;

        // Vanilla sets the base for the next movement step before advancing the attack, stun and roar timers.
        UpdateMovementSpeed();

        if (roarTicks > 0 && --roarTicks == 10)
        {
            foreach (var target in GetEntitiesNear(4 + Dimension.Width).OfType<Living>().Where(target =>
                target.Health > 0 && target.Type != EntityType.Ravager && target is not IPlayer { GameMode: GameMode.Creative or GameMode.Spectator }))
            {
                if (target.Type is not (EntityType.Pillager or EntityType.Vindicator or EntityType.Evoker or EntityType.Illusioner))
                    await target.DamageAsync(this, 6);
                if (target is not IPlayer)
                    PushWithRoar(target);
            }
        }
        if (attackTicks > 0)
        {
            attackTicks--;
        }

        if (stunTicks > 0 && --stunTicks == 0)
        {
            roarTicks = 20;
            SendEntityEvent(69);
            PlayMobSound("roar");
        }
    }

    private void UpdateMovementSpeed()
    {
        var attribute = MovementSpeedAttributeKey;
        if (!Attributes.TryGetValue(attribute, out var current))
            return;

        var target = AttackTarget is null ? 0.3 : 0.35;
        var speed = Immobile ? 0 : current + 0.1 * (target - current);
        if (speed != current && Attributes.TryUpdate(attribute, speed, current))
        {
            OnAttributeChanged(attribute);
        }
    }

    protected override ValueTask TickMobAsync()
    {
        if (!AiEnabled || AiTick % 5 != 0 || Motion.MagnitudeSquared() < 0.0001)
            return default;
        // Vanilla only breaks leaves when mobGriefing is on.
        if (!Level.LevelData.GetBooleanRule("mob_griefing"))
            return default;
        var bounds = Dimension.CreateBBFromPosition(Position + new VectorD(Motion.X, 0, Motion.Z));
        if (Terrain.IsFree(bounds))
            return default;
        for (var x = (int)Math.Floor(bounds.Min.X); x <= (int)Math.Floor(bounds.Max.X); x++)
        {
            for (var y = (int)Math.Floor(bounds.Min.Y); y <= (int)Math.Floor(bounds.Max.Y); y++)
            {
                for (var z = (int)Math.Floor(bounds.Min.Z); z <= (int)Math.Floor(bounds.Max.Z); z++)
                {
                    var point = new Vector(x, y, z);
                    if (Terrain.GetBlock(point) is { } block && TagsRegistry.Block.Leaves.Entries.Contains(block.RegistryId))
                        Level.DestroyBlock(point, dropItems: true, this);
                }
            }
        }

        return default;
    }

    protected internal override async ValueTask PerformMeleeAttackAsync(IEntity target)
    {
        if (!CanAttack)
            return;
        attackTicks = 10;
        SendEntityEvent(4);
        PlayMobSound("attack");
        var health = target.Health;
        await base.PerformMeleeAttackAsync(target);
        if (target.Health < health && target is Living living)
        {
            var strength = (float)GetAttributeValueDouble("minecraft:attack_knockback") / 2f;
            if (strength <= 0)
                return;

            var angle = Yaw * Math.PI / 180;
            var forward = new VectorD(-Math.Sin(angle), 0, Math.Cos(angle));
            CombatEffects.Knockback(living, forward, strength);
            Motion = new VectorD(Motion.X * 0.6, Motion.Y, Motion.Z * 0.6);
        }
    }

    private void PushWithRoar(Living target)
    {
        var delta = target.Position - Position;
        // The roar's horizontal impulse falls off with distance and caps its denominator near the center.
        var distanceSquared = Math.Max(delta.X * delta.X + delta.Z * delta.Z, 0.001);
        target.Motion += new VectorD(delta.X / distanceSquared * 4, 0.2, delta.Z / distanceSquared * 4);
    }

    protected override ValueTask OnDeathAsync(IEntity source)
    {
        DropItem(ItemsRegistry.Saddle);
        return default;
    }

    public override void Write(INetStreamWriter writer)
    {
        base.Write(writer);
        writer.WriteEntityMetadataType(16, EntityMetadataType.Boolean);
        writer.WriteBoolean(false);
    }

    protected override void WriteAdditionalSave(INbtWriter writer)
    {
        writer.WriteInt("AttackTick", attackTicks);
        writer.WriteInt("StunTick", stunTicks);
        writer.WriteInt("RoarTick", roarTicks);
    }

    protected override void ReadAdditionalSave(NbtCompound tag)
    {
        attackTicks = Math.Clamp(tag.TryGetNumber<int>("AttackTick", out var attack) ? attack : 0, 0, 10);
        stunTicks = Math.Clamp(tag.TryGetNumber<int>("StunTick", out var stun) ? stun : 0, 0, 40);
        roarTicks = Math.Clamp(tag.TryGetNumber<int>("RoarTick", out var roar) ? roar : 0, 0, 20);
    }
}

internal sealed class RavagerMeleeGoal(Ravager ravager) : MeleeAttackGoal(ravager)
{
    public override bool CanStart() => ravager.CanAttack && base.CanStart();
    public override bool CanContinue() => ravager.CanAttack && base.CanContinue();
}
