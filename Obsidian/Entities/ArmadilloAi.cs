using Obsidian.API.AI;
using Obsidian.Entities.AI;
using Obsidian.Entities.AI.Brain;

namespace Obsidian.Entities;

/// <summary>
/// The armadillo's brain, as vanilla's <c>ArmadilloAi</c> lays it out: five sensors; a core activity that swims,
/// panics, looks, walks (unless it's scared), counts its temptation and gaze cooldowns down and rolls out once danger
/// is gone; an idle activity that glances at players, breeds, follows temptation or an adult, looks around, and
/// strolls or waits; and a panic activity, while danger was detected recently and it doesn't panic, that rolls it up,
/// peeks and unrolls.
/// </summary>
internal static class ArmadilloAi
{
    private const float SwimChance = 0.8f;

    private const float PanicSpeed = 2.0f;

    private const float TemptedSpeed = 1.25f;

    private const float FollowAdultSpeed = 1.25f;

    private const float StrollSpeed = 1.0f;

    /// <summary>Vanilla's <c>Activity.PANIC</c>, which the armadillo runs while it's rolled up.</summary>
    internal static readonly BrainActivity Panic = new("panic");

    private static readonly BrainActivity[] Activities = [Panic, BrainActivity.Idle];

    /// <summary>
    /// Builds the armadillo's brain on its memory store, drawing the five sensors' first delays from its random.
    /// </summary>
    public static MobBrain CreateBrain(Armadillo armadillo)
    {
        BrainSensor[] sensors =
        [
            new NearestLivingEntitiesSensor(),
            new HurtBySensor(),
            TemptingSensor.Food(armadillo.IsFood),
            new AdultSensor(),
            new ArmadilloScareSensor(),
        ];
        return new MobBrain(armadillo, sensors, [Core(), Idle(), Scared()]);
    }

    /// <summary>
    /// Vanilla's <c>ArmadilloAi.updateActivity</c>: panic while it may, or else idle.
    /// </summary>
    public static void UpdateActivity(MobBrain brain) => brain.SetFirstValidActivity(Activities);

    private static ActivityGraph Core() => new(
        BrainActivity.Core,
        [
            (0, new SwimBehavior(SwimChance)),
            (1, new ArmadilloPanicBehavior(PanicSpeed)),
            (2, new LookAtTargetBehavior(45, 90)),
            (3, new MoveToTargetBehavior(mob => mob is Armadillo { IsScared: true })),
            (4, new CountDownCooldownBehavior(VanillaMemories.TemptationCooldownTicks)),
            (5, new CountDownCooldownBehavior(VanillaMemories.GazeCooldownTicks)),
            (6, RollOut()),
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
                (new FollowTemptationBehavior(TemptedSpeed, mob => mob is IAgeable { IsBaby: true } ? 1.0 : 2.0), 1),
                (AnimalBehaviors.FollowAdult(5, 16, FollowAdultSpeed), 1),
            ]);

        var idleAbout = new GateBehavior(
            "idle_about",
            [(VanillaMemories.WalkTarget, MemoryState.Absent)],
            [],
            shuffled: true,
            runOne: true,
            [
                (AnimalBehaviors.LandStroll(StrollSpeed), 1),
                (AnimalBehaviors.WalkToLookTarget(StrollSpeed, 3), 1),
                (new DoNothingBehavior(30, 60), 1),
            ]);

        return new ActivityGraph(
            BrainActivity.Idle,
            [
                (0, AnimalBehaviors.LookAtSometimes(EntityType.Player, 6, 30, 60)),
                (1, new AnimalMakeLoveBehavior(EntityType.Armadillo, closeEnoughDistance: 1)),
                (2, followSomeone),
                (3, new RandomLookAroundBehavior(150, 250, 30, 0, 0)),
                (4, idleAbout),
            ],
            [],
            []);
    }

    private static ActivityGraph Scared() => new(
        Panic,
        [(0, new ArmadilloBallUpBehavior())],
        [
            (VanillaMemories.DangerDetectedRecently, MemoryState.Present),
            (VanillaMemories.IsPanicking, MemoryState.Absent),
        ],
        []);

    // Vanilla's ARMADILLO_ROLLING_OUT: once no danger was detected recently, a scared armadillo rolls out.
    private static OneShotBehavior RollOut() => new(
        "armadillo_rolling_out",
        [(VanillaMemories.DangerDetectedRecently, MemoryState.Absent)],
        context =>
        {
            if (context.Mob is not Armadillo { IsScared: true } armadillo)
                return false;

            armadillo.RollOut();
            return true;
        });
}

/// <summary>
/// Vanilla's <c>ArmadilloPanic</c>: an animal panic from environmental damage only (fire, freezing, lightning and the
/// like, vanilla's <c>minecraft:panic_environmental_causes</c>), which rolls the armadillo out first.
/// </summary>
internal sealed class ArmadilloPanicBehavior(float speed) : AnimalPanicBehavior(speed, PanicGoal.EnvironmentalCauses)
{
    protected override void Start(in BrainContext context)
    {
        if (context.Mob is Armadillo armadillo)
            armadillo.RollOut();
        base.Start(context);
    }
}

/// <summary>
/// Vanilla's <c>ArmadilloBallUp</c>, the panic activity's one behaviour: on the ground and out of liquid, the armadillo
/// rolls up, and for as long as it stays threatened it finishes rolling into its scared state, peeks now and then
/// while danger is still around, and starts to unroll as the danger memory runs out, rolling back up if it's renewed.
/// Its peek timer is drawn from the mob's random; a run lasts up to 6000 ticks.
/// </summary>
internal sealed class ArmadilloBallUpBehavior() : TimedBehavior("armadillo_ball_up", [], BallUpTicks, BallUpTicks)
{
    // Five minutes, vanilla's BALL_UP_STAY_IN_STATE.
    private const int BallUpTicks = 5 * 60 * 20;

    // Danger is still around while the danger memory has more than this many ticks to live.
    private const int DangerThreshold = 75;

    // Kept across runs, as vanilla's behaviour instance keeps them.
    private int nextPeekTimer;
    private bool dangerWasAround;

    protected override bool CanStart(in BrainContext context) =>
        context.Mob is Armadillo armadillo
        && armadillo.MovementFlags.HasFlag(MovementFlags.OnGround)
        && !armadillo.InLiquid;

    protected override bool CanContinue(in BrainContext context) =>
        context.Mob is Armadillo armadillo && armadillo.State != ArmadilloState.Idle;

    protected override void Start(in BrainContext context) => ((Armadillo)context.Mob).RollUp();

    protected override void Tick(in BrainContext context)
    {
        var armadillo = (Armadillo)context.Mob;
        if (this.nextPeekTimer > 0)
            this.nextPeekTimer--;

        if (armadillo.ShouldSwitchToScaredState)
        {
            armadillo.SwitchToState(ArmadilloState.Scared);
            if (armadillo.MovementFlags.HasFlag(MovementFlags.OnGround))
                armadillo.PlaySound("minecraft:entity.armadillo.land");
            return;
        }

        // A danger memory without a time to live (one a save gave none) never runs out, as vanilla's Long.MAX_VALUE.
        var dangerTicks = context.Memories.GetTimeToLive(VanillaMemories.DangerDetectedRecently) ?? long.MaxValue;
        var dangerIsAround = dangerTicks > DangerThreshold;
        if (dangerIsAround != this.dangerWasAround)
            this.nextPeekTimer = PickNextPeekTimer(armadillo);

        this.dangerWasAround = dangerIsAround;
        var state = armadillo.State;
        if (state == ArmadilloState.Scared)
        {
            if (this.nextPeekTimer == 0 && armadillo.MovementFlags.HasFlag(MovementFlags.OnGround) && dangerIsAround)
            {
                armadillo.SendEntityEvent(Armadillo.PeekEvent);
                this.nextPeekTimer = PickNextPeekTimer(armadillo);
            }

            if (dangerTicks < ArmadilloState.Unrolling.AnimationTicks())
            {
                armadillo.PlaySound("minecraft:entity.armadillo.unroll_start");
                armadillo.SwitchToState(ArmadilloState.Unrolling);
            }
        }
        else if (state == ArmadilloState.Unrolling && dangerTicks > ArmadilloState.Unrolling.AnimationTicks())
        {
            armadillo.SwitchToState(ArmadilloState.Scared);
        }
    }

    protected override void Finish(in BrainContext context)
    {
        var armadillo = (Armadillo)context.Mob;
        if (!armadillo.CanStayRolledUp)
            armadillo.RollOut();
    }

    // The scared state's animation and then 100 to 400 ticks, from the mob's random (nextIntBetweenInclusive).
    private static int PickNextPeekTimer(Armadillo armadillo) =>
        ArmadilloState.Scared.AnimationTicks() + 100 + armadillo.Random.Next(301);
}

/// <summary>
/// Vanilla's <c>armadillo_scare_detected</c> sensor, every 5 ticks: while the armadillo can stay rolled up, any of the
/// living entities its last nearest-living scan found that scares it now remembers danger for 80 ticks; otherwise the
/// danger is forgotten. That scan runs only every 20 ticks, so an entity that came near since isn't seen until the
/// next one, and one that left keeps being checked where it is now.
/// </summary>
internal sealed class ArmadilloScareSensor() : VanillaSensor("minecraft:armadillo_scare_detected")
{
    private const int DangerTicks = 80;

    protected override void Scan(in BrainContext context)
    {
        var armadillo = (Armadillo)context.Mob;
        if (!armadillo.CanStayRolledUp)
        {
            context.Memories.Erase(VanillaMemories.DangerDetectedRecently);
            return;
        }

        if (!context.Memories.TryGet(VanillaMemories.Mobs, out var nearby))
            return;

        if (nearby.Any(armadillo.IsScaredBy))
            context.Memories.Set(VanillaMemories.DangerDetectedRecently, true, DangerTicks);
    }
}
