using System.Collections.Frozen;
using System.Text.Json;

namespace Obsidian.WorldData;

/// <summary>A built-in point-of-interest type and its matching block states, from the vanilla assets.</summary>
internal sealed class PoiType
{
    private static readonly Lazy<Metadata> metadata = new(Load);

    public string Id { get; }

    public int RegistryIndex { get; }

    public int MaxTickets { get; }

    public int ValidRange { get; }

    public ImmutableArray<IBlock> MatchingStates { get; }

    public static ImmutableArray<PoiType> All => metadata.Value.Types;

    private PoiType(string id, int registryIndex, int maxTickets, int validRange, ImmutableArray<IBlock> matchingStates)
    {
        this.Id = id;
        this.RegistryIndex = registryIndex;
        this.MaxTickets = maxTickets;
        this.ValidRange = validRange;
        this.MatchingStates = matchingStates;
    }

    /// <summary>Finds a type by its namespaced id, or returns null if the id is unknown.</summary>
    public static PoiType? Get(string id) => metadata.Value.ById.GetValueOrDefault(id);

    /// <summary>Finds the POI type for this exact block state, or returns null if it has none.</summary>
    public static PoiType? ForState(IBlock state) => metadata.Value.ByState.GetValueOrDefault(state.GetHashCode());

    /// <summary>Checks membership in a namespaced vanilla POI type tag, including nested tags.</summary>
    public bool IsInTag(string tagId) =>
        metadata.Value.Tags.TryGetValue(tagId, out var members) && members.Contains(this);

    private static Metadata Load()
    {
        using var document = ReadAsset("poi_types.json");
        var types = ImmutableArray.CreateBuilder<PoiType>();
        var byState = new Dictionary<int, PoiType>();
        foreach (var entry in document.RootElement.GetProperty("types").EnumerateArray())
        {
            var states = entry.GetProperty("states").EnumerateArray().Select(ReadState).ToImmutableArray();
            var type = new PoiType(
                entry.GetProperty("id").GetString()!,
                entry.GetProperty("index").GetInt32(),
                entry.GetProperty("max_tickets").GetInt32(),
                entry.GetProperty("valid_range").GetInt32(),
                states);
            types.Add(type);
            foreach (var state in states)
            {
                byState.Add(state.GetHashCode(), type);
            }
        }

        var byId = types.ToFrozenDictionary(type => type.Id);
        return new Metadata(types.ToImmutable(), byId, byState.ToFrozenDictionary(), LoadTags(byId));
    }

    private static IBlock ReadState(JsonElement entry)
    {
        var name = entry.GetProperty("id").GetString()!;
        var properties = entry.GetProperty("properties").EnumerateObject()
            .ToDictionary(property => property.Name, property => property.Value.GetString()!);
        return BlockStateProperties.GetState(name, properties);
    }

    private static FrozenDictionary<string, FrozenSet<PoiType>> LoadTags(FrozenDictionary<string, PoiType> byId)
    {
        using var document = ReadAsset("tags.json");
        const string prefix = "point_of_interest_type/";
        var definitions = document.RootElement.EnumerateObject()
            .Where(tag => tag.Name.StartsWith(prefix, StringComparison.Ordinal))
            .ToDictionary(tag => $"minecraft:{tag.Name[prefix.Length..]}", tag => tag.Value.GetProperty("values"));
        var tags = new Dictionary<string, FrozenSet<PoiType>>();
        foreach (var tagId in definitions.Keys)
        {
            Resolve(tagId);
        }

        return tags.ToFrozenDictionary();

        FrozenSet<PoiType> Resolve(string tagId)
        {
            if (tags.TryGetValue(tagId, out var resolved))
                return resolved;

            var members = new HashSet<PoiType>();
            foreach (var entry in definitions[tagId].EnumerateArray())
            {
                var id = entry.GetString()!;
                if (id.StartsWith('#'))
                {
                    members.UnionWith(Resolve(id[1..]));
                }
                else
                {
                    members.Add(byId[id]);
                }
            }

            return tags[tagId] = members.ToFrozenSet();
        }
    }

    private static JsonDocument ReadAsset(string name)
    {
        using var stream = typeof(PoiType).Assembly.GetManifestResourceStream($"Obsidian.Assets.{name}")
            ?? throw new InvalidOperationException($"Missing {name} asset.");
        return JsonDocument.Parse(stream);
    }

    private sealed record Metadata(
        ImmutableArray<PoiType> Types,
        FrozenDictionary<string, PoiType> ById,
        FrozenDictionary<int, PoiType> ByState,
        FrozenDictionary<string, FrozenSet<PoiType>> Tags);
}
