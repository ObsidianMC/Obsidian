using Obsidian.API.AI;
namespace Obsidian.Entities.AI;

/// <summary>
/// Port of vanilla's <c>WalkNodeEvaluator</c> path classification. The own-state type of each block comes from
/// generated data (<see cref="PathTypeStates"/>, dumped from <c>getPathTypeFromState</c>); this class applies the
/// rules that depend on the surroundings: the above-block rule, the neighbour scan, and the mob bounding-box selection.
/// </summary>
internal static class PathTypeClassifier
{
    private const int AirStateId = 0;

    /// <summary>
    /// The own-state type of a block state, before any surroundings are considered. A plugin block's states lie past
    /// vanilla's table and take the type of the vanilla template their shapes come from
    /// (<see cref="BlocksRegistry.TemplateStateOf"/>): stone's, glass's or cobweb's.
    /// </summary>
    public static PathType Base(int stateId)
    {
        if (stateId >= 0 && stateId < PathTypeStates.Count)
            return PathTypeStates.Get(stateId);

        return BlocksRegistry.TryGetPluginBlock(stateId, out var type)
            ? PathTypeStates.Get(BlocksRegistry.TemplateStateOf(type))
            : PathType.BLOCKED;
    }

    /// <summary>
    /// Vanilla <c>getPathTypeStatic</c>: an air cell above a special block takes that block's danger type; otherwise an
    /// air cell above a walkable block is walkable unless a neighbour makes it dangerous. With
    /// <paramref name="minimumY"/>, the level's lowest cell has no cell below it, so its own type is kept.
    /// </summary>
    public static PathType Static(IPathTerrain terrain, int x, int y, int z, int? minimumY = null)
    {
        if (searchCache is not { } cache || !ReferenceEquals(searchTerrain, terrain))
            return ComputeStatic(terrain, x, y, z, minimumY);

        var cell = new Vector(x, y, z);
        if (!cache.TryGetValue(cell, out var type))
        {
            type = ComputeStatic(terrain, x, y, z, minimumY);
            // A plugin's block read can search again and classify this cell first; the terrain is the same, so is its type.
            cache.TryAdd(cell, type);
        }

        return type;
    }

    // The path types of the cells the search under way on this thread read, and its terrain. A search classifies the
    // cells around each node it reaches (a box of them per node, and an open cell reads up to 26 blocks), and
    // neighbouring nodes share nearly all of them, so each cell is classified once a search, as vanilla's path type
    // cache does. Null outside a search (see CacheDuringSearch).
    [ThreadStatic] private static Dictionary<Vector, PathType>? searchCache;
    [ThreadStatic] private static IPathTerrain? searchTerrain;

    /// <summary>
    /// Keeps the path types <see cref="Static"/> works out on this thread for <paramref name="terrain"/> until the
    /// returned scope is disposed: for one path search, which runs to its end without yielding, so the terrain doesn't
    /// change under it. A search started inside another (a mob's own path costs searching) shares the outer cache when
    /// it reads the same terrain and bypasses it otherwise.
    /// </summary>
    public static SearchCache CacheDuringSearch(IPathTerrain terrain)
    {
        if (searchCache is not null)
            return default;

        searchCache = cachedTypes ??= [];
        searchTerrain = terrain;
        return new SearchCache(owner: true);
    }

    private const int MaxRetainedCells = 1024;

    // The cache's storage, kept for the thread's next search.
    [ThreadStatic] private static Dictionary<Vector, PathType>? cachedTypes;

    /// <summary>Ends the cache <see cref="CacheDuringSearch"/> started, when it started one.</summary>
    public readonly struct SearchCache(bool owner) : IDisposable
    {
        public void Dispose()
        {
            if (!owner)
                return;

            // Clearing a dictionary clears all of its capacity, so one that a long search grew isn't kept for the
            // short searches most are.
            if (searchCache!.Count > MaxRetainedCells)
                cachedTypes = null;
            else
                searchCache.Clear();

            searchCache = null;
            searchTerrain = null;
        }
    }

    private static PathType ComputeStatic(IPathTerrain terrain, int x, int y, int z, int? minimumY)
    {
        var type = Base(StateAt(terrain, x, y, z) ?? AirStateId);
        if (type != PathType.OPEN)
            return type;

        // Vanilla only applies the rule when the cell below exists (y >= min build height + 1).
        if (y <= minimumY || StateAt(terrain, x, y - 1, z) is not { } below)
            return type;

        return Base(below) switch
        {
            PathType.OPEN or PathType.WATER or PathType.LAVA or PathType.WALKABLE => PathType.OPEN,
            PathType.FIRE => PathType.FIRE,
            PathType.DAMAGING => PathType.DAMAGING,
            PathType.STICKY_HONEY => PathType.STICKY_HONEY,
            PathType.POWDER_SNOW => PathType.ON_TOP_OF_POWDER_SNOW,
            PathType.DAMAGE_CAUTIOUS => PathType.DAMAGE_CAUTIOUS,
            PathType.TRAPDOOR => PathType.ON_TOP_OF_TRAPDOOR,
            _ => Scan(terrain, x, y, z),
        };
    }

    /// <summary>Vanilla's neighbour scan (24 cells around the node, excluding its column), first match wins.</summary>
    private static PathType Scan(IPathTerrain terrain, int x, int y, int z)
    {
        for (var dy = -1; dy <= 1; dy++)
        {
            for (var dx = -1; dx <= 1; dx++)
            {
                for (var dz = -1; dz <= 1; dz++)
                {
                    if (dx == 0 && dz == 0)
                        continue;

                    var neighbour = Base(StateAt(terrain, x + dx, y + dy, z + dz) ?? AirStateId);
                    switch (neighbour)
                    {
                        case PathType.DAMAGING:
                            return PathType.DAMAGING_IN_NEIGHBOR;
                        case PathType.FIRE or PathType.LAVA:
                            return PathType.FIRE_IN_NEIGHBOR;
                        case PathType.WATER:
                            return PathType.WATER_BORDER;
                        case PathType.DAMAGE_CAUTIOUS:
                            return PathType.DAMAGE_CAUTIOUS;
                    }
                }
            }
        }

        return PathType.WALKABLE;
    }

    /// <summary>The body's malus for a server path type.</summary>
#pragma warning disable CS0618 // Supports the legacy path-search contract.
    private static float Malus(IPathBody body, PathType type) => body.Malus(PathNodeMapping.ToPublic(type));
#pragma warning restore CS0618

    /// <summary>
    /// Vanilla <c>getPathTypeOfMob</c>: classifies a node from every cell of the mob's bounding box at that position,
    /// applying door and rail rules for the mob, and returns the most restrictive type (or the highest malus). Since 26.1
    /// a mob wider than one block treats a node whose own cell is less costly than its box as
    /// <see cref="PathType.BIG_MOBS_CLOSE_TO_DANGER"/>.
    /// </summary>
#pragma warning disable CS0618 // Supports the legacy path-search contract.
    public static PathType ForNode(IPathBody body, Vector node)
#pragma warning restore CS0618
    {
        var canOpenDoors = body.CanOpenDoors;
        var minimumY = body.Level.DimensionType.Element.MinY;
        var sizeX = (int)MathF.Floor(body.Dimension.Width + 1);
        var sizeY = (int)MathF.Floor(body.Dimension.Height + 1);

        Span<bool> seen = stackalloc bool[PathTypeCount];
        for (var dx = 0; dx < sizeX; dx++)
        {
            for (var dy = 0; dy < sizeY; dy++)
            {
                for (var dz = 0; dz < sizeX; dz++)
                {
                    var type = Static(body.Terrain, node.X + dx, node.Y + dy, node.Z + dz, minimumY);
                    // Vanilla: a closed wooden door is walkable when the navigation can pass doors (set by
                    // setCanOpenDoors). Open doors are always passable: vanilla's blocking check reads the separate
                    // canOpenDoors flag, which defaults to true and is never cleared by entity code.
                    if (type == PathType.DOOR_WOOD_CLOSED && canOpenDoors)
                        type = PathType.WALKABLE_DOOR;

                    if (type == PathType.RAIL && !IsRailAtMob(body))
                        type = PathType.UNPASSABLE_RAIL;

                    seen[(int)type] = true;
                }
            }
        }

        // Vanilla returns a box made of a single type as it is, whatever its malus.
        var distinct = 0;
        var only = PathType.BLOCKED;
        for (var index = 0; index < PathTypeCount; index++)
        {
            if (seen[index])
            {
                distinct++;
                only = (PathType)index;
            }
        }

        if (distinct == 1)
            return only;

        if (seen[(int)PathType.FENCE])
            return PathType.FENCE;
        if (seen[(int)PathType.UNPASSABLE_RAIL])
            return PathType.UNPASSABLE_RAIL;

        var result = PathType.BLOCKED;
        for (var index = 0; index < PathTypeCount; index++)
        {
            if (!seen[index])
                continue;

            var type = (PathType)index;
            if (Malus(body, type) < 0)
                return type;
            if (Malus(body, type) >= Malus(body, result))
                result = type;
        }

        var resultMalus = Malus(body, result);
        var nodeType = Static(body.Terrain, node.X, node.Y, node.Z, minimumY);

        // Vanilla 26.1+: a wide mob whose box reaches something costlier than the node's own cell is close to danger,
        // unless that type costs it at least as much.
        if (sizeX > 1)
        {
            return Malus(body, nodeType) < resultMalus && Malus(body, PathType.BIG_MOBS_CLOSE_TO_DANGER) < resultMalus
                ? PathType.BIG_MOBS_CLOSE_TO_DANGER
                : result;
        }

        // Vanilla keeps an open node open when the mob is no wider than one block and the node itself is open.
        if (nodeType == PathType.OPEN && result != PathType.OPEN && resultMalus == 0)
            return PathType.OPEN;

        return result;
    }

    private static readonly int PathTypeCount = Enum.GetValues<PathType>().Length;

    // Vanilla checks the mob's own block and the block below for rails.
#pragma warning disable CS0618 // Supports the legacy path-search contract.
    private static bool IsRailAtMob(IPathBody body)
#pragma warning restore CS0618
    {
        var x = (int)Math.Floor(body.Position.X);
        var y = (int)Math.Floor(body.Position.Y);
        var z = (int)Math.Floor(body.Position.Z);
        return Base(StateAt(body.Terrain, x, y, z) ?? AirStateId) == PathType.RAIL ||
            Base(StateAt(body.Terrain, x, y - 1, z) ?? AirStateId) == PathType.RAIL;
    }

    private static int? StateAt(IPathTerrain terrain, int x, int y, int z) =>
        terrain.GetBlock(new Vector(x, y, z))?.GetHashCode();
}
