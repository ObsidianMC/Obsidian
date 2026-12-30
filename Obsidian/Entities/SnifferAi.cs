using Obsidian.API.AI;
using Obsidian.Entities.AI.Brain;

namespace Obsidian.Entities;

/// <summary>The sniffer's brain: its sensors, activities and the reset that drops sniffing work.</summary>
internal static class SnifferAi
{
    private static readonly BrainActivity Sniff = new("sniff");
    private static readonly BrainActivity Dig = new("dig");

    private static readonly BrainActivity[] Activities = [Dig, Sniff, BrainActivity.Idle];

    public static MobBrain CreateBrain(Sniffer sniffer)
    {
        // Vanilla registers this memory with the sniffer's brain itself, not through a sensor or behaviour.
        sniffer.MemoryStore.Register(VanillaMemories.SnifferExploredPositions);

        // Each sensor draws its first scan's delay from the mob's random in this order, as vanilla's do.
        BrainSensor[] sensors =
        [
            new NearestLivingEntitiesSensor(),
            new HurtBySensor(),
            new NearestPlayersSensor(),
            TemptingSensor.Food(sniffer.IsFood),
        ];
        return new MobBrain(sniffer, sensors, [Core(), Idle(), SniffGraph(), DigGraph()]);
    }

    public static void UpdateActivity(MobBrain brain) => brain.SetFirstValidActivity(Activities);

    /// <summary>
    /// Drops the sniffer's sniffing and digging work, as panic, temptation and mating do when they start.
    /// </summary>
    public static void ResetSniffing(Mob mob)
    {
        mob.MemoryStore.Erase(VanillaMemories.SnifferDigging);
        mob.MemoryStore.Erase(VanillaMemories.SnifferSniffingTarget);
        ((Sniffer)mob).TransitionTo(SnifferState.Idling);
    }

    private static ActivityGraph Core() => new(
        BrainActivity.Core,
        [
            (0, new SwimBehavior(0.8f, fromFeet: true)),
            (1, new SnifferPanicBehavior()),
            (2, new MoveToTargetBehavior(minDuration: 500, maxDuration: 700)),
            (3, new CountDownCooldownBehavior(VanillaMemories.TemptationCooldownTicks)),
        ],
        [],
        []);

    private static ActivityGraph Idle()
    {
        var wander = new GateBehavior(
            "run_one",
            [],
            [],
            shuffled: true,
            runOne: true,
            [
                (AnimalBehaviors.WalkToLookTarget(1, 3), 2),
                (new SnifferScentingBehavior(), 1),
                (new SnifferSniffingBehavior(), 1),
                (SocialBehaviors.LookAt(EntityType.Player, 6), 1),
                (AnimalBehaviors.LandStroll(1), 1),
                (new DoNothingBehavior(5, 20), 2),
            ]);

        return new ActivityGraph(
            BrainActivity.Idle,
            [
                (0, new AnimalMakeLoveBehavior(EntityType.Sniffer, started: ResetSniffing)),
                (1, new FollowTemptationBehavior(
                    1.25f,
                    mob => mob is Sniffer { IsBaby: true } ? 2.5 : 3.5,
                    started: ResetSniffing)),
                (2, new LookAtTargetBehavior(45, 90)),
                (3, new SnifferHappyBehavior()),
                (4, wander),
            ],
            [(VanillaMemories.SnifferDigging, MemoryState.Absent)],
            []);
    }

    private static ActivityGraph SniffGraph() => new(
        Sniff,
        [(0, new SnifferSearchingBehavior())],
        [
            (VanillaMemories.IsPanicking, MemoryState.Absent),
            (VanillaMemories.SnifferSniffingTarget, MemoryState.Present),
            (VanillaMemories.WalkTarget, MemoryState.Present),
        ],
        []);

    // Vanilla gives digging and rising one priority, in this order.
    private static ActivityGraph DigGraph() => new(
        Dig,
        [
            (0, new SnifferDiggingBehavior()),
            (0, new SnifferRisingBehavior()),
        ],
        [
            (VanillaMemories.IsPanicking, MemoryState.Absent),
            (VanillaMemories.WalkTarget, MemoryState.Absent),
            (VanillaMemories.SnifferDigging, MemoryState.Present),
        ],
        []);
}
