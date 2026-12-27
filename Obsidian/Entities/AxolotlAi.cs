using Obsidian.API.AI;
using Obsidian.Entities.AI.Brain;

namespace Obsidian.Entities;

/// <summary>
/// The axolotl's brain, as vanilla's <c>AxolotlAi</c> lays it out: a core activity that looks, walks and counts its
/// play-dead and temptation ticks down; an idle one that breeds, follows, picks targets, finds water and wanders; a
/// fight activity while it has a target; and a play-dead one, which nothing but its own end interrupts.
/// </summary>
internal static class AxolotlAi
{
    private const float IdleSpeedInWater = 0.5f;

    private const float FollowSpeedInWater = 0.6f;

    // On land every one of its walks is this slow.
    private const float LandSpeed = 0.15f;

    private const float BreedSpeed = 0.2f;

    private const int WaterSearchRange = 6;

    private const int AttackInterval = 20;

    // How long it leaves its prey alone after a fight, whatever it fought and however that ended.
    private const int HuntingCooldownTicks = 2400;

    private static readonly BrainActivity Fight = new("fight");

    private static readonly BrainActivity PlayDead = new("play_dead");

    private static readonly BrainActivity[] Activities = [PlayDead, Fight, BrainActivity.Idle];

    /// <summary>
    /// Builds the axolotl's brain on its memory store, drawing its five sensors' first delays from its random.
    /// </summary>
    public static MobBrain CreateBrain(Axolotl axolotl)
    {
        BrainSensor[] sensors =
        [
            new NearestLivingEntitiesSensor(),
            new AdultSensor(),
            new HurtBySensor(),
            new AxolotlAttackablesSensor(),
            TemptingSensor.Food(axolotl.IsFood),
        ];
        return new MobBrain(axolotl, sensors, [Core(), Idle(), Fighting(), PlayingDead()]);
    }

    /// <summary>
    /// Vanilla's <c>AxolotlAi.updateActivity</c>: unless it plays dead, the first activity of play dead, fight and idle
    /// that it can run. Leaving a fight starts the hunting cooldown and drops a target it still has, which is the mob's
    /// target, so it changes through <see cref="MobBrain.ChangeTarget"/> rather than as a memory the activity erases.
    /// </summary>
    public static void UpdateActivity(MobBrain brain)
    {
        if (brain.IsActive(PlayDead))
            return;

        var fought = brain.IsActive(Fight);
        brain.SetFirstValidActivity(Activities);
        if (!fought || brain.IsActive(Fight))
            return;

        brain.Mob.MemoryStore.Set(VanillaMemories.HasHuntingCooldown, true, HuntingCooldownTicks);
        if (brain.Mob.Target is not null)
            brain.ChangeTarget(null, TargetReason.Forgotten);
    }

    private static ActivityGraph Core() => new(
        BrainActivity.Core,
        [
            (0, new LookAtTargetBehavior(45, 90)),
            (1, new MoveToTargetBehavior()),
            (2, AxolotlBehaviors.ValidatePlayDead()),
            (3, new CountDownCooldownBehavior(VanillaMemories.TemptationCooldownTicks)),
        ],
        [],
        []);

    private static ActivityGraph Idle()
    {
        // The gate runs one child, shuffled by weight with its own random.
        var follow = new GateBehavior(
            "run_one",
            [],
            [],
            shuffled: true,
            runOne: true,
            [
                (new FollowTemptationBehavior(IdleSpeedInWater, speedOf: IdleSpeed), 1),
                (AnimalBehaviors.FollowAdult(5, 16, FollowSpeed), 1),
            ]);

        // This one tries its children in order, every one of them, so it never shuffles or draws.
        var wander = new GateBehavior(
            "gate",
            [(VanillaMemories.WalkTarget, MemoryState.Absent)],
            [],
            shuffled: false,
            runOne: false,
            [
                (AnimalBehaviors.SwimStroll(IdleSpeedInWater), 2),
                (AnimalBehaviors.TriggerIf(mob => !mob.InWater, AnimalBehaviors.LandStroll(LandSpeed)), 2),
                (AnimalBehaviors.TriggerIf(LooksWithinItsElement, AnimalBehaviors.WalkToLookTarget(IdleSpeed, 3)), 3),
                (AnimalBehaviors.TriggerIf("in_water", mob => mob.InWater), 5),
                (AnimalBehaviors.TriggerIf("on_ground", mob => mob.MovementFlags.HasFlag(MovementFlags.OnGround)), 5),
            ]);

        return new ActivityGraph(
            BrainActivity.Idle,
            [
                (0, AnimalBehaviors.LookAtSometimes(EntityType.Player, 6, 30, 60)),
                (1, new AnimalMakeLoveBehavior(EntityType.Axolotl, speed: BreedSpeed)),
                (2, follow),
                (3, CombatBehaviors.StartAttacking(FindTarget)),
                (3, AxolotlBehaviors.TryFindWater(WaterSearchRange, LandSpeed)),
                (4, wander),
            ],
            [],
            []);
    }

    private static ActivityGraph Fighting() => new(
        Fight,
        [
            (0, CombatBehaviors.StopAttackingIfTargetInvalid(
                onStopped: (context, target) => ((Axolotl)context.Mob).ThankHelper(target))),
            (1, CombatBehaviors.WalkToAttackTargetOutOfReach(FollowSpeed)),
            (2, CombatBehaviors.MeleeAttack(AttackInterval)),
            (3, CombatBehaviors.ForgetTargetIf(IsBreeding)),
        ],
        [(VanillaMemories.AttackTarget, MemoryState.Present)],
        []);

    private static ActivityGraph PlayingDead() => new(
        PlayDead,
        [
            (0, new PlayDeadBehavior()),
            (1, AnimalBehaviors.EraseMemoryIf(IsBreeding, VanillaMemories.PlayDeadTicks)),
        ],
        [(VanillaMemories.PlayDeadTicks, MemoryState.Present)],
        [VanillaMemories.PlayDeadTicks]);

    private static float IdleSpeed(Mob mob) => mob.InWater ? IdleSpeedInWater : LandSpeed;

    private static float FollowSpeed(Mob mob) => mob.InWater ? FollowSpeedInWater : LandSpeed;

    private static bool IsBreeding(Mob mob) => mob.MemoryStore.Has(VanillaMemories.BreedTarget);

    private static ILiving? FindTarget(BrainContext context) =>
        !IsBreeding(context.Mob) && context.Memories.TryGet(VanillaMemories.NearestAttackable, out var target)
            ? target
            : null;

    // Whether what it looks at is in water as it is itself, or out of it as it is.
    private static bool LooksWithinItsElement(Mob mob) =>
        mob.MemoryStore.TryGet(VanillaMemories.LookTarget, out var look)
        && AxolotlBehaviors.IsWater(mob, AnimalBehaviors.CellOf(look)) == mob.InWater;
}
