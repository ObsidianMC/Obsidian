using Obsidian.ChunkData;
using Obsidian.Nbt;
using Obsidian.Nbt.Interfaces;

namespace Obsidian.WorldData;

/// <summary>The points of interest of one 16-block section. <see cref="PoiIndex"/> guards it with its lock.</summary>
internal sealed class PoiSection
{
    private const string VillageTag = "minecraft:village";

    // Vanilla's names in a saved section and its records.
    private const string RecordsKey = "Records";
    private const string ValidKey = "Valid";
    private const string PositionKey = "pos";
    private const string TypeKey = "type";
    private const string FreeTicketsKey = "free_tickets";

    // Vanilla keeps the records of each type in a Java hash set, whose order decides which of two equally close ones a
    // villager takes. A set starts with 16 bins, and doubles them once more than three quarters as many records are in.
    // One of fewer than 64 bins also doubles them when a record is added to a bin that has eight.
    private const int FirstBinCount = 16;
    private const int FullBinSize = 8;
    private const int FirstTreeBinCount = 64;

    // Grouped by type in registry order, and within a type in the order of vanilla's set: by bin, then in the order they
    // were added. Vanilla walks its records by type too, but in the order of identity hashes, which no two runs share.
    // With 64 bins or more it also turns a bin that is to hold more than eight records into a tree, which isn't followed
    // here.
    private readonly List<Poi> records = [];

    // How many bins the set of a type has. Removing records never makes them fewer.
    private readonly Dictionary<PoiType, int> binCounts = [];

    // What a saved section held besides the tags read here, to be saved with it again.
    private NbtCompound? unreadTags;

    /// <summary>
    /// Whether the records are known to match the section's blocks. Block changes keep a valid section in step, and it's
    /// saved as such, so its blocks aren't looked through again when its chunk loads.
    /// </summary>
    public bool IsValid { get; set; }

    public IReadOnlyList<Poi> Records => this.records;

    /// <summary>Whether the section makes its surroundings a village: a villager holds a claim in it.</summary>
    public bool IsVillageCenter => this.records.Exists(poi => poi.IsOccupied && poi.Type.IsInTag(VillageTag));

    /// <summary>
    /// Reads a section as <see cref="Save"/> and vanilla write it. A record that can't be read, or whose type isn't
    /// registered, is left out.
    /// </summary>
    /// <returns>The section, or null if the tag has no list of records.</returns>
    public static PoiSection? Read(NbtCompound tag)
    {
        if (!tag.TryGetTag<NbtList>(RecordsKey, out var saved))
            return null;

        var section = new PoiSection
        {
            // Vanilla takes any number for a flag.
            IsValid = tag.TryGetTagValue<double>(ValidKey, out var valid) && valid != 0
        };

        foreach (var record in saved)
        {
            if (record is not NbtCompound compound || ReadRecord(compound) is not Poi poi)
                continue;

            // The first of two records of one type at a position stays, with its tickets, as in vanilla.
            if (!ReferenceEquals(section.Find(poi.Position)?.Type, poi.Type))
                section.Put(poi);
        }

        foreach (var (name, value) in tag)
        {
            if (name is RecordsKey or ValidKey)
                continue;

            section.unreadTags ??= [];
            section.unreadTags.Add(name, value);
        }

        return section;
    }

    /// <summary>
    /// The section as vanilla saves it. Vanilla leaves out a flag that's false and a count that's 0, and gives positions
    /// in the world, not in the section.
    /// </summary>
    public NbtCompound Save()
    {
        var saved = new NbtList(NbtTagType.Compound, RecordsKey);
        foreach (var poi in this.records)
        {
            saved.Add(SaveRecord(poi));
        }

        var tag = new NbtCompound();
        tag.Add(RecordsKey, saved);
        if (this.IsValid)
            tag.Add(ValidKey, new NbtTag<byte>(ValidKey, 1));

        if (this.unreadTags is not null)
        {
            foreach (var (name, value) in this.unreadTags)
            {
                tag.Add(name, value);
            }
        }

        return tag;
    }

    public Poi? Find(Vector position)
    {
        var index = this.IndexOf(position);
        return index < 0 ? null : this.records[index];
    }

    /// <summary>Adds a record, in place of any other at its position.</summary>
    public void Put(Poi poi)
    {
        this.Remove(poi.Position);

        var oldBinCount = this.binCounts.GetValueOrDefault(poi.Type, FirstBinCount);
        var binCount = oldBinCount;
        var bin = BinOf(poi, oldBinCount);
        var (typeSize, binSize) = (0, 0);
        foreach (var other in this.records)
        {
            if (!ReferenceEquals(other.Type, poi.Type))
                continue;

            typeSize++;

            // A crowded bin grows the table only while it has fewer bins than this.
            if (oldBinCount < FirstTreeBinCount && BinOf(other, oldBinCount) == bin)
                binSize++;
        }

        if (binSize >= FullBinSize && binCount < FirstTreeBinCount)
            binCount *= 2;

        if (typeSize + 1 > binCount / 4 * 3)
            binCount *= 2;

        if (binCount != oldBinCount)
            this.SortIntoBins(poi.Type, binCount);

        this.binCounts[poi.Type] = binCount;

        var order = (poi.Type.RegistryIndex, BinOf(poi, binCount));
        var next = this.records.FindIndex(other =>
            (other.Type.RegistryIndex, BinOf(other, binCount)).CompareTo(order) > 0);
        this.records.Insert(next < 0 ? this.records.Count : next, poi);
    }

    public bool Remove(Vector position)
    {
        var index = this.IndexOf(position);
        if (index < 0)
            return false;

        this.records.RemoveAt(index);
        return true;
    }

    /// <summary>Changes the free tickets of the record at a position that has one.</summary>
    public void SetFreeTickets(Vector position, int freeTickets)
    {
        var index = this.IndexOf(position);
        this.records[index] = this.records[index] with { FreeTickets = freeTickets };
    }

    /// <summary>Whether a block of the section may be a point of interest, going by its palette alone.</summary>
    public static bool MayHoldPois(ChunkSection blocks)
    {
        // A section of one state throughout, which MayHold doesn't look at.
        if (blocks.BlockStateContainer.Palette is SingleValuePalette<IBlock> { Value: IBlock only })
            return PoiType.ForState(only) is not null;

        return blocks.MayHold(stateId => TypeOf(stateId) is not null);
    }

    /// <summary>
    /// Makes the records match the blocks, which leaves the section valid: a position whose block is a point of
    /// interest keeps the record it has, with that record's type and tickets, or gets a new one, and every other record
    /// goes. Vanilla keeps the old type too, even when the block is now of another.
    /// </summary>
    /// <param name="blocks">The section's blocks.</param>
    /// <param name="origin">The position of the section's lowest corner.</param>
    public void Reconcile(ChunkSection blocks, Vector origin)
    {
        this.IsValid = true;
        var known = this.records.ToDictionary(poi => poi.Position);
        this.records.Clear();
        this.binCounts.Clear();
        if (!MayHoldPois(blocks))
            return;

        // In the order vanilla goes through the blocks, which decides the order within a bin.
        for (var z = 0; z < 16; z++)
        {
            for (var y = 0; y < 16; y++)
            {
                for (var x = 0; x < 16; x++)
                {
                    if (TypeOf(blocks.GetStateId(x, y, z)) is not PoiType type)
                        continue;

                    var position = origin + new Vector(x, y, z);
                    var isKnown = known.TryGetValue(position, out var kept);
                    this.Put(isKnown ? kept : new Poi(position, type, type.MaxTickets));
                }
            }
        }
    }

    // Free tickets are kept as they were saved, even when the type has fewer, as vanilla keeps them.
    private static Poi? ReadRecord(NbtCompound tag)
    {
        if (!tag.TryGetTag<NbtArray<int>>(PositionKey, out var position) || position.Count != 3)
            return null;

        if (!tag.TryGetTagValue<string>(TypeKey, out var id) || PoiType.Get(id) is not PoiType type)
            return null;

        var freeTickets = tag.TryGetTagValue<int>(FreeTicketsKey, out var saved) ? saved : 0;
        return new Poi(new Vector(position[0], position[1], position[2]), type, freeTickets);
    }

    private static NbtCompound SaveRecord(Poi poi)
    {
        var tag = new NbtCompound();
        var position = poi.Position;
        tag.Add(PositionKey, new NbtArray<int>(PositionKey, [position.X, position.Y, position.Z]));
        tag.Add(TypeKey, new NbtTag<string>(TypeKey, poi.Type.Id));
        if (poi.FreeTickets != 0)
            tag.Add(FreeTicketsKey, new NbtTag<int>(FreeTicketsKey, poi.FreeTickets));

        return tag;
    }

    // Moves the records of a type to where they are among more bins. Those that share a bin keep their order.
    private void SortIntoBins(PoiType type, int binCount)
    {
        var first = this.records.FindIndex(poi => ReferenceEquals(poi.Type, type));
        var sorted = this.records
            .Where(poi => ReferenceEquals(poi.Type, type))
            .OrderBy(poi => BinOf(poi, binCount))
            .ToArray();

        this.records.RemoveRange(first, sorted.Length);
        this.records.InsertRange(first, sorted);
    }

    // The bin of a record in a Java hash set with that many, a power of two: vanilla hashes a record by its position.
    private static int BinOf(Poi poi, int binCount)
    {
        var (x, y, z) = (poi.Position.X, poi.Position.Y, poi.Position.Z);
        var hash = unchecked((y + z * 31) * 31 + x);
        return (hash ^ (hash >>> 16)) & (binCount - 1);
    }

    private int IndexOf(Vector position) => this.records.FindIndex(poi => poi.Position == position);

    private static PoiType? TypeOf(int stateId) => PoiType.ForState(BlocksRegistry.Get(stateId));
}
