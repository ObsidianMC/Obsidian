using Obsidian.API.AI;
using Obsidian.API.Inventory;
using Obsidian.API.Loot;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.Entities.AI;
using Obsidian.WorldData;

namespace Obsidian.Entities;

[MinecraftEntity("minecraft:zombified_piglin")]
public sealed partial class ZombifiedPiglin : Zombie
{
    private static readonly EntityAttributeModifier AttackSpeed = new("minecraft:attacking", 0.05, AttributeOperation.Add);

    internal int AngerTicks { get; set; }
    internal Guid AngryAt { get; set; }
    private long nextAlert;
    private long angrySoundTick;
    public ZombifiedPiglin() => Type = EntityType.ZombifiedPiglin;
    internal override bool Hostile => true;
    protected override string? SoundName => "zombified_piglin";

    // Vanilla applies a held item's modifiers as a living entity ticks (LivingEntity.detectEquipmentUpdates), so one
    // that has yet to tick hits with its bare 5.
    protected internal override float AttackDamage => AiTick > 0
        ? base.AttackDamage
        : GetAttributeValue("minecraft:generic.attack_damage");

    // Vanilla's ZombifiedPiglin.addBehaviourGoals, after the turtle egg and look goals of every zombie
    // (Zombie.ConfigureAi). Vanilla's spear goal at 1 is left out until a mob's lowered spear hits (see
    // docs/known-gaps/mob-spear-hits.md): one in twenty of these piglins holds a spear and would stop attacking.
    private protected override void AddBehaviourGoals(IAiBuilder ai)
    {
        ai.Goals.Add(2, "minecraft:melee_attack", new MeleeAttackGoal(this));
        ai.Goals.Add(7, "minecraft:water_avoiding_random_stroll", new WaterAvoidingRandomStrollGoal(this, 1));
        ai.TargetGoals.Add(
            1,
            "minecraft:nearest_attackable_target",
            new NearestAttackableTargetGoal(this, target => AngerTicks > 0 && target.Uuid == AngryAt));
    }

    protected override void FinalizeSpawn()
    {
        CanPickUpLoot = Random.NextSingle() < 0.55f * SpecialDifficulty;
        IsBaby |= Random.NextSingle() < 0.05f;
        SetEquipment(EquipmentSlot.MainHand, ItemsRegistry.GetSingleItem(ItemsRegistry.GoldenSword));
    }

    // Vanilla's ZombifiedPiglin.populateDefaultEquipmentSlots, from the level's random: no armour, and a golden
    // spear one time in 20, else a golden sword. A portal's piglin, or a spawner's bare one, is otherwise set up as
    // every zombie is (see Zombie.FinalizeSpawnFromLevel).
    private protected override void PopulateDefaultEquipmentFromLevel(IRandomSource random, float special)
    {
        var weapon = random.NextInt(20) == 0 ? ItemsRegistry.GoldenSpear : ItemsRegistry.GoldenSword;
        SetEquipment(EquipmentSlot.MainHand, ItemsRegistry.GetSingleItem(weapon));
    }

    // Zombie.handleAttributes from the mob's own random, where a zombified piglin never calls reinforcements.
    private protected override void HandleSpawnAttributes(float special)
    {
        ReinforcementChance = 0;
        TryUpdateAttribute("minecraft:generic.knockback_resistance", Random.NextSingle() * 0.05f);
        var rangeBonus = Random.NextDouble() * 1.5 * special;
        if (rangeBonus > 1)
            TryUpdateAttribute("minecraft:generic.follow_range", (float)(FollowRange * (1 + rangeBonus)));

        if (Random.NextSingle() < special * 0.05f)
        {
            var health = GetAttributeValue("minecraft:generic.max_health") * (Random.NextSingle() * 3 + 2);
            TryUpdateAttribute("minecraft:generic.max_health", health);
            Health = health;
            CanBreakDoors = true;
        }
    }

    /// <summary>
    /// The ambient sound vanilla's <c>EntityType.spawn</c> plays for a new mob: at its position, with its voice's
    /// pitch.
    /// </summary>
    internal void PlaySpawnAmbientSound(AbstractLevel level)
    {
        var voice = IsBaby ? 1.5f : 1f;
        var pitch = (Random.NextSingle() - Random.NextSingle()) * 0.2f + voice;
        LevelSounds.Play(level, Position, "minecraft:entity.zombified_piglin.ambient",
            SoundCategory.Hostile, pitch: pitch);
    }

    private async ValueTask BecomeAngryAsync(IEntity source, TargetReason reason)
    {
        if (!IsValidTarget(source) || source.Type == Type)
            return;

        // Drawn before the event, so a handler cancelling it leaves the piglin's random as it was.
        int? soundDelay = AngerTicks == 0 ? Random.Next(21) : null;
        var anger = Random.Next(400, 781);
        if (!await ChangeTargetAsync(source, reason))
            return;

        if (soundDelay is int delay)
            angrySoundTick = AiTick + delay;

        AngerTicks = anger;
        AngryAt = source.Uuid;
    }

    protected override async ValueTask OnHurtAsync(IEntity source)
    {
        if (!ReferenceEquals(source, this))
            await BecomeAngryAsync(source, TargetReason.HurtBy);
    }

    private protected override void TickSpeciesAi()
    {
        var attribute = MovementSpeedAttributeKey;
        if (AngerTicks <= 0)
        {
            RemoveModifier(attribute, AttackSpeed.Id);
        }
        else if (!IsBaby && !HasModifier(attribute, AttackSpeed.Id))
        {
            SetModifier(attribute, AttackSpeed);
        }
    }

    protected override async ValueTask TickMobAsync()
    {
        if (AngerTicks <= 0)
            return;

        if (AttackTarget != null && (!IsValidTarget(AttackTarget) || !IsInRange(AttackTarget, FollowRange)))
            AttackTarget = null;

        if (AttackTarget is not IPlayer && --AngerTicks == 0)
        {
            // A handler cancelling the forgetting keeps the piglin after its target, still aggressive.
            if (await ChangeTargetAsync(null, TargetReason.Forgotten))
            {
                AngryAt = Guid.Empty;
                SetAggressive(false);
            }

            return;
        }

        if (MobBitMask.HasFlag(MobBitmask.NoAi))
            return;
        if (AiTick >= angrySoundTick)
        {
            PlayMobSound("angry");
            angrySoundTick = long.MaxValue;
        }
        if (AttackTarget is { } target && AiTick >= nextAlert)
        {
            nextAlert = AiTick + Random.Next(80, 121);
            var allies = GetEntitiesNear(FollowRange).OfType<ZombifiedPiglin>().ToArray();
            foreach (var ally in allies)
            {
                // Checked as each ally's turn comes, as an earlier ally's target event may have changed it.
                var joins = ally.Alive
                    && !ally.IsRemoved
                    && ally.AttackTarget == null
                    && Math.Abs(ally.Position.Y - Position.Y) <= 10
                    && ally.CanSee(target);
                if (joins)
                    await ally.BecomeAngryAsync(target, TargetReason.AlertedByAlly);
            }
        }
    }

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
