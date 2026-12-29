namespace Obsidian.API.AI;

/// <summary>
/// The value of a memory that is only there or not, like vanilla's <c>Unit</c>.
/// </summary>
public readonly record struct MemoryFlag
{
    /// <summary>
    /// The flag's only value.
    /// </summary>
    public static MemoryFlag Value => default;
}

/// <summary>
/// What a mob looks or walks at, like vanilla's <c>PositionTracker</c>: a block, a point or an entity.
/// </summary>
public abstract record PositionTarget
{
    private protected PositionTarget() { }

    /// <summary>
    /// A block's center.
    /// </summary>
    public sealed record Block(Vector Position) : PositionTarget;

    /// <summary>
    /// A point.
    /// </summary>
    public sealed record Point(VectorD Position) : PositionTarget;

    /// <summary>
    /// An entity, at its feet or, with <paramref name="TrackEyeHeight"/>, its eyes.
    /// </summary>
    public sealed record Entity(IEntity Target, bool TrackEyeHeight) : PositionTarget
    {
        /// <summary>
        /// Whether a mob walking to the entity heads for the block at its eyes rather than the one at its feet, as a
        /// flier does.
        /// </summary>
        public bool TargetEyeHeight { get; init; }
    }
}

/// <summary>
/// Where a brain mob wants to walk, like vanilla's <c>WalkTarget</c>.
/// </summary>
/// <param name="Target">Where to.</param>
/// <param name="Speed">The speed modifier to walk at.</param>
/// <param name="CloseEnoughDistance">How near, in blocks, counts as there.</param>
public sealed record WalkTarget(PositionTarget Target, float Speed, int CloseEnoughDistance);

/// <summary>
/// A path a brain mob follows, like vanilla's path memory.
/// </summary>
/// <param name="Nodes">The path's block positions, in order.</param>
/// <param name="Target">Where the path was asked to go.</param>
/// <param name="CanReach">Whether the path ends at its target.</param>
public sealed record MemoryPath(IReadOnlyList<Vector> Nodes, Vector Target, bool CanReach)
{
    /// <summary>Reads how far along the path the mob's navigation is.</summary>
    internal Func<int>? Cursor { private get; init; }

    /// <summary>
    /// The index in <see cref="Nodes"/> the mob walks to next, past the last once it's done, as vanilla's path has it.
    /// </summary>
    internal int NextNodeIndex => this.Cursor?.Invoke() ?? 0;

    /// <summary>
    /// Whether <paramref name="other"/> has the same nodes, target and reachability, however far along either is.
    /// </summary>
    public bool Equals(MemoryPath? other) =>
        other is not null
        && EqualityComparer<IReadOnlyList<Vector>>.Default.Equals(this.Nodes, other.Nodes)
        && this.Target.Equals(other.Target)
        && this.CanReach == other.CanReach;

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(this.Nodes, this.Target, this.CanReach);
}

/// <summary>
/// The living entities a mob's sensor last saw nearby, nearest first, like vanilla's
/// <c>NearestVisibleLivingEntities</c>. Which of them are visible is decided when first asked and kept until the
/// sensor's next scan.
/// </summary>
public sealed class VisibleLivingEntities
{
    private readonly Func<ILiving, bool> isVisible;

    internal VisibleLivingEntities(IReadOnlyList<ILiving> nearby, Func<ILiving, bool> isVisible)
    {
        this.Nearby = nearby;
        this.isVisible = isVisible;
    }

    /// <summary>
    /// Every living entity the scan found nearby, visible or not, nearest first.
    /// </summary>
    public IReadOnlyList<ILiving> Nearby { get; }

    /// <summary>
    /// Whether <paramref name="entity"/> was nearby and is visible.
    /// </summary>
    public bool Contains(ILiving entity) => this.Nearby.Contains(entity) && this.isVisible(entity);

    /// <summary>
    /// The nearest visible entity <paramref name="filter"/> accepts, or <see langword="null"/>.
    /// </summary>
    public ILiving? FindClosest(Func<ILiving, bool> filter)
    {
        foreach (var entity in this.Nearby)
        {
            if (filter(entity) && this.isVisible(entity))
                return entity;
        }
        return null;
    }
}

/// <summary>
/// Where a mob with a spear is in its attack, like vanilla's <c>SpearAttack.SpearStatus</c>.
/// </summary>
public enum SpearStatus
{
    /// <summary>Closing in.</summary>
    Approach,

    /// <summary>Charging.</summary>
    Charging,

    /// <summary>Backing off.</summary>
    Retreat,
}
