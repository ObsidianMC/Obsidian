namespace Obsidian.API.AI;

/// <summary>Pathfinding settings. Changes apply on the next search without replacing the current path.</summary>
/// <remarks>
/// Each navigation reads the settings vanilla's matching evaluator reads. Node malus applies to every navigation.
/// Ground, flying and amphibious searches read CanOpenDoors; ground and flying navigation read CanFloat; ground and
/// amphibious searches read MaxFall. Swimming navigation reads only node malus.
/// </remarks>
public abstract class PathRules
{
    /// <summary>Gets a node type's search cost penalty. Negative costs reject that type.</summary>
    public abstract float GetMalus(PathNodeType type);

    /// <summary>
    /// Sets a node type's finite search cost: -1 makes it impassable, zero adds no penalty. Amphibious searches
    /// replace the walkable and water-border costs while they run, and reset the water cost to zero.
    /// </summary>
    public abstract void SetMalus(PathNodeType type, float malus);

    /// <summary>
    /// Gets or sets whether ground, flying and amphibious searches may pass through closed wooden doors that can be
    /// opened. Swimming navigation ignores it.
    /// </summary>
    public abstract bool CanOpenDoors { get; set; }

    /// <summary>
    /// Gets or sets whether ground navigation may start at the water surface, and flying navigation may start and
    /// update its path from water. Swimming and amphibious navigation ignore it and report false.
    /// </summary>
    public abstract bool CanFloat { get; set; }

    /// <summary>
    /// Gets the allowed fall distance, initially the mob's vanilla health/target-dependent limit, or sets a
    /// nonnegative override. Ground and amphibious searches read it; flying and swimming navigation ignore it.
    /// </summary>
    public abstract int MaxFall { get; set; }
}
