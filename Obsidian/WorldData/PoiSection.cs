using Obsidian.ChunkData;

namespace Obsidian.WorldData;

/// <summary>The points of interest of one 16-block section. <see cref="PoiIndex"/> guards it with its lock.</summary>
internal sealed class PoiSection
{
    private const string VillageTag = "minecraft:village";

    // Grouped by type in registry order, and in the order they were added within a type. Vanilla walks its records
    // by type too, but in the order of identity hashes, which no two runs share.
    private readonly List<Poi> records = [];

    /// <summary>
    /// Whether the records were compared with the section's blocks. From then on block changes keep them in step.
    /// </summary>
    public bool IsReconciled { get; private set; }

    public IReadOnlyList<Poi> Records => this.records;

    /// <summary>Whether the section makes its surroundings a village: a villager holds a claim in it.</summary>
    public bool IsVillageCenter => this.records.Exists(poi => poi.IsOccupied && poi.Type.IsInTag(VillageTag));

    public Poi? Find(Vector position)
    {
        var index = this.IndexOf(position);
        return index < 0 ? null : this.records[index];
    }

    /// <summary>Adds a record, in place of any other at its position.</summary>
    public void Put(Poi poi)
    {
        this.Remove(poi.Position);

        var next = this.records.FindIndex(other => other.Type.RegistryIndex > poi.Type.RegistryIndex);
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

    /// <summary>
    /// Makes the records match the blocks: a position whose block is a point of interest keeps the record it has,
    /// with that record's type and tickets, or gets a new one, and every other record goes.
    /// </summary>
    /// <param name="blocks">The section's blocks.</param>
    /// <param name="origin">The position of the section's lowest corner.</param>
    public void Reconcile(ChunkSection blocks, Vector origin)
    {
        this.IsReconciled = true;
        var known = this.records.ToDictionary(poi => poi.Position);
        this.records.Clear();
        if (!blocks.MayHold(stateId => TypeOf(stateId) is not null))
            return;

        for (var y = 0; y < 16; y++)
        {
            for (var z = 0; z < 16; z++)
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

    private int IndexOf(Vector position) => this.records.FindIndex(poi => poi.Position == position);

    private static PoiType? TypeOf(int stateId) => PoiType.ForState(BlocksRegistry.Get(stateId));
}
