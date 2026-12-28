using Obsidian.API.AI;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.Entities.AI.Brain;
using Obsidian.WorldData;

namespace Obsidian.Entities;

/// <summary>
/// The nautilus's and zombie nautilus's brains, as vanilla's <c>NautilusAi</c> and <c>ZombieNautilusAi</c> lay them
/// out: a core activity that looks, swims and counts its cooldowns down, an idle one that follows food, picks targets
/// and wanders, and a fight that charges. Only the nautilus panics and breeds.
/// </summary>
internal static class NautilusAi
{
    private const int AngerTicks = 400;

    // UniformInt.of(2400, 3600), both ends included.
    private const int MinAttackCooldown = 2400;
    private const int MaxAttackCooldown = 3600;

    private static readonly BrainActivity Fight = new("fight");

    private static readonly BrainActivity[] Activities = [Fight, BrainActivity.Idle];

    /// <summary>
    /// Builds the brain of either kind on its memory store, drawing its five sensors' first delays from its random.
    /// </summary>
    public static MobBrain CreateBrain(Nautilus nautilus)
    {
        BrainSensor[] sensors =
        [
            new NearestLivingEntitiesSensor(),
            new AdultSensor(),
            new NearestPlayersSensor(),
            new HurtBySensor(),
            TemptingSensor.Nautilus(),
        ];
        var undead = nautilus is ZombieNautilus;
        var brain = new MobBrain(nautilus, sensors, [Core(undead), Idle(undead), Fighting(undead)]);

        // No behaviour or sensor names it, but the search for a target reads it.
        nautilus.MemoryStore.Register(VanillaMemories.AngryAt);
        return brain;
    }

    public static void UpdateActivity(MobBrain brain) => brain.SetFirstValidActivity(Activities);

    /// <summary>
    /// Vanilla's <c>NautilusAi.initMemories</c>: how long a new nautilus waits before it looks for a target.
    /// </summary>
    public static void InitMemories(Nautilus nautilus, IRandomSource random) => nautilus.MemoryStore.Set(
        VanillaMemories.AttackTargetCooldown,
        MinAttackCooldown + random.NextInt(MaxAttackCooldown - MinAttackCooldown + 1));

    /// <summary>
    /// Vanilla's <c>NautilusAi.setAngerTarget</c>: makes <paramref name="attacker"/>, if the nautilus may attack it,
    /// what it goes for in the next 400 ticks. It never attacks its owner, vanilla's <c>TamableAnimal.canAttack</c>.
    /// </summary>
    public static void SetAngerTarget(Nautilus nautilus, ILiving attacker)
    {
        if (attacker.Uuid == nautilus.Owner || !VanillaSensor.IsAttackableIgnoringSight(nautilus, attacker))
            return;

        nautilus.MemoryStore.Erase(VanillaMemories.CantReachWalkTargetSince);
        nautilus.MemoryStore.Set(VanillaMemories.AngryAt, attacker.Uuid, AngerTicks);
    }

    private static ActivityGraph Core(bool undead)
    {
        List<BrainBehavior> behaviors = undead ? [] : [new AnimalPanicBehavior(1.6f)];
        behaviors.Add(new LookAtTargetBehavior(45, 90));
        behaviors.Add(new MoveToTargetBehavior());
        behaviors.Add(new CountDownCooldownBehavior(VanillaMemories.TemptationCooldownTicks));
        behaviors.Add(new CountDownCooldownBehavior(VanillaMemories.ChargeCooldownTicks));
        behaviors.Add(new CountDownCooldownBehavior(VanillaMemories.AttackTargetCooldown));

        return new ActivityGraph(BrainActivity.Core, InOrder(behaviors, first: 0), [], []);
    }

    private static ActivityGraph Idle(bool undead)
    {
        List<BrainBehavior> behaviors = undead ? [] : [new AnimalMakeLoveBehavior(EntityType.Nautilus, speed: 0.4f)];
        behaviors.Add(new FollowTemptationBehavior(
            undead ? 0.9f : 1.3f,
            mob => mob is AgeableMob { IsBaby: true } ? 2.5 : 3.5));
        behaviors.Add(CombatBehaviors.StartAttacking(FindTarget));
        behaviors.Add(Wander());

        return new ActivityGraph(BrainActivity.Idle, InOrder(behaviors, first: 1), [], []);
    }

    private static ActivityGraph Fighting(bool undead) => new(
        Fight,
        [
            (0, new ChargeAttackBehavior(
                cooldown: 80,
                speed: undead ? 0.5f : 0.6f,
                knockback: 2,
                maxChargeDistance: 12,
                maxTargetDistance: 11,
                sound: undead ? "minecraft:entity.zombie_nautilus.dash" : "minecraft:entity.nautilus.dash")),
        ],
        [
            (VanillaMemories.AttackTarget, MemoryState.Present),
            (VanillaMemories.TemptingPlayer, MemoryState.Absent),
            (VanillaMemories.BreedTarget, MemoryState.Absent),
            (VanillaMemories.ChargeCooldownTicks, MemoryState.Absent),
        ],
        []);

    // Each behaviour at the priority after the one before it.
    private static (int, BrainBehavior)[] InOrder(List<BrainBehavior> behaviors, int first) =>
        [.. behaviors.Select((behavior, index) => (first + index, behavior))];

    // Vanilla's findNearestValidAttackTarget: whoever angered it, or else, once its cooldown is over and one time in
    // two, the nearest prey it sees. Both draws are the level's, the new cooldown first, and the cooldown restarts
    // whether or not a target comes out of it.
    private static ILiving? FindTarget(BrainContext context)
    {
        var nautilus = (Nautilus)context.Mob;
        var memories = context.Memories;
        var mayHunt = !memories.Has(VanillaMemories.BreedTarget)
            && nautilus.InWater
            && !nautilus.IsBaby
            && nautilus.Owner == Guid.Empty;
        if (!mayHunt)
            return null;

        if (memories.TryGet(VanillaMemories.AngryAt, out var uuid)
            && context.Level.FindEntity(uuid) is ILiving attacker
            && IsInWater(nautilus, attacker)
            && VanillaSensor.IsAttackableIgnoringSight(nautilus, attacker))
        {
            return attacker;
        }

        if (memories.Has(VanillaMemories.AttackTargetCooldown))
            return null;

        float chance;
        var random = context.Level.GrowthRandom;
        lock (random)
        {
            InitMemories(nautilus, random);
            chance = random.NextFloat();
        }

        if (chance < 0.5f || !memories.TryGet(VanillaMemories.VisibleMobs, out var visible))
            return null;

        return visible.FindClosest(entity =>
            entity is Mob prey
            && TagsRegistry.EntityType.NautilusHostiles.Entries.Contains(prey.TypeId)
            && prey.InWater);
    }

    // Obsidian doesn't track a player's contact with water, so its box is checked against the level's.
    private static bool IsInWater(Nautilus nautilus, ILiving entity) => entity is Mob mob
        ? mob.InWater
        : nautilus.Terrain.ContainsFluid(entity.Dimension.CreateBBFromPosition(entity.Position), water: true);

    // Tries a stroll and then a walk to what it looks at, in that order, while it has nowhere to go.
    private static GateBehavior Wander() => new(
        "gate",
        [(VanillaMemories.WalkTarget, MemoryState.Absent)],
        [],
        shuffled: false,
        runOne: false,
        [(AnimalBehaviors.SwimStroll(1.0f), 2), (AnimalBehaviors.WalkToLookTarget(1.0f, 3), 3)]);
}
