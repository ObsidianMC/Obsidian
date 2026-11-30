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
            _ => Scan(terrain, x, y, z, PathType.WALKABLE),
        };
    }


    /// <summary>
    /// Vanilla's neighbour scan (<c>checkNeighbourBlocks</c>): the 24 cells around the node outside its column, in
    /// vanilla's x, y, z order, where the first danger found wins; <paramref name="fallback"/> when there is none.
    /// </summary>
    private static PathType Scan(IPathTerrain terrain, int x, int y, int z, PathType fallback)
    {
        for (var dx = -1; dx <= 1; dx++)
        {
            for (var dy = -1; dy <= 1; dy++)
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

        return fallback;
    }

    /// <summary>
    /// Vanilla <c>FlyNodeEvaluator.getPathType</c>: an open cell takes its type from the block below (fire over fire or
    /// lava, a fence unless the mob stands on it, walkable over anything solid), and an open or walkable cell then takes
    /// a danger next to it. <paramref name="mobCell"/> is the block the mob stands in.
    /// </summary>
    public static PathType FlyStatic(IPathTerrain terrain, int x, int y, int z, int minimumY, Vector mobCell)
    {
        var type = Base(StateAt(terrain, x, y, z) ?? AirStateId);
        if (type == PathType.OPEN && y > minimumY)
        {
            var below = Base(StateAt(terrain, x, y - 1, z) ?? AirStateId);
            type = below switch
            {
                PathType.FIRE or PathType.LAVA => PathType.FIRE,
                PathType.DAMAGING => PathType.DAMAGING,
                PathType.COCOA => PathType.COCOA,
                PathType.FENCE => new Vector(x, y - 1, z) == mobCell ? PathType.OPEN : PathType.FENCE,
                PathType.WALKABLE or PathType.OPEN or PathType.WATER => PathType.OPEN,
                _ => PathType.WALKABLE,
            };
        }

        if (type is PathType.WALKABLE or PathType.OPEN)
            type = Scan(terrain, x, y, z, type);

        return type;
    }

    /// <summary>
    /// Vanilla <c>AmphibiousNodeEvaluator.getPathType</c>: water touching a blocked cell on any face is a water border,
    /// other water is water, and anything else is classified as on land.
    /// </summary>
    public static PathType AmphibiousStatic(IPathTerrain terrain, int x, int y, int z, int minimumY)
    {
        if (Base(StateAt(terrain, x, y, z) ?? AirStateId) != PathType.WATER)
            return Static(terrain, x, y, z, minimumY);

        foreach (var (dx, dy, dz) in faces)
        {
            if (Base(StateAt(terrain, x + dx, y + dy, z + dz) ?? AirStateId) == PathType.BLOCKED)
                return PathType.WATER_BORDER;
        }

        return PathType.WATER;
    }

    /// <summary>
    /// The frog's evaluator: a cell above a block it prefers to jump to (lily pads, big dripleaves) is open; any other
    /// is classified as for an amphibious mob.
    /// </summary>
    public static PathType FrogStatic(IPathTerrain terrain, int x, int y, int z, int minimumY)
    {
        var below = terrain.GetBlock(new Vector(x, y - 1, z));
        if (below is not null && TagsRegistry.Block.FrogPreferJumpTo.Entries.Contains(below.RegistryId))
            return PathType.OPEN;

        return AmphibiousStatic(terrain, x, y, z, minimumY);
    }

    // Direction.values(): down, up, north, south, west, east.
    private static readonly (int X, int Y, int Z)[] faces = [(0, -1, 0), (0, 1, 0), (0, 0, -1), (0, 0, 1), (-1, 0, 0), (1, 0, 0)];

    /// <summary>
    /// Vanilla <c>isPathfindable(PathComputationType.WATER)</c>: powder snow, and a block holding water unless its
    /// block class always refuses (stairs, walls, fences, panes and bars, chains, chests, lanterns, rods, campfires,
    /// sensors, dripstone and a few others that can be waterlogged). Those classes are matched by the vanilla tag that
    /// lists them, or by name where no tag does.
    /// </summary>
    public static bool PathfindableInWater(IBlock block)
    {
        if (block.RegistryId == BlockIds.PowderSnow)
            return true;
        if (!Obsidian.WorldData.Fluids.FluidState.Of(block).IsWater)
            return false;

        return !RefusesWater(block);
    }

    private static bool RefusesWater(IBlock block)
    {
        var id = block.RegistryId;
        var tagged = TagsRegistry.Block.Stairs.Entries.Contains(id)
            || TagsRegistry.Block.Walls.Entries.Contains(id)
            || TagsRegistry.Block.Fences.Entries.Contains(id)
            || TagsRegistry.Block.Campfires.Entries.Contains(id)
            || TagsRegistry.Block.Lanterns.Entries.Contains(id)
            || TagsRegistry.Block.LightningRods.Entries.Contains(id)
            || TagsRegistry.Block.Speleothems.Entries.Contains(id)
            || TagsRegistry.Block.WallHangingSigns.Entries.Contains(id);
        if (tagged)
            return true;

        var name = block.UnlocalizedName;
        return name.EndsWith("_pane", StringComparison.Ordinal)
            || name.EndsWith("_bars", StringComparison.Ordinal)
            || name.EndsWith("_chain", StringComparison.Ordinal)
            || name.EndsWith("chest", StringComparison.Ordinal)
            || name.EndsWith("sculk_sensor", StringComparison.Ordinal)
            || name is "minecraft:conduit"
                or "minecraft:decorated_pot"
                or "minecraft:dried_ghast"
                or "minecraft:heavy_core"
                or "minecraft:sea_pickle";
    }

    /// <summary>
    /// How a node evaluator classifies one cell (its <c>getPathType</c>) and the malus it reads for a type: the rules
    /// <see cref="ForNode{TRules}"/> applies across a mob's bounding box.
    /// </summary>
    internal interface ICellRules
    {
        PathType CellType(int x, int y, int z);

        float Malus(PathType type);
    }

    /// <summary>The ground rules: <see cref="Static"/> and the body's own malus.</summary>
#pragma warning disable CS0618 // Supports the legacy path-search contract.
    internal readonly struct WalkCells(IPathBody body) : ICellRules
#pragma warning restore CS0618
    {
        private readonly int minimumY = body.Level.DimensionType.Element.MinY;

        public PathType CellType(int x, int y, int z) => Static(body.Terrain, x, y, z, minimumY);

        public float Malus(PathType type) => body.Malus(PathNodeMapping.ToPublic(type));
    }

    /// <summary>
    /// Vanilla <c>WalkNodeEvaluator.getPathTypeOfMob</c> with the ground rules. See
    /// <see cref="ForNode{TRules}"/>.
    /// </summary>
#pragma warning disable CS0618 // Supports the legacy path-search contract.
    public static PathType ForNode(IPathBody body, Vector node) => ForNode(body, node, new WalkCells(body));
#pragma warning restore CS0618

    /// <summary>
    /// Vanilla <c>getPathTypeOfMob</c>, which the walking, flying and amphibious evaluators share: classifies a node from
    /// every cell of the mob's bounding box at that position by <paramref name="rules"/>, applying door and rail rules for
    /// the mob, and returns the most restrictive type (or the highest malus). Since 26.1 a mob wider than one block
    /// treats a node whose own cell is less costly than its box as <see cref="PathType.BIG_MOBS_CLOSE_TO_DANGER"/>.
    /// </summary>
#pragma warning disable CS0618 // Supports the legacy path-search contract.
    public static PathType ForNode<TRules>(IPathBody body, Vector node, TRules rules)
#pragma warning restore CS0618
        where TRules : ICellRules
    {
        var canOpenDoors = body.CanOpenDoors;
        var sizeX = (int)MathF.Floor(body.Dimension.Width + 1);
        var sizeY = (int)MathF.Floor(body.Dimension.Height + 1);

        Span<bool> seen = stackalloc bool[PathTypeCount];
        for (var dx = 0; dx < sizeX; dx++)
        {
            for (var dy = 0; dy < sizeY; dy++)
            {
                for (var dz = 0; dz < sizeX; dz++)
                {
                    var type = rules.CellType(node.X + dx, node.Y + dy, node.Z + dz);
                    // Vanilla: a closed wooden door is walkable when the navigation can open doors. Its canPassDoors
                    // flag, which would also block open doors, is only ever cleared for the swimming evaluator, which
                    // doesn't read it.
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
            if (rules.Malus(type) < 0)
                return type;
            if (rules.Malus(type) >= rules.Malus(result))
                result = type;
        }

        var resultMalus = rules.Malus(result);
        var nodeType = rules.CellType(node.X, node.Y, node.Z);

        // Vanilla 26.1+: a wide mob whose box reaches something costlier than the node's own cell is close to danger,
        // unless that type costs it at least as much.
        if (sizeX > 1)
        {
            var closeToDanger = rules.Malus(nodeType) < resultMalus
                && rules.Malus(PathType.BIG_MOBS_CLOSE_TO_DANGER) < resultMalus;
            return closeToDanger ? PathType.BIG_MOBS_CLOSE_TO_DANGER : result;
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

    private static int? StateAt(IPathTerrain terrain, int x, int y, int z)
    {
        var block = terrain.GetBlock(new Vector(x, y, z));
        if (block is null)
            return null;

        // Built-in terrain reads registry blocks, whose hash is their state id. Preserve custom terrain's contract.
        if (terrain is MobTerrain)
            return block.State?.Id ?? block.DefaultId;

        return block.GetHashCode();
    }
}
