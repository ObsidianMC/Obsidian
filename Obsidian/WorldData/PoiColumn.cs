using Obsidian.Nbt;
using System.Globalization;
using System.IO;

namespace Obsidian.WorldData;

/// <summary>
/// The points of interest of a chunk, section by section, as they're saved together.
/// <see cref="PoiIndex"/> guards it with its lock.
/// </summary>
/// <param name="bottomSection">The Y of the lowest section.</param>
/// <param name="sectionCount">How many sections the level is high.</param>
internal sealed class PoiColumn(int bottomSection, int sectionCount)
{
    // Vanilla's names in a chunk's entry.
    private const string DataVersionKey = "DataVersion";
    private const string SectionsKey = "Sections";

    // What a saved entry held besides the tags read here, to be saved with it again.
    private NbtCompound? unreadTags;

    /// <summary>The sections from the lowest up. One that never had a point of interest is null, and isn't saved.</summary>
    public PoiSection?[] Sections { get; } = new PoiSection?[sectionCount];

    /// <summary>Whether it changed since it was last taken for a save.</summary>
    public bool IsUnsaved { get; set; }

    /// <summary>How many saves of it are being written.</summary>
    public int Writes { get; set; }

    /// <summary>Reads a chunk's entry as <see cref="Save"/> and vanilla write it.</summary>
    /// <remarks>
    /// Nothing upgrades the entries of an older version, so their sections count as not valid: the blocks decide what's
    /// in them, and the records that are still where a point of interest is keep their tickets.
    /// </remarks>
    public static PoiColumn Read(NbtCompound tag, int bottomSection, int sectionCount)
    {
        var column = new PoiColumn(bottomSection, sectionCount);
        var version = tag.TryGetTagValue<int>(DataVersionKey, out var saved) ? saved : 0;
        column.IsUnsaved = version != ServerConstants.DataVersion;

        if (tag.TryGetTag<NbtCompound>(SectionsKey, out var sections))
        {
            for (var index = 0; index < sectionCount; index++)
            {
                if (!sections.TryGetTag<NbtCompound>(NameOf(bottomSection + index), out var section))
                    continue;

                var read = PoiSection.Read(section);
                if (read is not null && version < ServerConstants.DataVersion)
                    read.IsValid = false;

                column.Sections[index] = read;
            }
        }

        foreach (var (name, value) in tag)
        {
            if (name is DataVersionKey or SectionsKey)
                continue;

            column.unreadTags ??= [];
            column.unreadTags.Add(name, value);
        }

        return column;
    }

    /// <summary>The chunk's entry as vanilla writes it, uncompressed.</summary>
    public byte[] Save()
    {
        var sections = new NbtCompound(SectionsKey);
        for (var index = 0; index < this.Sections.Length; index++)
        {
            if (this.Sections[index] is PoiSection section)
                sections.Add(NameOf(bottomSection + index), section.Save());
        }

        using var stream = new MemoryStream();
        using (var writer = new NbtWriterStream(stream, NbtCompression.None, ""))
        {
            writer.WriteInt(DataVersionKey, ServerConstants.DataVersion);
            writer.WriteTag(sections);
            if (this.unreadTags is not null)
                writer.WriteEntries(this.unreadTags);

            writer.EndCompound();
            writer.TryFinish();
        }

        // Still readable once the writer closed the stream.
        return stream.ToArray();
    }

    private static string NameOf(int sectionY) => sectionY.ToString(CultureInfo.InvariantCulture);
}
