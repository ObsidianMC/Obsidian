using Obsidian.API.AI;
using Obsidian.Entities.AI.Brain;
using Obsidian.WorldData;

namespace Obsidian.Entities;

/// <summary>
/// The hoglin's brain, as vanilla's <c>Hoglin</c> and <c>HoglinAi</c> lay it out: idle, it strolls, keeps away from
/// what repels it and from piglins, and goes for players it sees; with a target it fights; with something to avoid it
/// flees. A repellent near it calms it down. A hit or an attack of its own also calls the adult hoglins it sees.
/// </summary>
internal static class HoglinAi
{
    // Vanilla's HoglinAi constants.
    private const float RepellentSpeed = 1.0f;
    private const float RetreatSpeed = 1.3f;
    private const float BreedSpeed = 0.6f;
    private const float FollowSpeed = 0.6f;
    private const float IdleSpeed = 0.4f;
    private const int RepellentDistance = 8;
    private const int PiglinIdleDistance = 8;
    private const int RetreatDistance = 15;
    private const int PacifiedTicks = 200;
    private const int AdultAttackInterval = 40;
    private const int BabyAttackInterval = 15;

    // How long a hoglin keeps a target a hit or a call gave it.
    private const long HerdTargetTicks = 200;

    // Vanilla's HoglinAi.maybeRetaliate: an attacker this much further than the target doesn't distract from it.
    private const double FurtherMargin = 4;

    // Vanilla's HoglinAi.RETREAT_DURATION, 5 to 20 seconds.
    private const int MinRetreatTicks = 100;
    private const int MaxRetreatTicks = 400;

    // The chase's speed in vanilla's HoglinAi.initFightActivity.
    private const float FightSpeed = 1.0f;

    /// <summary>Vanilla's <c>Activity.FIGHT</c>, which the hoglin runs while it has a target.</summary>
    internal static readonly BrainActivity Fight = new("fight");

    /// <summary>Vanilla's <c>Activity.AVOID</c>, which the hoglin runs while it flees from something.</summary>
    internal static readonly BrainActivity Avoid = new("avoid");

    private static readonly BrainActivity[] Activities = [Fight, Avoid, BrainActivity.Idle];

    /// <summary>
    /// Builds the hoglin's brain on its memory store, drawing the four sensors' first delays from its random.
    /// </summary>
    public static MobBrain CreateBrain(Hoglin hoglin)
    {
        // Vanilla's Hoglin.BRAIN_PROVIDER: the sensors' order decides whose delay each draw is.
        BrainSensor[] sensors =
        [
            new NearestLivingEntitiesSensor(),
            new NearestPlayersSensor(),
            new AdultSensor(),
            new HoglinSensor(),
        ];
        return new MobBrain(hoglin, sensors, [Core(), Idle(), Fighting(), Avoiding()]);
    }

    /// <summary>
    /// Vanilla's <c>HoglinAi.updateActivity</c>: fights while it has a target, or else flees while it has something to
    /// avoid, or else idles, making the new activity's sound as it changes; it's aggressive while it has a target.
    /// </summary>
    public static void UpdateActivity(Hoglin hoglin, MobBrain brain)
    {
        var before = brain.Activity;
        brain.SetFirstValidActivity(Activities);
        if (brain.Activity != before)
            hoglin.PlayMobSound(SoundKind(hoglin));

        hoglin.SetAggressive(hoglin.Target is not null);
    }

    /// <summary>
    /// Vanilla's <c>HoglinAi.getSoundForCurrentActivity</c>: the sound the hoglin makes for what it's doing, which it
    /// also makes now and then.
    /// </summary>
    public static string SoundKind(Hoglin hoglin)
    {
        var activity = hoglin.Brain?.Activity;
        if (activity == Avoid || hoglin.IsConverting)
            return "retreat";

        if (activity == Fight)
            return "angry";

        return hoglin.MemoryStore.Has(VanillaMemories.NearestRepellent) ? "retreat" : "ambient";
    }

    /// <summary>
    /// Vanilla's <c>HoglinAi.wasHurtBy</c>: a hit ends its calm and its breeding, then a baby flees from the nearest of
    /// the attacker and what it already fled from or fought, and an adult fights back and calls its herd to do so.
    /// </summary>
    public static async ValueTask ReactToHitAsync(Hoglin hoglin, ILiving attacker)
    {
        hoglin.MemoryStore.Erase(VanillaMemories.Pacified);
        hoglin.MemoryStore.Erase(VanillaMemories.BreedTarget);

        var threat = new Threat((AbstractLevel)hoglin.Level, attacker);
        if (hoglin.IsBaby)
            await FleeFromNearestAsync(hoglin, threat);
        else if (FightsBack(hoglin, attacker))
            await FightWithHerdAsync(hoglin, threat);
    }

    /// <summary>
    /// Vanilla's <c>HoglinAi.onHitTarget</c>, which an adult's attack runs before its damage: attacking a piglin while
    /// piglins outnumber the hoglins, it flees from it and so does its herd; otherwise the herd attacks the target too.
    /// </summary>
    public static async ValueTask CallHerdAsync(Hoglin hoglin, ILiving target)
    {
        if (hoglin.IsBaby)
            return;

        var threat = new Threat((AbstractLevel)hoglin.Level, target);
        if (target.Type != EntityType.Piglin || !IsOutnumbered(hoglin))
        {
            await CallToAttackAsync(hoglin, threat);
            return;
        }

        await FleeFromAsync(hoglin, target, threat);
        foreach (var other in HerdOf(hoglin))
        {
            if (threat.Concerns(other))
                await FleeFromNearestAsync(other, threat);
        }
    }

    // Vanilla's HoglinAi.maybeRetaliate conditions.
    private static bool FightsBack(Hoglin hoglin, ILiving attacker)
    {
        if (attacker.Type == EntityType.Hoglin)
            return false;

        if (attacker.Type == EntityType.Piglin && hoglin.Brain!.IsActive(Avoid))
            return false;

        return !CombatBehaviors.IsMuchFurtherThanTarget(hoglin, attacker, FurtherMargin)
            && VanillaSensor.IsAttackable(hoglin, attacker);
    }

    private static async ValueTask FightWithHerdAsync(Hoglin hoglin, Threat threat)
    {
        await AttackAsync(hoglin, threat.Entity, TargetReason.HurtBy, threat);
        await CallToAttackAsync(hoglin, threat);
    }

    // Vanilla's HoglinAi.broadcastAttackTarget: each adult hoglin it sees that isn't calm attacks the nearer of its own
    // target and this one, for the full time again even when it keeps its own.
    private static async ValueTask CallToAttackAsync(Hoglin hoglin, Threat threat)
    {
        foreach (var other in HerdOf(hoglin))
        {
            if (!threat.Concerns(other) || other.MemoryStore.Has(VanillaMemories.Pacified))
                continue;

            var nearest = NearerOf(other, other.Target, threat.Entity);
            await AttackAsync(other, nearest, TargetReason.AlertedByAlly, threat);
        }
    }

    // Vanilla's HoglinAi.setAttackTarget, through the target path: a change a plugin cancelled or replaced leaves the
    // hoglin breeding, and since when it couldn't reach its walk target as it was.
    private static async ValueTask AttackAsync(Hoglin hoglin, ILiving target, TargetReason reason, Threat threat)
    {
        var changed = await hoglin.TryChangeTargetAsync(target, reason, hoglin.TargetRevision, HerdTargetTicks);
        if (!changed || !threat.Concerns(hoglin))
            return;

        hoglin.MemoryStore.Erase(VanillaMemories.CantReachWalkTargetSince);
        hoglin.MemoryStore.Erase(VanillaMemories.BreedTarget);
    }

    // Vanilla's HoglinAi.retreatFromNearestTarget: what it flees from already and its target may each be nearer.
    private static ValueTask FleeFromNearestAsync(Hoglin hoglin, Threat threat)
    {
        hoglin.MemoryStore.TryGet(VanillaMemories.AvoidTarget, out var avoided);
        var nearest = NearerOf(hoglin, avoided, threat.Entity);
        return FleeFromAsync(hoglin, NearerOf(hoglin, hoglin.Target, nearest), threat);
    }

    // Vanilla's HoglinAi.setAvoidTarget, with its draw from the level's random. The target is dropped through the target
    // path: a plugin that cancels that keeps the hoglin fighting, so it doesn't flee.
    private static async ValueTask FleeFromAsync(Hoglin hoglin, ILiving avoided, Threat threat)
    {
        var changed = await hoglin.TryChangeTargetAsync(null, TargetReason.Forgotten, hoglin.TargetRevision);
        if (!changed || !threat.Concerns(hoglin))
            return;

        hoglin.MemoryStore.Erase(VanillaMemories.WalkTarget);

        int duration;
        var random = threat.Level.GrowthRandom;
        lock (random)
        {
            duration = MinRetreatTicks + random.NextInt(MaxRetreatTicks - MinRetreatTicks + 1);
        }

        hoglin.MemoryStore.Set(VanillaMemories.AvoidTarget, avoided, duration);
    }

    // The adult hoglins its sensor last saw, nearest first. The list is copied, as a plugin's handler may run between
    // two of them.
    private static List<Hoglin> HerdOf(Hoglin hoglin) =>
        hoglin.MemoryStore.TryGet(VanillaMemories.NearestVisibleAdultHoglins, out var seen)
            ? [.. seen!.OfType<Hoglin>()]
            : [];

    /// <summary>What hit or was hit by a hoglin, and the level that happened in.</summary>
    private readonly record struct Threat(AbstractLevel Level, ILiving Entity)
    {
        /// <summary>
        /// Whether <paramref name="hoglin"/> and the threat are both still in the level. It's asked before a hoglin's
        /// target change and again after it: a plugin's handler of that change, or of an earlier hoglin's, may have
        /// moved or removed either.
        /// </summary>
        public bool Concerns(Hoglin hoglin) => this.Holds(hoglin) && this.Holds(this.Entity);

        private bool Holds(ILiving entity) =>
            ReferenceEquals(entity.Level, this.Level) && ReferenceEquals(this.Level.FindEntity(entity.Uuid), entity);
    }

    // Vanilla's BehaviorUtils.getNearestTarget: the current one only when it's strictly nearer.
    private static ILiving NearerOf(Hoglin hoglin, ILiving? current, ILiving candidate)
    {
        if (current is null)
            return candidate;

        var toCurrent = (current.Position - hoglin.Position).MagnitudeSquared();
        var toCandidate = (candidate.Position - hoglin.Position).MagnitudeSquared();
        return toCurrent < toCandidate ? current : candidate;
    }

    private static ActivityGraph Core() => new(
        BrainActivity.Core,
        [
            (0, new LookAtTargetBehavior(45, 90)),
            (1, new MoveToTargetBehavior()),
        ],
        [],
        []);

    private static ActivityGraph Idle()
    {
        var keepFromPiglins = HoglinBehaviors.WalkAwayFrom(
            VanillaMemories.NearestVisibleAdultPiglin,
            IdleSpeed,
            PiglinIdleDistance,
            interruptsWalk: false);

        return new ActivityGraph(
            BrainActivity.Idle,
            [
                (10, BecomePassive()),
                (11, MakeLove()),
                (12, HoglinBehaviors.WalkAwayFrom(
                    VanillaMemories.NearestRepellent,
                    RepellentSpeed,
                    RepellentDistance,
                    interruptsWalk: true)),
                (13, CombatBehaviors.StartAttacking(FindNearestValidAttackTarget)),
                (14, AnimalBehaviors.TriggerIf(IsAdult, keepFromPiglins)),
                (15, AnimalBehaviors.LookAtSometimes(8, 30, 60)),
                (16, AnimalBehaviors.FollowAdult(5, 16, FollowSpeed)),
                (17, IdleMovement()),
            ],
            [],
            []);
    }

    // Vanilla also erases the target as this activity ends, but it only ends once there's none.
    private static ActivityGraph Fighting() => new(
        Fight,
        [
            (10, BecomePassive()),
            (11, MakeLove()),
            (12, CombatBehaviors.WalkToAttackTargetOutOfReach(FightSpeed)),
            (13, AnimalBehaviors.TriggerIf(IsAdult, CombatBehaviors.MeleeAttack(AdultAttackInterval))),
            (14, AnimalBehaviors.TriggerIf(mob => !IsAdult(mob), CombatBehaviors.MeleeAttack(BabyAttackInterval))),
            (15, CombatBehaviors.StopAttackingIfTargetInvalid()),
            (16, CombatBehaviors.ForgetTargetIf(IsBreeding)),
        ],
        [(VanillaMemories.AttackTarget, MemoryState.Present)],
        []);

    private static ActivityGraph Avoiding() => new(
        Avoid,
        [
            (10, HoglinBehaviors.WalkAwayFrom(
                VanillaMemories.AvoidTarget,
                RetreatSpeed,
                RetreatDistance,
                interruptsWalk: false)),
            (11, IdleMovement()),
            (12, AnimalBehaviors.LookAtSometimes(8, 30, 60)),
            (13, AnimalBehaviors.EraseMemoryIf(WantsToStopFleeing, VanillaMemories.AvoidTarget)),
        ],
        [(VanillaMemories.AvoidTarget, MemoryState.Present)],
        [VanillaMemories.AvoidTarget]);

    private static OneShotBehavior BecomePassive() =>
        HoglinBehaviors.BecomePassiveIf(VanillaMemories.NearestRepellent, PacifiedTicks);

    private static AnimalMakeLoveBehavior MakeLove() => new(EntityType.Hoglin, speed: BreedSpeed);

    // Vanilla's RunOne: one child at a time, shuffled by weight with the gate's own random.
    private static GateBehavior IdleMovement() => new(
        "movement",
        [],
        [],
        shuffled: true,
        runOne: true,
        [
            (AnimalBehaviors.LandStroll(IdleSpeed), 2),
            (AnimalBehaviors.WalkToLookTarget(IdleSpeed, 3), 2),
            (new DoNothingBehavior(30, 60), 1),
        ]);

    // Vanilla's HoglinAi.findNearestValidAttackTarget: the nearest player it may attack, unless it's calm or breeding.
    private static ILiving? FindNearestValidAttackTarget(BrainContext context)
    {
        var memories = context.Memories;
        if (memories.Has(VanillaMemories.Pacified) || IsBreeding(context.Mob))
            return null;

        return memories.TryGet(VanillaMemories.NearestVisibleTargetablePlayer, out var player) ? player : null;
    }

    private static bool IsAdult(Mob mob) => mob is Hoglin { IsBaby: false };

    private static bool IsBreeding(Mob mob) => mob.MemoryStore.Has(VanillaMemories.BreedTarget);

    private static bool WantsToStopFleeing(Mob mob) => IsAdult(mob) && !IsOutnumbered(mob);

    // Vanilla's HoglinAi.piglinsOutnumberHoglins for an adult: more piglins in sight than hoglins, itself included.
    private static bool IsOutnumbered(Mob mob)
    {
        mob.MemoryStore.TryGet(VanillaMemories.VisibleAdultPiglinCount, out var piglins);
        mob.MemoryStore.TryGet(VanillaMemories.VisibleAdultHoglinCount, out var otherHoglins);
        return piglins > otherHoglins + 1;
    }
}
