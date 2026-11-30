using Obsidian.API.AI;

namespace Obsidian.Entities.AI;

/// <summary>
/// Flying path evaluation as vanilla 26.3's <c>FlyNodeEvaluator</c> performs it: whole-cell nodes in all 26
/// directions, accepted from the mob's bounding-box type under the flying cell rules
/// (<see cref="PathTypeClassifier.FlyStatic"/>). A diagonal needs every node it cuts past to be passable, and a
/// walkable node, one above solid ground, costs a little more each time the search reaches it, which keeps fliers
/// off the ground. The search depends on these rules and on the order nodes are reached, so they follow vanilla's
/// closely.
/// </summary>
#pragma warning disable CS0618 // Supports the legacy path-search contract.
internal sealed class FlyNodeEvaluator(IPathBody body) : INodeEvaluator, PathTypeClassifier.ICellRules
#pragma warning restore CS0618
{
    // Vanilla's start candidates for a mob whose box averages under a block: ten random cells of its box grown to
    // 1.1 blocks a side.
    private const int StartCandidates = 10;
    private const float InflatedStartSize = 1.1f;

    private readonly Dictionary<Vector, PathNode> nodes = [];
    private readonly PathNodePool nodePool = new();
    private readonly Dictionary<Vector, PathType> boxTypes = [];
    private readonly Dictionary<Vector, PathType> cellTypes = [];
    private int minimumY;
    private Vector mobCell;
    private bool canFloat;

    public void Prepare()
    {
        nodes.Clear();
        nodePool.Reset();
        boxTypes.Clear();
        cellTypes.Clear();
        minimumY = body.Level.DimensionType.Element.MinY;
        mobCell = (Vector)body.Position.Floor();
        canFloat = body.CanFloat;
    }

    /// <summary>
    /// Vanilla <c>getStart</c>: the cell at the mob's height, or above the water a floating mob is in. When the mob
    /// can't start there, a corner of its box at its own block height, or for a small mob a random cell around it, that
    /// it can start from.
    /// </summary>
    public PathNode Start()
    {
        var position = body.Position;
        var x = (int)Math.Floor(position.X);
        var z = (int)Math.Floor(position.Z);
        int startY;
        if (canFloat && body.InWater)
        {
            startY = (int)Math.Floor(position.Y);
            while (body.Terrain.GetBlock(new Vector(x, startY, z)) is { RegistryId: BlockIds.Water })
                startY++;
        }
        else
        {
            startY = (int)Math.Floor(position.Y + 0.5);
        }

        var cell = new Vector(x, startY, z);
        if (!CanStartAt(cell))
        {
            foreach (var candidate in StartCandidateCells())
            {
                if (CanStartAt(candidate))
                    return StartNode(candidate);
            }
        }

        return StartNode(cell);
    }

    private bool CanStartAt(Vector cell) => Malus(BoxType(cell)) >= 0;

    private PathNode StartNode(Vector cell)
    {
        var node = GetNode(cell);
        node.Type = BoxType(cell);
        node.CostMalus = Malus(node.Type);
        return node;
    }

    // The cells vanilla tries when the mob can't start in its own: its box's corners at its block height for a mob a
    // block or more across on average, otherwise cells drawn lazily from the mob's random, as vanilla draws them.
    private IEnumerable<Vector> StartCandidateCells()
    {
        var position = body.Position;
        var bounds = body.Dimension.CreateBBFromPosition(position);
        var size = bounds.Max - bounds.Min;
        var blockY = (int)Math.Floor(position.Y);
        if ((size.X + size.Y + size.Z) / 3 >= 1)
        {
            yield return new Vector((int)Math.Floor(bounds.Min.X), blockY, (int)Math.Floor(bounds.Min.Z));
            yield return new Vector((int)Math.Floor(bounds.Min.X), blockY, (int)Math.Floor(bounds.Max.Z));
            yield return new Vector((int)Math.Floor(bounds.Max.X), blockY, (int)Math.Floor(bounds.Min.Z));
            yield return new Vector((int)Math.Floor(bounds.Max.X), blockY, (int)Math.Floor(bounds.Max.Z));
            yield break;
        }

        var padding = new VectorD(
            Math.Max(0, InflatedStartSize - size.X),
            Math.Max(0, InflatedStartSize - size.Y),
            Math.Max(0, InflatedStartSize - size.Z));
        var min = (Vector)(bounds.Min - padding).Floor();
        var max = (Vector)(bounds.Max + padding).Floor();
        Random random = body is MobPathBody mob ? mob.Random : Random.Shared;
        for (var drawn = 0; drawn < StartCandidates; drawn++)
        {
            var x = min.X + random.Next(max.X - min.X + 1);
            var y = min.Y + random.Next(max.Y - min.Y + 1);
            var z = min.Z + random.Next(max.Z - min.Z + 1);
            yield return new Vector(x, y, z);
        }
    }

    /// <summary>
    /// Vanilla <c>getNeighbors</c>: the six faces, then the twelve edges whose two faces have a non-negative cost,
    /// then the eight corners whose three faces and three edges all do.
    /// </summary>
    public void GetNeighbors(PathNode current, List<PathNode> output)
    {
        output.Clear();
        var (x, y, z) = (current.Cell.X, current.Cell.Y, current.Cell.Z);

        var south = Accept(x, y, z + 1);
        var west = Accept(x - 1, y, z);
        var east = Accept(x + 1, y, z);
        var north = Accept(x, y, z - 1);
        var up = Accept(x, y + 1, z);
        var down = Accept(x, y - 1, z);
        AddIfOpen(output, current, south);
        AddIfOpen(output, current, west);
        AddIfOpen(output, current, east);
        AddIfOpen(output, current, north);
        AddIfOpen(output, current, up);
        AddIfOpen(output, current, down);

        var southUp = AcceptBetween(output, current, x, y + 1, z + 1, south, up);
        var westUp = AcceptBetween(output, current, x - 1, y + 1, z, west, up);
        var eastUp = AcceptBetween(output, current, x + 1, y + 1, z, east, up);
        var northUp = AcceptBetween(output, current, x, y + 1, z - 1, north, up);
        var southDown = AcceptBetween(output, current, x, y - 1, z + 1, south, down);
        var westDown = AcceptBetween(output, current, x - 1, y - 1, z, west, down);
        var eastDown = AcceptBetween(output, current, x + 1, y - 1, z, east, down);
        var northDown = AcceptBetween(output, current, x, y - 1, z - 1, north, down);
        var northEast = AcceptBetween(output, current, x + 1, y, z - 1, north, east);
        var southEast = AcceptBetween(output, current, x + 1, y, z + 1, south, east);
        var northWest = AcceptBetween(output, current, x - 1, y, z - 1, north, west);
        var southWest = AcceptBetween(output, current, x - 1, y, z + 1, south, west);

        AcceptCorner(output, current, x + 1, y + 1, z - 1, northEast, north, east, up, northUp, eastUp);
        AcceptCorner(output, current, x + 1, y + 1, z + 1, southEast, south, east, up, southUp, eastUp);
        AcceptCorner(output, current, x - 1, y + 1, z - 1, northWest, north, west, up, northUp, westUp);
        AcceptCorner(output, current, x - 1, y + 1, z + 1, southWest, south, west, up, southUp, westUp);
        AcceptCorner(output, current, x + 1, y - 1, z - 1, northEast, north, east, down, northDown, eastDown);
        AcceptCorner(output, current, x + 1, y - 1, z + 1, southEast, south, east, down, southDown, eastDown);
        AcceptCorner(output, current, x - 1, y - 1, z - 1, northWest, north, west, down, northDown, westDown);
        AcceptCorner(output, current, x - 1, y - 1, z + 1, southWest, south, west, down, southDown, westDown);
    }

    // An edge node, kept when both faces it passes have a non-negative cost. Vanilla evaluates it either way.
    private PathNode? AcceptBetween(List<PathNode> output, PathNode current, int x, int y, int z, PathNode? first, PathNode? second)
    {
        var node = Accept(x, y, z);
        if (HasMalus(first) && HasMalus(second))
            AddIfOpen(output, current, node);

        return node;
    }

    private void AcceptCorner(List<PathNode> output, PathNode current, int x, int y, int z, params ReadOnlySpan<PathNode?> sides)
    {
        var node = Accept(x, y, z);
        foreach (var side in sides)
        {
            if (!HasMalus(side))
                return;
        }

        AddIfOpen(output, current, node);
    }

    // Vanilla isOpen: a node the search hasn't closed. A plugin's body or terrain must also allow the step.
    private void AddIfOpen(List<PathNode> output, PathNode current, PathNode? node)
    {
        if (node is { Closed: false } && NodeEvaluators.PluginAllowsEdge(body, current, node, EdgeClearance.Volume))
            output.Add(node);
    }

    private static bool HasMalus(PathNode? node) => node is { CostMalus: >= 0 };

    // Vanilla findAcceptedNode: the cell's node when its cost allows it. A walkable cell costs one more every time
    // it is evaluated, as vanilla adds the step after raising the node's cost to the cell's.
    private PathNode? Accept(int x, int y, int z)
    {
        var cell = new Vector(x, y, z);
        var type = BoxType(cell);
        var cost = Malus(type);
        if (cost < 0)
            return null;

        var node = GetNode(cell);
        node.Type = type;
        node.CostMalus = Math.Max(node.CostMalus, cost);
        if (type == PathType.WALKABLE)
            node.CostMalus++;

        return node;
    }

    private PathNode GetNode(Vector cell)
    {
        if (!nodes.TryGetValue(cell, out var node))
        {
            node = nodePool.Take(cell);
            nodes.Add(cell, node);
        }

        return node;
    }

    // Vanilla getCachedPathType: the bounding-box type of a node, once a search.
    private PathType BoxType(Vector cell)
    {
        if (!boxTypes.TryGetValue(cell, out var type))
        {
            type = PathTypeClassifier.ForNode(body, cell, this);
            boxTypes.TryAdd(cell, type);
        }

        return type;
    }

    PathType PathTypeClassifier.ICellRules.CellType(int x, int y, int z)
    {
        var cell = new Vector(x, y, z);
        if (!cellTypes.TryGetValue(cell, out var type))
        {
            type = PathTypeClassifier.FlyStatic(body.Terrain, x, y, z, minimumY, mobCell);
            cellTypes.TryAdd(cell, type);
        }

        return type;
    }

    public float Malus(PathType type) => body.Malus(PathNodeMapping.ToPublic(type));
}
