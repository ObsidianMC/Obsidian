using Obsidian.API.AI;
using Obsidian.Entities.AI;
using Obsidian.Entities.AI.Brain;

namespace Obsidian.Entities;

/// <summary>
/// The baby happy ghast's brain, as vanilla's <c>HappyGhastAi</c> lays it out: five sensors; a core activity that
/// swims, panics in the air, looks, flies and counts its temptation cooldown down; an idle activity that follows
/// temptation, then a player, then an adult, or else strolls through the air or flies to what it looks at; and a panic
/// activity, chosen while it panics. Only a ghastling runs it; an adult runs its goals.
/// </summary>
internal static class HappyGhastAi
{
    private const float SwimChance = 0.8f;

    private const float PanicSpeed = 2.0f;

    private const float TemptedSpeed = 1.25f;

    private const double TemptedCloseEnough = 3.0;

    private const float FollowSpeed = 1.1f;

    private const float StrollSpeed = 1.0f;

    // ADULT_FOLLOW_RANGE, UniformInt.of(3, 16).
    private const int FollowMinDistance = 3;

    private const int FollowMaxDistance = 16;

    /// <summary>Vanilla's <c>Activity.PANIC</c>.</summary>
    public static readonly BrainActivity Panic = new("panic");

    private static readonly BrainActivity[] Activities = [Panic, BrainActivity.Idle];

    /// <summary>
    /// Builds the ghast's brain on its memory store, drawing the five sensors' first delays from its random. Vanilla
    /// builds it for an adult too, which keeps it without ticking it.
    /// </summary>
    public static MobBrain CreateBrain(HappyGhast ghast)
    {
        BrainSensor[] sensors =
        [
            new NearestLivingEntitiesSensor(),
            new HurtBySensor(),
            TemptingSensor.Food(ghast.IsFood),
            new AdultAnyTypeSensor(),
            new NearestPlayersSensor(),
        ];
        return new MobBrain(ghast, sensors, [Core(), Idle(), PanicActivity()]);
    }

    /// <summary>
    /// The memories of the brain's sensors and behaviours as it's built, before any plugin adds its own: those vanilla's
    /// brain registers, other than the attack target, which only the mob's target path writes.
    /// </summary>
    public static IReadOnlyList<MemoryKey> Memories(MobBrain brain) =>
    [
        .. brain.Sensors.SelectMany(sensor => sensor.Memories)
            .Concat(brain.Behaviors().SelectMany(behavior => behavior.Memories))
            .Where(key => !ReferenceEquals(key, VanillaMemories.AttackTarget))
            .Distinct(),
    ];

    /// <summary>
    /// Vanilla's <c>HappyGhastAi.updateActivity</c>: panic while it panics, or else idle.
    /// </summary>
    public static void UpdateActivity(MobBrain brain) => brain.SetFirstValidActivity(Activities);

    private static ActivityGraph Core() => new(
        BrainActivity.Core,
        [
            (0, new SwimBehavior(SwimChance)),
            (1, new FlyingPanicBehavior(PanicSpeed, 0)),
            (2, new LookAtTargetBehavior(45, 90)),
            (3, new MoveToTargetBehavior()),
            (4, new CountDownCooldownBehavior(VanillaMemories.TemptationCooldownTicks)),
        ],
        [],
        []);

    // The player comes before an adult, and the stroll gate runs one child, shuffled by weight with its own random.
    private static ActivityGraph Idle()
    {
        var stroll = new GateBehavior(
            "run_one",
            [],
            [],
            shuffled: true,
            runOne: true,
            [
                (FlyingBehaviors.FlyStroll(StrollSpeed), 1),
                (AnimalBehaviors.WalkToLookTarget(StrollSpeed, 3), 1),
            ]);

        return new ActivityGraph(
            BrainActivity.Idle,
            [
                (1, new FollowTemptationBehavior(TemptedSpeed, _ => TemptedCloseEnough, lookInTheEyes: true)),
                (2, FollowNearest(VanillaMemories.NearestVisiblePlayer)),
                (3, FollowNearest(VanillaMemories.NearestVisibleAdult)),
                (4, stroll),
            ],
            [],
            []);
    }

    private static OneShotBehavior FollowNearest<T>(MemoryKey<T> nearest)
        where T : class, IEntity =>
        FlyingBehaviors.FollowWhenBaby(nearest, FollowMinDistance, FollowMaxDistance, FollowSpeed, targetEyes: true);

    private static ActivityGraph PanicActivity() => new(
        Panic,
        [],
        [(VanillaMemories.IsPanicking, MemoryState.Present)],
        []);
}

/// <summary>
/// Vanilla's <c>FlyingMoveControl</c> as a ghastling has it, hovering in place: a move request turns the ghastling
/// toward the position and sets its forward and vertical input to its
/// flying speed (its movement speed on the ground), or clears them once it's there. Without one it holds still. The
/// input stays with the ghast as vanilla's entity keeps it, so a ghast that grows up mid-flight keeps drifting on it.
/// A move request also sets the ghast's saved <see cref="Entity.NoGravity"/> flag, which hovering never clears.
/// </summary>
internal sealed class GhastlingMoveControl(HappyGhast ghast) : MoveControl(ghast)
{
    internal override void Tick()
    {
        // LivingEntity.applyInput, before the AI step.
        FadeInput();
        if (WantedPosition is VectorD wanted)
        {
            Wait();

            // Vanilla's FlyingMoveControl sets the persistent flag on every move request; one that hovers in place, as
            // the ghastling's does, never clears it. Its travel flies without gravity either way.
            ghast.NoGravity = true;
            this.MoveToward(wanted);
        }
        else
        {
            vertical = 0;
            forward = 0;
        }

        Acceleration = RelativeInput(TravelSpeed);
    }

    /// <summary>
    /// An adult's step of this input, which only its fading touches: vanilla's adult keeps travelling on what the
    /// ghastling last set.
    /// </summary>
    internal void TickKeptInput()
    {
        FadeInput();
        Acceleration = RelativeInput(TravelSpeed);
    }

    /// <summary>The input turned again to the ghast's yaw, as its travel turns it.</summary>
    internal void Turned() => Acceleration = RelativeInput(TravelSpeed);

    /// <summary>Vanilla's <c>Mob.stopInPlace</c> for the input: none, at no speed.</summary>
    internal void StopInPlace()
    {
        forward = 0;
        sideways = 0;
        vertical = 0;
        Speed = 0;
        Acceleration = VectorD.Zero;
    }

    /// <summary>Drops the move request, as a new control starts, keeping the input.</summary>
    internal void Reset() => Wait();

    // HappyGhast.travel's speed for travelFlying: its flying speed, five thirds of it, in floats.
    private float TravelSpeed => ghast.GetAttributeValue("minecraft:generic.flying_speed") * 5.0F / 3.0F;

    private void MoveToward(VectorD wanted)
    {
        var x = wanted.X - ghast.Position.X;
        var y = wanted.Y - ghast.Position.Y;
        var z = wanted.Z - ghast.Position.Z;
        if (x * x + y * y + z * z < 2.5000003E-7F)
        {
            vertical = 0;
            forward = 0;
            return;
        }

        // Vanilla's 180 / pi is folded into one float constant before it widens.
        var wantedYaw = (float)(AI.JavaMath.Atan2(z, x) * LookControl.DegreesPerRadian) - 90.0F;
        ghast.Yaw = TurnTowards(ghast.Yaw, wantedYaw, 90.0F);

        var grounded = ghast.MovementFlags.HasFlag(MovementFlags.OnGround);
        var attribute = grounded ? "minecraft:generic.movement_speed" : "minecraft:generic.flying_speed";
        var speed = (float)(SpeedModifier * ghast.GetAttributeValueDouble(attribute));
        SetSpeed(speed);

        // Vanilla turns the pitch here too, but the look control levels it before anything reads it, so it's left.
        var horizontal = Math.Sqrt(x * x + z * z);
        if (Math.Abs(y) <= 1.0E-5F && Math.Abs(horizontal) <= 1.0E-5F)
            return;

        vertical = y > 0 ? speed : -speed;
    }
}
