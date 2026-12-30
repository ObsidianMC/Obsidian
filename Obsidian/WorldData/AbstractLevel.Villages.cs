using System.Threading;

namespace Obsidian.WorldData;

public abstract partial class AbstractLevel
{
    private PoiIndex? pois;

    /// <summary>The level's points of interest, made on first use, once the level has its build range.</summary>
    internal PoiIndex Pois => LazyInitializer.EnsureInitialized(
        ref this.pois,
        () => new PoiIndex(this.MinY, this.Height, this.GetLoadedChunk));
}
