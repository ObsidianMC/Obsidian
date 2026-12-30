using Obsidian.API.AI;
using Obsidian.Entities.AI.Brain;

namespace Obsidian.Entities;

/// <summary>
/// The breeze's brain, as vanilla's <c>BreezeAi</c> lays it out: the nearest-living, hurt-by, nearest-player and breeze
/// attack sensors; a core activity that swims and looks at its look target; an idle activity that picks a target,
/// slides to its walk target and strolls or waits; and a fight activity while it has a target and nowhere to slide to.
/// The fight activity drops a target it can no longer attack, jumps to a place behind it, gets ready to shoot where it
/// can't move, or picks a place to slide to. It doesn't shoot yet.
/// </summary>
internal static class BreezeAi
{
    private const float StrollSpeed = 0.6f;

    // How many times in a row the breeze may find its target out of reach or sight before it gives it up.
    private const int AttackGrace = 100;

    /// <summary>Vanilla's <c>Activity.FIGHT</c>, which the breeze's brain starts in.</summary>
    internal static readonly BrainActivity Fight = new("fight");

    private static readonly BrainActivity[] Activities = [Fight, BrainActivity.Idle];

    // The memories only vanilla's shooting uses. They're registered here, so that a saved breeze's are loaded and
    // saved, until behaviours of the fight activity name them.
    private static readonly MemoryKey[] FightMemories =
    [
        VanillaMemories.BreezeShootCharging,
        VanillaMemories.BreezeShootRecover,
        VanillaMemories.BreezeShootCooldown,
    ];

    /// <summary>
    /// Builds the breeze's brain on its memory store, drawing the four sensors' first delays from its random. It starts
    /// in the fight activity, as vanilla's does, whether or not it has a target.
    /// </summary>
    public static MobBrain CreateBrain(Breeze breeze)
    {
        foreach (var key in FightMemories)
        {
            breeze.MemoryStore.Register(key);
        }

        BrainSensor[] sensors =
        [
            new NearestLivingEntitiesSensor(),
            new HurtBySensor(),
            new NearestPlayersSensor(),
            new BreezeAttackEntitySensor(),
        ];
        var brain = new MobBrain(breeze, sensors, [Core(), Idle(), Fighting()])
        {
            DefaultActivity = Fight
        };
        brain.UseDefaultActivity();
        return brain;
    }

    /// <summary>Vanilla's <c>BreezeAi.updateActivity</c>: fight if its conditions hold, or else idle.</summary>
    public static void UpdateActivity(MobBrain brain) => brain.SetFirstValidActivity(Activities);

    private static ActivityGraph Core() => new(
        BrainActivity.Core,
        [
            (0, new SwimBehavior(0.8f, isInDeepWater: mob => ((Breeze)mob).InDeepWater)),
            (1, new LookAtTargetBehavior(45, 90)),
        ],
        [],
        []);

    // The gate runs one child, shuffled by weight with its own random.
    private static ActivityGraph Idle()
    {
        var idleAbout = new GateBehavior(
            "run_one",
            [],
            [],
            shuffled: true,
            runOne: true,
            [
                (new DoNothingBehavior(20, 100), 1),
                (AnimalBehaviors.LandStroll(StrollSpeed), 2),
            ]);

        return new ActivityGraph(
            BrainActivity.Idle,
            [
                (0, CombatBehaviors.StartAttacking(FindNearestAttackable)),
                (1, CombatBehaviors.StartAttacking(FindAttacker)),
                (2, new BreezeSlideBehavior()),
                (3, idleAbout),
            ],
            [],
            []);
    }

    private static ActivityGraph Fighting() => new(
        Fight,
        [
            (0, CombatBehaviors.StopAttackingIfTargetInvalid(KeepsTarget())),
            (2, new BreezeLongJumpBehavior()),
            (3, new BreezeShootWhenStuckBehavior()),
            (4, new BreezeSlidePlanner()),
        ],
        [
            (VanillaMemories.AttackTarget, MemoryState.Present),
            (VanillaMemories.WalkTarget, MemoryState.Absent),
        ],
        []);

    // Vanilla's Sensor.wasEntityAttackableLastNTicks. The count is the behaviour's own: a new target takes over what
    // the last one left of it.
    private static Func<BrainContext, ILiving, bool> KeepsTarget()
    {
        var grace = 0;
        return (context, target) =>
        {
            if (VanillaSensor.IsAttackable(context.Mob, target))
            {
                grace = AttackGrace;
                return true;
            }

            grace--;
            return grace >= 0;
        };
    }

    private static ILiving? FindNearestAttackable(BrainContext context) =>
        context.Memories.TryGet(VanillaMemories.NearestAttackable, out var nearest) ? nearest : null;

    // Vanilla's Breeze.getHurtBy: the living entity behind the damage the breeze remembers.
    private static ILiving? FindAttacker(BrainContext context) =>
        context.Memories.TryGet(VanillaMemories.HurtBy, out var damage) ? damage.Attacker as ILiving : null;
}
