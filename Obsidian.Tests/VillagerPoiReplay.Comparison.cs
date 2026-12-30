#nullable enable

using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.Nbt;
using Obsidian.Nbt.Interfaces;

namespace Obsidian.Tests;

public sealed partial class VillagerPoiReplay
{
    // The longest value a difference prints whole.
    private const int MaxPrinted = 200;

    private const string HomeMemory = "minecraft:home";
    private const string BlockedMemory = "minecraft:cant_reach_walk_target_since";

    // The tags of a saved villager the capture records.
    private static readonly string[] savedKeys =
    [
        "Brain", "VillagerData", "VillagerDataFinalized", "Xp", "Age", "FoodLevel", "LastRestock", "LastGossipDecay",
        "RestocksToday", "Gossips", "Offers"
    ];

    // The scenarios that don't match vanilla yet, with the tick and path of the first field that differs. The test
    // fails when one of these matches, so that it's taken out, and when a scenario that isn't here differs. A field
    // that moved is only printed, for whoever moved it to update here.
    private static readonly Dictionary<string, string> NotYetBuilt = new()
    {
        ["job_claim"] = "0 pois[].type",
        ["one_job_two_adults"] = "0 pois[].type",
        ["duplicate_job_prefers_more_xp"] = "0 pois[].type",
        ["job_break_untrained"] = "0 pois[].type",
        ["job_break_trained"] = "0 pois[].type",
        ["bed_claim_and_occupancy"] = "0 pois[].sectionsToVillage",
        ["bed_break_clears_home"] = "0 pois[].sectionsToVillage",
        ["meeting_claim"] = "0 pois[].type",
        ["unreachable_job_retry"] = "0 pois[].type",
        ["potential_job_timeout"] = "0 pois[].type",
        ["death_releases_claims"] = "0 pois[].type",
        ["death_releases_potential_job"] = "0 pois[].type",
        ["discard_retains_claims"] = "0 pois[].type",
        ["reload_retains_claims"] = "0 pois[].type",
        ["baby_bed_no_job_or_bell"] = "0 pois[].type",
        ["nitwit_bed_and_bell"] = "0 pois[].type",
        ["bell_last_ticket"] = "0 pois[].type",
        ["poi_region_entity_first"] = "0 pois[].type",
        ["poi_region_region_first"] = "0 pois[].type",
        ["job_mixed_candidates"] = "0 pois[].type",
        ["job_retry_progression"] = "0 pois[].type",
        ["occupied_beds_fill_candidate_batch"] = "0 pois[].sectionsToVillage",
        ["job_equal_path_tie"] = "0 pois[].type",
        ["job_scan_radius"] = "0 pois[].type",
        ["job_scan_outside_radius"] = "0 pois[].type",
        ["yield_job_none"] = "0 pois[].type",
        ["yield_job_different"] = "0 pois[].type",
        ["yield_job_same"] = "0 pois[].type",
        ["blocked_home_deadline"] = "0 pois[].sectionsToVillage",
        ["occupied_home_villager"] = "0 pois[].sectionsToVillage",
        ["occupied_home_player"] = "0 pois[].sectionsToVillage",
        ["duplicate_equal_xp"] = "0 pois[].type",
        ["duplicate_equal_xp_reverse"] = "0 pois[].type",
        ["baby_takes_free_home"] = "0 pois[].sectionsToVillage",
        ["baby_grows_with_home"] = "0 pois[].sectionsToVillage",
        ["poi_distance_graph"] = "0 pois[].type",
        ["potential_removed_before_promotion"] = "0 pois[].type",
        ["potential_retyped_before_promotion"] = "0 pois[].type",
        ["potential_interrupted_by_refresh"] = "0 pois[].type",
        ["potential_reloaded_during_pursuit"] = "0 pois[].type",
        ["level_two_without_xp"] = "1 levelDraws",
        ["home_validation_radius"] = "0 pois[].sectionsToVillage",
        ["job_promotion_radius"] = "0 pois[].type",
        ["job_retry_batch"] = "0 pois[].type",
        ["job_same_pop_tie"] = "0 pois[].sectionsToVillage",
        ["blocked_home_other_dimension"] = "0 pois[].sectionsToVillage",
    };

    /// <summary>The first difference of one field, with the array places left out of its path.</summary>
    private sealed record Difference(int Tick, string Path, string Text);

    /// <summary>What a scenario's replay found.</summary>
    private sealed class Result
    {
        private readonly HashSet<string> seen = [];

        /// <summary>Each field's first difference, in the order they were found.</summary>
        public List<Difference> Differences { get; } = [];

        /// <summary>What broke the replay itself.</summary>
        public string? Stopped { get; set; }

        public void Add(int tick, string path, string vanilla, string obsidian)
        {
            var field = ArrayPlaces().Replace(path, "[]");
            if (!this.seen.Add(field))
                return;

            this.Differences.Add(new Difference(
                tick,
                field,
                $"tick {tick} {path}: vanilla {Shorten(vanilla)}, obsidian {Shorten(obsidian)}"));
        }

        public void CompareObjects(JsonObject expected, JsonObject actual, int tick, string? prefix)
        {
            foreach (var (name, vanilla) in expected)
            {
                var path = prefix is null ? name : $"{prefix}.{name}";
                if (actual.TryGetPropertyValue(name, out var obsidian))
                    this.Compare(vanilla, obsidian, tick, path);
                else
                    this.Add(tick, path, Format(vanilla), "doesn't observe it");
            }

            foreach (var (name, obsidian) in actual)
            {
                if (!expected.ContainsKey(name))
                    this.Add(tick, prefix is null ? name : $"{prefix}.{name}", "doesn't record it", Format(obsidian));
            }
        }

        private void Compare(JsonNode? expected, JsonNode? actual, int tick, string path)
        {
            if (expected is JsonObject expectedObject && actual is JsonObject actualObject)
            {
                this.CompareObjects(expectedObject, actualObject, tick, path);
                return;
            }

            if (expected is JsonArray expectedArray
                && actual is JsonArray actualArray
                && expectedArray.Count == actualArray.Count)
            {
                for (var index = 0; index < expectedArray.Count; index++)
                {
                    this.Compare(expectedArray[index], actualArray[index], tick, $"{path}[{index}]");
                }
                return;
            }

            var vanilla = Format(expected);
            var obsidian = Format(actual);
            if (vanilla != obsidian && !NumbersEqual(expected, actual, vanilla, obsidian))
                this.Add(tick, path, vanilla, obsidian);
        }
    }

    private sealed partial class ScenarioRun
    {
        // What the doc compares of a row after the scenario's last whole one: each villager's activity and HOME, the
        // POI fields, and in the scenarios that are about them the unreachable stamp and the sleeper's pose.
        private JsonObject Project(JsonObject row)
        {
            var projected = this.ProjectActor(row);
            var others = row["actors"]!.AsArray().Select(actor => (JsonNode)this.ProjectActor(actor!.AsObject()));
            projected["actors"] = new JsonArray([.. others]);

            foreach (var field in new[] { "pois", "poisAfterActions", "remoteHome", "remoteHomeAfterActions" })
            {
                if (row.TryGetPropertyValue(field, out var value))
                    projected[field] = value?.DeepClone();
            }

            var sleeps = row["results"]!.AsArray()
                .Where(result => result!["kind"]!.GetValue<string>() == "sleep_player")
                .Select(result => result!.DeepClone());
            projected["results"] = new JsonArray([.. sleeps]);
            return projected;
        }

        private JsonObject ProjectActor(JsonObject actor)
        {
            var brain = actor["brain"]!;
            var projected = new JsonObject
            {
                ["brain.activity"] = brain["activity"]?.DeepClone(),
                [$"brain.memories.{HomeMemory}"] = brain["memories"]![HomeMemory]?.DeepClone()
            };

            if (this.name.StartsWith("blocked_home", StringComparison.Ordinal))
                projected[$"brain.memories.{BlockedMemory}"] = brain["memories"]![BlockedMemory]?.DeepClone();
            if (this.IsPutToSleep(actor["id"]!.GetValue<int>()))
                projected["pose"] = actor["pose"]!.DeepClone();

            return projected;
        }

        private bool IsPutToSleep(int id) => input.GetProperty("actions").EnumerateArray().Any(action =>
            action.GetProperty("kind").GetString() == "sleep_villager"
            && action.GetProperty("actor").GetInt32() == id);
    }

    // Vanilla lists retry markers and a section's POI records in the order of its own maps. Both are compared by
    // position, so each list becomes an object named by it.
    private static void KeyUnorderedLists(JsonNode? node)
    {
        if (node is JsonArray array)
        {
            foreach (var item in array)
            {
                KeyUnorderedLists(item);
            }
            return;
        }

        if (node is not JsonObject row)
            return;

        foreach (var (name, value) in row.ToArray())
        {
            if (name is "markers" or "Records" && value is JsonArray entries)
                row[name] = KeyedByPosition(entries);
            else
                KeyUnorderedLists(value);
        }
    }

    private static JsonObject KeyedByPosition(JsonArray entries)
    {
        var keyed = new JsonObject();
        foreach (var entry in entries)
        {
            keyed.Add(PositionKey(entry!["pos"]!), entry.DeepClone());
        }
        return keyed;
    }

    // A marker's position is a JSON array and a record's the text of an NBT array.
    private static string PositionKey(JsonNode position) => position is JsonArray values
        ? string.Join(',', values.Select(value => (long)double.Parse(Format(value), CultureInfo.InvariantCulture)))
        : position.GetValue<string>();

    private static string Format(JsonNode? value) => value?.ToJsonString() ?? "null";

    private static string Shorten(string value) =>
        value.Length <= MaxPrinted ? value : $"{value[..MaxPrinted]}...";

    // Two spellings of one number are equal, at the precision Obsidian observes the field with. Integers compare
    // exactly, as a sound's seed doesn't fit a double.
    private static bool NumbersEqual(JsonNode? expected, JsonNode? actual, string vanilla, string obsidian)
    {
        if (expected?.GetValueKind() != JsonValueKind.Number || actual?.GetValueKind() != JsonValueKind.Number)
            return false;

        if (long.TryParse(vanilla, out _) && long.TryParse(obsidian, out _))
            return false;

        if (actual.AsValue().TryGetValue<float>(out var single))
            return float.Parse(vanilla, CultureInfo.InvariantCulture) == single;

        return double.Parse(vanilla, CultureInfo.InvariantCulture)
            == double.Parse(obsidian, CultureInfo.InvariantCulture);
    }

    private static JsonObject SavedState(NbtCompound tag)
    {
        var row = new JsonObject();
        foreach (var key in savedKeys)
        {
            row[key] = tag.TryGetTag(key, out var value) ? TypedNbt(value) : null;
        }
        return row;
    }

    // NBT as the capture writes it: compounds and lists as JSON's, every other tag as its SNBT text.
    private static JsonNode TypedNbt(INbtTag tag)
    {
        if (tag is NbtCompound compound)
        {
            var row = new JsonObject();
            foreach (var (key, value) in compound.OrderBy(entry => entry.Key, StringComparer.Ordinal))
            {
                row[key] = TypedNbt(value);
            }
            return row;
        }

        if (tag is NbtList list)
            return new JsonArray([.. list.Select(TypedNbt)]);

        return JsonValue.Create(tag switch
        {
            NbtArray<int> values => $"[I;{string.Join(",", values.GetArray())}]",
            NbtTag<bool> flag => flag.Value ? "1b" : "0b",
            NbtTag<byte> value => $"{unchecked((sbyte)value.Value)}b",
            NbtTag<short> value => $"{value.Value}s",
            NbtTag<int> value => value.Value.ToString(CultureInfo.InvariantCulture),
            NbtTag<long> value => $"{value.Value}L",
            NbtTag<float> value => $"{Decimal(value.Value.ToString("R", CultureInfo.InvariantCulture))}f",
            NbtTag<double> value => $"{Decimal(value.Value.ToString("R", CultureInfo.InvariantCulture))}d",
            NbtTag<string> value => $"\"{value.Value}\"",
            _ => throw new InvalidDataException($"Unexpected tag {tag}")
        });

        static string Decimal(string number) => number.Contains('.') ? number : $"{number}.0";
    }

    private static JsonDocument ReadFixture([CallerFilePath] string source = "") => JsonDocument.Parse(
        File.ReadAllText(Path.Join(Path.GetDirectoryName(source), "Assets", "villager_poi_ticks.json")));

    [GeneratedRegex(@"\[\d+\]")]
    private static partial Regex ArrayPlaces();

    /// <summary>A Java-compatible random that records each draw's bits and value.</summary>
    private sealed class TickRandom(long seed) : LegacyRandomSource(seed)
    {
        public List<(int Bits, int Value)> Draws { get; } = [];

        public override int Next(int bits)
        {
            var value = base.Next(bits);
            this.Draws.Add((bits, value));
            return value;
        }

        public int Peek() => new LegacyRandomSource(this.State ^ 0x5DEECE66DL).NextInt();
    }
}
