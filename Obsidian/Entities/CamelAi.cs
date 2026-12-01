using Obsidian.API.AI;
using Obsidian.Entities.AI;
using Obsidian.Entities.AI.Brain;

namespace Obsidian.Entities;

/// <summary>
/// The camel's brain, as vanilla's <c>CamelAi</c> lays it out, for the camel and the camel husk: four sensors; a core
/// activity that swims, panics, looks, walks and counts its temptation and gaze cooldowns down; and an idle activity
/// that glances at players, breeds, follows temptation or an adult, looks around, and strolls, sits, stands or waits.
/// </summary>
internal static class CamelAi
{
    private const float SwimChance = 0.8f;

    private const float PanicSpeed = 4.0f;

    private const float TemptedSpeed = 2.5f;

    private const float FollowAdultSpeed = 2.5f;

    private const float StrollSpeed = 2.0f;

    // RandomSitting(20): a camel changes its pose at most once in 20 seconds.
    private const int MinimalPoseTicks = 20 * 20;

    private static readonly BrainActivity[] Activities = [BrainActivity.Idle];

    /// <summary>
    /// Builds the camel's brain on its memory store, drawing the four sensors' first delays from its random.
    /// </summary>
    public static MobBrain CreateBrain(Camel camel)
    {
        BrainSensor[] sensors =
        [
            new NearestLivingEntitiesSensor(),
            new HurtBySensor(),
            TemptingSensor.Food(camel.IsFood),
            new AdultSensor(),
        ];
        return new MobBrain(camel, sensors, [Core(), Idle()]);
    }

    /// <summary>
    /// Vanilla's <c>CamelAi.updateActivity</c>: idle, the camel's only activity besides core.
    /// </summary>
    public static void UpdateActivity(MobBrain brain) => brain.SetFirstValidActivity(Activities);

    private static ActivityGraph Core() => new(
        BrainActivity.Core,
        [
            (0, new SwimBehavior(SwimChance)),
            (1, new CamelPanicBehavior(PanicSpeed)),
            (2, new LookAtTargetBehavior(45, 90)),
            (3, new MoveToTargetBehavior()),
            (4, new CountDownCooldownBehavior(VanillaMemories.TemptationCooldownTicks)),
            (5, new CountDownCooldownBehavior(VanillaMemories.GazeCooldownTicks)),
        ],
        [],
        []);

    // Both gates run one child, shuffled by weight with their own random.
    private static ActivityGraph Idle()
    {
        var followSomeone = new GateBehavior(
            "follow_someone",
            [],
            [],
            shuffled: true,
            runOne: true,
            [
                (new FollowTemptationBehavior(TemptedSpeed, mob => mob is IAgeable { IsBaby: true } ? 2.5 : 3.5), 1),
                (AnimalBehaviors.TriggerIf(CanMove, AnimalBehaviors.FollowAdult(5, 16, FollowAdultSpeed)), 1),
            ]);

        var idleAbout = new GateBehavior(
            "idle_about",
            [(VanillaMemories.WalkTarget, MemoryState.Absent)],
            [],
            shuffled: true,
            runOne: true,
            [
                (AnimalBehaviors.TriggerIf(CanMove, AnimalBehaviors.LandStroll(StrollSpeed)), 1),
                (AnimalBehaviors.TriggerIf(CanMove, AnimalBehaviors.WalkToLookTarget(StrollSpeed, 3)), 1),
                (new RandomSittingBehavior(MinimalPoseTicks), 1),
                (new DoNothingBehavior(30, 60), 1),
            ]);

        return new ActivityGraph(
            BrainActivity.Idle,
            [
                (0, AnimalBehaviors.LookAtSometimes(EntityType.Player, 6, 30, 60)),
                (1, new AnimalMakeLoveBehavior(EntityType.Camel)),
                (2, followSomeone),
                (3, new RandomLookAroundBehavior(150, 250, 30, 0, 0)),
                (4, idleAbout),
            ],
            [],
            []);
    }

    private static bool CanMove(Mob mob) => mob is not Camel { RefusesToMove: true };
}

/// <summary>
/// Vanilla's <c>CamelPanic</c>: an animal panic that a mob riding a camel husk keeps from starting, and that stands a
/// sitting camel up at once.
/// </summary>
internal sealed class CamelPanicBehavior(float speed) : AnimalPanicBehavior(speed)
{
    protected override bool CanStart(in BrainContext context) =>
        base.CanStart(context) && context.Mob is not Camel { IsMobControlled: true };

    protected override void Start(in BrainContext context)
    {
        if (context.Mob is Camel camel)
            camel.StandUpInstantly();
        base.Start(context);
    }
}

/// <summary>
/// Vanilla's <c>CamelAi.RandomSitting</c>: a camel on the ground, out of water, unleashed and unsteered, that has held
/// its pose long enough and has room to change it, stands up if it sits, or else sits down unless it panics.
/// </summary>
internal sealed class RandomSittingBehavior(int minimalPoseTicks) : TimedBehavior("random_sitting", [], 60, 60)
{
    protected override bool CanStart(in BrainContext context) =>
        context.Mob is Camel camel
        && !camel.InWater
        && camel.PoseTime >= minimalPoseTicks
        && camel.LeashHolder is null
        && camel.MovementFlags.HasFlag(MovementFlags.OnGround)
        && camel.ControllingPassenger is null
        && camel.CanChangePose;

    protected override void Start(in BrainContext context)
    {
        var camel = (Camel)context.Mob;
        if (camel.IsSitting)
            camel.StandUp();
        else if (!AnimalBehaviors.IsPanicking(camel))
            camel.SitDown();
    }
}

/// <summary>
/// Vanilla's <c>Camel.CamelMoveControl</c>: a sitting camel asked to walk stands up first, once it has finished
/// sitting down, unless it's leashed or has no room to.
/// </summary>
internal sealed class CamelMoveControl(Camel camel) : MoveControl(camel)
{
    internal override void Tick()
    {
        if (this.WantedPosition is not null && camel.LeashHolder is null && camel.IsSitting && !camel.InPoseTransition
            && camel.CanChangePose)
        {
            camel.StandUp();
        }

        base.Tick();
    }
}
