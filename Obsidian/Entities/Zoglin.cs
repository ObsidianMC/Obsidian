using Obsidian.API.AI;
using Obsidian.API.Inventory;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.Entities.AI;
using Obsidian.Entities.AI.Brain;
using Obsidian.Nbt;
using Obsidian.Nbt.Interfaces;
using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.WorldData;

namespace Obsidian.Entities;

/// <summary>
/// A zoglin, run by vanilla's zoglin brain (<see cref="ZoglinAi"/>) rather than goals; plugin goals still run on it.
/// </summary>
[MinecraftEntity("minecraft:zoglin")]
public sealed partial class Zoglin : PathfinderMob, IAgeable
{
    // Vanilla's Zoglin.BABY_ATTACK_DAMAGE, which setBaby gives a baby's attack damage.
    private const float BabyAttackDamage = 0.5f;

    // Vanilla's HoglinBase.PROBABILITY_OF_SPAWNING_AS_BABY.
    private const float BabyChance = 0.2f;

    // Vanilla's HoglinBase.ATTACK_ANIMATION_DURATION.
    private const int AttackAnimationLength = 10;

    // The adult's box, vanilla's EntityType.ZOGLIN size, and a baby's box and eyes, vanilla's BABY_DIMENSIONS, which
    // aren't the adult's scaled.
    private const float AdultWidth = 1.3965f;
    private const float AdultHeight = 1.4f;
    private const float BabyWidth = 0.75f;
    private const float BabyHeight = 0.85f;
    private const float BabyEyeHeight = 0.625f;

    // How long a hit makes the zoglin go for its attacker, and how much further than its target the attacker may be.
    private const long HurtTargetTicks = 200;
    private const double FurtherMargin = 4;

    private bool isBaby;

    // What the weapon it held as its tick began adds to its hits.
    private float weaponDamage;

    public Zoglin() => Type = EntityType.Zoglin;

    internal override float GetWalkTargetValue(Vector position) => -WalkLightValue(position);

    /// <summary>
    /// Whether it's a baby. Becoming one sets its attack damage to a baby's, as vanilla's <c>setBaby</c> does; growing
    /// up leaves it.
    /// </summary>
    public bool IsBaby
    {
        get => isBaby;
        set
        {
            isBaby = value;
            if (value)
                TryUpdateAttribute("minecraft:generic.attack_damage", BabyAttackDamage);
        }
    }

    /// <summary>
    /// Vanilla's <c>attackAnimationRemainingTicks</c>: how many ticks are left of the attack animation its last hit
    /// started, 0 without one.
    /// </summary>
    internal int AttackAnimationTicks { get; private set; }

    // Vanilla applies a held item's modifiers as a living entity ticks (LivingEntity.detectEquipmentUpdates), so a
    // zoglin a hoglin turned into hits bare until its first tick.
    protected internal override float AttackDamage => base.AttackDamage + weaponDamage;

    // Vanilla's Zoglin.getDefaultDimensions: a baby has its own size, which the scale attribute scales.
    public override EntityDimension Dimension
    {
        get => IsBaby ? ScaleDimensions(BabyWidth, BabyHeight) : ScaleDimensions(AdultWidth, AdultHeight);
        protected set { }
    }

    internal override float EyeHeight => IsBaby ? BabyEyeHeight * AttributeScale : base.EyeHeight;

    protected override bool UsesAi => true;
    internal override bool Hostile => true;
    private protected override bool KeepsExactFollowRange => true;
    protected override string? SoundName => "zoglin";
    protected override SoundCategory MobSoundCategory => SoundCategory.Hostile;
    protected override int GetExperienceReward() => 5;

    // Vanilla's getAmbientSound: angry while it has a target.
    protected internal override string? AmbientSound =>
        Target is not null ? "minecraft:entity.zoglin.angry" : base.AmbientSound;

    // Vanilla's zoglin has no goals: its brain runs it.
    protected override void ConfigureAi(IAiBuilder ai)
    {
        // Vanilla's PathNavigation has no speed until its first path.
        NavigationBackend.Speed = 0;
        Brain = ZoglinAi.CreateBrain(this);
    }

    private protected override void UpdateBrainActivity(MobBrain brain) => ZoglinAi.UpdateActivity(this, brain);

    private protected override void OnTickStarted() =>
        weaponDamage = GetWeaponDamage(GetEquipment(EquipmentSlot.MainHand));

    public override ValueTask TickAsync()
    {
        // Vanilla's Zoglin.aiStep counts the animation down before the AI, so a hit in this tick leaves it whole, and
        // while the zoglin is dying too.
        if (AttackAnimationTicks > 0)
            AttackAnimationTicks--;

        return base.TickAsync();
    }

    // Vanilla's Zoglin.finalizeSpawn, from the level's random: one float makes it a baby below 0.2, then Mob's draws.
    protected override void FinalizeSpawn()
    {
        if (Level is AbstractLevel level)
            FinalizeFrom(level.GrowthRandom);
    }

    // A spawner's zoglin from bare spawn data finalizes from the random the spawner draws from.
    internal override SpawnCompanions FinalizeBareSpawn(AbstractLevel level, IRandomSource random)
    {
        FinalizeFrom(random);
        return default;
    }

    private void FinalizeFrom(IRandomSource random)
    {
        if (random.NextFloat() < BabyChance)
            IsBaby = true;

        FinalizeMobSpawnFromLevel(random);
    }

    /// <summary>
    /// Vanilla's <c>Zoglin.hurtServer</c>: once a hit lands, a living attacker it may attack, and that isn't much
    /// further than its target, becomes its target for 200 ticks, through the target path. A cancelled change, or one
    /// a handler replaced, leaves since when it couldn't reach its walk target as it was.
    /// </summary>
    protected override async ValueTask OnHurtAsync(IEntity source)
    {
        // This hit's own attacker: hits overlap, so the last recorded source may be another's.
        var dealer = Incoming is IncomingHit hit ? hit.Attacker : source;
        if (Brain is null
            || dealer is not ILiving attacker
            || !CombatBehaviors.CanAttack(this, attacker)
            || CombatBehaviors.IsMuchFurtherThanTarget(this, attacker, FurtherMargin))
        {
            return;
        }

        if (await TryChangeTargetAsync(attacker, TargetReason.HurtBy, TargetRevision, HurtTargetTicks))
            MemoryStore.Erase(VanillaMemories.CantReachWalkTargetSince);
    }

    // Vanilla's Zoglin.doHurtTarget: the attack event and sound, then HoglinBase.hurtAndThrowTarget.
    protected internal override ValueTask PerformMeleeAttackAsync(IEntity target)
    {
        if (target is not ILiving living)
            return default;

        AttackAnimationTicks = AttackAnimationLength;
        SendEntityEvent(4);
        PlayMobSound("attack");
        return ZoglinAttack.HurtAndThrowAsync(this, living, IsBaby);
    }

    protected override ValueTask OnDeathAsync(IEntity source)
    {
        this.DropVanillaLoot(source);
        return default;
    }

    public override void Write(INetStreamWriter writer)
    {
        base.Write(writer);
        writer.WriteEntityMetadataType(16, EntityMetadataType.Boolean);
        writer.WriteBoolean(IsBaby);
    }

    protected override void WriteAdditionalSave(INbtWriter writer) => writer.WriteBool("IsBaby", IsBaby);

    protected override void ReadAdditionalSave(NbtCompound tag) =>
        IsBaby = tag.TryGetBool("IsBaby", out var baby) && baby;
}

/// <summary>
/// Vanilla's <c>HoglinBase.hurtAndThrowTarget</c> as the zoglin's brain attacks with it: its draws come from the
/// level's random. The hoglin's goals keep <see cref="HoglinAttack"/>.
/// </summary>
internal static class ZoglinAttack
{
    /// <summary>
    /// Hits <paramref name="target"/>: an adult for half its attack damage plus a level draw below it, a baby for its
    /// attack damage, then an adult throws a target that took this hit, absorption taking all of it included.
    /// </summary>
    public static async ValueTask HurtAndThrowAsync(Mob mob, ILiving target, bool baby)
    {
        var level = (AbstractLevel)mob.Level;
        var strength = mob.AttackDamage;
        var damage = strength;
        if (!baby && (int)strength > 0)
            damage = strength / 2 + NextInt(level, (int)strength);

        // Vanilla's Player.hurtServer scales a mob's hit on a player by the difficulty.
        if (target is IPlayer)
            damage = ScaleForDifficulty(level.LevelData.Difficulty, damage);

        if (target is not Living living)
        {
            await target.DamageAsync(mob, damage);
            return;
        }

        var result = new Living.HitResult();
        await living.DamageCombatAsync(mob, damage, CombatDamageKind.Melee, result: result);
        if (baby || !result.Accepted)
            return;

        // The hit's events may have taken either out of the level, where the throw has no meaning. A removed mob keeps
        // its level, so each is looked up in it. An attacker the hit killed (by thorns, for one) still throws, as in
        // vanilla, where the throw's draws follow the hit whatever became of the attacker.
        if (!ReferenceEquals(mob.Level, level)
            || !ReferenceEquals(level.FindEntity(mob.Uuid), mob)
            || !ReferenceEquals(living.Level, level)
            || !ReferenceEquals(level.FindEntity(living.Uuid), living))
        {
            return;
        }

        Throw(mob, living, level);
    }

    // Vanilla's HoglinBase.throwTarget: the knockback past the target's resistance pushes it away, turned by up to ten
    // radians either way (vanilla turns by a degree count as radians), and up. Each draw is from the level's random:
    // the angle, the horizontal scale, the vertical scale. The turn uses vanilla's sine table (Mth). The new velocity
    // goes to the target's own client too (vanilla's syncVelocity), as only that client moves a player.
    private static void Throw(Mob mob, Living target, AbstractLevel level)
    {
        var resistance = target.GetAttributeValueDouble("minecraft:generic.knockback_resistance");
        var power = mob.GetAttributeValueDouble("minecraft:generic.attack_knockback") - resistance;
        if (power <= 0)
            return;

        var x = target.Position.X - mob.Position.X;
        var z = target.Position.Z - mob.Position.Z;
        float angle = NextInt(level, 21) - 10;
        var horizontal = power * (NextFloat(level) * 0.5f + 0.2f);
        var length = Math.Sqrt(x * x + z * z);
        var (pushX, pushZ) = length < 1.0E-5f ? (0.0, 0.0) : (x / length * horizontal, z / length * horizontal);
        var cos = Mth.Cos(angle);
        var sin = Mth.Sin(angle);
        var turnedX = pushX * cos + pushZ * sin;
        var turnedZ = pushZ * cos - pushX * sin;
        var vertical = power * NextFloat(level) * 0.5;
        target.Motion += new VectorD(turnedX, vertical, turnedZ);
        if (target is Mob thrown)
            thrown.VelocityMarked = true;

        var velocity = new Velocity(target.Motion.X, target.Motion.Y, target.Motion.Z);
        var packet = new SetEntityMotionPacket { EntityId = target.EntityId, Velocity = velocity };
        target.PacketBroadcaster.QueuePacketToLevelInRange(level, target.Position, packet);
    }

    private static float ScaleForDifficulty(Difficulty difficulty, float damage) => difficulty switch
    {
        Difficulty.Peaceful => 0,
        Difficulty.Easy => MathF.Min(damage / 2 + 1, damage),
        Difficulty.Hard => damage * 1.5f,
        _ => damage
    };

    private static int NextInt(AbstractLevel level, int bound)
    {
        var random = level.GrowthRandom;
        lock (random)
            return random.NextInt(bound);
    }

    private static float NextFloat(AbstractLevel level)
    {
        var random = level.GrowthRandom;
        lock (random)
            return random.NextFloat();
    }
}
