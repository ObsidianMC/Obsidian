using Obsidian.API.AI;
using Obsidian.WorldData.Fluids;

namespace Obsidian.Entities.AI;

/// <summary>
/// A path search node: a whole block cell, whose point is its bottom centre, as every vanilla evaluator's nodes are.
/// The search fields are vanilla <c>Node</c>'s, which the evaluator and the search share: a cell evaluated twice in
/// one search is the same node.
/// </summary>
internal sealed class PathNode(Vector cell, VectorD position)
{
    public Vector Cell { get; private set; } = cell;

    public VectorD Position { get; private set; } = position;

    public PathType Type { get; set; } = PathType.BLOCKED;

    public float CostMalus { get; set; }

    public bool Closed { get; set; }

    public PathNode? Parent { get; set; }

    public float Cost { get; set; }

    public float Estimate { get; set; }

    public float Walked { get; set; }

    public int QueueIndex { get; set; } = -1;

    // A pooled node starts exactly as a new one does; no search state survives into its next cell.
    public void Reset(Vector cell)
    {
        Cell = cell;
        Position = new VectorD(cell.X + 0.5, cell.Y, cell.Z + 0.5);
        Type = PathType.BLOCKED;
        CostMalus = 0;
        Closed = false;
        Parent = null;
        Cost = 0;
        Estimate = 0;
        Walked = 0;
        QueueIndex = -1;
    }
}

/// <summary>
/// Ground path evaluation as vanilla 26.3's <c>WalkNodeEvaluator</c> performs it: whole-cell nodes, accepted from the
/// mob's bounding-box path type, the floor level of the block below, step-ups (<c>tryJumpOn</c>), falls
/// (<c>tryFindFirstGroundNodeBelow</c>), sinking through water and the diagonal rules. The search depends on these
/// rules and on the order nodes are reached, so they follow vanilla's closely, including where an already evaluated
/// node's cost is only ever raised. One instance serves one search at a time; <see cref="Prepare"/> starts a search.
/// <see cref="AmphibiousNodeEvaluator"/> extends these rules for mobs that swim as well as walk.
/// </summary>
#pragma warning disable CS0618 // Supports the legacy path-search contract.
internal class GroundNodeEvaluator(IPathBody body) : INodeEvaluator
#pragma warning restore CS0618
{
    private readonly Dictionary<Vector, PathNode> nodes = [];
    private readonly PathNodePool nodePool = new();
    private readonly Dictionary<long, (PathType Type, float Cost)> cells = [];
    private Dictionary<Vector, (PathType Type, float Cost)>? unpackedCells;

    // Direction.Plane.HORIZONTAL: north, east, south, west. Each diagonal pairs a direction with the next one
    // clockwise.
    private static readonly (int X, int Z)[] directions = [(0, -1), (1, 0), (0, 1), (-1, 0)];
    private readonly PathNode?[] cardinals = new PathNode?[4];

    private float width;
    private float height;
    private float stepHeight;
    private int maximumFall;
    private int minimumY;
    private int maximumY;
    private bool canFloat;

    /// <summary>
    /// Vanilla <c>isAmphibious</c>: water is a node in its own right, never sunk through, and a mob stands at the
    /// middle of a water cell whether or not it can float.
    /// </summary>
    protected virtual bool Amphibious => false;

    /// <summary>The lowest cell of the level.</summary>
    protected int MinimumY => minimumY;

    /// <summary>Starts a search: forgets every node and cell, and reads the body's size and abilities once.</summary>
    public virtual void Prepare()
    {
        nodes.Clear();
        nodePool.Reset();
        cells.Clear();
        unpackedCells?.Clear();
        width = body.Dimension.Width;
        height = body.Dimension.Height;
        stepHeight = body.StepHeight;
        maximumFall = body.MaxFall;
        canFloat = body.CanFloat;
        var dimension = body.Level.DimensionType.Element;
        minimumY = dimension.MinY;
        maximumY = dimension.MinY + dimension.Height - 1;
    }

    /// <summary>The node for a cell, shared by every evaluation in the search.</summary>
    public PathNode GetNode(Vector cell)
    {
        if (!nodes.TryGetValue(cell, out var node))
        {
            node = nodePool.Take(cell);
            nodes.Add(cell, node);
        }

        return node;
    }

    /// <summary>
    /// Vanilla <c>getStart</c>: the cell the mob stands in, raised to the water surface for a floating mob, taken
    /// half a block up for a grounded one, or above the first solid block below an airborne one. When that cell
    /// can't be started from, a corner of the mob's box that can is used instead.
    /// </summary>
    public virtual PathNode Start()
    {
        var position = body.Position;
        var x = (int)Math.Floor(position.X);
        var z = (int)Math.Floor(position.Z);
        var startY = (int)Math.Floor(position.Y);
        var standsOnLava = body is MobPathBody { StandsOnLava: true };
        if (standsOnLava && IsLava(new Vector(x, startY, z)))
        {
            while (IsLava(new Vector(x, startY, z)))
                startY++;
            startY--;
        }
        else if (canFloat && body.InWater)
        {
            while (IsWater(new Vector(x, startY, z)))
                startY++;
            startY--;
        }
        else if (body is not MobPathBody mobBody || mobBody.OnGround)
        {
            startY = (int)Math.Floor(position.Y + 0.5);
        }
        else
        {
            startY = AboveFirstSupport(x, (int)Math.Floor(position.Y + 1), z);
        }

        var cell = new Vector(x, startY, z);
        if (!CanStartAt(cell))
        {
            var bounds = body.Dimension.CreateBBFromPosition(position);
            Vector[] corners =
            [
                new((int)Math.Floor(bounds.Min.X), startY, (int)Math.Floor(bounds.Min.Z)),
                new((int)Math.Floor(bounds.Min.X), startY, (int)Math.Floor(bounds.Max.Z)),
                new((int)Math.Floor(bounds.Max.X), startY, (int)Math.Floor(bounds.Min.Z)),
                new((int)Math.Floor(bounds.Max.X), startY, (int)Math.Floor(bounds.Max.Z)),
            ];
            foreach (var corner in corners)
            {
                if (CanStartAt(corner))
                    return StartNode(corner);
            }
        }

        return StartNode(cell);
    }

    // The airborne start: scanning down from the cell above the mob, the cell just above the first block that is
    // neither air nor pathfindable over land.
    private int AboveFirstSupport(int x, int y, int z)
    {
        var startY = y;
        while (y > minimumY)
        {
            startY = y;
            y--;
            if (Block(new Vector(x, y, z)) is { IsAir: false } below && !PathfindableOverLand(below))
                break;
        }

        return startY;
    }

    /// <summary>Vanilla <c>getStartNode</c>: the cell's node, with the cell's type and cost.</summary>
    protected PathNode StartNode(Vector cell)
    {
        var node = GetNode(cell);
        var (type, cost) = Classify(cell);
        node.Type = type;
        node.CostMalus = cost;
        return node;
    }

    private bool CanStartAt(Vector cell)
    {
        var (type, cost) = Classify(cell);
        return type != PathType.OPEN && cost >= 0;
    }

    /// <summary>
    /// Vanilla <c>getNeighbors</c>: the four cardinal nodes in turn, then each diagonal whose two sides allow it.
    /// </summary>
    public virtual void GetNeighbors(PathNode current, List<PathNode> output)
    {
        output.Clear();
        var cell = current.Cell;
        var jumpSize = JumpSize(cell);
        var here = Classify(cell);
        var height = FloorLevel(cell);

        for (var index = 0; index < directions.Length; index++)
        {
            var (dx, dz) = directions[index];
            var node = FindAcceptedNode(cell.X + dx, cell.Y, cell.Z + dz, jumpSize, height, (dx, dz), here.Type);
            cardinals[index] = node;
            if (IsNeighborValid(node, current) && NodeEvaluators.PluginAllowsEdge(body, current, node!))
                output.Add(node!);
        }

        for (var index = 0; index < directions.Length; index++)
        {
            var clockwise = (index + 1) % directions.Length;
            if (!DiagonalSidesAllow(current, cardinals[index], cardinals[clockwise]))
                continue;

            var x = cell.X + directions[index].X + directions[clockwise].X;
            var z = cell.Z + directions[index].Z + directions[clockwise].Z;
            var diagonal = FindAcceptedNode(x, cell.Y, z, jumpSize, height, directions[index], here.Type);
            if (diagonal is { Closed: false, CostMalus: >= 0 } && diagonal.Type != PathType.WALKABLE_DOOR
                && NodeEvaluators.PluginAllowsEdge(body, current, diagonal))
            {
                output.Add(diagonal);
            }
        }
    }

    /// <summary>
    /// How far up the mob may step from a cell (vanilla's jump size): its step height, at least a block, unless the
    /// cell above rejects it or it stands in honey.
    /// </summary>
    protected int JumpSize(Vector cell)
    {
        var above = Classify(cell + Vector.Up);
        var here = Classify(cell);
        return above.Cost >= 0 && here.Type != PathType.STICKY_HONEY
            ? (int)MathF.Floor(MathF.Max(1, stepHeight))
            : 0;
    }

    /// <summary>
    /// Vanilla <c>isNeighborValid</c>: a node the search may still expand, which a hazardous node only is from another
    /// hazardous one.
    /// </summary>
    protected static bool IsNeighborValid(PathNode? node, PathNode current) =>
        node is not null && !node.Closed && (node.CostMalus >= 0 || current.CostMalus < 0);

    // Vanilla isDiagonalValid(node, side, side): both sides exist and are no higher, neither is a walkable door, a
    // mob wider than a block avoids any costly side, and a level side needs a non-negative malus unless both sides are
    // fences a narrow mob passes between.
    private bool DiagonalSidesAllow(PathNode current, PathNode? first, PathNode? second)
    {
        if (first is null || second is null)
            return false;
        if (first.Cell.Y > current.Cell.Y || second.Cell.Y > current.Cell.Y)
            return false;
        if (first.Type == PathType.WALKABLE_DOOR || second.Type == PathType.WALKABLE_DOOR)
            return false;
        if (width > 1 && (first.CostMalus > 0 || second.CostMalus > 0))
            return false;

        var betweenPosts = first.Type == PathType.FENCE && second.Type == PathType.FENCE && width < 0.5;
        var secondAllowed = second.Cell.Y < current.Cell.Y || second.CostMalus >= 0 || betweenPosts;
        var firstAllowed = first.Cell.Y < current.Cell.Y || first.CostMalus >= 0 || betweenPosts;
        return secondAllowed && firstAllowed;
    }

    /// <summary>
    /// Vanilla <c>findAcceptedNode</c>: the cell itself when its cost allows it, a step up onto the cell above, a fall
    /// to the first ground below an open cell, the bottom of water for a mob that sinks, or a closed node for a fence or
    /// closed door, which records the obstacle without letting the search expand it. <paramref name="direction"/> is the
    /// horizontal step taken to reach the cell, zero for a vertical one.
    /// </summary>
    protected PathNode? FindAcceptedNode(int x, int y, int z, int jumpSize, double nodeHeight, (int X, int Z) direction,
        PathType currentType)
    {
        var cell = new Vector(x, y, z);
        if (FloorLevel(cell) - nodeHeight > JumpHeight)
            return null;

        var (type, cost) = Classify(cell);
        PathNode? best = null;
        if (cost >= 0)
            best = RaiseCost(cell, type, cost);

        if (HasPartialCollision(currentType) && best is { CostMalus: >= 0 } && !CanReachWithoutCollision(best))
            best = null;

        // An amphibious mob takes water as it is, as it takes walkable ground.
        if (type == PathType.WALKABLE || Amphibious && type == PathType.WATER)
            return best;

        var mayJump = type != PathType.FENCE
            && type != PathType.UNPASSABLE_RAIL
            && type != PathType.TRAPDOOR
            && type != PathType.POWDER_SNOW;
        if ((best is null || best.CostMalus < 0) && jumpSize > 0 && mayJump)
            return TryJumpOn(cell, jumpSize, nodeHeight, direction, currentType);
        if (!Amphibious && type == PathType.WATER && !canFloat)
            return FirstNonWaterBelow(cell, best);
        if (type == PathType.OPEN)
            return FirstGroundBelow(cell);
        if (HasPartialCollision(type) && best is null)
            return ClosedNode(cell, type);

        return best;
    }

    private double JumpHeight => Math.Max(1.125, stepHeight);

    private static bool HasPartialCollision(PathType type) =>
        type is PathType.FENCE or PathType.DOOR_WOOD_CLOSED or PathType.DOOR_IRON_CLOSED;

    // Vanilla tryJumpOn: the node a block up, which a mob narrower than a block takes only when its box clears the
    // cells between the cell it leaves (along the first direction of a diagonal) and the node it reaches.
    private PathNode? TryJumpOn(Vector cell, int jumpSize, double nodeHeight, (int X, int Z) direction,
        PathType currentType)
    {
        var above = FindAcceptedNode(cell.X, cell.Y + 1, cell.Z, jumpSize - 1, nodeHeight, direction, currentType);
        if (above is null || width >= 1)
            return above;
        if (above.Type != PathType.OPEN && above.Type != PathType.WALKABLE)
            return above;

        var (dx, dz) = direction;
        var centerX = cell.X - dx + 0.5;
        var centerZ = cell.Z - dz + 0.5;
        var halfWidth = width / 2.0;
        var from = new Vector((int)Math.Floor(centerX), cell.Y + 1, (int)Math.Floor(centerZ));
        var clearance = new BoundingBox(
            new VectorD(centerX - halfWidth, FloorLevel(from) + 0.001, centerZ - halfWidth),
            new VectorD(centerX + halfWidth, height + FloorLevel(above.Cell) - 0.002, centerZ + halfWidth));
        return Collides(clearance) ? null : above;
    }

    // Vanilla tryFindFirstNonWaterBelow: every water cell below takes the water cost, and the lowest one is the node.
    private PathNode? FirstNonWaterBelow(Vector cell, PathNode? best)
    {
        for (var y = cell.Y - 1; y > minimumY; y--)
        {
            var below = new Vector(cell.X, y, cell.Z);
            var (type, cost) = Classify(below);
            if (type != PathType.WATER)
                return best;

            best = RaiseCost(below, type, cost);
        }

        return best;
    }

    // Vanilla tryFindFirstGroundNodeBelow: the first cell below that isn't open, blocked when the fall is too far or
    // the cell's cost rejects it.
    private PathNode FirstGroundBelow(Vector cell)
    {
        for (var y = cell.Y - 1; y >= minimumY; y--)
        {
            var below = new Vector(cell.X, y, cell.Z);
            if (cell.Y - y > maximumFall)
                return BlockedNode(below);

            var (type, cost) = Classify(below);
            if (type == PathType.OPEN)
                continue;

            return cost >= 0 ? RaiseCost(below, type, cost) : BlockedNode(below);
        }

        return BlockedNode(cell);
    }

    private PathNode RaiseCost(Vector cell, PathType type, float cost)
    {
        var node = GetNode(cell);
        node.Type = type;
        node.CostMalus = Math.Max(node.CostMalus, cost);
        return node;
    }

    private PathNode BlockedNode(Vector cell)
    {
        var node = GetNode(cell);
        node.Type = PathType.BLOCKED;
        node.CostMalus = -1;
        return node;
    }

    // A fence or closed door the search may not expand; vanilla gives it the type's default malus.
    private PathNode ClosedNode(Vector cell, PathType type)
    {
        var node = GetNode(cell);
        node.Closed = true;
        node.Type = type;
        node.CostMalus = PathTypeMalus.Get(type);
        return node;
    }

    // Vanilla canReachWithoutCollision: sweeps the mob's box from where it stands until its minimum corner meets
    // the node's, in steps no longer than its average side.
    private bool CanReachWithoutCollision(PathNode node)
    {
        var position = body.Position;
        var bounds = body.Dimension.CreateBBFromPosition(position);
        var size = bounds.Max - bounds.Min;
        var delta = new VectorD(
            node.Cell.X - position.X + size.X / 2,
            node.Cell.Y - position.Y + size.Y / 2,
            node.Cell.Z - position.Z + size.Z / 2);
        var steps = (int)Math.Ceiling(delta.Magnitude / ((size.X + size.Y + size.Z) / 3));
        if (steps <= 0)
            return true;

        delta *= 1.0f / steps;
        for (var step = 1; step <= steps; step++)
        {
            bounds = bounds.OffsetBy(delta);
            if (Collides(bounds))
                return false;
        }

        return true;
    }

    private bool Collides(BoundingBox bounds) => !body.Terrain.IsFree(bounds);

    /// <summary>
    /// Vanilla <c>getFloorLevel</c>: where a mob in this cell stands, the top of the collision of the block below,
    /// or the middle of the cell when a floating or amphibious mob is in water there.
    /// </summary>
    protected double FloorLevel(Vector cell)
    {
        if ((canFloat || Amphibious) && IsWater(cell))
            return cell.Y + 0.5;

        return StaticFloorLevel(body, cell);
    }

    /// <summary>The top of the collision of the block below <paramref name="cell"/>, or that block's bottom.</summary>
#pragma warning disable CS0618 // Supports the legacy path-search contract.
    internal static double StaticFloorLevel(IPathBody body, Vector cell)
#pragma warning restore CS0618
    {
        var below = cell + Vector.Down;
        if (below.Y < body.Level.DimensionType.Element.MinY || body.Terrain.GetBlock(below) is not { } block)
            return below.Y;

        var top = double.NegativeInfinity;
        var shapes = BlockCollisionShapes.Get(body.Level, below, block);
        for (var index = 0; index < shapes.Count; index++)
            top = Math.Max(top, shapes[index].Max.Y);

        return double.IsNegativeInfinity(top) ? below.Y : below.Y + top;
    }

    /// <summary>
    /// The cell's bounding-box path type and the cost of a node there (vanilla's <c>getCachedPathType</c> and the
    /// malus it reads), each worked out once a search.
    /// </summary>
    protected (PathType Type, float Cost) Classify(Vector cell)
    {
        // A signed 26/12/26-bit cell covers Minecraft's coordinates. Keep all other plugin coordinates exact too.
        if (cell.X is < -33554432 or > 33554431 || cell.Z is < -33554432 or > 33554431
            || cell.Y is < -2048 or > 2047)
        {
            unpackedCells ??= [];
            if (unpackedCells.TryGetValue(cell, out var unpacked))
                return unpacked;

            unpacked = Evaluate(cell);
            unpackedCells.TryAdd(cell, unpacked);
            return unpacked;
        }

        var key = ((long)(cell.X & 0x3ffffff) << 38)
            | ((long)(cell.Z & 0x3ffffff) << 12) | (uint)(cell.Y & 0xfff);
        if (cells.TryGetValue(key, out var known))
            return known;

        known = Evaluate(cell);
        // A plugin's cost can search again; the terrain is the same, so is its answer.
        cells.TryAdd(key, known);
        return known;
    }

    /// <summary>
    /// Classifies a cell for <see cref="Classify"/>: on the ground, the bounding-box type and the body's cost of
    /// standing there, which a mob or a plugin's body may refine.
    /// </summary>
    protected virtual (PathType Type, float Cost) Evaluate(Vector cell)
    {
        var type = PathTypeClassifier.ForNode(body, cell);
        var feet = Block(cell) ?? BlocksRegistry.Air;
        var floor = Block(cell + Vector.Down) ?? BlocksRegistry.Air;
        return (type, body.NodeCost(cell, feet, floor));
    }

    /// <summary>The block in a cell, or none outside the level's height.</summary>
    protected IBlock? Block(Vector cell) =>
        cell.Y < minimumY || cell.Y > maximumY ? null : body.Terrain.GetBlock(cell);

    private bool IsWater(Vector cell) => Block(cell) is { } block && FluidState.Of(block).IsWater;

    private bool IsLava(Vector cell) => Block(cell) is { } block && FluidState.Of(block).IsLava;

    // Vanilla isPathfindable(LAND), recovered from the generated own-state path type: blocked cells, fences, closed
    // doors and trapdoors, leaves and lava are not; open doors, fluids other than lava, powder snow and honey are;
    // anything else follows vanilla's default, a block whose collision isn't a full cube. Only the airborne start
    // reads it.
    private static bool PathfindableOverLand(IBlock block) => PathTypeClassifier.Base(block.GetHashCode()) switch
    {
        PathType.BLOCKED or PathType.FENCE or PathType.DOOR_WOOD_CLOSED or PathType.DOOR_IRON_CLOSED => false,
        PathType.LEAVES or PathType.LAVA => false,
        PathType.OPEN or PathType.WATER or PathType.DOOR_OPEN or PathType.POWDER_SNOW or PathType.STICKY_HONEY => true,
        PathType.TRAPDOOR => block.GetProperty("open") != "false",
        _ => !block.IsCollisionShapeFullBlock(),
    };
}
