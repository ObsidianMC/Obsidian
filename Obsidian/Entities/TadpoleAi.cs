using Obsidian.API.AI;
using Obsidian.Entities.AI.Brain;

namespace Obsidian.Entities;

/// <summary>
/// The tadpole's brain, as vanilla's <c>TadpoleAi</c> lays it out: four sensors, a core activity that panics, looks,
/// walks and counts its temptation cooldown down, and an idle activity that glances at players, follows temptation
/// and swims about.
/// </summary>
internal static class TadpoleAi
{
    private const float PanicSpeed = 2.0f;

    private const float IdleSwimSpeed = 0.5f;

    private const float TemptedSpeed = 1.25f;

    private static readonly BrainActivity[] Activities = [BrainActivity.Idle];

    /// <summary>
    /// Builds the tadpole's brain on its memory store, drawing the four sensors' first delays from its random.
    /// </summary>
    public static MobBrain CreateBrain(Tadpole tadpole)
    {
        BrainSensor[] sensors =
        [
            new NearestLivingEntitiesSensor(),
            new NearestPlayersSensor(),
            new HurtBySensor(),
            TemptingSensor.Frog(),
        ];
        return new MobBrain(tadpole, sensors, [Core(), Idle()]);
    }

    /// <summary>
    /// Vanilla's <c>TadpoleAi.updateActivity</c>: idle, the tadpole's only activity besides core.
    /// </summary>
    public static void UpdateActivity(MobBrain brain) => brain.SetFirstValidActivity(Activities);

    private static ActivityGraph Core() => new(
        BrainActivity.Core,
        [
            (0, new AnimalPanicBehavior(PanicSpeed)),
            (1, new LookAtTargetBehavior(45, 90)),
            (2, new MoveToTargetBehavior()),
            (3, new CountDownCooldownBehavior(VanillaMemories.TemptationCooldownTicks)),
        ],
        [],
        []);

    // The idle gate tries its children in order, every one of them, so it never shuffles or draws.
    private static ActivityGraph Idle()
    {
        var swimAbout = new GateBehavior(
            "swim_about",
            [(VanillaMemories.WalkTarget, MemoryState.Absent)],
            [],
            shuffled: false,
            runOne: false,
            [
                (AnimalBehaviors.SwimStroll(IdleSwimSpeed), 2),
                (AnimalBehaviors.WalkToLookTarget(IdleSwimSpeed, 3), 3),
                (AnimalBehaviors.TriggerIf("in_water", mob => mob.InWater), 5),
            ]);

        return new ActivityGraph(
            BrainActivity.Idle,
            [
                (0, AnimalBehaviors.LookAtSometimes(EntityType.Player, 6, 30, 60)),
                (1, new FollowTemptationBehavior(TemptedSpeed)),
                (2, swimAbout),
            ],
            [],
            []);
    }
}
