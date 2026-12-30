using Obsidian.ChunkData;
using System.Threading;

namespace Obsidian.WorldData;

/// <summary>
/// A level's points of interest: the blocks villagers and others look for, with the tickets that claims take, and how
/// far each section is from a village.
/// </summary>
/// <remarks>
/// <para>
/// Block changes keep it in step (<see cref="ChangeBlock"/>). Blocks that got into the level another way, with
/// their chunk, are looked for when the index first uses the chunk's sections.
/// </para>
/// <para>
/// Every member can be called from any thread. Nothing that's passed in runs while the index holds its lock. Queries
/// return what they found as it was then, so a ticket seen free may be gone by the time it's taken: the members that
/// take one check again.
/// </para>
/// </remarks>
/// <param name="minY">The level's lowest block.</param>
/// <param name="height">The level's height in blocks. Positions outside it hold no records.</param>
/// <param name="getChunk">
/// The complete chunk at a chunk position, or null if it isn't loaded. It's called under the index's lock.
/// </param>
internal sealed partial class PoiIndex(int minY, int height, Func<int, int, IChunk?> getChunk)
{
    private readonly Lock sync = new();
    private readonly Dictionary<(int X, int Z), PoiSection[]> columns = [];
    private readonly PoiVillageDistances distances = new();
    private readonly int bottomSection = minY >> 4;

    /// <summary>
    /// Follows a block that was just stored: a record whose type no longer fits goes, tickets included, and a block of
    /// another type gets a new one. A change between two states of one type, like a bed's occupancy, keeps the record.
    /// </summary>
    /// <remarks>
    /// A change can be reported after the changes it caused at the same position. The block that's there by then
    /// decides, so that such a late report doesn't bring back a block that's gone.
    /// </remarks>
    public void ChangeBlock(Vector position, IBlock old, IBlock block)
    {
        var added = PoiType.ForState(block);
        if (ReferenceEquals(PoiType.ForState(old), added) || !this.Holds(position))
            return;

        lock (this.sync)
        {
            var section = this.UseSection(position);
            var present = getChunk(position.X >> 4, position.Z >> 4) is IChunk chunk
                ? PoiType.ForState(chunk.GetBlock(position))
                : added;

            var isLateReport = !ReferenceEquals(present, added);
            if (isLateReport && ReferenceEquals(section.Find(position)?.Type, present))
                return;

            section.Remove(position);
            if (present is not null)
                section.Put(NewRecord(position, present));

            this.OnChanged(position, section);
        }
    }

    /// <summary>
    /// Adds a record without a block, with all its tickets free. One of the same type stays as it is, and one of
    /// another type is replaced.
    /// </summary>
    /// <returns>Whether a record was added.</returns>
    public bool Add(Vector position, PoiType type)
    {
        if (!this.Holds(position))
            return false;

        lock (this.sync)
        {
            var section = this.UseSection(position);
            if (ReferenceEquals(section.Find(position)?.Type, type))
                return false;

            section.Put(NewRecord(position, type));
            this.OnChanged(position, section);
            return true;
        }
    }

    /// <summary>Removes the record at a position, with its tickets.</summary>
    /// <returns>Whether there was one.</returns>
    public bool Remove(Vector position)
    {
        if (!this.Holds(position))
            return false;

        lock (this.sync)
        {
            var section = this.UseSection(position);
            if (!section.Remove(position))
                return false;

            this.OnChanged(position, section);
            return true;
        }
    }

    /// <summary>Takes a ticket of the record at a position.</summary>
    /// <returns>Whether there was a free one.</returns>
    public bool TryTake(Vector position) => this.TryTake(position, type: null);

    /// <summary>Gives a ticket of the record at a position back.</summary>
    /// <returns>
    /// Whether one was taken. False, with nothing changed, if all its tickets are free or there's no record, for which
    /// vanilla throws.
    /// </returns>
    public bool Release(Vector position)
    {
        if (!this.Holds(position))
            return false;

        lock (this.sync)
        {
            var section = this.UseSection(position);
            if (section.Find(position) is not Poi poi || poi.FreeTickets >= poi.Type.MaxTickets)
                return false;

            section.SetFreeTickets(position, poi.FreeTickets + 1);
            this.OnChanged(position, section);
            return true;
        }
    }

    /// <summary>
    /// How many sections the one holding <paramref name="position"/> is from the nearest that has a claimed point of
    /// interest of a village, from 0. It's 6 out of reach of them, and 7 where none was ever in reach.
    /// </summary>
    public int SectionsToVillage(Vector position)
    {
        lock (this.sync)
            return this.distances.Of(SectionOf(position));
    }

    /// <summary>
    /// Works the claims made since the last call into the village distances, as every read of them does first. For a
    /// level's tick, so that a read finds little left to do.
    /// </summary>
    public void SettleDistances()
    {
        lock (this.sync)
            this.distances.Settle();
    }

    private bool TryTake(Vector position, PoiType? type)
    {
        if (!this.Holds(position))
            return false;

        lock (this.sync)
        {
            var section = this.UseSection(position);
            if (section.Find(position) is not Poi { HasSpace: true } poi)
                return false;

            if (type is not null && !ReferenceEquals(poi.Type, type))
                return false;

            section.SetFreeTickets(position, poi.FreeTickets - 1);
            this.OnChanged(position, section);
            return true;
        }
    }

    // Call under the lock after a section's records changed.
    private void OnChanged(Vector position, PoiSection section) =>
        this.distances.SetCenter(SectionOf(position), section.IsVillageCenter);

    // The section of a position the index holds. Call under the lock.
    private PoiSection UseSection(Vector position)
    {
        var column = this.UseColumn(position.X >> 4, position.Z >> 4);
        return column[(position.Y >> 4) - this.bottomSection];
    }

    // The sections of a chunk, from the bottom, compared with its blocks if they weren't yet and it's loaded. Call
    // under the lock.
    private PoiSection[] UseColumn(int chunkX, int chunkZ)
    {
        if (!this.columns.TryGetValue((chunkX, chunkZ), out var column))
        {
            column = new PoiSection[(height + 15) >> 4];
            for (var index = 0; index < column.Length; index++)
            {
                column[index] = new PoiSection();
            }

            this.columns.Add((chunkX, chunkZ), column);
        }

        if (Array.TrueForAll(column, section => section.IsReconciled) || getChunk(chunkX, chunkZ) is not IChunk chunk)
            return column;

        var chunkBottom = chunk.MinY >> 4;
        for (var index = 0; index < chunk.Sections.Length; index++)
        {
            var sectionY = chunkBottom + index;
            var place = sectionY - this.bottomSection;
            if (place < 0 || place >= column.Length || column[place].IsReconciled)
                continue;

            var origin = new Vector(chunkX << 4, sectionY << 4, chunkZ << 4);
            column[place].Reconcile((ChunkSection)chunk.Sections[index], origin);
            this.OnChanged(origin, column[place]);
        }

        return column;
    }

    private bool Holds(Vector position) => position.Y >= minY && position.Y < minY + height;

    private static Poi NewRecord(Vector position, PoiType type) => new(position, type, type.MaxTickets);

    private static Vector SectionOf(Vector position) => new(position.X >> 4, position.Y >> 4, position.Z >> 4);
}
