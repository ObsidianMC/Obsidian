using Obsidian.API.AI;
using Obsidian.Entities.AI;
using Obsidian.Entities.AI.Brain;
using Obsidian.WorldData;

namespace Obsidian.Entities;

/// <summary>
/// The anger piglins and piglin brutes share, vanilla's <c>PiglinAi</c> rules for an <c>AbstractPiglin</c>: a hit one
/// angers it at its attacker for 600 ticks and tells the adults of both kinds its sensor last saw. It only writes
/// memories: each brain picks its target on its own next tick.
/// </summary>
internal static class PiglinAnger
{
    private const int AngerTicks = 600;

    // Vanilla's PiglinAi.TIME_BETWEEN_HUNTS, 30 to 120 seconds.
    private const int MinHuntCooldown = 600;
    private const int MaxHuntCooldown = 2400;

    // Vanilla's PiglinAi.maybeRetaliate: an attacker this much further than the target doesn't distract from it.
    private const double FurtherMargin = 4;

    // How far around a player's box their theft reaches, in vanilla's PiglinAi.angerNearbyPiglins.
    private const double TheftRange = 16;

    /// <summary>
    /// Vanilla's <c>PiglinAi.maybeRetaliate</c>: one that isn't fleeing gets angry at an attacker it may attack, unless
    /// that's much further than its target, and tells the adults near it. With the <c>universal_anger</c> rule on, a
    /// player's hit angers each of them at the nearest player it sees instead.
    /// </summary>
    public static void Retaliate(Mob hurt, ILiving attacker)
    {
        if (hurt.Brain?.IsActive(PiglinAi.Avoid) == true
            || !VanillaSensor.IsAttackableIgnoringSight(hurt, attacker)
            || CombatBehaviors.IsMuchFurtherThanTarget(hurt, attacker, FurtherMargin))
        {
            return;
        }

        if (attacker is IPlayer && IsUniversal(hurt))
        {
            SetTarget(hurt, NearestPlayer(hurt) ?? attacker);
            TellAdultsOfNearestPlayers(hurt);
            return;
        }

        SetTarget(hurt, attacker);
        TellAdults(hurt, attacker);
    }

    /// <summary>
    /// Vanilla's <c>PiglinAi.broadcastAngerTarget</c>: angers each adult near <paramref name="hurt"/> that isn't angry
    /// at someone nearer. Those that don't hunt stay out of a fight with a hoglin.
    /// </summary>
    public static void TellAdults(Mob hurt, ILiving target)
    {
        foreach (var adult in AdultsNear(hurt))
        {
            if (target is Hoglin hoglin && (!CanHunt(adult) || !hoglin.CanBeHunted))
                continue;

            // The nearer of the two, the new one on a tie.
            var current = TargetOf(adult);
            var keepsCurrent = current is not null
                && (ReferenceEquals(current, target)
                    || DistanceSquared(adult, current) < DistanceSquared(adult, target));
            if (!keepsCurrent)
                SetTarget(adult, target);
        }
    }

    /// <summary>
    /// Vanilla's <c>PiglinAi.angerNearbyPiglins</c>: a player who broke a guarded block or opened a guarded container
    /// angers the idle piglins around them, babies too but never brutes. With the <c>universal_anger</c> rule on, each
    /// gets angry at the nearest player it sees instead. Nobody tells the others.
    /// </summary>
    /// <remarks>
    /// Callable from any thread: brains only change on their level's tick, so the level's queue runs it. It counts
    /// where the player is now and whether they may be attacked now, and does nothing if they left the level by then.
    /// Where the piglins are, and how well they see the player, is read as the queue runs.
    /// </remarks>
    /// <param name="mustSee">Whether only piglins whose last scan sees the player mind.</param>
    public static void QueueTheft(AbstractLevel level, IPlayer thief, bool mustSee)
    {
        var place = thief.Position;
        var reach = TheftReach(thief, place);
        var attackable = MayBeAttacked(level, thief);
        level.EnqueueEntityAction(() =>
        {
            if (thief.Level == level)
                WitnessTheft(level, thief, place, reach, mustSee, attackable);

            return ValueTask.CompletedTask;
        });
    }

    private static void WitnessTheft(
        AbstractLevel level,
        IPlayer thief,
        VectorD place,
        BoundingBox reach,
        bool mustSee,
        bool attackable)
    {
        // A sphere around the whole box, narrowed to the piglins whose own boxes meet it.
        var center = (reach.Min + reach.Max) / 2;
        var radius = (float)(reach.Max - reach.Min).Magnitude;
        var piglins = level.GetEntitiesInRange(center, radius)
            .OfType<Piglin>()
            .Where(piglin => MobTerrain.Overlaps(reach, piglin.Dimension.CreateBBFromPosition(piglin.Position)))
            .ToList();

        foreach (var piglin in piglins)
        {
            if (piglin.Brain?.IsActive(BrainActivity.Idle) != true || (mustSee && !Sees(piglin, thief)))
                continue;

            var nearest = IsUniversal(piglin) ? NearestPlayer(piglin) : null;
            if (nearest is not null && !ReferenceEquals(nearest, thief))
                SetTarget(piglin, nearest);
            else if (attackable && MayTurnOn(level, piglin, thief, place))
                RememberTarget(piglin, thief);
        }
    }

    // The part of VanillaSensor.IsAttackableIgnoringSight that's about the player alone, as the theft happens.
    private static bool MayBeAttacked(AbstractLevel level, IPlayer thief)
    {
        var invulnerable = thief.Abilities.HasFlag(PlayerAbility.Invulnerable)
            || (thief is Entity entity
                && entity.UnmodeledData.TryGetBool("Invulnerable", out var saved)
                && saved);

        return !invulnerable
            && thief.Health > 0
            && thief.GameMode is not GameMode.Creative and not GameMode.Spectator
            && level.LevelData.Difficulty != Difficulty.Peaceful;
    }

    // The rest of it, between the two of them.
    private static bool MayTurnOn(AbstractLevel level, Piglin piglin, IPlayer thief, VectorD place) =>
        !VanillaSensor.IsTeammate(piglin, thief)
        && TargetVisibility.InRange(piglin, thief, place, level.SensorTargetingRange);

    private static BoundingBox TheftReach(IPlayer thief, VectorD place)
    {
        var bounds = thief.Dimension.CreateBBFromPosition(place);
        return new BoundingBox(bounds.Min - TheftRange, bounds.Max + TheftRange);
    }

    private static bool Sees(Mob mob, ILiving entity) =>
        mob.MemoryStore.TryGet(VanillaMemories.VisibleMobs, out var visible) && visible.Contains(entity);

    /// <summary>Whom the mob is angry at, if they're in its level.</summary>
    public static ILiving? TargetOf(Mob mob) =>
        mob.MemoryStore.TryGet(VanillaMemories.AngryAt, out var uuid)
            ? ((AbstractLevel)mob.Level).FindEntity(uuid) as ILiving
            : null;

    /// <summary>The nearest player the mob's last scan saw and could attack.</summary>
    public static ILiving? NearestPlayer(Mob mob) =>
        mob.MemoryStore.TryGet(VanillaMemories.NearestVisibleTargetablePlayer, out var player) ? player : null;

    /// <summary>
    /// Vanilla's <c>PiglinAi.dontKillAnyMoreHoglinsForAWhile</c>: starts the time until the next hunt, one draw from
    /// the level's random.
    /// </summary>
    public static void PostponeHunt(Mob mob)
    {
        int ticks;
        var random = ((AbstractLevel)mob.Level).GrowthRandom;
        lock (random)
            ticks = DrawHuntCooldown(random);

        mob.MemoryStore.Set(VanillaMemories.HuntedRecently, true, ticks);
    }

    /// <summary>The draw of <see cref="PostponeHunt"/>, for a caller that holds the random's lock.</summary>
    public static int DrawHuntCooldown(API.World.Generator.RandomSources.IRandomSource random) =>
        MinHuntCooldown + random.NextInt(MaxHuntCooldown - MinHuntCooldown + 1);

    // Vanilla's PiglinAi.broadcastUniversalAnger.
    private static void TellAdultsOfNearestPlayers(Mob hurt)
    {
        foreach (var adult in AdultsNear(hurt))
        {
            if (NearestPlayer(adult) is ILiving player)
                SetTarget(adult, player);
        }
    }

    // Vanilla's PiglinAi.setAngerTarget.
    private static void SetTarget(Mob mob, ILiving target)
    {
        if (VanillaSensor.IsAttackableIgnoringSight(mob, target))
            RememberTarget(mob, target);
    }

    private static void RememberTarget(Mob mob, ILiving target)
    {
        var memories = mob.MemoryStore;
        memories.Erase(VanillaMemories.CantReachWalkTargetSince);
        memories.Set(VanillaMemories.AngryAt, target.Uuid, AngerTicks);
        if (target.Type == EntityType.Hoglin && CanHunt(mob))
            PostponeHunt(mob);

        // A brute's brain has no such memory.
        if (target is IPlayer && IsUniversal(mob) && memories.IsRegistered(VanillaMemories.UniversalAnger))
            memories.Set(VanillaMemories.UniversalAnger, true, AngerTicks);
    }

    // The list is the last scan's, so it holds adults behind walls and in the whole box the follow range reaches.
    private static IEnumerable<Mob> AdultsNear(Mob mob) =>
        mob.MemoryStore.TryGet(VanillaMemories.NearbyAdultPiglins, out var adults) ? StillWith(mob, adults) : [];

    /// <summary>
    /// The mobs of a scan that are still in <paramref name="mob"/>'s level. One that left since belongs to another
    /// level's tick, so its brain isn't touched and no cooldown is drawn for it.
    /// </summary>
    public static IEnumerable<Mob> StillWith(Mob mob, IEnumerable<ILiving> scanned) =>
        scanned.OfType<Mob>().Where(other => !other.IsRemoved && other.Level == mob.Level);

    // Vanilla's AbstractPiglin.canHunt: a brute never does.
    private static bool CanHunt(Mob mob) => mob is Piglin { CannotHunt: false };

    private static bool IsUniversal(Mob mob) =>
        mob.Level.LevelData.GetBooleanRule("universal_anger", defaultValue: false);

    private static double DistanceSquared(Mob mob, ILiving entity) =>
        (entity.Position - mob.Position).MagnitudeSquared();
}