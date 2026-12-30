using Obsidian.Nbt;
using System.IO;
using System.Threading;

namespace Obsidian.WorldData;

/// <summary>A chunk's points of interest as they're written: its entry's uncompressed NBT.</summary>
internal readonly record struct PoiWrite(int ChunkX, int ChunkZ, byte[] Nbt);

/// <summary>
/// A level's saved points of interest: region files like those of its chunks and entities, in a folder of their own
/// (<c>poi/r.x.z.mca</c>), as vanilla keeps them.
/// </summary>
/// <remarks>
/// A region file is opened when it's first needed, and only a write makes one, so a level without points of interest
/// has no files. It stays open until <see cref="CloseUnusedAsync"/> finds none of its chunks in use.
/// </remarks>
/// <param name="getFolder">The level's folder, asked for when the first file is needed.</param>
internal sealed class PoiStore(Func<string> getFolder)
{
    private const string FolderName = "poi";

    private readonly Dictionary<(int X, int Z), OpenRegion> regions = [];

    // Held while files are opened and closed, never while they're read or written.
    private readonly SemaphoreSlim gate = new(1, 1);
    private bool isClosed;

    /// <summary>The region file that holds a chunk's points of interest.</summary>
    public string PathOf(int chunkX, int chunkZ)
    {
        var (x, z) = RegionOf(chunkX, chunkZ);
        return Path.Join(getFolder(), FolderName, $"r.{x}.{z}.mca");
    }

    /// <summary>Reads a chunk's entry.</summary>
    /// <returns>The entry, or null if the chunk has none.</returns>
    public async Task<NbtCompound?> ReadAsync(int chunkX, int chunkZ)
    {
        if (await this.UseAsync(chunkX, chunkZ, create: false) is not OpenRegion region)
            return null;

        try
        {
            if (await region.File.RentChunkBytesAsync(LocalOf(chunkX), LocalOf(chunkZ)) is not RentedArray<byte> rented)
                return null;

            using (rented)
                return NbtReader.ReadTag(rented.Span, readName: true, out _) as NbtCompound;
        }
        finally
        {
            Interlocked.Decrement(ref region.Users);
        }
    }

    /// <summary>
    /// Writes chunks' entries, and waits until they're on the disk. Each region's are committed together, so they're
    /// all written or none of them counts as written.
    /// </summary>
    /// <remarks>Two writes of one chunk mustn't run at the same time.</remarks>
    /// <returns>The regions that weren't written, and why.</returns>
    public async Task<Dictionary<(int X, int Z), Exception>> WriteAsync(IEnumerable<PoiWrite> writes)
    {
        var failures = new Dictionary<(int X, int Z), Exception>();
        foreach (var batch in writes.GroupBy(write => RegionOf(write.ChunkX, write.ChunkZ)))
        {
            try
            {
                await this.WriteRegionAsync([.. batch]);
            }
            catch (Exception exception)
            {
                failures.Add(batch.Key, exception);
            }
        }

        return failures;
    }

    /// <summary>Closes the files of the regions that hold none of the chunks in use.</summary>
    public async Task CloseUnusedAsync(IEnumerable<(int X, int Z)> chunksInUse)
    {
        var used = chunksInUse.Select(chunk => RegionOf(chunk.X, chunk.Z)).ToHashSet();

        await this.gate.WaitAsync();
        try
        {
            foreach (var (position, region) in this.regions.ToArray())
            {
                if (used.Contains(position) || Volatile.Read(ref region.Users) != 0)
                    continue;

                this.regions.Remove(position);
                await region.File.DisposeAsync();
            }
        }
        finally
        {
            this.gate.Release();
        }
    }

    /// <summary>
    /// Closes every file for good: from then on nothing is found, and writes fail. Call it once the writes ended.
    /// </summary>
    public async Task CloseAsync()
    {
        await this.gate.WaitAsync();
        try
        {
            this.isClosed = true;
            var closing = this.regions.Values.Select(region => region.File.DisposeAsync().AsTask()).ToArray();
            this.regions.Clear();
            await Task.WhenAll(closing);
        }
        finally
        {
            this.gate.Release();
        }
    }

    /// <summary>The region a chunk is in.</summary>
    public static (int X, int Z) RegionOf(int chunkX, int chunkZ) =>
        (chunkX >> Region.CubicRegionSizeShift, chunkZ >> Region.CubicRegionSizeShift);

    private async Task WriteRegionAsync(PoiWrite[] writes)
    {
        var region = await this.UseAsync(writes[0].ChunkX, writes[0].ChunkZ, create: true)
            ?? throw new ObjectDisposedException(nameof(PoiStore));
        try
        {
            var staged = new List<RegionFile.ChunkWrite>(writes.Length);
            try
            {
                foreach (var write in writes)
                {
                    staged.Add(await StageAsync(region.File, write));
                }
            }
            finally
            {
                // Also when one wasn't staged: a later write of the others would wait for these to end.
                await region.File.CommitAsync();
            }

            foreach (var write in staged)
            {
                await write.Done;
                if (write.Failure is Exception failure)
                    throw new IOException("A chunk's points of interest weren't written.", failure);
            }
        }
        finally
        {
            Interlocked.Decrement(ref region.Users);
        }
    }

    private static async Task<RegionFile.ChunkWrite> StageAsync(RegionFile file, PoiWrite write)
    {
        var compressed = file.Compress(write.Nbt);
        try
        {
            return await file.StageAsync(LocalOf(write.ChunkX), LocalOf(write.ChunkZ), compressed.Written);
        }
        finally
        {
            compressed.Return();
        }
    }

    // Opens the chunk's region if it isn't yet, and counts the caller among its users, who each take themselves off
    // once they're done. Null if the store is closed, or there's no file and none is to be made.
    private async Task<OpenRegion?> UseAsync(int chunkX, int chunkZ, bool create)
    {
        var position = RegionOf(chunkX, chunkZ);

        await this.gate.WaitAsync();
        try
        {
            if (this.isClosed)
                return null;

            if (!this.regions.TryGetValue(position, out var region))
            {
                var path = this.PathOf(chunkX, chunkZ);
                if (!create && !File.Exists(path))
                    return null;

                region = new OpenRegion(await OpenAsync(path));
                this.regions.Add(position, region);
            }

            Interlocked.Increment(ref region.Users);
            return region;
        }
        finally
        {
            this.gate.Release();
        }
    }

    private static async Task<RegionFile> OpenAsync(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var file = new RegionFile(path, NbtCompression.ZLib, Region.CubicRegionSize);
        try
        {
            await file.InitializeAsync();
            return file;
        }
        catch
        {
            await file.DisposeAsync();
            throw;
        }
    }

    private static int LocalOf(int chunk) => NumericsHelper.Modulo(chunk, Region.CubicRegionSize);

    private sealed class OpenRegion(RegionFile file)
    {
        // The reads and writes under way.
        public int Users;

        public RegionFile File { get; } = file;
    }
}
