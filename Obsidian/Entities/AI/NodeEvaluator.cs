using Obsidian.API.AI;

namespace Obsidian.Entities.AI;

/// <summary>
/// The navigation vanilla gives a mob type in its <c>createNavigation</c>: which node evaluator searches its paths and
/// how its navigation follows them.
/// </summary>
internal enum NavigationKind
{
    /// <summary><c>GroundPathNavigation</c>, searching with <see cref="GroundNodeEvaluator"/>.</summary>
    Ground,

    /// <summary><c>FlyingPathNavigation</c>, searching with <see cref="FlyNodeEvaluator"/>.</summary>
    Flying,

    /// <summary>
    /// <c>WaterBoundPathNavigation</c>, searching with <see cref="SwimNodeEvaluator"/>. A dolphin's may breach the
    /// surface.
    /// </summary>
    WaterBound,

    /// <summary><c>AmphibiousPathNavigation</c>, searching with <see cref="AmphibiousNodeEvaluator"/>.</summary>
    Amphibious,

    /// <summary>
    /// The frog's <c>AmphibiousPathNavigation</c>, whose evaluator prefers shallow water and jumps to lily pads and
    /// dripleaves, and which never cuts a corner at a water border.
    /// </summary>
    Frog,
}

/// <summary>
/// The node rules a path search expands by, as vanilla's <c>NodeEvaluator</c>s supply them to <c>PathFinder</c>. One
/// instance serves one search at a time.
/// </summary>
internal interface INodeEvaluator
{
    /// <summary>Starts a search: forgets every node and reads the body's size and abilities.</summary>
    void Prepare();

    /// <summary>The node the search starts from.</summary>
    PathNode Start();

    /// <summary>Replaces <paramref name="output"/> with the nodes reachable from <paramref name="current"/>.</summary>
    void GetNeighbors(PathNode current, List<PathNode> output);
}

/// <summary>Which evaluator searches for a body, and the evaluators a search may use.</summary>
internal static class NodeEvaluators
{
    /// <summary>
    /// The navigation a body searches with: a mob's own (see <see cref="Navigator.Kind"/>); for a plugin's body, flying
    /// when it flies, swimming while it swims in water, and on the ground otherwise.
    /// </summary>
#pragma warning disable CS0618 // Supports the legacy path-search contract.
    public static NavigationKind KindOf(IPathBody body)
#pragma warning restore CS0618
    {
        if (body is MobPathBody mob)
            return mob.NavigationKind;
        if (body.FlyingNavigation)
            return NavigationKind.Flying;

        return body.SwimmingNavigation && body.InWater ? NavigationKind.WaterBound : NavigationKind.Ground;
    }

    /// <summary>A new evaluator of the kind's rules for a body.</summary>
#pragma warning disable CS0618 // Supports the legacy path-search contract.
    public static INodeEvaluator Create(NavigationKind kind, IPathBody body) => kind switch
#pragma warning restore CS0618
    {
        NavigationKind.Flying => new FlyNodeEvaluator(body),
        NavigationKind.WaterBound => new SwimNodeEvaluator(body),
        NavigationKind.Amphibious => new AmphibiousNodeEvaluator(body, frog: false),
        NavigationKind.Frog => new AmphibiousNodeEvaluator(body, frog: true),
        _ => new GroundNodeEvaluator(body),
    };

    /// <summary>
    /// Whether a plugin's body or terrain lets the search step from one node to the next. A mob's own body on its
    /// own terrain is classified by vanilla's block rules alone. Any other body or terrain may impose clearance rules of
    /// its own, so the step must also find the body's box free at the node and along the move there. A ground step
    /// checks the move at the higher endpoint's height, as a mob steps up before it moves across; a volume step
    /// checks the boxes at both endpoints and between them, where vanilla's flying and swimming evaluators require the
    /// nodes a diagonal passes to be clear. A swimming step must also end in the terrain's water.
    /// </summary>
#pragma warning disable CS0618 // Supports the legacy path-search contract.
    public static bool PluginAllowsEdge(
        IPathBody body,
        PathNode from,
        PathNode to,
        EdgeClearance clearance = EdgeClearance.Ground)
#pragma warning restore CS0618
    {
        if (body is MobPathBody && body.Terrain is MobTerrain)
            return true;

        var terrain = body.Terrain;
        var dimension = body.Dimension;
        if (!terrain.IsFree(dimension.CreateBBFromPosition(to.Position), body.CanOpenDoors))
            return false;
        if (clearance == EdgeClearance.Water && !terrain.IsInFluid(to.Position, water: true))
            return false;

        var (start, end) = (from.Position, to.Position);
        if (clearance == EdgeClearance.Ground)
        {
            var height = Math.Max(start.Y, end.Y);
            (start, end) = (new VectorD(start.X, height, start.Z), new VectorD(end.X, height, end.Z));
        }

        var fromBounds = dimension.CreateBBFromPosition(start);
        var toBounds = dimension.CreateBBFromPosition(end);
        var passage = new BoundingBox(
            VectorD.Min(fromBounds.Min, toBounds.Min),
            VectorD.Max(fromBounds.Max, toBounds.Max));
        return terrain.IsFree(passage, body.CanOpenDoors);
    }
}

/// <summary>Which clearance a plugin's body or terrain must allow for a search step.</summary>
internal enum EdgeClearance
{
    /// <summary>A walking step, checked at the higher endpoint's height.</summary>
    Ground,

    /// <summary>A flying or amphibious vertical step, checked between the endpoints as they are.</summary>
    Volume,

    /// <summary>A swimming step: a volume step that must also end in water.</summary>
    Water,
}

/// <summary>
/// Node storage owned by one evaluator, which serves one search at a time. A found path copies positions and types,
/// so its nodes can be reused after the next Prepare. Large searches may allocate more without retaining them all.
/// </summary>
internal sealed class PathNodePool
{
    private const int MaxRetainedNodes = 1024;
    private readonly List<PathNode> retained = [];
    private int used;

    public void Reset()
    {
        // A retained node's parent may be outside the pool after a large search; don't keep that chain alive.
        foreach (var node in retained)
            node.Parent = null;

        used = 0;
    }

    public PathNode Take(Vector cell)
    {
        if (used < retained.Count)
        {
            var node = retained[used++];
            node.Reset(cell);
            return node;
        }

        var created = new PathNode(cell, new VectorD(cell.X + 0.5, cell.Y, cell.Z + 0.5));
        if (retained.Count < MaxRetainedNodes)
            retained.Add(created);

        used++;
        return created;
    }
}
