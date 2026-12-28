using Obsidian.API.AI;
using Obsidian.API.Blocks;
using Obsidian.WorldData;

namespace Obsidian.Entities.AI.Brain;

/// <summary>The frog's searches for a shore, and laying its spawn there.</summary>
internal static class FrogBehaviors
{
    private static readonly Vector Down = new(0, -1, 0);

    // Vanilla's Direction.Plane.HORIZONTAL order.
    private static readonly Vector[] Sides = [new(0, 0, -1), new(1, 0, 0), new(0, 0, 1), new(-1, 0, 0)];

    /// <summary>
    /// Vanilla's <c>TryFindLand</c>: a frog in water, still or flowing, looks for dry ground and walks there.
    /// </summary>
    public static OneShotBehavior FindLand(int range, float speed) => FindShore(
        "find_land",
        range,
        speed,
        closeEnough: 1,
        retryTicks: 60,
        AxolotlBehaviors.IsWater,
        IsDryGround);

    /// <summary>
    /// Vanilla's <c>TryFindLandNearLiquid</c>: a frog out of still water looks for ground beside some and walks there.
    /// </summary>
    public static OneShotBehavior FindLandNearWater(int range, float speed) => FindShore(
        "find_land_near_water",
        range,
        speed,
        closeEnough: 0,
        retryTicks: 40,
        (mob, feet) => !IsStillWater(mob, feet),
        IsShore);

    /// <summary>
    /// Vanilla's <c>TryLaySpawnOnFluidNearLand</c>: lays frogspawn on the first water beside the block underfoot.
    /// </summary>
    public static OneShotBehavior LaySpawn() => new(
        "lay_spawn",
        [
            (VanillaMemories.AttackTarget, MemoryState.Absent),
            (VanillaMemories.WalkTarget, MemoryState.Present),
            (VanillaMemories.IsPregnant, MemoryState.Present),
        ],
        context =>
        {
            var mob = context.Mob;
            if (mob.InWater || !mob.MovementFlags.HasFlag(MovementFlags.OnGround))
                return false;

            var support = (Vector)mob.Position.Floor() + Down;
            foreach (var side in Sides)
            {
                var water = support + side;
                var above = water - Down;
                if (HasCollision(mob, water)
                    || mob.Terrain.GetBlock(water)?.GetFluid() != FluidKind.Water
                    || mob.Terrain.GetBlock(above)?.IsAir != true)
                {
                    continue;
                }

                var laying = context;
                mob.Brain!.Defer(() => LayAsync(laying, above));
                break;
            }
            return true;
        });

    private static async ValueTask LayAsync(BrainContext context, Vector cell)
    {
        // Placing the spawn schedules its hatch. The cell may have been filled or unloaded since the search, and then
        // the frog stays pregnant and tries again.
        var frogspawn = BlocksRegistry.Frogspawn;
        var placed = await context.Level.TrySetBlockAsync(
            cell,
            frogspawn,
            BlockUpdateFlags.All,
            canReplace: block => block.IsAir);
        if (!placed)
            return;

        context.Level.EmitGameEvent(
            MobGameEvent.BlockPlace,
            (VectorD)cell + 0.5,
            context.Mob,
            affectedBlock: frogspawn);
        if (!context.Mob.CanGoOnIn(context.Level))
            return;

        ((Frog)context.Mob).PlayLevelSound("minecraft:entity.frog.lay_spawn", SoundCategory.Blocks);
        context.Memories.Erase(VanillaMemories.IsPregnant);
    }

    private static OneShotBehavior FindShore(
        string name,
        int range,
        float speed,
        int closeEnough,
        int retryTicks,
        Func<Mob, Vector, bool> searchesFrom,
        Func<Mob, Vector, bool> accepts)
    {
        var nextSearch = 0L;
        return new OneShotBehavior(
            name,
            [
                (VanillaMemories.AttackTarget, MemoryState.Absent),
                (VanillaMemories.WalkTarget, MemoryState.Absent),
                (VanillaMemories.LookTarget, MemoryState.Registered),
            ],
            context =>
            {
                var mob = context.Mob;
                var origin = (Vector)mob.Position.Floor();
                if (!searchesFrom(mob, origin))
                    return false;

                var waiting = context.GameTime < nextSearch;
                nextSearch = context.GameTime + retryTicks;
                if (waiting)
                    return true;

                foreach (var cell in Nearest(origin, range))
                {
                    if ((cell.X == origin.X && cell.Z == origin.Z) || !accepts(mob, cell))
                        continue;

                    var target = new PositionTarget.Block(cell);
                    context.Memories.Set(VanillaMemories.LookTarget, target);
                    context.Memories.Set(VanillaMemories.WalkTarget, new WalkTarget(target, speed, closeEnough));
                    break;
                }
                return true;
            });
    }

    // Vanilla's BlockPos.withinManhattan order, which decides the shore among equally near ones.
    private static IEnumerable<Vector> Nearest(Vector origin, int range)
    {
        for (var distance = 0; distance <= range * 3; distance++)
        {
            var maxX = Math.Min(range, distance);
            for (var x = -maxX; x <= maxX; x++)
            {
                var maxY = Math.Min(range, distance - Math.Abs(x));
                for (var y = -maxY; y <= maxY; y++)
                {
                    var z = distance - Math.Abs(x) - Math.Abs(y);
                    if (z > range)
                        continue;

                    yield return origin + new Vector(x, y, z);
                    if (z != 0)
                        yield return origin + new Vector(x, y, -z);
                }
            }
        }
    }

    private static bool IsDryGround(Mob mob, Vector cell) =>
        mob.Terrain.GetBlock(cell)?.HasFluid() != true
        && !HasCollision(mob, cell)
        && mob.Level.IsFaceSturdy(cell + Down, BlockFace.Up);

    private static bool IsShore(Mob mob, Vector cell) =>
        !HasCollision(mob, cell)
        && HasCollision(mob, cell + Down)
        && Sides.Any(side =>
            mob.Terrain.GetBlock(cell + side)?.IsAir == true && IsStillWater(mob, cell + side + Down));

    // Vanilla's frog_tries_to_find_land_near fluid tag, which has no flowing water.
    private static bool IsStillWater(Mob mob, Vector cell) =>
        mob.Terrain.GetBlock(cell)?.GetFluid() == FluidKind.Water;

    private static bool HasCollision(Mob mob, Vector cell) =>
        mob.Terrain
            .GetBlockCollisions(new BoundingBox((VectorD)cell, (VectorD)cell + 1))
            .Any(collision => collision.Block == cell);
}

/// <summary>Vanilla's <c>Croak</c>: a standing frog holds its croaking pose for 60 ticks.</summary>
internal sealed class CroakBehavior() : TimedBehavior(
    "croak",
    [(VanillaMemories.WalkTarget, MemoryState.Absent)],
    100,
    100)
{
    private int ticks;

    protected override bool CanStart(in BrainContext context) => context.Mob.Pose == Pose.Standing;

    protected override void Start(in BrainContext context)
    {
        if (context.Mob.InWater || context.Mob.InLava)
            return;

        ((Frog)context.Mob).ShowPose(Pose.Croaking);
        this.ticks = 0;
    }

    protected override bool CanContinue(in BrainContext context) => this.ticks < 60;

    protected override void Tick(in BrainContext context) => this.ticks++;

    protected override void Finish(in BrainContext context) => ((Frog)context.Mob).ShowPose(Pose.Standing);
}

/// <summary>
/// Vanilla's <c>LongJumpToPreferredBlock</c>: half the searches look for a lily pad or big dripleaf to land on first.
/// </summary>
internal sealed class FrogJumpSearchBehavior(int minCooldown, int maxCooldown) : LongJumpSearchBehavior(
    4,
    2,
    3.5714288f,
    minCooldown,
    maxCooldown,
    () => "minecraft:entity.frog.long_jump",
    Frog.CanLandOn)
{
    private readonly Queue<Vector> deferred = [];
    private bool prefers;

    /// <summary>Whether this search tries preferred landings first.</summary>
    internal bool Prefers => this.prefers;

    /// <summary>The cells it passed over for a preferred landing, first come first.</summary>
    internal IReadOnlyCollection<Vector> Deferred => this.deferred;

    protected override void Start(in BrainContext context)
    {
        base.Start(context);
        this.deferred.Clear();
        this.prefers = ((MobRandom)context.Mob.Random).NextSingle() < 0.5f;
    }

    // Only a call that began with undrawn cells may return a deferred one, so at most one deferred cell is tried.
    protected override bool TryTakeCandidate(in BrainContext context, out Vector cell)
    {
        if (!this.prefers)
            return base.TryTakeCandidate(context, out cell);

        if (!this.HasCandidates)
        {
            cell = default;
            return false;
        }

        while (base.TryTakeCandidate(context, out cell))
        {
            if (Frog.PrefersLandingOn(context.Mob, cell))
                return true;

            this.deferred.Enqueue(cell);
        }
        return this.deferred.TryDequeue(out cell);
    }
}
