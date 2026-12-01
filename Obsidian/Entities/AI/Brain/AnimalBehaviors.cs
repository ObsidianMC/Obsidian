using Obsidian.API.AI;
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
    /// it's tracked at its eyes, as vanilla's <c>EntityTracker</c> gives it.
    /// </summary>
    public static Vector CellOf(PositionTarget target)
    {
        var position = target is PositionTarget.Entity entity ? entity.Target.Position : PositionOf(target);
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

        if (living.Health <= 0)
            return false;

        return memories.TryGet(VanillaMemories.VisibleMobs, out var visible) && visible.Contains(living);
    }

    /// <summary>
    /// Vanilla's <c>SetEntityLookTargetSometimes</c>, for one entity type: now and then looks at the nearest visible
    /// one within <paramref name="maxDistance"/>. With one in reach, a countdown starts at a time drawn from the
    /// level's random, between <paramref name="minInterval"/> and <paramref name="maxInterval"/>; when it runs out, the
    /// mob looks.
    /// </summary>
    public static OneShotBehavior LookAtSometimes(EntityType type, float maxDistance, int minInterval, int maxInterval)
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
                    entity.Type == type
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
    public static OneShotBehavior WalkToLookTarget(float speed, int closeEnough) => new(
        "walk_to_look_target",
        [(VanillaMemories.WalkTarget, MemoryState.Absent), (VanillaMemories.LookTarget, MemoryState.Present)],
        context =>
        {
            context.Memories.TryGet(VanillaMemories.LookTarget, out var look);
            context.Memories.Set(VanillaMemories.WalkTarget, new WalkTarget(look!, speed, closeEnough));
            return true;
        });

    /// <summary>
    /// Vanilla's <c>BehaviorBuilder.triggerIf</c>: a one-shot that runs whenever <paramref name="condition"/> holds.
    /// </summary>
    public static OneShotBehavior TriggerIf(string name, Func<Mob, bool> condition) =>
        new(name, [], context => condition(context.Mob));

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
/// Vanilla's <c>AnimalPanic</c>: after a hit of a panic-causing damage type, or while it already panics, the mob runs
/// for 100 to 120 ticks to random positions within 5 blocks across and 4 up or down, picking a new one whenever it
/// stops moving. The run time is drawn from the level's random and each position from the mob's.
/// </summary>
internal sealed class AnimalPanicBehavior(float speed) : TimedBehavior(
    "animal_panic",
    [(VanillaMemories.IsPanicking, MemoryState.Registered), (VanillaMemories.HurtBy, MemoryState.Registered)],
    100,
    120)
{
    protected override bool CanStart(in BrainContext context)
    {
        if (context.Memories.TryGet(VanillaMemories.HurtBy, out var hurtBy) && CausesPanic(hurtBy.Type))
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

    // Vanilla's DamageTypeTags.PANIC_CAUSES.
    private static bool CausesPanic(string damageType) =>
        CodecRegistry.DamageType.All.TryGetValue(damageType, out var damage)
        && TagsRegistry.Contains("damage_type", PanicGoal.PanicCauses, damage.Id);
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
/// time drawn from the level's random before it tries again.
/// </summary>
internal sealed class MoveToTargetBehavior() : TimedBehavior(
    "move_to_target",
    [
        (VanillaMemories.CantReachWalkTargetSince, MemoryState.Registered),
        (VanillaMemories.Path, MemoryState.Absent),
        (VanillaMemories.WalkTarget, MemoryState.Present),
    ],
    150,
    250)
{
    private const int MaxCooldownBeforeRetrying = 40;

    private int remainingCooldown;
    private MobPath? path;
    private VectorD pathTarget;
    private Vector? lastTargetCell;
    private float speed;

    protected override bool CanStart(in BrainContext context)
    {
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
        context.Memories.Set(VanillaMemories.Path, ToMemory(this.path));
        var navigator = context.Mob.NavigationBackend;
        navigator.Speed = this.speed;
        navigator.MoveTo(this.pathTarget, 0);
    }

    protected override void Tick(in BrainContext context)
    {
        var navigator = context.Mob.NavigationBackend;
        var current = navigator.CurrentPath;
        if (!ReferenceEquals(this.path, current))
        {
            this.path = current;
            context.Memories.Set(VanillaMemories.Path, ToMemory(current));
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
        var stuck = navigator.Status == NavigationStatus.Stuck;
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

    private MemoryPath? ToMemory(MobPath? found)
    {
        if (found is null)
            return null;

        var nodes = found.Nodes.Select(node => (Vector)node.Floor()).ToList();
        return new MemoryPath(nodes, (Vector)this.pathTarget.Floor(), found.ReachedTarget);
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
/// Vanilla's <c>FollowTemptation</c>: follows the tempting player, looking at their eyes, and stops within 2.5 blocks.
/// It runs until the player stops tempting or the mob breeds or panics, and then starts a 100-tick temptation
/// cooldown.
/// </summary>
internal sealed class FollowTemptationBehavior(float speed) : TimedBehavior(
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

    private const double CloseEnoughDistance = 2.5;

    protected override bool TimesOut => false;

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
        if (distance < CloseEnoughDistance * CloseEnoughDistance)
        {
            memories.Erase(VanillaMemories.WalkTarget);
            return;
        }

        memories.Set(VanillaMemories.WalkTarget, new WalkTarget(new PositionTarget.Entity(player, false), speed, 2));
    }

    protected override void Finish(in BrainContext context)
    {
        var memories = context.Memories;
        memories.Set(VanillaMemories.TemptationCooldownTicks, TemptationCooldown);
        memories.Erase(VanillaMemories.WalkTarget);
        memories.Erase(VanillaMemories.LookTarget);
    }
}
