using Obsidian.API.AI;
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
        if (!VanillaSensor.IsAttackableIgnoringSight(mob, target))
            return;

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
        mob.MemoryStore.TryGet(VanillaMemories.NearbyAdultPiglins, out var adults) ? adults.OfType<Mob>() : [];

    // Vanilla's AbstractPiglin.canHunt: a brute never does.
    private static bool CanHunt(Mob mob) => mob is Piglin { CannotHunt: false };

    private static bool IsUniversal(Mob mob) =>
        mob.Level.LevelData.GetBooleanRule("universal_anger", defaultValue: false);

    private static double DistanceSquared(Mob mob, ILiving entity) =>
        (entity.Position - mob.Position).MagnitudeSquared();
}