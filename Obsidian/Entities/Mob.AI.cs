using Obsidian.API.AI;
using Obsidian.API.Events;
using Obsidian.API.Inventory;
using Obsidian.Entities.AI;
using Obsidian.Entities.AI.Brain;
using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.WorldData;
using System.Collections.Frozen;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Threading;

namespace Obsidian.Entities;

public partial class Mob : IMob
{
    protected virtual bool UsesAi => false;
    internal bool HasAi => UsesAi;
    internal Random Random { get; init; } = new MobRandom();

    /// <summary>
    /// What the mob remembers: its brain's memories, and the keys plugins registered on it. Tests replace it to
    /// rebuild a brain as a reload would.
    /// </summary>
    internal MobMemories MemoryStore { get; set; }

    /// <summary>
    /// The mob's brain, or null for a mob that runs on goals alone.
    /// </summary>
    internal MobBrain? Brain { get; set; }

    /// <inheritdoc />
    public IMobMemories Memories => MemoryStore;
    internal MobTerrain Terrain { get; private set; } = null!;
    internal long AiTick { get; private set; }
    internal bool InWater => this.TouchesFluid(water: true, ref this.waterContact);
    internal bool InLava => this.TouchesFluid(water: false, ref this.lavaContact);

    /// <summary>Whether the mob's last move was stopped up or down, like vanilla's <c>verticalCollision</c>.</summary>
    internal bool VerticalCollision { get; set; }

    /// <summary>
    /// How far water reached above the mob's feet when its last tick read it, or 0 in none. As in vanilla that's where
    /// the tick began, or where the mob moved to if it wasn't in water yet.
    /// </summary>
    internal double WaterHeight => this.WaterHeightAt(this.TickStartPosition ?? this.Position)
        ?? this.WaterHeightAt(this.Position)
        ?? 0;

    private double? WaterHeightAt(VectorD position)
    {
        // FluidHeight measures from a little above the feet.
        const double MeasuredAbove = 0.001;
        var bounds = this.Dimension.CreateBBFromPosition(position);
        var surface = this.Terrain.FluidHeight(bounds, water: true) + (bounds.Min.Y + MeasuredAbove);
        return surface - bounds.Min.Y;
    }

    // Whether the mob's box touches water and lava, worked out once per position during the level's tick, as vanilla
    // works it out once a tick: its environment, travel, navigation and goals each ask, and each asked the terrain
    // again. Asked outside the tick (a packet's handler), it's worked out again. Each is replaced whole, as packet
    // handlers may ask while the tick does.
    private FluidContact? waterContact;
    private FluidContact? lavaContact;

    private sealed record FluidContact(VectorD Position, long Tick, bool Touches);

    private bool TouchesFluid(bool water, ref FluidContact? contact)
    {
        var tick = Level is AbstractLevel level ? level.CurrentTickId : 0;
        if (tick != 0 && Volatile.Read(ref contact) is FluidContact known && known.Tick == tick && known.Position == Position)
            return known.Touches;

        var position = Position;
        var touches = Terrain.ContainsFluid(Dimension.CreateBBFromPosition(position), water);
        if (tick != 0)
            Volatile.Write(ref contact, new FluidContact(position, tick, touches));
        return touches;
    }
    internal bool IsRemoved { get; private set; }
    internal IEntity? LastAttacker { get; private set; }
    internal long LastHurtTick { get; private set; } = -100;
    /// <summary>
    /// The height of the mob's eyes above its feet: the eye height vanilla's entity type gives an adult, scaled with
    /// it, or else vanilla's default of 85% of its height.
    /// </summary>
    internal virtual float EyeHeight =>
        this is not IAgeable { IsBaby: true } && Type is EntityType type && AdultEyeHeights.TryGetValue(type, out var eyes)
            ? eyes * this.AttributeScale
            : Dimension.Height * 0.85f;

    // The eye heights vanilla's EntityTypes set apart from the default, which looking and line of sight start from.
    private static readonly FrozenDictionary<EntityType, float> AdultEyeHeights = new Dictionary<EntityType, float>
    {
        [EntityType.Allay] = 0.36f,
        [EntityType.Armadillo] = 0.26f,
        [EntityType.Axolotl] = 0.2751f,
        [EntityType.Bat] = 0.45f,
        [EntityType.Bee] = 0.3f,
        [EntityType.Bogged] = 1.74f,
        [EntityType.Breeze] = 1.3452f,
        [EntityType.Camel] = 2.275f,
        [EntityType.CamelHusk] = 2.275f,
        [EntityType.Cat] = 0.35f,
        [EntityType.CaveSpider] = 0.45f,
        [EntityType.Chicken] = 0.644f,
        [EntityType.Cod] = 0.195f,
        [EntityType.Cow] = 1.3f,
        [EntityType.Creaking] = 2.3f,
        [EntityType.Dolphin] = 0.3f,
        [EntityType.Donkey] = 1.425f,
        [EntityType.Drowned] = 1.74f,
        [EntityType.ElderGuardian] = 0.99875f,
        [EntityType.Enderman] = 2.55f,
        [EntityType.Endermite] = 0.13f,
        [EntityType.Fox] = 0.4f,
        [EntityType.Ghast] = 2.6f,
        [EntityType.HappyGhast] = 2.6f,
        [EntityType.Giant] = 10.44f,
        [EntityType.GlowSquid] = 0.4f,
        [EntityType.Guardian] = 0.425f,
        [EntityType.Horse] = 1.52f,
        [EntityType.Husk] = 1.74f,
        [EntityType.Llama] = 1.7765f,
        [EntityType.MagmaCube] = 0.325f,
        [EntityType.Mooshroom] = 1.3f,
        [EntityType.Mule] = 1.52f,
        [EntityType.Nautilus] = 0.2751f,
        [EntityType.Parched] = 1.74f,
        [EntityType.Parrot] = 0.54f,
        [EntityType.Phantom] = 0.175f,
        [EntityType.Piglin] = 1.79f,
        [EntityType.PiglinBrute] = 1.79f,
        [EntityType.Pufferfish] = 0.455f,
        [EntityType.Rabbit] = 0.59f,
        [EntityType.Salmon] = 0.26f,
        [EntityType.Sheep] = 1.235f,
        [EntityType.Shulker] = 0.5f,
        [EntityType.Silverfish] = 0.13f,
        [EntityType.Skeleton] = 1.74f,
        [EntityType.SkeletonHorse] = 1.52f,
        [EntityType.Slime] = 0.325f,
        [EntityType.Sniffer] = 1.05f,
        [EntityType.Spider] = 0.65f,
        [EntityType.Squid] = 0.4f,
        [EntityType.Stray] = 1.74f,
        [EntityType.SulfurCube] = 0.175f,
        [EntityType.Tadpole] = 0.19500001f,
        [EntityType.TraderLlama] = 1.7765f,
        [EntityType.TropicalFish] = 0.26f,
        [EntityType.Vex] = 0.51875f,
        [EntityType.WanderingTrader] = 1.62f,
        [EntityType.Witch] = 1.62f,
        [EntityType.WitherSkeleton] = 2.1f,
        [EntityType.Wolf] = 0.68f,
        [EntityType.Zombie] = 1.74f,
        [EntityType.ZombieHorse] = 1.52f,
        [EntityType.ZombieNautilus] = 0.2751f,
        [EntityType.ZombieVillager] = 1.74f,
        [EntityType.ZombifiedPiglin] = 1.79f,
    }.ToFrozenDictionary();
    internal VectorD EyePosition => Position + new VectorD(0, CurrentEyeHeight, 0);

    /// <summary>How far the head turns a tick toward a position looked at, as vanilla's <c>getHeadRotSpeed</c>.</summary>
    internal virtual int HeadRotationSpeed => 10;

    /// <summary>How far the head pitches toward a position looked at, as vanilla's <c>getMaxHeadXRot</c>.</summary>
    internal virtual int MaxHeadPitch => 40;

    /// <summary>How far the head turns from the body, as vanilla's <c>getMaxHeadYRot</c>.</summary>
    internal virtual int MaxHeadYawOffset => 75;

    /// <summary>
    /// Whether the look control levels the mob's pitch before each of its ticks, as vanilla's
    /// <c>LookControl.resetXRotOnTick</c>.
    /// </summary>
    internal virtual bool ResetsPitchOnTick => true;

    /// <summary>
    /// Whether the look control levels a flier's pitch after its tick. Obsidian's own for most fliers; a mob whose look
    /// control's pitch vanilla keeps, as the baby happy ghast's, turns it off.
    /// </summary>
    internal virtual bool LevelsFlyingPitch => FlyingNavigation;

    private const string LegacyMovementSpeedAttribute = "minecraft:generic.movement_speed";
    private const string MovementSpeedAttribute = "minecraft:movement_speed";
    private const string FrostSpeedModifier = "minecraft:powder_snow";

    private static readonly ConditionalWeakTable<Type, StrongBox<bool>> UsesBaseSpeedByType = new();
    private readonly bool usesBaseMovementSpeed;
    private float frostMovementPenalty;

    internal virtual float MovementSpeed => usesBaseMovementSpeed
        ? GetAttributeValue(LegacyMovementSpeedAttribute)
        : LegacyMovementSpeed();

    // Keep the float calculation for species overrides that use base.MovementSpeed.
    private float LegacyMovementSpeed()
    {
        var speed = GetAttributeValue(LegacyMovementSpeedAttribute);
        if (PowderedSnowTicks > 0
            && Terrain?.GetBlock((Vector)(Position - new VectorD(0, 0.01, 0)).Floor()) is { IsAir: false })
        {
            speed = Math.Max(0, speed - 0.05f * Math.Min(PowderedSnowTicks, 140) / 140);
        }

        if (ActivePotionEffects.TryGetValue((int)PotionEffect.Speed - 1, out var faster))
            speed *= 1 + 0.2f * (faster.EffectData.Amplifier + 1);
        if (ActivePotionEffects.TryGetValue((int)PotionEffect.Slowness - 1, out var slower))
            speed *= Math.Max(0, 1 - 0.15f * (slower.EffectData.Amplifier + 1));
        return speed;
    }

    /// <summary>
    /// The movement speed before the move control multiplies by its speed modifier and narrows to float.
    /// Species overrides still supply their float speed.
    /// </summary>
    internal double ControlSpeed
    {
        get
        {
            if (usesBaseMovementSpeed)
                return GetAttributeValueDouble(LegacyMovementSpeedAttribute);

            var speed = MovementSpeed;
            var exact = GetAttributeValueDouble(LegacyMovementSpeedAttribute);
            return speed == (float)exact ? exact : speed;
        }
    }

    private protected string MovementSpeedAttributeKey => Attributes.ContainsKey(LegacyMovementSpeedAttribute)
        ? LegacyMovementSpeedAttribute
        : MovementSpeedAttribute;

    internal void RefreshMovementEffectModifier(int effectId)
    {
        if (!usesBaseMovementSpeed)
            return;

        // Vanilla's MobEffect supplies float constants widened to double before scaling by the amplifier.
        (string id, double perLevel) = effectId == (int)PotionEffect.Speed - 1
            ? ("minecraft:effect.speed", 0.2f)
            : ("minecraft:effect.slowness", -0.15f);
        var attribute = MovementSpeedAttributeKey;

        int? ReadAmplifier() => ActivePotionEffects.TryGetValue(effectId, out var active)
            ? active.EffectData.Amplifier
            : null;

        // Modifier changes can call plugins. Recheck the effect without holding a lock around that callback.
        var current = ReadAmplifier();
        int? applied;
        do
        {
            applied = current;
            if (applied is int amplifier)
            {
                var amount = perLevel * (amplifier + 1);
                SetModifier(attribute, new(id, amount, AttributeOperation.MulTotal));
            }
            else
            {
                RemoveModifier(attribute, id);
            }
            current = ReadAmplifier();
        }
        while (current != applied);
    }

    private void UpdateFrostMovementModifier()
    {
        var penalty = 0f;
        if (PowderedSnowTicks > 0 && BlockUnderFrostedMob() is { IsAir: false })
        {
            // Vanilla's percent frozen and penalty are floats. The attribute adds the penalty in double.
            var percentFrozen = Math.Min(PowderedSnowTicks, 140) / 140f;
            penalty = -0.05f * percentFrozen;
        }

        if (penalty == frostMovementPenalty)
            return;

        if (penalty == 0)
            RemoveModifier(MovementSpeedAttributeKey, FrostSpeedModifier);
        else
            SetModifier(MovementSpeedAttributeKey, new(FrostSpeedModifier, penalty, AttributeOperation.Add));
        frostMovementPenalty = penalty;
    }

    private IBlock? BlockUnderFrostedMob()
    {
        if (MovementFlags.HasFlag(MovementFlags.OnGround) && Level is IContactLevel level)
            return EntityContactPass.SupportAt(level, this, Position)?.Item2;

        return Terrain.GetBlock((Vector)(Position - new VectorD(0, 0.2f, 0)).Floor());
    }

    /// <summary>The head yaw and pitch as the mob's last tick began, vanilla's <c>yHeadRotO</c> and <c>xRotO</c>.</summary>
    internal float PreviousHeadYaw { get; private set; }

    /// <inheritdoc cref="PreviousHeadYaw"/>
    internal float PreviousPitch { get; private set; }

    internal virtual float JumpPower => 0.42f;

    /// <summary>
    /// The upward velocity a jump adds in the water or lava the mob is in, or null where it jumps off the ground there,
    /// as it does on land.
    /// </summary>
    internal virtual double? FluidJump(bool grounded) => 0.04f;

    protected virtual bool TakesFallDamage => !TagsRegistry.EntityType.FallDamageImmune.Entries.Contains(TypeId);
    protected virtual float SafeFallDistance => 3;
    protected virtual bool CanDespawn => this is not Animal;
    protected virtual bool WaterSensitive => false;
    protected virtual bool CanUpdateTargetGoals => true;
    internal virtual bool Hostile => false;
    internal virtual bool FlyingNavigation => false;
    internal virtual bool SwimmingNavigation => false;
    internal virtual bool PanicsWhenHurt => true;
    protected virtual VectorD Travel() => EntityMovement.Move(this);
    internal float FollowRange => (float)FollowDistance;

    /// <summary>The follow range attribute's exact value, which vanilla's target goals compare distances with.</summary>
    internal double FollowDistance => GetAttributeValueDouble("minecraft:generic.follow_range");
    internal IEntity? AttackTarget
    {
        get => attackTarget;
        set => SetAttackTarget(value, NeverExpires);
    }

    // The time to live of a target that never expires, vanilla's Long.MAX_VALUE.
    private const long NeverExpires = long.MaxValue;

    private IEntity? attackTarget;

    // The attack-target memory's time to live, which is the target's: it's written with the target, and only a brain's
    // timed change, or a dropped timed target coming back, gives one.
    private long attackTargetTimeToLive = NeverExpires;

    private void SetAttackTarget(IEntity? target, long timeToLive)
    {
        attackTarget = target;
        attackTargetTimeToLive = timeToLive;
        targetChanges++;
    }

    /// <summary>
    /// The attack-target memory's time to live, or null while the mob has no target or the target never expires.
    /// </summary>
    internal long? AttackTargetTimeToLive =>
        attackTarget is null || attackTargetTimeToLive == NeverExpires ? null : attackTargetTimeToLive;

    /// <summary>
    /// Counts the attack-target memory's time to live down with the other memories (vanilla's <c>MemorySlot.tick</c>):
    /// returns true when it has run out, and the brain then erases the target through the target path.
    /// </summary>
    internal bool CountDownAttackTarget()
    {
        if (attackTarget is null || attackTargetTimeToLive == NeverExpires)
            return false;

        if (attackTargetTimeToLive <= 0)
            return true;

        attackTargetTimeToLive--;
        return false;
    }

    // Counts the changes to AttackTarget, so that a cancelled change can tell whether anything else changed it while
    // its event ran.
    private int targetChanges;

    /// <summary>
    /// The count of target changes so far, which a brain takes when it decides on a change of its own (see
    /// <see cref="TryChangeTargetAsync"/>).
    /// </summary>
    internal int TargetRevision => targetChanges;

    internal IEntity? AlertedTarget { get; set; }
    public GoalSelector TargetGoals { get; }
    public MoveControl MoveControl { get; protected set; }
    public LookControl LookControl { get; }
    public JumpControl JumpControl { get; } = new();
    private Navigator? navigation;
    private IMobControls? controls;
    internal Navigator NavigationBackend => navigation ??= Navigator as Navigator ?? new Navigator(this);
    public IMobNavigation Navigation => NavigationBackend;
    public IMobControls Controls => controls ??= new MobControls(this);
    private readonly GoalSelector goals = new();
    private bool initialized;

    // Whether the plugin hooks configured the mob's AI: its behaviour's ConfigureAi and MobAiConfiguringEventArgs.
    private bool aiHooksRun;
    private ILevel? aiLevel;
    private readonly Dictionary<int, bool> visibility = [];
    private float lastDamage;
    private long lastDamageTick = -100;
    private long hurtTimeTick = -100;

    /// <summary>Vanilla's <c>lastHurt</c>: the amount of the last hit that counted, before armor.</summary>
    internal float LastHurtAmount => lastDamage;

    /// <summary>Vanilla's <c>damageCooldownTime</c>: 20 at a hit, then down by one a tick.</summary>
    internal int HurtCooldown => (int)Math.Clamp(20 - (AiTick - lastDamageTick), 0, 20);

    /// <summary>Vanilla's <c>hurtTime</c>: 10 at the hit that starts the cooldown, then down by one a tick.</summary>
    internal int HurtTime => (int)Math.Clamp(
        Math.Max(10 - (AiTick - hurtTimeTick), inheritedHurtTime - AiTick),
        0,
        10);

    private int deathTicks;

    /// <summary>How many ticks the mob has been dead, vanilla's <c>deathTime</c>.</summary>
    internal int DeathTicks => deathTicks;

    // 1 once a death began, whose handler runs once however many callers kill the mob.
    private int deathStarted;
    private long lastPlayerHurtTick = -1000;
    private IPlayer? lastHurtByPlayer;
    private Angle lastSentHeadYaw;
    private Angle lastSentYaw;
    private Angle lastSentPitch;
    private VectorD lastSentPosition;
    private bool hasSentPosition;
    private int movementSyncTicks;

    // Set when the mob's movement has to go out this tick, whatever its interval, as vanilla's needsSync.
    private bool needsMovementSync;

    internal int NoActionTime { get; set; }
    private CombatDamageKind? recentDamageKind;
    private string? recentDamageType;
    private long recentDamageTick;

    // LivingEntity.getLastDamageSource ages accepted damage by elapsed game time, independent of world clocks.
    internal CombatDamageKind? RecentDamageKind =>
        Level.LevelData.GameTime - recentDamageTick <= 40 ? recentDamageKind : null;

    /// <summary>
    /// The damage type identifier of the last accepted hit, within the same 40 ticks as <see cref="RecentDamageKind"/>.
    /// </summary>
    internal string? RecentDamageType =>
        Level.LevelData.GameTime - recentDamageTick <= 40 ? recentDamageType : null;

    /// <summary>
    /// The last accepted hit as vanilla's <c>getLastDamageSource</c> gives it: its damage type, the entity that caused
    /// it and the one that dealt it, within the same 40 ticks as <see cref="RecentDamageType"/>. A brain's hurt-by
    /// sensor reads it.
    /// </summary>
    internal Obsidian.API.Entities.DamageSource? RecentDamageSource =>
        Level.LevelData.GameTime - recentDamageTick <= 40 ? recentDamageSource : null;

    /// <summary>Whether the mob took a hit in this game tick, before its own turn or during it.</summary>
    internal bool WasHurtThisTick => recentDamageType is not null && recentDamageTick == Level.LevelData.GameTime;

    private Obsidian.API.Entities.DamageSource? recentDamageSource;

    /// <summary>
    /// Vanilla's <c>Mob.homePosition</c>. Random wandering positions stay within <see cref="HomeRadius"/> of it.
    /// </summary>
    internal Vector HomePosition { get; private set; }

    /// <summary>The home's radius in blocks, or -1 for no home.</summary>
    internal int HomeRadius { get; private set; } = -1;

    internal bool HasHome => HomeRadius != -1;

    internal void SetHomeTo(Vector position, int radius)
    {
        HomePosition = position;
        HomeRadius = radius;
    }

    internal void ClearHome() => HomeRadius = -1;

    /// <summary>Whether a block is inside the home, measured between block corners; true without a home.</summary>
    internal bool IsWithinHome(Vector position)
    {
        if (!HasHome)
            return true;

        var offset = (VectorD)(position - HomePosition);
        return offset.MagnitudeSquared() < HomeRadius * HomeRadius;
    }

    /// <summary>Whether a point is inside the home, measured from the home block's centre; true without a home.</summary>
    internal bool IsWithinHome(VectorD position)
    {
        if (!HasHome)
            return true;

        var center = new VectorD(HomePosition.X + 0.5, HomePosition.Y + 0.5, HomePosition.Z + 0.5);
        return (position - center).MagnitudeSquared() < HomeRadius * HomeRadius;
    }

    /// <summary>
    /// The vanilla damage type of a hit, which damage-type tags test. Obsidian's damage kinds don't keep the damage
    /// type, so it's worked out from the kind, the attacker and the direct source: a player's melee hit is
    /// <c>player_attack</c>, a bee's <c>sting</c>, a projectile's type follows the projectile, and fire contact is
    /// <c>lava</c> while the mob touches lava.
    /// </summary>
    internal string DamageTypeIdentifier(CombatDamageKind kind, IEntity? attacker, IEntity? direct) =>
        "minecraft:" + (kind switch
        {
            CombatDamageKind.Melee when attacker is IPlayer => "player_attack",
            CombatDamageKind.Melee when attacker is Bee => "sting",
            CombatDamageKind.Melee => "mob_attack",
            CombatDamageKind.Projectile => ProjectileDamageType(attacker, direct),
            CombatDamageKind.Fall => "fall",
            CombatDamageKind.Fire => "on_fire",
            CombatDamageKind.FireContact when InLava || this.lavaHit => "lava",
            CombatDamageKind.FireContact => "in_fire",
            CombatDamageKind.Explosion => "explosion",
            CombatDamageKind.Magic => "magic",
            CombatDamageKind.Starvation => "starve",
            CombatDamageKind.Void => "out_of_world",
            CombatDamageKind.SonicBoom => "sonic_boom",
            CombatDamageKind.Suffocation => "in_wall",
            CombatDamageKind.Freezing => "freeze",
            CombatDamageKind.HotFloor => "hot_floor",
            CombatDamageKind.Thorns => "thorns",
            CombatDamageKind.Drowning => "drown",
            CombatDamageKind.FallingStalactite => "falling_stalactite",
            CombatDamageKind.SweetBerryBush => "sweet_berry_bush",
            CombatDamageKind.Lightning => "lightning_bolt",
            CombatDamageKind.Cactus => "cactus",
            CombatDamageKind.Campfire => "campfire",
            CombatDamageKind.DryOut => "dry_out",
            CombatDamageKind.Generic => "generic",
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        });

    internal static string ProjectileDamageType(IEntity? attacker, IEntity? direct) => direct?.Type switch
    {
        EntityType.Trident => "trident",
        EntityType.Snowball or EntityType.Egg or EntityType.EnderPearl => "thrown",
        EntityType.WindCharge or EntityType.BreezeWindCharge => "wind_charge",
        EntityType.Fireball or EntityType.SmallFireball => attacker is null ? "unattributed_fireball" : "fireball",
        EntityType.WitherSkull => "wither_skull",
        EntityType.LlamaSpit => "spit",
        EntityType.ShulkerBullet => "mob_projectile",
        EntityType.FireworkRocket => "fireworks",
        _ => "arrow"
    };

    /// <summary>
    /// Called at the start of every hurt attempt on the mob, before any immunity, cooldown or plugin hook can refuse
    /// the hit, as vanilla species that react in <c>hurtServer</c> before calling the base method do.
    /// </summary>
    private protected virtual void OnHurtAttempted()
    {
    }

    /// <summary>
    /// <see cref="OnHurtAttempted()"/> for a species whose reaction depends on the hit: its attacker, or null when no
    /// entity caused it, and its damage before anything reduces it.
    /// </summary>
    private protected virtual void OnHurtAttempted(IEntity? attacker, float amount) => OnHurtAttempted();

    /// <summary>
    /// Called just before <see cref="OnHurtAttempted(IEntity?, float)"/>, for a species whose reaction hurts another
    /// entity, which has to finish before the hit is processed. Unlike that one, it isn't called for damage that does
    /// nothing by contract (see <see cref="IEntity.DamageAsync"/>), nor for a removed mob or a source in another level.
    /// </summary>
    private protected virtual ValueTask OnHurtAttemptedAsync(IEntity source) => default;

    internal bool ShouldDespawn(double nearestPlayerDistanceSquared)
    {
        if (nearestPlayerDistanceSquared >= float.MaxValue)
            return false;
        var persistent = PersistenceRequired || CustomName is not null
            || Vehicle is not null || LeashHolder is not null;
        var farAway = !persistent && nearestPlayerDistanceSquared > 16384 && CanDespawn;

        // Mob.checkDespawn draws before consulting removeWhenFarAway. Animals still consume this draw,
        // and the idle check still draws after an immediate-distance removal has been requested.
        var idle = !persistent && NoActionTime > 600 && Random.Next(800) == 0 &&
            nearestPlayerDistanceSquared > 1024 && CanDespawn;
        if (nearestPlayerDistanceSquared < 1024)
        {
            NoActionTime = 0;
        }
        return farAway || idle;
    }

    internal void UpdateWanderIdleness()
    {
        // Raider.updateNoActionTime always adds two. Other Monster subclasses add two only in bright light.
        // Obsidian has no shared Monster base, so keep the vanilla inheritance set explicit here.
        if (this is Evoker or Illusioner or Pillager or Ravager or Vindicator or Witch)
        {
            NoActionTime += 2;
            return;
        }
        var monster = this is Blaze or Breeze or Creaking or Creeper or Enderman or Endermite or Giant
            or Guardian or Piglin or PiglinBrute or Silverfish or Skeleton or Spider or Vex or Warden
            or Wither or Zombie or Zoglin;
        if (monster && this is PathfinderMob pathfinder && pathfinder.WalkLightValue((Vector)EyePosition.Floor()) > 0)
        {
            NoActionTime += 2;
        }
    }

    // Like vanilla's ServerEntity, a mob's movement goes out every third tick (its type's default update interval), and
    // clients interpolate between updates: sending it every tick to every player in range cost the tick more than the
    // mobs' AI did.
    private const int MovementUpdateInterval = 3;

    // Like vanilla's pairing, which spawns an entity for a new observer at the base of its position codec: the
    // relative moves that follow are from the position last sent, which lags behind between updates.
    private protected override VectorD PairingPosition => hasSentPosition ? lastSentPosition : Position;

    /// <summary>
    /// Starts the movement sent to clients over from where the mob is now, as it arrives in another level: the
    /// observers there pair with it here (see <see cref="PairingPosition"/>), and its next moves are sent from here.
    /// </summary>
    internal void ResetMovementBaseline()
    {
        lastSentPosition = Position;
        hasSentPosition = true;
        lastSentYaw = Yaw;
        lastSentPitch = Pitch;
    }

    public Mob()
    {
        // Resolve inherited overrides once per runtime type without holding plugin types open.
        usesBaseMovementSpeed = UsesBaseSpeedByType.GetValue(GetType(), FindBaseMovementSpeed).Value;

        // Made with the mob, as vanilla builds its brain in the constructor, so no thread can make a second one.
        MemoryStore = new MobMemories(this);
        TargetGoals = new GoalSelector { StartScope = OpenTargetGoalStart };
        MoveControl = new MoveControl(this);
        LookControl = new LookControl(this);
    }

    private static StrongBox<bool> FindBaseMovementSpeed(Type type)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        for (var current = type; current is not null && current != typeof(Mob); current = current.BaseType)
        {
            var getter = current.GetMethod("get_" + nameof(MovementSpeed), flags, System.Type.EmptyTypes);
            if (getter?.GetBaseDefinition().DeclaringType == typeof(Mob))
                return new(false);
        }

        return new(true);
    }

    internal void InitializeAi(bool finalizeSpawn = true)
    {
        if (!UsesAi)
            return;

        if (initialized)
        {
            if (!ReferenceEquals(aiLevel, Level))
            {
                aiLevel = Level;
                Terrain = new MobTerrain(Level);
                CancelGoalsDroppingTarget(goals);
                CancelGoalsDroppingTarget(TargetGoals);
                NavigationBackend.Reset();
                hasSentPosition = false;
            }
            return;
        }

        Terrain = new MobTerrain(Level);
        aiLevel = Level;
        Health = GetAttributeValue("minecraft:generic.max_health");
        BoundingBox = Dimension.CreateBBFromPosition(Position);
        GoalController ??= goals;
        if (this is PathfinderMob pathfinder)
            Navigator ??= NavigationBackend;
        if (FlyingNavigation || SwimmingNavigation)
            MoveControl = new VolumeMoveControl(this);
        initialized = true;

        // The server's own goals, even when a plugin spawns the mob: they're the server's, not the plugin's (see
        // GoalSelector.OwnerOf).
        using (Obsidian.Plugins.PluginCall.EnterHost())
            ConfigureAi(new AiBuilder(this));

        if (finalizeSpawn)
            FinalizeSpawn();
    }

    /// <summary>
    /// Drops what an unloading plugin, whose code is in <paramref name="context"/>, gave the mob through the API:
    /// goals, a navigator or a goal controller, brain behaviours and sensors, and the plugin's memory keys with their
    /// values, which would keep the plugin loaded. Run on the mob's level's tick.
    /// </summary>
    internal override void ReleasePluginObjects(AssemblyLoadContext context)
    {
        navigation?.ReleasePendingMove(context);
        goals.RemoveGoalsFrom(context);
        TargetGoals.RemoveGoalsFrom(context);
        Brain?.ReleasePluginParts(context);
        MemoryStore.Forget(context);

        if (GoalController is GoalSelector replacement)
            replacement.RemoveGoalsFrom(context);
        else if (IsFrom(GoalController, context))
            GoalController = goals;

        if (IsFrom(Navigator, context))
        {
            // Restore the same backend that the new API and tick use, including its existing path rules.
            Navigator = this is PathfinderMob ? NavigationBackend : null;
        }
    }

    // May run before plugin calls drain and outside the tick. Only completion ownership is changed here.
    internal void ReleasePendingNavigation(AssemblyLoadContext context) => navigation?.ReleasePendingMove(context);

    /// <summary>
    /// Adds the mob's own goals, once, as its AI starts: to <see cref="IAiBuilder.Goals"/> (vanilla's goal selector)
    /// and <see cref="IAiBuilder.TargetGoals"/> (its target selector), each under a stable identifier.
    /// </summary>
    protected virtual void ConfigureAi(IAiBuilder ai) { }

    /// <summary>
    /// The goals the mob ticks for moving and acting: its own, or a selector that replaced them through the obsolete
    /// <see cref="IEntity.GoalController"/>.
    /// </summary>
    internal GoalSelector ActionGoals => GoalController as GoalSelector ?? goals;

    IGoalSet IMob.Goals => ActionGoals;

    IGoalSet IMob.TargetGoals => TargetGoals;

    public ILiving? Target => AttackTarget as ILiving;

    public bool AiEnabled
    {
        get => !MobBitMask.HasFlag(MobBitmask.NoAi);
        set
        {
            if (AiEnabled == value)
                return;

            // Like vanilla's setNoAi, this only sets the flag, which clients see; the tick acts on it.
            MobBitMask = value ? MobBitMask & ~MobBitmask.NoAi : MobBitMask | MobBitmask.NoAi;
            if (Level is not null)
                SynchronizeMetadata();
        }
    }

    public ValueTask<bool> SetTargetAsync(ILiving? target, TargetReason reason) =>
        ChangeTargetAsync(target, reason, null, null, byPlugin: true);

    // Whether the mob's tick runs, and the target it asked plugins to forget in it, unless that clear went through: a
    // vetoed clear isn't asked for again until the next tick, whichever of the brain, a goal or the species asks.
    // Nothing outlives the tick.
    private bool ticking;
    private IEntity? askedToForget;

    // While a target goal starts (see OpenTargetGoalStart): whether it does, and the target a goal it interrupted
    // dropped as it stopped, which the starting goal's change is from. Nothing outlives the start.
    private bool targetGoalStarting;
    private IEntity? droppedTarget;
    private int droppedAt;

    // The dropped target's remaining time to live, which it keeps if it comes back.
    private long droppedTimeToLive = NeverExpires;

    // A goal's Stop asked to clear the target (see ClearTarget): the count of target changes when it asked. The clear
    // waits for the selector's tick to end, then raises the event if nothing changed the target or level since.
    // The pending clear holds no target entity.
    private (int Revision, ILevel Level)? clearRequestedAt;

    // While the goals stop for a reason that drops the target outright (see CancelGoalsDroppingTarget).
    private bool droppingTarget;

    private TargetGoalStart OpenTargetGoalStart()
    {
        targetGoalStarting = true;
        droppedTarget = null;
        return new TargetGoalStart(this, Level);
    }

    private sealed class TargetGoalStart(Mob mob, ILevel level) : IDisposable
    {
        public void Dispose()
        {
            mob.targetGoalStarting = false;

            // A goal the start interrupted dropped the target, and the goal that started didn't change it: that drop
            // was a clear of its own, which comes back until its event runs, if nothing changed the target since
            // and it can still be targeted.
            if (mob.droppedTarget is IEntity dropped
                && mob.AttackTarget is null
                && mob.targetChanges == mob.droppedAt
                && mob.IsResidentIn(level)
                && mob.IsValidTarget(dropped))
            {
                mob.SetAttackTarget(dropped, mob.droppedTimeToLive);
                mob.clearRequestedAt = (mob.targetChanges, level);
            }

            mob.droppedTarget = null;
        }
    }

    /// <summary>
    /// Clears <see cref="AttackTarget"/> as a goal stops, through <see cref="MobTargetEventArgs"/>: the target stays
    /// until the selector's tick ends (see <see cref="ApplyRequestedClearAsync"/>), and a target change made
    /// meanwhile replaces the clear. A goal a target goal's start interrupts drops the target at once instead, and
    /// the starting goal's change is from it.
    /// </summary>
    /// <remarks>
    /// Vanilla's <c>TargetGoal.stop</c> sets the target to null at once; the event can't run in the synchronous
    /// <see cref="MobGoal.Stop"/>, so the clear waits until the goals in that selector have stopped and started, before
    /// the next selector ticks, as the action goals then see vanilla's cleared target.
    /// </remarks>
    internal void ClearTarget()
    {
        if (droppingTarget)
        {
            AttackTarget = null;
            return;
        }

        if (targetGoalStarting)
        {
            if (droppedTarget is null)
            {
                droppedTarget = AttackTarget;
                droppedTimeToLive = attackTargetTimeToLive;
                AttackTarget = null;
                droppedAt = targetChanges;
            }
            else
            {
                AttackTarget = null;
            }

            return;
        }

        if (AttackTarget is not null)
            clearRequestedAt = (targetChanges, Level);
    }

    /// <summary>
    /// Raises the clear a goal's <see cref="ClearTarget"/> asked for, as <see cref="TargetReason.Forgotten"/>,
    /// unless a target change replaced it. A target that's no longer valid is dropped without the event. Run on the
    /// level's tick, under no lock, after a selector ticks.
    /// </summary>
    private async ValueTask ApplyRequestedClearAsync()
    {
        if (!clearRequestedAt.HasValue)
            return;

        var request = clearRequestedAt.Value;
        clearRequestedAt = null;
        if (request.Revision != targetChanges || !IsResidentIn(request.Level)
            || AttackTarget is not IEntity target)
        {
            return;
        }

        if (!IsValidTarget(target))
        {
            AttackTarget = null;
            return;
        }

        await ChangeTargetAsync(null, TargetReason.Forgotten, request.Revision, request.Level);
    }

    /// <summary>
    /// The mob gives up its target on its own, like a wolf whose anger runs out: through
    /// <see cref="MobTargetEventArgs"/> as <see cref="TargetReason.Forgotten"/>, replacing any clear a goal asked for.
    /// </summary>
    /// <returns>Whether the target is gone: false if a handler cancelled the event, and the mob keeps it.</returns>
    internal ValueTask<bool> ForgetTargetAsync()
    {
        clearRequestedAt = null;
        return ChangeTargetAsync(null, TargetReason.Forgotten);
    }

    /// <summary>
    /// Stops the running goals for a reason that drops the target outright, without the event: the mob died, left,
    /// changed level, or is in a state that allows no target. The goals' own clears then apply at once, as before.
    /// </summary>
    internal void CancelGoalsDroppingTarget(GoalSelector selector)
    {
        // Cleanup invalidates a suspended start or event even when the interrupted goal already cleared the target.
        droppedTarget = null;
        clearRequestedAt = null;
        AttackTarget = null;
        droppingTarget = true;
        try
        {
            selector.Cancel();
        }
        finally
        {
            droppingTarget = false;
        }
    }

    /// <summary>
    /// Sets <see cref="AttackTarget"/> through a cancellable <see cref="MobTargetEventArgs"/>, as
    /// <see cref="SetTargetAsync"/> does; a target that isn't living, or a mob in no server's level, is set without it.
    /// It's for the mob's own changes: once a handler cancelled a <see cref="TargetReason.Forgotten"/> clear in the
    /// mob's tick, another one of the same target in that tick raises no event and leaves the target too.
    /// </summary>
    /// <returns>Whether the target was set: false if a handler cancelled the event, now or earlier in the tick.</returns>
    internal ValueTask<bool> ChangeTargetAsync(IEntity? target, TargetReason reason) =>
        ChangeTargetAsync(target, reason, null, null);

    /// <summary>
    /// Changes the target as <see cref="ChangeTargetAsync(IEntity?, TargetReason)"/> does, for the mob's own decision:
    /// it's dropped when anything else changed the target since <paramref name="revision"/>, such as the event's
    /// handler setting another one. <paramref name="timeToLive"/> is the target's from the moment it's set; without
    /// one it never expires.
    /// </summary>
    /// <param name="revision">The <see cref="TargetRevision"/> the mob decided at.</param>
    /// <returns>Whether the target was set: false if a handler cancelled the event or changed the target.</returns>
    internal ValueTask<bool> TryChangeTargetAsync(
        IEntity? target,
        TargetReason reason,
        int revision,
        long? timeToLive = null)
    {
        if (revision != targetChanges)
            return ValueTask.FromResult(false);

        return ChangeTargetAsync(target, reason, revision, Level, timeToLive ?? NeverExpires);
    }

    /// <summary>
    /// Changes the target as <see cref="TryChangeTargetAsync"/> does, but to one the mob may no longer attack or that
    /// left its level, too: vanilla's warden remembers such a target until its fight looks at it.
    /// </summary>
    /// <param name="level">The level the mob decided in. One that left it since doesn't take the target.</param>
    /// <returns>Whether the target was set: false if a handler cancelled the event or changed the target.</returns>
    private protected ValueTask<bool> TakeUncheckedTargetAsync(ILiving target, TargetReason reason, ILevel level) =>
        ChangeTargetAsync(target, reason, targetChanges, level, isChecked: false);

    private protected bool IsResidentIn(ILevel level) => Alive && IsPresentIn(level);

    // Whether the mob is in the level, dying or not.
    private bool IsPresentIn(ILevel level) => !IsRemoved && ReferenceEquals(Level, level)
        && level is AbstractLevel resident && ReferenceEquals(resident.FindEntity(Uuid), this);

    private async ValueTask<bool> ChangeTargetAsync(
        IEntity? target,
        TargetReason reason,
        int? expectedRevision,
        ILevel? expectedLevel,
        long timeToLive = NeverExpires,
        bool byPlugin = false,
        bool isChecked = true)
    {
        // A target goal starting stopped the one it interrupts, which cleared the target: the change is from the target
        // that goal dropped, used once.
        var dropped = AttackTarget is null ? droppedTarget : null;
        droppedTarget = null;

        var previous = AttackTarget ?? dropped;
        if (ReferenceEquals(previous, target))
        {
            SetAttackTarget(target, timeToLive);
            return true;
        }

        if (target is not null and not ILiving || Level is not AbstractLevel { OwningServer: { } server } level)
        {
            if (ReferenceEquals(previous, askedToForget))
                askedToForget = null;

            SetAttackTarget(target, timeToLive);
            return true;
        }

        var changes = targetChanges;
        var remaining = droppedTimeToLive;
        var aiEnabled = AiEnabled;
        var wasAlive = Alive;
        var forgets = !byPlugin && target is null && reason == TargetReason.Forgotten;
        var cancelled = forgets && ReferenceEquals(previous, askedToForget);
        if (!cancelled)
        {
            if (forgets && ticking)
                askedToForget = previous;

            var targeting = new MobTargetEventArgs(this, target as ILiving, previous as ILiving, reason, server);
            await level.EventDispatcher.ExecuteEventAsync(targeting);
            cancelled = targeting.IsCancelled;
        }

        // Vanilla's mobs react to a hit after it killed them (Hoglin.hurtServer), so one that was dying as it chose still
        // takes its target. One that a handler of the event killed doesn't.
        var mayBeDying = !byPlugin && !wasAlive;
        var canCommit = StillIn(level) && (!aiEnabled || AiEnabled);
        if (cancelled)
        {
            // Cancelled, the dropped target comes back, unless something else changed the target meanwhile or it's
            // no longer a valid one: dead, removed, or out of the mob's level.
            if (dropped is not null
                && targetChanges == changes
                && canCommit
                && IsValidTarget(dropped)
                && ReferenceEquals(level.FindEntity(dropped.Uuid), dropped))
            {
                SetAttackTarget(dropped, remaining);
            }

            return false;
        }

        // Callbacks can remove or transfer either participant, or disable a mob that was running AI.
        if (!canCommit || isChecked && target is not null
            && (!IsValidTarget(target) || !ReferenceEquals(level.FindEntity(target.Uuid), target)))
        {
            return false;
        }

        // A deferred clear must not overwrite a reentrant SetTargetAsync or resurrect work after lifecycle cleanup.
        if (expectedRevision is int revision
            && (targetChanges != revision || expectedLevel is null || !StillIn(expectedLevel)))
        {
            return false;
        }

        bool StillIn(ILevel resident) => mayBeDying ? IsPresentIn(resident) : IsResidentIn(resident);

        // The remembered target goes, by this clear or by any other change such as a plugin's own, so the same target
        // taken up again this tick is a new one to ask about.
        if (ReferenceEquals(previous, askedToForget))
            askedToForget = null;

        SetAttackTarget(target, timeToLive);
        return true;
    }

    /// <summary>
    /// Lets a plugin configure the mob's AI before its first AI tick: a plugin mob's behaviour, then every handler of
    /// <see cref="MobAiConfiguringEventArgs"/>. Run on the level's tick, under no lock.
    /// </summary>
    private async ValueTask RunAiHooksAsync()
    {
        var ai = new AiBuilder(this);
        await ConfigureBehaviorAiAsync(ai);

        if (Level is AbstractLevel { OwningServer: { } server } level)
            await level.EventDispatcher.ExecuteEventAsync(new MobAiConfiguringEventArgs(this, ai, server));
    }

    /// <summary>
    /// The player steering the mob, like vanilla's controlling passenger when that's a player: the mob travels while
    /// one steers it even without AI. Mounts override it.
    /// </summary>
    private protected virtual IPlayer? SteeringPlayer => null;

    // Mob.getControllingPassenger: species supply their steering player; an AI mob can also be steered
    // by its first mob passenger unless that rider's type is excluded.
    internal IEntity? ControllingPassenger
    {
        get
        {
            if (SteeringPlayer is IPlayer player)
                return player;

            return AiEnabled
                && Passengers is [Mob rider, ..]
                && !TagsRegistry.EntityType.NonControllingRider.Entries.Contains(rider.TypeId)
                    ? rider
                    : null;
        }
    }

    /// <summary>
    /// A plugin mob's call to its behaviour's <see cref="API.Entities.IEntityBehavior.ConfigureAi"/>.
    /// </summary>
    private protected virtual ValueTask ConfigureBehaviorAiAsync(IAiBuilder ai) => default;

    // Vanilla's Mob.updateControlFlags, which runs every 5 ticks: a mob steering this one (its first passenger, unless
    // that's of a non_controlling_rider type or this mob has no AI) disables the Move, Look and Jump goals, and riding
    // a boat the Jump goals. Target goals are never disabled, nor is anything for a player steering.
    private void UpdateRidingControls()
    {
        var steeredByMob = ControllingPassenger is Mob;

        var controls = steeredByMob
            ? GoalControls.Move | GoalControls.Look | GoalControls.Jump
            : Vehicle is Boat ? GoalControls.Jump : GoalControls.None;

        ActionGoals.SetRidingControls(controls);
    }
    protected virtual void FinalizeSpawn() { }

    /// <summary>
    /// Vanilla's <c>Mob.finalizeSpawn</c>, drawing from the level's random (<paramref name="random"/>) as vanilla's
    /// does: the follow range's spawn bonus, <c>triangle(0, 0.11485)</c> as a multiple of its base, then
    /// left-handedness one time in 20. The draws and their order are part of the level's random sequence.
    /// </summary>
    internal void FinalizeMobSpawnFromLevel(API.World.Generator.RandomSources.IRandomSource random)
    {
        ApplyMobSpawnDraws(DrawMobSpawn(random));
    }

    /// <summary>
    /// The same draws as <see cref="FinalizeMobSpawnFromLevel"/>, for a caller that holds the random's lock while it
    /// draws: it applies them with <see cref="ApplyMobSpawnDraws"/> once the lock is released, so the follow range's
    /// attribute callback doesn't run under it.
    /// </summary>
    internal static (double FollowBonus, bool LeftHanded) DrawMobSpawn(
        API.World.Generator.RandomSources.IRandomSource random)
    {
        var followBonus = 0.11485000000000001 * (random.NextDouble() - random.NextDouble());
        return (followBonus, random.NextFloat() < 0.05f);
    }

    /// <summary>
    /// Whether the follow range's spawn bonus is a modifier, as vanilla's is, which keeps the range's exact double.
    /// Otherwise the bonus goes into the range's base, a float.
    /// </summary>
    private protected virtual bool KeepsExactFollowRange => false;

    internal void ApplyMobSpawnDraws((double FollowBonus, bool LeftHanded) draws)
    {
        if (KeepsExactFollowRange)
        {
            SetAttributeModifier(
                "minecraft:generic.follow_range",
                "minecraft:random_spawn_bonus",
                draws.FollowBonus,
                AttributeOperation.MulBase);
        }
        else
        {
            TryUpdateAttribute("minecraft:generic.follow_range", (float)(FollowRange * (1 + draws.FollowBonus)));
        }

        // Set or cleared, as a converted mob may have been left-handed before.
        if (draws.LeftHanded)
            MobBitMask |= MobBitmask.LeftHanded;
        else
            MobBitMask &= ~MobBitmask.LeftHanded;
    }

    protected virtual ValueTask TickMobAsync() => default;

    /// <summary>
    /// Whether the mob's tick stops after <see cref="TickMobAsync"/>, as for a creaking a plugin's handler took out of
    /// its level there.
    /// </summary>
    private protected virtual bool TickEndedEarly => false;

    protected virtual int DeathDuration => 20;
    protected virtual ValueTask TickDeathAsync() => default;
    protected virtual ValueTask OnHurtAsync(IEntity source) => default;

    /// <summary>
    /// The species' step once a hit has made someone its <see cref="LastAttacker"/>, as vanilla's overrides of
    /// <c>setLastHurtByMob</c> act: after the hit's game event, before clients are told of the hit and its sound.
    /// </summary>
    private protected virtual ValueTask OnAttackedByAsync(IEntity attacker) => default;

    /// <summary>
    /// The species' step once a hit the mob took is done, as vanilla's overrides of <c>hurtServer</c> act once
    /// <c>LivingEntity.hurtServer</c> returns true (the horse's rearing check): after the hurt sound, or after the
    /// death a lethal hit brings, and also for a hit its absorption hearts took whole.
    /// </summary>
    /// <param name="source">
    /// This hit's own source. <see cref="RecentDamageSource"/> may be another's by now, as hits overlap.
    /// </param>
    private protected virtual void OnHurtFinished(Obsidian.API.Entities.DamageSource source) { }

    /// <summary>
    /// The species' step after every hit on the mob, taken or refused, as vanilla's overrides of <c>hurtServer</c> act
    /// whatever the base method returned (the warden's anger).
    /// </summary>
    /// <param name="attacker">The entity responsible for the hit, or null for none or the mob itself.</param>
    /// <param name="directSource">What dealt it, a projectile for one, or null for the attacker itself.</param>
    /// <param name="level">
    /// The level the hit began in. The mob may have left it by now, and the hit means nothing anywhere else.
    /// </param>
    private protected virtual ValueTask OnHurtReturnedAsync(IEntity? attacker, IEntity? directSource, ILevel level)
        => default;

    /// <summary>
    /// How long a hit of the mob's that a shield blocks puts that shield down for, in ticks, whatever its weapon
    /// (vanilla's <c>getSecondsToDisableBlocking</c>).
    /// </summary>
    internal virtual int ShieldDisableTicks => 0;

    /// <summary>
    /// The mob's own reaction to a player using it (right-clicking it), like vanilla's <c>mobInteract</c>.
    /// </summary>
    /// <returns>
    /// Whether the mob used the interaction, as vanilla's result would: the held item is then not used on the mob.
    /// </returns>
    internal virtual ValueTask<bool> InteractAsync(IPlayer player, InteractionHand hand) => ValueTask.FromResult(false);

    /// <summary>
    /// Replaces the mob with a new one of <paramref name="type"/> where it stands, keeping its name, persistence, flags
    /// and, unless told otherwise, equipment.
    /// </summary>
    /// <returns>The resident replacement, or null if the original left the level before conversion committed.</returns>
    /// <param name="keepHealth">
    /// Whether the new mob keeps the old one's health; vanilla's own conversions start it at full health.
    /// </param>
    /// <param name="zombification">
    /// For a mob that turns as vanilla's piglin brute and hoglin do: the sound plays, the new mob also takes the old
    /// one's hurt time, effects and more (see <see cref="StageHandover"/>), and the old one is left with no equipment,
    /// effects or memories. It turns only while it's alive, has its AI and is still due.
    /// </param>
    /// <param name="keepEquipment">
    /// Whether the new mob gets the old one's equipment, which is gone with the old one otherwise.
    /// </param>
    internal async ValueTask<Mob?> ConvertToAsync(
        EntityType type,
        bool keepHealth = true,
        Zombification? zombification = null,
        bool keepEquipment = true)
    {
        if (Level is not AbstractLevel level)
            return null;

        var replacement = Obsidian.Entities.Factories.EntitySpawner.CreateMob(level, type)
            ?? throw new ArgumentOutOfRangeException(nameof(type));
        replacement.EntityId = Server.GetNextEntityId();
        replacement.Position = Position;
        replacement.InitializeAi(false);
        replacement.Yaw = Yaw;
        replacement.Pitch = Pitch;
        replacement.Motion = Motion;

        // It stands where the old mob stood, so it doesn't land on its first tick.
        replacement.MovementFlags = MovementFlags;
        if (keepHealth)
            replacement.Health = Math.Min(Health, replacement.GetAttributeValue("minecraft:generic.max_health"));
        replacement.CustomName = CustomName;
        replacement.CustomNameVisible = CustomNameVisible;
        replacement.PersistenceRequired = PersistenceRequired;
        replacement.CanPickUpLoot = CanPickUpLoot;
        replacement.MobBitMask = MobBitMask;

        if (replacement is Zoglin zoglin && this is Hoglin hoglin)
            zoglin.IsBaby = hoglin.IsBaby;
        if (replacement is ZombifiedPiglin zombified && this is Piglin piglin)
            zombified.IsBaby = piglin.IsBaby;
        if (replacement is Zombie zombie && this is Zombie original)
        {
            zombie.IsBaby = original.IsBaby;
            zombie.CanBreakDoors = original.CanBreakDoors && zombie is not Drowned and not ZombifiedPiglin;
        }
        replacement.BoundingBox = replacement.Dimension.CreateBBFromPosition(Position);
        if (zombification is not null)
        {
            StageHandover(replacement, zombification.KeepsLootPickup);

            // Asked before the lock, as it reads the biome; a mob that moves after this doesn't turn.
            if (!zombification.IsDue())
                return null;
        }

        // Preparation may run arbitrary entity code. Only membership changes belong under transfer, shared with
        // saving and unloading; a snapshot must see either the original or its replacement, never both.
        ItemStack? droppedOffHand = null;
        var conversionPosition = replacement.Position;
        using (level.TransferLock.Enter())
        lock (equipment)
        {
            if (Position != replacement.Position || !IsTravelResident(level)
                || !level.AdmitsTravellersAt(replacement.Position))
                return null;

            if (zombification is not null && (!Alive || !AiEnabled))
                return null;

            foreach (var (slot, item) in equipment)
            {
                if (!keepEquipment)
                    break;

                if (slot == EquipmentSlot.OffHand && zombification is not null && this is Piglin { Admiring: true }
                    && !item.IsAir && item.Count > 0)
                {
                    droppedOffHand = item;
                    continue;
                }

                replacement.equipment[slot] = item;
                replacement.equipmentDropChances[slot] = GetEquipmentDropChance(slot);
            }

            // Vanilla's single conversion: a sleeper's replacement lies in the same bed, which stays occupied. It
            // didn't fall asleep itself, so it keeps the pose it was made with.
            replacement.BedBlockPosition = BedBlockPosition;
            if (!level.TryAddEntity(replacement, hostOwned: true))
                return null;

            BedBlockPosition = null;
            level.RemoveEntity(this, transferring: false);
            IsRemoved = true;
        }

        if (zombification is not null)
        {
            PlayZombifiedSound(level);
            if (this is Piglin turningPiglin)
                turningPiglin.DropConversionItems(level, conversionPosition, droppedOffHand);
        }

        await RemoveAsync();
        if (zombification is not null)
            HandOverTeam(replacement, level);

        replacement.SpawnEntity();
        if (zombification is not null)
        {
            replacement.AnnouncePotionEffects();
            ClearHandedOver(droppedOffHand);
        }

        return replacement;
    }

    /// <summary>How a mob turns into its zombified kind (see <see cref="ConvertToAsync"/>).</summary>
    /// <param name="KeepsLootPickup">
    /// Vanilla's <c>preserveCanPickUpLoot</c>: whether the new mob picks up items if the old one did, rather than as its
    /// species does.
    /// </param>
    /// <param name="IsDue">Whether the mob still meets the species' condition, asked just before it turns.</param>
    internal sealed record Zombification(bool KeepsLootPickup, Func<bool> IsDue);

    protected async ValueTask ConsumeInteractionItemAsync(IPlayer player, InteractionHand hand)
    {
        if (player.GameMode == GameMode.Creative)
            return;
        var slot = hand == InteractionHand.OffHand ? 45 : player.CurrentHeldItemSlot;
        player.Inventory.RemoveItem(slot, 1);
        await player.SendInventorySlotAsync(slot);
    }

    // Call while holding the inventory lock, before committing the effect attached to this stack.
    private protected static bool MatchesInteractionItem(
        IPlayer player, InteractionHand hand, int slot, ItemStack expected, long version)
    {
        var currentSlot = hand == InteractionHand.OffHand ? 45 : player.CurrentHeldItemSlot;
        return currentSlot == slot && ReferenceEquals(player.Inventory.GetItem(slot), expected)
            && expected.Count > 0 && expected.Version == version;
    }

    protected async ValueTask DamageInteractionToolAsync(IPlayer player, InteractionHand hand, int amount = 1)
    {
        if (player.GameMode == GameMode.Creative)
            return;
        var slot = hand == InteractionHand.OffHand ? 45 : player.CurrentHeldItemSlot;
        var item = player.Inventory.GetItem(slot);
        if (item == null || item.Unbreakable)
            return;
        var maximum = item.GetComponent<Obsidian.API.Inventory.DataComponents.SimpleDataComponent<int>>(DataComponentType.MaxDamage)?.Value ?? 0;
        if (maximum <= 0)
            return;
        var damage = Obsidian.API.Inventory.DataComponents.ComponentBuilder.Damage with
        {
            Value = item.Damage + amount
        };
        item[DataComponentType.Damage] = damage;
        if (damage.Value >= maximum)
            player.Inventory.SetItem(slot, null);
        await player.SendInventorySlotAsync(slot);
    }
    protected internal virtual float AttackDamage => GetAttributeValue("minecraft:generic.attack_damage");

    /// <summary>Vanilla's <c>isAggressive</c>: the flag <see cref="SetAggressive"/> sets.</summary>
    internal bool IsAggressive => MobBitMask.HasFlag(MobBitmask.Agressive);

    internal void SetAggressive(bool aggressive)
    {
        if (MobBitMask.HasFlag(MobBitmask.Agressive) == aggressive)
            return;
        MobBitMask = aggressive ? MobBitMask | MobBitmask.Agressive : MobBitMask & ~MobBitmask.Agressive;
        SynchronizeMetadata();
    }

    /// <summary>
    /// Vanilla's <c>startUsingItem</c> and <c>stopUsingItem</c> as clients see them: the hand-active flag, which
    /// draws a bow or lowers a spear, and on starting, the flag naming the hand in use, set for
    /// <paramref name="offHand"/>. Stopping leaves the hand flag as it was, as vanilla's does.
    /// </summary>
    internal void SetHandActive(bool active, bool offHand = false)
    {
        var flags = LivingBitMask;
        if (active)
        {
            flags |= LivingBitMask.HandActive;
            flags = offHand ? flags | LivingBitMask.ActiveHand : flags & ~LivingBitMask.ActiveHand;
        }
        else
        {
            flags &= ~LivingBitMask.HandActive;
        }

        if (flags == LivingBitMask)
            return;

        LivingBitMask = flags;
        SynchronizeMetadata();
    }

    /// <summary>
    /// Vanilla's <c>Mob.chargeSpeedModifier</c>: how much faster than its rider's own pace the mob carries a rider
    /// charging with a spear.
    /// </summary>
    internal virtual float ChargeSpeedModifier => 1;

    /// <summary>
    /// Vanilla's <c>Mob.lookAt(entity, yMax, xMax)</c>: turns the mob itself, not its look control, toward the
    /// target's eyes by at most <paramref name="maxYaw"/> and <paramref name="maxPitch"/> degrees.
    /// </summary>
    internal void TurnTowards(IEntity target, float maxYaw, float maxPitch)
    {
        var dx = target.Position.X - Position.X;
        var dz = target.Position.Z - Position.Z;
        var dy = LookControl.EyePosition(target).Y - EyePosition.Y;
        var horizontal = Math.Sqrt(dx * dx + dz * dz);
        var wantedYaw = (float)(AI.JavaMath.Atan2(dz, dx) * LookControl.DegreesPerRadian) - 90.0f;
        var wantedPitch = (float)-(AI.JavaMath.Atan2(dy, horizontal) * LookControl.DegreesPerRadian);
        Pitch = LookControl.RotateTowards(Pitch, wantedPitch, maxPitch);
        Yaw = LookControl.RotateTowards(Yaw, wantedYaw, maxYaw);
    }

    /// <summary>
    /// Vanilla's <c>isWithinMeleeAttackRange</c>: whether the target is within the mob's reach, or, for a mob that
    /// fights with a spear, within the spear's and not too near for it.
    /// </summary>
    internal bool IsWithinMeleeRange(IEntity target)
    {
        var weapon = ActiveItemUse?.Item ?? GetEquipment(EquipmentSlot.MainHand);

        // A mob that only hits with its spear keeps the plain reach, or it could never hit a target next to it
        // (docs/known-gaps/mob-spear-hits.md).
        if (CanUseNonMeleeWeapon(weapon) && SpearReachOf(weapon) is SpearReach spear)
            return ReachesSideways(target, spear.Greatest) && !ReachesSideways(target, spear.Least);

        return ReachesSideways(target, MathF.Sqrt(2.04f) - 0.6f);
    }

    private bool ReachesSideways(IEntity target, float reach)
    {
        var bounds = Dimension.CreateBBFromPosition(Position);
        var widening = new VectorD(reach, 0, reach);
        var reached = new BoundingBox(bounds.Min - widening, bounds.Max + widening);
        return MobTerrain.Overlaps(reached, target.Dimension.CreateBBFromPosition(target.Position));
    }

    protected internal virtual async ValueTask PerformMeleeAttackAsync(IEntity target)
    {
        SwingForAttack(InteractionHand.MainHand);
        await HurtTargetAsync(target);
    }

    /// <summary>
    /// The attack of a brain's melee behaviour, which has already swung the arm. A species whose
    /// <see cref="PerformMeleeAttackAsync"/> swings for the goals that call it overrides this without the swing.
    /// </summary>
    internal virtual ValueTask PerformBrainMeleeAttackAsync(IEntity target) => PerformMeleeAttackAsync(target);

    /// <summary>
    /// Hits <paramref name="target"/> with the mob's attack damage, its effects and its weapon, without swinging the
    /// arm, for a species whose brain swings it.
    /// </summary>
    /// <returns>Whether the hit landed, absorption taking all of it included.</returns>
    private protected async ValueTask<bool> HurtTargetAsync(IEntity target)
    {
        var damage = AttackDamage;
        if (ActivePotionEffects.TryGetValue((int)PotionEffect.Strength - 1, out var stronger)) damage += 3 * (stronger.EffectData.Amplifier + 1);
        if (ActivePotionEffects.TryGetValue((int)PotionEffect.Weakness - 1, out var weaker)) damage = Math.Max(0, damage - 4 * (weaker.EffectData.Amplifier + 1));
        damage = ScaleForDifficulty(target, damage);

        var weapon = GetEquipment(EquipmentSlot.MainHand);
        damage += CombatEffects.DamageBonus(weapon, target);
        var health = target.Health;
        if (target is not Living living)
        {
            await target.DamageAsync(this, damage);
            return target.Health < health;
        }

        var result = new Living.HitResult();
        await living.DamageCombatAsync(this, damage, CombatDamageKind.Melee, weapon, result: result);
        if (living.Health < health)
            await CombatEffects.PostAttackAsync(this, living, weapon);

        return result.Accepted;
    }

    // Vanilla's Player.hurtServer: the difficulty scales what a mob deals to a player.
    private float ScaleForDifficulty(IEntity target, float damage)
    {
        if (target is not IPlayer)
            return damage;

        return Level.LevelData.Difficulty switch
        {
            Difficulty.Peaceful => 0,
            Difficulty.Easy => MathF.Min(damage / 2 + 1, damage),
            Difficulty.Hard => damage * 1.5f,
            _ => damage
        };
    }

    public override async ValueTask TickAsync()
    {
        ticking = true;
        try
        {
            await RunTickAsync();
        }
        finally
        {
            ticking = false;
            askedToForget = null;
        }
    }

    /// <summary>
    /// Whether the mob goes away on Peaceful before anything of its tick runs, as vanilla's despawn check does. The
    /// others go away within it.
    /// </summary>
    private protected virtual bool LeavesBeforeTick => false;

    /// <summary>Whether the mob goes away in its next tick because the level is on Peaceful.</summary>
    private protected bool LeavesOnPeaceful => Hostile
        && Level.LevelData.Difficulty == Difficulty.Peaceful
        && Level is not AbstractLevel { Generator: Obsidian.WorldData.Generators.MobTestGenerator };

    private async ValueTask RunTickAsync()
    {
        if (LeavesBeforeTick && !IsRemoved && LeavesOnPeaceful)
        {
            await RemoveAsync();
            return;
        }

        // Where the mob was as its tick began, vanilla's previous position, which turning the body compares with.
        // Getting off a mount resets it, so that doesn't count as moving.
        TickStartPosition = Position;

        // Vanilla's Entity.rideTick: a rider starts from rest, has an ordinary tick, travel included, and then goes back
        // to its seat.
        var isRideTick = Vehicle is not null;
        if (isRideTick)
            Motion = VectorD.Zero;

        TrackKnownSpeed();
        await base.TickAsync();
        if (IsRemoved)
            return;

        TickLeash();
        if (!UsesAi)
        {
            SendEquipmentChanges();
            return;
        }

        InitializeAi();
        if (!aiHooksRun)
        {
            aiHooksRun = true;
            await RunAiHooksAsync();
            if (IsRemoved)
                return;
        }

        AiTick++;
        if (AiTick == 1)
            SettleInBed();

        PreviousHeadYaw = LookControl.HeadYaw;
        PreviousPitch = Pitch;
        visibility.Clear();
        if (LeavesOnPeaceful)
        {
            await RemoveAsync();
            return;
        }
        if (Alive)
        {
            var nearest = Level is AbstractLevel despawnLevel
                ? Math.Min(despawnLevel.NearestPlayerDistanceSquared(Position), float.MaxValue)
                : (double)float.MaxValue;
            if (ShouldDespawn(nearest))
            {
                await RemoveAsync();
                return;
            }
        }
        if (!Alive)
        {
            await TickDeathAsync();
            if (IsRemoved) return;
            if (++deathTicks >= DeathDuration)
            {
                if (!ExperienceConsumed && AiTick - lastPlayerHurtTick <= 120
                    && Level.LevelData.GetBooleanRule("mob_drops"))
                {
                    Level.SpawnExperienceOrbs(Position, (short)GetExperienceReward());
                }

                // Vanilla's tickDeath: the clients' poof of smoke, then the removal.
                SendEntityEvent(60);
                await RemoveAsync();
            }

            // Vanilla's aiStep still runs for a dead mob that isn't removed yet, and with it the species' steps after
            // it, such as an animal's love countdown.
            if (!IsRemoved)
            {
                SendEquipmentChanges();
                WakeIfUnableToSleep();
                if (MovesWhenDead)
                    MoveCorpse();

                await AfterTravelAsync();
            }

            return;
        }

        if (Level is AbstractLevel { Generator: Obsidian.WorldData.Generators.MobTestGenerator } &&
            UnmodeledData.TryGetBool("ObsidianTestDisplay", out var display) && display)
        {
            Motion = VectorD.Zero;
            SendEquipmentChanges();
            return;
        }
        OnTickStarted();
        await TickSuffocationAsync();
        if (!Alive || IsRemoved)
            return;

        TickAmbientSound();
        UpdateWanderIdleness();
        await TickMobAsync();
        if (IsRemoved || TickEndedEarly)
            return;
        await TickEnvironmentAsync();
        if (!Alive)
            return;

        await TickItemUseAsync();
        if (!Alive || IsRemoved)
            return;

        SendEquipmentChanges();
        WakeIfUnableToSleep();
        await PickupEquipmentAsync();
        SettleSlowMotion();

        // Like vanilla's Mob.isEffectiveAi, NoAI skips the whole AI step: goals, navigation and controls, and the
        // mob's own travel below. Vanilla's setNoAi stops nothing; Obsidian stops the goals that ran, a replacement
        // selector's too, so none is left running without its Stop.
        var aiEnabled = AiEnabled;
        if (!aiEnabled)
        {
            CancelGoalsDroppingTarget(goals);
            CancelGoalsDroppingTarget(TargetGoals);
            CancelGoalsDroppingTarget(ActionGoals);
            NavigationBackend.Stop();
            MoveControl.Stop();
        }
        else if (Immobile)
        {
            // LivingEntity.aiStep: an immobile mob skips its AI step, and its input and jump stop.
            MoveControl.ClearInput();
            JumpControl.Cancel();
        }
        else if (ControllingPassenger is not IPlayer)
        {
            // Vanilla's isEffectiveAi is false while a player steers the mob, whose client then moves it: the server
            // runs none of the AI step, and goals that were running stay so until it runs again.
            // Mob.serverAiStep increments even persistent mobs, immediately before sensing and goals.
            NoActionTime++;
            var updateSelection = AiTick <= 1 || (AiTick + EntityId) % 2 == 0;
            // The clears the goals' stops asked for run after each selector, so the action goals see the target
            // goals' as vanilla's do.
            if (CanUpdateTargetGoals)
                await TargetGoals.TickAsync(updateSelection);
            else
                CancelGoalsDroppingTarget(TargetGoals);

            await ApplyRequestedClearAsync();
            if (GoalController is GoalSelector selector)
                await selector.TickAsync(updateSelection);

            await ApplyRequestedClearAsync();
            var navigator = NavigationBackend;
            try
            {
                if (ControlsRun)
                    navigator.Tick();
            }
            finally
            {
                navigator.CompleteTick();
            }
            if (!await TickBrainAsync())
                return;

            TickSpeciesAi();
            if (ControlsRun)
            {
                MoveControl.Tick();
                TickLook();
            }
        }

        if (AiTick % 5 == 0)
            UpdateRidingControls();

        TickRidden();

        var oldPosition = Position;
        var oldMovementFlags = MovementFlags;

        // It gets off a vehicle that's gone or elsewhere, as players' vehicles don't check their passengers.
        if (Vehicle is Entity vehicle && (!vehicle.IsActive || vehicle.Level != Level))
            LeaveVehicle();

        var clientMob = this.Vehicle is null ? this as PluginMob : null;
        var clientControlled = clientMob is not null && clientMob.ClientControl.ControlledBy(clientMob.Rider);
        var clientMove = clientControlled ? clientMob!.ClientControl.AcceptedMove : null;
        // Like vanilla's LivingEntity.aiStep, a mob without AI travels only while a player steers it.
        var travels = !clientControlled && (aiEnabled || SteeringPlayer is not null);
        var movedFromLava = !IsFireImmune && InLava;
        var position = travels ? Travel() : Position;
        LastPosition = oldPosition;
        bool movementAccepted;
        if (clientControlled)
        {
            movementAccepted = clientMove is null || clientMob!.ApplyClientMovement(clientMove);
            if (clientMove is null)
                BoundingBox = Dimension.CreateBBFromPosition(Position);
        }
        else
        {
            movementAccepted = Level is not AbstractLevel level || level.TryMoveEntity(this, oldPosition, position);
            if (movementAccepted)
            {
                Position = position;
                BoundingBox = Dimension.CreateBBFromPosition(position);
            }
            else
            {
                Motion = VectorD.Zero;
                NavigationBackend.Stop();
            }
        }

        // A mob whose move the level refused stays where it was, and burns there if that is in lava.
        if (!IsRemoved)
            await BurnInLavaAsync(movedFromLava);

        // Vanilla refreshes frost after travel, so this tick's freeze penalty applies to the next control tick.
        if (movementAccepted && usesBaseMovementSpeed)
            UpdateFrostMovementModifier();

        // LivingEntity.aiStep pushes after the move, before a species finishes its own step after it.
        if (movementAccepted && !IsRemoved)
            PushEntities();

        // Species finish their movement step even if the level rejects the new position.
        if (!IsRemoved)
        {
            await AfterTravelAsync();
            if (!IsRemoved)
                await AfterPushAsync();
        }
        if (!movementAccepted || IsRemoved)
            return;

        // Taking its own seat moves the players that ride it too.
        var takesSeat = isRideTick && Vehicle is not null;
        if (!takesSeat)
            PositionPlayers();

        TickBodyRotation();
        if (IsAsleep)
            Pitch = 0;

        if (takesSeat)
        {
            ReturnToSeat();
            fallDistance = 0;
            ResetFallDistance();
        }

        // Vanilla's Entity.move: what rides something makes no step or swim events of its own.
        if (Vehicle is null && Level is AbstractLevel events)
            await events.EmitMovementGameEventsAsync(this, oldPosition, oldMovementFlags);

        SynchronizeMovement(oldPosition);
    }

    /// <summary>
    /// Vanilla's <c>isPushable</c> for a mob that others push apart. Only a species that says so is: a horse, while no
    /// one rides it. LivingEntity's own rule, that a mob is pushable where entities tick, isn't followed yet (see
    /// docs/known-gaps/camels.md).
    /// </summary>
    internal virtual bool IsPushable => false;

    /// <summary>
    /// Whether the mob may ever be pushable (<see cref="IsPushable"/>), which its level counts so that the push step
    /// costs nothing where no mob may be pushed. Fixed for the mob's type.
    /// </summary>
    internal virtual bool MayBePushed => false;

    // The pushable entities one push step finds, reused by each step on the thread.
    [ThreadStatic]
    private static List<Entity>? pushCandidates;

    // LivingEntity.pushEntities, after the mob's move: each pushable mob whose box meets the mob's, and each player
    // when the mob itself is pushable, unless they ride the same vehicle, are pushed apart with the mob
    // (Entity.push(Entity)), as vanilla's pushableBy selector finds them. A push only moves mobs, so a mob that isn't
    // pushable looks only for pushable mobs, and none when its level has none.
    private void PushEntities()
    {
        if (Level is not AbstractLevel level)
            return;

        var pushable = IsPushable;
        if (!pushable && !level.EntityGrid.HasPushables)
            return;

        var bounds = BoundingBox;
        var candidates = pushCandidates ??= [];
        try
        {
            if (pushable)
                AddTouchingPlayers(level, bounds, candidates);
            level.EntityGrid.PushablesTouching(bounds, this, candidates);
            if (candidates.Count == 0)
                return;

            // EntitySelector.pushableBy's team rules, from the server's scoreboard, when it has teams.
            var teams = level.OwningServer?.ScoreboardManager.DefaultScoreboard is Scoreboard { HasTeams: true } board
                ? board
                : null;
            var team = teams?.TeamOf(ScoreHolderArgument.NameOf(this));
            var rule = team?.CollisionRule ?? CollisionRule.Always;
            if (rule == CollisionRule.Never)
                return;

            foreach (var other in candidates)
            {
                // A sleeping player ignores the push (LivingEntity.push).
                if (other is PlayerBase { Sleeping: true } || ReferenceEquals(other.RootVehicle, RootVehicle))
                    continue;
                if (teams is null || TeamsAllowPush(teams, team, rule, other))
                    PushApart(other);
            }
        }
        finally
        {
            candidates.Clear();
        }
    }

    // EntitySelector.pushableBy for another entity's team: no push when its rule is never, nor between teammates when
    // either rule is pushOwnTeam, nor between other teams when either rule is pushOtherTeams.
    private protected static bool TeamsAllowPush(Scoreboard teams, Team? team, CollisionRule rule, Entity other)
    {
        var otherTeam = teams.TeamOf(ScoreHolderArgument.NameOf(other));
        var otherRule = otherTeam?.CollisionRule ?? CollisionRule.Always;
        if (otherRule == CollisionRule.Never)
            return false;

        var sameTeam = team is not null && ReferenceEquals(team, otherTeam);
        if ((rule == CollisionRule.PushOwnTeam || otherRule == CollisionRule.PushOwnTeam) && sameTeam)
            return false;

        return rule != CollisionRule.PushOtherTeams && otherRule != CollisionRule.PushOtherTeams || sameTeam;
    }

    // The living, non-spectating players whose boxes meet the mob's, which push a pushable mob back.
    private protected void AddTouchingPlayers(AbstractLevel level, BoundingBox bounds, List<Entity> found)
    {
        var reach = (float)(bounds.Max - bounds.Min).Magnitude + 4;
        foreach (var player in level.GetPlayersInRange(Position, reach))
        {
            if (player is not Entity { CurrentBox: var box } entity || !player.Alive
                || player.GameMode == GameMode.Spectator)
            {
                continue;
            }

            if (box.Min.X < bounds.Max.X && box.Max.X > bounds.Min.X && box.Min.Y < bounds.Max.Y
                && box.Max.Y > bounds.Min.Y && box.Min.Z < bounds.Max.Z && box.Max.Z > bounds.Min.Z)
            {
                found.Add(entity);
            }
        }
    }

    // Entity.push(Entity), as the other entity takes this mob's push: both move apart along the axis they're furthest
    // apart on, by up to 0.05 a tick, unless ridden or unpushable.
    private void PushApart(Entity other)
    {
        var dx = Position.X - other.Position.X;
        var dz = Position.Z - other.Position.Z;
        var furthest = Math.Max(Math.Abs(dx), Math.Abs(dz));
        if (furthest < 0.01f)
            return;

        furthest = Math.Sqrt(furthest);
        dx /= furthest;
        dz /= furthest;
        var scale = Math.Min(1.0, 1.0 / furthest);
        dx *= scale;
        dz *= scale;
        dx *= 0.05f;
        dz *= 0.05f;
        if (other is Mob mob && mob.Passengers.Count == 0 && mob.IsPushable)
            mob.Motion += new VectorD(-dx, 0, -dz);
        if (Passengers.Count == 0 && IsPushable)
            Motion += new VectorD(dx, 0, dz);
    }

    // LivingEntity.aiStep, before the mob thinks: what's left of a move slower than 0.003 a tick on an axis stops.
    private void SettleSlowMotion()
    {
        var x = Math.Abs(Motion.X) < 0.003 ? 0 : Motion.X;
        var y = Math.Abs(Motion.Y) < 0.003 ? 0 : Motion.Y;
        var z = Math.Abs(Motion.Z) < 0.003 ? 0 : Motion.Z;
        Motion = new VectorD(x, y, z);
    }

    /// <summary>Vanilla's <c>isImmobile</c> for a living mob, which then skips its AI step.</summary>
    private protected virtual bool Immobile => false;

    /// <summary>
    /// Updates species state that takes effect after the mob's movement step, as vanilla's species' <c>aiStep</c>
    /// overrides do after <c>LivingEntity.aiStep</c>: after travel and pushing, whether or not the level took the move.
    /// It runs for a dead mob too, until it's removed, and never for one removed during the tick.
    /// </summary>
    private protected virtual ValueTask AfterTravelAsync() => default;

    /// <summary>
    /// What a species does to those it touches, where vanilla's overrides <c>doPush</c>. It comes after
    /// <see cref="AfterTravelAsync"/>, which holds steps vanilla takes while the mob still moves.
    /// </summary>
    private protected virtual ValueTask AfterPushAsync() => default;

    /// <summary>
    /// The species' step at the start of a living mob's tick, before its ambient sound draws, where vanilla's
    /// <c>Entity.baseTick</c> looks for water.
    /// </summary>
    private protected virtual void OnTickStarted() { }

    /// <summary>
    /// Whether attackers may see the mob as an enemy (vanilla's <c>canBeSeenAsEnemy</c>); they drop it while not.
    /// </summary>
    internal virtual bool CanBeSeenAsEnemy => true;

    /// <summary>Updates species AI state after navigation and before the movement controls.</summary>
    private protected virtual void TickSpeciesAi() { }

    // Vanilla's customServerAiStep, where a brain mob ticks its brain and then picks its activity: after navigation,
    // before the controls. A mob without a brain still expires the memories plugins registered on it. The brain's
    // changes of target run their event within its tick, under no lock. False when the brain stopped because the mob
    // no longer runs its AI in the level (see CanGoOnIn): the rest of the AI tick must then leave it alone.
    private async ValueTask<bool> TickBrainAsync()
    {
        if (Brain is MobBrain brain && BrainRuns)
        {
            if (!await brain.TickAsync(Level.LevelData.GameTime))
                return false;

            UpdateBrainActivity(brain);
            if (Level is AbstractLevel level && !await brain.RunDeferredAsync(level))
                return false;
        }
        else if (!MemoryStore.IsEmpty)
        {
            MemoryStore.Tick();
        }

        return true;
    }

    /// <summary>
    /// Whether the mob may go on with an AI tick it began in <paramref name="level"/> after awaiting work a plugin may
    /// have run in: it's alive, still among that level's entities, and still has its AI.
    /// </summary>
    internal bool CanGoOnIn(ILevel level) => AiEnabled && IsResidentIn(level);

    /// <summary>
    /// Whether the mob's brain ticks this AI step. A species whose brain runs only at some ages, as vanilla's happy
    /// ghast runs its brain only as a baby, keeps it while it doesn't, and its memories still expire, so a plugin's
    /// timed memory on the mob runs out.
    /// </summary>
    private protected virtual bool BrainRuns => true;

    /// <summary>
    /// The species' activity choice right after its brain ticks, as each brain mob's <c>customServerAiStep</c> makes
    /// it (the tadpole's <c>TadpoleAi.updateActivity</c>, for one).
    /// </summary>
    private protected virtual void UpdateBrainActivity(MobBrain brain)
    {
    }

    /// <summary>
    /// Whether the mob's navigation, move and look controls tick this AI step. A creaking that can't move keeps their
    /// requests, and they go on once it can.
    /// </summary>
    private protected virtual bool ControlsRun => true;

    /// <summary>Whether nothing knocks the mob back now, as a creaking that can't move.</summary>
    internal virtual bool RefusesKnockback => false;

    /// <summary>The look control's step after the move control's, as vanilla's <c>lookControl.tick()</c>.</summary>
    private protected virtual void TickLook() => LookControl.Tick();

    // LivingEntity.tick turns the head and body after the move; a mob counts as moving past 0.0005 blocks across.
    private void TickBodyRotation()
    {
        if (!TurnsBody)
            return;

        var moved = TickMovement;
        LookControl.TickBody(moved.X * moved.X + moved.Z * moved.Z > 2.5000003E-7F);
    }

    /// <summary>
    /// Whether the mob's body turns after its move this tick, as a species' own body rotation control decides it
    /// (vanilla's camel keeps its body still while it sits or changes pose).
    /// </summary>
    private protected virtual bool TurnsBody => true;

    private void SynchronizeMovement(VectorD oldPosition)
    {
        if (!hasSentPosition)
        {
            lastSentPosition = oldPosition;
            hasSentPosition = true;
        }

        var isDue = ++movementSyncTicks % MovementUpdateInterval == 0;
        if (!isDue && !needsMovementSync)
            return;

        needsMovementSync = false;

        var delta = MoveDelta(lastSentPosition, Position);
        var moved = delta.X != 0 || delta.Y != 0 || delta.Z != 0;
        // Like vanilla's ServerEntity, compared as sent: in 256ths of a turn.
        var rotated = (Angle)Yaw != lastSentYaw || (Angle)Pitch != lastSentPitch;
        if (moved)
        {
            if (delta.X is < short.MinValue or > short.MaxValue || delta.Y is < short.MinValue or > short.MaxValue || delta.Z is < short.MinValue or > short.MaxValue)
            {
                PacketBroadcaster.BroadcastToLevelInRange(Level, Position, new EntityPositionSyncPacket
                {
                    EntityId = EntityId, Position = Position, Yaw = Yaw, Pitch = Pitch,
                    OnGround = MovementFlags.HasFlag(MovementFlags.OnGround)
                }, EntityId);
                lastSentPosition = Position;
            }
            else
            {
                PacketBroadcaster.BroadcastToLevelInRange(Level, Position, new MoveEntityPosRotPacket
                {
                    EntityId = EntityId, Delta = delta, Yaw = Yaw, Pitch = Pitch,
                    OnGround = MovementFlags.HasFlag(MovementFlags.OnGround)
                }, EntityId);
                lastSentPosition = Position;
            }
        }
        else if (rotated)
        {
            PacketBroadcaster.BroadcastToLevelInRange(Level, Position, new MoveEntityRotPacket
            {
                EntityId = EntityId, Yaw = Yaw, Pitch = Pitch,
                OnGround = MovementFlags.HasFlag(MovementFlags.OnGround)
            }, EntityId);
        }

        lastSentYaw = Yaw;
        lastSentPitch = Pitch;
        if ((Angle)LookControl.HeadYaw != lastSentHeadYaw)
        {
            SetHeadRotation(LookControl.HeadYaw);
            lastSentHeadYaw = LookControl.HeadYaw;
        }
    }

    internal bool CanSee(IEntity entity)
    {
        if (entity.Level != Level)
            return false;
        if (!visibility.TryGetValue(entity.EntityId, out var visible))
        {
            visible = Terrain.HasLineOfSight(EyePosition, entity.Position + new VectorD(0,
                entity is Mob other ? other.CurrentEyeHeight : entity.Dimension.Height * 0.85f, 0));
            visibility[entity.EntityId] = visible;
        }
        return visible;
    }

    internal virtual bool IsValidTarget(IEntity entity) => entity.Level == Level && entity.Health > 0 &&
        !ReferenceEquals(entity, this) && (entity is not Mob other || !other.IsRemoved && other.CanBeSeenAsEnemy) &&
        (entity is not IPlayer player || player.GameMode is not GameMode.Creative and not GameMode.Spectator);

    // Call after the destination has been checked and the entity moved between region collections.
    internal void CompleteTeleport(VectorD position)
    {
        Position = LastPosition = position;
        BoundingBox = Dimension.CreateBBFromPosition(position);
        Motion = VectorD.Zero;
        fallDistance = 0;
        MovementFlags = MovementFlags.OnGround;
        NavigationBackend.Stop();
        SynchronizeTeleport();
    }

    internal void SynchronizeTeleport()
    {
        lastSentPosition = Position;
        hasSentPosition = true;
        lastSentYaw = Yaw;
        lastSentPitch = Pitch;
        PacketBroadcaster.QueuePacketToLevelInRange(Level, Position, new TeleportEntityPacket
        { EntityId = EntityId, Position = Position, Delta = Motion, Yaw = Yaw, Pitch = Pitch,
            OnGround = MovementFlags.HasFlag(MovementFlags.OnGround) }, EntityId);
    }

    internal void SynchronizeMetadata() => PacketBroadcaster.QueuePacketToLevelInRange(Level, Position,
        new SetEntityDataPacket { EntityId = EntityId, Entity = this }, EntityId);

    public override async ValueTask DamageAsync(IEntity source, float amount = 1)
    {
        using (EnterDispatched(HandOffTo.Damage))
            await ApplyDamageAsync(source, amount, true);
    }

    // Like DamageAsync, these deal damage outright, as no hit.
    internal async ValueTask DamageEnvironmentAsync(float amount)
    {
        using (BeginHit(null))
            await ApplyDamageAsync(this, amount, false);
    }

    internal async ValueTask DamageMagicAsync(IEntity source, float amount, bool ignoreHurtCooldown = false)
    {
        using (BeginHit(null))
            await ApplyDamageAsync(source, amount, false, ignoreHurtCooldown);
    }
    protected virtual bool CanTakeDamage(IEntity? source) => true;

    /// <summary>
    /// Lets a mob change damage it's about to take, after its immunities: the amount it takes, or null for none.
    /// </summary>
    /// <param name="hit">
    /// The hit <see cref="Living.DamageCombatAsync"/> is dealing, captured when this one began; null for damage dealt
    /// outright.
    /// </param>
    private protected virtual ValueTask<float?> FilterIncomingDamageAsync(
        IEntity source,
        float amount,
        CombatDamageKind kind,
        IncomingHit? hit) => ValueTask.FromResult<float?>(amount);

    /// <summary>
    /// Called once a hit the mob took has committed (see <see cref="Living.TryCommitDamage"/>), before its effects and
    /// any death it causes: a hit that a hook cancelled, or that the mob travelled away from, never gets here.
    /// </summary>
    private protected virtual void OnDamageCommitted(IEntity source, CombatDamageKind kind, IncomingHit? hit)
    {
    }

    /// <summary>
    /// The species' reduction of a hit's damage before the hurt cooldown, as vanilla's overrides of <c>hurtServer</c>
    /// make it: the damage it takes, which may be zero.
    /// </summary>
    /// <param name="amount">The hit's damage, more than zero.</param>
    private protected virtual float ReduceIncomingDamage(float amount) => amount;

    /// <summary>
    /// The species' step as a hit's damage is taken, as vanilla's overrides of <c>actuallyHurt</c> act: once the hit
    /// has committed, before its knockback, the attacker's memory and the hurt sound.
    /// </summary>
    /// <param name="attacker">The entity responsible for the hit, if any.</param>
    /// <param name="damageType">The hit's damage type identifier.</param>
    private protected virtual void OnActuallyHurt(IEntity? attacker, string damageType)
    {
    }

    /// <summary>
    /// The player who hurt the mob in the last 100 ticks, like vanilla's <c>lastHurtByPlayer</c>, which loot tables'
    /// <c>killed_by_player</c> conditions test.
    /// </summary>
    internal IPlayer? RecentPlayerAttacker => AiTick - lastPlayerHurtTick <= 100 ? lastHurtByPlayer : null;

    private protected virtual bool TryAbsorbDamage(float amount, CombatDamageKind kind) => false;

    // Fire doesn't hurt the mob: it's immune, or has Fire Resistance.
    private bool FireProof => IsFireImmune || HasPotionEffect((int)PotionEffect.FireResistance - 1);

    private async ValueTask ApplyDamageAsync(IEntity source, float amount, bool applyArmor, bool ignoreHurtCooldown = false)
    {
        var hit = Incoming;
        var level = Level;
        await TakeHitAsync(source, amount, applyArmor, ignoreHurtCooldown);

        // Outright damage of nothing is no hit by the damage API's promise. A projectile that deals none still is one.
        var isHit = float.IsFinite(amount) && (amount > 0 || hit is not null);
        if (!isHit)
            return;

        // A plugin's hook may have suspended the hit while either of them travelled: it means nothing where they are now.
        if (!ReferenceEquals(Level, level) || source.Level != level)
            return;

        var attacker = hit is IncomingHit scoped ? scoped.Attacker : source;
        await OnHurtReturnedAsync(ReferenceEquals(attacker, this) ? null : attacker, hit?.DirectSource, level);
    }

    private async ValueTask TakeHitAsync(IEntity source, float amount, bool applyArmor, bool ignoreHurtCooldown)
    {
        // This hit's own scoped attacker, kind and weapon, read once: another hit on the mob may overlap this one's
        // awaits.
        var hit = Incoming;
        var attacker = hit is IncomingHit scoped ? scoped.Attacker : source;
        var kind = hit?.Kind ?? (applyArmor ? CombatDamageKind.Melee : CombatDamageKind.Magic);
        applyArmor &= kind is CombatDamageKind.Melee or CombatDamageKind.Projectile or CombatDamageKind.Explosion
            or CombatDamageKind.FireContact or CombatDamageKind.Campfire or CombatDamageKind.HotFloor
            or CombatDamageKind.Cactus or CombatDamageKind.SweetBerryBush
            or CombatDamageKind.Lightning or CombatDamageKind.Thorns or CombatDamageKind.FallingStalactite;
        if (!UsesAi)
        {
            await DamageOutrightAsync(source, amount);
            return;
        }

        // The level the hit is dealt in: it lands there or nowhere, as the mob may travel while a hook suspends it.
        var level = Level;

        // A call the damage API promises does nothing is no hit, so nobody is hurt in return for it; neither is a hit on
        // a mob that is no longer in its level, such as one whose chunk unloaded.
        var inLevel = level is not AbstractLevel owned || ReferenceEquals(Grid, owned.EntityGrid);
        if (!IsRemoved && Alive && inLevel && source.Level == level && float.IsFinite(amount) && amount > 0)
            await OnHurtAttemptedAsync(source);

        OnHurtAttempted(ReferenceEquals(attacker, this) ? null : attacker, amount);

        if (IsRemoved || !Alive || source.Level != level || !float.IsFinite(amount) || amount <= 0
            || kind != CombatDamageKind.Void && !CanTakeDamage(attacker))
        {
            return;
        }
        var fire = kind is CombatDamageKind.Fire or CombatDamageKind.FireContact
            or CombatDamageKind.Campfire or CombatDamageKind.HotFloor;
        if (fire && FireProof)
            return;

        // The damage type as the hit arrives, as vanilla's damage source fixes it: a plugin's hook may move the mob
        // out of lava before the hit commits.
        var damageType = DamageTypeIdentifier(kind, attacker, hit?.DirectSource);
        if (await FilterIncomingDamageAsync(source, amount, kind, hit) is not float filtered)
            return;

        amount = filtered;
        if (!float.IsFinite(amount) || amount <= 0 || IsRemoved || !Alive)
            return;

        // The species' own reduction, as vanilla's overrides of hurtServer make before the hurt cooldown. A hit it
        // leaves nothing of still goes through the cooldown and commits, as vanilla's actuallyHurt then runs with no
        // damage.
        amount = Math.Max(ReduceIncomingDamage(amount), 0);

        // A plugin's hook may have suspended the hit while the mob travelled: then it changes nothing.
        if (!IsStillHitIn(level, source))
            return;

        // Vanilla's hurtServer wakes a sleeper once nothing refuses the hit, even one the cooldown takes all of.
        if (IsAsleep)
            StopSleeping();

        // A first look at the hurt cooldown, which skips a hit it takes all of before anything wears; the commit
        // decides (see Settle).
        // LivingEntity.hurtServer resets idleness before the invulnerability-window test.
        NoActionTime = 0;
        var incoming = amount;
        var recentlyHurt = !ignoreHurtCooldown && AiTick - lastDamageTick < 10;
        if (recentlyHurt)
        {
            if (amount <= lastDamage)
                return;
            amount -= lastDamage;
        }

        // Like vanilla, wolf armour takes the hit, or worn armour wears, before protection reduces what's left, so
        // these come before the commit; the rest of the hit follows it.
        var absorbedByEquipment = TryAbsorbDamage(amount, kind);
        if (absorbedByEquipment) amount = 0;
        var armor = 0f;
        var toughness = 0f;
        if (applyArmor && !absorbedByEquipment)
        {
            // Vanilla's getArmorValue floors the armour attribute, worn armour included.
            armor = (float)Math.Floor(GetAttributeValueDouble("minecraft:generic.armor") + EquipmentArmor);
            toughness = GetAttributeValue("minecraft:generic.armor_toughness") + EquipmentToughness;

            // Vanilla's hurtArmor wears nothing for a hit that does no damage, such as one a species reduced to zero,
            // and wears by what the cooldown lets through (LivingEntity.doHurtEquipment).
            if (amount > 0 && BodyArmorWears)
                DamageEquipment(EquipmentSlot.Body, Math.Max(1, (int)(amount / 4)));
        }

        var absorbed = 0f;

        // Read here, after the last await, as the commit runs under the transfer lock, where no plugin code may run, and
        // a plugin's mob may override IsFireImmune.
        var fireImmune = fire && IsFireImmune;

        // The hit as it commits: the mob may have become fire-proof while a hook held the hit, and another hit may
        // have landed meanwhile, or beside it on another thread, which the cooldown then counts first.
        float? Settle()
        {
            if (fire && (fireImmune || HasPotionEffect((int)PotionEffect.FireResistance - 1)))
                return null;

            recentlyHurt = !ignoreHurtCooldown && AiTick - lastDamageTick < 10;
            if (recentlyHurt && incoming <= lastDamage)
                return null;

            var taken = recentlyHurt ? incoming - lastDamage : incoming;
            if (absorbedByEquipment)
                taken = 0;
            else if (applyArmor)
            {
                taken = CombatItems.ReduceArmor(taken, armor, toughness,
                    1 - 0.15f * CombatItems.EnchantmentLevel(hit?.Weapon, EnchantmentsRegistry.Breach));
            }
            taken = CombatEffects.Protect(this, taken, kind);
            absorbed = Math.Min(AbsorptionHealth, taken);
            AbsorptionHealth -= absorbed;
            lastDamage = incoming;
            if (!recentlyHurt)
            {
                lastDamageTick = AiTick;
                hurtTimeTick = AiTick;
            }
            amount = taken - absorbed;

            // Recorded here, under the lock: of hits that overlap, another may reach the death first.
            if (amount > 0 && Health - amount <= 0)
                diedOfFollowUp = recentlyHurt;

            return amount;
        }

        VectorD? knockbackDirection = !ignoreHurtCooldown && kind != CombatDamageKind.SonicBoom && attacker is not null
            ? Position - attacker.Position
            : null;
        var previousHealth = Health;
        if (!TryCommitDamage(level, source, Settle, out var healthTaken))
            return;

        OnActuallyHurt(attacker, damageType);
        var rerollOverlap = kind == CombatDamageKind.Melee && !ReferenceEquals(attacker, this);
        if (!recentlyHurt && knockbackDirection is VectorD direction
            && KnockbackFrom(direction, rerollOverlap) is VectorD motion)
        {
            Motion = motion;
        }

        // Vanilla's hurtServer marks the velocity for a hit that isn't cut short by the cooldown, knockback or not,
        // except a drowning one (the damage type tag no_impact).
        if (!recentlyHurt && damageType != "minecraft:drown")
            VelocityMarked = true;

        AcceptedDamageCount++;
        if (hit?.Result is HitResult result)
            result.Accepted = true;
        recentDamageKind = kind;
        recentDamageType = damageType;
        var damageSource = new Obsidian.API.Entities.DamageSource(damageType, attacker, hit?.DirectSource ?? attacker);
        recentDamageSource = damageSource;
        recentDamageTick = Level.LevelData.GameTime;
        if (source is IPlayer player)
        {
            lastPlayerHurtTick = AiTick;
            lastHurtByPlayer = player;
        }
        if (attacker is not null && !ReferenceEquals(attacker, this))
        {
            LastAttacker = attacker;
            LastHurtTick = AiTick;
        }
        if (hit is not null)
            LastDamageKind = kind;
        OnDamageCommitted(source, kind, hit);

        // Vanilla's hurtServer shows clients every full hit, absorbed or not, and no hit cut short by the cooldown.
        var showsHit = !recentlyHurt || !ShowsFullHitsOnly;
        if (healthTaken)
            await ShowDamageAsync(level, source, animated: showsHit);
        else if (showsHit && ShowsFullHitsOnly)
            SendHurtAnimation(level, source);

        if (attacker is not null && !ReferenceEquals(attacker, this))
            await OnAttackedByAsync(attacker);

        if (!recentlyHurt)
            SendDamageEvent(level, damageSource, kind);

        if (source is IPlayer attackingPlayer && Health < previousHealth)
        {
            attackingPlayer.Statistics.Increment("minecraft:damage_dealt",
                (int)Math.Clamp(Math.Floor(Math.Min(previousHealth, amount) * 10 + 0.5), 0, int.MaxValue));
        }

        // Vanilla's LivingEntity.hurtServer plays the sound, and the species reacts after it.
        if (Alive && !absorbedByEquipment && showsHit)
            PlayMobSound("hurt");
        await OnHurtAsync(source);
        SynchronizeMetadata();
        if (!Alive)
        {
            // The death keeps the hit, through KillAsync, which plugins may override.
            using (HandOff(hit, HandOffTo.Death, followUp: diedOfFollowUp))
                await KillAsync(source);
        }

        OnHurtFinished(damageSource);
    }

    // Vanilla's hurtServer tells clients what hurt a mob for every full hit, a lethal or absorbed one included, before
    // its sound. As in its sources without an entity, a mob hurting itself names no cause, and neither does a
    // projectile nobody shot, which arrives here as its own attacker. A falling block is its own cause.
    private void SendDamageEvent(ILevel level, Obsidian.API.Entities.DamageSource source, CombatDamageKind kind)
    {
        var ownerless = kind == CombatDamageKind.Projectile && source.Attacker is not Living
            && ReferenceEquals(source.Attacker, source.DirectEntity);
        PacketBroadcaster.QueuePacketToLevelInRange(level, Position, new DamageEventPacket(
            EntityId,
            source.Type,
            ownerless ? null : IdOf(source.Attacker),
            IdOf(source.DirectEntity),
            sourcePosition: null));

        int? IdOf(IEntity? entity) => ReferenceEquals(entity, this) ? null : entity?.EntityId;
    }

    // The motion a committed hit knocks the mob back with, or null for none.
    private VectorD? KnockbackFrom(VectorD direction, bool rerollOverlap)
    {
        var overlapRandom = rerollOverlap ? Random : null;
        // AI species can write a saved legacy key even when the canonical key also exists.
        return CombatEffects.KnockbackMotion(this, direction, 0.4f,
            resistanceAttribute: "minecraft:generic.knockback_resistance", overlapRandom: overlapRandom);
    }

    public override async ValueTask RemoveAsync()
    {
        EjectPassengers(setDownPlayers: false);
        LeaveVehicle();
        GiveUpBed();
        IsRemoved = true;
        CancelGoalsDroppingTarget(goals);
        CancelGoalsDroppingTarget(TargetGoals);
        EndNavigation();
        await base.RemoveAsync();
    }

    /// <summary>Ends the navigation of a mob that's being removed, which drops its path.</summary>
    private protected virtual void EndNavigation() => NavigationBackend.Reset();

    protected virtual ValueTask OnDeathAsync(IEntity source) => default;
    protected virtual int GetExperienceReward() => 0;

    /// <summary>
    /// Whether a sculk catalyst took this mob's experience when it died, so it drops none (vanilla's
    /// <c>wasExperienceConsumed</c>).
    /// </summary>
    internal bool ExperienceConsumed { get; private set; }

    internal void SendEntityEvent(byte entityEvent) => PacketBroadcaster.QueuePacketToLevelInRange(Level, Position,
        new EntityEventPacket { EntityId = EntityId, Event = entityEvent }, EntityId);

    /// <summary>
    /// Kills the mob: outright, in no hit's scope, or for the hit that caused its death, which hands itself to this
    /// (see <see cref="Living.EnterDispatched"/>), and its death and loot keep that hit.
    /// </summary>
    public override async ValueTask KillAsync(IEntity source)
    {
        using (EnterDispatched(HandOffTo.Death))
            await DieAsync(source, IsKilledByFollowUp);
    }

    private async ValueTask DieAsync(IEntity source, bool followUp)
    {
        if (!UsesAi)
        {
            await base.KillAsync(source);
            return;
        }
        if (Interlocked.Exchange(ref deathStarted, 1) != 0)
            return;

        // Vanilla's kill is a hit that takes all the mob's health, with a hit's game events. After a lethal hit there's
        // no health left to take, and the hit queued both events before this. Vanilla's dragon overrides kill, and its
        // death at the podium isn't a hit either.
        var events = Health > 0 && this is not EnderDragon ? Level as AbstractLevel : null;
        Health = 0;
        events?.EmitGameEvent(MobGameEvent.EntityDamage, Position, this);

        // The voice, the kill's credit, the death's game event, the loot, then the entity event and the pose, in the
        // order of vanilla's LivingEntity.hurtServer and die.
        if (!followUp || !ShowsFullHitsOnly)
            PlayMobSound("death");
        if (IsAsleep)
            StopSleeping();
        if (source is IPlayer killingPlayer)
            await killingPlayer.RecordProgressKillAsync(this);

        var deathEvents = DiesAfterVoice ? Level as AbstractLevel : events;
        deathEvents?.EmitGameEvent(MobGameEvent.EntityDie, Position, this);

        // Vanilla's entity_die reaches sculk catalysts before the mob drops its loot: one may take its experience,
        // and the player who last hurt the mob earns kill_mob_near_sculk_catalyst when it becomes charge.
        if (Level is AbstractLevel catalysts
            && catalysts.OfferDeathToSculkCatalysts(Position, GetExperienceReward, out var charged))
        {
            ExperienceConsumed = true;
            if (charged && LastAttacker is PlayerBase attacker)
                attacker.QueueProgress("kill_mob_near_sculk_catalyst", entity: this);
        }

        // Vanilla's mob keeps its goals, target and path until it's removed. A plugin's move ends here.
        if (MovesWhenDead)
        {
            NavigationBackend.EndRequest();
        }
        else
        {
            CancelGoalsDroppingTarget(goals);
            CancelGoalsDroppingTarget(TargetGoals);
            NavigationBackend.Reset();
        }

        if (Level is AbstractLevel raids) raids.NotifyRaiderKilled(this, source);
        droppingDeathLoot = true;
        try
        {
            await OnDeathAsync(source);
        }
        finally
        {
            droppingDeathLoot = false;
            SendEntityEvent(3);
        }

        // Vanilla's die sets the pose last, and its tracker sends it to the players watching the mob.
        Pose = Pose.Dying;
        SynchronizeMetadata();
    }

    // The hurt time of the mob this one was converted from, which counts down from its first tick. It brings no damage
    // cooldown: the new mob can be hit at once.
    private int inheritedHurtTime;

    // Whether the hit that took the mob's health to zero only added to the last one, within the damage cooldown.
    private volatile bool diedOfFollowUp;

    // How long the Nausea lasts that vanilla gives a piglin brute or hoglin as it turns.
    private const int ZombificationNauseaTicks = 200;

    /// <summary>
    /// Whether a stronger hit during the damage cooldown, which only deals the difference, is neither heard nor
    /// animated, even when it kills. Vanilla's <c>LivingEntity.hurtServer</c> does so for every mob; here only a species
    /// that overrides this follows it.
    /// </summary>
    private protected virtual bool ShowsFullHitsOnly => false;

    /// <summary>
    /// Whether the mob falls and slides on while it dies, with its target and path kept, as vanilla's do. The ender
    /// dragon's own death ticks move it instead (<see cref="EnderDragon.TickDeathAsync"/>).
    /// </summary>
    private bool MovesWhenDead => this is not EnderDragon;

    // Vanilla's LivingEntity.aiStep for a dead mob: no input or jump, and then the same travel as a living one's.
    private void MoveCorpse()
    {
        if (Vehicle is not null || !AiEnabled || Level is not AbstractLevel level)
            return;

        SettleSlowMotion();
        MoveControl.ClearInput();
        JumpControl.Cancel();

        var oldPosition = Position;
        var position = Travel();
        LastPosition = oldPosition;
        if (!level.TryMoveEntity(this, oldPosition, position))
        {
            Motion = VectorD.Zero;
            return;
        }

        Position = position;
        BoundingBox = Dimension.CreateBBFromPosition(position);
        PushEntities();
        PositionPassengers();
        TickBodyRotation();
        SynchronizeMovement(oldPosition);
    }

    /// <summary>
    /// Whether hits wear the body armor the mob has on. Vanilla's <c>LivingEntity.hurtArmor</c> does nothing, so armor
    /// on a mob's head, chest, legs and feet never wears. Besides the player only <c>Horse</c> and <c>Wolf</c> override
    /// it, both for the body slot alone.
    /// </summary>
    private bool BodyArmorWears => this is Horse or Wolf;

    // Gives the new mob of a zombification what vanilla's hands over, and the Nausea that comes with it, before it's
    // in the level, so that no save or player sees it without them.
    private void StageHandover(Mob replacement, bool keepsLootPickup)
    {
        replacement.MobBitMask &= ~MobBitmask.Agressive;
        replacement.inheritedHurtTime = HurtTime;
        replacement.NoGravity = NoGravity;
        replacement.Silent = Silent;
        replacement.PortalCooldownTicks = PortalCooldownTicks;
        if (!keepsLootPickup)
            replacement.CanPickUpLoot = replacement.PicksUpLootByDefault;

        // Vanilla copies each effect without the weaker one it hides, and adds it as a new one: Absorption fills up
        // again (AbsorptionMobEffect.onEffectStarted), however many hearts the old mob had left.
        foreach (var (id, active) in ActivePotionEffects)
        {
            replacement.StagePotionEffect(active.EffectData with
            {
                Id = id,
                Duration = active.CurrentDuration,
                HiddenEffect = null
            });
        }

        replacement.StagePotionEffect(new PotionEffectData
        {
            Id = (int)PotionEffect.Nausea - 1,
            Duration = ZombificationNauseaTicks,
            Amplifier = 0,
            ShowParticles = true,
            ShowIcon = true
        });
    }

    // Plays at the mob's place, as vanilla's makeSound does, not from the mob: clients have already been told to remove
    // it, and wouldn't play a sound that follows it.
    private void PlayZombifiedSound(AbstractLevel level)
    {
        if (Silent)
            return;

        // AbstractPiglin.customServerAiStep skips this sound on Peaceful. Hoglin.customServerAiStep still plays it.
        if (this is Piglin or PiglinBrute && level.LevelData.Difficulty == Difficulty.Peaceful)
            return;

        var packet = new SoundPacket
        {
            SoundLocation = $"minecraft:entity.{SoundName}.converted_to_zombified",
            SoundPosition = new SoundPosition(Position.X, Position.Y, Position.Z),
            Category = MobSoundCategory,
            Volume = SoundVolume,
            Pitch = VoicePitch,
            Seed = level.NextSoundSeed()
        };
        level.PacketBroadcaster.QueuePacketToLevelInRange(level, Position, packet);
    }

    // Puts the new mob on the old one's team, which tells clients, so it runs outside any lock.
    private void HandOverTeam(Mob replacement, AbstractLevel level)
    {
        if (level.OwningServer?.ScoreboardManager.DefaultScoreboard is not Scoreboard { HasTeams: true } teams)
            return;

        var name = ScoreHolderArgument.NameOf(this);
        if (teams.TeamOf(name) is not Team team)
            return;

        team.AddEntities(ScoreHolderArgument.NameOf(replacement));
        team.RemoveEntities(name);
    }

    // The off-hand stack a piglin drops as it turns has left its slot by now (Piglin.DropConversionItems), so every slot
    // is cleared. If the slot still held that stack, it would stay.
    private void ClearHandedOver(ItemStack? droppedOffHand)
    {
        ClearPotionEffects();
        lock (equipment)
        {
            if (droppedOffHand is not null
                && ReferenceEquals(equipment.GetValueOrDefault(EquipmentSlot.OffHand), droppedOffHand))
            {
                foreach (var slot in equipment.Keys.ToArray())
                {
                    if (slot != EquipmentSlot.OffHand)
                        equipment.Remove(slot);
                }
            }
            else
            {
                equipment.Clear();
            }
        }
        foreach (var key in MemoryStore.Keys.ToArray())
        {
            // The target isn't the store's to erase, and removing the mob already dropped it.
            if (key != VanillaMemories.AttackTarget)
                MemoryStore.Erase(key);
        }
    }

    /// <summary>
    /// Vanilla's <c>syncVelocity</c>: a hit or a throw changed the mob's velocity. Vanilla's entity tracker clears it as
    /// it sends the velocity; Obsidian has no such step, so nothing here clears it and no packet depends on it.
    /// </summary>
    internal bool VelocityMarked { get; set; }

    /// <summary>
    /// Sets where the mob is in its hurt cooldown: <see cref="HurtCooldown"/>, and the <see cref="LastHurtAmount"/> a
    /// further hit in it must exceed.
    /// </summary>
    internal void SetHurtCooldown(int ticks, float lastHurt)
    {
        lastDamageTick = AiTick - (20 - ticks);
        lastDamage = lastHurt;
    }
}
