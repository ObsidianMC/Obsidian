namespace Obsidian.Entities.AI;

/// <summary>
/// Vanilla's search for a free spot when an entity's box grows (<c>Entity.fudgePositionAfterSizeChange</c> and
/// <c>CollisionGetters.findFreePosition</c>): the box's center may move a little, within the growth, to the point
/// nearest where it was that no block's collision covers.
/// </summary>
internal static class FreePositions
{
    /// <summary>
    /// Where <paramref name="mob"/>'s feet go once its box has grown from <paramref name="previous"/> to its size now:
    /// first with its center free to move by the growth on each axis, or else, when it grew both wider and taller,
    /// sideways only, checking the old height. Null when neither fits, or when the grown box is over 4 blocks on a side,
    /// which vanilla's refreshDimensions never fits; it then stays put.
    /// </summary>
    public static VectorD? FitAfterGrowing(Mob mob, EntityDimension previous)
    {
        var grown = mob.Dimension;
        if (grown.Width > 4.0F || grown.Height > 4.0F)
            return null;

        var oldCenter = mob.Position + new VectorD(0, previous.Height / 2.0, 0);
        var widthDelta = Math.Max(0.0F, grown.Width - previous.Width) + 1.0E-6;
        var heightDelta = Math.Max(0.0F, grown.Height - previous.Height) + 1.0E-6;

        var allowed = Around(oldCenter, widthDelta, heightDelta);
        if (Closest(mob, allowed, oldCenter, grown.Width, grown.Height) is VectorD free)
            return free - new VectorD(0, grown.Height / 2.0, 0);

        if (grown.Width <= previous.Width || grown.Height <= previous.Height)
            return null;

        var sideways = Around(oldCenter, widthDelta, 1.0E-6);
        if (Closest(mob, sideways, oldCenter, grown.Width, previous.Height) is VectorD side)
            return side - new VectorD(0, previous.Height / 2.0 - 1.0E-6, 0);

        return null;
    }

    private static BoundingBox Around(VectorD center, double width, double height)
    {
        var half = new VectorD(width / 2.0, height / 2.0, width / 2.0);
        return new BoundingBox(center - half, center + half);
    }

    // The point of the allowed centers nearest the preferred one at which a box of the size meets no collision: each
    // block box grown by half the size covers the centers it rules out, and the allowed box is cut along every face of
    // those into cells, each free or covered.
    private static VectorD? Closest(Mob mob, BoundingBox allowed, VectorD preferred, double width, double height)
    {
        var half = new VectorD(width / 2.0, height / 2.0, width / 2.0);
        var search = new BoundingBox(allowed.Min - half * 2, allowed.Max + half * 2);
        var shapes = new List<BoundingBox>();
        mob.Terrain.CollectCollisions(search, shapes, mob);

        var covering = new List<BoundingBox>();
        foreach (var shape in shapes)
        {
            var grown = new BoundingBox(shape.Min - half, shape.Max + half);
            if (Overlaps(grown, allowed))
                covering.Add(grown);
        }

        var xs = Cuts(allowed.Min.X, allowed.Max.X, covering, box => box.Min.X, box => box.Max.X);
        var ys = Cuts(allowed.Min.Y, allowed.Max.Y, covering, box => box.Min.Y, box => box.Max.Y);
        var zs = Cuts(allowed.Min.Z, allowed.Max.Z, covering, box => box.Min.Z, box => box.Max.Z);

        VectorD? best = null;
        var bestDistance = double.MaxValue;
        for (var i = 0; i + 1 < xs.Count; i++)
        {
            for (var j = 0; j + 1 < ys.Count; j++)
            {
                for (var k = 0; k + 1 < zs.Count; k++)
                {
                    var cell = new BoundingBox(
                        new VectorD(xs[i], ys[j], zs[k]),
                        new VectorD(xs[i + 1], ys[j + 1], zs[k + 1]));
                    if (Covered(cell, covering))
                        continue;

                    var point = new VectorD(
                        Math.Clamp(preferred.X, cell.Min.X, cell.Max.X),
                        Math.Clamp(preferred.Y, cell.Min.Y, cell.Max.Y),
                        Math.Clamp(preferred.Z, cell.Min.Z, cell.Max.Z));
                    var distance = VectorD.Dot(point - preferred, point - preferred);
                    if (distance < bestDistance)
                    {
                        bestDistance = distance;
                        best = point;
                    }
                }
            }
        }

        return best;
    }

    private static List<double> Cuts(
        double min,
        double max,
        List<BoundingBox> covering,
        Func<BoundingBox, double> low,
        Func<BoundingBox, double> high)
    {
        var cuts = new SortedSet<double> { min, max };
        foreach (var box in covering)
        {
            if (low(box) > min && low(box) < max)
                cuts.Add(low(box));
            if (high(box) > min && high(box) < max)
                cuts.Add(high(box));
        }

        return [.. cuts];
    }

    // A cell lies wholly inside or outside each covering box, so its middle tells which.
    private static bool Covered(BoundingBox cell, List<BoundingBox> covering)
    {
        var middle = (cell.Min + cell.Max) / 2;
        foreach (var box in covering)
        {
            if (middle.X > box.Min.X && middle.X < box.Max.X
                && middle.Y > box.Min.Y && middle.Y < box.Max.Y
                && middle.Z > box.Min.Z && middle.Z < box.Max.Z)
            {
                return true;
            }
        }

        return false;
    }

    private static bool Overlaps(BoundingBox a, BoundingBox b) =>
        a.Min.X < b.Max.X && a.Max.X > b.Min.X
        && a.Min.Y < b.Max.Y && a.Max.Y > b.Min.Y
        && a.Min.Z < b.Max.Z && a.Max.Z > b.Min.Z;
}
