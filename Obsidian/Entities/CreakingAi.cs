using Obsidian.API.AI;
using Obsidian.Entities.AI.Brain;

namespace Obsidian.Entities;

/// <summary>
/// The creaking's brain, as vanilla's <c>CreakingAi</c> lays it out: the nearest-living and nearest-player sensors; a
/// core activity that swims while it can move, looks at its look target and walks to its walk target; an idle activity
/// that, once active, picks the nearest player it may attack, glances at any entity near it, and strolls, walks to
/// what it looks at or waits; and a fight activity, while it has a target, that walks to the target until it's in
/// reach, hits it every 40 ticks and drops it once the last scan no longer has it among the players it may attack.
/// </summary>
internal static class CreakingAi
{
    private const float SwimChance = 0.8f;

    private const float IdleSpeed = 0.3f;

    private const float FightSpeed = 1.0f;

    private const int AttackInterval = 40;

    /// <summary>Vanilla's <c>Activity.FIGHT</c>, which the creaking runs while it has a target and can move.</summary>
    internal static readonly BrainActivity Fight = new("fight");

    private static readonly BrainActivity[] Activities = [Fight, BrainActivity.Idle];

    /// <summary>
    /// Builds the creaking's brain on its memory store, drawing the two sensors' first delays from its random.
    /// </summary>
    public static MobBrain CreateBrain(Creaking creaking)
    {
        BrainSensor[] sensors = [new NearestLivingEntitiesSensor(), new NearestPlayersSensor()];
        return new MobBrain(creaking, sensors, [Core(), Idle(), Fighting()]);
    }

    /// <summary>
    /// Vanilla's <c>CreakingAi.updateActivity</c>: idle while it can't move, or else fight while it has a target.
    /// </summary>
    public static void UpdateActivity(Creaking creaking, MobBrain brain)
    {
        if (creaking.CanMove)
            brain.SetFirstValidActivity(Activities);
        else
            brain.UseDefaultActivity();
    }

    private static ActivityGraph Core() => new(
        BrainActivity.Core,
        [
            (0, new SwimBehavior(SwimChance, CanMove, fromFeet: true)),
            (1, new LookAtTargetBehavior(45, 90)),
            (2, new MoveToTargetBehavior()),
        ],
        [],
        []);

    // The gate runs one child, shuffled by weight with its own random.
    private static ActivityGraph Idle()
    {
        var startAttacking = AnimalBehaviors.TriggerIf(
            mob => mob is Creaking { Active: true },
            CombatBehaviors.StartAttacking(NearestAttackablePlayer));
        var idleAbout = new GateBehavior(
            "run_one",
            [],
            [],
            shuffled: true,
            runOne: true,
            [
                (AnimalBehaviors.LandStroll(IdleSpeed), 2),
                (AnimalBehaviors.WalkToLookTarget(IdleSpeed, 3), 2),
                (new DoNothingBehavior(30, 60), 1),
            ]);

        return new ActivityGraph(
            BrainActivity.Idle,
            [
                (10, startAttacking),
                (11, AnimalBehaviors.LookAtSometimes(8, 30, 60)),
                (12, idleAbout),
            ],
            [],
            []);
    }

    private static ActivityGraph Fighting() => new(
        Fight,
        [
            (10, CombatBehaviors.WalkToAttackTargetOutOfReach(FightSpeed)),
            (11, AnimalBehaviors.TriggerIf(CanMove, CombatBehaviors.MeleeAttack(AttackInterval))),
            (12, CombatBehaviors.StopAttackingIfTargetInvalid(IsAttackablePlayer)),
        ],
        [(VanillaMemories.AttackTarget, MemoryState.Present)],
        []);

    private static bool CanMove(Mob mob) => mob is Creaking { CanMove: true };

    private static ILiving? NearestAttackablePlayer(BrainContext context) =>
        context.Memories.TryGet(VanillaMemories.NearestVisibleTargetablePlayer, out var player) ? player : null;

    // Whether the last scan has the target among the players the creaking sees and may attack; a missing scan has none.
    private static bool IsAttackablePlayer(BrainContext context, ILiving target) =>
        target is IPlayer player
        && context.Memories.TryGet(VanillaMemories.NearestVisibleTargetablePlayers, out var players)
        && players.Contains(player);
}
