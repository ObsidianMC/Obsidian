using Obsidian.API.AI;
using Obsidian.Entities.AI.Brain;

namespace Obsidian.Entities;

/// <summary>
/// The hoglin's brain, as vanilla's <c>Hoglin</c> and <c>HoglinAi</c> lay it out: idle, it strolls, keeps away from
/// what repels it and from piglins, and goes for players it sees; with a target it fights; with something to avoid it
/// flees. A repellent near it calms it down.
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
