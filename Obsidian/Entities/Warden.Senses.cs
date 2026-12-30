using Obsidian.API.AI;
using Obsidian.Entities.AI.Brain;
using Obsidian.WorldData;
using Obsidian.WorldData.Portals;

namespace Obsidian.Entities;

// How the warden takes what it hears and who angers it.
public sealed partial class Warden
{
    // Anger fades on every tick of the warden's that this divides.
    private const int AngerDecayInterval = 20;

    private const int DefaultAngerIncrease = 35;

    // The anger at a projectile's owner while the warden remembers no earlier one.
    private const int FirstProjectileAngerIncrease = 10;

    // How near a projectile's owner has to be for the warden to be angry at them, in blocks.
    private const double ProjectileOwnerRange = 30;

    // Memories' times to live, in ticks.
    private const long DigCooldownTicks = 1200;
    private const long DisturbanceTicks = 100;
    private const long RecentProjectileTicks = 100;
    private const long VibrationCooldownTicks = 40;

    // Loud enough to be heard past the usual 16 blocks.
    private const float TendrilClickVolume = 5;
    private const float ListeningVolume = 10;

    // Vanilla's border check of a hitbox takes this much off its far sides, so one that only touches the border counts
    // as inside.
    private const float BorderInset = 1e-5F;

    /// <summary>Whom the warden is angry at.</summary>
    internal WardenAnger Anger { get; }

    /// <summary>What the warden hears.</summary>
    internal WardenVibrations Vibrations { get; }

    /// <summary>
    /// The anger that decides what the warden does: at its target, even when that's 0, or without one it may still
    /// target, the most at any suspect.
    /// </summary>
    internal int ActiveAnger => ValidTarget is ILiving target ? Anger.AmountOf(target) : Anger.Highest;

    /// <summary>
    /// The suspect an angry warden turns on, the first it may target. The active anger decides whether it's angry, so
    /// the anger at this one can be lower.
    /// </summary>
    internal ILiving? AngryAt => ActiveAnger >= WardenAnger.AngryThreshold ? Anger.ActiveSuspect : null;

    /// <summary>The attack target while the warden may target it. The memory can hold one it no longer may.</summary>
    internal ILiving? ValidTarget => Target is ILiving target && CanTarget(target) ? target : null;

    internal override bool IsValidTarget(IEntity entity) => CanTarget(entity);

    /// <summary>
    /// Whether the warden may be angry at an entity, hear it and attack it: anything alive in its level and inside the
    /// border but creative and spectating players, teammates, armour stands, wardens and what can't be hurt. It needn't
    /// be in sight, or even still loaded.
    /// </summary>
    internal bool CanTarget(IEntity? entity)
    {
        if (entity is not ILiving living || living.Level != Level || living.Health <= 0)
            return false;

        if (living is IPlayer { GameMode: GameMode.Creative or GameMode.Spectator })
            return false;

        if (living.Type is EntityType.ArmorStand or EntityType.Warden)
            return false;

        return !CombatBehaviors.IsInvulnerable(living)
            && !VanillaSensor.IsTeammate(this, living)
            && IsInsideBorder(living);
    }

    /// <summary>
    /// Makes the warden angrier at <paramref name="entity"/>, if it has its AI and may target it. An angry warden lets
    /// go of its target for a player it's now angry at, unless that target is a player too.
    /// </summary>
    /// <param name="playSound">Whether the warden is heard listening, which it never is while it roars.</param>
    internal async ValueTask IncreaseAngerAsync(
        IEntity? entity,
        int amount = DefaultAngerIncrease,
        bool playSound = true)
    {
        if (!AiEnabled || entity is null || !CanTarget(entity))
            return;

        RefreshDigCooldown();
        var level = Level;
        var hasPlayerTarget = ValidTarget is IPlayer;
        var total = Anger.Increase(entity, amount);

        var turnsOnPlayer = entity is IPlayer && !hasPlayerTarget && total >= WardenAnger.AngryThreshold;
        if (turnsOnPlayer && AttackTarget is not null)
        {
            // A target that a handler of the event sets stays.
            await TryChangeTargetAsync(null, TargetReason.Forgotten, TargetRevision);

            // A handler of the event may have killed the warden or moved it.
            if (!IsStillIn(level))
                return;
        }

        if (playSound && Pose != Pose.Roaring)
        {
            var sound = ActiveAnger >= WardenAnger.AgitatedThreshold
                ? "minecraft:entity.warden.listening_angry"
                : "minecraft:entity.warden.listening";
            PlaySound(sound, ListeningVolume, VoicePitch);
        }
    }

    /// <summary>
    /// Has a calm warden look at <paramref name="position"/> and remember it as worth a look, instead of sniffing or
    /// going where it was going. It does nothing outside the border, with a target, or with a suspect to roar at.
    /// </summary>
    internal void SetDisturbance(Vector position)
    {
        if (Level is not AbstractLevel level
            || !DragonEggs.InsideBorder(level, position)
            || AngryAt is not null
            || AttackTarget is not null)
        {
            return;
        }

        RefreshDigCooldown();
        MemoryStore.Set(VanillaMemories.SniffCooldown, MemoryFlag.Value, DisturbanceTicks);
        MemoryStore.Set(VanillaMemories.LookTarget, new PositionTarget.Block(position), DisturbanceTicks);
        MemoryStore.Set(VanillaMemories.DisturbanceLocation, position, DisturbanceTicks);
        MemoryStore.Erase(VanillaMemories.WalkTarget);
    }

    /// <summary>Puts off digging down, for a warden that remembers when it last had something to do.</summary>
    internal void RefreshDigCooldown()
    {
        if (MemoryStore.Has(VanillaMemories.DigCooldown))
            MemoryStore.Set(VanillaMemories.DigCooldown, MemoryFlag.Value, DigCooldownTicks);
    }

    /// <summary>
    /// Whether the warden takes an event the level offers it: with its AI, neither digging nor emerging, and not within
    /// <see cref="VibrationCooldownTicks"/> of the last, from inside the border and from nobody it may not target.
    /// </summary>
    internal bool AcceptsVibration(AbstractLevel level, MobVibration vibration) =>
        AiEnabled
        && Alive
        && !MemoryStore.Has(VanillaMemories.VibrationCooldown)
        && Pose is not (Pose.Digging or Pose.Emerging)
        && DragonEggs.InsideBorder(level, (Vector)vibration.Position.Floor())
        && (vibration.Source is not ILiving source || CanTarget(source));

    /// <summary>
    /// Reacts to a vibration that arrived from <paramref name="origin"/>. It was accepted when it was offered, so only
    /// the anger and the disturbance check again what may have changed on its way.
    /// </summary>
    /// <param name="ownerId">The recorded owner to look up if the projectile's current owner can't be found.</param>
    internal async ValueTask ReceiveVibrationAsync(Vector origin, IEntity? source, Guid? ownerId)
    {
        if (!Alive)
            return;

        var level = Level;
        IEntity? owner = null;
        if (level is AbstractLevel receivingLevel)
        {
            owner = WardenVibrations.ProjectileOwnerIn(source, receivingLevel);
            if (owner is null && ownerId is Guid uuid)
                owner = receivingLevel.FindEntity(uuid);
        }

        MemoryStore.Set(VanillaMemories.VibrationCooldown, MemoryFlag.Value, VibrationCooldownTicks);
        SendEntityEvent(61);
        PlaySound("minecraft:entity.warden.tendril_clicks", TendrilClickVolume, VoicePitch);

        var suspicious = origin;
        if (owner is null)
        {
            await IncreaseAngerAsync(source);
        }
        else
        {
            // A second projectile within a while gives its owner's place away.
            var isRepeated = MemoryStore.Has(VanillaMemories.RecentProjectile);
            var isNear = (owner.Position - Position).MagnitudeSquared() < ProjectileOwnerRange * ProjectileOwnerRange;
            if (isNear && isRepeated && CanTarget(owner))
                suspicious = (Vector)owner.Position.Floor();

            if (isNear)
                await IncreaseAngerAsync(owner, isRepeated ? DefaultAngerIncrease : FirstProjectileAngerIncrease);
        }

        if (!IsStillIn(level))
            return;

        if (owner is not null)
            MemoryStore.Set(VanillaMemories.RecentProjectile, MemoryFlag.Value, RecentProjectileTicks);

        if (ActiveAnger >= WardenAnger.AngryThreshold)
            return;

        // Somebody it's already angry at keeps its attention, unless they made the noise.
        var suspect = Anger.ActiveSuspect;
        var isNotable = owner is not null || suspect is null || ReferenceEquals(suspect, source);
        if (isNotable)
            SetDisturbance(suspicious);
    }

    public override async ValueTask TickAsync()
    {
        // Vanilla's warden hears before the rest of its tick, so a vibration that arrives counts for all of it. One that
        // Peaceful removes in this tick hears nothing more.
        if (!IsRemoved && Level is AbstractLevel level && !LeavesOnPeaceful)
        {
            await Vibrations.TickAsync(level);
            if (IsRemoved || !ReferenceEquals(Level, level) || !level.Holds(this))
                return;

            // One that has to stay never gets round to digging down.
            if (PersistenceRequired || Vehicle is not null || LeashHolder is not null)
                RefreshDigCooldown();
        }

        await base.TickAsync();
    }

    private void DecayAnger()
    {
        if (AiTick % AngerDecayInterval != 0 || Level is not AbstractLevel level)
            return;

        Anger.Decay(level);
        if (clientAnger == ActiveAnger)
            return;

        clientAnger = ActiveAnger;
        SynchronizeMetadata();
    }

    // Whether it's alive and still among the level's entities, which ILevel.DestroyEntityAsync takes it out of without
    // marking it removed. A plugin's own level keeps its entities its own way, so there only the warden's state tells.
    private bool IsStillIn(ILevel level) => Alive
        && !IsRemoved
        && ReferenceEquals(Level, level)
        && (level is not AbstractLevel resident || resident.Holds(this));

    private static bool IsInsideBorder(ILiving living)
    {
        var box = living is Entity entity ? entity.CurrentBox : living.BoundingBox;
        var border = living.Level.LevelData;
        return IsInside(box.Min.X, box.Max.X, border.BorderCenterX)
            && IsInside(box.Min.Z, box.Max.Z, border.BorderCenterZ);

        bool IsInside(double min, double max, double center)
        {
            const int limit = LevelPortals.WorldBorderLimit;
            var lower = Math.Clamp(center - border.BorderSize / 2, -limit, limit);
            var upper = Math.Clamp(center + border.BorderSize / 2, -limit, limit);
            return min >= lower && max - BorderInset < upper;
        }
    }
}
