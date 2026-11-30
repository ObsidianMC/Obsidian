using System.Threading;

namespace Obsidian.API.AI;

/// <summary>A mob's built-in path search and path following. Use on its level's tick.</summary>
public interface IMobNavigation
{
    /// <summary>Gets a read-only snapshot of the current path, or null when none is retained.</summary>
    NavigationPath? Path { get; }

    /// <summary>Gets the current movement state.</summary>
    NavigationStatus Status { get; }

    /// <summary>
    /// Searches for and follows a path to a position. Speed scales the mob's movement speed; reach is the allowed
    /// Manhattan distance in nodes from the destination. Returns whether a path is being followed, including
    /// partial paths.
    /// </summary>
    bool MoveTo(VectorD target, float speed = 1, int reach = 1);

    /// <summary>
    /// Searches toward the entity's current position, with the same speed and reach as the position overload.
    /// The destination does not track subsequent movement; request another move to update it.
    /// </summary>
    bool MoveTo(IEntity target, float speed = 1, int reach = 1);

    /// <summary>Starts a move and completes with its final state, including cancellation.</summary>
    /// <remarks>
    /// For scripts, not goals: awaiting this from a goal would stall the level's tick. Await the returned ValueTask
    /// exactly once. Another move, Stop, removal, a level change, token cancellation or the awaiting plugin's unload
    /// completes it with Cancelled. A token cancelled before the move starts returns Cancelled and leaves the current
    /// move running. Continuations run asynchronously without a synchronization context.
    /// Ownership is recorded from the plugin call that starts the move, including when AsTask bridges the await.
    /// A move started outside a known plugin call is conservatively cancelled whenever any plugin unloads.
    /// The usual await-then-move sequence reuses a completion source; overlapping unconsumed moves need another source.
    /// </remarks>
    ValueTask<NavigationStatus> MoveToAsync(
        VectorD target,
        float speed = 1,
        int reach = 1,
        CancellationToken cancellationToken = default);

    /// <summary>Stops following the current path and cancels a pending asynchronous move.</summary>
    /// <remarks>As in vanilla, a deferred block-change recomputation may still run on a later tick.</remarks>
    void Stop();

    /// <summary>Searches synchronously without changing movement. Reach is a Manhattan distance in nodes.</summary>
    NavigationPath? FindPath(VectorD target, int reach = 1);

    /// <summary>Gets the path rules used by subsequent searches.</summary>
    PathRules Rules { get; }
}

/// <summary>The state of a navigation request.</summary>
public enum NavigationStatus
{
    /// <summary>No move has been requested, or following was explicitly stopped.</summary>
    Idle,

    /// <summary>A path still has nodes to follow, including a path that only approaches the destination.</summary>
    Moving,

    /// <summary>All nodes of a path whose search reached the requested reach have been consumed.</summary>
    Reached,

    /// <summary>All nodes of a path whose search did not reach the requested reach have been consumed.</summary>
    Partial,

    /// <summary>Following stopped because vanilla's displacement or node-timeout check detected no progress.</summary>
    Stuck,

    /// <summary>The search returned no path, or this mob has no pathfinding body.</summary>
    NoPath,

    /// <summary>An asynchronous request was replaced, stopped or cancelled by its token or lifecycle.</summary>
    Cancelled
}
