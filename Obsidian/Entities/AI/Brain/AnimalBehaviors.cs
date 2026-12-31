using Obsidian.API.AI;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.WorldData.Fluids;

namespace Obsidian.Entities.AI.Brain;

/// <summary>
/// The brain behaviours animals share: panic, looking and walking at targets, cooldown counting, temptation and
/// strolls. Each matches vanilla's behaviour of the same job, its memory conditions and its random draws; the stream
/// of every draw is named where it's made.
/// </summary>
internal static class AnimalBehaviors
{
    /// <summary>
    /// A walk target's position as vanilla's trackers give it: a block's center, a point, or an entity's feet or eyes.
    /// </summary>
    public static VectorD PositionOf(PositionTarget target) => target switch
    {
        PositionTarget.Block block => new VectorD(block.Position.X + 0.5, block.Position.Y + 0.5, block.Position.Z + 0.5),
        PositionTarget.Point point => point.Position,
        PositionTarget.Entity { TrackEyeHeight: true } entity => LookControl.EyePosition(entity.Target),
        PositionTarget.Entity entity => entity.Target.Position,
        _ => throw new ArgumentOutOfRangeException(nameof(target)),
    };

    /// <summary>
    /// The block a target is in, vanilla's <c>currentBlockPosition</c>: an entity's is the block at its feet, even when
    /// it's tracked at its eyes, unless it's targeted at its eyes, as vanilla's <c>EntityTracker</c> gives it.
    /// </summary>
    public static Vector CellOf(PositionTarget target)
    {
        var position = target switch
        {
            PositionTarget.Entity { TargetEyeHeight: true } entity => LookControl.EyePosition(entity.Target),
            PositionTarget.Entity entity => entity.Target.Position,
            _ => PositionOf(target),
        };
        return (Vector)position.Floor();
    }

    /// <summary>
    /// A walk target at a position's block, as vanilla's <c>WalkTarget(Vec3, …)</c> makes one.
    /// </summary>
    public static WalkTarget WalkToBlock(VectorD position, float speed, int closeEnough) =>
        new(new PositionTarget.Block((Vector)position.Floor()), speed, closeEnough);

    /// <summary>
    /// Whether a mob can see a target, vanilla's <c>PositionTracker.isVisibleBy</c>: a block or point always; a living
    /// entity while it lives and the mob's last scan of visible living entities holds it.
    /// </summary>
    public static bool IsVisibleBy(PositionTarget target, MobMemories memories)
    {
        if (target is not PositionTarget.Entity { Target: ILiving living })
            return true;

        if (living.Health <= 0 || living is Mob { IsRemoved: true })
            return false;

        return memories.TryGet(VanillaMemories.VisibleMobs, out var visible) && visible.Contains(living);
    }

    /// <summary>
    /// Vanilla's <c>SetEntityLookTargetSometimes</c>, for one entity type: now and then looks at the nearest visible
    /// one within <paramref name="maxDistance"/>. With one in reach, a countdown starts at a time drawn from the
    /// level's random, between <paramref name="minInterval"/> and <paramref name="maxInterval"/>; when it runs out, the
    /// mob looks.
    /// </summary>
    public static OneShotBehavior LookAtSometimes(
        EntityType type,
        float maxDistance,
        int minInterval,
        int maxInterval) =>
        LookAtSometimes(entity => entity.Type == type, maxDistance, minInterval, maxInterval);

    /// <summary>
    /// Vanilla's <c>SetEntityLookTargetSometimes</c> for any living entity, as the zoglin's idle activity builds it.
    /// </summary>
    public static OneShotBehavior LookAtSometimes(float maxDistance, int minInterval, int maxInterval) =>
        LookAtSometimes(_ => true, maxDistance, minInterval, maxInterval);

    private static OneShotBehavior LookAtSometimes(
        Func<ILiving, bool> accepts,
        float maxDistance,
        int minInterval,
        int maxInterval)
    {
        var maxDistanceSquared = maxDistance * maxDistance;
        var ticksUntilNextStart = 0;
        return new OneShotBehavior(
            "look_at_sometimes",
            [(VanillaMemories.LookTarget, MemoryState.Absent), (VanillaMemories.VisibleMobs, MemoryState.Present)],
            context =>
            {
                var mob = context.Mob;
                context.Memories.TryGet(VanillaMemories.VisibleMobs, out var visible);
                var target = visible!.FindClosest(entity =>
                    accepts(entity)
                    && (entity.Position - mob.Position).MagnitudeSquared() <= maxDistanceSquared);
                if (target is null)
                    return false;

                // The ticker: a draw from the level's random when it's idle, then a count down to the look.
                if (ticksUntilNextStart == 0)
                {
                    ticksUntilNextStart = minInterval + context.NextLevelInt(maxInterval - minInterval + 1) - 1;
                    return false;
                }

                ticksUntilNextStart--;
                if (ticksUntilNextStart != 0)
                    return false;

                context.Memories.Set(VanillaMemories.LookTarget, new PositionTarget.Entity(target, true));
                return true;
            });
    }

    /// <summary>
    /// Vanilla's <c>RandomStroll.swim</c>: in water and without a walk target, picks a swim position, or erases the
    /// walk target when there's none. Its search draws from the mob's random.
    /// </summary>
    public static OneShotBehavior SwimStroll(float speed) => new(
        "swim_stroll",
        [(VanillaMemories.WalkTarget, MemoryState.Absent)],
        context =>
        {
            if (context.Mob is not PathfinderMob mob || !mob.InWater)
                return false;

            var position = SwimPosition(mob);
            context.Memories.Set(
                VanillaMemories.WalkTarget,
                position is VectorD point ? WalkToBlock(point, speed, 0) : null);
            return true;
        });

    /// <summary>
    /// Vanilla's <c>SetWalkTargetFromLookTarget</c>: without a walk target, walks to what the mob looks at.
    /// </summary>
    public static OneShotBehavior WalkToLookTarget(float speed, int closeEnough) =>
        WalkToLookTarget(_ => speed, closeEnough);

    /// <summary>
    /// <see cref="WalkToLookTarget(float, int)"/> at a speed the mob's state decides, as an amphibian's.
    /// </summary>
    public static OneShotBehavior WalkToLookTarget(Func<Mob, float> speedOf, int closeEnough) => new(
        "walk_to_look_target",
        [(VanillaMemories.WalkTarget, MemoryState.Absent), (VanillaMemories.LookTarget, MemoryState.Present)],
        context =>
        {
            context.Memories.TryGet(VanillaMemories.LookTarget, out var look);
            context.Memories.Set(VanillaMemories.WalkTarget, new WalkTarget(look!, speedOf(context.Mob), closeEnough));
            return true;
        });

    /// <summary>
    /// Vanilla's <c>BehaviorBuilder.triggerIf</c>: a one-shot that runs whenever <paramref name="condition"/> holds.
    /// </summary>
    public static OneShotBehavior TriggerIf(string name, Func<Mob, bool> condition) =>
        new(name, [], context => condition(context.Mob));

    /// <summary>
    /// Vanilla's <c>EraseMemoryIf</c>: forgets <paramref name="memory"/> once <paramref name="condition"/> holds. Not
    /// for the attack target, which <see cref="CombatBehaviors.ForgetTargetIf"/> drops.
    /// </summary>
    public static OneShotBehavior EraseMemoryIf(Func<Mob, bool> condition, MemoryKey memory) => new(
        "erase_memory_if",
        [(memory, MemoryState.Present)],
        context =>
        {
            if (!condition(context.Mob))
                return false;

            context.Memories.Erase(memory);
            return true;
        });

    /// <summary>
    /// Vanilla's <c>BehaviorBuilder.triggerIf(predicate, behavior)</c>: runs a one-shot only while
    /// <paramref name="condition"/> holds. The condition is checked first, so a one-shot that draws doesn't draw
    /// while it fails; the brain registers the one-shot's memories.
    /// </summary>
    public static BrainBehavior TriggerIf(Func<Mob, bool> condition, OneShotBehavior behavior) =>
        new ConditionalBehavior(condition, behavior);

    /// <summary>
    /// Vanilla's <c>RandomStroll.stroll</c>: without a walk target, picks a random land position within 10 blocks
    /// across and 7 up or down, or erases the walk target when there's none. Its search draws from the mob's random.
    /// </summary>
    public static OneShotBehavior LandStroll(float speed) => new(
        "land_stroll",
        [(VanillaMemories.WalkTarget, MemoryState.Absent)],
        context =>
        {
            if (context.Mob is not PathfinderMob mob)
                return false;

            var position = RandomPosition.Find(mob, 10, 7, land: true);
            context.Memories.Set(
                VanillaMemories.WalkTarget,
                position is VectorD point ? WalkToBlock(point, speed, 0) : null);
            return true;
        });

    /// <summary>
    /// Vanilla's <c>BabyFollowAdult</c>: a baby looks at the nearest visible adult and walks to it, when it's nearer
    /// than <paramref name="maxDistance"/> + 1 blocks and no nearer than <paramref name="minDistance"/>, stopping
    /// within <paramref name="minDistance"/> - 1.
    /// </summary>
    public static OneShotBehavior FollowAdult(int minDistance, int maxDistance, float speed) =>
        FollowAdult(minDistance, maxDistance, _ => speed);

    /// <summary>
    /// <see cref="FollowAdult(int, int, float)"/> at a speed the mob's state decides, as an amphibian's.
    /// </summary>
    public static OneShotBehavior FollowAdult(int minDistance, int maxDistance, Func<Mob, float> speedOf) => new(
        "baby_follow_adult",
        [
            (VanillaMemories.NearestVisibleAdult, MemoryState.Present),
            (VanillaMemories.LookTarget, MemoryState.Registered),
            (VanillaMemories.WalkTarget, MemoryState.Absent),
        ],
        context =>
        {
            if (context.Mob is not IAgeable { IsBaby: true })
                return false;

            context.Memories.TryGet(VanillaMemories.NearestVisibleAdult, out var adult);
            var distance = (adult!.Position - context.Mob.Position).MagnitudeSquared();
            var reach = maxDistance + 1.0;
            if (distance >= reach * reach || distance < (double)minDistance * minDistance)
                return false;

            context.Memories.Set(VanillaMemories.LookTarget, new PositionTarget.Entity(adult, true));
            context.Memories.Set(
                VanillaMemories.WalkTarget,
                new WalkTarget(new PositionTarget.Entity(adult, false), speedOf(context.Mob), minDistance - 1));
            return true;
        });

    /// <summary>
    /// Vanilla's <c>BehaviorUtils.lockGazeAndWalkToEachOther</c>: two mobs look at each other's eyes and walk to each
    /// other, both tracking the other's eyes.
    /// </summary>
    public static void LockGazeAndWalkToEachOther(Mob first, Mob second, float speed, int closeEnough)
    {
        first.MemoryStore.Set(VanillaMemories.LookTarget, new PositionTarget.Entity(second, true));
        second.MemoryStore.Set(VanillaMemories.LookTarget, new PositionTarget.Entity(first, true));
        WalkAndLookTo(first, second, speed, closeEnough);
        WalkAndLookTo(second, first, speed, closeEnough);
    }

    // BehaviorUtils.setWalkAndLookTargetMemories: one tracker of the target's eyes for both memories.
    private static void WalkAndLookTo(Mob mob, Mob target, float speed, int closeEnough)
    {
        var tracker = new PositionTarget.Entity(target, true);
        mob.MemoryStore.Set(VanillaMemories.LookTarget, tracker);
        mob.MemoryStore.Set(VanillaMemories.WalkTarget, new WalkTarget(tracker, speed, closeEnough));
    }

    /// <summary>
    /// Vanilla's <c>Mob.isPanicking</c> for a brain mob: whether its panic memory holds a value.
    /// </summary>
    public static bool IsPanicking(Mob mob) => mob.MemoryStore.Has(VanillaMemories.IsPanicking);

    // Vanilla's swim distance tiers: the first finds a random swimmable block, and each later one reaches further in
    // the same direction, while the position stays in fluid and, for a mob with a home, within it.
    private static readonly (int Horizontal, int Vertical)[] SwimTiers = [(1, 1), (3, 3), (5, 5), (6, 5), (7, 7), (10, 7)];

    // RandomStroll.getTargetSwimPos.
    private static VectorD? SwimPosition(PathfinderMob mob)
    {
        VectorD? fallback = null;
        VectorD? target = null;
        foreach (var (horizontal, vertical) in SwimTiers)
        {
            if (fallback is VectorD found)
                target = Extend(mob.Position, found, horizontal, vertical);
            else
                target = RandomPosition.FindSwimmable(mob, horizontal, vertical);

            if (target is not VectorD point || !InFluid(mob, point) || OutsideHome(mob, horizontal, point))
                return fallback;

            fallback = point;
        }
        return target;
    }

    // The mob's position moved toward fallback by the tier's reach on each axis (Vec3.normalize, then multiply).
    private static VectorD Extend(VectorD from, VectorD toward, int horizontal, int vertical)
    {
        var direction = toward - from;
        var length = Math.Sqrt(direction.X * direction.X + direction.Y * direction.Y + direction.Z * direction.Z);
        var unit = length < 1.0E-5F ? VectorD.Zero : new VectorD(direction.X / length, direction.Y / length, direction.Z / length);
        return new VectorD(from.X + unit.X * horizontal, from.Y + unit.Y * vertical, from.Z + unit.Z * horizontal);
    }

    private static bool InFluid(PathfinderMob mob, VectorD point) =>
        mob.Terrain.GetBlock((Vector)point.Floor()) is IBlock block && !FluidState.Of(block).IsEmpty;

    // GoalUtils.mobRestricted and isRestricted: a mob near enough to its home keeps its position within it.
    private static bool OutsideHome(PathfinderMob mob, int horizontal, VectorD point)
    {
        if (!mob.HasHome)
            return false;

        var home = mob.HomePosition;
        var center = new VectorD(home.X + 0.5, home.Y + 0.5, home.Z + 0.5);
        var reach = mob.HomeRadius + horizontal + 1.0;
        if ((center - mob.Position).MagnitudeSquared() >= reach * reach)
            return false;

        return !mob.IsWithinHome((Vector)point.Floor());
    }
}

/// <summary>
/// Vanilla's <c>AnimalPanic</c>: after a hit of a damage type in <paramref name="panicCauses"/> (vanilla's
/// <c>minecraft:panic_causes</c> unless a species names another tag), or while it already panics, the mob runs for 100
/// to 120 ticks to random positions within 5 blocks across and 4 up or down, picking a new one whenever it stops
/// moving. The run time is drawn from the level's random and each position from the mob's.
/// </summary>
internal class AnimalPanicBehavior(float speed, string panicCauses = PanicGoal.PanicCauses) : TimedBehavior(
    "animal_panic",
    [(VanillaMemories.IsPanicking, MemoryState.Registered), (VanillaMemories.HurtBy, MemoryState.Registered)],
    100,
    120)
{
    protected override bool CanStart(in BrainContext context)
    {
        if (context.Memories.TryGet(VanillaMemories.HurtBy, out var hurtBy) && this.CausesPanic(hurtBy.Type))
            return true;

        return context.Memories.Has(VanillaMemories.IsPanicking);
    }

    protected override bool CanContinue(in BrainContext context) => true;

    protected override void Start(in BrainContext context)
    {
        context.Memories.Set(VanillaMemories.IsPanicking, true);
        context.Memories.Erase(VanillaMemories.WalkTarget);
        context.Mob.NavigationBackend.Stop();
    }

    // A burning mob's search for water isn't modelled (docs/known-gaps/tadpoles.md).
    protected override void Tick(in BrainContext context)
    {
        if (context.Mob is not PathfinderMob mob || mob.NavigationBackend.IsNavigating)
            return;

        if (RandomPosition.Find(mob, 5, 4, land: true) is VectorD position)
            context.Memories.Set(VanillaMemories.WalkTarget, AnimalBehaviors.WalkToBlock(position, speed, 0));
    }

    protected override void Finish(in BrainContext context) => context.Memories.Erase(VanillaMemories.IsPanicking);

    private bool CausesPanic(string damageType) =>
        CodecRegistry.DamageType.All.TryGetValue(damageType, out var damage)
        && TagsRegistry.Contains("damage_type", panicCauses, damage.Id);
}

/// <summary>
/// Vanilla's <c>LookAtTargetSink</c>: turns the head toward the look target, for as long as it stays visible and the
/// run time lasts, and forgets it when it stops.
/// </summary>
internal sealed class LookAtTargetBehavior(int minDuration, int maxDuration) : TimedBehavior(
    "look_at_target",
    [(VanillaMemories.LookTarget, MemoryState.Present)],
    minDuration,
    maxDuration)
{
    protected override bool CanContinue(in BrainContext context) =>
        context.Memories.TryGet(VanillaMemories.LookTarget, out var target)
        && AnimalBehaviors.IsVisibleBy(target, context.Memories);

    protected override void Tick(in BrainContext context)
    {
        if (context.Memories.TryGet(VanillaMemories.LookTarget, out var target))
            context.Mob.LookControl.LookAt(AnimalBehaviors.PositionOf(target));
    }

    protected override void Finish(in BrainContext context) => context.Memories.Erase(VanillaMemories.LookTarget);
}

/// <summary>
/// Vanilla's <c>MoveToTargetSink</c>: walks the mob to its walk target along a path, finding a new one when the
/// target moves more than two blocks. A target it can't find a path to is dropped; one it got stuck on makes it wait a
/// time drawn from the level's random before it tries again. A species' <paramref name="refuses"/> keeps it from
/// starting, checked before anything else, as the armadillo's override does while it's scared. It walks for
/// <paramref name="minDuration"/> to <paramref name="maxDuration"/> ticks, vanilla's default unless a species says.
/// </summary>
internal class MoveToTargetBehavior(
    Func<Mob, bool>? refuses = null,
    int minDuration = 150,
    int maxDuration = 250) : TimedBehavior(
    "move_to_target",
    [
        (VanillaMemories.CantReachWalkTargetSince, MemoryState.Registered),
        (VanillaMemories.Path, MemoryState.Absent),
        (VanillaMemories.WalkTarget, MemoryState.Present),
    ],
    minDuration,
    maxDuration)
{
    private const int MaxCooldownBeforeRetrying = 40;

    private int remainingCooldown;
    private MobPath? path;
    private VectorD pathTarget;
    private Vector? lastTargetCell;
    private float speed;

    protected override bool CanStart(in BrainContext context)
    {
        if (refuses is not null && refuses(context.Mob))
            return false;

        if (this.remainingCooldown > 0)
        {
            this.remainingCooldown--;
            return false;
        }

        var memories = context.Memories;
        memories.TryGet(VanillaMemories.WalkTarget, out var walkTarget);
        var reached = Reached(context.Mob, walkTarget!);
        if (!reached && this.TryComputePath(context, walkTarget!))
        {
            this.lastTargetCell = AnimalBehaviors.CellOf(walkTarget!.Target);
            return true;
        }

        memories.Erase(VanillaMemories.WalkTarget);
        if (reached)
            memories.Erase(VanillaMemories.CantReachWalkTargetSince);

        return false;
    }

    protected override bool CanContinue(in BrainContext context)
    {
        if (this.path is null || this.lastTargetCell is null)
            return false;

        if (!context.Memories.TryGet(VanillaMemories.WalkTarget, out var walkTarget))
            return false;

        var spectator = walkTarget.Target is PositionTarget.Entity { Target: IPlayer { GameMode: GameMode.Spectator } };
        return context.Mob.NavigationBackend.IsNavigating && !Reached(context.Mob, walkTarget) && !spectator;
    }

    protected override void Start(in BrainContext context)
    {
        var navigator = context.Mob.NavigationBackend;
        context.Memories.Set(VanillaMemories.Path, ToMemory(navigator, this.path, (Vector)this.pathTarget.Floor()));
        navigator.Speed = this.speed;
        navigator.MoveTo(this.pathTarget, 0);
    }

    protected override void Tick(in BrainContext context)
    {
        var navigator = context.Mob.NavigationBackend;
        var current = navigator.CurrentPath;
        if (!ReferenceEquals(this.path, current))
        {
            // Another behaviour sent the mob elsewhere, such as a spear's charge: the path leads to its place.
            this.path = current;
            var target = navigator.TargetCell ?? (Vector)this.pathTarget.Floor();
            context.Memories.Set(VanillaMemories.Path, ToMemory(navigator, current, target));
        }

        if (current is null || this.lastTargetCell is not Vector last)
            return;

        context.Memories.TryGet(VanillaMemories.WalkTarget, out var walkTarget);
        var cell = AnimalBehaviors.CellOf(walkTarget!.Target);
        if (DistanceSquared(cell, last) > 4 && this.TryComputePath(context, walkTarget))
        {
            this.lastTargetCell = cell;
            this.Start(context);
        }
    }

    protected override void Finish(in BrainContext context)
    {
        var memories = context.Memories;
        var navigator = context.Mob.NavigationBackend;
        var stuck = navigator.HasBarelyMoved;
        if (memories.TryGet(VanillaMemories.WalkTarget, out var walkTarget) && !Reached(context.Mob, walkTarget) && stuck)
            this.remainingCooldown = context.NextLevelInt(MaxCooldownBeforeRetrying);

        navigator.Stop();
        memories.Erase(VanillaMemories.WalkTarget);
        memories.Erase(VanillaMemories.Path);
        this.path = null;
    }

    // MoveToTargetSink.tryComputePath: a path to the target's block, or, failing that, toward it; and the memory of
    // when the mob first couldn't reach it.
    private bool TryComputePath(in BrainContext context, WalkTarget walkTarget)
    {
        var mob = context.Mob;
        var memories = context.Memories;
        var cell = AnimalBehaviors.CellOf(walkTarget.Target);
        this.pathTarget = new VectorD(cell.X + 0.5, cell.Y, cell.Z + 0.5);
        mob.NavigationBackend.TryFindPath(this.pathTarget, out this.path, 0);
        this.speed = walkTarget.Speed;
        if (Reached(mob, walkTarget))
        {
            memories.Erase(VanillaMemories.CantReachWalkTargetSince);
            return false;
        }

        if (this.path is { ReachedTarget: true })
            memories.Erase(VanillaMemories.CantReachWalkTargetSince);
        else if (!memories.Has(VanillaMemories.CantReachWalkTargetSince))
            memories.Set(VanillaMemories.CantReachWalkTargetSince, context.GameTime);

        if (this.path is not null)
            return true;

        if (mob is not PathfinderMob pathfinder)
            return false;

        var toward = new VectorD(cell.X + 0.5, cell.Y, cell.Z + 0.5);
        if (RandomPosition.FindTowards(pathfinder, 10, 7, toward, (float)(Math.PI / 2)) is not VectorD step)
            return false;

        this.pathTarget = step;
        mob.NavigationBackend.TryFindPath(step, out this.path, 0);
        return this.path is not null;
    }

    private static bool Reached(Mob mob, WalkTarget walkTarget)
    {
        var cell = AnimalBehaviors.CellOf(walkTarget.Target);
        var at = (Vector)mob.Position.Floor();
        var manhattan = Math.Abs(cell.X - at.X) + Math.Abs(cell.Y - at.Y) + Math.Abs(cell.Z - at.Z);
        return manhattan <= walkTarget.CloseEnoughDistance;
    }

    private static double DistanceSquared(Vector left, Vector right)
    {
        double x = left.X - right.X;
        double y = left.Y - right.Y;
        double z = left.Z - right.Z;
        return x * x + y * y + z * z;
    }

    private static MemoryPath? ToMemory(Navigator navigator, MobPath? found, Vector target)
    {
        if (found is null)
            return null;

        var nodes = found.Nodes.Select(node => (Vector)node.Floor()).ToList();

        // The path can be the one the mob is on already, and another behaviour may replace it before this is read.
        var next = ReferenceEquals(navigator.CurrentPath, found) ? navigator.NextNodeIndex : 0;
        return new MemoryPath(nodes, target, found.ReachedTarget)
        {
            // The navigator keeps the cursor; a path it left stays where it was last read.
            Cursor = () =>
            {
                if (ReferenceEquals(navigator.CurrentPath, found))
                    next = navigator.NextNodeIndex;

                return next;
            }
        };
    }
}

/// <summary>
/// Vanilla's <c>CountDownCooldownTicks</c>: counts a cooldown memory down by one each tick and erases it at zero. It
/// runs for as long as the cooldown lasts, though it draws a run time when it starts.
/// </summary>
internal sealed class CountDownCooldownBehavior(MemoryKey<int> cooldown) : TimedBehavior(
    "count_down_cooldown",
    [(cooldown, MemoryState.Present)],
    60,
    60)
{
    protected override bool TimesOut => false;

    protected override bool CanContinue(in BrainContext context) =>
        context.Memories.TryGet(cooldown, out var ticks) && ticks > 0;

    protected override void Tick(in BrainContext context)
    {
        context.Memories.TryGet(cooldown, out var ticks);
        context.Memories.Set(cooldown, ticks - 1);
    }

    protected override void Finish(in BrainContext context) => context.Memories.Erase(cooldown);
}

/// <summary>
/// Vanilla's <c>FollowTemptation</c>: follows the tempting player, looking at their eyes, and stops within 2.5 blocks,
/// or the distance <paramref name="closeEnough"/> gives the mob. It runs until the player stops tempting or the mob
/// breeds or panics, and then starts a 100-tick temptation cooldown. With <paramref name="lookInTheEyes"/>, as a flier
/// follows, it walks to the player's eyes rather than their feet. <paramref name="speedOf"/>, if any, gives the speed
/// instead of <paramref name="speed"/> from the mob's state, as an amphibian's. <paramref name="started"/>, if any,
/// runs as it starts, for a species that drops other work to follow.
/// </summary>
internal sealed class FollowTemptationBehavior(
    float speed,
    Func<Mob, double>? closeEnough = null,
    bool lookInTheEyes = false,
    Func<Mob, float>? speedOf = null,
    Action<Mob>? started = null) : TimedBehavior(
    "follow_temptation",
    [
        (VanillaMemories.LookTarget, MemoryState.Registered),
        (VanillaMemories.WalkTarget, MemoryState.Registered),
        (VanillaMemories.TemptationCooldownTicks, MemoryState.Absent),
        (VanillaMemories.TemptingPlayer, MemoryState.Present),
        (VanillaMemories.BreedTarget, MemoryState.Absent),
        (VanillaMemories.IsPanicking, MemoryState.Absent),
    ],
    60,
    60)
{
    private const int TemptationCooldown = 100;

    private const double DefaultCloseEnoughDistance = 2.5;

    protected override bool TimesOut => false;

    protected override void Start(in BrainContext context) => started?.Invoke(context.Mob);

    protected override bool CanContinue(in BrainContext context) =>
        context.Memories.Has(VanillaMemories.TemptingPlayer)
        && !context.Memories.Has(VanillaMemories.BreedTarget)
        && !context.Memories.Has(VanillaMemories.IsPanicking);

    protected override void Tick(in BrainContext context)
    {
        var memories = context.Memories;
        memories.TryGet(VanillaMemories.TemptingPlayer, out var player);
        memories.Set(VanillaMemories.LookTarget, new PositionTarget.Entity(player!, true));
        var distance = (player!.Position - context.Mob.Position).MagnitudeSquared();
        var close = closeEnough?.Invoke(context.Mob) ?? DefaultCloseEnoughDistance;
        if (distance < close * close)
        {
            memories.Erase(VanillaMemories.WalkTarget);
            return;
        }

        var tracker = new PositionTarget.Entity(player, lookInTheEyes) { TargetEyeHeight = lookInTheEyes };
        var walkSpeed = speedOf?.Invoke(context.Mob) ?? speed;
        memories.Set(VanillaMemories.WalkTarget, new WalkTarget(tracker, walkSpeed, 2));
    }

    protected override void Finish(in BrainContext context)
    {
        var memories = context.Memories;
        memories.Set(VanillaMemories.TemptationCooldownTicks, TemptationCooldown);
        memories.Erase(VanillaMemories.WalkTarget);
        memories.Erase(VanillaMemories.LookTarget);
    }
}

/// <summary>
/// A one-shot that runs only while a condition holds, vanilla's <c>BehaviorBuilder.triggerIf</c> sequence: the
/// condition first, then the one-shot's own memory conditions and checks.
/// </summary>
internal sealed class ConditionalBehavior(Func<Mob, bool> condition, OneShotBehavior behavior) : BrainBehavior(behavior.Name)
{
    public override IEnumerable<MemoryKey> Memories => behavior.Memories;

    public override bool TryStart(in BrainContext context)
    {
        if (!condition(context.Mob) || !behavior.TryStart(context))
            return false;

        behavior.Stop(context);
        this.IsRunning = true;
        return true;
    }

    public override void TickOrStop(in BrainContext context) => this.Stop(context);

    public override void Stop(in BrainContext context) => this.IsRunning = false;
}

/// <summary>
/// Vanilla's <c>Swim</c>: while the mob is in water deeper than its fluid jump threshold, or in lava, it jumps on a
/// tick with the given chance, a float drawn from the mob's random. A species' own <paramref name="condition"/>, if
/// any, must hold too, for it to start and to go on. With <paramref name="fromFeet"/> the water's depth is measured
/// from the mob's feet, as vanilla's is; without it, from 0.001 above them, as <see cref="MobTerrain.FluidHeight"/>
/// measures it (docs/known-gaps/creakings.md). A species with a fluid jump threshold of its own says with
/// <paramref name="isInDeepWater"/> whether the water is deeper than that.
/// </summary>
internal sealed class SwimBehavior(
    float chance,
    Func<Mob, bool>? condition = null,
    bool fromFeet = false,
    Func<Mob, bool>? isInDeepWater = null)
    : TimedBehavior("swim", [], 60, 60)
{
    // How far above the feet MobTerrain.FluidHeight starts measuring.
    private const double MeasuredAbove = 0.001;

    protected override bool CanStart(in BrainContext context) => this.CanSwim(context.Mob);

    protected override bool CanContinue(in BrainContext context) => this.CanSwim(context.Mob);

    private bool CanSwim(Mob mob) => (condition is null || condition(mob)) && this.ShouldSwim(mob);

    protected override void Tick(in BrainContext context)
    {
        if (context.Mob.Random.NextSingle() < chance)
            context.Mob.JumpControl.Jump();
    }

    // The water's height over the mob's feet, as vanilla's getFluidHeight measures it, above getFluidJumpThreshold:
    // 0.4, or 0 for a mob whose eyes are lower than that.
    private bool ShouldSwim(Mob mob)
    {
        if (mob.InLava)
            return true;

        if (isInDeepWater is not null)
            return isInDeepWater(mob);

        var threshold = mob.EyeHeight < 0.4 ? 0 : 0.4;
        var measured = mob.InWater ? mob.Terrain.FluidHeight(mob.BoundingBox, water: true) : null;
        return measured is double depth && depth + (fromFeet ? MeasuredAbove : 0) > threshold;
    }
}

/// <summary>
/// Vanilla's <c>DoNothing</c>: runs for a time drawn from the level's random and does nothing.
/// </summary>
internal sealed class DoNothingBehavior(int minDuration, int maxDuration)
    : TimedBehavior("do_nothing", [], minDuration, maxDuration)
{
    protected override bool CanContinue(in BrainContext context) => true;
}

/// <summary>
/// Vanilla's <c>RandomLookAround</c>: without a look target or a gaze cooldown, looks at a point a block from its
/// eyes, turned up to <paramref name="maxYaw"/> degrees either way from its yaw and pitched between the given pitches,
/// and starts a gaze cooldown between <paramref name="minInterval"/> and <paramref name="maxInterval"/> ticks. The
/// pitch, the yaw and the cooldown draw from the mob's random, in that order.
/// </summary>
internal sealed class RandomLookAroundBehavior(int minInterval, int maxInterval, float maxYaw, float minPitch, float maxPitch)
    : TimedBehavior(
        "random_look_around",
        [(VanillaMemories.LookTarget, MemoryState.Absent), (VanillaMemories.GazeCooldownTicks, MemoryState.Absent)],
        60,
        60)
{
    private const float DegreesToRadians = (float)(Math.PI / 180.0);

    protected override void Start(in BrainContext context)
    {
        var mob = context.Mob;
        var random = mob.Random;
        var pitch = Math.Clamp(random.NextSingle() * (maxPitch - minPitch) + minPitch, -90.0f, 90.0f);
        var yaw = LookControl.WrapDegrees(mob.Yaw + 2.0f * random.NextSingle() * maxYaw - maxYaw);

        // Vec3.directionFromRotation, on Mth's sine table.
        var yawCos = Mth.Cos(-yaw * DegreesToRadians - (float)Math.PI);
        var yawSin = Mth.Sin(-yaw * DegreesToRadians - (float)Math.PI);
        var pitchCos = -Mth.Cos(-pitch * DegreesToRadians);
        var pitchSin = Mth.Sin(-pitch * DegreesToRadians);
        var direction = new VectorD(yawSin * pitchCos, pitchSin, yawCos * pitchCos);

        context.Memories.Set(VanillaMemories.LookTarget, new PositionTarget.Point(mob.EyePosition + direction));
        context.Memories.Set(VanillaMemories.GazeCooldownTicks, minInterval + random.Next(maxInterval - minInterval + 1));
    }
}

/// <summary>
/// Vanilla's <c>AnimalMakeLove</c>: an animal in love finds the nearest visible partner of a type it can mate with,
/// and the two lock gazes and walk to each other, each stopping within <paramref name="closeEnoughDistance"/> blocks of
/// the other (vanilla's default of 2 unless a species names another), at <paramref name="speed"/>. Between 60 and 109
/// ticks later, a time drawn from the mob's random, the pair breeds once within 3 blocks; it stops if either panics,
/// this animal falls out of love, the partner can't mate or goes out of sight, or that time passes.
/// <paramref name="started"/>, if any, runs first when it starts.
/// </summary>
internal sealed class AnimalMakeLoveBehavior(
    EntityType partnerType,
    int closeEnoughDistance = 2,
    float speed = 1.0f,
    Action<Mob>? started = null) : TimedBehavior(
    "animal_make_love",
    [
        (VanillaMemories.VisibleMobs, MemoryState.Present),
        (VanillaMemories.BreedTarget, MemoryState.Absent),
        (VanillaMemories.WalkTarget, MemoryState.Registered),
        (VanillaMemories.LookTarget, MemoryState.Registered),
        (VanillaMemories.IsPanicking, MemoryState.Absent),
    ],
    110,
    110)
{
    private long spawnChildAt;

    /// <summary>The game time from which the pair may have its child; 0 once it's over.</summary>
    internal long SpawnChildAt => this.spawnChildAt;

    protected override bool CanStart(in BrainContext context) =>
        context.Mob is Animal { LoveTicks: > 0 } animal && this.FindPartner(context, animal) is not null;

    protected override void Start(in BrainContext context)
    {
        started?.Invoke(context.Mob);
        var animal = (Animal)context.Mob;
        var partner = this.FindPartner(context, animal)!;
        animal.MemoryStore.Set(VanillaMemories.BreedTarget, partner);
        partner.MemoryStore.Set(VanillaMemories.BreedTarget, animal);
        AnimalBehaviors.LockGazeAndWalkToEachOther(animal, partner, speed, closeEnoughDistance);
        this.spawnChildAt = context.GameTime + 60 + animal.Random.Next(50);
    }

    protected override bool CanContinue(in BrainContext context)
    {
        if (Partner(context) is not Animal partner || context.Mob is not Animal animal)
            return false;

        // Vanilla's canMate also asks that this animal is still in love.
        return Present(animal, partner)
            && animal.LoveTicks > 0
            && animal.CanMateWith(partner)
            && context.Memories.TryGet(VanillaMemories.VisibleMobs, out var visible)
            && visible.Contains(partner)
            && context.GameTime <= this.spawnChildAt
            && !AnimalBehaviors.IsPanicking(animal)
            && !AnimalBehaviors.IsPanicking(partner);
    }

    protected override void Tick(in BrainContext context)
    {
        var animal = (Animal)context.Mob;
        if (Partner(context) is not Animal partner || !Present(animal, partner))
            return;

        AnimalBehaviors.LockGazeAndWalkToEachOther(animal, partner, speed, closeEnoughDistance);
        if ((partner.Position - animal.Position).MagnitudeSquared() >= 9 || context.GameTime < this.spawnChildAt)
            return;

        animal.SpawnChildFromBreeding(partner);
        animal.MemoryStore.Erase(VanillaMemories.BreedTarget);
        partner.MemoryStore.Erase(VanillaMemories.BreedTarget);
    }

    protected override void Finish(in BrainContext context)
    {
        context.Memories.Erase(VanillaMemories.BreedTarget);
        context.Memories.Erase(VanillaMemories.WalkTarget);
        context.Memories.Erase(VanillaMemories.LookTarget);
        this.spawnChildAt = 0;
    }

    // Vanilla's isAlive for the partner, which a removed mob isn't, and in this animal's level, so that a partner taken
    // elsewhere is never touched.
    private static bool Present(Animal animal, Animal partner) =>
        partner.Alive && !partner.IsRemoved && ReferenceEquals(partner.Level, animal.Level);

    // The breed target, while it's of the partner type.
    private IMob? Partner(in BrainContext context) =>
        context.Memories.TryGet(VanillaMemories.BreedTarget, out var target) && target.Type == partnerType ? target : null;

    private Animal? FindPartner(in BrainContext context, Animal animal)
    {
        context.Memories.TryGet(VanillaMemories.VisibleMobs, out var visible);
        return visible!.FindClosest(entity =>
            entity.Type == partnerType
            && entity is Animal partner
            && animal.CanMateWith(partner)
            && !AnimalBehaviors.IsPanicking(partner)) as Animal;
    }
}
