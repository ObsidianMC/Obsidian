using Obsidian.API.AI;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.Entities.AI.Brain;

namespace Obsidian.Entities;

/// <summary>
/// The nautilus's brain, as vanilla's <c>NautilusAi</c> lays it out: a core activity that panics, looks, swims and
/// counts its cooldowns down, and an idle one that breeds, follows food and wanders. Vanilla's search for a target and
/// its fight activity aren't here yet, so a nautilus attacks nothing.
/// </summary>
internal static class NautilusAi
{
    // UniformInt.of(2400, 3600), both ends included.
    private const int MinAttackCooldown = 2400;
    private const int MaxAttackCooldown = 3600;

    private static readonly BrainActivity[] Activities = [BrainActivity.Idle];

    /// <summary>
    /// Builds the nautilus's brain on its memory store, drawing its five sensors' first delays from its random.
    /// </summary>
    public static MobBrain CreateBrain(Nautilus nautilus)
    {
        BrainSensor[] sensors =
        [
            new NearestLivingEntitiesSensor(),
            new AdultSensor(),
            new NearestPlayersSensor(),
            new HurtBySensor(),
            TemptingSensor.Nautilus(),
        ];
        var brain = new MobBrain(nautilus, sensors, [Core(), Idle()]);

        // Vanilla registers these for the search and the fight.
        nautilus.MemoryStore.Register(VanillaMemories.AttackTarget);
        nautilus.MemoryStore.Register(VanillaMemories.AngryAt);
        return brain;
    }

    public static void UpdateActivity(MobBrain brain) => brain.SetFirstValidActivity(Activities);

    /// <summary>
    /// Vanilla's <c>NautilusAi.initMemories</c>: how long a new nautilus waits before it looks for a target.
    /// </summary>
    public static void InitMemories(Nautilus nautilus, IRandomSource random) => nautilus.MemoryStore.Set(
        VanillaMemories.AttackTargetCooldown,
        MinAttackCooldown + random.NextInt(MaxAttackCooldown - MinAttackCooldown + 1));

    private static ActivityGraph Core() => new(
        BrainActivity.Core,
        [
            (0, new AnimalPanicBehavior(1.6f)),
            (1, new LookAtTargetBehavior(45, 90)),
            (2, new MoveToTargetBehavior()),
            (3, new CountDownCooldownBehavior(VanillaMemories.TemptationCooldownTicks)),
            (4, new CountDownCooldownBehavior(VanillaMemories.ChargeCooldownTicks)),
            (5, new CountDownCooldownBehavior(VanillaMemories.AttackTargetCooldown)),
        ],
        [],
        []);

    private static ActivityGraph Idle() => new(
        BrainActivity.Idle,
        [
            (1, new AnimalMakeLoveBehavior(EntityType.Nautilus, speed: 0.4f)),
            (2, new FollowTemptationBehavior(1.3f, mob => mob is AgeableMob { IsBaby: true } ? 2.5 : 3.5)),
            (4, Wander()),
        ],
        [],
        []);

    // Tries a stroll and then a walk to what it looks at, in that order, while it has nowhere to go.
    private static GateBehavior Wander() => new(
        "gate",
        [(VanillaMemories.WalkTarget, MemoryState.Absent)],
        [],
        shuffled: false,
        runOne: false,
        [(AnimalBehaviors.SwimStroll(1.0f), 2), (AnimalBehaviors.WalkToLookTarget(1.0f, 3), 3)]);
}
