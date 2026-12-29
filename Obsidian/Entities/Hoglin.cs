using Obsidian.API.AI;
using Obsidian.API.Inventory;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.Entities.AI.Brain;
using Obsidian.Entities.Factories;
using Obsidian.Nbt;
using Obsidian.Nbt.Interfaces;
using Obsidian.WorldData;

namespace Obsidian.Entities;

/// <summary>
/// A hoglin, run by vanilla's hoglin brain (<see cref="HoglinAi"/>) rather than goals; plugin goals still run on it.
/// </summary>
[MinecraftEntity("minecraft:hoglin")]
public sealed partial class Hoglin : FarmAnimal
{
    // Vanilla's Hoglin.ageBoundaryReached: an adult's and a baby's attack damage.
    private const float AdultAttackDamage = 6;
    private const float BabyAttackDamage = 0.5f;

    // Vanilla's HoglinBase.PROBABILITY_OF_SPAWNING_AS_BABY.
    private const float BabyChance = 0.2f;

    // Vanilla's HoglinBase.ATTACK_ANIMATION_DURATION.
    private const int AttackAnimationLength = 10;

    // The adult's box, vanilla's EntityType.HOGLIN size, and a baby's box and eyes, vanilla's BABY_DIMENSIONS, which
    // aren't the adult's scaled.
    private const float AdultWidth = 1.3964844f;
    private const float AdultHeight = 1.4f;
    private const float BabyWidth = 0.75f;
    private const float BabyHeight = 0.85f;
    private const float BabyEyeHeight = 0.625f;

    // Vanilla's Hoglin.CONVERSION_TIME: how long a hoglin stands where piglins zombify before it turns.
    private const int ConversionTicks = 300;

    // What the weapon it held as its tick began adds to its hits.
    private float weaponDamage;

    // Vanilla's HoglinAi.isPosNearNearestRepellent: how near the remembered repellent a hoglin won't walk.
    private const int RepellentDistance = 8;

    // Vanilla's Hoglin.getWalkTargetValue: away from the repellent its sensor last found, and onto crimson nylium.
    internal override float GetWalkTargetValue(Vector position)
    {
        if (MemoryStore.TryGet(VanillaMemories.NearestRepellent, out var repellent)
            && ((VectorD)position - (VectorD)repellent).MagnitudeSquared() < RepellentDistance * RepellentDistance)
        {
            return -1;
        }

        return Terrain.GetBlock(position - Vector.Up)?.RegistryId == BlockIds.CrimsonNylium ? 10 : 0;
    }

    public bool IsImmuneToZombification { get; set; }
    public bool CannotBeHunted { get; set; }
    internal int TimeInOverworld { get; set; }

    /// <summary>Vanilla's <c>canBeHunted</c>: whether piglins may hunt it, an adult nothing exempted.</summary>
    internal bool CanBeHunted => !IsBaby && !CannotBeHunted;

    /// <summary>
    /// Vanilla's <c>attackAnimationRemainingTicks</c>: how many ticks are left of the attack animation its last hit
    /// started, 0 without one.
    /// </summary>
    internal int AttackAnimationTicks { get; private set; }

    // Vanilla applies a held item's modifiers as a living entity ticks (LivingEntity.detectEquipmentUpdates).
    protected internal override float AttackDamage => base.AttackDamage + weaponDamage;

    // Vanilla's Hoglin.getDefaultDimensions: a baby has its own size, which the scale attribute scales.
    public override EntityDimension Dimension
    {
        get => IsBaby ? ScaleDimensions(BabyWidth, BabyHeight) : ScaleDimensions(AdultWidth, AdultHeight);
        protected set { }
    }

    // The sizes above are the baby's own already.
    protected override float DimensionScale => 1;

    internal override float EyeHeight => IsBaby ? BabyEyeHeight * AttributeScale : base.EyeHeight;

    public Hoglin() => Type = EntityType.Hoglin;
    internal override bool PanicsWhenHurt => false;
    protected override bool CanDespawn => true;
    protected override string? SoundName => "hoglin";
    protected override SoundCategory MobSoundCategory => SoundCategory.Hostile;
    protected override int GetExperienceReward() => IsBaby ? 0 : 5;
    protected override bool CanEat(ItemStack? item) => item is { Count: > 0, Holder.Id: ItemIds.CrimsonFungus };

    // Vanilla's Hoglin.getAmbientSound: the sound of what its brain is doing.
    protected internal override string? AmbientSound => $"minecraft:entity.hoglin.{HoglinAi.SoundKind(this)}";

    /// <summary>Vanilla's <c>isConverting</c>: whether where it stands is turning it into a zoglin.</summary>
    internal bool IsConverting => !IsImmuneToZombification
        && AiEnabled
        && !Level.PiglinsSafe((Vector)Position.Floor());

    // Vanilla's hoglin has no goals: its brain runs it.
    protected override void ConfigureAi(IAiBuilder ai)
    {
        // Vanilla's PathNavigation has no speed until its first path.
        NavigationBackend.Speed = 0;
        var brain = HoglinAi.CreateBrain(this);
        Brain = brain;
        brainMemories = HappyGhastAi.Memories(brain);
    }

    // The memories vanilla's brain has, which plugin keys and the attack target, the target path's own, aren't among.
    private IReadOnlyList<MemoryKey> brainMemories = [];

    // Vanilla's LivingEntity.remove clears the brain's memories.
    public override async ValueTask RemoveAsync()
    {
        await base.RemoveAsync();
        foreach (var key in brainMemories)
            MemoryStore.Erase(key);
    }

    private protected override void OnTickStarted() =>
        weaponDamage = GetWeaponDamage(GetEquipment(EquipmentSlot.MainHand));

    // Vanilla's Hoglin.customServerAiStep: the activity after the brain, then the zombification, which a hoglin without
    // AI doesn't count.
    private protected override void UpdateBrainActivity(MobBrain brain)
    {
        HoglinAi.UpdateActivity(this, brain);

        if (!IsConverting)
            TimeInOverworld = 0;
        else if (++TimeInOverworld > ConversionTicks)
            brain.Defer(ZombifyAsync);
    }

    private async ValueTask ZombifyAsync()
    {
        // Vanilla's Hoglin.finishConversion leaves the zoglin its own loot pickup.
        var zombification = new Zombification(
            KeepsLootPickup: false,
            IsDue: () => IsConverting && TimeInOverworld > ConversionTicks);
        await ConvertToAsync(EntityType.Zoglin, keepHealth: false, zombification);
    }

    private protected override void AgeBoundaryReached() => TryUpdateAttribute(
        "minecraft:generic.attack_damage",
        Age < 0 ? BabyAttackDamage : AdultAttackDamage);

    // Vanilla's Hoglin.finalizeSpawn, from the level's random: one float makes it a baby below 0.2, then Mob's draws.
    // The follow range's bonus is a modifier, as in vanilla, which keeps the range's exact double.
    protected override void FinalizeSpawn()
    {
        if (Level is AbstractLevel level)
            FinalizeFrom(level.GrowthRandom);
    }

    // A spawner's hoglin from bare spawn data finalizes from the random the spawner draws from.
    internal override SpawnCompanions FinalizeBareSpawn(AbstractLevel level, IRandomSource random)
    {
        FinalizeFrom(random);
        return default;
    }

    private void FinalizeFrom(IRandomSource random)
    {
        bool baby;
        (double FollowBonus, bool LeftHanded) draws;
        lock (random)
        {
            baby = random.NextFloat() < BabyChance;
            draws = DrawMobSpawn(random);
        }

        if (baby)
            IsBaby = true;

        SetAttributeModifier(
            "minecraft:generic.follow_range",
            "minecraft:random_spawn_bonus",
            draws.FollowBonus,
            AttributeOperation.MulBase);
        if (draws.LeftHanded)
            MobBitMask |= MobBitmask.LeftHanded;
    }

    public override ValueTask TickAsync()
    {
        // Vanilla's Hoglin.aiStep counts the animation down before the AI, so a hit in this tick leaves it whole, and
        // while the hoglin is dying too.
        if (AttackAnimationTicks > 0)
            AttackAnimationTicks--;

        return base.TickAsync();
    }

    // Vanilla's Hoglin.canFallInLove: a calmed hoglin doesn't.
    internal override bool CanFallInLove =>
        !MemoryStore.Has(VanillaMemories.Pacified) && base.CanFallInLove;

    // Vanilla's Hoglin.mobInteract: one a player fed no longer despawns.
    internal override async ValueTask<bool> FeedInReachAsync(IPlayer player, InteractionHand hand)
    {
        if (!await base.FeedInReachAsync(player, hand))
            return false;

        PersistenceRequired = true;
        return true;
    }

    // Vanilla's Hoglin.getBreedOffspring: the child doesn't despawn, and takes none of a spawn's draws.
    protected override IEntity CreateOffspring(Animal mate)
    {
        var child = (Hoglin)EntitySpawner.Create(EntityType.Hoglin, Level);
        child.EntityId = Server.GetNextEntityId();
        child.Position = Position;
        child.IsBaby = true;
        child.InitializeAi(false);
        child.PersistenceRequired = true;

        // As in vanilla, a child the level doesn't take still leaves its parents done breeding.
        if (Level is AbstractLevel level)
            level.TrySpawnEntity(child);
        else
            Level.SpawnEntity(child);

        return child;
    }

    // Vanilla drops breeding experience as one orb of the whole value, and goes on if the level doesn't take it.
    private protected override void DropBreedingExperience(int value)
    {
        if (Level is not AbstractLevel level)
        {
            base.DropBreedingExperience(value);
            return;
        }

        var orb = new ExperienceOrb
        {
            Level = level,
            EntityId = Server.GetNextEntityId(),
            Position = Position,
            Value = value
        };
        level.TrySpawnEntity(orb, hostOwned: true);
    }

    // Vanilla's Animal.actuallyHurt: a hit ends its love.
    private protected override void OnActuallyHurt(IEntity? attacker, string damageType) => LoveTicks = 0;

    // Vanilla's Hoglin.hurtServer: once a hit from a living attacker lands, its brain reacts, dying or not.
    protected override ValueTask OnHurtAsync(IEntity source)
    {
        // This hit's own attacker: hits overlap, so the last recorded source may be another's.
        var dealer = Incoming is IncomingHit hit ? hit.Attacker : source;
        if (Brain is null || dealer is not ILiving attacker)
            return default;

        return HoglinAi.ReactToHitAsync(this, attacker);
    }

    // The attack of a melee goal a plugin gave it.
    protected internal override ValueTask PerformMeleeAttackAsync(IEntity target)
    {
        AttackAnimationTicks = AttackAnimationLength;
        return HoglinAttack.PerformAsync(this, target, IsBaby);
    }

    // Vanilla's Hoglin.doHurtTarget: the attack event and sound, then the herd is called to fight or flee, whether or
    // not the hit will land, then HoglinBase.hurtAndThrowTarget, the zoglin's too.
    internal override async ValueTask PerformBrainMeleeAttackAsync(IEntity target)
    {
        if (target is not ILiving living)
            return;

        var level = Level;
        AttackAnimationTicks = AttackAnimationLength;
        SendEntityEvent(4);
        PlayMobSound("attack");
        await HoglinAi.CallHerdAsync(this, living);

        // A plugin's handler of the herd's target changes may have taken the hoglin out of its level or of its AI.
        if (CanGoOnIn(level))
            await ZoglinAttack.HurtAndThrowAsync(this, living, IsBaby);
    }

    protected override ValueTask OnDeathAsync(IEntity source)
    {
        this.DropVanillaLoot(source);
        return default;
    }

    public override void Write(INetStreamWriter writer)
    {
        base.Write(writer);
        writer.WriteEntityMetadataType(AgeableMetadataCount, EntityMetadataType.Boolean);
        writer.WriteBoolean(IsImmuneToZombification);
    }

    protected override void WriteAdditionalSave(INbtWriter writer)
    {
        writer.WriteBool("IsImmuneToZombification", IsImmuneToZombification);
        writer.WriteBool("CannotBeHunted", CannotBeHunted);
        writer.WriteInt("TimeInOverworld", TimeInOverworld);
    }

    protected override void ReadAdditionalSave(NbtCompound tag)
    {
        IsImmuneToZombification = tag.TryGetBool("IsImmuneToZombification", out var immune) && immune;
        CannotBeHunted = tag.TryGetBool("CannotBeHunted", out var hunted) && hunted;
        TimeInOverworld = Math.Max(0, tag.TryGetNumber<int>("TimeInOverworld", out var ticks) ? ticks : 0);
    }
}

/// <summary>The hit a melee goal deals for the hoglin; its brain hits with <see cref="ZoglinAttack"/>.</summary>
internal static class HoglinAttack
{
    internal static async ValueTask PerformAsync(Mob mob, IEntity target, bool baby)
    {
        mob.SendEntityEvent(4);
        mob.PlayMobSound("attack");
        var strength = mob.AttackDamage;
        var damage = baby ? 0.5f : strength / 2 + mob.Random.Next(Math.Max(1, (int)strength));
        if (target is IPlayer)
        {
            damage = mob.Level.LevelData.Difficulty switch
            {
                Difficulty.Peaceful => 0,
                Difficulty.Easy => MathF.Min(damage / 2 + 1, damage),
                Difficulty.Hard => damage * 1.5f,
                _ => damage
            };
        }

        var health = target.Health;
        await target.DamageAsync(mob, damage);
        if (baby || target.Health >= health || target is not Entity entity)
            return;
        var resistance = entity.GetAttributeValueDouble("minecraft:generic.knockback_resistance");
        var knockback = mob.GetAttributeValueDouble("minecraft:generic.attack_knockback") - resistance;
        var delta = target.Position - mob.Position;
        var distance = Math.Sqrt(delta.X * delta.X + delta.Z * delta.Z);
        if (knockback <= 0 || distance < 0.0001f)
            return;
        var angle = mob.Random.Next(-10, 11) * Math.PI / 180;
        var force = knockback * (mob.Random.NextSingle() * 0.5f + 0.2f);
        entity.Motion += new VectorD((delta.X * Math.Cos(angle) - delta.Z * Math.Sin(angle)) / distance * force,
            knockback * mob.Random.NextSingle() * 0.5f, (delta.X * Math.Sin(angle) + delta.Z * Math.Cos(angle)) / distance * force);
    }
}
