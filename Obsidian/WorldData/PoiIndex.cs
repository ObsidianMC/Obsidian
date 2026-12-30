using Obsidian.ChunkData;
using System.Runtime.CompilerServices;
using System.Threading;

namespace Obsidian.WorldData;

/// <summary>
/// A level's points of interest: the blocks villagers and others look for, with the tickets that claims take, and how
/// far each section is from a village.
/// </summary>
/// <remarks>
/// <para>
/// Block changes keep it in step (<see cref="ChangeBlock"/>). Blocks that got into the level another way, with
/// their chunk, are compared with the records once, as the chunk loads or when the index first uses it (see
/// <see cref="CompareWithBlocks"/>).
/// </para>
/// <para>
/// The level loads a chunk's saved records with the chunk (<see cref="LoadAsync"/>), saves the changed ones with its
/// own saves (<see cref="SaveAsync"/>), and says which chunks unloaded (<see cref="Unload"/>).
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
    private readonly Dictionary<(int X, int Z), PoiColumn> columns = [];
    private readonly int bottomSection = minY >> 4;
    private readonly int sectionCount = (height + 15) >> 4;

    // The chunks whose blocks were compared with the records. A chunk is compared once, as it comes into the level,
    // like vanilla's: its records may be dropped and read again meanwhile.
    private readonly ConditionalWeakTable<IChunk, object> comparedChunks = [];
    private static readonly object comparedMark = new();

    private PoiVillageDistances distances = new();

    /// <summary>
    /// Follows a block that was just stored: a record whose type no longer fits goes, tickets included, and a block of
    /// another type gets a new one. A change between two states of one type, like a bed's occupancy, keeps the record,
    /// and so does a block of the record's type that replaces one without a type.
    /// </summary>
    /// <remarks>
    /// A change can be reported after the changes it caused at the same position. The block that's there by then
    /// decides, so that such a late report doesn't bring back a block that's gone.
    /// </remarks>
    public void ChangeBlock(Vector position, IBlock old, IBlock block)
    {
        var removed = PoiType.ForState(old);
        var added = PoiType.ForState(block);
        if (ReferenceEquals(removed, added) || !this.Holds(position))
            return;

        lock (this.sync)
        {
            var section = this.UseSection(position);
            var chunk = getChunk(position.X >> 4, position.Z >> 4);
            var present = chunk is null ? added : PoiType.ForState(chunk.GetBlock(position));

            // Vanilla removes a record only for an old block with a type, and its add keeps one of the same type.
            var isLateReport = !ReferenceEquals(present, added);
            var keepsSameType = isLateReport || removed is null;
            if (keepsSameType && ReferenceEquals(section?.Find(position)?.Type, present))
                return;

            section?.Remove(position);
            if (present is not null)
            {
                // A chunk that isn't loaded has its other blocks looked through once it loads.
                section ??= this.AddSection(position, isValid: chunk is not null && this.HasCompared(chunk));
                section.Put(NewRecord(position, present));
            }

            if (section is not null)
                this.OnChanged(position, section);
        }
    }

    /// <summary>
    /// Adds a record without a block, with all its tickets free. One of the same type stays as it is, and one of
    /// another type is replaced. A section it's the first record of counts as valid, as in vanilla, so the record stays
    /// when its chunk loads without such a block.
    /// </summary>
    /// <returns>Whether a record was added.</returns>
    public bool Add(Vector position, PoiType type)
    {
        if (!this.Holds(position))
            return false;

        lock (this.sync)
        {
            var section = this.UseSection(position) ?? this.AddSection(position, isValid: true);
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
            if (this.UseSection(position) is not PoiSection section || !section.Remove(position))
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
    /// Whether one was taken. False if all its tickets are free, or there's no record, for which vanilla throws.
    /// </returns>
    public bool Release(Vector position)
    {
        if (!this.Holds(position))
            return false;

        lock (this.sync)
        {
            if (this.UseSection(position) is not PoiSection section
                || section.Find(position) is not Poi poi)
            {
                return false;
            }

            var isTaken = poi.FreeTickets < poi.Type.MaxTickets;
            if (isTaken)
                section.SetFreeTickets(position, poi.FreeTickets + 1);

            // Vanilla saves the chunk again even when no ticket was taken.
            this.OnChanged(position, section);
            return isTaken;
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
            if (this.UseSection(position) is not PoiSection section
                || section.Find(position) is not Poi { HasSpace: true } poi)
            {
                return false;
            }

            if (type is not null && !ReferenceEquals(poi.Type, type))
                return false;

            section.SetFreeTickets(position, poi.FreeTickets - 1);
            this.OnChanged(position, section);
            return true;
        }
    }

    /// <summary>
    /// Compares a loaded chunk's blocks with its records, as vanilla does when a chunk is read: a section saved as
    /// valid is trusted, one that isn't is made to match its blocks (see <see cref="PoiSection.Reconcile"/>), and one
    /// without records gets those its blocks ask for.
    /// </summary>
    /// <remarks>
    /// The index does this by itself, once for each chunk that comes into the level. Call it to have a chunk that's
    /// loaded already compared again.
    /// </remarks>
    public void CompareWithBlocks(IChunk chunk)
    {
        lock (this.sync)
        {
            var column = this.UseColumn(chunk.X, chunk.Z);
            this.Compare(column, chunk);
        }
    }

    /// <summary>
    /// Whether a chunk's blocks were compared with its records, which were read by then. It takes no lock.
    /// </summary>
    public bool HasCompared(IChunk chunk) => this.comparedChunks.TryGetValue(chunk, out _);

    // Call under the lock after a section's records changed.
    private void OnChanged(Vector position, PoiSection section)
    {
        this.columns[(position.X >> 4, position.Z >> 4)].IsUnsaved = true;
        this.distances.SetCenter(SectionOf(position), section.IsVillageCenter);
    }

    // The section of a position the index holds, or null if it never had a point of interest. Call under the lock.
    private PoiSection? UseSection(Vector position)
    {
        var column = this.UseColumn(position.X >> 4, position.Z >> 4);
        return column.Sections[(position.Y >> 4) - this.bottomSection];
    }

    // Gives a used column the section it doesn't have. One that isn't valid has its blocks looked through once its chunk
    // loads. Call under the lock.
    private PoiSection AddSection(Vector position, bool isValid)
    {
        var column = this.columns[(position.X >> 4, position.Z >> 4)];
        var section = new PoiSection { IsValid = isValid };
        column.Sections[(position.Y >> 4) - this.bottomSection] = section;
        return section;
    }

    // The sections of a chunk, compared with its blocks if it's loaded and they weren't yet. Call under the lock.
    private PoiColumn UseColumn(int chunkX, int chunkZ)
    {
        if (!this.columns.TryGetValue((chunkX, chunkZ), out var column))
        {
            column = this.ReadColumn(chunkX, chunkZ);
            this.AddColumn(chunkX, chunkZ, column);
        }

        if (getChunk(chunkX, chunkZ) is IChunk chunk && !this.HasCompared(chunk))
            this.Compare(column, chunk);

        return column;
    }

    // Call under the lock.
    private void Compare(PoiColumn column, IChunk chunk)
    {
        this.comparedChunks.AddOrUpdate(chunk, comparedMark);

        var chunkBottom = chunk.MinY >> 4;
        for (var index = 0; index < chunk.Sections.Length; index++)
        {
            var sectionY = chunkBottom + index;
            var place = sectionY - this.bottomSection;
            if (place < 0 || place >= column.Sections.Length || column.Sections[place] is { IsValid: true })
                continue;

            var blocks = (ChunkSection)chunk.Sections[index];
            if (column.Sections[place] is null && !PoiSection.MayHoldPois(blocks))
                continue;

            var section = column.Sections[place] ??= new PoiSection();
            var origin = new Vector(chunk.X << 4, sectionY << 4, chunk.Z << 4);
            section.Reconcile(blocks, origin);
            this.OnChanged(origin, section);
        }
    }

    private bool Holds(Vector position) => position.Y >= minY && position.Y < minY + height;

    private static Poi NewRecord(Vector position, PoiType type) => new(position, type, type.MaxTickets);

    private static Vector SectionOf(Vector position) => new(position.X >> 4, position.Y >> 4, position.Z >> 4);
}
