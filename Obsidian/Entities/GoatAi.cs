using Obsidian.API.AI;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.Entities.AI.Brain;

namespace Obsidian.Entities;

internal static class GoatAi
{
    private const int JumpCooldownMin = 600;
    private const int JumpCooldownMax = 1200;
    private const int RamCooldownMin = 600;
    private const int RamCooldownMax = 6000;
    private static readonly BrainActivity Ram = new("ram");
    private static readonly BrainActivity LongJump = new("long_jump");
    private static readonly BrainActivity[] Activities = [Ram, LongJump, BrainActivity.Idle];

    public static MobBrain CreateBrain(Goat goat)
    {
        BrainSensor[] sensors =
        [
            new NearestLivingEntitiesSensor(),
            new NearestPlayersSensor(),
            new NearestWantedItemSensor(),
            new AdultSensor(),
            new HurtBySensor(),
            TemptingSensor.Food(goat.IsFood),
        ];
        return new MobBrain(goat, sensors, [Core(), Idle(), Jumping(goat), Ramming()]);
    }

    public static void InitializeCooldowns(Goat goat, IRandomSource random)
    {
        var jump = JumpCooldownMin + random.NextInt(JumpCooldownMax - JumpCooldownMin + 1);
        var ram = RamCooldownMin + random.NextInt(RamCooldownMax - RamCooldownMin + 1);
        goat.MemoryStore.Set(VanillaMemories.LongJumpCoolingDown, jump);
        goat.MemoryStore.Set(VanillaMemories.RamCooldownTicks, ram);
    }

    public static void UpdateActivity(MobBrain brain) => brain.SetFirstValidActivity(Activities);

    internal static (int Min, int Max) RamCooldown(Goat goat) => goat.Screaming ? (100, 300) : (RamCooldownMin, RamCooldownMax);

    private static ActivityGraph Core() => new(
        BrainActivity.Core,
        [
            (0, new SwimBehavior(0.8f)),
            (1, new AnimalPanicBehavior(2)),
            (2, new LookAtTargetBehavior(45, 90)),
            (3, new MoveToTargetBehavior()),
            (4, new CountDownCooldownBehavior(VanillaMemories.TemptationCooldownTicks)),
            (5, new CountDownCooldownBehavior(VanillaMemories.LongJumpCoolingDown)),
            (6, new CountDownCooldownBehavior(VanillaMemories.RamCooldownTicks)),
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
                (AnimalBehaviors.LandStroll(1), 2),
                (AnimalBehaviors.WalkToLookTarget(1, 3), 2),
                (new DoNothingBehavior(30, 60), 1),
            ]);

        return new ActivityGraph(
            BrainActivity.Idle,
            [
                (0, AnimalBehaviors.LookAtSometimes(EntityType.Player, 6, 30, 60)),
                (0, new AnimalMakeLoveBehavior(EntityType.Goat)),
                (1, new FollowTemptationBehavior(1.25f)),
                (2, AnimalBehaviors.FollowAdult(5, 16, 1.25f)),
                (3, wander),
            ],
            [
                (VanillaMemories.RamCooldownTicks, MemoryState.Present),
                (VanillaMemories.LongJumpCoolingDown, MemoryState.Present),
            ],
            []);
    }

    private static ActivityGraph Jumping(Goat goat) => new(
        LongJump,
        [
            (0, new LongJumpFlightBehavior(JumpCooldownMin, JumpCooldownMax, "minecraft:entity.goat.step")),
            (1, new LongJumpSearchBehavior(5, 5, 3.5714288f, JumpCooldownMin, JumpCooldownMax,
                () => goat.GoatSound("long_jump"))),
        ],
        [
            (VanillaMemories.TemptingPlayer, MemoryState.Absent),
            (VanillaMemories.BreedTarget, MemoryState.Absent),
            (VanillaMemories.WalkTarget, MemoryState.Absent),
            (VanillaMemories.LongJumpCoolingDown, MemoryState.Absent),
        ],
        []);

    private static ActivityGraph Ramming() => new(
        Ram,
        [
            (0, new GoatRamBehavior()),
            (1, new PrepareGoatRamBehavior()),
        ],
        [
            (VanillaMemories.TemptingPlayer, MemoryState.Absent),
            (VanillaMemories.BreedTarget, MemoryState.Absent),
            (VanillaMemories.RamCooldownTicks, MemoryState.Absent),
        ],
        []);
}
