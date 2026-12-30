using Obsidian.API.AI;
using Obsidian.Entities.AI;
using Obsidian.WorldData;

namespace Obsidian.Entities;

[MinecraftEntity("minecraft:iron_golem")]
public sealed partial class IronGolem : PathfinderMob
{
    // Vanilla's AbstractGolem.getAmbientSound: no ambient sound.
    protected internal override string? AmbientSound => null;

    public IronGolem()
    {
        Type = EntityType.IronGolem;
        PersistenceRequired = true;
    }

    public bool PlayerCreated { get; set; }

    // How cracked the golem was as the latest hit on it began.
    private int crackLevelBeforeHit;

    // Vanilla's IronGolem.getCrackiness: one level more below each of these shares of its health.
    private int CrackLevel => (Health / GetAttributeValue("minecraft:generic.max_health")) switch
    {
        < 0.25f => 3,
        < 0.5f => 2,
        < 0.75f => 1,
        _ => 0
    };

    private protected override bool KeepsExactFollowRange => true;

    // Vanilla's iron golem sets itself up only as every mob does: Mob.finalizeSpawn, from the level's random.
    internal override SpawnCompanions FinalizeBareSpawn(
        WorldData.AbstractLevel level, API.World.Generator.RandomSources.IRandomSource random)
    {
        FinalizeMobSpawnFromLevel(random);
        return default;
    }

    protected override bool UsesAi => true;
    protected override string? SoundName => "iron_golem";
    protected internal override float AttackDamage => base.AttackDamage / 2 + Random.Next((int)base.AttackDamage);

    private protected override void OnTickStarted()
    {
        // Vanilla's Entity.baseTick checks for sprint dust before ambient sounds, using the golem's incoming motion.
        var horizontalSpeedSquared = Motion.X * Motion.X + Motion.Z * Motion.Z;
        var makesDust = horizontalSpeedSquared > 2.5000003e-7f && Random.Next(5) == 0;
        if (!makesDust || Level is not AbstractLevel level)
            return;

        var block = EntityContactPass.SupportAt(level, this, Position)?.Item2;
        if (block is not { IsAir: false, IsLiquid: false }
            || block.RegistryId is BlockIds.Barrier or BlockIds.BubbleColumn or BlockIds.EndGateway
                or BlockIds.EndPortal or BlockIds.Light or BlockIds.MovingPiston or BlockIds.StructureVoid)
        {
            return;
        }

        // On a visible block, the server still draws the particle's X and Z offsets from the golem's random stream.
        _ = Random.NextDouble();
        _ = Random.NextDouble();
    }

    protected override void ConfigureAi(IAiBuilder ai)
    {
        ai.Goals.Add(1, "minecraft:melee_attack", new MeleeAttackGoal(this));
        ai.Goals.Add(6, "minecraft:random_stroll", new RandomStrollGoal(this, 0.6));
        ai.Goals.Add(7, "minecraft:look_at_player", new LookAtPlayerGoal(this, 6));
        ai.Goals.Add(8, "minecraft:random_look_around", new RandomLookAroundGoal(this));
        ai.TargetGoals.Add(1, "minecraft:golem_defend", new GolemDefendGoal(this));
        ai.TargetGoals.Add(3, "minecraft:nearest_attackable_target", new NearestAttackableTargetGoal(this, IsHostile));
    }

    internal static bool IsHostile(IEntity entity) => entity.Type is EntityType.Zombie or EntityType.Husk or
        EntityType.Drowned or EntityType.ZombieVillager or EntityType.Skeleton or EntityType.Stray or EntityType.Bogged or
        EntityType.Parched or EntityType.WitherSkeleton or EntityType.Spider or EntityType.CaveSpider or EntityType.Pillager or
        EntityType.Vindicator or EntityType.Evoker or EntityType.Witch or EntityType.Ravager or EntityType.Silverfish or
        EntityType.Endermite or EntityType.Blaze or EntityType.Slime or EntityType.MagmaCube;

    private protected override void OnHurtAttempted() => crackLevelBeforeHit = CrackLevel;

    // Vanilla's IronGolem.hurtServer: a hit that landed and changed how cracked the golem is can be heard.
    private protected override void OnHurtFinished(Obsidian.API.Entities.DamageSource source)
    {
        if (CrackLevel != crackLevelBeforeHit)
            PlaySoundInPlace("minecraft:entity.iron_golem.damage");
    }

    protected internal override async ValueTask PerformMeleeAttackAsync(IEntity target)
    {
        SendEntityEvent(4);
        PlayMobSound("attack");
        var accepted = (target as Living)?.AcceptedDamageCount;
        await target.DamageAsync(this, AttackDamage);
        if (target is Living living && living.AcceptedDamageCount != accepted)
            living.Motion += new VectorD(
                0,
                0.4f * Math.Max(0, 1 - living.GetAttributeValueDouble("minecraft:generic.knockback_resistance")),
                0);
    }

    internal override async ValueTask<bool> InteractAsync(IPlayer player, InteractionHand hand)
    {
        if (!Alive || IsRemoved || player.Health <= 0 || player.Level != Level || player.GameMode == GameMode.Spectator ||
            !IsInRange(player, 3) || !CanSee(player))
        {
            return false;
        }

        var held = hand == InteractionHand.OffHand ? player.GetOffHandItem() : player.GetHeldItem();
        if (held is not { Count: > 0, Holder.Id: ItemIds.IronIngot })
            return false;
        var maximum = GetAttributeValue("minecraft:generic.max_health");
        if (Health >= maximum)
            return false;
        Health = Math.Min(maximum, Health + 25);
        PlayMobSound("repair");
        await ConsumeInteractionItemAsync(player, hand);
        SynchronizeMetadata();
        return true;
    }

    protected override ValueTask OnDeathAsync(IEntity source)
    {
        DropItem(ItemsRegistry.Poppy, Random.Next(3));
        DropItem(ItemsRegistry.IronIngot, Random.Next(3, 6));
        return default;
    }

    public override void Write(INetStreamWriter writer)
    {
        base.Write(writer);
        writer.WriteEntityMetadataType(16, EntityMetadataType.Byte);
        writer.WriteByte(PlayerCreated ? (byte)1 : (byte)0);
    }
}

internal sealed class GolemDefendGoal(IronGolem golem) : Goal
{
    private IEntity? candidate;
    private long handledHurtTick = -100;
    public override GoalControls Controls => GoalControls.Target;
    private bool CanAttack(IEntity? entity) => entity != null && golem.IsValidTarget(entity) &&
        entity.Type != EntityType.Creeper && entity.Type != EntityType.IronGolem &&
        entity.Type != EntityType.Villager && !(golem.PlayerCreated && entity is IPlayer);

    public override bool CanStart()
    {
        candidate = golem.LastHurtTick != handledHurtTick && golem.AiTick - golem.LastHurtTick <= 100 ? golem.LastAttacker : null;
        if (CanAttack(candidate))
            return true;
        if (golem.Random.Next(5) != 0)
            return false;
        candidate = golem.GetEntitiesNear(golem.FollowRange).OfType<Villager>()
            .Where(villager => villager.Alive && !villager.IsRemoved && villager.AiTick - villager.LastHurtTick <= 100)
            .Select(villager => villager.LastAttacker)
            .Where(attacker => CanAttack(attacker) && golem.IsInRange(attacker!, golem.FollowRange))
            .MinBy(attacker => (attacker!.Position - golem.Position).MagnitudeSquared());
        return CanAttack(candidate);
    }
    public override async ValueTask StartAsync()
    {
        handledHurtTick = golem.LastHurtTick;
        await golem.ChangeTargetAsync(candidate, TargetReason.Defend);
    }
    public override bool CanContinue() => CanAttack(golem.AttackTarget) && golem.IsInRange(golem.AttackTarget!, golem.FollowRange);
    public override void Stop()
    {
        golem.ClearTarget();
        candidate = null;
    }
}
