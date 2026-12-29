using Obsidian.API.AI;
using Obsidian.Entities.AI.Brain;
using Obsidian.WorldData;

namespace Obsidian.Entities;

/// <summary>
/// The piglin brute's brain, as vanilla's <c>PiglinBrute</c> and <c>PiglinBruteAi</c> lay it out: idle, it looks and
/// walks about and keeps near the home it spawned at; with a target it fights. A hit angers it and the brutes near it.
/// </summary>
internal static class PiglinBruteAi
{
    // Vanilla's PiglinBruteAi constants.
    private const float IdleSpeed = 0.6f;
    private const float LookRange = 8;
    private const int InteractionRange = 8;
    private const int InteractionStopDistance = 2;
    private const int PlayerInteractionRange = 4;
    private const int HomeCloseEnough = 2;
    private const int HomeTooFar = 100;
    private const int HomeStrollRange = 5;
    private const int MeleeCooldown = 20;
    private const double ActivitySoundChance = 0.0125;

    // The chase's speed in vanilla's PiglinBruteAi.initFightActivity.
    private const float FightSpeed = 1.0f;

    /// <summary>Vanilla's <c>Activity.FIGHT</c>, which the brute runs while it has a target.</summary>
    internal static readonly BrainActivity Fight = new("fight");

    private static readonly BrainActivity[] Activities = [Fight, BrainActivity.Idle];

    /// <summary>
    /// Builds the brute's brain on its memory store, drawing the five sensors' first delays from its random.
    /// </summary>
    public static MobBrain CreateBrain(PiglinBrute brute)
    {
        // Vanilla's PiglinBrute.BRAIN_PROVIDER: the sensors' order decides whose delay each draw is.
        BrainSensor[] sensors =
        [
            new NearestLivingEntitiesSensor(),
            new NearestPlayersSensor(),
            new NearestWantedItemSensor(PiglinBrute.IsWanted),
            new HurtBySensor(),
            new PiglinBruteSensor(),
        ];
        var brain = new MobBrain(brute, sensors, [Core(), Idle(), Fighting()]);

        // The provider registers it, though none of the brute's sensors writes it.
        brute.MemoryStore.Register(VanillaMemories.NearestVisibleAdultPiglins);
        return brain;
    }

    /// <summary>Vanilla's <c>PiglinBruteAi.initMemories</c>: where the brute spawns is its home.</summary>
    public static void InitMemories(PiglinBrute brute) => brute.MemoryStore.Set(
        VanillaMemories.Home,
        new GlobalPos
        {
            Dimension = ((AbstractLevel)brute.Level).DimensionName,
            Pos = (Vector)brute.Position.Floor()
        });

    /// <summary>
    /// Vanilla's <c>PiglinBruteAi.updateActivity</c> and <c>maybePlayActivitySound</c>: fights while it has a target,
    /// growling as it starts to and now and then as it goes on, and is aggressive while it has one.
    /// </summary>
    public static void UpdateActivity(PiglinBrute brute, MobBrain brain)
    {
        var wasFighting = brain.Activity == Fight;
        brain.SetFirstValidActivity(Activities);
        var fights = brain.Activity == Fight;
        if (fights && !wasFighting)
            brute.PlayMobSound("angry");

        brute.SetAggressive(brute.Target is not null);

        // Vanilla draws this float every tick, idle or not, so the level's random sequence depends on it.
        if (NextLevelFloat((AbstractLevel)brute.Level) < ActivitySoundChance && fights)
            brute.PlayMobSound("angry");
    }

    /// <summary>
    /// Vanilla's <c>PiglinBruteAi.wasHurtBy</c>: a hit from anything but a piglin angers the brute and the adult piglins
    /// and brutes near it (<see cref="PiglinAnger.Retaliate"/>).
    /// </summary>
    public static void Retaliate(PiglinBrute brute, ILiving attacker)
    {
        if (attacker is not (PiglinBrute or Piglin))
            PiglinAnger.Retaliate(brute, attacker);
    }

    private static ActivityGraph Core() => new(
        BrainActivity.Core,
        [
            (0, new LookAtTargetBehavior(45, 90)),
            (1, new MoveToTargetBehavior()),
            (2, new InteractWithDoorBehavior()),
            (3, SocialBehaviors.StopBeingAngryIfTargetDead()),
        ],
        [],
        []);

    private static ActivityGraph Idle() => new(
        BrainActivity.Idle,
        [
            (10, CombatBehaviors.StartAttacking(FindNearestValidAttackTarget)),
            (11, RunOne("look", LookChoices())),
            (12, RunOne("movement", MovementChoices())),
            (13, SocialBehaviors.LookAndInteract(EntityType.Player, PlayerInteractionRange)),
        ],
        [],
        []);

    // Vanilla erases the attack target as it leaves this activity, which it only does without one.
    private static ActivityGraph Fighting() => new(
        Fight,
        [
            (10, CombatBehaviors.StopAttackingIfTargetInvalid(
                (context, target) => ReferenceEquals(FindNearestValidAttackTarget(context), target))),
            (11, CombatBehaviors.WalkToAttackTargetOutOfReach(FightSpeed)),
            (12, CombatBehaviors.MeleeAttack(MeleeCooldown)),
        ],
        [(VanillaMemories.AttackTarget, MemoryState.Present)],
        []);

    // Vanilla's RunOne: one child at a time, shuffled by weight with the gate's own random.
    private static GateBehavior RunOne(string name, (BrainBehavior Behavior, int Weight)[] choices) =>
        new(name, [], [], shuffled: true, runOne: true, choices);

    private static (BrainBehavior Behavior, int Weight)[] LookChoices() =>
    [
        (SocialBehaviors.LookAt(EntityType.Player, LookRange), 1),
        (SocialBehaviors.LookAt(EntityType.Piglin, LookRange), 1),
        (SocialBehaviors.LookAt(EntityType.PiglinBrute, LookRange), 1),
        (SocialBehaviors.LookAtAny(LookRange), 1),
        (new DoNothingBehavior(30, 60), 1),
    ];

    private static (BrainBehavior Behavior, int Weight)[] MovementChoices() =>
    [
        (AnimalBehaviors.LandStroll(IdleSpeed), 2),
        (WalkToMeet(EntityType.Piglin), 2),
        (WalkToMeet(EntityType.PiglinBrute), 2),
        (HomeBehaviors.StrollToHome(IdleSpeed, HomeCloseEnough, HomeTooFar), 2),
        (HomeBehaviors.StrollAroundHome(IdleSpeed, HomeStrollRange), 2),
        (new DoNothingBehavior(30, 60), 1),
    ];

    private static OneShotBehavior WalkToMeet(EntityType type) =>
        SocialBehaviors.InteractWith(type, InteractionRange, IdleSpeed, InteractionStopDistance);

    // Vanilla's PiglinBruteAi.findNearestValidAttackTarget: whom it's angry at, seen or not, then the nearest player it
    // may attack, then the nearest wither or wither skeleton.
    private static ILiving? FindNearestValidAttackTarget(BrainContext context)
    {
        var brute = (PiglinBrute)context.Mob;
        if (PiglinAnger.TargetOf(brute) is ILiving offender && VanillaSensor.IsAttackableIgnoringSight(brute, offender))
            return offender;

        if (PiglinAnger.NearestPlayer(brute) is ILiving player)
            return player;

        return context.Memories.TryGet(VanillaMemories.NearestVisibleNemesis, out var nemesis) ? nemesis : null;
    }

    private static float NextLevelFloat(AbstractLevel level)
    {
        var random = level.GrowthRandom;
        lock (random)
            return random.NextFloat();
    }
}
