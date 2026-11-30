using Obsidian.API.AI;
using Obsidian.API.Inventory;
using Obsidian.Entities.AI;
using Obsidian.Nbt;
using Obsidian.Nbt.Interfaces;

namespace Obsidian.Entities;

[MinecraftEntity("minecraft:vindicator")]
public sealed partial class Vindicator : PathfinderMob
{
    internal override float GetWalkTargetValue(Vector position) =>
        -WalkLightValue(position);

    public bool Johnny { get; set; }
    public Vindicator() => Type = EntityType.Vindicator;
    protected override bool UsesAi => true;
    internal override bool Hostile => true;
    protected override string? SoundName => "vindicator";
    protected override SoundCategory MobSoundCategory => SoundCategory.Hostile;
    protected override int GetExperienceReward() => 5;
    protected internal override float AttackDamage => base.AttackDamage + GetWeaponDamage(GetEquipment(EquipmentSlot.MainHand));

    protected override void ConfigureAi(IAiBuilder ai)
    {
        ((Navigator)Navigator!).CanOpenDoors = true;
        ai.Goals.Add(0, "minecraft:float", new FloatGoal(this));
        ai.Goals.Add(4, "minecraft:melee_attack", new MeleeAttackGoal(this));
        ai.Goals.Add(8, "minecraft:random_stroll", new RandomStrollGoal(this, 0.6f));
        ai.Goals.Add(9, "minecraft:look_at_player", new LookAtPlayerGoal(this, 3));
        ai.Goals.Add(10, "minecraft:random_look_around", new RandomLookAroundGoal(this));
        // Vanilla's Vindicator.registerGoals: HurtByTargetGoal(Raider.class) with setAlertOthers().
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
        ai.TargetGoals.Add(
            4,
            "minecraft:nearest_attackable_target_johnny",
            new NearestAttackableTargetGoal(this, target => Johnny && target is Living &&
                target.Type is not (EntityType.Vindicator or EntityType.Pillager or EntityType.Evoker or EntityType.Illusioner)));
    }

    protected override void FinalizeSpawn() =>
        SetEquipment(EquipmentSlot.MainHand, ItemsRegistry.GetSingleItem(ItemsRegistry.IronAxe));
    protected override ValueTask TickMobAsync()
    {
        if (CustomName?.Text == "Johnny") Johnny = true;
        return default;
    }
    protected override ValueTask OnDeathAsync(IEntity source)
    {
        if (source is IPlayer) DropItem(ItemsRegistry.Emerald, Random.Next(2));
        foreach (var slot in Enum.GetValues<EquipmentSlot>())
        {
            if (!GetEquipment(slot).IsAir && Random.NextSingle() < GetEquipmentDropChance(slot))
                DropItem(GetEquipment(slot));
        }

        return default;
    }
    public override void Write(INetStreamWriter writer)
    {
        base.Write(writer);
        writer.WriteEntityMetadataType(16, EntityMetadataType.Boolean);
        writer.WriteBoolean(false);
    }
    protected override void WriteAdditionalSave(INbtWriter writer) => writer.WriteBool("Johnny", Johnny || CustomName?.Text == "Johnny");
    protected override void ReadAdditionalSave(NbtCompound tag) => Johnny = tag.TryGetBool("Johnny", out var johnny) && johnny;
}
