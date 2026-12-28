using Obsidian.API.AI;
using Obsidian.Entities.AI.Brain;

namespace Obsidian.Entities;

/// <summary>
/// The frog's brain: it wanders, croaks and hops on land, looks for the shore when it swims, catches small slimes
/// with its tongue and lays its spawn on water.
/// </summary>
internal static class FrogAi
{
    private const int JumpCooldownMin = 100;
    private const int JumpCooldownMax = 140;
    private static readonly BrainActivity Swim = new("swim");
    private static readonly BrainActivity LaySpawn = new("lay_spawn");
    private static readonly BrainActivity Tongue = new("tongue");
    private static readonly BrainActivity LongJump = new("long_jump");
    private static readonly BrainActivity[] Activities = [Tongue, LaySpawn, LongJump, Swim, BrainActivity.Idle];

    public static MobBrain CreateBrain(Frog frog)
    {
        BrainSensor[] sensors =
        [
            new NearestLivingEntitiesSensor(),
            new HurtBySensor(),
            new FrogAttackablesSensor(),
            TemptingSensor.Frog(),
            new InWaterSensor(),
        ];
        return new MobBrain(frog, sensors, [Core(), Idle(), Swimming(), Laying(), Hunting(), Jumping()]);
    }

    /// <summary>
    /// Vanilla's <c>FrogAi.updateActivity</c>. Leaving the tongue activity drops a target the frog still has, which is
    /// the mob's target, so it changes through <see cref="MobBrain.ChangeTarget"/> rather than as a memory the activity
    /// erases.
    /// </summary>
    public static void UpdateActivity(MobBrain brain)
    {
        var hunted = brain.IsActive(Tongue);
        brain.SetFirstValidActivity(Activities);
        if (hunted && !brain.IsActive(Tongue) && brain.Mob.Target is not null)
            brain.ChangeTarget(null, TargetReason.Forgotten);
    }

    public static int DrawJumpCooldown(API.World.Generator.RandomSources.IRandomSource random) =>
        JumpCooldownMin + random.NextInt(JumpCooldownMax - JumpCooldownMin + 1);

    private static ActivityGraph Core() => new(
        BrainActivity.Core,
        [
            (0, new AnimalPanicBehavior(2)),
            (1, new LookAtTargetBehavior(45, 90)),
            (2, new MoveToTargetBehavior()),
            (3, new CountDownCooldownBehavior(VanillaMemories.TemptationCooldownTicks)),
            (4, new CountDownCooldownBehavior(VanillaMemories.LongJumpCoolingDown)),
        ],
        [],
        []);

    private static ActivityGraph Idle() => new(
        BrainActivity.Idle,
        [
            (0, AnimalBehaviors.LookAtSometimes(EntityType.Player, 6, 30, 60)),
            (0, new AnimalMakeLoveBehavior(EntityType.Frog)),
            (1, new FollowTemptationBehavior(1.25f)),
            (2, AttackPrey()),
            (3, FrogBehaviors.FindLand(6, 1)),
            (4, new GateBehavior(
                "run_one",
                [(VanillaMemories.WalkTarget, MemoryState.Absent)],
                [],
                shuffled: true,
                runOne: true,
                [
                    (AnimalBehaviors.LandStroll(1), 1),
                    (AnimalBehaviors.WalkToLookTarget(1, 3), 1),
                    (new CroakBehavior(), 3),
                    (OnGround(), 2),
                ])),
        ],
        [
            (VanillaMemories.LongJumpMidJump, MemoryState.Absent),
            (VanillaMemories.IsInWater, MemoryState.Absent),
        ],
        []);

    private static ActivityGraph Swimming() => new(
        Swim,
        [
            (0, AnimalBehaviors.LookAtSometimes(EntityType.Player, 6, 30, 60)),
            (1, new FollowTemptationBehavior(1.25f)),
            (2, AttackPrey()),
            (3, FrogBehaviors.FindLand(8, 1.5f)),
            (5, new GateBehavior(
                "swim_about",
                [(VanillaMemories.WalkTarget, MemoryState.Absent)],
                [],
                shuffled: false,
                runOne: false,
                [
                    (AnimalBehaviors.SwimStroll(0.75f), 1),
                    (AnimalBehaviors.LandStroll(1), 1),
                    (AnimalBehaviors.WalkToLookTarget(1, 3), 1),
                    (AnimalBehaviors.TriggerIf("in_water", mob => mob.InWater), 5),
                ])),
        ],
        [
            (VanillaMemories.LongJumpMidJump, MemoryState.Absent),
            (VanillaMemories.IsInWater, MemoryState.Present),
        ],
        []);

    private static ActivityGraph Laying() => new(
        LaySpawn,
        [
            (0, AnimalBehaviors.LookAtSometimes(EntityType.Player, 6, 30, 60)),
            (1, AttackPrey()),
            (2, FrogBehaviors.FindLandNearWater(8, 1)),
            (3, FrogBehaviors.LaySpawn()),
            (4, new GateBehavior(
                "run_one",
                [],
                [],
                shuffled: true,
                runOne: true,
                [
                    (AnimalBehaviors.LandStroll(1), 2),
                    (AnimalBehaviors.WalkToLookTarget(1, 3), 1),
                    (new CroakBehavior(), 2),
                    (OnGround(), 1),
                ])),
        ],
        [
            (VanillaMemories.LongJumpMidJump, MemoryState.Absent),
            (VanillaMemories.IsPregnant, MemoryState.Present),
        ],
        []);

    private static ActivityGraph Hunting() => new(
        Tongue,
        [
            (0, CombatBehaviors.StopAttackingIfTargetInvalid()),
            (1, new ShootTongueBehavior()),
        ],
        [(VanillaMemories.AttackTarget, MemoryState.Present)],
        []);

    private static ActivityGraph Jumping() => new(
        LongJump,
        [
            (0, new LongJumpFlightBehavior(JumpCooldownMin, JumpCooldownMax, "minecraft:entity.frog.step")),
            (1, new FrogJumpSearchBehavior(JumpCooldownMin, JumpCooldownMax)),
        ],
        [
            (VanillaMemories.TemptingPlayer, MemoryState.Absent),
            (VanillaMemories.BreedTarget, MemoryState.Absent),
            (VanillaMemories.LongJumpCoolingDown, MemoryState.Absent),
            (VanillaMemories.IsInWater, MemoryState.Absent),
        ],
        []);

    private static OneShotBehavior OnGround() =>
        AnimalBehaviors.TriggerIf("on_ground", mob => mob.MovementFlags.HasFlag(MovementFlags.OnGround));

    private static OneShotBehavior AttackPrey() => CombatBehaviors.StartAttacking(context =>
        !context.Memories.Has(VanillaMemories.BreedTarget)
        && context.Memories.TryGet(VanillaMemories.NearestAttackable, out var prey)
            ? prey
            : null);
}
