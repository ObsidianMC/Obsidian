using Obsidian.API;
using Obsidian.API.AI;

namespace Obsidian.Entities.AI;

/// <summary>
/// The path search for any body: a mob, or a plugin's own <see cref="IPathBody"/>. Call on the server tick thread.
/// </summary>
#pragma warning disable CS0618 // Supports the legacy path-search contract.
public sealed class PathSearch : IPathfinder
#pragma warning restore CS0618
{
    private readonly PathFinder finder;

#pragma warning disable CS0618 // Supports the legacy path-search contract.
    private PathSearch(IPathBody body) => finder = new PathFinder(body);
#pragma warning restore CS0618

#pragma warning disable CS0618 // Supports the legacy path-search contract.
    public static IPathfinder For(IPathBody body)
#pragma warning restore CS0618
    {
        ArgumentNullException.ThrowIfNull(body);
        return new PathSearch(body);
    }

    public NavigationPath? FindPath(VectorD target)
    {
        if (!double.IsFinite(target.X) || !double.IsFinite(target.Y) || !double.IsFinite(target.Z))
            throw new ArgumentOutOfRangeException(nameof(target));

        return finder.FindPath(target) is { } found ? new NavigationPath(found.Nodes, found.ReachedTarget) : null;
    }
}
