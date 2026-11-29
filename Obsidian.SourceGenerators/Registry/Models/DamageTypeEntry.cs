namespace Obsidian.SourceGenerators.Registry.Models;

/// <summary>Damage-type codec ids, so damage tags use the same ids as CodecRegistry.DamageType.</summary>
internal sealed class DamageTypeEntry(string tag, int registryId) : ITaggable
{
    public string Tag { get; } = tag;

    public string Type => "damage_type";

    public string Parent => "damage_type";

    public string GetTagValue() => registryId.ToString();
}
