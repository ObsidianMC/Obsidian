using Obsidian.API.AI;
using Obsidian.Entities.AI.Brain;

namespace Obsidian.Entities;

/// <summary>
/// The warden's brain, as vanilla's <c>WardenAi</c> lays it out: the nearest-player and warden sensors; a core activity
/// that swims, looks at what it suspects and walks to its walk target; and seven more, of which it runs the first whose
/// entry memories hold. The idle one chooses whom to roar at, sniffs, and strolls or waits. The others have no
/// behaviours here yet, but are chosen as vanilla's are.
/// </summary>
internal static class WardenAi
{
    private const float StrollSpeed = 0.5f;

    private static readonly BrainActivity Emerge = new("emerge");
    private static readonly BrainActivity Dig = new("dig");
    private static readonly BrainActivity Roar = new("roar");
    private static readonly BrainActivity Fight = new("fight");
    private static readonly BrainActivity Investigate = new("investigate");
    private static readonly BrainActivity Sniff = new("sniff");

    // In the order they're tried.
    private static readonly BrainActivity[] Activities =
        [Emerge, Dig, Roar, Fight, Investigate, Sniff, BrainActivity.Idle];

    // The memories no sensor or behaviour of the brain registers. Those vanilla saves load and save with the warden.
    private static readonly MemoryKey[] memories =
    [
        VanillaMemories.NearestVisibleNemesis,
        VanillaMemories.AttackCoolingDown,
        VanillaMemories.IsEmerging,
        VanillaMemories.DigCooldown,
        VanillaMemories.TouchCooldown,
        VanillaMemories.VibrationCooldown,
        VanillaMemories.RecentProjectile,
        VanillaMemories.RoarSoundDelay,
        VanillaMemories.RoarSoundCooldown,
        VanillaMemories.SonicBoomCooldown,
        VanillaMemories.SonicBoomSoundDelay,
        VanillaMemories.SonicBoomSoundCooldown,
    ];

    /// <summary>
    /// Builds the warden's brain on its memory store, drawing the two sensors' first delays from its random.
    /// </summary>
    public static MobBrain CreateBrain(Warden warden)
    {
        foreach (var key in memories)
        {
            warden.MemoryStore.Register(key);
        }

        BrainSensor[] sensors = [new NearestPlayersSensor(), new WardenEntitySensor()];
        ActivityGraph[] activities =
        [
            Core(),
            Emerging(),
            Digging(),
            Idle(),
            Roaring(),
            Fighting(),
            Investigating(),
            Sniffing(),
        ];
        return new MobBrain(warden, sensors, activities);
    }

    /// <summary>
    /// Vanilla's <c>WardenAi.updateActivity</c>: the first activity whose entry memories hold. Leaving a fight drops a
    /// target the warden still has, which is the mob's target, so it changes through
    /// <see cref="MobBrain.ChangeTarget"/> rather than as a memory the activity erases.
    /// </summary>
    public static void UpdateActivity(MobBrain brain)
    {
        var fought = brain.IsActive(Fight);
        brain.SetFirstValidActivity(Activities);
        if (fought && !brain.IsActive(Fight) && brain.Mob.Target is not null)
            brain.ChangeTarget(null, TargetReason.Forgotten);
    }

    // Vanilla's getFluidJumpThreshold, for a mob whose eyes are no lower than it. The water's depth is the one the tick
    // began with, as vanilla measures it before the brain runs.
    private static bool IsInDeepWater(Mob warden) => warden.WaterHeight > 0.4;
    private static ActivityGraph Core() => new(
        BrainActivity.Core,
        [
            (0, new SwimBehavior(0.8f, isInDeepWater: IsInDeepWater)),
            (1, WardenBehaviors.LookAtSuspicion()),
            (2, new LookAtTargetBehavior(45, 90)),
            (3, new MoveToTargetBehavior()),
        ],
        [],
        []);

    // The gate runs one child, shuffled by weight with its own random.
    private static ActivityGraph Idle()
    {
        var idleAbout = new GateBehavior(
            "run_one",
            [(VanillaMemories.IsSniffing, MemoryState.Absent)],
            [],
            shuffled: true,
            runOne: true,
            [
                (AnimalBehaviors.LandStroll(StrollSpeed), 2),
                (new DoNothingBehavior(30, 60), 1),
            ]);

        return new ActivityGraph(
            BrainActivity.Idle,
            [
                (10, WardenBehaviors.ChooseRoarTarget()),
                (11, WardenBehaviors.TryToSniff()),
                (12, idleAbout),
            ],
            [],
            []);
    }

    // Still without its behaviour, which belongs at priority 5.
    private static ActivityGraph Emerging() => new(
        Emerge,
        [],
        [(VanillaMemories.IsEmerging, MemoryState.Present)],
        [VanillaMemories.IsEmerging]);

    // Still without its behaviours: getting off what it rides at priority 0, and digging at 1.
    private static ActivityGraph Digging() => new(
        Dig,
        [],
        [
            (VanillaMemories.RoarTarget, MemoryState.Absent),
            (VanillaMemories.DigCooldown, MemoryState.Absent),
        ],
        []);

    // Still without its behaviour, which belongs at priority 10. Warden.ChooseTargetAsync stands in for it.
    private static ActivityGraph Roaring() => new(
        Roar,
        [],
        [(VanillaMemories.RoarTarget, MemoryState.Present)],
        [VanillaMemories.RoarTarget]);

    // Still without its behaviours, which belong at priorities 10 to 15. Warden.TickAttackAsync stands in for them. The
    // attack target it would erase as it ends goes in UpdateActivity.
    private static ActivityGraph Fighting() => new(
        Fight,
        [],
        [(VanillaMemories.AttackTarget, MemoryState.Present)],
        []);

    // Still without the walk to the disturbance, which belongs at priority 6, after the choice of a roar target.
    private static ActivityGraph Investigating() => new(
        Investigate,
        [(5, WardenBehaviors.ChooseRoarTarget())],
        [(VanillaMemories.DisturbanceLocation, MemoryState.Present)],
        [VanillaMemories.DisturbanceLocation]);

    // Still without the sniff itself, which belongs at priority 6, after the choice of a roar target.
    private static ActivityGraph Sniffing() => new(
        Sniff,
        [(5, WardenBehaviors.ChooseRoarTarget())],
        [(VanillaMemories.IsSniffing, MemoryState.Present)],
        [VanillaMemories.IsSniffing]);
}
