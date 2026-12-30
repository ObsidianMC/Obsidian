namespace Obsidian.WorldData;

/// <summary>
/// How many sections away the nearest village center is, for every section near one that is or was one.
/// </summary>
/// <remarks>
/// Neighbours share a face, an edge or a corner, so the distance between two sections is the largest of their
/// distances along the three axes. Changes wait until <see cref="Settle"/>. <see cref="PoiIndex"/> guards it with its
/// lock. Sections are named by their coordinates, not by a block in them.
/// </remarks>
internal sealed class PoiVillageDistances
{
    /// <summary>The distance of a section that was never within reach of a center.</summary>
    public const int Untouched = 7;

    /// <summary>
    /// The distance of a section that was within reach of a center and no longer is. Vanilla's graph leaves this on
    /// the sections it worked through, and callers read it, so it has to stay apart from <see cref="Untouched"/>.
    /// </summary>
    public const int OutOfReach = 6;

    // Vanilla's graph writes nothing for a section exactly 6 away, so 5 is the furthest a center reaches.
    private const int Reach = OutOfReach - 1;

    private readonly Dictionary<Vector, int> distances = [];
    private readonly HashSet<Vector> centers = [];
    private readonly Dictionary<Vector, bool> changes = [];

    /// <summary>Notes whether a section is a village center, for the next <see cref="Settle"/>.</summary>
    public void SetCenter(Vector section, bool isCenter)
    {
        if (this.centers.Contains(section) == isCenter)
            this.changes.Remove(section);
        else
            this.changes[section] = isCenter;
    }

    /// <summary>The settled distance of a section.</summary>
    public int Of(Vector section)
    {
        this.Settle();
        return this.distances.GetValueOrDefault(section, Untouched);
    }

    /// <summary>Works the noted changes into the distances.</summary>
    public void Settle()
    {
        if (this.changes.Count == 0)
            return;

        var added = this.changes.Where(change => change.Value).Select(change => change.Key).ToArray();
        var removed = this.changes.Where(change => !change.Value).Select(change => change.Key).ToArray();
        this.changes.Clear();
        this.centers.UnionWith(added);
        this.centers.ExceptWith(removed);

        foreach (var center in removed)
        {
            this.Retract(center);
        }

        // The centers whose reach overlaps a removed one's take over the sections it held.
        var overlapping = this.centers.Where(center => removed.Any(old => Between(center, old) <= 2 * Reach));
        foreach (var center in added.Union(overlapping))
        {
            this.Spread(center);
        }
    }

    // Puts the sections a removed center may have been the nearest to out of reach.
    private void Retract(Vector center)
    {
        foreach (var section in WithinReach(center))
        {
            if (this.distances[section] == Between(section, center))
                this.distances[section] = OutOfReach;
        }
    }

    private void Spread(Vector center)
    {
        foreach (var section in WithinReach(center))
        {
            var distance = Between(section, center);
            if (distance < this.distances.GetValueOrDefault(section, Untouched))
                this.distances[section] = distance;
        }
    }

    private static IEnumerable<Vector> WithinReach(Vector center)
    {
        for (var x = -Reach; x <= Reach; x++)
        {
            for (var y = -Reach; y <= Reach; y++)
            {
                for (var z = -Reach; z <= Reach; z++)
                {
                    yield return center + new Vector(x, y, z);
                }
            }
        }
    }

    private static int Between(Vector left, Vector right)
    {
        var across = Math.Max(Math.Abs(left.X - right.X), Math.Abs(left.Z - right.Z));
        return Math.Max(across, Math.Abs(left.Y - right.Y));
    }
}
