using Obsidian.API.AI;
using Obsidian.WorldData.Fluids;

namespace Obsidian.Entities.AI;

/// <summary>
/// Swimming path evaluation as vanilla 26.3's <c>SwimNodeEvaluator</c> performs it: whole-cell nodes in the six
/// face directions and the four level diagonals, accepted only where the mob's whole box is in water. A mob that
/// breaches (a dolphin) may also take a node at the surface with air above, which costs more out of the water. The
/// search depends on these rules and on the order nodes are reached, so they follow vanilla's closely.
/// </summary>
#pragma warning disable CS0618 // Supports the legacy path-search contract.
internal sealed class SwimNodeEvaluator(IPathBody body) : INodeEvaluator
#pragma warning restore CS0618
{
    // Vanilla's extra cost of a node whose cell holds no fluid: a breach into the air above the surface.
    private const float OutOfWaterCost = 8;

    // Direction.values(): down, up, north, south, west, east.
    private static readonly Vector[] faces =
    [
        new(0, -1, 0), new(0, 1, 0), new(0, 0, -1), new(0, 0, 1), new(-1, 0, 0), new(1, 0, 0),
    ];

    // Direction.Plane.HORIZONTAL (north, east, south, west), as indices into the faces; each diagonal pairs a direction
    // with the next one clockwise.
    private static readonly int[] horizontal = [2, 5, 3, 4];

    private readonly Dictionary<Vector, PathNode> nodes = [];
    private readonly PathNodePool nodePool = new();
    private readonly Dictionary<Vector, PathType> types = [];
    private readonly PathNode?[] around = new PathNode?[6];
    private int sizeX;
    private int sizeY;
    private bool breaches;

    public void Prepare()
    {
        nodes.Clear();
        nodePool.Reset();
        types.Clear();
        sizeX = (int)MathF.Floor(body.Dimension.Width + 1);
        sizeY = (int)MathF.Floor(body.Dimension.Height + 1);
        breaches = body is MobPathBody { Breaches: true };
    }

    /// <summary>Vanilla <c>getStart</c>: the cell at the minimum corner of the mob's box, half a block up.</summary>
    public PathNode Start()
    {
        var bounds = body.Dimension.CreateBBFromPosition(body.Position);
        var cell = new Vector(
            (int)Math.Floor(bounds.Min.X),
            (int)Math.Floor(bounds.Min.Y + 0.5),
            (int)Math.Floor(bounds.Min.Z));
        return GetNode(cell);
    }

    /// <summary>
    /// Vanilla <c>getNeighbors</c>: the six faces in turn, then each level diagonal whose two sides have a non-negative
    /// cost.
    /// </summary>
    public void GetNeighbors(PathNode current, List<PathNode> output)
    {
        output.Clear();
        var cell = current.Cell;
        for (var index = 0; index < faces.Length; index++)
        {
            var node = Accept(cell + faces[index]);
            around[index] = node;
            if (IsOpen(node, current))
                output.Add(node!);
        }

        for (var index = 0; index < horizontal.Length; index++)
        {
            var first = horizontal[index];
            var second = horizontal[(index + 1) % horizontal.Length];
            if (!HasMalus(around[first]) || !HasMalus(around[second]))
                continue;

            var diagonal = Accept(cell + faces[first] + faces[second]);
            if (IsOpen(diagonal, current))
                output.Add(diagonal!);
        }
    }

    // Vanilla isNodeValid: a node the search hasn't closed. A plugin's body or terrain must also allow the step.
    private bool IsOpen(PathNode? node, PathNode current) =>
        node is { Closed: false } && NodeEvaluators.PluginAllowsEdge(body, current, node, EdgeClearance.Water);

    private static bool HasMalus(PathNode? node) => node is { CostMalus: >= 0 };

    // Vanilla findAcceptedNode: a water node, or a breach for a mob that breaches, when its cost allows it. A node out
    // of the water costs more every time it is evaluated.
    private PathNode? Accept(Vector cell)
    {
        var type = BoxType(cell);
        var swimmable = type == PathType.WATER || breaches && type == PathType.BREACH;
        if (!swimmable)
            return null;

        var cost = Malus(type);
        if (cost < 0)
            return null;

        var node = GetNode(cell);
        node.Type = type;
        node.CostMalus = Math.Max(node.CostMalus, cost);
        if (body.Terrain.GetBlock(cell) is not { } block || FluidState.Of(block).IsEmpty)
            node.CostMalus += OutOfWaterCost;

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

    private PathType BoxType(Vector cell)
    {
        if (!types.TryGetValue(cell, out var type))
        {
            type = Classify(cell);
            types.TryAdd(cell, type);
        }

        return type;
    }

    // Vanilla getPathTypeOfMob: each cell of the box in turn is a breach when it is air over a block a swimmer may
    // pass, and blocked when it holds no water. A box wholly in water is water when the last cell it checked lets a
    // swimmer through.
    private PathType Classify(Vector cell)
    {
        var last = BlocksRegistry.Air;
        for (var x = cell.X; x < cell.X + sizeX; x++)
        {
            for (var y = cell.Y; y < cell.Y + sizeY; y++)
            {
                for (var z = cell.Z; z < cell.Z + sizeX; z++)
                {
                    var block = body.Terrain.GetBlock(new Vector(x, y, z)) ?? BlocksRegistry.Air;
                    var below = body.Terrain.GetBlock(new Vector(x, y - 1, z)) ?? BlocksRegistry.Air;
                    var fluid = FluidState.Of(block);
                    if (fluid.IsEmpty && PathTypeClassifier.PathfindableInWater(below) && block.IsAir)
                        return PathType.BREACH;
                    if (!fluid.IsWater)
                        return PathType.BLOCKED;

                    last = block;
                }
            }
        }

        return PathTypeClassifier.PathfindableInWater(last) ? PathType.WATER : PathType.BLOCKED;
    }

    private float Malus(PathType type) => body.Malus(PathNodeMapping.ToPublic(type));
}
