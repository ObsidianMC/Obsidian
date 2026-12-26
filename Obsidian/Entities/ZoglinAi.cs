using Obsidian.API.AI;
using Obsidian.Entities.AI.Brain;

namespace Obsidian.Entities;

/// <summary>
/// The zoglin's brain, as vanilla's <c>Zoglin</c> lays it out: the nearest-living and nearest-player sensors; a core
/// activity that looks at its look target and walks to its walk target; an idle activity that picks the nearest
/// visible living entity it may attack (no zoglin or creeper), glances at any entity near it, and strolls, walks to
/// what it looks at or waits; and a fight activity, while it has a target, that walks to the target until it's in
/// reach, hits it every 40 ticks (15 for a baby) and drops it once it's no longer a valid one.
/// </summary>
internal static class ZoglinAi
{
    private const float IdleSpeed = 0.4f;

    private const float FightSpeed = 1.0f;

    private const int AdultAttackInterval = 40;

    private const int BabyAttackInterval = 15;

    /// <summary>Vanilla's <c>Activity.FIGHT</c>, which the zoglin runs while it has a target.</summary>
    internal static readonly BrainActivity Fight = new("fight");

    private static readonly BrainActivity[] Activities = [Fight, BrainActivity.Idle];

    /// <summary>
    /// Builds the zoglin's brain on its memory store, drawing the two sensors' first delays from its random.
    /// </summary>
    public static MobBrain CreateBrain(Zoglin zoglin)
    {
        BrainSensor[] sensors = [new NearestLivingEntitiesSensor(), new NearestPlayersSensor()];
        return new MobBrain(zoglin, sensors, [Core(), Idle(), Fighting()]);
    }

    /// <summary>
    /// Vanilla's <c>Zoglin.updateActivity</c>: fight while it has a target, or else idle, growling as it starts to
    /// fight; it's aggressive while it has a target.
    /// </summary>
    public static void UpdateActivity(Zoglin zoglin, MobBrain brain)
    {
        var wasFighting = brain.Activity == Fight;
        brain.SetFirstValidActivity(Activities);
        if (brain.Activity == Fight && !wasFighting)
            zoglin.PlayMobSound("angry");

        zoglin.SetAggressive(zoglin.Target is not null);
    }

    private static ActivityGraph Core() => new(
        BrainActivity.Core,
        [
            (0, new LookAtTargetBehavior(45, 90)),
            (1, new MoveToTargetBehavior()),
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
                (AnimalBehaviors.LandStroll(IdleSpeed), 2),
                (AnimalBehaviors.WalkToLookTarget(IdleSpeed, 3), 2),
                (new DoNothingBehavior(30, 60), 1),
            ]);

        return new ActivityGraph(
            BrainActivity.Idle,
            [
                (10, CombatBehaviors.StartAttacking(FindNearestValidAttackTarget)),
                (11, AnimalBehaviors.LookAtSometimes(8, 30, 60)),
                (12, idleAbout),
            ],
            [],
            []);
    }

    private static ActivityGraph Fighting()
    {
        var adultAttack = AnimalBehaviors.TriggerIf(
            mob => mob is Zoglin { IsBaby: false },
            CombatBehaviors.MeleeAttack(AdultAttackInterval));
        var babyAttack = AnimalBehaviors.TriggerIf(
            mob => mob is Zoglin { IsBaby: true },
            CombatBehaviors.MeleeAttack(BabyAttackInterval));

        return new ActivityGraph(
            Fight,
            [
                (10, CombatBehaviors.WalkToAttackTargetOutOfReach(FightSpeed)),
                (11, adultAttack),
                (12, babyAttack),
                (13, CombatBehaviors.StopAttackingIfTargetInvalid()),
            ],
            [(VanillaMemories.AttackTarget, MemoryState.Present)],
            []);
    }

    // Vanilla's Zoglin.findNearestValidAttackTarget: the nearest entity the last scan saw that's no zoglin or creeper
    // and that the zoglin could attack (Sensor.isEntityAttackable).
    private static ILiving? FindNearestValidAttackTarget(BrainContext context)
    {
        if (!context.Memories.TryGet(VanillaMemories.VisibleMobs, out var visible))
            return null;

        var mob = context.Mob;
        return visible.FindClosest(entity =>
            entity.Type is not (EntityType.Zoglin or EntityType.Creeper)
            && VanillaSensor.IsAttackable(mob, entity));
    }
}
