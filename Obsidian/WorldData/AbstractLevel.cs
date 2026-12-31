using Obsidian.WorldData.Generators.Mojang.Structures;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Obsidian.API.Blocks;
using Obsidian.API.Configuration;
using Obsidian.API.Entities;
using Obsidian.API.Registry.Codecs.Dimensions;
using Obsidian.Entities;
using Obsidian.Entities.AI;
using Obsidian.Entities.Factories;
using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.Plugins;
using Obsidian.WorldData.BlockNotifications;
using Obsidian.WorldData.Fluids;
using Obsidian.WorldData.Redstone;
using Obsidian.WorldData.Generators;
using Obsidian.WorldData.Lighting;
using Obsidian.WorldData.Portals;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.ExceptionServices;
using System.Threading;

namespace Obsidian.WorldData;

public abstract partial class AbstractLevel : ILevel
{
    private bool generated;

    // While GenerateAsync pregenerates, which takes the queued chunks itself (see StartGenerationForWaiter).
    private bool pregenerating;

    public LevelData LevelData { get; internal set; } = default!;

    public ConcurrentDictionary<Guid, IPlayer> Players { get; protected set; } = [];

    public ILevelGenerator Generator { get; internal set; }

    public ConcurrentDictionary<long, IRegion> Regions { get; protected set; } = [];

    public ConcurrentQueue<long> ChunksToGen { get; protected set; } = [];

    // The chunks queued or generating, so a chunk is queued once however often it's asked for.
    private readonly ConcurrentDictionary<long, GenerationDemand> queuedChunks = [];

    // The chunks queued while the level runs, taken from ChunksToGen and started nearest to a player first (see
    // TryTakeNearestJob), so chunks players wait for don't queue behind ones they've moved away from. Locked on itself.
    private readonly List<long> waitingJobs = [];
    private readonly List<(int X, int Z)> playerChunks = [];

    // Generation jobs run in the background, at most one per core: each job fans out over its neighbors' steps itself.
    private readonly SemaphoreSlim generationSlots = new(Environment.ProcessorCount);

    // A failed background generation job, rethrown by the next ManageChunksAsync so failures still reach the server.
    private Exception? generationFailure;

    // Generation jobs finished since the last flush started, plus failed saves that disposal must retry.
    private int jobsSinceFlush;

    // The chunks generation jobs may write, counted per job, which aren't unloaded meanwhile: a job writes up to 2 chunks
    // from its own (its neighbors' decorations reach theirs), and writes to an unloaded chunk would be lost.
    private readonly ConcurrentDictionary<long, int> generationPins = [];

    // Set once DisposeAsync starts. A level can be disposed twice (by the server's shutdown and again by the host's
    // container), and the second call would wait forever on the generation slots the first one keeps.
    private int disposed;

    /// <summary>
    /// Whether the level was disposed: saved a last time, with no ticks to come.
    /// </summary>
    internal bool IsDisposed => Volatile.Read(ref this.disposed) != 0;

    // The chunks kept loaded around the spawn, filled in once the spawn is known.
    protected readonly long[] spawnChunks;

    public ConcurrentHashSet<long> LoadedChunks { get; protected set; } = [];

    /// <summary>
    /// The level's non-player entities by chunk, for range queries.
    /// </summary>
    internal EntityGrid EntityGrid { get; } = new();

    public string Name { get; }
    public string Seed { get; }
    /// <summary>
    /// The level's folder, <c>dimensions/&lt;namespace&gt;/&lt;path&gt;</c> in its world's folder (see
    /// <see cref="WorldLayout"/>): its chunks, entities and saved data.
    /// </summary>
    public string FolderPath { get; protected set; } = string.Empty;

    public bool Loaded { get; protected set; }

    public long Time
    {
        get => LevelData.Time;
        set
        {
            LevelData.Time = value;
            this.BroadcastTime();
        }
    }

    public int DayTime
    {
        get => LevelData.DayTime;
        set
        {
            LevelData.DayTime = value;
            this.BroadcastTime();
        }
    }

    public int RegionCount => this.Regions.Count;
    public int ChunksToGenCount => this.ChunksToGen.Count + this.waitingJobs.Count;
    public int LoadedChunkCount => this.Regions.Values.Sum(x => x.LoadedChunkCount);

    public IPacketBroadcaster PacketBroadcaster { get; }
    public IEventDispatcher EventDispatcher { get; }
    public ServerConfiguration Configuration { get; private set; }
    public GameMode DefaultGamemode => LevelData.DefaultGamemode;

    /// <summary>
    /// The level's name, which clients know it by: its dimension's identifier, like <c>minecraft:the_nether</c>.
    /// </summary>
    public string DimensionName { get; protected set; } = string.Empty;

    /// <summary>
    /// The level's dimension type. Vanilla's dimensions are named after theirs; plugins' dimensions may use any.
    /// </summary>
    public DimensionCodec DimensionType { get; private set; } = default!;

    /// <summary>
    /// The dimension's lowest block Y.
    /// </summary>
    public int MinY { get; private set; } = -64;

    /// <summary>
    /// The dimension's build height in blocks.
    /// </summary>
    public int Height { get; private set; } = 384;

    public string LevelDataFilePath { get; protected set; }

    /// <summary>
    /// The folder of the level's chunk region files, inside <see cref="FolderPath"/>: vanilla's <c>region</c>.
    /// </summary>
    protected string RegionFolderName => WorldLayout.RegionFolder;

    /// <summary>
    /// Called while <see cref="GenerateAsync"/> runs, with the chunks generated so far and the chunks to generate.
    /// </summary>
    internal Action<int, int>? GenerationProgress { get; set; }

    protected internal ILogger Logger { get; }

    /// <summary>
    /// The level's fluids and their scheduled ticks.
    /// </summary>
    internal LevelFluids Fluids { get; }

    internal RuntimeLightEngine Lighting { get; }

    internal LevelPortals Portals { get; }

    internal void PinPortalChunk(int x, int z, int delta)
    {
        var key = NumericsHelper.IntsToLong(x, z);
        if (this.generationPins.AddOrUpdate(key, delta, (_, count) => count + delta) == 0)
            this.generationPins.TryRemove(KeyValuePair.Create(key, 0));
    }

    private readonly IDisposable optionsMonitor;
    private readonly Lock regionLock = new();
    private readonly ConcurrentQueue<Func<ValueTask>> entityActions = new();
    private readonly ConcurrentDictionary<OwnedEntityAction, byte> ownedEntityActions = new();
    // Due block ticks run before ordinary deferred mutations in the same level tick.
    private readonly ConcurrentQueue<Func<ValueTask>> simulationActions = new();
    private MobSpawner? mobSpawner;

    /// <summary>
    /// Runs a spawner minecart's spawner for a tick, from the block it's in (see <see cref="SpawnerMinecart"/>).
    /// </summary>
    internal void TickSpawnerMinecart(DataBlockEntity spawner) =>
        (mobSpawner ??= new MobSpawner(this)).TickSpawnerMinecart(spawner);

    private readonly SemaphoreSlim simulationGate = new(1, 1);

    internal void EnqueueEntityAction(Func<ValueTask> action) => entityActions.Enqueue(action);

    // An undrained action must release its plugin lease when the level closes, including enqueue/dispose races.
    internal void EnqueueEntityAction(Func<ValueTask> action, IDisposable lifetime)
    {
        var owned = new OwnedEntityAction(action, lifetime);
        this.ownedEntityActions.TryAdd(owned, 0);
        if (this.IsDisposed)
        {
            this.ownedEntityActions.TryRemove(owned, out _);
            owned.Dispose();
            return;
        }

        this.entityActions.Enqueue(async () =>
        {
            if (this.ownedEntityActions.TryRemove(owned, out _))
                await owned.RunAsync();
        });
    }

    private sealed class OwnedEntityAction(Func<ValueTask> action, IDisposable lifetime) : IDisposable
    {
        private (Func<ValueTask> Action, IDisposable Lifetime)? work = (action, lifetime);
        private readonly Lock sync = new();

        internal async ValueTask RunAsync()
        {
            var pending = this.Take();
            if (pending is null)
                return;

            var running = pending.Value;
            using (running.Lifetime)
                await running.Action();
        }

        private (Func<ValueTask> Action, IDisposable Lifetime)? Take()
        {
            lock (this.sync)
            {
                var pending = this.work;
                this.work = null;
                return pending;
            }
        }

        public void Dispose() => this.Take()?.Lifetime.Dispose();
    }

    internal void EnqueueSimulationAction(Func<ValueTask> action) => simulationActions.Enqueue(action);

    /// <summary>The level's tick times by stage, for the server's tick statistics.</summary>
    internal TimingWindow TickTimes { get; } = new();

    // The last tick's time per entity type, for the slow-tick warning (see TickTimings); ticks of a level don't overlap.
    private readonly Dictionary<Type, (double Ms, int Count)> entityTypeTimes = [];

    internal void QueueChunkPopulation(IChunk chunk) => EnqueueEntityAction(() =>
    {
        if (ReferenceEquals(GetLoadedChunk(chunk.X, chunk.Z), chunk))
        {
            if (chunk is Chunk concrete)
                RegisterChunkMusic(concrete);
            if (this.Generator is not MojangGenerator)
                (mobSpawner ??= new MobSpawner(this)).PopulateChunk(chunk);
        }
        return default;
    });

    internal bool IsMobTicking(VectorD position)
    {
        var (x, z) = Region.ChunkOf(position);
        if (GetLoadedChunk(x, z) == null)
            return false;

        if (this.IsTicketTicking(x, z))
            return true;

        // During the level's tick, from its simulation area, which this is asked for every mob and loaded chunk.
        if (Volatile.Read(ref this.simulationCurrent))
            return this.simulation.Contains(x, z);

        var simulationDistance = Configuration.SimulationDistance;
        foreach (var (_, player) in Players)
        {
            if (player.GameMode == GameMode.Spectator)
                continue;
            var playerChunk = Region.ChunkOf(player.Position);
            if (Math.Abs(playerChunk.X - x) <= simulationDistance && Math.Abs(playerChunk.Z - z) <= simulationDistance)
                return true;
        }
        return false;
    }

    // The chunks within simulation distance of the level's non-spectator players, as of the start of its tick, and
    // whether a tick is under way to read them. Like vanilla's chunk map, which works out the ticking chunks once a
    // tick, players moving mid-tick count from the next; outside the tick, IsMobTicking goes over the players.
    private readonly SimulationArea simulation = new();
    private bool simulationCurrent;

    // A number for the tick under way, new each tick, and 0 outside one: what lets mobs keep what they looked up for
    // the rest of a tick (see MobTerrain.GetBlock).
    private long currentTickId;
    private long lastTickId;

    /// <summary>The tick under way's number, different for each tick, or 0 outside a tick.</summary>
    internal long CurrentTickId => Volatile.Read(ref this.currentTickId);

    // The level's players as of the start of its tick, and null outside one (see GetPlayersInRange), with the
    // count of joins and leaves it was taken at: once a player joins or leaves, queries go over the players again,
    // so that one who joined mid-tick is seen.
    private TickPlayerSnapshot? tickPlayers;
    private int playerChanges;
    private readonly PlayerGrid playerGrid = new();
    private readonly List<IPlayer> playersByArrival = [];

    /// <summary>
    /// Players in level-registration order, as vanilla's level player list. Trial scans need this order when
    /// choosing between players with Bad Omen. Direct edits to the public dictionary are reconciled when queried.
    /// </summary>
    internal IPlayer[] PlayersByArrival()
    {
        lock (this.playerGrid.MembershipGate)
        {
            this.playersByArrival.RemoveAll(player => !this.Players.TryGetValue(player.Uuid, out var current)
                || !ReferenceEquals(current, player));
            foreach (var player in this.Players.Values)
            {
                if (!this.playersByArrival.Contains(player))
                    this.playersByArrival.Add(player);
            }

            return this.playersByArrival.ToArray();
        }
    }

    private sealed record TickPlayerSnapshot(IPlayer[] Players, int Changes);

    // The snapshot, while no player joined or left since it was taken.
    private IPlayer[]? CurrentTickPlayers =>
        Volatile.Read(ref this.tickPlayers) is TickPlayerSnapshot snapshot && snapshot.Changes == Volatile.Read(ref this.playerChanges)
            ? snapshot.Players
            : null;

    // Called at the start of the level's tick, under the simulation gate; tests call it to stand in for one.
    internal void SnapshotPlayers()
    {
        IPlayer[] players;
        lock (this.playerGrid.MembershipGate)
        {
            var changes = Volatile.Read(ref this.playerChanges);
            players = this.Players.Values.ToArray();
            this.playerGrid.Rebuild(players);
            Volatile.Write(ref this.tickPlayers, new TickPlayerSnapshot(players, changes));
        }
        this.simulation.Update(players.Where(player => player.GameMode != GameMode.Spectator), Configuration.SimulationDistance);

        Volatile.Write(ref this.simulationCurrent, true);
        Volatile.Write(ref this.currentTickId, ++this.lastTickId);
    }

    /// <summary>
    /// The squared distance from <paramref name="position"/> to the nearest non-spectator player in the level, or
    /// <see cref="double.MaxValue"/> without one: what mobs' despawning checks every tick.
    /// </summary>
    internal double NearestPlayerDistanceSquared(VectorD position)
    {
        IPlayer[]? players;
        lock (this.playerGrid.MembershipGate)
            players = this.CurrentTickPlayers;

        if (players is not null)
            return this.playerGrid.NearestDistanceSquared(players, position, this.Players);

        var nearest = double.MaxValue;
        foreach (var (_, player) in this.Players)
        {
            if (player.GameMode != GameMode.Spectator)
                nearest = Math.Min(nearest, (PlayerGrid.ReadPosition(player) - position).MagnitudeSquared());
        }
        return nearest;
    }

    /// <summary>
    /// Has the next flush write every loaded chunk (see <see cref="Region.MarkChunksUnsaved"/>).
    /// </summary>
    internal void MarkChunksUnsaved()
    {
        foreach (var region in this.Regions.Values.OfType<Region>())
            region.MarkChunksUnsaved();
    }

    internal IChunk? GetLoadedChunk(int chunkX, int chunkZ)
    {
        // Entity initialization calls this under EntityLock; reads must never acquire the fluid tick lock.
        return GetRegionForChunk(chunkX, chunkZ) is Region region
            ? region.GetLoadedChunk(NumericsHelper.Modulo(chunkX, 32), NumericsHelper.Modulo(chunkZ, 32))
            : null;
    }

    internal async ValueTask<SavedStructureStart[]> ReadSavedStructureStartsAsync(int chunkX, int chunkZ)
    {
        while (true)
        {
            var region = await this.GetStructureRegionAsync(chunkX, chunkZ);
            try
            {
                return await region.ReadSavedStructureStartsAsync(chunkX, chunkZ);
            }
            catch (ObjectDisposedException)
            {
                Task? unloading;
                lock (this.Fluids.TickLock)
                    unloading = region.RegionUnload;
                if (unloading is null)
                    throw;

                await unloading;
            }
        }
    }

    // Check sealing before file access, without holding the tick lock across I/O or acquiring regionLock under it.
    private async ValueTask<Region> GetStructureRegionAsync(int chunkX, int chunkZ)
    {
        while (true)
        {
            var region = (Region)(this.GetRegionForChunk(chunkX, chunkZ) ?? this.LoadRegionByChunk(chunkX, chunkZ));
            Task? unloading;
            lock (this.Fluids.TickLock)
            {
                if (!ReferenceEquals(this.GetRegionForChunk(chunkX, chunkZ), region))
                    continue;

                unloading = region.StructureChangesSealed ? region.RegionUnload : null;
            }

            if (unloading is null)
                return region;

            await unloading;
        }
    }

    // Tests pause a metadata notification between obtaining a chunk and validating its stored identity.
    internal Func<Chunk, ValueTask>? StructureChunkObtained { get; set; }

    /// <summary>
    /// Gets the stored start chunk, retrying stale instances and reads overtaken by closure. Notifications during
    /// final-save I/O force another snapshot; sealed regions are waited out before accessing their files.
    /// </summary>
    internal async ValueTask<Chunk?> GetStructureStartChunkAsync(int chunkX, int chunkZ, bool markUnsaved = false)
    {
        while (true)
        {
            var region = await this.GetStructureRegionAsync(chunkX, chunkZ);
            Task? unloading = null;

            Chunk? chunk;
            try
            {
                chunk = await region.GetStructureChunkAsync(chunkX, chunkZ);
            }
            catch (ObjectDisposedException)
            {
                // A read admitted before sealing can resume after file closure. Only region unload makes that
                // retryable; real storage failures and disposal outside this lifecycle still reach the caller.
                lock (this.Fluids.TickLock)
                    unloading = region.RegionUnload;
                if (unloading is null)
                    throw;

                await unloading;
                continue;
            }

            if (chunk is not null && this.StructureChunkObtained is not null)
                await this.StructureChunkObtained(chunk);

            lock (this.Fluids.TickLock)
            {
                if (ReferenceEquals(this.GetRegionForChunk(chunkX, chunkZ), region))
                {
                    if (chunk is not null && region.TryAccessStructureChunk(chunk, markUnsaved))
                        return chunk;

                    // A stale instance retries immediately while the region can still accept a fresh load.
                    if (region.StructureChangesSealed)
                        unloading = region.RegionUnload;
                }
            }

            if (unloading is not null)
                await unloading;
        }
    }

    internal bool TryMoveEntity(IEntity entity, VectorD from, VectorD to)
    {
        if (Generator is MobTestGenerator && entity is Entity testEntity && !MobTestGenerator.AllowsMovement(testEntity, to))
            return false;
        var destination = GetRegionForLocation(to);
        var origin = GetRegionForLocation(from);
        if (destination == null)
            return false;
        if (ReferenceEquals(origin, destination))
            return true;
        if (destination is not Region target || !target.TryAddEntity(entity))
            return false;
        (origin as Region)?.TryRemoveEntity(entity);
        return true;
    }

    // Chunks whose pending entities (placed by world generation or loaded from disk) spawn on the level's tick rather than
    // on generator or loading threads.
    private readonly ConcurrentQueue<Chunk> entitySpawns = new();

    // The blocks changed for players since the last flush (see BlockChanged).
    private readonly BlockChangeBroadcasts blockChanges;



    public AbstractLevel(ILogger logger, IPacketBroadcaster packetBroadcaster, IOptionsMonitor<ServerConfiguration> configuration,
        IEventDispatcher eventDispatcher, ILevelGenerator worldGenerator, string name, string seed)
    {
        this.optionsMonitor = configuration.OnChange(newConfig =>
        {
            this.Configuration = newConfig;
        });

        this.Logger = logger;
        this.PacketBroadcaster = packetBroadcaster;
        this.Configuration = configuration.CurrentValue;
        this.EventDispatcher = eventDispatcher;
        this.Generator = worldGenerator;
        this.Name = name;
        this.Seed = seed;
        this.Fluids = new LevelFluids(this);
        this.Neighbors = new NeighborBehaviors();
        this.RedstoneRules = new RedstoneBehaviors(new PluginRedstoneBehavior(this));
        this.BlockNotifications = new BlockNotificationPipeline(this, this.Neighbors);
        this.RedstoneInstall = RedstoneRegistration.Install(this, this.BlockUpdates.Ticks, this.Neighbors, this.RedstoneRules, position => this.PlayNoteBlock(position));
        this.EntityContacts = new EntityContactPass(this);
        this.Lighting = new RuntimeLightEngine(
            this.Fluids.TickLock, () => this.DimensionType?.Element.HasSkylight ?? true);
        this.Portals = new LevelPortals(this);
        this.blockChanges = new BlockChangeBroadcasts(this);

        var spawnChunkCount = 2 * this.Configuration.SpawnChunkRadius + 1;
        this.spawnChunks = new long[spawnChunkCount * spawnChunkCount];

        this.Generator.Init(this);
    }

    /// <summary>
    /// The lock that makes moving this level's items and entities atomic (see <see cref="EntityTransferLock"/>). Each
    /// level has its own, so levels don't wait for each other's.
    /// </summary>
    internal EntityTransferLock TransferLock { get; } = new();

    public ValueTask<bool> DestroyEntityAsync(IEntity entity)
    {
        using (this.TransferLock.Enter())
        {
            // An entity on its way here is in no region yet: it's kept from arriving instead.
            var removed = entity is Entity travelling && travelling.TryRemoveOnArrival(this)
                || this.RemoveEntity(entity, transferring: false);

            return ValueTask.FromResult(removed);
        }
    }

    // Transfers reuse the instance and its attachment holder; only a real removal retires storage.
    // The caller holds the level's TransferLock, shared with transfer commits and the entity save snapshot.
    internal bool RemoveEntity(IEntity entity, bool transferring)
    {
        if (this.GetRegionForLocation(entity.Position) is not Region region || !region.TryRemoveEntity(entity))
            return false;

        EntityGrid.Leave(entity);

        if (entity is Entity concrete)
            concrete.CancelEntityPortalTravel();

        if (!transferring && entity is not IPlayer)
            API.Data.AttachmentStorage.For(entity).Retire();

        this.PacketBroadcaster.QueuePacketToLevel(
            this, new RemoveEntitiesPacket(entity.EntityId), entity is IPlayer ? [entity.EntityId] : []);
        return true;
    }

    public abstract Task<bool> LoadAsync(DimensionCodec codec);

    /// <inheritdoc/>
    public Task SaveAsync()
    {
        ThrowIfMustNotWaitForGates(nameof(SaveAsync));

        // Once the level was disposed it writes nothing: its files may belong to another server now.
        return this.IsDisposed ? Task.CompletedTask : this.SaveLevelAsync();
    }

    /// <summary>
    /// Saves the level, waiting for its simulation gate where it needs to: what <see cref="SaveAsync"/> runs.
    /// </summary>
    protected abstract Task SaveLevelAsync();

    public IRegion? GetRegionForLocation(VectorD location)
    {
        var (chunkX, chunkZ) = Region.ChunkOf(location);
        return this.GetRegionForChunk(chunkX, chunkZ);
    }

    public IRegion? GetRegionForChunk(int chunkX, int chunkZ)
    {
        long key = NumericsHelper.IntsToLong(chunkX >> Region.CubicRegionSizeShift, chunkZ >> Region.CubicRegionSizeShift);
        var version = Volatile.Read(ref this.regionsVersion);
        if (lastRegion is RegionLookup last && last.Key == key && last.Version == version && ReferenceEquals(last.Level, this))
            return last.Region;

        if (!Regions.TryGetValue(key, out var region))
            return null;

        lastRegion = new RegionLookup(this, key, version, region);
        return region;
    }

    // The region a thread last looked up, trusted while the level's regions are the ones it was looked up among:
    // blocks and chunks are looked up hundreds of thousands of times a tick, nearly always in the region looked up last.
    [ThreadStatic] private static RegionLookup? lastRegion;

    // Changed whenever a region is added or removed (see GetRegionForChunk).
    private int regionsVersion;

    // Moved on whenever a chunk leaves the level's loaded set (unloaded, replaced, or its region closing), so a
    // chunk's neighbours found loaded stay loaded while it holds (see NeighbourEpoch). Starts at 1, so a chunk's 0
    // never matches it.
    private long chunkUnloadEpoch = 1;

    /// <summary>
    /// What a chunk's neighbours found loaded stay valid for: the level's unloads and any chunk losing its
    /// completion, both of which only count up, so an equal sum means neither moved.
    /// </summary>
    /// <remarks>
    /// Read under the tick lock, which regions hold while they change a slot and move the epoch on: a replacement
    /// moves it on before publishing the new chunk, so a read between the two would vouch for the old one.
    /// </remarks>
    internal long ReadNeighbourEpoch()
    {
        lock (this.Fluids.TickLock)
            return Interlocked.Read(ref this.chunkUnloadEpoch) + Chunk.CompletionLosses;
    }

    // A region closing passes its empty slots too.
    private void OnChunkUnloaded(IChunk? chunk)
    {
        if (chunk is null)
            return;

        Interlocked.Increment(ref this.chunkUnloadEpoch);
        this.TrackPoiSave(this.Pois.Unload(chunk.X, chunk.Z));
        (this.Generator as IStructureStartStorage)?.UntrackStructureChunk(chunk);
    }

    private readonly record struct RegionLookup(AbstractLevel Level, long Key, int Version, IRegion Region);

    public IRegion? GetRegionForChunk(Vector location) => GetRegionForChunk(location.X, location.Z);

    public ValueTask<IChunk?> GetChunkAsync(int chunkX, int chunkZ, bool scheduleGeneration = true) =>
        this.GetChunkAsync(chunkX, chunkZ, scheduleGeneration, ticketOnly: false);

    private async ValueTask<IChunk?> GetChunkAsync(
        int chunkX, int chunkZ, bool scheduleGeneration, bool ticketOnly)
    {
        var region = GetRegionForChunk(chunkX, chunkZ) ?? LoadRegion(chunkX >> Region.CubicRegionSizeShift, chunkZ >> Region.CubicRegionSizeShift);

        if (region is null)
            return null;

        var (x, z) = (NumericsHelper.Modulo(chunkX, Region.CubicRegionSize), NumericsHelper.Modulo(chunkZ, Region.CubicRegionSize));
        var packedXZ = NumericsHelper.IntsToLong(chunkX, chunkZ);

        var chunk = await region.GetChunkAsync(x, z);

        if (chunk is not null)
        {
            if (!chunk.IsGenerated && scheduleGeneration)
            {
                this.QueueGeneration(packedXZ, ticketOnly);
                return null;
            }

            LoadedChunks.Add(packedXZ);
            this.Fluids.Track(chunk);

            // Vanilla reads a chunk's points of interest with the chunk too.
            if (!this.Pois.HasCompared(chunk))
                await this.Pois.LoadAsync(chunkX, chunkZ);

            return chunk;
        }

        if (scheduleGeneration)
        {
            this.QueueGeneration(packedXZ, ticketOnly);
            return null;
        }

        return await region.GetOrAddChunkAsync(x, z, () => new Chunk(chunkX, chunkZ, this.MinY, this.Height, ChunkGenStage.structure_starts));
    }

    public async ValueTask<IBlock?> GetBlockAsync(int x, int y, int z)
    {
        // Like vanilla, everything outside the build range reads as void air.
        if (this.IsOutsideBuildHeight(y))
            return BlocksRegistry.VoidAir;

        var c = await GetChunkAsync(x.ToChunkCoord(), z.ToChunkCoord(), false);
        return c?.GetBlock(x, y, z);
    }

    /// <summary>
    /// Whether <paramref name="y"/> is outside the dimension's build range, where blocks can't be read or placed.
    /// </summary>
    public bool IsOutsideBuildHeight(int y) => y < this.MinY || y >= this.MinY + this.Height;

    public async ValueTask<int?> GetWorldSurfaceHeightAsync(int x, int z)
    {
        var c = await GetChunkAsync(x.ToChunkCoord(), z.ToChunkCoord(), false);
        return c?.Heightmaps[HeightmapType.WorldSurface]
            .GetHeight(NumericsHelper.Modulo(x, 16), NumericsHelper.Modulo(z, 16));
    }

    public ValueTask SetBlockAsync(int x, int y, int z, IBlock block) =>
        this.SetBlockAsync(x, y, z, block, doBlockUpdate: false);

    public ValueTask SetBlockAsync(int x, int y, int z, IBlock block, bool doBlockUpdate) =>
        this.SetBlockAsync(new Vector(x, y, z), block, UpdateFlags(doBlockUpdate) | BlockUpdateFlags.Clients);

    public async ValueTask SetBlockAsync(Vector location, IBlock block, BlockUpdateFlags flags) =>
        await this.TrySetBlockAsync(location, block, flags, canReplace: null);

    /// <summary>
    /// Changes a block like <see cref="SetBlockAsync(Vector, IBlock, BlockUpdateFlags)"/> if
    /// <paramref name="canReplace"/> accepts the block there, deciding and changing it in one step, so that nothing
    /// changes the block in between.
    /// </summary>
    /// <param name="canReplace">
    /// Whether the block there may be replaced, or null for any; it runs under the level's tick lock, so it mustn't
    /// wait on anything.
    /// </param>
    /// <returns>Whether the block was changed.</returns>
    internal async ValueTask<bool> TrySetBlockAsync(
        Vector location,
        IBlock block,
        BlockUpdateFlags flags,
        Func<IBlock, bool>? canReplace,
        BlockPlacement? placement = null)
    {
        if (!await this.TrySetBlockUntrackedAsync(
            location.X, location.Y, location.Z, block, flags, canReplace, placement))
        {
            return false;
        }

        TrackMobEgg(location, block);
        CheckWither(location, block);
        CheckSnowGolem(location, block);
        return true;
    }

    /// <summary>
    /// Records that the block at <paramref name="location"/> changed, for the players who have its chunk. They're sent
    /// its state as it is at the next flush (see <see cref="FlushBlockChanges"/>), with the other changes in its
    /// section.
    /// </summary>
    internal void BlockChanged(Vector location) => this.blockChanges.Changed(location);

    /// <summary>
    /// Sends the players the blocks changed since the last flush, once per chunk section, like vanilla's chunk
    /// broadcast, and then the prediction acknowledgements whose changes have gone out. The server's tick loop calls
    /// it while the server is paused, when no block events run (see <see cref="Server.RunTickTurnAsync"/>). The
    /// level's tick sends the two apart, with its block events between them.
    /// </summary>
    internal void FlushBlockChanges()
    {
        this.blockChanges.Flush();
        this.blockChanges.SendAcknowledgements();
    }

    /// <summary>
    /// Sends <paramref name="player"/> <paramref name="acknowledgement"/> after this level's next flush of block
    /// changes, and after that tick's block events (see <see cref="BlockChangeBroadcasts.Acknowledge"/>).
    /// </summary>
    internal void AcknowledgeAfterBlockChanges(PlayerBase player, BlockAcknowledgement acknowledgement) =>
        this.blockChanges.Acknowledge(player, acknowledgement);

    /// <summary>
    /// Sends a level event (a sound or particle effect, like lava fizzing) to the players that have its chunk.
    /// </summary>
    internal void BroadcastLevelEvent(int type, Vector location, int data)
    {
        if (this.ActiveBlockUse is BlockUseEffects effects)
        {
            effects.After(() => this.BroadcastLevelEvent(type, location, data));
            return;
        }

        this.PacketBroadcaster.BroadcastTo(new LevelEventPacket(type, location, data), PlayersInRange(location));
    }

    public IEnumerable<IPlayer> PlayersInRange(Vector location) => this.PlayersWithChunk(location);

    // The players that have the chunk at the location loaded. It reads the players as it goes rather than copying them
    // first: a copy of a ConcurrentDictionary's values takes all its locks.
    private IEnumerable<IPlayer> PlayersWithChunk(Vector location)
    {
        var (x, z) = location.ToChunkCoord();
        var packedXZ = NumericsHelper.IntsToLong(x, z);

        foreach (var (_, player) in this.Players)
        {
            if (player.LoadedChunks.Contains(packedXZ))
                yield return player;
        }
    }

    public ValueTask SetBlockUntrackedAsync(Vector location, IBlock block, bool doBlockUpdate = false) =>
        SetBlockUntrackedAsync(location.X, location.Y, location.Z, block, doBlockUpdate);

    public ValueTask SetBlockUntrackedAsync(int x, int y, int z, IBlock block, bool doBlockUpdate = false) =>
        SetBlockUntrackedAsync(x, y, z, block, UpdateFlags(doBlockUpdate));

    /// <summary>
    /// Changes a block, with the side effects <paramref name="flags"/> ask for (see <see cref="AfterBlockSet"/>).
    /// </summary>
    internal async ValueTask SetBlockUntrackedAsync(int x, int y, int z, IBlock block, BlockUpdateFlags flags) =>
        await this.TrySetBlockUntrackedAsync(x, y, z, block, flags, canReplace: null);

    /// <summary>
    /// Changes a block if <paramref name="canReplace"/> (null for any) accepts the block there, with the side effects
    /// <paramref name="flags"/> ask for (see <see cref="AfterBlockSet"/>).
    /// </summary>
    /// <returns>Whether the block was changed.</returns>
    internal async ValueTask<bool> TrySetBlockUntrackedAsync(
        int x,
        int y,
        int z,
        IBlock block,
        BlockUpdateFlags flags,
        Func<IBlock, bool>? canReplace,
        BlockPlacement? placement = null)
    {
        if (this.IsOutsideBuildHeight(y))
            return false;

        var c = await GetChunkAsync(x.ToChunkCoord(), z.ToChunkCoord(), false);
        if (c is null)
            return false;

        // Under the lock fluid ticks and growth hold, so that neither reads a block, has it changed here, and then
        // writes what it worked out from the old block over the change; and with the change's updates, so that
        // another change's can't run between the block and its own.
        // A caller already holding tick/transfer cannot unwind that outer lock here: it must refuse contention.
        var canWait = !this.Fluids.TickLock.IsHeldByCurrentThread
            && !EntityTransferLock.IsAnyHeldByCurrentThread;
        var committed = TryCommit(out var removed);
        if (committed is null && canWait && placement is not null && await placement.WaitForHandAsync())
            committed = TryCommit(out removed);

        if (committed != true)
            return false;

        if (removed is not null && flags.HasFlag(BlockUpdateFlags.SkipBlockEntitySideEffects))
            await this.RetireBlockEntityWithoutEffectsAsync(removed);
        else if (removed is not null)
            await this.RunBlockEntityRemovalAsync(removed);

        return true;

        // Null means contention, false means a validation refusal. Only contention gets one more attempt.
        bool? TryCommit(out API.BlockEntities.BlockEntity? removedEntity)
        {
            removedEntity = null;
            lock (this.Fluids.TickLock)
            {
                if (!this.Fluids.IsResident(c) || c is Chunk { EntitiesUnloaded: true })
                    return false;

                IDisposable? held = null;
                if (placement is not null && !placement.TryLockHand(out held))
                    return null;

                using var handLock = held;
                var old = c.GetBlock(x, y, z);
                if (canReplace is not null && !canReplace(old))
                    return false;

                using var prepared = placement?.Prepare(block, new Vector(x, y, z), this.Logger);
                if (placement is not null && prepared is null)
                    return false;

                // Publish the initialized entity first: lock-free readers must never see a filled box as empty.
                removedEntity = this.UpdateBlockEntity(c, new Vector(x, y, z), block, prepared?.Entity);
                c.SetBlock(x, y, z, block);
                placement?.Consume();
                this.CompleteBlockEntityPlacement(c, prepared?.Entity);
                this.AfterBlockSet(new Vector(x, y, z), old, block, flags);
                placement?.Placed?.Invoke();
                return true;
            }
        }
    }

    /// <summary>
    /// The entities within <paramref name="distance"/> of <paramref name="location"/> that <paramref name="filter"/>
    /// accepts, players first, then the others by entity id, as <see cref="GetEntitiesInRange(VectorD, float)"/>
    /// filtered: the others are filtered before they're sorted, which costs mobs' target and threat searches less.
    /// </summary>
    internal IEnumerable<IEntity> GetEntitiesInRange(VectorD location, float distance, Func<IEntity, bool> filter)
    {
        foreach (IPlayer player in GetPlayersInRange(location, distance))
        {
            if (filter(player))
                yield return player;
        }

        foreach (IEntity entity in GetNonPlayerEntitiesInRange(location, distance, filter))
            yield return entity;
    }

    public IEnumerable<IEntity> GetEntitiesInRange(VectorD location, float distance = 10f)
    {
        foreach (IPlayer player in GetPlayersInRange(location, distance))
        {
            yield return player;
        }

        foreach (IEntity entity in GetNonPlayerEntitiesInRange(location, distance))
        {
            yield return entity;
        }
    }

    /// <summary>
    /// The level's entity with <paramref name="uuid"/>, a player first, as
    /// <c>GetEntitiesInRange(location, float.MaxValue)</c> would find it: players by the level's players, the others by
    /// the grid's index (see <see cref="EntityGrid"/>).
    /// </summary>
    internal IEntity? FindEntity(Guid uuid) =>
        this.Players.TryGetValue(uuid, out var player) ? player : this.EntityGrid.WithUuid(uuid);

    /// <summary>
    /// The level's entity with <paramref name="uuid"/> within <paramref name="distance"/> of
    /// <paramref name="location"/>, by <see cref="GetEntitiesInRange(VectorD, float)"/>'s measure: across for players,
    /// in every direction for the others.
    /// </summary>
    internal IEntity? FindEntityInRange(Guid uuid, VectorD location, float distance)
    {
        if (this.FindEntity(uuid) is not IEntity entity || float.IsNaN(distance) || distance < 0)
            return null;

        var difference = entity.Position - location;
        var squared = entity is IPlayer
            ? difference.X * difference.X + difference.Z * difference.Z
            : difference.MagnitudeSquared();
        return squared <= (double)distance * distance ? entity : null;
    }

    public IEnumerable<IEntity> GetNonPlayerEntitiesInRange(VectorD location, float distance) =>
        this.GetNonPlayerEntitiesInRange(location, distance, filter: null);

    private IEnumerable<IEntity> GetNonPlayerEntitiesInRange(VectorD location, float distance, Func<IEntity, bool>? filter)
    {
        if (!float.IsFinite(distance) || distance < 0f)
        {
            yield break;
        }

        var distanceSquared = (double)distance * distance;

        // Owner lookups use float.MaxValue: those look through every region rather than the chunks in range.
        if (distance >= Region.CubicRegionSize * 16)
        {
            foreach (var (_, region) in Regions)
            {
                foreach (var (_, entity) in region.Entities)
                {
                    if (entity.Type != EntityType.Player && (entity.Position - location).MagnitudeSquared() <= distanceSquared
                        && (filter is null || filter(entity)))
                    {
                        yield return entity;
                    }
                }
            }

            yield break;
        }

        // The entities in range, by entity id (see EntityGrid).
        foreach (var entity in this.EntityGrid.NonPlayersInRange(location, distance, filter))
            yield return entity;
    }

    public IEnumerable<IPlayer> GetPlayersInRange(VectorD location, float distance)
    {
        if (float.IsNaN(distance) || distance < 0f)
        {
            yield break;
        }

        if (distance == 0f)
        {
            foreach (var (_, player) in Players)
            {
                if (PlayerGrid.ReadPosition(player) == location)
                {
                    yield return player;
                }
            }
            yield break;
        }

        distance *= distance;

        // Keep the snapshot's order, but test each player's current position and identity immediately before
        // yielding, as the original array loop did. Column candidates refresh after movement while suspended.
        IPlayer[]? players;
        lock (this.playerGrid.MembershipGate)
            players = this.CurrentTickPlayers;

        if (players is not null)
        {
            foreach (var player in this.playerGrid.CandidatesInOrder(players, location, distance))
            {
                var difference = PlayerGrid.ReadPosition(player) - location;
                if (difference.X * difference.X + difference.Z * difference.Z <= distance
                    && this.Players.TryGetValue(player.Uuid, out var current) && ReferenceEquals(current, player))
                {
                    yield return player;
                }
            }
            yield break;
        }

        // Players is publicly mutable; outside a valid tick snapshot retain the original dictionary path.
        foreach (var (_, player) in Players)
        {
            var difference = PlayerGrid.ReadPosition(player) - location;
            if (difference.X * difference.X + difference.Z * difference.Z <= distance)
            {
                yield return player;
            }
        }
    }

    public IEnumerable<IPlayer> GetPlayersInChunkRange(Vector worldPosition) => this.PlayersWithChunk(worldPosition);

    public bool TryAddPlayer(IPlayer player)
    {
        lock (this.playerGrid.MembershipGate)
        {
            if (!Players.TryAdd(player.Uuid, player))
                return false;

            Interlocked.Increment(ref this.playerChanges);
            this.playersByArrival.Add(player);
            this.playerGrid.Add(player);
            return true;
        }
    }

    // Matches the instance, not just the UUID, so a stale reference can't remove a newer player with the same UUID.
    public bool TryRemovePlayer(IPlayer player)
    {
        lock (this.playerGrid.MembershipGate)
        {
            if (!Players.TryRemove(new KeyValuePair<Guid, IPlayer>(player.Uuid, player)))
                return false;

            Interlocked.Increment(ref this.playerChanges);
            this.playersByArrival.Remove(player);
            this.playerGrid.Remove(player);
            return true;
        }
    }

    /// <inheritdoc/>
    public async virtual Task DoWorldTickAsync()
    {
        ThrowIfMustNotWaitForGates(nameof(DoWorldTickAsync));

        TickStage = "waiting for simulation gate";
        await simulationGate.WaitAsync();
        try
        {
            this.SnapshotPlayers();

            // Set in this method, it flows into what the tick awaits but not back to the caller.
            tickingLevel.Value = new TickFlow(this, this.CurrentTickId);
            try
            {
                await TickLevelAsync();
            }
            catch
            {
                // A tick that fails, every tick perhaps, still sends the blocks changed so far and then the
                // acknowledgements that follow them, as the old immediate broadcasts did. If it failed before its block
                // events, there are none to wait for.
                this.FlushBlockChanges();
                throw;
            }
        }
        finally
        {
            Volatile.Write(ref this.simulationCurrent, false);
            Volatile.Write(ref this.tickPlayers, null);
            Volatile.Write(ref this.currentTickId, 0);
            simulationGate.Release();
        }
    }

    // The level tick the current flow runs in, and which of its ticks: see InsideTick.
    private static readonly AsyncLocal<TickFlow?> tickingLevel = new();

    private sealed record TickFlow(AbstractLevel Level, long TickId);

    /// <summary>
    /// Whether the current flow runs in a level's tick that is still under way: the tick itself, or work it started
    /// that hasn't outlived it.
    /// </summary>
    /// <remarks>
    /// A level's tick must never wait for a level's simulation gate: its own is held, and another level's may be held by
    /// that level's tick, which could be waiting for this one's as levels tick in parallel.
    /// </remarks>
    internal static bool InsideTick =>
        tickingLevel.Value is TickFlow flow && flow.Level.CurrentTickId == flow.TickId;

    /// <summary>
    /// Whether the current flow must not wait for a level's simulation gate or a player's tick gate: it runs in a level's
    /// tick, or holds a player's tick gate (in their tick, a grant or a save).
    /// </summary>
    /// <remarks>
    /// The gates are taken in one order: a level's simulation gate, then a player's tick gate, as a level's tick ticks
    /// its players. A flow holding a player's tick gate that waited for a simulation gate could wait for a level's tick
    /// waiting for that player, and one inside a level's tick could wait for another level's tick waiting for it. Code
    /// that waits for the gates (saves, ticks, generation) checks this first, and so do the public APIs that do.
    /// </remarks>
    internal static bool MustNotWaitForGates => InsideTick || PlayerBase.TickingPlayer is not null;

    /// <summary>
    /// Throws when the current flow mustn't wait for the gates (see <see cref="MustNotWaitForGates"/>): for what can't
    /// run later in the background, like a tick.
    /// </summary>
    /// <param name="operation">What was called, for the exception's message.</param>
    /// <exception cref="InvalidOperationException">The current flow is inside a level's or a player's tick.</exception>
    internal static void ThrowIfMustNotWaitForGates(string operation)
    {
        if (MustNotWaitForGates)
        {
            throw new InvalidOperationException(
                $"{operation} can't be called from inside a level's tick or a player's tick, grant or save, as it would " +
                "wait for a tick that may be waiting for it. Plugins should do it outside ticks: from a scheduled " +
                "task or a command, say.");
        }
    }


    /// <summary>
    /// Runs the entity actions queued so far, populating complete chunks among them, then spawns the entities complete
    /// chunks keep pending: the tick's entity work, which pregeneration does too before unloading the chunks it's done
    /// with. Called under the simulation gate.
    /// </summary>
    /// <param name="timings">The tick's timings, which time the actions apart from the spawns; none outside a tick.</param>
    /// <summary>Runs the entity actions queued so far, as the level's tick does.</summary>
    internal Task RunQueuedEntityActionsAsync() => this.RunEntityActionsAsync();

    private async Task RunEntityActionsAsync(TickTimings? timings = null)
    {
        var simulationCount = simulationActions.Count;
        for (var index = 0; index < simulationCount && simulationActions.TryDequeue(out var simulation); index++)
            await simulation();

        var actionCount = entityActions.Count;
        for (var index = 0; index < actionCount && entityActions.TryDequeue(out var action); index++)
        {
            TickStage = $"entity action {index + 1}/{actionCount}";
            await action();
        }
        timings?.Lap("entity actions");

        // Deferred unloads keep old-generation state first; a rebound type can respawn it in this same tick.
        this.SpawnPendingEntities();
    }

    private async Task TickLevelAsync()
    {
        TickStage = "starting";
        if (LevelData is null)
            return;
        var timings = new TickTimings(this.entityTypeTimes);

        // The world's clocks ticked before its levels (see World.TickClocks).
        LevelData.RainTime -= this.Configuration.TimeTickSpeedMultiplier;

        // Like vanilla's ServerLevel, clients get the time every second, so their clocks don't drift from the server's.
        if (++this.timeSyncTicks % 20 == 0)
            this.BroadcastTime();

        this.AgePortalTickets();

        // Vanilla's ContainerOpenersCounter counts a player as their menu opens or closes, so before a recheck due in
        // this tick, which would otherwise see the closed menu first and close the chest with no player behind it.
        this.PublishCopperChestTransitions();

        // Like vanilla, block ticks and then fluid ticks run before entities tick.
        TickStage = "block and fluid ticks";
        this.Fluids.Tick();
        timings.Lap("fluids");

        await this.Portals.TickAsync();
        timings.Lap("portals");

        foreach (var region in Regions.Values.OfType<Region>())
            region.TickInhabitedTime(this);

        await this.RunEntityActionsAsync(timings);

        timings.Lap("pending spawns");
        await TickEndFightAsync();
        timings.Lap("end fight");

        TickStage = "natural spawning";
        (mobSpawner ??= new MobSpawner(this)).Tick();
        timings.Lap("natural spawning");

        // Like vanilla's chunk ticks, with natural spawning and before entities.
        TickStage = "random ticks";
        this.Lighting.Flush(LightBorderBudget);
        timings.Lap("lighting");
        this.TickRandomBlocks();
        this.Pois.SettleDistances();
        timings.Lap("random ticks");

        // Like vanilla's chunk broadcast, which ends its chunk ticks: the blocks changed since the last one, before
        // block events, so the events' changes go out in the next tick's.
        TickStage = "sending block changes";
        this.blockChanges.Flush();
        timings.Lap("block changes");

        // Like ServerLevel's block-event phase, after chunk ticks and before entity ticks.
        await this.ProcessBlockEventsAsync();
        timings.Lap("block events");

        // Vanilla acknowledges predictions from its connection tick, after the levels' ticks: a client sees the tick's
        // block events before the acknowledgement, while the block it predicted still stands in for the server's.
        this.blockChanges.SendAcknowledgements();

        // Random ticks and block events can change collision after the queued entity-action phase.
        await this.UpdateNavigations();

        foreach (var entity in this.SnapshotEntities())
        {
            if (!this.TicksWithVehicle(entity))
                await this.TickWithRidersAsync(entity, timings);
        }
        timings.Lap("entities");

        TickStage = "sleeping";
        await TickSleepingAsync();

        await TickRaidsAsync();
        await TickMobGameEventsAsync();
        await TickMobEggsAsync();
        timings.Lap("raids, game events, eggs");

        TickStage = "block entities";
        await TickBlockEntitiesAsync();
        timings.Lap("block entities");

        TickStage = "moving entities between regions";
        foreach (var region in Regions.Values.OfType<Region>())
            region.MoveEntitiesToTheirRegions();
        timings.Lap("region moves");

        TickStage = "runtime light";
        foreach (var packet in this.Lighting.TakeUpdates(LightBorderBudget))
        {
            var location = new Vector(packet.Chunk.X << 4, 0, packet.Chunk.Z << 4);
            this.PacketBroadcaster.BroadcastTo(packet, this.PlayersInRange(location));
        }

        // A player's tracking reads the level and writes only their own tracking and connection, so players are tracked
        // in parallel: one after another, with many players, it took a good part of the tick. A player another level's
        // tick moved away meanwhile is left to that level (see Player.SynchronizeTrackedEntitiesAsync).
        TickStage = "tracking";
        var trackedPlayers = this.Players.Values.ToArray();
        await Parallel.ForEachAsync(
            trackedPlayers,
            (player, _) => player.SynchronizeTrackedEntitiesAsync(this));
        foreach (var player in trackedPlayers)
            player.SynchronizeOwnState();
        timings.Lap("light and tracking");

        TickStage = "saving changed chunks";
        await this.SaveChunksEagerlyAsync(timings.Elapsed);
        timings.Lap("eager saves");

        TickStage = "idle";
        timings.RecordTo(this.TickTimes);
        timings.ReportIfSlow(this.Logger, DimensionName);
    }

    /// <summary>
    /// Whether <paramref name="entity"/> has no turn of its own in the level's tick because it rides something that's
    /// still in the level, whose tick it follows. One that rides something gone from the level gets off. A riding player
    /// keeps its own turn, however it gets on or off meanwhile.
    /// </summary>
    internal bool TicksWithVehicle(IEntity entity)
    {
        if (entity is not Entity { Vehicle: Entity vehicle } rider)
            return false;

        if (!this.Holds(vehicle))
        {
            // One that left for another level with its vehicle is that level's, and still rides there. A player stays
            // where it sat, as when its mob is removed: there's nothing left to be set down on.
            if (this.Holds(rider))
                rider.LeaveVehicle(setDown: rider is not IPlayer);

            return false;
        }

        return entity is not IPlayer;
    }

    /// <summary>
    /// Ticks <paramref name="entity"/> and then everything that rides it by then, each followed by its own riders, as
    /// vanilla's level does. So one that boards an entity later in the tick's order ticks again with it. Riders of an
    /// entity that doesn't tick don't tick either. Players that ride it have their own turn, and their riders with them.
    /// </summary>
    internal ValueTask TickWithRidersAsync(Entity entity) => this.TickWithRidersAsync(entity, timings: null);

    private async ValueTask TickWithRidersAsync(IEntity entity, TickTimings? timings, bool isRideTick = false)
    {
        var hasTicked = await this.TickEntityAsync(entity, timings, isRideTick);
        if (!hasTicked || entity is not Entity vehicle)
            return;

        foreach (var rider in vehicle.Passengers)
        {
            // Its riders went with one that left for another level, which ticks them from now on.
            if (vehicle.Level != this)
                return;

            // One that got off, or changed mounts, since its vehicle ticked has its turn elsewhere.
            if (!ReferenceEquals(rider.Vehicle, vehicle) || rider is IPlayer)
                continue;

            if (this.Holds(rider))
                await this.TickWithRidersAsync(rider, timings, isRideTick: true);
            else if (rider.Level == this)
                rider.LeaveVehicle();
        }
    }

    // Vanilla's entity ticking range, which Obsidian asks for only what these are.
    private bool IsInTickingRange(IEntity entity) =>
        entity is not (Mob { HasAi: true } or ItemEntity or ExperienceOrb) || this.IsMobTicking(entity.Position);

    /// <summary>Whether <paramref name="entity"/> itself is in the level.</summary>
    internal bool Holds(Entity entity) => ReferenceEquals(this.FindEntity(entity.Uuid), entity);

    // A player its vehicle carried over a region's border is listed in the new region only as the tick ends, so what
    // rides is looked up in the level.
    private bool IsResident(IEntity entity) => entity is Entity { Vehicle: not null } rider
        ? this.Holds(rider)
        : this.GetRegionForLocation(entity.Position)?.Entities.ContainsKey(entity.EntityId) == true;

    // Returns whether the level may tick the entity now.
    private async ValueTask<bool> TickEntityAsync(IEntity entity, TickTimings? timings, bool isRideTick)
    {
        if (!this.IsInTickingRange(entity))
            return false;

        // Not while travel still moves it or another level's tick of it is under way (see Entity.TryClaimTick).
        var claimed = entity as Entity;
        if (claimed is not null && !claimed.TryClaimTick(this))
            return false;

        try
        {
            if (!this.IsResident(entity))
                return false;

            this.tickingEntity = entity;

            // Vanilla's setOldPosAndRot before the tick; a player's client moves them before it instead.
            if (entity is Entity starting && entity is not IPlayer)
                starting.TickStartPosition = starting.Position;

            claimed?.TickBoardingCooldown();
            if (claimed is not null)
                claimed.IsBackInSeat = false;

            await entity.TickAsync();

            // Like vanilla's entity movement, the blocks it touches react now, before the next entity ticks; as in
            // vanilla, only where entities tick (players everywhere), and not once its tick removed it (an arrow
            // despawning, a projectile breaking: removal takes it out of the level's grid) or moved it to another
            // level.
            if (entity is Entity toucher
                && entity.Level == this
                && (entity is IPlayer || toucher.Grid == this.EntityGrid && this.IsMobTicking(entity.Position)))
            {
                await this.EntityContacts.TouchAsync(toucher);
            }
            else if (claimed is not null && entity.Level == this && claimed.Grid == this.EntityGrid)
            {
                this.EntityContacts.HeldMovementEvent(claimed);
            }

            if (entity is PlayerBase moved)
                moved.TickStartPosition = moved.Position;

            if (entity is Entity concrete && entity is not IPlayer && entity.Level == this)
                await concrete.TickEntityPortalAsync();

            // Vanilla's rideTick ends in the seat. A mob has taken it already, unless its tick ended early.
            if (isRideTick && claimed is { IsBackInSeat: false } && entity.Level == this)
                claimed.ReturnToSeat();

            timings?.LapEntity(entity.GetType());
            return true;
        }
        finally
        {
            claimed?.ReleaseTick(this);
        }
    }

    /// <summary>
    /// Where a level tick's time went, logged when the tick runs past its 50 ms budget so lag can be traced to a stage
    /// or an entity type.
    /// </summary>
    private sealed class TickTimings
    {
        private const double BudgetMs = 50;
        private readonly long start = Stopwatch.GetTimestamp();
        private long lap = Stopwatch.GetTimestamp();
        private long entityLap;
        private readonly List<(string Stage, double Ms)> stages = [];
        private readonly Dictionary<Type, (double Ms, int Count)> entityTypes;

        /// <param name="entityTypes">
        /// The level's per-type entity times, reused tick after tick so timing every entity doesn't allocate.
        /// </param>
        public TickTimings(Dictionary<Type, (double Ms, int Count)> entityTypes)
        {
            this.entityTypes = entityTypes;
            entityTypes.Clear();
        }

        public void Lap(string stage)
        {
            var now = Stopwatch.GetTimestamp();
            stages.Add((stage, Stopwatch.GetElapsedTime(lap, now).TotalMilliseconds));
            lap = entityLap = now;
        }

        public void LapEntity(Type type)
        {
            var now = Stopwatch.GetTimestamp();
            if (entityLap == 0)
                entityLap = lap;
            ref var times = ref CollectionsMarshal.GetValueRefOrAddDefault(entityTypes, type, out _);
            times = (times.Ms + Stopwatch.GetElapsedTime(entityLap, now).TotalMilliseconds, times.Count + 1);
            entityLap = now;
        }

        // How long the tick has taken so far.
        public TimeSpan Elapsed => Stopwatch.GetElapsedTime(start);

        public void RecordTo(TimingWindow window) => window.Record(Stopwatch.GetElapsedTime(start).TotalMilliseconds, stages);

        public void ReportIfSlow(ILogger logger, string level)
        {
            var total = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (total <= BudgetMs || !logger.IsEnabled(LogLevel.Debug))
                return;
            var slowest = string.Join(", ", stages.Where(item => item.Ms >= 1).OrderByDescending(item => item.Ms)
                .Select(item => $"{item.Stage} {item.Ms:0.#}ms"));
            var types = string.Join(", ", entityTypes.OrderByDescending(item => item.Value.Ms).Take(5)
                .Select(item => $"{item.Key.Name} x{item.Value.Count} {item.Value.Ms:0.#}ms"));
            logger.LogDebug("Slow tick in {Level}: {Total:0.#}ms ({Stages}). Top entity types: {Types}",
                level, total, slowest, types.Length == 0 ? "none" : types);
        }
    }

    // How long a tick spends reconciling light along newly loaded chunks' borders; the rest waits for later ticks.
    private static readonly TimeSpan LightBorderBudget = TimeSpan.FromMilliseconds(10);

    // The stage the level's tick is at, for the stuck tick warning. The entity being ticked is kept rather than
    // described up front, since this changes for every entity on every tick and is rarely read.
    internal string TickStage
    {
        get => this.tickingEntity is IEntity entity ? $"entity {entity.EntityId} ({entity.GetType().Name})" : this.tickStage;
        private set
        {
            this.tickStage = value;
            this.tickingEntity = null;
        }
    }

    private string tickStage = "not started";
    private IEntity? tickingEntity;

    // Reused by every tick's entity snapshot; ticks of a level never overlap (see simulationGate).
    private readonly List<IEntity> entitySnapshot = [];
    private readonly HashSet<int> entitySnapshotIds = [];

    /// <summary>
    /// The level's entities in entity id order, each once, even while crossing a region boundary. Taken once per tick,
    /// so entities spawned after it wait for the next tick, unless they get on one that still ticks (see
    /// <see cref="TickWithRidersAsync(Entity)"/>). Valid until the next call.
    /// </summary>
    internal List<IEntity> SnapshotEntities()
    {
        this.entitySnapshot.Clear();
        this.entitySnapshotIds.Clear();
        foreach (var (_, region) in this.Regions)
        {
            foreach (var (_, entity) in region.Entities)
            {
                if (this.entitySnapshotIds.Add(entity.EntityId))
                    this.entitySnapshot.Add(entity);
            }
        }

        this.entitySnapshot.Sort(static (left, right) => left.EntityId.CompareTo(right.EntityId));
        return this.entitySnapshot;
    }

    internal bool SavingEntities { get; private set; }

    /// <summary>
    /// Sends a chunk's light to the players that have the chunk, after it changed.
    /// </summary>
    internal void SendLightUpdate(IChunk chunk)
    {
        this.Lighting.QueueChunkUpdate(chunk);
    }

    /// <summary>
    /// Queues a complete chunk's pending entities (<see cref="Chunk.PendingEntities"/>) to spawn on the next tick, like
    /// vanilla when a proto chunk becomes a level chunk or an entity chunk is loaded.
    /// </summary>
    internal void QueueEntitySpawn(Chunk chunk)
    {
        this.entitySpawns.Enqueue(chunk);
    }

    /// <remarks>
    /// Pending entities are loaded like saved ones (see <see cref="EntityNbt.Load"/>), so generated entities get the saved
    /// fields Obsidian's entities model, and keep the others for when they're saved.
    /// </remarks>
    private void SpawnPendingEntities()
    {
        while (this.entitySpawns.TryDequeue(out var chunk))
        {
            // Under the chunk's entity lock, so a save of the chunk finds each entity either pending or spawned.
            using (chunk.EntityLock.EnterScope())
            {
                // An unloaded chunk saved its pending entities; they spawn when it's loaded again.
                if (chunk.EntitiesUnloaded)
                    continue;

                RegisterChunkMusic(chunk);
                RegisterMobEggs(chunk);

                foreach (var pending in chunk.PendingEntities)
                {
                    var tag = EntityNbt.ToNbt(pending);
                    if (EntityNbt.Load(tag, this) is not Entity entity)
                    {
                        chunk.UnspawnableEntities.Add(tag);
                    }
                    else if ((entity is not Mob { HasAi: true, Alive: false } || entity is EnderDragon) &&
                        this.FindEntity(entity.Uuid) is null)
                    {
                        // One whose plugin type started unloading since it was loaded stays as saved.
                        if (!this.TrySpawnEntity(entity, hostOwned: true))
                            chunk.UnspawnableEntities.Add(tag);
                    }
                }

                chunk.PendingEntities.Clear();
            }
        }
    }

    public IRegion LoadRegionByChunk(int chunkX, int chunkZ)
    {
        int regionX = chunkX >> Region.CubicRegionSizeShift, regionZ = chunkZ >> Region.CubicRegionSizeShift;
        return LoadRegion(regionX, regionZ);
    }

    public IRegion LoadRegion(int regionX, int regionZ)
    {
        long value = NumericsHelper.IntsToLong(regionX, regionZ);

        if (Regions.TryGetValue(value, out var region))
            return region;

        using (regionLock.EnterScope())
        {
            if (Regions.TryGetValue(value, out region))
                return region;

            // A region removed at this position may still be writing its final saves into the files.
            var predecessor = this.closingRegions.GetValueOrDefault(value);
            region = new Region(regionX, regionZ, FolderPath, this.RegionFolderName, minY: this.MinY, height: this.Height,
                predecessor: predecessor)
            {
                Logger = this.Logger,
                PendingWrites = this.PendingWrites,
                LockChunk = this.Generator.LockChunkAsync,
                FluidTickLock = this.Fluids.TickLock,
                EntityTransfers = this.TransferLock,
                FlushLight = this.Lighting.Flush,
                LightLoaded = this.TrackPublishedChunk,
                LightUnloaded = this.Lighting.Untrack,
                BlockAccessUnloaded = this.Fluids.Untrack,
                BlockAccessRestored = this.Fluids.RestoreTracking,
                BlockEntityUnloaded = this.OnBlockEntityUnloaded,
                EntitiesLoaded = this.QueueEntitySpawn,
                SaveStructureStarts = this.Generator is IStructureStartStorage storage ? storage.SaveStructureStarts : null,
                StructureChunkLoaded = this.Generator is IStructureStartStorage loading
                    ? loading.TrackStructureChunk
                    : null,
                // Raised for every chunk that leaves the region, which random ticks need as well as structures.
                StructureChunkUnloaded = this.OnChunkUnloaded
            };

            if (this.Regions.TryAdd(value, region))
            {
                Interlocked.Increment(ref this.regionsVersion);
                _ = region.InitAsync();
            }
            else
            {
                // Another thread added the region first; discard our copy and return existing
                region = Regions[value]!;
            }

            return region;
        }
    }

    /// <summary>
    /// Whether the server paused chunk management (see <see cref="WorldManager.PauseChunkManagementAsync"/>): the
    /// generation jobs running finish, but don't start the queued ones, and pregeneration waits for the resume.
    /// </summary>
    /// <remarks>
    /// Set under the lock jobs are taken with (see <see cref="TryTakeNearestJob"/> and
    /// <see cref="TakePregenerationJobAsync"/>), which check it again: once the pause is set, no job starts, not even
    /// from a finishing job that passed <see cref="StartQueuedJobs"/>' check.
    /// </remarks>
    internal bool ChunkManagementPaused
    {
        get => Volatile.Read(ref this.chunkManagementPaused);
        set
        {
            lock (this.waitingJobs)
            {
                Volatile.Write(ref this.chunkManagementPaused, value);
                if (value)
                {
                    this.chunkManagementResumed ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
                }
                else
                {
                    this.chunkManagementResumed?.TrySetResult();
                    this.chunkManagementResumed = null;
                }
            }
        }
    }

    private bool chunkManagementPaused;

    // Set while chunk management is paused, and completed as it resumes, for pregeneration to wait on. Guarded by
    // waitingJobs.
    private TaskCompletionSource? chunkManagementResumed;

    /// <summary>
    /// Unloads the chunks no one needs, then loads and starts generating those asked for: the world manager's loop.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// Called from inside a level's tick, or a player's tick, grant or save: it waits for the level to be between ticks.
    /// </exception>
    public async Task ManageChunksAsync()
    {
        ThrowIfMustNotWaitForGates(nameof(ManageChunksAsync));

        if (LevelData.GameTime > 0 && LevelData.GameTime % (20 * 30) == 0)
        {
            var chunksToKeep = new List<long>();
            Players.Values.ForEach(p =>
            {
                chunksToKeep.AddRange(p.LoadedChunks.ToArray());
            });

            foreach (var chunk in LoadedChunks.Except(chunksToKeep).Except(this.spawnChunks))
            {
                await this.UnloadManagedChunkAsync(chunk);
            }
        }

        if (Interlocked.Exchange(ref this.generationFailure, null) is Exception failure)
            ExceptionDispatchInfo.Throw(failure);

        await this.LoadTicketChunksAsync();
        this.StartQueuedJobs();
    }

    /// <summary>
    /// Starts queued chunks on free slots without waiting for them, so a slow chunk never holds up the others or the tick.
    /// Each job starts the next when it finishes, so free slots don't wait for the next tick.
    /// </summary>
    private void StartQueuedJobs()
    {
        // Disposal takes every slot as jobs finish, which new jobs would keep it from. While chunk management is
        // paused, a job that finishes doesn't start the next.
        while (Volatile.Read(ref this.disposed) == 0
            && !this.ChunkManagementPaused
            && this.generationSlots.Wait(0))
        {
            if (!this.TryTakeNearestJob(out var job))
            {
                this.generationSlots.Release();
                return;
            }

            // Started apart, so a job that finishes at once doesn't start the next one inside it, or run on the tick.
            _ = this.RunGenerationJob(() => this.GenerateQueuedChunkAsync(job, startNext: true));
        }
    }

    /// <summary>
    /// Starts the queued chunks on free generation slots now, for code waiting for chunks it asked for (travel loading
    /// its destination, see <see cref="Portals.PortalArea"/>), rather than at the next <see cref="ManageChunksAsync"/>.
    /// Call it while waiting; it doesn't wait itself.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A wait inside one of the level's ticks holds its simulation gate, which chunk management waits for before it
    /// unloads a chunk, and so before it starts queued chunks. Left to chunk management, the tick would wait for
    /// generation, generation for chunk management, and chunk management for the tick. Vanilla's server thread runs
    /// chunk tasks itself while it waits for a chunk; here the waiter starts the generation it waits for.
    /// </para>
    /// <para>
    /// Generation never needed the gate: jobs already run alongside ticks, each starting the next as it finishes. A
    /// pause still stops them (see <see cref="ChunkManagementPaused"/>), and none start while the level pregenerates,
    /// which takes the queued chunks itself and generates those asked for meanwhile too.
    /// </para>
    /// </remarks>
    internal void StartGenerationForWaiter()
    {
        if (Volatile.Read(ref this.pregenerating))
            return;

        this.StartQueuedJobs();
    }

    /// <summary>
    /// Runs a generation job: the Mojang generator's on the generation threads (see <see cref="Generators.GenerationThreads"/>),
    /// so generating never takes the thread pool from the network and the ticks. Plugins' level generators run on the
    /// thread pool, as they always have: their code may block waiting for asynchronous work, whose continuations would
    /// wait for the generation thread it blocks.
    /// </summary>
    private Task RunGenerationJob(Func<Task> job) =>
        this.Generator is MojangGenerator ? Generators.GenerationThreads.Run(job) : Task.Run(job);

    /// <summary>
    /// Takes the queued chunk nearest to a player, or the oldest one when no player is in the level. Takes none while
    /// chunk management is paused (see <see cref="ChunkManagementPaused"/>).
    /// </summary>
    private bool TryTakeNearestJob(out long job)
    {
        lock (this.chunkTicketLock)
        lock (this.waitingJobs)
        {
            if (this.ChunkManagementPaused)
            {
                job = 0;
                return false;
            }

            this.DiscardUnneededGeneration(moveToWaiting: true);

            if (this.waitingJobs.Count == 0)
            {
                job = 0;
                return false;
            }

            this.playerChunks.Clear();
            foreach (var player in this.Players.Values)
                this.playerChunks.Add(player.Position.ToChunkCoord());

            // The first of the nearest, so chunks at the same distance go in the order they were asked for.
            var nearest = 0;
            if (this.playerChunks.Count > 0)
            {
                var nearestDistance = long.MaxValue;
                for (var i = 0; i < this.waitingJobs.Count; i++)
                {
                    NumericsHelper.LongToInts(this.waitingJobs[i], out var x, out var z);
                    foreach (var (playerX, playerZ) in this.playerChunks)
                    {
                        long dx = x - playerX, dz = z - playerZ;
                        var distance = dx * dx + dz * dz;
                        if (distance < nearestDistance)
                            (nearest, nearestDistance) = (i, distance);
                    }
                }
            }

            job = this.waitingJobs[nearest];
            this.waitingJobs.RemoveAt(nearest);
            this.queuedChunks[job] = GenerationDemand.Running;
            return true;
        }
    }

    private void QueueGeneration(long packedXZ, bool ticketOnly = false)
    {
        lock (this.chunkTicketLock)
        lock (this.waitingJobs)
        {
            // An asynchronous ticket load may return after its last handle was released.
            if (ticketOnly && !this.IsTicketLoaded(packedXZ))
                return;

            this.QueueGenerationLocked(packedXZ, ticketOnly ? GenerationDemand.Ticket : GenerationDemand.Retained);
        }
    }

    // Called under chunkTicketLock and waitingJobs. A request kept regardless of tickets and views replaces one that
    // isn't.
    private void QueueGenerationLocked(long packedXZ, GenerationDemand demand)
    {
        if (this.queuedChunks.TryAdd(packedXZ, demand))
        {
            this.ChunksToGen.Enqueue(packedXZ);
        }
        else if (demand == GenerationDemand.Retained
            && this.queuedChunks.TryGetValue(packedXZ, out var existing)
            && existing is GenerationDemand.Ticket or GenerationDemand.Player)
        {
            this.queuedChunks[packedXZ] = GenerationDemand.Retained;
        }
    }

    /// <summary>
    /// Queues the chunks a player's view needs that aren't complete in memory, to be loaded or generated nearest to a
    /// player first, until no player's view has them (see <see cref="Entities.Player.WantsChunk"/>).
    /// </summary>
    internal void RequestChunks(IEnumerable<long> chunks)
    {
        lock (this.chunkTicketLock)
        lock (this.waitingJobs)
        {
            foreach (var chunk in chunks)
            {
                NumericsHelper.LongToInts(chunk, out var x, out var z);
                if (this.GetLoadedChunk(x, z) is null)
                    this.QueueGenerationLocked(chunk, GenerationDemand.Player);
            }
        }
    }

    /// <summary>
    /// The chunk at (<paramref name="chunkX"/>, <paramref name="chunkZ"/>) if it's in memory and complete, without
    /// loading or generating it: what a player's view sends (see <see cref="RequestChunks"/>).
    /// </summary>
    internal IChunk? GetReadyChunk(int chunkX, int chunkZ)
    {
        if (this.GetLoadedChunk(chunkX, chunkZ) is not IChunk chunk)
            return null;

        // Like GetChunkAsync finding a complete chunk.
        this.LoadedChunks.Add(NumericsHelper.IntsToLong(chunkX, chunkZ));
        this.Fluids.Track(chunk);

        // Its points of interest are read ahead of their first use. A failure is logged there.
        if (!this.Pois.HasCompared(chunk))
            _ = this.Pois.LoadAsync(chunkX, chunkZ).AsTask();

        return chunk;
    }

    private void PinGenerationArea(int chunkX, int chunkZ, int delta)
    {
        for (var dx = -2; dx <= 2; dx++)
        {
            for (var dz = -2; dz <= 2; dz++)
            {
                var key = NumericsHelper.IntsToLong(chunkX + dx, chunkZ + dz);
                if (this.generationPins.AddOrUpdate(key, delta, (_, count) => count + delta) == 0)
                    this.generationPins.TryRemove(KeyValuePair.Create(key, 0));
            }
        }
    }

    /// <summary>
    /// Generates a dequeued chunk on one of the generation slots, which it releases when done. Failures are kept for the
    /// next <see cref="ManageChunksAsync"/> to rethrow.
    /// </summary>
    /// <param name="startNext">Whether the next queued chunk starts once this one is done (see <see cref="StartQueuedJobs"/>).</param>
    private async Task GenerateQueuedChunkAsync(long job, bool startNext = false)
    {
        NumericsHelper.LongToInts(job, out var jobX, out var jobZ);
        this.PinGenerationArea(jobX, jobZ, 1);
        try
        {
            var region = this.GetRegionForChunk(jobX, jobZ) ?? this.LoadRegionByChunk(jobX, jobZ);

            var (x, z) = (NumericsHelper.Modulo(jobX, Region.CubicRegionSize), NumericsHelper.Modulo(jobZ, Region.CubicRegionSize));

            // Read before the chunk can be seen, so nothing finds a stored chunk without its saved points of interest.
            // Its blocks are compared with them below, or by whatever uses them first.
            await this.Pois.LoadAsync(jobX, jobZ);

            var c = await region.GetOrAddChunkAsync(x, z,
                () => new Chunk(jobX, jobZ, this.MinY, this.Height, ChunkGenStage.structure_starts));
            var populate = !c.IsGenerated;
            if (populate)
            {
                c = await this.Generator.GenerateChunkAsync(jobX, jobZ, c);
            }
            region.SetChunk(c);

            // Like GetChunkAsync finding a complete chunk: one loaded from disk ticks from now on, whether or not a
            // player was sent it yet.
            this.Fluids.Track(c);
            if (!populate && !this.Pois.HasCompared(c))
                await this.Pois.LoadAsync(jobX, jobZ);

            // Mojang generation queues population at completion, including chunks generated by the spawn search.
            if (populate && c.IsGenerated && this.Generator is not MojangGenerator)
                QueueChunkPopulation(c);
        }
        catch (Exception ex)
        {
            Interlocked.CompareExchange(ref this.generationFailure, ex, null);
        }
        finally
        {
            this.PinGenerationArea(jobX, jobZ, -1);
            this.queuedChunks.TryRemove(job, out _);
            Interlocked.Increment(ref this.jobsSinceFlush);
            this.generationSlots.Release();

            if (startNext)
                this.StartQueuedJobs();
        }
    }

    /// <remarks>
    /// Takes in the changes block entities announced since the last tick first (see
    /// <see cref="TakeBlockEntityChanges"/>), like the tick's end does, so that one changed between ticks (by plugin
    /// code off the tick, a command or a test) is saved with its own data as it is now, like its items.
    /// </remarks>
    public Task FlushRegionsAsync()
    {
        ThrowIfMustNotWaitForGates(nameof(FlushRegionsAsync));
        return this.IsDisposed ? Task.CompletedTask : this.FlushLevelRegionsAsync();
    }

    /// <summary>
    /// Saves the level's regions: what <see cref="FlushRegionsAsync"/> runs.
    /// </summary>
    protected virtual Task FlushLevelRegionsAsync() => this.FlushOwnRegionsAsync();

    // The level's own flush, which disposal runs without the overrides that flush other levels too.
    private async Task FlushOwnRegionsAsync()
    {
        await this.unloadGate.WaitAsync();
        try
        {
            await this.FlushOwnRegionsCoreAsync();
        }
        finally
        {
            this.unloadGate.Release();
        }
    }

    private async Task FlushOwnRegionsCoreAsync()
    {
        Region[] written = [];
        Task<Exception?>[] saves = [];
        var poiSave = Task.CompletedTask;
        var failures = new List<Exception>();
        var jobsBeforeFlush = 0;
        try
        {
            await this.RetryFailedUnloadWritesAsync(failures);

            await this.EnterGateAfterEagerSavesAsync();
            try
            {
                // A traveller no level could place or keep yet isn't in this save: reported, and retried until it is.
                if (this.RetryUnplaced() is var unplacedLeft and > 0)
                    Log.TravellersNotSaved(this.Logger, unplacedLeft, this.Name);

                this.TakeBlockEntityChanges();

                jobsBeforeFlush = Interlocked.Exchange(ref this.jobsSinceFlush, 0);
                SavingEntities = true;
                var regions = Regions.Values.ToArray();
                written = [.. regions.OfType<Region>()];
                saves = new Task<Exception?>[regions.Length];
                var snapshots = new Task[regions.Length];
                for (var index = 0; index < regions.Length; index++)
                    (saves[index], snapshots[index]) = StartRegionSave(regions[index]);

                // The level waits only while the regions snapshot their chunks, all of them at the same point between
                // two ticks; compressing and writing them goes on while it ticks, as vanilla's IO workers do.
                await Task.WhenAll(snapshots);

                // Points of interest change without their chunk or its entities, so they're saved by their own marks.
                poiSave = this.Pois.SaveAsync();
                try
                {
                    this.SavePluginData();
                }
                catch (Exception failure)
                {
                    failures.Add(failure);
                }
            }
            finally
            {
                SavingEntities = false;
                simulationGate.Release();
            }

            failures.AddRange((await Task.WhenAll(saves)).OfType<Exception>());
            try
            {
                await poiSave;
            }
            catch (Exception failure)
            {
                failures.Add(failure);
            }
        }
        catch
        {
            Interlocked.Add(ref this.jobsSinceFlush, Math.Max(1, jobsBeforeFlush));
            // What was written still reaches the disk when another region or the plugin data fails; that failure is
            // the one reported.
            await SyncToDiskAsync(written).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            throw;
        }

        // The files reach the disk while the level ticks too; the flush still ends once they have.
        var syncs = written.Select(region => CaptureRegionSaveFailureAsync(region, region.SyncToDiskAsync));
        failures.AddRange((await Task.WhenAll(syncs)).OfType<Exception>());
        if (failures.Count != 0)
        {
            // Preserve jobs completed during this save too. A failed save with no jobs must still be retried on
            // shutdown, since ordinary edits may have made chunks dirty after the last generation job finished.
            Interlocked.Add(ref this.jobsSinceFlush, Math.Max(1, jobsBeforeFlush));
            throw new AggregateException($"Could not save every region of level '{this.Name}'.", failures);
        }
    }

    // Starts saving a region's changes, and returns the save with what the level waits for before ticking again:
    // Obsidian's regions take their snapshots first, while another kind of region writes its changes whole.
    private static (Task<Exception?> Save, Task Snapshots) StartRegionSave(IRegion region)
    {
        if (region is not Region concrete)
        {
            var whole = CaptureRegionSaveFailureAsync(region, () => region.FlushAsync());
            return (whole, whole);
        }

        var taken = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var save = CaptureRegionSaveFailureAsync(region, () => concrete.WriteChangesAsync(taken));
        return (save, taken.Task);
    }

    private static async Task<Exception?> CaptureRegionSaveFailureAsync(IRegion region, Func<Task> save)
    {
        try
        {
            await save();
            return null;
        }
        catch (Exception failure)
        {
            return new InvalidOperationException($"Could not save region ({region.X}, {region.Z}).", failure);
        }
    }

    private static Task SyncToDiskAsync(Region[] regions) => Task.WhenAll(regions.Select(region => region.SyncToDiskAsync()));

    /// <summary>
    /// Spawns a falling block entity of the given block state, centered on the block at the position.
    /// </summary>
    public IEntity SpawnFallingBlock(VectorD position, IBlock block)
    {
        position.X += 0.5f;
        position.Z += 0.5f;

        FallingBlock entity = new(position)
        {
            Type = EntityType.FallingBlock,
            EntityId = Server.GetNextEntityId(),
            Level = this,
            Block = block,
        };

        entity.SpawnEntity(null, entity.Block.GetHashCode());

        TryAddEntity(entity);

        return entity;
    }

    public ValueTask<IBlockEntity?> GetBlockEntityAsync(Vector blockPosition) =>
        GetBlockEntityAsync(blockPosition.X, blockPosition.Y, blockPosition.Z);

    public async ValueTask<IBlockEntity?> GetBlockEntityAsync(int x, int y, int z)
    {
        var c = await GetChunkAsync(x.ToChunkCoord(), z.ToChunkCoord(), false);
        var blockEntity = c?.GetBlockEntity(x, y, z);

        this.AttachBlockEntity(blockEntity);

        return blockEntity;
    }

    public ValueTask SetBlockEntity(Vector blockPosition, IBlockEntity tileEntityData) =>
        SetBlockEntity(blockPosition.X, blockPosition.Y, blockPosition.Z, tileEntityData);

    /// <remarks>
    /// The block entity replaces the one there without the side effects of removing it. One created by plugin code
    /// takes the position, and the type of the block there unless it has one.
    /// </remarks>
    public async ValueTask SetBlockEntity(int x, int y, int z, IBlockEntity tileEntityData)
    {
        var c = await GetChunkAsync(x.ToChunkCoord(), z.ToChunkCoord(), false);
        if (c is null)
            return;

        if (tileEntityData is API.BlockEntities.BlockEntity placed)
        {
            placed.BlockPosition = new Vector(x, y, z);

            if (placed.Id.Length == 0)
            {
                placed.Id = c.GetBlock(x, y, z).BlockEntityType()
                    ?? throw new ArgumentException($"The block at {placed.BlockPosition} has no block entity type.");
            }

            placed.Owner ??= Plugins.PluginProviders.PluginLoadContext.OwnerOf(placed.GetType().Assembly);
            this.AttachBlockEntity(placed);
        }

        var previous = c.GetBlockEntity(x, y, z);
        var fallback = BlockCollisionShapes.Get(c.GetBlock(x, y, z));
        var before = (previous as API.BlockEntities.BlockEntity)?.ShapeData?.Collision ?? fallback;
        c.SetBlockEntity(x, y, z, tileEntityData);
        var after = (tileEntityData as API.BlockEntities.BlockEntity)?.ShapeData?.Collision ?? fallback;

        // Published collision lists are immutable. This public path must stay lock-free so a snapshot getter
        // can wait for publication on another thread; a racing shape publication may queue an extra recompute.
        this.QueueNavigationChange(new Vector(x, y, z), before, after);

        if (previous is API.BlockEntities.BlockEntity replaced && !ReferenceEquals(previous, tileEntityData))
        {
            replaced.IsRemoved = true;
            await replaced.WaitForLiveCallAsync();
        }
    }

    /// <summary>
    /// The block entity at <paramref name="blockPosition"/>, created for the block there when it has a type but no
    /// block entity, as in worlds saved before the server created them with their blocks.
    /// </summary>
    /// <returns>The block entity, or null when there's none or the chunk isn't loaded.</returns>
    internal async ValueTask<IBlockEntity?> GetOrCreateBlockEntityAsync(Vector blockPosition)
    {
        var (x, y, z) = (blockPosition.X, blockPosition.Y, blockPosition.Z);
        if (await GetChunkAsync(x.ToChunkCoord(), z.ToChunkCoord(), false) is not Chunk chunk)
            return null;

        var blockEntity = chunk.GetBlockEntity(x, y, z);
        var block = chunk.GetBlock(x, y, z);

        if (blockEntity is null && block.HasBlockEntity() && block.BlockEntityType() is string type)
        {
            var created = BlockEntityNbt.Create(type, blockPosition, logger: this.Logger);
            blockEntity = chunk.GetOrAddBlockEntity(x, y, z, created);
        }

        this.AttachBlockEntity(blockEntity);

        return blockEntity;
    }

    public IEntity SpawnEntity(VectorD position, EntityType type)
    {
        if (type == EntityType.FallingBlock)
            return SpawnFallingBlock(position + (0, 20, 0), BlocksRegistry.Sand);

        return GetNewEntitySpawner()
            .WithEntityType(type)
            .AtPosition(position)
            .Spawn();
    }

    public IEntity SpawnEntity(
        VectorD position,
        API.Entities.EntityDefinition definition,
        VectorD motion = default,
        IEntity? owner = null)
    {
        var entity = PluginEntity.Create(definition, this);

        entity.EntityId = Server.GetNextEntityId();
        entity.Position = position;
        entity.Motion = motion;

        if (entity is PluginEntity projectile)
            projectile.SetOwner(owner);

        return this.SpawnEntity(entity);
    }

    public IEntity SpawnEntity(IEntity entity)
    {
        if (!this.TrySpawnEntity(entity))
            throw new InvalidOperationException($"Could not register entity {entity.EntityId}.");

        return entity;
    }

    /// <summary>
    /// Spawns an entity, unless it can't be added to the level (see <see cref="TryAddEntity"/>).
    /// </summary>
    /// <returns>Whether the entity spawned.</returns>
    /// <exception cref="InvalidOperationException">The plugin spawning the entity is unloading.</exception>
    internal bool TrySpawnEntity(IEntity entity, bool hostOwned = false)
    {
        if (entity is EnderDragon dragon)
            dragon.EnsureMultipartIds();
        if (entity is Mob mob)
        {
            mob.InitializeAi();
            // Summoned vexes, offspring and slime splits inherit the enclosure they spawn in.
            if (Generator is MobTestGenerator testWorld)
                testWorld.AssignPen(mob);
        }
        if (!TryAddEntity(entity, hostOwned))
            return false;
        if (this.ActiveBlockUse is BlockUseEffects effects)
            effects.After(() => entity.SpawnEntity());
        else
            entity.SpawnEntity();
        return true;
    }

    public void SpawnExperienceOrbs(VectorD position, short count = 1)
    {
        // Resolve once for the batch. An empty ambient call does not prove there is no plugin caller.
        var spawner = count > 0 ? PluginEntities.FindSpawner() : null;

        while (count > 0)
        {
            var value = ExperienceOrb.SplitValue(count);
            var orb = new ExperienceOrb
            {
                Level = this,
                EntityId = Server.GetNextEntityId(),
                Position = position,
                Value = value,
                SpawnedBy = spawner
            };

            if (!this.TrySpawnEntity(orb, hostOwned: true))
                throw new InvalidOperationException($"Could not register entity {orb.EntityId}.");

            count -= (short)value;
        }
    }

    /// <summary>
    /// Spawns experience as one orb, whatever it's worth, as vanilla's villagers do. <see cref="SpawnExperienceOrbs"/>
    /// splits it into orbs of vanilla's set sizes.
    /// </summary>
    internal void SpawnWholeExperienceOrb(VectorD position, int value)
    {
        var orb = new ExperienceOrb
        {
            Level = this,
            EntityId = Server.GetNextEntityId(),
            Position = position,
            Value = value,
            SpawnedBy = PluginEntities.FindSpawner()
        };
        orb.Scatter(this.CreateEntityRandom(orb));

        if (!this.TrySpawnEntity(orb, hostOwned: true))
            throw new InvalidOperationException($"Could not register entity {orb.EntityId}.");
    }

    public void SpawnParticles(
        ParticleData particle,
        VectorD position,
        int count = 1,
        VectorF spread = default,
        float speed = 0,
        bool force = false)
    {
        ArgumentNullException.ThrowIfNull(particle);
        ArgumentOutOfRangeException.ThrowIfNegative(count);

        var packet = new LevelParticlesPacket
        {
            OverrideLimiter = force,
            Position = position,
            Offset = spread,
            MaxSpeed = speed,
            ParticleCount = count,
            Data = particle
        };

        var range = force ? 512.0 : 32.0;
        var players = this.Players.Values
            .Where(player => IsInParticleRange(player.Position, position, range))
            .Select(player => player.EntityId)
            .ToArray();

        if (players.Length > 0)
            this.PacketBroadcaster.QueuePacketTo(packet, players);
    }

    // Vanilla's ServerLevel.sendParticles range, which decides who sees them: closer than 32 blocks (512 when the
    // limiter is overridden) in 3D, measured from the centre of the block the player stands in.
    internal static bool IsInParticleRange(VectorD player, VectorD particle, double range)
    {
        var x = Math.Floor(player.X) + 0.5 - particle.X;
        var y = Math.Floor(player.Y) + 0.5 - particle.Y;
        var z = Math.Floor(player.Z) + 0.5 - particle.Z;

        return x * x + y * y + z * z < range * range;
    }

    public abstract void Initialize(DimensionCodec codec);

    /// <summary>
    /// Sets the level's dimension name, and takes its build range from its dimension type.
    /// </summary>
    protected void SetDimension(string dimensionName, DimensionCodec codec)
    {
        this.DimensionName = dimensionName;
        this.DimensionType = codec;
        this.MinY = codec.Element.MinY;
        this.Height = codec.Element.Height;
        this.Pois.Open(() => this.FolderPath, this.Logger);
        this.Fluids.Rules = FluidRules.ForDimension(codec);
    }

    /// <summary>
    /// Starts the initial generation of the world, which includes pregenerating chunks in a square around the spawn and loading their regions,
    /// as well as setting the world spawn if specified. This should be called after Initialize and before allowing players to join.
    /// </summary>
    /// <param name="cancellationToken">
    /// Stops generation: no new chunk starts, and <see cref="OperationCanceledException"/> is thrown. The chunks already
    /// generating finish in the background, and disposal waits for them.
    /// </param>
    public async Task GenerateAsync(CancellationToken cancellationToken = default)
    {
        if (this.generated)
            return;

        ThrowIfMustNotWaitForGates(nameof(GenerateAsync));

        Volatile.Write(ref this.pregenerating, true);
        try
        {
            await this.PregenerateAsync(cancellationToken);
        }
        finally
        {
            Volatile.Write(ref this.pregenerating, false);
        }
    }

    private async Task PregenerateAsync(CancellationToken cancellationToken)
    {
        int pregenerationRange = this.Configuration.PregenerateChunkRange;

        // Generators that know where players spawn pick it first, so pregeneration surrounds the spawn.
        if (LevelData.SpawnPosition.Y == 0)
        {
            var spawn = await Generator.FindSpawnPointAsync();
            if (spawn is not null)
            {
                LevelData.SpawnPosition = spawn.Value;
                Log.SpawnSet(this.Logger, this.Name, spawn.Value);
            }
        }

        var (centerX, centerZ) = LevelData.SpawnPosition.ToChunkCoord();
        int regionPregenRange = (pregenerationRange >> Region.CubicRegionSizeShift) + 1;
        int centerRegionX = centerX >> Region.CubicRegionSizeShift;
        int centerRegionZ = centerZ >> Region.CubicRegionSizeShift;

        foreach (var x in Enumerable.Range(centerRegionX - regionPregenRange, regionPregenRange * 2 + 1))
        {
            for (int z = centerRegionZ - regionPregenRange; z < centerRegionZ + regionPregenRange; z++)
                LoadRegion(x, z);
        }

        // Mojang generation goes a tile at a time (see PregenerationTiles), so the chunks are queued in that order.
        var mojang = this.Generator as MojangGenerator;
        var tiles = mojang is null
            ? [PregenerationSquare(centerX - pregenerationRange, centerZ - pregenerationRange, 2 * pregenerationRange)]
            : PregenerationTiles(centerX, centerZ, pregenerationRange);
        foreach (var tile in tiles)
        {
            foreach (var (x, z) in tile)
                this.QueueGeneration(NumericsHelper.IntsToLong(x, z));
        }

        var startChunks = this.ChunksToGenCount;
        var stopwatch = new Stopwatch();
        stopwatch.Start();
        Log.Generating(this.Logger, startChunks, this.Name);

        // Generating starts with the staging below, which does most of the work of a noise generator's chunks, so a
        // listener hears of it now rather than once the staging is done.
        this.GenerationProgress?.Invoke(0, startChunks);

        // A window of jobs in queue order: a new job starts as soon as one finishes.
        var jobs = new List<Task>(startChunks);
        var completedChunks = 0;
        var lastPercent = -1;
        var flushedThousands = 0;

        if (mojang is not null)
        {
            // Most of a tile's work is staged across the generation threads first, without the lock waits of completing
            // chunks one by one, so its jobs only complete its chunks. Then the tile is saved, and the chunks no tile left
            // needs are unloaded, so memory stays that of a tile or two however large the area.
            var remaining = tiles.SelectMany(tile => tile).Select(chunk => NumericsHelper.IntsToLong(chunk.X, chunk.Z)).ToHashSet();

            // The spawn chunks stay loaded, as they would once the level loads (see LoadAsync).
            var radius = this.Configuration.SpawnChunkRadius;
            var spawnArea = PregenerationSquare(centerX - radius, centerZ - radius, 2 * radius)
                .Select(chunk => NumericsHelper.IntsToLong(chunk.X, chunk.Z))
                .ToHashSet();
            // A tile is saved while the next one is staged: saving snapshots one region's chunks one at a time, which
            // left the generation threads idle for a fifth of the time. A chunk the staging changes after its snapshot
            // stays marked unsaved, so a later save takes it again. The unload waits for the staging, since it removes
            // chunks as their last snapshots left them, and staging may still mark one unsaved: a structure's start
            // chunk, further from the next tile than the unload keeps, when the staging places one of its pieces.
            var saving = Task.CompletedTask;
            var unloading = false;
            try
            {
                foreach (var tile in tiles)
                {
                    // Staging generates most of the tile, so it waits out a pause too. Unlike a job's start it isn't
                    // taken under the pause's lock: a pause landing as it starts lets it run, like a job already running.
                    await this.WaitWhileChunkManagementPausedAsync(cancellationToken);
                    await mojang.PrepareAsync(tile, cancellationToken);
                    await saving;
                    if (unloading)
                        await this.UnloadPregeneratedAsync(remaining, spawnArea);

                    await CompleteQueuedAsync(tile.Count, flushEvery: false);
                    await Task.WhenAll(jobs);

                    foreach (var (x, z) in tile)
                        remaining.Remove(NumericsHelper.IntsToLong(x, z));

                    // On the thread pool: its snapshots may well take no await that yields, and would hold up the staging.
                    saving = Task.Run(this.FlushRegionsAsync);
                    unloading = true;
                }

                await saving;
                if (unloading)
                    await this.UnloadPregeneratedAsync(remaining, spawnArea);
            }
            catch
            {
                // A failed or cancelled staging lets the save of the tile before it finish first. That save may have
                // snapshotted chunks the staging changed afterwards, a structure's start chunk with a piece placed and
                // the chunk the piece went to without it, so the level's final save takes them again (see
                // FinalSaveAsync), rather than leave that mix on disk.
                await saving.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                Interlocked.Increment(ref this.jobsSinceFlush);
                throw;
            }
        }
        else
        {
            await CompleteQueuedAsync(startChunks, flushEvery: true);
        }

        await Task.WhenAll(jobs);
        if (Interlocked.Exchange(ref this.generationFailure, null) is Exception failure)
            ExceptionDispatchInfo.Throw(failure);

        if (this.GenerationProgress is not null)
        {
            this.GenerationProgress(startChunks, startChunks);
        }
        else
        {
            System.Console.Write("\r{0} chunks/second - 100% complete - 0 seconds remaining   ",
                (startChunks / stopwatch.Elapsed.TotalSeconds).ToString("###.00"));
            System.Console.WriteLine();
        }

        await FlushRegionsAsync();
        await SetWorldSpawnAsync();

        // Starts up to count queued jobs, reporting progress as they complete, and with flushEvery, saving every 1,024
        // chunks.
        async Task CompleteQueuedAsync(int count, bool flushEvery)
        {
            for (var started = 0; started < count; started++)
            {
                if (await this.TakePregenerationJobAsync(cancellationToken) is not long job)
                    break;

                jobs.Add(this.RunGenerationJob(() => this.GenerateQueuedChunkAsync(job)));

                while (completedChunks < jobs.Count && jobs[completedChunks].IsCompleted)
                    completedChunks++;

                var pctComplete = completedChunks * 100 / startChunks;
                if (pctComplete != lastPercent)
                {
                    lastPercent = pctComplete;

                    // Without a listener, the progress goes to the terminal.
                    if (this.GenerationProgress is not null)
                    {
                        this.GenerationProgress(completedChunks, startChunks);
                    }
                    else
                    {
                        var cps = completedChunks / Math.Max(stopwatch.Elapsed.TotalSeconds, 0.001);
                        var remain = (startChunks - completedChunks) / (int)Math.Max(cps, 1);
                        System.Console.Write("\r{0} chunks/second - {1}% complete - {2} seconds remaining   ",
                            cps.ToString("###.00"), pctComplete, remain);
                    }
                }

                // The flush after the loop saves the last chunks.
                if (flushEvery && completedChunks / 1024 > flushedThousands && !this.ChunksToGen.IsEmpty)
                {
                    flushedThousands = completedChunks / 1024;
                    await this.FlushRegionsAsync();
                }
            }
        }

        {
            var index = 0;
            var (x, z) = LevelData.SpawnPosition.ToChunkCoord();
            for (var cx = x - this.Configuration.SpawnChunkRadius; cx < x + this.Configuration.SpawnChunkRadius; cx++)
            {
                for (var cz = z - this.Configuration.SpawnChunkRadius; cz < z + this.Configuration.SpawnChunkRadius; cz++)
                    this.spawnChunks[index++] = NumericsHelper.IntsToLong(cx, cz);
            }
        }

        this.generated = true;
    }

    // The width, in chunks, of the tiles pregeneration stages: a region's, so finished regions are saved whole.
    private const int PregenerationTileSize = Region.CubicRegionSize;

    /// <summary>
    /// The tiles pregeneration stages the square of <paramref name="range"/> chunks around (<paramref name="centerX"/>,
    /// <paramref name="centerZ"/>) in: squares of <see cref="PregenerationTileSize"/> chunks, cut to the area, nearest
    /// to the center first, so the spawn's are ready first.
    /// </summary>
    private static List<List<(int X, int Z)>> PregenerationTiles(int centerX, int centerZ, int range)
    {
        var (minX, minZ, maxX, maxZ) = (centerX - range, centerZ - range, centerX + range, centerZ + range);
        var tiles = new List<List<(int X, int Z)>>();
        for (var tileX = minX; tileX < maxX; tileX += PregenerationTileSize)
        {
            for (var tileZ = minZ; tileZ < maxZ; tileZ += PregenerationTileSize)
            {
                var width = Math.Min(PregenerationTileSize, maxX - tileX);
                var depth = Math.Min(PregenerationTileSize, maxZ - tileZ);
                tiles.Add([.. PregenerationSquare(tileX, tileZ, width, depth)]);
            }
        }

        return [.. tiles.OrderBy(tile =>
        {
            var (x, z) = tile[tile.Count / 2];
            return (long)(x - centerX) * (x - centerX) + (long)(z - centerZ) * (z - centerZ);
        })];
    }

    private static List<(int X, int Z)> PregenerationSquare(int minX, int minZ, int width, int? depth = null)
    {
        var square = new List<(int X, int Z)>();
        for (var x = minX; x < minX + width; x++)
        {
            for (var z = minZ; z < minZ + (depth ?? width); z++)
                square.Add((x, z));
        }

        return square;
    }

    /// <summary>
    /// Waits for a generation slot and takes the next chunk pregeneration queued with it. While chunk management is
    /// paused (see <see cref="ChunkManagementPaused"/>) it lets go of the slot, which disposal takes, and waits for the
    /// resume: once a pause returns, pregeneration starts no chunk until it resumes.
    /// </summary>
    /// <returns>The chunk, or null once the queue is empty.</returns>
    private async Task<long?> TakePregenerationJobAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            await this.generationSlots.WaitAsync(cancellationToken);

            Task? resumed;
            lock (this.waitingJobs)
            {
                resumed = this.chunkManagementResumed?.Task;
                if (resumed is null && this.ChunksToGen.TryDequeue(out var job))
                    return job;
            }

            this.generationSlots.Release();
            if (resumed is null)
                return null;

            await resumed.WaitAsync(cancellationToken);
        }
    }

    // Returns once chunk management isn't paused (see ChunkManagementPaused).
    private async Task WaitWhileChunkManagementPausedAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            Task? resumed;
            lock (this.waitingJobs)
                resumed = this.chunkManagementResumed?.Task;

            if (resumed is null)
                return;

            await resumed.WaitAsync(cancellationToken);
        }
    }

    /// <summary>
    /// Unloads the chunks pregeneration is done with: those more than 2 chunks from every chunk left to generate,
    /// whose staging decorates and post-processes chunks within 2 of it, besides those in <paramref name="kept"/>.
    /// They're saved first if they changed.
    /// </summary>
    /// <remarks>
    /// The level hasn't ticked yet, so the entity work it does for complete chunks (populating them with mobs, spawning
    /// the entities generation placed) runs first, as the tick would before they could unload. Each region unloads its
    /// chunks together (see <see cref="Region.UnloadChunksAsync"/>), so its files are committed once at most. It doesn't
    /// check travel pins (see <see cref="TryPinForTravel"/>): it runs before the level is available to players, plugins
    /// or other levels, so no entity can have left these chunks for another level.
    /// </remarks>
    private async Task UnloadPregeneratedAsync(HashSet<long> remaining, HashSet<long> kept)
    {
        await simulationGate.WaitAsync();
        try
        {
            await this.RunEntityActionsAsync();
            this.TakeBlockEntityChanges();

            var unloading = new Dictionary<Region, List<(int X, int Z)>>();
            foreach (var chunk in this.LoadedChunks.ToArray())
            {
                NumericsHelper.LongToInts(chunk, out var cx, out var cz);
                if (kept.Contains(chunk) || Needed(cx, cz) || !this.TryReleaseUnneededChunk(chunk))
                    continue;

                if (GetRegionForChunk(cx, cz) is not Region region)
                    continue;

                if (!unloading.TryGetValue(region, out var positions))
                {
                    positions = [];
                    unloading.Add(region, positions);
                }

                positions.Add((NumericsHelper.Modulo(cx, Region.CubicRegionSize),
                    NumericsHelper.Modulo(cz, Region.CubicRegionSize)));
            }

            await Task.WhenAll(unloading.Select(entry => entry.Key.UnloadChunksAsync(entry.Value)));
        }
        finally
        {
            simulationGate.Release();
        }

        bool Needed(int cx, int cz)
        {
            for (var dx = -2; dx <= 2; dx++)
            {
                for (var dz = -2; dz <= 2; dz++)
                {
                    if (remaining.Contains(NumericsHelper.IntsToLong(cx + dx, cz + dz)))
                        return true;
                }
            }

            return false;
        }
    }

    private async Task SetWorldSpawnAsync()
    {
        if (LevelData.SpawnPosition.Y != 0)
            return;

        var pregenRange = this.Configuration.PregenerateChunkRange;
        var region = GetRegionForLocation(VectorD.Zero)!;
        foreach (var chunk in region.GeneratedChunks())
        {
            for (int bx = 0; bx < 16; bx++)
            {
                for (int bz = 0; bz < 16; bz++)
                {
                    var by = chunk.Heightmaps[HeightmapType.MotionBlocking].GetHeight(bx, bz);
                    IBlock block = chunk.GetBlock(bx, by, bz);

                    if (by < 64 || !block.Is(BlockIds.GrassBlock) && !block.Is(BlockIds.Sand))
                    {
                        continue;
                    }

                    if (!chunk.GetBlock(bx, by + 1, bz).IsAir || !chunk.GetBlock(bx, by + 2, bz).IsAir)
                    {
                        continue;
                    }

                    var worldPos = new VectorD(bx + 0.5 + (chunk.X * 16), by + 1, bz + 0.5 + (chunk.Z * 16));
                    LevelData.SpawnPosition = worldPos;
                    Log.SpawnSet(this.Logger, this.Name, worldPos);

                    for (int x = chunk.X - pregenRange; x < chunk.X + pregenRange; x++)
                    {
                        for (int z = chunk.Z - pregenRange; z < chunk.Z + pregenRange; z++)
                        {
                            await GetChunkAsync(x, z);
                        }
                    }

                    return;
                }
            }
        }
        if (this is IDimension && await GetChunkAsync(0, 0, false) is { } dimensionChunk)
        {
            for (var x = 0; x < 16; x++)
            {
                for (var z = 0; z < 16; z++)
                {
                    var y = dimensionChunk.Heightmaps[HeightmapType.MotionBlocking].GetHeight(x, z);
                    var ground = dimensionChunk.GetBlock(x, y, z);
                    if (ground.IsAir || ground.IsLiquid || IsOutsideBuildHeight(y + 2) ||
                            !dimensionChunk.GetBlock(x, y + 1, z).IsAir || !dimensionChunk.GetBlock(x, y + 2, z).IsAir)
                    {
                        continue;
                    }

                    LevelData.SpawnPosition = new VectorD(x + 0.5f, y + 1, z + 0.5f);
                    Log.SpawnSet(this.Logger, this.Name, LevelData.SpawnPosition);
                    return;
                }
            }
        }
        Log.SpawnNotFound(this.Logger, this.Name);
    }

    /// <summary>
    /// Adds an entity to the level, credited to the plugin whose code adds it, if any, so that unloading the plugin
    /// removes it (see <see cref="PluginEntities"/>).
    /// </summary>
    /// <returns>
    /// Whether the entity was added: not when its region isn't loaded, an entity with its id is in it, another entity
    /// in the level has its UUID (like vanilla's, a level holds one entity per UUID), or it's of a plugin's entity type
    /// whose plugin is unloaded or unloading.
    /// </returns>
    /// <exception cref="InvalidOperationException">The plugin adding the entity is unloading.</exception>
    public bool TryAddEntity(IEntity entity) => this.TryAddEntity(entity, hostOwned: false);

    // Only known host paths or batches that already credited their caller may bypass the attribution stack walk.
    internal bool TryAddEntity(IEntity entity, bool hostOwned)
    {
        if (!PluginEntities.HasLoadedType(entity))
            return false;

        var spawner = PluginEntities.Credit(entity, hostOwned);

        if (!PluginEntities.HasLoadedType(entity))
            return false;

        if (entity is not IPlayer && this.Players.ContainsKey(entity.Uuid))
            return false;

        var (chunkX, chunkZ) = Region.ChunkOf(entity.Position);

        if (GetRegionForChunk(chunkX, chunkZ) is not Region region || !region.TryAddEntity(entity))
            return false;

        if (!this.EntityGrid.Add(entity))
        {
            region.TryRemoveEntity(entity);
            return false;
        }

        // Unloading closes a plugin before removing its entities, so one added meanwhile is removed there or here.
        if (spawner is { IsClosing: true } || !PluginEntities.HasLoadedType(entity))
        {
            region.TryRemoveEntity(entity);
            EntityGrid.Leave(entity);
            spawner?.ThrowIfClosing();

            return false;
        }

        return true;
    }

    /// <summary>
    /// Runs <paramref name="action"/> between the level's ticks, once the tick running now ends.
    /// </summary>
    /// <param name="action">What to run.</param>
    /// <param name="timeout">How long to wait for the tick to end.</param>
    /// <returns>Whether the action ran: not if the tick didn't end in time, or the level was disposed.</returns>
    internal async Task<bool> TryRunBetweenTicksAsync(Action action, TimeSpan timeout)
    {
        try
        {
            if (!await simulationGate.WaitAsync(timeout))
                return false;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }

        try
        {
            action();
        }
        finally
        {
            simulationGate.Release();
        }

        return true;
    }

    private int timeSyncTicks;

    protected void BroadcastTime() =>
        this.PacketBroadcaster.QueuePacketToLevel(this, SetTimePacket.Of(LevelData));

    internal void SynchronizeClocks()
    {
        var world = this as World;
        if (this is Dimension dimension)
            world = dimension.ParentWorld as World;

        if (world is null)
        {
            this.BroadcastTime();
            return;
        }

        foreach (var level in world.dimensions.Values.OfType<AbstractLevel>().Prepend(world))
            level.BroadcastTime();
    }

    /// <exception cref="InvalidOperationException">
    /// Called from inside a level's tick, or a player's tick, grant or save: it waits for the level's saves and gate.
    /// </exception>
    public async virtual ValueTask DisposeAsync()
    {
        ThrowIfMustNotWaitForGates(nameof(DisposeAsync));

        if (Interlocked.Exchange(ref this.disposed, 1) != 0)
            return;

        try
        {
            await this.DisposeCoreAsync();
        }
        finally
        {
            // Keep queued plugin code alive through the final save, then release even if no tick drains it.
            foreach (var owned in this.ownedEntityActions.Keys)
            {
                if (this.ownedEntityActions.TryRemove(owned, out _))
                    owned.Dispose();
            }
        }
    }

    private async Task DisposeCoreAsync()
    {
        GC.SuppressFinalize(this);

        this.ClearChunkTickets();
        this.optionsMonitor.Dispose();

        // A failed save doesn't stop the disposal: the regions are still closed, and the failures are the disposal's
        // once it's done, so a shutdown reports them.
        List<Exception> saveFailures = [];
        try
        {
            this.SavePluginData();
        }
        catch (Exception exception)
        {
            saveFailures.Add(exception);
        }

        // Waits out the generation jobs, holding every slot so no new one starts, and saves what jobs finished since the
        // last save started, including jobs that were still running during the server's save on stop.
        for (var i = 0; i < Environment.ProcessorCount; i++)
            await this.generationSlots.WaitAsync();

        // Nothing generates any more, so the level's generator can let go of what it holds (a plugin's generator, see
        // PluginLevelGenerator); the saves below still lock chunks through it.
        (this.Generator as IDisposable)?.Dispose();

        if (Interlocked.Exchange(ref this.generationFailure, null) is Exception failure)
            Log.ChunkGenerationFailed(this.Logger, failure);

        // Unloads still writing own the regions until they end, and their writes may fail meanwhile, so the final
        // save is decided, run and followed by closing the regions under one hold of the gate they hold. No unload
        // starts after: the level is disposed.
        await this.unloadGate.WaitAsync();
        try
        {
            await this.FinalSaveAsync(saveFailures);

            try
            {
                await this.Pois.CloseAsync();
            }
            catch (Exception exception)
            {
                saveFailures.Add(exception);
            }

            // The save failures are logged even when closing the regions throws, which then fails the disposal instead.
            try
            {
                foreach (var region in Regions.Values)
                    await region.DisposeAsync();

                simulationGate.Dispose();
            }
            finally
            {
                foreach (var saveFailure in saveFailures)
                    Log.FinalSaveFailed(this.Logger, saveFailure, this.Name);
            }
        }
        finally
        {
            this.unloadGate.Release();
        }

        if (saveFailures.Count == 1)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(saveFailures[0]);

        if (saveFailures.Count > 1)
            throw new AggregateException(saveFailures);
    }

    // The level's own save as it's disposed: an override flushes other levels too, which may be disposed already. It
    // saves what generation jobs changed since the last save, and one with travellers still unplaced, or unloaded
    // chunks whose writes failed, tries again rather than discarding them. Points of interest changed since the last
    // save don't start one, like blocks: saved alone, they could disagree with the blocks on the disk. Call holding
    // unloadGate.
    private async Task FinalSaveAsync(List<Exception> failures)
    {
        try
        {
            if (Volatile.Read(ref this.jobsSinceFlush) != 0
                || this.HasUnplacedTravellers
                || this.PendingWrites.Failed().Length != 0)
            {
                await this.FlushOwnRegionsCoreAsync();
            }
        }
        catch (Exception exception)
        {
            failures.Add(exception);
        }
    }

    public IEntitySpawner GetNewEntitySpawner() => new EntitySpawner(this);

    public ValueTask<IChunk?> GetChunkAsync(Vector worldLocation, bool scheduleGeneration = true) =>
        this.GetChunkAsync(worldLocation.X, worldLocation.Z, scheduleGeneration);

    public ValueTask<IBlock?> GetBlockAsync(Vector location) => this.GetBlockAsync(location.X, location.Y, location.Z);
    public ValueTask SetBlockAsync(Vector location, IBlock block) => this.SetBlockAsync(location.X, location.Y, location.Z, block);

    public ValueTask SetBlockAsync(Vector location, IBlock block, bool doBlockUpdate) =>
        this.SetBlockAsync(location.X, location.Y, location.Z, block, doBlockUpdate);

    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Information, Message = "Generating {ChunkCount} chunks for {LevelName}")]
        public static partial void Generating(ILogger logger, int chunkCount, string levelName);

        [LoggerMessage(Level = LogLevel.Debug, Message = "Spawn of {LevelName} set to {Position}")]
        public static partial void SpawnSet(ILogger logger, string levelName, VectorD position);

        [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to find a spawn position for {LevelName}")]
        public static partial void SpawnNotFound(ILogger logger, string levelName);

        [LoggerMessage(Level = LogLevel.Error, Message = "Generating a chunk failed")]
        public static partial void ChunkGenerationFailed(ILogger logger, Exception exception);
    }
}
