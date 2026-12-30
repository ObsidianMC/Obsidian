using Obsidian.Registries;
using Obsidian.WorldData;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Xunit;

namespace Obsidian.Tests;

public class VanillaPoiTypeAssets
{
    [Fact]
    public void LoadsVanillaPoiTypes()
    {
        using var types = Asset("poi_types.json");
        using var registries = Asset("registry_ids.json");
        using var tags = Asset("tags.json");
        var entries = types.RootElement.GetProperty("types").EnumerateArray().ToArray();
        var registry = registries.RootElement.GetProperty("minecraft:point_of_interest_type");
        var ids = registry.EnumerateArray().Select(entry => entry.GetString()).ToArray();
        var loaded = PoiType.All;

        Assert.NotEmpty(ids);
        Assert.Equal(ids, loaded.Select(type => type.Id));
        Assert.Equal(entries.Length, loaded.Length);

        var differences = new List<string>();
        var stateIds = new HashSet<int>();
        for (var index = 0; index < loaded.Length; index++)
        {
            var type = loaded[index];
            var entry = entries[index];
            if (type.RegistryIndex != index || !ReferenceEquals(PoiType.Get(type.Id), type)
                || type.MaxTickets != entry.GetProperty("max_tickets").GetInt32()
                || type.ValidRange != entry.GetProperty("valid_range").GetInt32())
            {
                differences.Add($"Type metadata differs for {type.Id} (registry index {index}).");
            }

            CheckStates(type, entry.GetProperty("states"), stateIds, differences);
        }

        const string prefix = "point_of_interest_type/";
        var tagDefinitions = tags.RootElement.EnumerateObject()
            .Where(tag => tag.Name.StartsWith(prefix, StringComparison.Ordinal))
            .ToDictionary(tag => $"minecraft:{tag.Name[prefix.Length..]}", tag => tag.Value.GetProperty("values"));
        Assert.NotEmpty(tagDefinitions);
        foreach (var tagId in tagDefinitions.Keys)
        {
            var expected = TagMembers(tagId, tagDefinitions).ToHashSet();
            foreach (var id in expected.Where(id => PoiType.Get(id) is null))
            {
                differences.Add($"Tag {tagId} refers to an unknown type {id}.");
            }

            foreach (var type in loaded.Where(type => type.IsInTag(tagId) != expected.Contains(type.Id)))
            {
                differences.Add($"Tag {tagId} membership differs for {type.Id}.");
            }
        }

        Assert.NotEmpty(stateIds);
        Assert.True(differences.Count == 0, string.Join(Environment.NewLine, differences));
    }

    private static void CheckStates(PoiType type, JsonElement entries, HashSet<int> stateIds, List<string> differences)
    {
        if (entries.GetArrayLength() != type.MatchingStates.Length)
        {
            differences.Add($"Matching state count differs for {type.Id}.");
            return;
        }

        for (var index = 0; index < type.MatchingStates.Length; index++)
        {
            var expected = entries[index];
            var state = type.MatchingStates[index];
            var properties = state.GetProperties();
            var expectedProperties = expected.GetProperty("properties").EnumerateObject().ToArray();
            var propertiesMatch = expectedProperties.All(property =>
                properties.GetValueOrDefault(property.Name) == property.Value.GetString());
            if (state.UnlocalizedName != expected.GetProperty("id").GetString()
                || properties.Count != expectedProperties.Length
                || !propertiesMatch)
            {
                differences.Add($"State {expected} did not resolve exactly for {type.Id}.");
            }

            if (!stateIds.Add(state.GetHashCode()) || !ReferenceEquals(PoiType.ForState(state), type))
            {
                differences.Add($"State {expected} has a duplicate or mismatched reverse lookup for {type.Id}.");
            }
        }
    }

    private static IEnumerable<string> TagMembers(string tagId, Dictionary<string, JsonElement> definitions)
    {
        foreach (var entry in definitions[tagId].EnumerateArray())
        {
            var value = entry.GetString()!;
            if (!value.StartsWith('#'))
            {
                yield return value;
                continue;
            }

            foreach (var id in TagMembers(value[1..], definitions))
            {
                yield return id;
            }
        }
    }

    private static JsonDocument Asset(string name)
    {
        using var stream = typeof(Server).Assembly.GetManifestResourceStream($"Obsidian.Assets.{name}")
            ?? throw new InvalidOperationException($"The vanilla asset {name} is missing.");
        return JsonDocument.Parse(stream);
    }
}
