using Obsidian.API.AI;
using System.Threading;
namespace Obsidian.Entities.AI;

/// <summary>
/// A found path: its waypoints in travel order, whether it reaches the target, and for a search that recorded them,
/// each node's path type as the search evaluated it and the target cell it belongs to. A path ends at the node nearest
/// its target, so the target's cell is often not the last waypoint's.
/// </summary>
internal sealed record MobPath(
    IReadOnlyList<VectorD> Nodes,
    bool ReachedTarget,
    IReadOnlyList<PathType>? Types = null,
    Vector? Target = null);

/// <summary>
/// Finds the standing surface in a column from a height, for goals and teleports choosing a destination. Path
/// searches use <see cref="GroundNodeEvaluator"/>, vanilla's whole-cell node rules, instead.
/// </summary>
#pragma warning disable CS0618 // Supports the legacy path-search contract.
internal sealed class WalkNodeEvaluator(IPathBody body)
#pragma warning restore CS0618
{
    private readonly Dictionary<(int X, int Z, double Y, bool AllowHazard), VectorD?> groundCache = [];
    private bool CanOpenDoors => body.CanOpenDoors;
    private static readonly (int X, int Z)[] directions =
    [(0, -1), (1, 0), (0, 1), (-1, 0), (1, -1), (1, 1), (-1, 1), (-1, -1)];

    public VectorD? FindGround(int x, int z, double currentY, bool allowHazard = false)
    {
        var key = (x, z, currentY, allowHazard);
        if (!groundCache.TryGetValue(key, out var ground))
        {
            ground = EvaluateGround(x, z, currentY, allowHazard);
            groundCache.Add(key, ground);
        }
        return ground;
    }

    // The mob's step height for the search under way, read once a search; NaN until it's read.
    private float maximumRise = float.NaN;

    // Vanilla's cW(): the fall distance a mob may drop, read once a search.
    private int maximumFall = -1;

    // The surfaces a column offers, reused by every evaluation on the thread: a search evaluates many columns.
    [ThreadStatic] private static List<double>? surfaces;

    // Terrain and door permissions can change between searches, including a previously blocked column.
    public void Reset()
    {
        groundCache.Clear();
        maximumRise = float.NaN;
        maximumFall = -1;
    }

    private VectorD? EvaluateGround(int x, int z, double currentY, bool allowHazard)
    {
        // Ground navigation follows the surface, including while the mob bobs above it.
        var waterY = (int)Math.Floor(currentY - 0.5f);
        if (!body.SwimmingNavigation && body.CanFloat && IsWater(x, waterY, z))
        {
            for (var depth = 0; depth < 16; depth++)
            {
                waterY++;
                if (IsWater(x, waterY, z))
                    continue;
                var surface = new VectorD(x + 0.5f, waterY, z + 0.5f);
                if (body.Terrain.IsFree(body.Dimension.CreateBBFromPosition(surface), CanOpenDoors) && Accepts(surface, allowHazard))
                    return surface;
                break;
            }
        }

        // Vanilla's WalkNodeEvaluator: a ground mob that cannot float and stands in water descends the water column and
        // takes the lowest contiguous water cell as its node (fall search through WATER), skipping floor candidates.
        var feetCell = (int)Math.Floor(currentY);
        if (!body.SwimmingNavigation && !body.CanFloat &&
            IsWater(x, feetCell, z))
        {
            var lowest = feetCell;
            while (IsWater(x, lowest - 1, z))
                lowest--;
            var bottom = new VectorD(x + 0.5f, lowest, z + 0.5f);
            return body.Terrain.IsFree(body.Dimension.CreateBBFromPosition(bottom), CanOpenDoors) && Accepts(bottom, allowHazard)
                ? bottom
                : null;
        }

        // A path-cost callback can start another search while these candidates are still being inspected.
        var candidates = surfaces ?? [];
        surfaces = null;
        try
        {
            if (float.IsNaN(this.maximumRise))
                this.maximumRise = Math.Max(1.125f, body.StepHeight);
            var maximumRise = this.maximumRise;
            if (maximumFall < 0)
                maximumFall = body.MaxFall;
            var dimension = body.Level.DimensionType.Element;
            var lowest = Math.Max(dimension.MinY, Math.Floor(currentY - maximumFall) - 1);
            var highest = Math.Min((double)dimension.MinY + dimension.Height - 1, Math.Floor(currentY + maximumRise));
            for (var y = (int)highest; y >= lowest; y--)
            {
                var block = body.Terrain.GetBlock(new Vector(x, y, z));
                if (block == null)
                    continue;
                if (CanOpenDoors && TagsRegistry.Block.WoodenDoors.Entries.Contains(block.RegistryId))
                    continue;

                var shapes = BlockCollisionShapes.Get(body.Level, new Vector(x, y, z), block);
                for (var index = 0; index < shapes.Count; index++)
                {
                    var shape = shapes[index];
                    if (shape.Min.X <= 0.5f && shape.Max.X >= 0.5f && shape.Min.Z <= 0.5f && shape.Max.Z >= 0.5f)
                        candidates.Add(y + shape.Max.Y);
                }
            }

            // Highest first, each height once, as Distinct().OrderByDescending() gave them, without their allocations.
            candidates.Sort(static (left, right) => right.CompareTo(left));
            for (var index = 0; index < candidates.Count; index++)
            {
                var y = candidates[index];
                if (index > 0 && candidates[index - 1] == y)
                    continue;
                if (y > currentY + maximumRise + 0.00001f || y < currentY - maximumFall)
                    continue;

                var position = new VectorD(x + 0.5f, StandingY(x, z, y), z + 0.5f);
                var bounds = body.Dimension.CreateBBFromPosition(position);
                if (body.Terrain.IsFree(bounds, CanOpenDoors) && Accepts(position, allowHazard))
                    return position;
            }

            return null;
        }
        finally
        {
            candidates.Clear();
            surfaces = candidates;
        }
    }

    // Vanilla classifies every water state, waterlogged ones included, as PathType.WATER; the generated state table holds that.
    private bool IsWater(int x, int y, int z) =>
        body.Terrain.GetBlock(new Vector(x, y, z)) is { } block && PathTypeClassifier.Base(block.GetHashCode()) == PathType.WATER;

    // Vanilla's WalkNodeEvaluator.a(node, side, side): a diagonal needs both orthogonal nodes, neither higher than the node
    // nor a closed wooden door, and a side level with the node needs a non-negative malus (fences excepted for narrow mobs).
    private bool CornerAllowed(VectorD current, VectorD? sideX, VectorD? sideZ)
    {
        if (sideX is not VectorD sx || sideZ is not VectorD sz)
            return false;
        if (sx.Y > current.Y || sz.Y > current.Y)
            return false;

        var sxType = PathTypeClassifier.ForNode(body, (Vector)sx.Floor());
        var szType = PathTypeClassifier.ForNode(body, (Vector)sz.Floor());
        if (sxType == PathType.WALKABLE_DOOR || szType == PathType.WALKABLE_DOOR)
            return false;

        var fence = sxType == PathType.FENCE && szType == PathType.FENCE && body.Dimension.Width < 0.5f;
        return (sz.Y < current.Y || GetCost(sz) >= 0 || fence) && (sx.Y < current.Y || GetCost(sx) >= 0 || fence);
    }

    // Vanilla's path nodes are whole cells: a partial block's top inside a BLOCKED cell (a bottom slab) stands in the cell above.
    private double StandingY(int x, int z, double top)
    {
        var cell = (int)Math.Floor(top);
        if (top == cell || body.Terrain.GetBlock(new Vector(x, cell, z)) is not { } block)
            return top;
        return PathTypeClassifier.Base(block.GetHashCode()) == PathType.BLOCKED ? cell + 1 : top;
    }

    public IEnumerable<VectorD> GetNeighbors(VectorD current)
    {
        // Vanilla's cardinal acceptance: a hazardous node may step to another hazardous node.
        var allowHazard = GetCost(current) < 0;
        foreach (var (x, z) in directions)
        {
            var next = FindGround((int)Math.Floor(current.X) + x, (int)Math.Floor(current.Z) + z, current.Y, allowHazard);
            if (next is not VectorD position)
                continue;

            if (x != 0 && z != 0)
            {
                var sideX = FindGround((int)Math.Floor(current.X) + x, (int)Math.Floor(current.Z), current.Y, allowHazard);
                var sideZ = FindGround((int)Math.Floor(current.X), (int)Math.Floor(current.Z) + z, current.Y, allowHazard);
                if (!CornerAllowed(current, sideX, sideZ))
                    continue;
            }

            var raisedCurrent = new VectorD(current.X, Math.Max(current.Y, position.Y), current.Z);
            var raisedNext = new VectorD(position.X, raisedCurrent.Y, position.Z);
            var currentBounds = body.Dimension.CreateBBFromPosition(raisedCurrent);
            var nextBounds = body.Dimension.CreateBBFromPosition(raisedNext);
            var passage = new BoundingBox(VectorD.Min(currentBounds.Min, nextBounds.Min), VectorD.Max(currentBounds.Max, nextBounds.Max));
            if (body.Terrain.IsFree(passage, CanOpenDoors) && HasStepUpClearance(current, position))
                yield return position;
        }
    }

    // Vanilla's jump search rejects a step up for a mob narrower than one block when its body would hit the cell above the start.
    private bool HasStepUpClearance(VectorD current, VectorD position)
    {
        if (position.Y <= current.Y)
            return true;

        // Vanilla's jump search: no jump from a fence, unpassable rail, trapdoor or powder snow, from sticky honey,
        // or when the cell above the start is unpassable.
        var start = new Vector((int)Math.Floor(current.X), (int)Math.Floor(current.Y), (int)Math.Floor(current.Z));
        var startType = PathTypeClassifier.ForNode(body, start);
        if (startType is PathType.FENCE or PathType.UNPASSABLE_RAIL or PathType.TRAPDOOR or PathType.POWDER_SNOW or PathType.STICKY_HONEY)
            return false;
        var aboveType = PathTypeClassifier.ForNode(body, new Vector(start.X, start.Y + 1, start.Z));
        if (body.Malus(PathNodeMapping.ToPublic(aboveType)) < 0)
            return false;

        if (body.Dimension.Width >= 1)
            return true;

        var halfWidth = body.Dimension.Width / 2;
        var headCell = Math.Floor(current.Y) + 1;
        var box = new BoundingBox(
            new VectorD(position.X - halfWidth, headCell + 0.001f, position.Z - halfWidth),
            new VectorD(position.X + halfWidth, position.Y + body.Dimension.Height - 0.002f, position.Z + halfWidth));
        return body.Terrain.IsFree(box, CanOpenDoors);
    }

    public double GetCost(VectorD position)
    {
        var feet = body.Terrain.GetBlock((Vector)position.Floor());
        var below = body.Terrain.GetBlock((Vector)(position - new VectorD(0, 0.01f, 0)).Floor());
        // Negative infinity marks a cell with no node; a hazardous node has a finite negative cost.
        if (feet == null || below == null)
            return double.NegativeInfinity;

        // This surface finder stands on a floor whose own type a mob avoids (lava, cactus, fences, powder snow) only
        // where it rejects it; the path search reaches the same cells through vanilla's node rules instead.
        var floorType = PathTypeClassifier.Base(below.GetHashCode());
        if (body is MobPathBody && floorType != PathType.BLOCKED && body.Malus(PathNodeMapping.ToPublic(floorType)) < 0)
            return -1;

        return body.NodeCost((Vector)position.Floor(), feet, below);
    }

    private bool Accepts(VectorD position, bool allowHazard)
    {
        var cost = GetCost(position);
        return cost >= 0 || allowHazard && !double.IsNegativeInfinity(cost);
    }
}


/// <summary>
/// Vanilla's <c>PathFinder.findPath</c> A* search over the nodes the body's evaluator accepts: walking, flying,
/// swimming or amphibious (see <see cref="NodeEvaluators"/>). A raw search keeps the target cell it is given;
/// ground navigation adjusts a target to the terrain surface before asking.
/// </summary>
#pragma warning disable CS0618 // Supports the legacy path-search contract.
internal sealed class PathFinder(IPathBody body)
#pragma warning restore CS0618
{
    // The evaluator kept between searches, made again when the body's navigation changes kind.
    private INodeEvaluator? evaluator;
    private NavigationKind evaluatorKind;
    private int searching;
    [ThreadStatic] private static SearchQueue? searchOpen;
    [ThreadStatic] private static List<PathNode>? searchNeighbors;

    internal float RequiredPathLength { get; set; } = 16;
    internal float MaxVisitedNodesMultiplier { get; set; } = 1;
    internal int VisitedNodes { get; private set; }

    // Reading the current range for each search also covers modifiers and plugin attribute updates, without
    // introducing an attribute callback that could enter navigation while its owner's lock is held.
    internal int VisitBudget => (int)(MathF.Floor(Math.Max(RequiredPathLength, body.FollowRange) * 16)
        * MaxVisitedNodesMultiplier);

    /// <summary>Finds the path to one target: a search over a set holding only the target's cell.</summary>
    public MobPath? FindPath(VectorD target, int reach = 1, float? maxPathLength = null) =>
        FindPath([(Vector)target.Floor()], reach, maxPathLength);

    /// <summary>
    /// Finds one path toward several target cells in a single search, as vanilla does for a batch of points of
    /// interest. The search stops at the first node within <paramref name="reach"/> blocks (Manhattan) of any target.
    /// Of the targets that node reaches, the one whose path has the fewest nodes wins. When none is reached, the
    /// partial path ending nearest its own target wins, then the one with the fewest nodes.
    /// </summary>
    /// <remarks>
    /// The remaining ties go to the target vanilla's hash sets visit first (see <see cref="Goal"/>). That order depends
    /// on the cells and, where two share a hash bin, on the order of <paramref name="targets"/>. A repeated cell
    /// counts once.
    /// </remarks>
    /// <returns>
    /// The path, whose <see cref="MobPath.Target"/> is the chosen cell of <paramref name="targets"/> and whose
    /// <see cref="MobPath.ReachedTarget"/> tells whether the search reached it; null without targets.
    /// </returns>
    public MobPath? FindPath(ReadOnlySpan<Vector> targets, int reach, float? maxPathLength = null)
    {
        if (targets.IsEmpty)
            return null;

        // Nearly every search has one target, which needs no order and no array.
        if (targets.Length == 1)
        {
            var goal = new Goal(targets[0]);
            return FindPath(new Span<Goal>(ref goal), reach, maxPathLength);
        }

        return FindPath(Goal.InVanillaOrder(targets), reach, maxPathLength);
    }

    private MobPath? FindPath(Span<Goal> goals, int reach, float? maxPathLength)
    {
        // Terrain and a plugin body's abilities can be a plugin's: read them before taking anything, so a throwing
        // getter leaves nothing held.
        using var pathTypes = PathTypeClassifier.CacheDuringSearch(body.Terrain);
        var kind = NodeEvaluators.KindOf(body);

        // Detach cached storage for the lifetime of this call, so nested searches cannot borrow or clear it.
        var open = searchOpen ?? new();
        var neighbors = searchNeighbors ?? [];
        searchOpen = null;
        searchNeighbors = null;
        var retained = Interlocked.CompareExchange(ref searching, 1, 0) == 0;
        try
        {
            var search = new Search(open, neighbors, EvaluatorFor(kind, retained));
            var found = Run(search, goals, reach, maxPathLength, out var visited);
            VisitedNodes = visited;
            return found;
        }
        finally
        {
            open.Clear();
            neighbors.Clear();
            searchOpen = open;
            searchNeighbors = neighbors;
            if (retained)
                Volatile.Write(ref searching, 0);
        }
    }

    // The kept evaluator when this search holds it; a search nested inside another gets one of its own.
    private INodeEvaluator EvaluatorFor(NavigationKind kind, bool retained)
    {
        if (!retained)
            return NodeEvaluators.Create(kind, body);

        if (evaluator is null || evaluatorKind != kind)
        {
            evaluator = NodeEvaluators.Create(kind, body);
            evaluatorKind = kind;
        }

        return evaluator;
    }

    private readonly record struct Search(SearchQueue Open, List<PathNode> Neighbors, INodeEvaluator Evaluator);

    private MobPath Run(Search search, Span<Goal> goals, int reach, float? maxPathLength, out int visited)
    {
        visited = 0;
        search.Evaluator.Prepare();
        var first = search.Evaluator.Start();

        var range = maxPathLength ?? Math.Max(RequiredPathLength, body.FollowRange);
        first.Cost = 0;
        first.Estimate = Approach(goals, first);
        search.Open.Add(first);
        var budget = VisitBudget;

        // PathFinder.findPath counts before removing a node: a budget of N processes at most N - 1 nodes.
        while (search.Open.Count > 0 && visited + 1 < budget)
        {
            var current = search.Open.Take();
            current.Closed = true;
            visited++;
            if (MarkReached(goals, current, reach))
                return BuildPath(ShortestReached(goals), true);

            if (Distance(current.Position, first.Position) >= range)
                continue;

            search.Evaluator.GetNeighbors(current, search.Neighbors);
            foreach (var next in search.Neighbors)
                Relax(search.Open, current, next, next.CostMalus, range, goals);
        }

        return BuildPath(NearestMissed(goals), false);
    }

    /// <summary>
    /// One target of a search and the node nearest it so far, which its path ends at whether or not it is reached.
    /// </summary>
    private struct Goal(Vector cell)
    {
        // A Java hash table's smallest default size.
        private const int DefaultBins = 16;

        private readonly VectorD center = new(cell.X + 0.5, cell.Y, cell.Z + 0.5);
        private float nearestDistance = float.MaxValue;

        public Vector Cell { get; } = cell;

        // Set from the start node on, which every search measures first.
        public PathNode Nearest { get; private set; } = null!;

        public bool Reached { get; set; }

        /// <summary>Measures a node's distance to the target, keeping the node when it's strictly nearest.</summary>
        public float Approach(PathNode node)
        {
            var distance = Distance(node.Position, center);
            if (distance < nearestDistance)
            {
                nearestDistance = distance;
                Nearest = node;
            }

            return distance;
        }

        public readonly int BlocksFrom(PathNode node)
        {
            var delta = node.Cell - Cell;
            return Math.Abs(delta.X) + Math.Abs(delta.Y) + Math.Abs(delta.Z);
        }

        /// <summary>
        /// The distinct targets in the order vanilla's target map visits them. Vanilla collects the cells in a hash set
        /// and fills the map from it. Both visit their bins in ascending order and a bin's cells in insertion order, so
        /// two stable sorts give the same order. It decides which of two equally good targets a mob takes.
        /// </summary>
        public static Goal[] InVanillaOrder(ReadOnlySpan<Vector> targets)
        {
            var cells = targets.ToArray().Distinct().ToArray();
            var bins = Math.Max(DefaultBins, BinsFor(cells.Length));

            return
            [
                .. cells
                    .OrderBy(target => Bin(PositionHash(target), bins))
                    .OrderBy(target => Bin(NodeHash(target), bins))
                    .Select(target => new Goal(target))
            ];
        }

        /// <summary>The target's bin in vanilla's set of reached targets, sized for all the search's targets.</summary>
        public readonly int ReachedBin(int targetCount) => Bin(NodeHash(Cell), BinsFor(targetCount));

        // The smallest power of two that holds the entries at Java's load factor of three quarters.
        private static int BinsFor(int entries) =>
            (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)(entries * 4 + 2) / 3);

        // Java's HashMap folds a hash's upper half into the lower one before it takes the bin.
        private static int Bin(int hash, int bins) => (hash ^ (hash >>> 16)) & (bins - 1);

        // The hash of vanilla's block positions.
        private static int PositionHash(Vector cell) => unchecked((cell.Y + cell.Z * 31) * 31 + cell.X);

        // The hash of vanilla's path nodes, which packs the cell's coordinates and the signs of X and Z.
        private static int NodeHash(Vector cell)
        {
            var hash = (cell.Y & 0xFF) | (cell.X & 0x7FFF) << 8 | (cell.Z & 0x7FFF) << 24;
            if (cell.X < 0)
                hash |= int.MinValue;
            if (cell.Z < 0)
                hash |= 0x8000;

            return hash;
        }
    }

    // The distance from a node to the nearest target. Every target sees the node, to keep its own nearest.
    private static float Approach(Span<Goal> goals, PathNode node)
    {
        var nearest = float.MaxValue;
        foreach (ref var goal in goals)
            nearest = Math.Min(nearest, goal.Approach(node));

        return nearest;
    }

    // Marks every target within reach of a node, and tells whether there is one.
    private static bool MarkReached(Span<Goal> goals, PathNode node, int reach)
    {
        var reached = false;
        foreach (ref var goal in goals)
        {
            goal.Reached = goal.BlocksFrom(node) <= reach;
            reached |= goal.Reached;
        }

        return reached;
    }

    // The reached target with the shortest path. Equal ones go by vanilla's reached set, then by target order.
    private static Goal ShortestReached(ReadOnlySpan<Goal> goals)
    {
        if (goals.Length == 1)
            return goals[0];

        var chosen = goals[0];
        var chosenRank = (Nodes: int.MaxValue, Bin: int.MaxValue);
        foreach (var goal in goals)
        {
            if (!goal.Reached)
                continue;

            var rank = (NodeCount(goal.Nearest), goal.ReachedBin(goals.Length));
            if (rank.CompareTo(chosenRank) >= 0)
                continue;

            chosen = goal;
            chosenRank = rank;
        }

        return chosen;
    }

    // The target whose partial path ends nearest it, then the one with the shortest path, then by target order.
    private static Goal NearestMissed(ReadOnlySpan<Goal> goals)
    {
        if (goals.Length == 1)
            return goals[0];

        var chosen = goals[0];
        var chosenRank = (Blocks: int.MaxValue, Nodes: int.MaxValue);
        foreach (var goal in goals)
        {
            var rank = (goal.BlocksFrom(goal.Nearest), NodeCount(goal.Nearest));
            if (rank.CompareTo(chosenRank) >= 0)
                continue;

            chosen = goal;
            chosenRank = rank;
        }

        return chosen;
    }

    private static int NodeCount(PathNode end)
    {
        var count = 0;
        for (var node = end; node is not null; node = node.Parent)
            count++;

        return count;
    }

    private static void Relax(
        SearchQueue open,
        PathNode current,
        PathNode next,
        float malus,
        float range,
        Span<Goal> goals)
    {
        var distance = Distance(current.Position, next.Position);
        // Vanilla records the latest approach distance even when that approach does not improve g.
        // This affects which frontier nodes can expand near the maximum walked length.
        next.Walked = current.Walked + distance;
        var cost = current.Cost + distance + malus;
        if (next.Walked >= range || next.QueueIndex >= 0 && cost >= next.Cost)
            return;

        next.Parent = current;
        next.Cost = cost;
        next.Estimate = cost + Approach(goals, next) * 1.5f;
        open.AddOrUpdate(next);
    }

    private static float Distance(VectorD left, VectorD right) => (float)(left - right).Magnitude;

    private static MobPath BuildPath(Goal goal, bool reached)
    {
        var positions = new List<VectorD>();
        var types = new List<PathType>();
        for (var node = goal.Nearest; node is not null; node = node.Parent)
        {
            positions.Add(node.Position);
            types.Add(node.Type);
        }

        positions.Reverse();
        types.Reverse();
        return new MobPath(positions, reached, types, goal.Cell);
    }

    // A binary queue with in-place cost changes. Equal-cost insertion stays below its parent, and removal
    // chooses the right child on a tie, matching the ordering observed in vanilla's deterministic searches.
    private sealed class SearchQueue
    {
        private readonly List<PathNode> entries = [];
        public int Count => entries.Count;

        public void Clear() => entries.Clear();

        public void Add(PathNode node)
        {
            node.QueueIndex = entries.Count;
            entries.Add(node);
            Raise(node.QueueIndex);
        }

        public void AddOrUpdate(PathNode node)
        {
            if (node.QueueIndex < 0)
                Add(node);
            else
                Raise(node.QueueIndex);
        }

        public PathNode Take()
        {
            var first = entries[0];
            var last = entries[^1];
            entries.RemoveAt(entries.Count - 1);
            first.QueueIndex = -1;
            if (entries.Count == 0)
                return first;

            Set(0, last);
            var index = 0;
            while (index * 2 + 1 < entries.Count)
            {
                var child = index * 2 + 1;
                if (child + 1 < entries.Count && entries[child + 1].Estimate <= entries[child].Estimate)
                    child++;
                if (entries[child].Estimate >= last.Estimate)
                    break;
                Set(index, entries[child]);
                index = child;
            }
            Set(index, last);
            return first;
        }

        private void Raise(int index)
        {
            var node = entries[index];
            while (index > 0)
            {
                var parent = (index - 1) / 2;
                if (entries[parent].Estimate <= node.Estimate)
                    break;
                Set(index, entries[parent]);
                index = parent;
            }
            Set(index, node);
        }

        private void Set(int index, PathNode node)
        {
            entries[index] = node;
            node.QueueIndex = index;
        }
    }
}
