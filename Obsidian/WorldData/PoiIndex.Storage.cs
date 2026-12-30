using Microsoft.Extensions.Logging;
using Obsidian.Nbt;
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
        }

        // Its failure is its caller's.
        await saving.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        if (closing is not null)
            await closing.CloseAsync();
    }

    /// <summary>
    /// Takes the chunks whose records changed since they were last taken, and writes them. They're taken by the time
    /// this returns, so changes made while they're written belong to the next save. Chunks that aren't written count as
    /// changed again.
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

            if (taken.Count != 0)
                this.lastSave = this.WriteAsync(saving, taken, this.lastSave);

            return this.lastSave;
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

        if (failures.Count != 0)
            throw new AggregateException("Could not save every point of interest.", failures.Values);
    }
}
