namespace Obsidian.WorldData;

// Queries visit chunks along x, then z, each from its lowest section up, and a section's records by type, in registry
// order. Vanilla's order is the same but for the types within a section, which it keeps in the order of identity hashes.
internal sealed partial class PoiIndex
{
    /// <summary>The record at a position, or null if it has none.</summary>
    public Poi? Find(Vector position)
    {
        if (!this.Holds(position))
            return null;

        lock (this.sync)
            return this.UseSection(position)?.Find(position);
    }

    /// <summary>Whether a position has a record of a type <paramref name="types"/> accepts.</summary>
    public bool Exists(Vector position, Func<PoiType, bool> types) =>
        this.Find(position) is Poi poi && types(poi.Type);

    /// <summary>The records of a chunk.</summary>
    public IEnumerable<Poi> InChunk(
        int chunkX,
        int chunkZ,
        Func<PoiType, bool> types,
        PoiOccupancy occupancy = PoiOccupancy.Any)
    {
        foreach (var poi in this.ReadChunk(chunkX, chunkZ))
        {
            if (types(poi.Type) && poi.Matches(occupancy))
                yield return poi;
        }
    }

    /// <summary>
    /// The records at most <paramref name="radius"/> blocks from <paramref name="center"/> along x and along z, at any
    /// height.
    /// </summary>
    public IEnumerable<Poi> InSquare(
        Vector center,
        int radius,
        Func<PoiType, bool> types,
        PoiOccupancy occupancy = PoiOccupancy.Any)
    {
        var chunkRadius = radius / 16 + 1;
        var chunkX = center.X >> 4;
        var chunkZ = center.Z >> 4;
        for (var z = chunkZ - chunkRadius; z <= chunkZ + chunkRadius; z++)
        {
            for (var x = chunkX - chunkRadius; x <= chunkX + chunkRadius; x++)
            {
                foreach (var poi in this.InChunk(x, z, types, occupancy))
                {
                    var offset = poi.Position - center;
                    if (Math.Abs(offset.X) <= radius && Math.Abs(offset.Z) <= radius)
                        yield return poi;
                }
            }
        }
    }

    /// <summary>The records at most <paramref name="radius"/> blocks from <paramref name="center"/>.</summary>
    public IEnumerable<Poi> InRange(
        Vector center,
        int radius,
        Func<PoiType, bool> types,
        PoiOccupancy occupancy = PoiOccupancy.Any) =>
        this.InSquare(center, radius, types, occupancy)
            .Where(poi => DistanceSquared(poi.Position, center) <= (long)radius * radius);

    /// <summary>How many records <see cref="InRange"/> finds.</summary>
    public int Count(
        Vector center,
        int radius,
        Func<PoiType, bool> types,
        PoiOccupancy occupancy = PoiOccupancy.Any) =>
        this.InRange(center, radius, types, occupancy).Count();

    /// <summary>
    /// The records <see cref="InRange"/> finds at positions <paramref name="accepts"/> takes, the closest first.
    /// Equally close ones stay in the order they were found.
    /// </summary>
    /// <remarks>
    /// <paramref name="accepts"/> is asked about each position in the order they're found, before they're sorted.
    /// </remarks>
    public IEnumerable<Poi> ClosestFirst(
        Vector center,
        int radius,
        Func<PoiType, bool> types,
        Func<Vector, bool> accepts,
        PoiOccupancy occupancy = PoiOccupancy.Any) =>
        this.InRange(center, radius, types, occupancy)
            .Where(poi => accepts(poi.Position))
            .OrderBy(poi => DistanceSquared(poi.Position, center));

    /// <summary>The first record of <see cref="ClosestFirst"/>, or null if it finds none.</summary>
    public Poi? Closest(
        Vector center,
        int radius,
        Func<PoiType, bool> types,
        Func<Vector, bool> accepts,
        PoiOccupancy occupancy = PoiOccupancy.Any)
    {
        foreach (var poi in this.ClosestFirst(center, radius, types, accepts, occupancy))
        {
            return poi;
        }

        return null;
    }

    /// <summary>
    /// Takes a ticket of the first record found with one free that <paramref name="accepts"/> takes, which isn't
    /// always the closest.
    /// </summary>
    /// <returns>The record as it was before, or null if none was taken.</returns>
    public Poi? Take(
        Vector center,
        int radius,
        Func<PoiType, bool> types,
        Func<PoiType, Vector, bool> accepts)
    {
        foreach (var poi in this.InRange(center, radius, types, PoiOccupancy.HasSpace))
        {
            if (accepts(poi.Type, poi.Position) && this.TryTake(poi.Position, poi.Type))
                return poi;
        }

        return null;
    }

    private Poi[] ReadChunk(int chunkX, int chunkZ)
    {
        lock (this.sync)
            return [.. this.UseColumn(chunkX, chunkZ).Sections.SelectMany(section => section?.Records ?? [])];
    }

    private static long DistanceSquared(Vector left, Vector right)
    {
        long x = left.X - right.X;
        long y = left.Y - right.Y;
        long z = left.Z - right.Z;
        return x * x + y * y + z * z;
    }
}
