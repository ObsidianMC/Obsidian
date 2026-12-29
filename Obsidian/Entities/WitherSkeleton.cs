using Obsidian.API.AI;
using Obsidian.API.Inventory;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.WorldData;
using Obsidian.Entities.AI;

namespace Obsidian.Entities;

[MinecraftEntity("minecraft:wither_skeleton")]
public sealed partial class WitherSkeleton : Skeleton
{
    public WitherSkeleton() => Type = EntityType.WitherSkeleton;
    internal override bool Hostile => true;
    protected override bool BurnsInSun => false;
    private protected override bool KeepsExactFollowRange => true;
    protected override string? SoundName => "wither_skeleton";

    // Vanilla applies a held item's modifiers as a living entity ticks, so it hits bare-handed until its first tick.
    protected internal override float AttackDamage => AiTick > 0
        ? base.AttackDamage + GetWeaponDamage(GetEquipment(EquipmentSlot.MainHand))
        : base.AttackDamage;

    protected override void ConfigureAi(IAiBuilder ai)
    {
        base.ConfigureAi(ai);
        ai.TargetGoals.Add(
            3,
            "minecraft:nearest_attackable_target_piglin",
            new NearestAttackableTargetGoal(
                this,
                target => target.Type is EntityType.Piglin or EntityType.PiglinBrute));
    }

    // Vanilla's wither skeleton gets a stone sword, no armour and no enchantments, drawing nothing.
    private protected override void PopulateBareEquipment(IRandomSource random, float special) =>
        SetEquipment(EquipmentSlot.MainHand, ItemsRegistry.GetSingleItem(ItemsRegistry.StoneSword));

    // Vanilla's WitherSkeleton.finalizeSpawn: the skeleton's setup, then an attack damage of 4.
    internal override SpawnCompanions FinalizeBareSpawn(AbstractLevel level, IRandomSource random)
    {
        var companions = base.FinalizeBareSpawn(level, random);
        TryUpdateAttribute("minecraft:generic.attack_damage", 4);
        return companions;
    }

    protected override void FinalizeSpawn()
    {
        CanPickUpLoot = Random.NextSingle() < 0.55f * SpecialDifficulty;
        TryUpdateAttribute("minecraft:generic.attack_damage", 4);
        SetEquipment(EquipmentSlot.MainHand, ItemsRegistry.GetSingleItem(ItemsRegistry.StoneSword));
    }

    protected internal override async ValueTask PerformMeleeAttackAsync(IEntity target)
    {
        var health = target.Health;
        await base.PerformMeleeAttackAsync(target);
        if (target.Health < health && target is Living living)
            living.AddPotionEffect((int)PotionEffect.Wither - 1, 200, effect: EntityEffectFlags.ShowParticles | EntityEffectFlags.ShowIcon);
    }

    protected override ValueTask OnDeathAsync(IEntity source)
    {
        this.DropVanillaLoot(source);

        // Vanilla's Mob.dropCustomDeathLoot rolls for a slot only after a player's hit, or if its drop is certain.
        var killedByPlayer = this.RecentPlayerAttacker is not null;
        foreach (var slot in Enum.GetValues<Obsidian.API.Inventory.EquipmentSlot>())
        {
            var item = this.GetEquipment(slot);
            var chance = this.GetEquipmentDropChance(slot);
            if (item.IsAir || !killedByPlayer && chance <= 1)
                continue;

            if (this.Random.NextSingle() < chance)
                this.DropItem(item);
        }

        return default;
    }
}
