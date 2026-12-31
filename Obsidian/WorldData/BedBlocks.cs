using Obsidian.API.Blocks;
using Obsidian.Entities.AI;
using Obsidian.WorldData.Features;

namespace Obsidian.WorldData;

/// <summary>
/// What vanilla's <c>AbstractBedBlock</c> knows about its beds, the coloured ones and straw beds: which blocks they
/// are, where a sleeper lies, and where one stands up.
/// </summary>
internal static class BedBlocks
{
    // The tops of the shapes a sleeper lies on: a bed's mattress (vanilla's column from 3 to 9 pixels), and a straw
    // bed's base (0 to 4 pixels), whose head's pillow a sleeper lies beside.
    private const double BedTop = 9 / 16.0;

    private const double StrawBedTop = 4 / 16.0;

    // Vanilla's setPosToBed: a sleeper lies an eighth of a block above the top.
    private const double AboveTop = 0.125;

    private static readonly EntityDimension playerSize = new() { Width = 0.6f, Height = 1.8f };

    /// <summary>Whether <paramref name="block"/> is one of vanilla's beds: a coloured bed or a straw bed.</summary>
    public static bool IsBed(IBlock? block) =>
        block is not null
        && (TagsRegistry.Block.Beds.Entries.Contains(block.RegistryId) || block.Is(BlockIds.StrawBed));

    /// <summary>Which way the bed points, from its foot to its head.</summary>
    public static BlockFace Facing(IBlock bed) => FeatureHelpers.ParseFace(bed.GetProperty("facing"));

    /// <summary>
    /// Vanilla's <c>getSleepHeight</c> plus <c>setPosToBed</c>'s lift: how far above the head's block a sleeper's
    /// position is, or null where nobody can lie (a straw bed's head without its foot).
    /// </summary>
    public static double? SleepHeight(Func<Vector, IBlock?> read, Vector head, IBlock state)
    {
        if (!state.Is(BlockIds.StrawBed))
            return BedTop + AboveTop;

        // A straw bed's sleeper lies on its foot, the half without the pillow.
        if (state.GetProperty("part") == "head")
        {
            var foot = read(head.Offset(Facing(state).Opposite()));
            if (foot is null || !foot.Is(BlockIds.StrawBed) || foot.GetProperty("part") != "foot")
                return null;
        }

        return StrawBedTop + AboveTop;
    }

    /// <summary>
    /// Vanilla's <c>AbstractBedBlock.findStandUpPosition</c>: the first spot around the bed whose head is at
    /// <paramref name="head"/> where the sleeper fits on a floor, first avoiding dangerous blocks, then not; around a
    /// bunk bed, also the bed below and above it. Which side is tried first depends on <paramref name="yaw"/>.
    /// </summary>
    /// <param name="mobSize">How large a mob is that sleeps there, or null for a player.</param>
    /// <returns>Where the sleeper's feet go, or null when no spot fits.</returns>
    public static VectorD? StandUpPosition(
        ILevel level,
        Vector head,
        BlockFace forward,
        float yaw,
        EntityDimension? mobSize = null)
    {
        var terrain = new MobTerrain(level);
        var right = forward.ClockWise();
        var side = FacesAngle(right, yaw) ? right.Opposite() : right;

        if (IsBed(terrain.GetBlock(head + Vector.Down)))
            return BunkStandUpPosition(level, terrain, head, forward, side, mobSize);

        var offsets = SurroundOffsets(forward, side).Concat(AboveOffsets(forward)).ToArray();
        return FirstSpot(level, terrain, head, offsets, avoidDanger: true, mobSize)
            ?? FirstSpot(level, terrain, head, offsets, avoidDanger: false, mobSize);
    }

    /// <summary>
    /// The yaw someone standing at <paramref name="spot"/> faces to look at the bed's block at <paramref name="bed"/>,
    /// like vanilla's <c>LivingEntity.stopSleeping</c>.
    /// </summary>
    public static float YawTowards(Vector bed, VectorD spot)
    {
        var look = new VectorD(bed.X + 0.5 - spot.X, bed.Y - spot.Y, bed.Z + 0.5 - spot.Z);
        var length = Math.Sqrt(look.X * look.X + look.Y * look.Y + look.Z * look.Z);
        if (length < 1e-4)
            return 0;

        // Vanilla's table arctangent and its float constant, which leave a yaw slightly off the axis.
        const float degreesPerRadian = 180 / MathF.PI;
        var angle = Entities.AI.JavaMath.Atan2(look.Z / length, look.X / length);
        var degrees = angle * degreesPerRadian - 90;
        return (float)WrapDegrees(degrees);
    }

    private static double WrapDegrees(double degrees)
    {
        var wrapped = degrees % 360;
        if (wrapped >= 180)
            wrapped -= 360;

        if (wrapped < -180)
            wrapped += 360;

        return wrapped;
    }

    // Vanilla's Direction.isFacingAngle: whether the direction points within 90 degrees of the yaw.
    private static bool FacesAngle(BlockFace direction, float yaw)
    {
        var radians = yaw * (MathF.PI / 180f);
        var dx = -MathF.Sin(radians);
        var dz = MathF.Cos(radians);
        var normal = direction.ToVector();
        return normal.X * dx + normal.Z * dz > 0f;
    }

    private static VectorD? BunkStandUpPosition(
        ILevel level,
        MobTerrain terrain,
        Vector head,
        BlockFace forward,
        BlockFace side,
        EntityDimension? mobSize)
    {
        var around = SurroundOffsets(forward, side);
        var above = AboveOffsets(forward);
        var below = head + Vector.Down;

        return FirstSpot(level, terrain, head, around, avoidDanger: true, mobSize)
            ?? FirstSpot(level, terrain, below, around, avoidDanger: true, mobSize)
            ?? FirstSpot(level, terrain, head, above, avoidDanger: true, mobSize)
            ?? FirstSpot(level, terrain, head, around, avoidDanger: false, mobSize)
            ?? FirstSpot(level, terrain, below, around, avoidDanger: false, mobSize)
            ?? FirstSpot(level, terrain, head, above, avoidDanger: false, mobSize);
    }

    // Vanilla's bedSurroundStandUpOffsets: around the bed from the chosen side's head end, along it and back.
    private static (int X, int Z)[] SurroundOffsets(BlockFace forward, BlockFace side)
    {
        var f = forward.ToVector();
        var s = side.ToVector();
        return
        [
            (s.X, s.Z),
            (s.X - f.X, s.Z - f.Z),
            (s.X - f.X * 2, s.Z - f.Z * 2),
            (-f.X * 2, -f.Z * 2),
            (-s.X - f.X * 2, -s.Z - f.Z * 2),
            (-s.X - f.X, -s.Z - f.Z),
            (-s.X, -s.Z),
            (-s.X + f.X, -s.Z + f.Z),
            (f.X, f.Z),
            (s.X + f.X, s.Z + f.Z)
        ];
    }

    // Vanilla's bedAboveStandUpOffsets: on the head, then on the foot.
    private static (int X, int Z)[] AboveOffsets(BlockFace forward)
    {
        var f = forward.ToVector();
        return [(0, 0), (-f.X, -f.Z)];
    }

    private static VectorD? FirstSpot(
        ILevel level,
        MobTerrain terrain,
        Vector origin,
        (int X, int Z)[] offsets,
        bool avoidDanger,
        EntityDimension? mobSize)
    {
        foreach (var (x, z) in offsets)
        {
            var spot = SafeDismountSpot(level, terrain, origin + new Vector(x, 0, z), avoidDanger, mobSize);
            if (spot is VectorD found)
                return found;
        }

        return null;
    }

    // Vanilla's DismountHelper.findSafeDismountLocation: on the floor of the cell (its own shape's top, or a full
    // block below it), where the sleeper's box hits nothing and, for a player, the cells aren't ones nobody spawns
    // inside.
    private static VectorD? SafeDismountSpot(
        ILevel level,
        MobTerrain terrain,
        Vector cell,
        bool avoidDanger,
        EntityDimension? mobSize)
    {
        var block = terrain.GetBlock(cell);
        if (block is null || avoidDanger && IsDangerous(block))
            return null;

        var floor = DismountSpots.FloorHeight(
            terrain,
            cell,
            block,
            (position, state) => ShapeTop(level, position, state));
        if (!DismountSpots.IsFloor(floor))
            return null;

        if (avoidDanger && floor <= 0 && terrain.GetBlock(cell + Vector.Down) is IBlock below && IsDangerous(below))
            return null;

        var spot = DismountSpots.OnFloor(cell, floor);
        if (!terrain.IsFree((mobSize ?? playerSize).CreateBBFromPosition(spot)))
            return null;

        if (mobSize is not null)
            return spot;

        var invalid = TagsRegistry.Block.InvalidSpawnInside.Entries;
        var above = terrain.GetBlock(cell + Vector.Up);
        if (invalid.Contains(block.RegistryId) || above is not null && invalid.Contains(above.RegistryId))
            return null;

        return spot;
    }

    // Vanilla's nonClimbableShape's top: none for climbable blocks and open trapdoors, which nobody stands on.
    private static double? ShapeTop(ILevel level, Vector position, IBlock block)
    {
        if (TagsRegistry.Block.Climbable.Entries.Contains(block.RegistryId))
            return null;

        if (block.BlockClass() == "TrapDoorBlock" && block.GetProperty("open") == "true")
            return null;

        return DismountSpots.ShapeTop(level, position, block);
    }

    // Vanilla's EntityType.isBlockDangerous for a player or a villager: burning blocks, and those that hurt or
    // trap on contact.
    private static bool IsDangerous(IBlock block)
    {
        if (TagsRegistry.Block.Fire.Entries.Contains(block.RegistryId))
            return true;

        var lit = TagsRegistry.Block.Campfires.Entries.Contains(block.RegistryId) && block.GetProperty("lit") == "true";
        return lit || block.RegistryId is BlockIds.Lava or BlockIds.MagmaBlock or BlockIds.LavaCauldron
            or BlockIds.WitherRose or BlockIds.SweetBerryBush or BlockIds.Cactus or BlockIds.PowderSnow;
    }
}
