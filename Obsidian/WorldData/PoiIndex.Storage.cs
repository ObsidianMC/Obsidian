using Microsoft.Extensions.Logging;
using Obsidian.Nbt;
using System.IO;
using System.Threading;

namespace Obsidian.WorldData;

// Saving, loading and letting go of chunks' records. A chunk's records stay in memory until what was saved of them is on
// the disk, so a read never finds an older version than the last one here.
internal sealed partial class PoiIndex
{
    private PoiStore? store;
    private ILogger? logger;

    // The last save started. Each waits for the one before it, so a chunk's saves are written in order.
    private Task lastSave = Task.CompletedTask;

    // The chunks that left the level and whose records are still here.
    private readonly ConcurrentQueue<(int X, int Z)> unloadedChunks = [];

    // Moved on whenever records are let go of: what was read from the disk before may be older than they were.
    private long evictions;

    /// <summary>How many sections are in memory, those without points of interest included.</summary>
    public int HeldSections
    {
        get
        {
            lock (this.sync)
                return this.columns.Count * this.sectionCount;
        }
    }

    /// <summary>
    /// Has the index keep its records in the level's folder. Before, nothing is read or saved.
    /// </summary>
    /// <param name="getFolder">The level's folder, asked for when the first file is needed.</param>
    public void Open(Func<string> getFolder, ILogger logger)
    {
        lock (this.sync)
        {
            this.store = new PoiStore(getFolder);
            this.logger = logger;
        }
    }

    /// <summary>
    /// Waits for the saves under way, closes the files and forgets every record and distance. What changed since the
    /// last save is lost: save first (see <see cref="SaveAsync"/>).
    /// </summary>
    public async Task CloseAsync()
    {
        PoiStore? closing;
        Task saving;
        lock (this.sync)
        {
            closing = this.store;
            saving = this.lastSave;
            this.store = null;
            this.columns.Clear();
            this.distances = new PoiVillageDistances();
            this.evictions++;
        }

        // Its failure is its caller's.
        await saving.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        if (closing is not null)
            await closing.CloseAsync();
    }

    /// <summary>
    /// Reads a chunk's saved records if they aren't here yet, and compares them with its blocks if it's loaded (see
    /// <see cref="CompareWithBlocks"/>). For a chunk coming into the level, so that nothing that uses its records later
    /// has to wait for the disk.
    /// </summary>
    /// <remarks>Records that can't be read are logged and count as missing, like vanilla's.</remarks>
    public ValueTask LoadAsync(int chunkX, int chunkZ) => this.LoadAsync(chunkX, chunkZ, startedWith: null);

    // startedWith is the store a read began with, when this is that read starting again.
    private async ValueTask LoadAsync(int chunkX, int chunkZ, PoiStore? startedWith)
    {
        PoiStore? source;
        long version;
        lock (this.sync)
        {
            source = this.store;

            // Closed since the read began, which forgot every record: none comes back.
            if (startedWith is not null && !ReferenceEquals(source, startedWith))
                return;

            version = this.evictions;
            if (source is null || this.columns.ContainsKey((chunkX, chunkZ)))
            {
                this.UseColumn(chunkX, chunkZ);
                return;
            }
        }

        var saved = await this.ReadColumnAsync(source, chunkX, chunkZ);
        lock (this.sync)
        {
            // Closed meanwhile, which forgot every record: none comes back.
            if (!ReferenceEquals(source, this.store))
                return;

            if (version == this.evictions)
            {
                if (!this.columns.ContainsKey((chunkX, chunkZ)))
                    this.AddColumn(chunkX, chunkZ, saved);

                this.UseColumn(chunkX, chunkZ);
                return;
            }
        }

        // Records were let go of meanwhile, maybe newer ones of this chunk.
        await this.LoadAsync(chunkX, chunkZ, source);
    }

    /// <summary>
    /// Notes that a chunk left the level, and saves what changed if its records did (see <see cref="SaveAsync"/>), as
    /// vanilla saves a chunk's records when it unloads. That save or the next lets go of them once they're on the disk,
    /// unless the chunk is back by then. Its sections still count for the village distances of those around them:
    /// vanilla keeps the records of unloaded chunks in memory.
    /// </summary>
    /// <returns>The writing, as of <see cref="SaveAsync"/>. It's complete if the chunk's records hadn't changed.</returns>
    public Task Unload(int chunkX, int chunkZ)
    {
        this.unloadedChunks.Enqueue((chunkX, chunkZ));
        lock (this.sync)
        {
            var isUnsaved = this.columns.TryGetValue((chunkX, chunkZ), out var column) && column.IsUnsaved;
            return isUnsaved ? this.SaveAsync() : Task.CompletedTask;
        }
    }

    /// <summary>
    /// Saves what changed and drops a chunk's records from memory, whether or not the chunk is loaded, and takes its
    /// sections out of the village distances. They're read again when they're next used.
    /// </summary>
    public async Task EvictAsync(int chunkX, int chunkZ)
    {
        while (true)
        {
            await this.SaveAsync();
            lock (this.sync)
            {
                if (this.columns.TryGetValue((chunkX, chunkZ), out var column))
                {
                    // Changed while it was written.
                    if (this.store is not null && (column.IsUnsaved || column.Writes != 0))
                        continue;

                    this.columns.Remove((chunkX, chunkZ));
                    this.evictions++;
                }

                // The sections of an unloaded chunk still count after its records went (see Unload).
                for (var index = 0; index < this.sectionCount; index++)
                {
                    this.distances.SetCenter(new Vector(chunkX, this.bottomSection + index, chunkZ), isCenter: false);
                }

                return;
            }
        }
    }

    /// <summary>
    /// Takes the chunks whose records changed since they were last taken, and writes them. They're taken by the time
    /// this returns, so changes made while they're written belong to the next save. Chunks that aren't written count as
    /// changed again. Records of chunks that left the level go once they're saved (see <see cref="Unload"/>).
    /// </summary>
    /// <returns>The writing, which ends once they're on the disk, and fails if some aren't.</returns>
    public Task SaveAsync()
    {
        lock (this.sync)
        {
            if (this.store is not PoiStore saving)
                return Task.CompletedTask;

            var taken = new List<(PoiColumn Column, PoiWrite Write)>();
            foreach (var ((x, z), column) in this.columns)
            {
                if (!column.IsUnsaved)
                    continue;

                taken.Add((column, new PoiWrite(x, z, column.Save())));
                column.IsUnsaved = false;
                column.Writes++;
            }

            if (taken.Count != 0 || !this.unloadedChunks.IsEmpty)
                this.lastSave = this.WriteAsync(saving, taken, this.lastSave);

            return this.lastSave;
        }
    }

    /// <summary>
    /// The section holding a position as it would be saved, or null if it isn't in memory or has nothing to save. This
    /// never reads it from the disk.
    /// </summary>
    public NbtCompound? SaveSection(Vector position)
    {
        if (!this.Holds(position))
            return null;

        lock (this.sync)
        {
            return this.columns.TryGetValue((position.X >> 4, position.Z >> 4), out var column)
                ? column.Sections[(position.Y >> 4) - this.bottomSection]?.Save()
                : null;
        }
    }

    /// <summary>
    /// Marks the section holding a position as not known to match its blocks, so that it's compared with them when its
    /// chunk next comes into the level (see <see cref="CompareWithBlocks"/>).
    /// </summary>
    public void Invalidate(Vector position)
    {
        if (!this.Holds(position))
            return;

        lock (this.sync)
        {
            if (this.UseSection(position) is not PoiSection section)
                return;

            section.IsValid = false;
            this.OnChanged(position, section);
        }
    }

    // Goes on off the caller's thread, which holds the lock.
    private async Task WriteAsync(
        PoiStore saving,
        List<(PoiColumn Column, PoiWrite Write)> taken,
        Task previous)
    {
        await previous.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ForceYielding);

        var failures = await saving.WriteAsync(taken.Select(entry => entry.Write));
        lock (this.sync)
        {
            foreach (var (column, write) in taken)
            {
                column.Writes--;
                column.IsUnsaved |= failures.ContainsKey(PoiStore.RegionOf(write.ChunkX, write.ChunkZ));
            }
        }

        if (this.DropUnloaded() is { } chunksLeft)
            await saving.CloseUnusedAsync(chunksLeft);

        if (failures.Count != 0)
            throw new AggregateException("Could not save every point of interest.", failures.Values);
    }

    // Lets go of the saved records of chunks that left the level. Those with changes left wait for the next save.
    // Returns the chunks still held, or null if none was let go of.
    private (int X, int Z)[]? DropUnloaded()
    {
        lock (this.sync)
        {
            var dropped = false;
            for (var count = this.unloadedChunks.Count; count > 0; count--)
            {
                if (!this.unloadedChunks.TryDequeue(out var position))
                    break;

                if (getChunk(position.X, position.Z) is not null
                    || !this.columns.TryGetValue(position, out var column))
                {
                    continue;
                }

                if (column.IsUnsaved || column.Writes != 0)
                {
                    this.unloadedChunks.Enqueue(position);
                    continue;
                }

                this.columns.Remove(position);
                this.evictions++;
                dropped = true;
            }

            return dropped ? [.. this.columns.Keys] : null;
        }
    }

    // The saved records of a chunk that none are held of. Vanilla reads a chunk nobody prepared when it's first used
    // too, and the level's tick waits for the chunks it reads the same way. A chunk that loads is read by then (see
    // LoadAsync), and one whose region has no file isn't waited for. Call under the lock.
    private PoiColumn ReadColumn(int chunkX, int chunkZ)
    {
        if (this.store is not PoiStore source || !File.Exists(source.PathOf(chunkX, chunkZ)))
            return this.NewColumn();

        return Task.Run(() => this.ReadColumnAsync(source, chunkX, chunkZ)).GetAwaiter().GetResult();
    }

    private async Task<PoiColumn> ReadColumnAsync(PoiStore source, int chunkX, int chunkZ)
    {
        try
        {
            return await source.ReadAsync(chunkX, chunkZ) is NbtCompound saved
                ? PoiColumn.Read(saved, this.bottomSection, this.sectionCount)
                : this.NewColumn();
        }
        catch (Exception exception)
        {
            if (this.logger is ILogger log)
                Log.Unreadable(log, exception, chunkX, chunkZ);

            return this.NewColumn();
        }
    }

    private PoiColumn NewColumn() => new(this.bottomSection, this.sectionCount);

    // Call under the lock.
    private void AddColumn(int chunkX, int chunkZ, PoiColumn column)
    {
        this.columns.Add((chunkX, chunkZ), column);
        for (var index = 0; index < this.sectionCount; index++)
        {
            if (column.Sections[index] is PoiSection section)
            {
                var position = new Vector(chunkX, this.bottomSection + index, chunkZ);
                this.distances.SetCenter(position, section.IsVillageCenter);
            }
        }
    }

    private static partial class Log
    {
        [LoggerMessage(
            Level = LogLevel.Error,
            Message = "Could not read the points of interest of chunk ({ChunkX}, {ChunkZ})")]
        public static partial void Unreadable(ILogger logger, Exception exception, int chunkX, int chunkZ);
    }
}
