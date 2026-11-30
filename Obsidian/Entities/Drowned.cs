using Obsidian.API.AI;
using Obsidian.API.Inventory;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.Entities.AI;
using Obsidian.WorldData;

namespace Obsidian.Entities;

[MinecraftEntity("minecraft:drowned")]
public sealed partial class Drowned : Zombie
{
    public Drowned()
    {
        Type = EntityType.Drowned;
        SetPathfindingMalus(AI.PathType.WATER, 0);
        NavigationBackend.Kind = AI.NavigationKind.Amphibious;
    }

    // Vanilla's Drowned.finalizeSpawn from the level's random isn't ported: a bare drowned sets itself up from its own.
    internal override SpawnCompanions FinalizeBareSpawn(AbstractLevel level, IRandomSource random)
    {
        FinalizeSpawn();
        return default;
    }
    internal override bool Hostile => true;
    internal override bool SwimmingNavigation => true;
    protected override string? SoundName => "drowned";
    protected override VectorD Travel() => VolumeMovement.Travel(this, InWater);

    protected internal override float GetPathCost(Vector feetPosition, IBlock feet, IBlock floor) =>
        feet.RegistryId == BlockIds.Water ? 0 : base.GetPathCost(feetPosition, feet, floor);

    internal bool CanAttackNow(IEntity target) => Level.DayTime is < 0 or >= 12000 ||
        Terrain.GetBlock((Vector)(target.Position + new VectorD(0, 0.1f, 0)).Floor())?.RegistryId == BlockIds.Water;

    protected override void ConfigureAi(IAiBuilder ai)
    {
        ai.Goals.Add(1, "minecraft:seek_water", new SeekWaterGoal(this, onlyDuringDay: true));
        ai.Goals.Add(2, "minecraft:drowned_trident", new DrownedTridentGoal(this));
        ai.Goals.Add(2, "minecraft:drowned_melee", new DrownedMeleeGoal(this));
        ai.Goals.Add(7, "minecraft:random_stroll", new RandomStrollGoal(this, 1));
        ai.Goals.Add(8, "minecraft:look_at_player", new LookAtPlayerGoal(this, 8));
        ai.Goals.Add(8, "minecraft:random_look_around", new RandomLookAroundGoal(this));
        // Vanilla's Drowned.registerGoals: HurtByTargetGoal(Drowned.class) with setAlertOthers(ZombifiedPiglin.class),
        // which alerts only drowned, as Drowned has no subclass.
        ai.TargetGoals.Add(
            1,
            "minecraft:hurt_by_target",
            new HurtByTargetGoal(this)
            {
                AlertsOthers = true,
                IgnoresDamageFrom = new HashSet<EntityType> { EntityType.Drowned }
            });
        ai.TargetGoals.Add(
            2,
            "minecraft:nearest_attackable_target",
            new NearestAttackableTargetGoal(this, target => target is IPlayer && CanAttackNow(target)));
        ai.TargetGoals.Add(
            3,
            "minecraft:nearest_attackable_target_villager",
            new NearestAttackableTargetGoal(
                this,
                target => target.Type is EntityType.Villager or EntityType.IronGolem or EntityType.Axolotl));
        ai.TargetGoals.Add(
            5,
            "minecraft:nearest_attackable_target_turtle",
            new NearestAttackableTargetGoal(this, target => target.Type == EntityType.Turtle &&
                target is IAgeable { IsBaby: true } && target.MovementFlags.HasFlag(MovementFlags.OnGround)));
    }

    protected override void FinalizeSpawn()
    {
        CanPickUpLoot = Random.NextSingle() < 0.55f * SpecialDifficulty;
        IsBaby |= Random.NextSingle() < 0.05f;
        if (Random.NextSingle() > 0.9f)
        {
            var weapon = Random.Next(16) < 10 ? ItemsRegistry.Trident : ItemsRegistry.FishingRod;
            SetEquipment(EquipmentSlot.MainHand, ItemsRegistry.GetSingleItem(weapon));
        }

        if (Random.NextSingle() < 0.03f)
        {
            SetEquipment(EquipmentSlot.OffHand, ItemsRegistry.GetSingleItem(ItemsRegistry.NautilusShell));
            SetEquipmentDropChance(EquipmentSlot.OffHand, 2);
        }
    }

    protected override ValueTask TickAirSupplyAsync()
    {
        Air = 300;
        return default;
    }

    protected override ValueTask OnHurtAsync(IEntity source) => default;

    protected override ValueTask OnDeathAsync(IEntity source)
    {
        this.DropVanillaLoot(source);
        foreach (var slot in Enum.GetValues<Obsidian.API.Inventory.EquipmentSlot>())
        {
            var item = this.GetEquipment(slot);
            if (!item.IsAir && this.Random.NextSingle() < this.GetEquipmentDropChance(slot))
                this.DropItem(item);
        }

        return default;
    }
}

internal sealed class DrownedMeleeGoal(Drowned drowned) : MeleeAttackGoal(drowned)
{
    public override bool CanStart() => !drowned.GetEquipment(EquipmentSlot.MainHand).Is(ItemsRegistry.Trident) &&
        drowned.AttackTarget is { } target && drowned.CanAttackNow(target) && base.CanStart();

    public override bool CanContinue() => !drowned.GetEquipment(EquipmentSlot.MainHand).Is(ItemsRegistry.Trident) &&
        drowned.AttackTarget is { } target && drowned.CanAttackNow(target) && base.CanContinue();
}

internal sealed class DrownedTridentGoal(Drowned drowned) : NavigationGoal(drowned, 1)
{
    private int sightTicks;
    private long nextThrow;
    public override GoalControls Controls => GoalControls.Move | GoalControls.Look;
    public override bool TickEveryTick => true;

    public override bool CanStart() => drowned.GetEquipment(EquipmentSlot.MainHand).Is(ItemsRegistry.Trident) &&
        drowned.AttackTarget is { } target && drowned.IsValidTarget(target) && drowned.CanAttackNow(target);

    public override bool CanContinue() => CanStart();

    public override ValueTask StartAsync()
    {
        sightTicks = 0;
        nextThrow = drowned.AiTick + 40;
        drowned.LivingBitMask |= LivingBitMask.HandActive;
        drowned.SetAggressive(true);
        drowned.SynchronizeMetadata();
        return default;
    }

    public override ValueTask TickAsync()
    {
        var target = drowned.AttackTarget!;
        var visible = drowned.CanSee(target);
        sightTicks = visible ? sightTicks + 1 : 0;
        drowned.LookControl.LookAt(target);
        if (!drowned.IsInRange(target, 10) || sightTicks < 5)
            MoveTo(target);
        else
            Navigation.Stop();
        if (drowned.AiTick < nextThrow || !visible || !drowned.IsInRange(target, 10))
            return default;
        nextThrow = drowned.AiTick + 40;
        var origin = drowned.EyePosition - new VectorD(0, 0.1f, 0);
        var delta = target.Position + new VectorD(0, target.Dimension.Height / 3, 0) - origin;
        delta.Y += Math.Sqrt(delta.X * delta.X + delta.Z * delta.Z) * 0.2f;
        if (delta.Magnitude < 0.0001f)
            return default;
        var deviation = 0.0172275f * (14 - 4 * (int)drowned.Level.LevelData.Difficulty);
        var direction = delta / delta.Magnitude + new VectorD(drowned.Random.NextSingle() - drowned.Random.NextSingle(),
            drowned.Random.NextSingle() - drowned.Random.NextSingle(), drowned.Random.NextSingle() - drowned.Random.NextSingle()) * deviation;
        drowned.Level.SpawnEntity(new Trident
        {
            Level = drowned.Level,
            Type = EntityType.Trident,
            EntityId = Server.GetNextEntityId(),
            Position = origin,
            Motion = direction * 1.6f,
            Owner = drowned
        });
        drowned.PlayMobSound("shoot");
        return default;
    }

    public override void Stop()
    {
        base.Stop();
        drowned.LivingBitMask &= ~LivingBitMask.HandActive;
        drowned.SetAggressive(false);
        drowned.SynchronizeMetadata();
    }
}
