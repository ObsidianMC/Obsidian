using Obsidian.API.AI;
using Obsidian.API.Entities;
using Obsidian.API.Inventory;
using Obsidian.Entities.AI.Brain;
using Obsidian.Nbt;
using Obsidian.Nbt.Interfaces;
using Obsidian.WorldData;

namespace Obsidian.Entities;

/// <summary>
/// A piglin brute, run by vanilla's brain (<see cref="PiglinBruteAi"/>) rather than goals; plugin goals still run
/// on it.
/// </summary>
[MinecraftEntity("minecraft:piglin_brute")]
public sealed partial class PiglinBrute : PathfinderMob
{
    // Vanilla's AbstractPiglin.CONVERSION_TIME.
    private const int ConversionTicks = 300;

    internal override float GetWalkTargetValue(Vector position) =>
        -WalkLightValue(position);

    public bool IsImmuneToZombification { get; set; }
    internal int TimeInOverworld { get; set; }

    // What the weapon it held as its tick began adds to its hits.
    private float weaponDamage;

    public PiglinBrute()
    {
        Type = EntityType.PiglinBrute;

        // Vanilla's AbstractPiglin constructor lets every piglin pick up items; a brute wants few (WantsToPickUp).
        CanPickUpLoot = PicksUpLootByDefault;
    }

    private protected override bool PicksUpLootByDefault => true;

    protected override bool UsesAi => true;
    internal override bool Hostile => true;
    protected override bool CanDespawn => false;
    private protected override bool KeepsExactFollowRange => true;
    protected override string? SoundName => "piglin_brute";
    protected override SoundCategory MobSoundCategory => SoundCategory.Hostile;
    protected override int GetExperienceReward() => 20;

    // Vanilla applies a held item's modifiers as a living entity ticks (LivingEntity.detectEquipmentUpdates), so a
    // brute hits with its bare 7 until its first tick.
    protected internal override float AttackDamage => base.AttackDamage + weaponDamage;

    private protected override bool ShowsFullHitsOnly => true;

    // Vanilla's AbstractPiglin.playAmbientSound: only while idle.
    protected internal override string? AmbientSound =>
        Brain?.IsActive(BrainActivity.Idle) == true ? base.AmbientSound : null;

    /// <summary>How it holds its arms, vanilla's <c>PiglinBrute.getArmPose</c>.</summary>
    internal PiglinArmPose ArmPose => IsAggressive && CombatItems.IsTool(GetEquipment(EquipmentSlot.MainHand))
        ? PiglinArmPose.AttackingWithMeleeWeapon
        : PiglinArmPose.Default;

    /// <summary>Vanilla's <c>PiglinBrute.wantsToPickUp</c>: a brute takes golden axes only.</summary>
    internal static bool IsWanted(ItemStack item) =>
        item.Holder.UnlocalizedName == ItemsRegistry.GoldenAxe.UnlocalizedName;

    private protected override bool WantsToPickUp(ItemStack item) => IsWanted(item);

    // Vanilla's PiglinBrute.finalizeSpawn: the home and the axe, which draw nothing, then Mob's draws from the level's
    // random.
    protected override void FinalizeSpawn()
    {
        PersistenceRequired = true;
        PiglinBruteAi.InitMemories(this);
        SetEquipment(EquipmentSlot.MainHand, ItemsRegistry.GetSingleItem(ItemsRegistry.GoldenAxe));
        if (Level is not AbstractLevel level)
            return;

        (double FollowBonus, bool LeftHanded) draws;
        var random = level.GrowthRandom;
        lock (random)
            draws = DrawMobSpawn(random);

        ApplyMobSpawnDraws(draws);
    }

    // Vanilla's brute has no goals: its brain runs it.
    protected override void ConfigureAi(IAiBuilder ai)
    {
        // Vanilla's PathNavigation has no speed until its first path.
        NavigationBackend.Speed = 0;
        NavigationBackend.CanOpenDoors = true;
        Brain = PiglinBruteAi.CreateBrain(this);
    }

    private protected override void OnTickStarted() =>
        weaponDamage = GetWeaponDamage(GetEquipment(EquipmentSlot.MainHand));

    // Vanilla's PiglinBrute.customServerAiStep: the activity after the brain, then AbstractPiglin's zombification.
    private protected override void UpdateBrainActivity(MobBrain brain)
    {
        PiglinBruteAi.UpdateActivity(this, brain);

        if (!IsExposed)
            TimeInOverworld = 0;
        else if (++TimeInOverworld > ConversionTicks)
            brain.Defer(ZombifyAsync);
    }

    // Vanilla's AbstractPiglin.isConverting, but for having its AI, which the conversion checks.
    private bool IsExposed => !IsImmuneToZombification && !Level.PiglinsSafe((Vector)Position.Floor());

    private async ValueTask ZombifyAsync()
    {
        var zombification = new Zombification(
            KeepsLootPickup: true,
            IsDue: () => IsExposed && TimeInOverworld > ConversionTicks);
        await ConvertToAsync(EntityType.ZombifiedPiglin, keepHealth: false, zombification);
    }

    // Vanilla's PiglinBrute.hurtServer: once the hit is done, it retaliates.
    private protected override void OnHurtFinished(DamageSource source)
    {
        if (source.Attacker is ILiving attacker)
            PiglinBruteAi.Retaliate(this, attacker);
    }

    // The arm swing is the brain's melee behaviour's.
    internal override async ValueTask PerformBrainMeleeAttackAsync(IEntity target) => await HurtTargetAsync(target);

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

/// <summary>How a piglin holds its arms.</summary>
internal enum PiglinArmPose
{
    Default,
    AttackingWithMeleeWeapon,
    AdmiringItem,
    CrossbowCharge,
    CrossbowHold,
}
