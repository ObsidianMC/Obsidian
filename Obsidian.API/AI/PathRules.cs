namespace Obsidian.API.AI;

/// <summary>Pathfinding settings. Changes apply on the next search without replacing the current path.</summary>
/// <remarks>
/// These rules affect ground navigation only. Flying and underwater swimming volume searches currently ignore
/// node malus, CanOpenDoors, CanFloat and MaxFall; they use collision and fluid clearance instead.
/// </remarks>
public abstract class PathRules
{
    /// <summary>Gets a ground node's search cost penalty. Negative costs reject that type.</summary>
    public abstract float GetMalus(PathNodeType type);

    /// <summary>Sets a ground node's finite search cost: -1 makes it impassable, zero adds no penalty.</summary>
    public abstract void SetMalus(PathNodeType type, float malus);

    /// <summary>Gets or sets whether ground searches may pass through closed wooden doors that can be opened.</summary>
    public abstract bool CanOpenDoors { get; set; }

    /// <summary>Gets or sets whether ground navigation may start at the water surface.</summary>
    public abstract bool CanFloat { get; set; }

    /// <summary>
    /// Gets the allowed fall distance, initially the mob's vanilla health/target-dependent limit, or sets a
    /// nonnegative override. This setting affects ground navigation only.
    /// </summary>
    public abstract int MaxFall { get; set; }
}
