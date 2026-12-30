using Obsidian.API.AI;
using Obsidian.Entities.AI.Brain;

namespace Obsidian.Entities;

/// <summary>
/// The warden's brain, as vanilla's <c>WardenAi</c> lays it out: the nearest-player and warden sensors; a core activity
/// that swims, looks at what it suspects and walks to its walk target; and seven more, of which it runs the first whose
/// entry memories hold. The idle one chooses whom to roar at, sniffs, and strolls or waits; it emerges, digs away,
/// walks to what disturbed it and sniffs as vanilla's does. It roars at whom it chose, and fights its target up close.
/// Its sonic boom isn't a behaviour here yet: <see cref="Warden"/>'s own tick stands in for it.
/// </summary>
internal static class WardenAi
{
    private const float StrollSpeed = 0.5f;
    private const float FightSpeed = 1.2f;

    // How long the warden waits between two hits, in ticks.
    private const int MeleeCooldown = 18;

    private static readonly BrainActivity Emerge = new("emerge");
    private static readonly BrainActivity Dig = new("dig");
    private static readonly BrainActivity Roar = new("roar");
    private static readonly BrainActivity Fight = new("fight");
    private static readonly BrainActivity Investigate = new("investigate");
    private static readonly BrainActivity Sniff = new("sniff");

    // In the order they're tried.
    private static readonly BrainActivity[] Activities =
        [Emerge, Dig, Roar, Fight, Investigate, Sniff, BrainActivity.Idle];

    // The memories the warden's brain is given whichever behaviours register them; the roar's and the fight's register
    // some of these as well. Only the ones vanilla has a codec for are saved and loaded with the warden.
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
    /// <remarks>The change runs once the activity is chosen, before the warden's controls.</remarks>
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

    private static ActivityGraph Emerging() => new(
        Emerge,
        [(5, new WardenEmergeBehavior())],
        [(VanillaMemories.IsEmerging, MemoryState.Present)],
        [VanillaMemories.IsEmerging]);

    private static ActivityGraph Digging() => new(
        Dig,
        [
            (0, new ForceUnmountBehavior()),
            (1, new WardenDigBehavior()),
        ],
        [
            (VanillaMemories.RoarTarget, MemoryState.Absent),
            (VanillaMemories.DigCooldown, MemoryState.Absent),
        ],
        []);

    private static ActivityGraph Roaring() => new(
        Roar,
        [(10, new WardenRoarBehavior())],
        [(VanillaMemories.RoarTarget, MemoryState.Present)],
        [VanillaMemories.RoarTarget]);

    // The sonic boom belongs at priority 14. Warden.TickSonicBoomAsync stands in for it. The attack target the activity
    // would erase as it ends goes in UpdateActivity.
    private static ActivityGraph Fighting() => new(
        Fight,
        [
            (10, WardenFightBehaviors.PutOffDigging()),
            (11, WardenFightBehaviors.StopAttackingInvalidTarget()),
            (12, WardenFightBehaviors.LookAtTarget()),
            (13, CombatBehaviors.WalkToAttackTargetOutOfReach(FightSpeed)),
            (15, CombatBehaviors.MeleeAttack(MeleeCooldown)),
        ],
        [(VanillaMemories.AttackTarget, MemoryState.Present)],
        []);

    private static ActivityGraph Investigating() => new(
        Investigate,
        [
            (5, WardenBehaviors.ChooseRoarTarget()),
            (6, WardenSniffBehaviors.ApproachDisturbance()),
        ],
        [(VanillaMemories.DisturbanceLocation, MemoryState.Present)],
        [VanillaMemories.DisturbanceLocation]);

    private static ActivityGraph Sniffing() => new(
        Sniff,
        [
            (5, WardenBehaviors.ChooseRoarTarget()),
            (6, new WardenSniffingBehavior()),
        ],
        [(VanillaMemories.IsSniffing, MemoryState.Present)],
        [VanillaMemories.IsSniffing]);
}
