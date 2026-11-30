using Obsidian.API.AI;
using Obsidian.API.Inventory;
using Obsidian.Entities.AI;
using Obsidian.Nbt;
using Obsidian.Nbt.Interfaces;
using Obsidian.WorldData;

namespace Obsidian.Entities;

[MinecraftEntity("minecraft:piglin_brute")]
public sealed partial class PiglinBrute : PathfinderMob
{
    internal override float GetWalkTargetValue(Vector position) =>
        -WalkLightValue(position);

    public bool IsImmuneToZombification { get; set; }
    internal int TimeInOverworld { get; set; }
    public PiglinBrute() => Type = EntityType.PiglinBrute;
    protected override bool UsesAi => true;
    internal override bool Hostile => true;
    protected override bool CanDespawn => false;
    protected override string? SoundName => "piglin_brute";
    protected override SoundCategory MobSoundCategory => SoundCategory.Hostile;
    protected override int GetExperienceReward() => 20;
    protected internal override float AttackDamage => base.AttackDamage + GetWeaponDamage(GetEquipment(EquipmentSlot.MainHand));

    protected override void FinalizeSpawn()
    {
        PersistenceRequired = true;
        SetEquipment(EquipmentSlot.MainHand, ItemsRegistry.GetSingleItem(ItemsRegistry.GoldenAxe));
    }

    protected override void ConfigureAi(IAiBuilder ai)
    {
        ((Navigator)Navigator!).CanOpenDoors = true;
        ai.Goals.Add(0, "minecraft:float", new FloatGoal(this));
        ai.Goals.Add(2, "minecraft:melee_attack", new MeleeAttackGoal(this));
        ai.Goals.Add(5, "minecraft:random_stroll", new RandomStrollGoal(this, 0.6f));
        ai.Goals.Add(6, "minecraft:look_at_player", new LookAtPlayerGoal(this, 8));
        ai.Goals.Add(7, "minecraft:random_look_around", new RandomLookAroundGoal(this));
        // Vanilla's PiglinBrute has no HurtByTargetGoal; Obsidian's stands in for its own targeting and
        // alerts its type, as it always has.
        ai.TargetGoals.Add(
            1,
            "minecraft:hurt_by_target",
            new HurtByTargetGoal(this) { AlertsOthers = true });
        ai.TargetGoals.Add(
            2,
            "minecraft:nearest_attackable_target",
            new NearestAttackableTargetGoal(this, target => target is IPlayer && IsInRange(target, 12)));
        ai.TargetGoals.Add(
            3,
            "minecraft:nearest_attackable_target_wither_skeleton",
            new NearestAttackableTargetGoal(
                this,
                target => target.Type is EntityType.WitherSkeleton or EntityType.Wither));
    }

    protected override async ValueTask TickMobAsync()
    {
        if (MobBitMask.HasFlag(MobBitmask.NoAi))
            return;
        var safe = Level.PiglinsSafe((Vector)Position.Floor());
        if (safe || IsImmuneToZombification)
        {
            TimeInOverworld = 0;
            return;
        }
        if (++TimeInOverworld > 300)
        {
            PlayMobSound("converted_to_zombified");
            if (await ConvertToAsync(EntityType.ZombifiedPiglin) is not ZombifiedPiglin zombie)
                return;
            zombie.AddPotionEffect((int)PotionEffect.Nausea - 1, 200);
        }
    }

    protected override ValueTask OnDeathAsync(IEntity source)
    {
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
        writer.WriteBoolean(IsImmuneToZombification);
    }

    protected override void WriteAdditionalSave(INbtWriter writer)
    {
        writer.WriteBool("IsImmuneToZombification", IsImmuneToZombification);
        writer.WriteInt("TimeInOverworld", TimeInOverworld);
    }

    protected override void ReadAdditionalSave(NbtCompound tag)
    {
        IsImmuneToZombification = tag.TryGetBool("IsImmuneToZombification", out var immune) && immune;
        TimeInOverworld = Math.Max(0, tag.TryGetNumber<int>("TimeInOverworld", out var ticks) ? ticks : 0);
    }
}
