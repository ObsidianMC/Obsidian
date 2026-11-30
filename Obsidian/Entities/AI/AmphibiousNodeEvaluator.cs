using Obsidian.API.AI;

namespace Obsidian.Entities.AI;

/// <summary>
/// Amphibious path evaluation as vanilla 26.3's <c>AmphibiousNodeEvaluator</c> performs it: the ground rules of
/// <see cref="GroundNodeEvaluator"/>, where water is a node of its own and a mob may also swim straight up or down
/// through it. Walking costs more than swimming during the search, and so does water at a shore
/// (<see cref="PathType.WATER_BORDER"/>). The frog's evaluator also prefers shallow water and treats the cell above a
/// block it jumps to as open.
/// </summary>
#pragma warning disable CS0618 // Supports the legacy path-search contract.
internal sealed class AmphibiousNodeEvaluator(IPathBody body, bool frog)
#pragma warning restore CS0618
    : GroundNodeEvaluator(body), PathTypeClassifier.ICellRules
{
    // Vanilla's malus while an amphibious search runs: walking costs 6 and a water border 4. Water costs nothing,
    // which vanilla also keeps on the mob after the search.
    private const float WalkableCost = 6;
    private const float WaterBorderCost = 4;

    // A mob that prefers shallow water pays one more for each water node this far below sea level.
    private const int DeepWaterDepth = 10;

    private readonly Dictionary<Vector, PathType> cellTypes = [];
    private int seaLevel;

    protected override bool Amphibious => true;

    public override void Prepare()
    {
        base.Prepare();
        cellTypes.Clear();
        seaLevel = SeaLevel(body.Level);
        if (body is MobPathBody mob)
            mob.SetMalus(PathType.WATER, 0);
    }

    /// <summary>
    /// Vanilla <c>getStart</c>: out of water, the ground start; in water, the cell at the minimum corner of the mob's
    /// box half a block up (the frog's at the box's own height).
    /// </summary>
    public override PathNode Start()
    {
        if (!body.InWater)
            return base.Start();

        var bounds = body.Dimension.CreateBBFromPosition(body.Position);
        var lift = frog ? 0 : 0.5;
        var cell = new Vector(
            (int)Math.Floor(bounds.Min.X),
            (int)Math.Floor(bounds.Min.Y + lift),
            (int)Math.Floor(bounds.Min.Z));
        return StartNode(cell);
    }

    /// <summary>
    /// Vanilla <c>getNeighbors</c>: the ground neighbours, then the water nodes straight up and down (not down from a
    /// trapdoor). A mob that prefers shallow water pays more for every water neighbour well below sea level.
    /// </summary>
    public override void GetNeighbors(PathNode current, List<PathNode> output)
    {
        base.GetNeighbors(current, output);
        var cell = current.Cell;
        var here = Classify(cell);
        var jumpSize = JumpSize(cell);
        var height = FloorLevel(cell);

        var up = FindAcceptedNode(cell.X, cell.Y + 1, cell.Z, Math.Max(0, jumpSize - 1), height, (0, 0), here.Type);
        var down = FindAcceptedNode(cell.X, cell.Y - 1, cell.Z, jumpSize, height, (0, 0), here.Type);
        if (IsVerticalNeighborValid(up, current))
            output.Add(up!);
        if (IsVerticalNeighborValid(down, current) && here.Type != PathType.TRAPDOOR)
            output.Add(down!);

        if (!frog)
            return;

        foreach (var neighbor in output)
        {
            if (neighbor.Type == PathType.WATER && neighbor.Cell.Y < seaLevel - DeepWaterDepth)
                neighbor.CostMalus++;
        }
    }

    // Vanilla Level.getSeaLevel, from the level's generator: a flat world's is -63, and a level without a generator
    // that names one keeps the overworld's.
    private static int SeaLevel(API.World.ILevel level)
    {
        if (level is not WorldData.AbstractLevel { Generator: var generator })
            return 63;

        return generator switch
        {
            WorldData.Generators.MojangGenerator mojang => mojang.SeaLevel,
            WorldData.Generators.SuperflatGenerator => -63,
            _ => 63,
        };
    }

    // A plugin's body or terrain must also allow the step, as for every ground neighbour.
    private bool IsVerticalNeighborValid(PathNode? node, PathNode current) =>
        IsNeighborValid(node, current)
        && node!.Type == PathType.WATER
        && NodeEvaluators.PluginAllowsEdge(body, current, node, EdgeClearance.Volume);

    // The bounding-box type by the amphibious cell rules, and the malus the search reads for it.
    protected override (PathType Type, float Cost) Evaluate(Vector cell)
    {
        var type = PathTypeClassifier.ForNode(body, cell, this);
        return (type, Malus(type));
    }

    PathType PathTypeClassifier.ICellRules.CellType(int x, int y, int z)
    {
        var cell = new Vector(x, y, z);
        if (!cellTypes.TryGetValue(cell, out var type))
        {
            type = frog
                ? PathTypeClassifier.FrogStatic(body.Terrain, x, y, z, MinimumY)
                : PathTypeClassifier.AmphibiousStatic(body.Terrain, x, y, z, MinimumY);
            cellTypes.TryAdd(cell, type);
        }

        return type;
    }

    public float Malus(PathType type) => type switch
    {
        PathType.WALKABLE => WalkableCost,
        PathType.WATER_BORDER => WaterBorderCost,
        _ => body.Malus(PathNodeMapping.ToPublic(type)),
    };
}
