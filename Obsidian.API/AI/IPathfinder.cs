namespace Obsidian.API.AI;

/// <summary>
/// Computes the path a mob would walk, using the same search as its navigator.
/// Implemented by the server's navigator; cast <see cref="IEntity.Navigator"/> to use it.
/// Call on the server tick thread, like the rest of a mob's AI.
/// </summary>
[Obsolete("Use IMob.Navigation.FindPath.")]
public interface IPathfinder
{
    /// <summary>Finds a path to <paramref name="target"/>. Returns null when no path exists within range.</summary>
    NavigationPath? FindPath(VectorD target);
}

/// <summary>A path snapshot: nodes in walking order, and whether the search reached the requested node reach.</summary>
public sealed record NavigationPath(IReadOnlyList<VectorD> Nodes, bool ReachedTarget)
{
    /// <summary>Gets the index of the next node to follow, or the node count for a consumed path.</summary>
    public int NextNodeIndex { get; init; }

    /// <summary>Gets whether the search only approached the requested destination.</summary>
    public bool Partial => !ReachedTarget;
}
