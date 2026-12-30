using Obsidian.WorldData.Fluids;

namespace Obsidian.Entities.AI;

// How each of vanilla's navigations follows a path: GroundPathNavigation, FlyingPathNavigation,
// WaterBoundPathNavigation and AmphibiousPathNavigation differ in where they measure the mob, when they may follow
// the path at all, which waypoint height they send and whether they may head straight for the next node.
public partial class Navigator
{
    private NavigationKind? kind;

    /// <summary>
    /// The navigation vanilla gives this mob type, which decides its search's evaluator and how it follows a path.
    /// Unset, a flying mob navigates as a flier, a swimming one as a swimmer and any other on the ground; a mob
    /// whose vanilla navigation differs sets it in its constructor.
    /// </summary>
    internal NavigationKind Kind
    {
        get => kind ?? DefaultKind();
        set => kind = value;
    }

    /// <summary>
    /// Whether a flying mob's straight-line check stops at fluids, as <c>FlyingPathNavigation</c>'s does. The baby
    /// happy ghast's navigation checks blocks alone.
    /// </summary>
    internal bool FlightClipsFluids { get; set; } = true;

    private NavigationKind DefaultKind()
    {
        if (owner.FlyingNavigation)
            return NavigationKind.Flying;

        return owner.SwimmingNavigation ? NavigationKind.WaterBound : NavigationKind.Ground;
    }

    /// <summary>
    /// Vanilla <c>getTempMobPos</c>, where stuck detection and corner cutting measure the mob from: a flier's own
    /// position, a swimmer's or amphibious mob's middle, and a ground mob's feet raised half a block to a whole cell,
    /// or the water surface above a floating mob.
    /// </summary>
    private VectorD TempMobPosition(NavigationKind kind)
    {
        var position = mob!.Position;
        if (kind == NavigationKind.Flying)
            return position;
        if (kind != NavigationKind.Ground)
            return new VectorD(position.X, position.Y + mob.Dimension.Height * 0.5, position.Z);

        if (!CanFloat || !mob.InWater)
            return new VectorD(position.X, Math.Floor(position.Y + 0.5), position.Z);

        // GroundPathNavigation.getSurfaceY: the first cell above that isn't water, giving up after 16.
        var x = (int)Math.Floor(position.X);
        var z = (int)Math.Floor(position.Z);
        var surface = (int)Math.Floor(position.Y);
        for (var steps = 0; mob.Terrain.GetBlock(new Vector(x, surface, z)) is { } block
            && FluidState.Of(block).IsWater; steps++)
        {
            if (steps >= 16)
                return new VectorD(position.X, Math.Floor(position.Y), position.Z);
            surface++;
        }

        return new VectorD(position.X, surface, position.Z);
    }

    /// <summary>
    /// Vanilla <c>canUpdatePath</c>, whether the mob may search and follow its path: a ground mob on the ground, in a
    /// liquid or riding; a flier unless it rides, or while a floating flier is in a liquid; a swimmer in a liquid, or a
    /// breaching one anywhere; an amphibious mob always.
    /// </summary>
    private bool CanUpdatePath()
    {
        if (mob is null)
            return false;

        var inLiquid = mob.InWater || mob.InLava;
        return Kind switch
        {
            NavigationKind.Flying => (CanFloat && inLiquid) || mob.Vehicle is null,
            NavigationKind.WaterBound => mob.PathBody.Breaches || inLiquid,
            NavigationKind.Amphibious or NavigationKind.Frog => true,
            _ => mob.MovementFlags.HasFlag(MovementFlags.OnGround) || inLiquid || mob.Vehicle is not null,
        };
    }

    // Vanilla getMaxVerticalDistanceToWaypoint: how far above or below a node the mob may be and still reach it.
    private static double MaxVerticalDistanceToWaypoint(NavigationKind kind) =>
        kind == NavigationKind.WaterBound ? 0.5 : 1;

    // Vanilla Path.getEntityPosAtNode: a node's point for a mob of this width, a block's centre for a narrow mob and
    // its corner for one a block or more wide.
    private VectorD EntityPosition(VectorD node)
    {
        var cell = (Vector)node.Floor();
        var offset = (int)(mob!.Dimension.Width + 1) * 0.5;
        return new VectorD(cell.X + offset, cell.Y, cell.Z + offset);
    }

    // Where navigation sends the move control. A ground mob stands on the floor below the node unless that is air
    // (vanilla's getGroundY); a flier, swimmer or amphibious mob heads for the node's point itself.
    private VectorD MoveTarget(VectorD node, NavigationKind kind)
    {
        var target = EntityPosition(node);
        if (kind != NavigationKind.Ground)
            return target;

        var cell = (Vector)target.Floor();
        if (mob!.Terrain.GetBlock(cell + Vector.Down) is not { IsAir: false })
            return target;

        return new VectorD(target.X, GroundNodeEvaluator.StaticFloorLevel(mob.PathBody, cell), target.Z);
    }

    /// <summary>
    /// How a mob that can't update its path still passes a node. A flier does in the node's own block; any other mob
    /// does off the ground once it has risen above the node within its column.
    /// </summary>
    private bool PassesWithoutUpdate(MobPath current, int node, NavigationKind kind, VectorD measured)
    {
        var target = EntityPosition(current.Nodes[node]);
        if (kind == NavigationKind.Flying)
            return (Vector)mob!.Position.Floor() == (Vector)target.Floor();

        return measured.Y > target.Y
            && !mob!.MovementFlags.HasFlag(MovementFlags.OnGround)
            && Math.Floor(measured.X) == Math.Floor(target.X)
            && Math.Floor(measured.Z) == Math.Floor(target.Z);
    }

    /// <summary>
    /// Vanilla <c>canCutCorner</c> and <c>shouldTargetNextNodeInDirection</c>: within two blocks of a node it may
    /// cut, the mob moves on when it can head straight for that node, or when it has passed it on the way to the next
    /// one.
    /// </summary>
    private bool CanSkipCorner(MobPath currentPath, int node, VectorD position, NavigationKind kind)
    {
        if (mob is null || node + 1 >= currentPath.Nodes.Count)
            return false;

        // Vanilla canCutCorner reads the type the search gave the node.
        var current = currentPath.Nodes[node];
        var type = currentPath.Types is { } types
            ? types[node]
            : PathTypeClassifier.ForNode(mob.PathBody, (Vector)current.Floor());
        if (!CanCutCorner(type, kind))
            return false;

        var toCurrent = current - position;
        var distance = toCurrent.MagnitudeSquared();
        if (distance >= 4)
            return false;
        if (CanMoveDirectly(position, EntityPosition(current), kind))
            return true;

        var toNext = currentPath.Nodes[node + 1] - position;
        if (toNext.MagnitudeSquared() >= distance && distance >= 0.5)
            return false;

        return VectorD.Dot(Direction(toNext), Direction(toCurrent)) < 0;
    }

    // Vanilla's Vec3.normalize: a vector shorter than the cutoff has no direction, so a mob on a node hasn't passed it.
    private static VectorD Direction(VectorD vector)
    {
        var length = vector.Magnitude;
        return length < 1.0E-5F ? VectorD.Zero : vector / length;
    }

    // The frog's navigation also keeps to a node at a water border.
    private static bool CanCutCorner(PathType type, NavigationKind kind)
    {
        if (type is PathType.FIRE_IN_NEIGHBOR or PathType.DAMAGING_IN_NEIGHBOR or PathType.WALKABLE_DOOR)
            return false;

        return kind != NavigationKind.Frog || type != PathType.WATER_BORDER;
    }

    /// <summary>
    /// Vanilla <c>canMoveDirectly</c>: whether nothing stands between the mob and a point. A ground mob never moves
    /// directly; a flier checks blocks and fluids, a swimmer blocks alone, and an amphibious mob blocks alone while it
    /// is in a liquid.
    /// </summary>
    private bool CanMoveDirectly(VectorD from, VectorD to, NavigationKind kind)
    {
        var inLiquid = mob!.InWater || mob.InLava;
        return kind switch
        {
            NavigationKind.Flying => IsClearForMovementBetween(from, to, FlightClipsFluids),
            NavigationKind.WaterBound => IsClearForMovementBetween(from, to, blockedByFluids: false),
            NavigationKind.Amphibious or NavigationKind.Frog => inLiquid
                && IsClearForMovementBetween(from, to, blockedByFluids: false),
            _ => false,
        };
    }

    // Vanilla isClearForMovementBetween: a clip from the mob to the middle height of its box at the point misses
    // every block's collision shape and, when fluids block it, every fluid's shape.
    private bool IsClearForMovementBetween(VectorD from, VectorD to, bool blockedByFluids)
    {
        var end = new VectorD(to.X, to.Y + mob!.Dimension.Height * 0.5, to.Z);
        var direction = end - from;
        if (direction.MagnitudeSquared() < 1e-12)
            return true;

        foreach (var cell in MobTerrain.CellsAlong(from, end))
        {
            if (mob.Terrain.GetBlock(cell) is not { } block)
                continue;

            var boxes = BlockCollisionShapes.Get(mob.Level, cell, block, mob);
            if (BlockShapeRaycast.Clip(boxes, cell, VectorD.Zero, from, direction) is not null)
                return false;
            if (!blockedByFluids || FluidBox(cell, block) is not { } fluid)
                continue;
            if (BlockShapeRaycast.Clip([fluid], cell, VectorD.Zero, from, direction) is not null)
                return false;
        }

        return true;
    }

    // Vanilla FluidState.getShape: the fluid's height in its block, a full block under the same fluid.
    private BoundingBox? FluidBox(Vector cell, IBlock block)
    {
        var fluid = FluidState.Of(block);
        if (fluid.IsEmpty)
            return null;

        var above = mob!.Terrain.GetBlock(cell + Vector.Up) is { } over ? FluidState.Of(over) : FluidState.Empty;
        var sameAbove = fluid.IsWater && above.IsWater || fluid.IsLava && above.IsLava;
        var height = sameAbove ? 1 : fluid.OwnHeight;
        return new BoundingBox(VectorD.Zero, new VectorD(1, height, 1));
    }

    /// <summary>
    /// Vanilla <c>trimPath</c>: a node inside a cauldron moves up onto it, and so does the next node when it is no
    /// higher, taking the moved node's type. It reads terrain, which a plugin's chunk may answer, so it never runs
    /// under <c>completionGate</c>.
    /// </summary>
    private MobPath TrimPath(MobPath found)
    {
        if (mob is null)
            return found;

        var nodes = found.Nodes.ToArray();
        var types = found.Types?.ToArray();
        var trimmed = false;
        for (var index = 0; index < nodes.Length; index++)
        {
            var cell = (Vector)nodes[index].Floor();
            var block = mob.Terrain.GetBlock(cell);
            if (block is null || !TagsRegistry.Block.Cauldrons.Entries.Contains(block.RegistryId))
                continue;

            trimmed = true;
            var node = nodes[index];
            nodes[index] = new VectorD(node.X, node.Y + 1, node.Z);
            if (index + 1 >= nodes.Length || cell.Y < Math.Floor(nodes[index + 1].Y))
                continue;

            var next = nodes[index + 1];
            nodes[index + 1] = new VectorD(next.X, cell.Y + 1, next.Z);
            if (types is not null)
                types[index + 1] = types[index];
        }

        return trimmed ? found with { Nodes = nodes, Types = types } : found;
    }
}
