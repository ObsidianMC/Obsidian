using System.Threading;

namespace Obsidian.WorldData;

public abstract partial class AbstractLevel
{
    private PoiIndex? pois;

    /// <summary>The level's points of interest, made on first use, once the level has its build range.</summary>
    internal PoiIndex Pois => LazyInitializer.EnsureInitialized(
        ref this.pois,
        () => new PoiIndex(this.MinY, this.Height, this.GetLoadedChunk));

    private readonly ConcurrentDictionary<Vector, Guid> villagePois = [];
    internal bool TryClaimVillagePoi(Vector position, Guid owner) => villagePois.TryAdd(position, owner) ||
        villagePois.TryGetValue(position, out var existing) && existing == owner;
    internal void ReleaseVillagePoi(Vector position, Guid owner) => villagePois.TryRemove(new KeyValuePair<Vector, Guid>(position, owner));
}
