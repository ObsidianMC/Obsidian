using Obsidian.API.Blocks;
using Obsidian.Entities;
using Obsidian.Entities.AI;

namespace Obsidian.WorldData;

/// <summary>
/// Where a mob ends up when it gets off what it rides, and the floor test this shares with getting out of bed
/// (<see cref="BedBlocks"/>). The spots and their order match vanilla's, since they decide where the mob goes on from.
/// </summary>
internal static class DismountSpots
{
    /// <summary>
    /// Where <paramref name="rider"/> goes as it gets off <paramref name="vehicle"/>: onto the floor beside an animal,
    /// or on top of anything else and of an animal with no free floor around it.
    /// </summary>
    public static VectorD Find(ILevel level, Entity rider, Entity vehicle)
    {
        if (vehicle is Animal && BesideAnimal(level, rider, vehicle) is VectorD spot)
            return spot;

        return vehicle.Position + new VectorD(0, vehicle.Dimension.Height, 0);
    }

    // Vanilla's Animal.getDismountLocationForPassenger: the first cell around the animal, on its own level, with a
    // floor the rider's box is free above.
    private static VectorD? BesideAnimal(ILevel level, Entity rider, Entity animal)
    {
        var terrain = new MobTerrain(level);
        var origin = (Vector)animal.Position.Floor();
        foreach (var (x, z) in Around(PlacementDirections.Horizontal(animal.Yaw)))
        {
            var cell = origin + new Vector(x, 0, z);
            if (terrain.GetBlock(cell) is not IBlock block)
                continue;

            var floor = FloorHeight(terrain, cell, block, (position, state) => ShapeTop(level, position, state));
            if (!IsFloor(floor))
                continue;

            var spot = OnFloor(cell, floor);
            if (terrain.IsFreeFor(rider.Dimension.CreateBBFromPosition(spot), rider))
                return spot;
        }

        return null;
    }

    // Vanilla's DismountHelper.offsetsForDirection: right, left, the two behind, the two ahead, back and front.
    private static (int X, int Z)[] Around(BlockFace facing)
    {
        var forward = facing.ToVector();
        var right = new Vector(-forward.Z, 0, forward.X);
        return
        [
            (right.X, right.Z),
            (-right.X, -right.Z),
            (right.X - forward.X, right.Z - forward.Z),
            (-right.X - forward.X, -right.Z - forward.Z),
            (right.X + forward.X, right.Z + forward.Z),
            (forward.X - right.X, forward.Z - right.Z),
            (-forward.X, -forward.Z),
            (forward.X, forward.Z)
        ];
    }

    /// <summary>
    /// Vanilla's <c>getBlockFloorHeight</c>: the top of the cell's own shape, else the top of a shape below that
    /// reaches into it, else no floor. <paramref name="shapeTop"/> says which shapes count.
    /// </summary>
    public static double FloorHeight(
        MobTerrain terrain,
        Vector cell,
        IBlock block,
        Func<Vector, IBlock, double?> shapeTop)
    {
        if (shapeTop(cell, block) is double top)
            return top;

        var belowCell = cell + Vector.Down;
        if (terrain.GetBlock(belowCell) is not IBlock below)
            return double.NegativeInfinity;

        return shapeTop(belowCell, below) is double height && height >= 1 ? height - 1 : double.NegativeInfinity;
    }

    /// <summary>The top of the block's collision shape, or null when it has none.</summary>
    public static double? ShapeTop(ILevel level, Vector position, IBlock block)
    {
        var shapes = BlockCollisionShapes.Get(level, position, block);
        return shapes.Count == 0 ? null : shapes.Max(shape => shape.Max.Y);
    }

    /// <summary>Whether a floor <paramref name="height"/> is one to stand on within its cell.</summary>
    public static bool IsFloor(double height) => !double.IsInfinity(height) && height < 1;

    /// <summary>The middle of the cell, on its floor.</summary>
    public static VectorD OnFloor(Vector cell, double floor) => new(cell.X + 0.5, cell.Y + floor, cell.Z + 0.5);
}
