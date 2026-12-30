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
using Obsidian.API;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.Nbt;
using Obsidian.Nbt.Interfaces;

namespace Obsidian.Tests;

public sealed partial class WardenBrainReplay
{
    // The longest value a difference prints whole.
    private const int MaxPrinted = 200;

    // Vanilla's keys of the saved warden the capture projects.
    private static readonly string[] SavedKeys = ["Brain", "anger", "listener", "Pose", "PersistenceRequired"];

    /// <summary>The first difference of one field, with the array places left out of its path.</summary>
    private sealed record Difference(int Tick, string Path, string Text)
    {
        public bool IsPending { get; } = PendingObservations.Any(pending => pending.Covers(Path));
    }

    /// <summary>What a scenario's replay found.</summary>
    private sealed class Result
    {
        private readonly HashSet<string> seen = [];

        /// <summary>Each field's first difference, in the order they were found.</summary>
        public List<Difference> Differences { get; } = [];

        /// <summary>The action or state the replay can't drive yet, which ended the scenario early.</summary>
        public string? Unsupported { get; set; }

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

        public void Compare(JsonNode? expected, JsonNode? actual, int tick, string path)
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
            if (vanilla == obsidian || NumbersEqual(expected, actual, vanilla, obsidian))
                return;

            this.Add(tick, path, vanilla, obsidian);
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
    }

    private static string Format(JsonNode? value) => value?.ToJsonString() ?? "null";

    private static string Shorten(string value) =>
        value.Length <= MaxPrinted ? value : $"{value[..MaxPrinted]}...";

    // Two spellings of one number are equal. Integers compare exactly, as a sound's seed doesn't fit a double.
    private static bool NumbersEqual(JsonNode? expected, JsonNode? actual, string vanilla, string obsidian)
    {
        if (expected?.GetValueKind() != JsonValueKind.Number || actual?.GetValueKind() != JsonValueKind.Number)
            return false;

        if (long.TryParse(vanilla, out _) && long.TryParse(obsidian, out _))
            return false;

        return double.Parse(vanilla, CultureInfo.InvariantCulture)
            == double.Parse(obsidian, CultureInfo.InvariantCulture);
    }

    // Vanilla counts a player's damage cooldown from 20 and lets every hit through at 10 or less (see Exclusions).
    private static void DropOpenCooldown(JsonArray actors)
    {
        foreach (var actor in actors)
        {
            if (actor!["type"]!.GetValue<string>() == "minecraft:player")
                actor["damageCooldown"] = Math.Max(0, actor["damageCooldown"]!.GetValue<int>() - 10);
        }
    }

    // Names each actor by its type and id, so that a difference says whose it is, and keeps their order apart.
    private static JsonObject ActorsByName(JsonArray actors)
    {
        var named = new JsonObject();
        var order = new JsonArray();
        foreach (var actor in actors)
        {
            var type = actor!["type"]!.GetValue<string>().Replace("minecraft:", string.Empty);
            var name = $"{type}#{actor["id"]}";
            order.Add(name);
            var compared = actor.DeepClone().AsObject();
            if (type == "armor_stand")
                DropStandClocks(compared);

            named[name] = compared;
        }

        named["order"] = order;
        return named;
    }

    // What Obsidian's armour stand has no member for or doesn't model, and never changes in the capture (see
    // Exclusions).
    private static void DropStandClocks(JsonObject stand)
    {
        stand.Remove("draws");
        stand.Remove("next");
        stand.Remove("damageCooldown");
        stand["motion"]![1] = null;
    }

    // Splits a recipient's stream by kind, so that each kind's first difference is known, and keeps the stream's
    // order in a list of what each item is.
    private static JsonObject EmissionsByKind(JsonArray emissions)
    {
        var order = new JsonArray();
        var byKind = new JsonObject { ["order"] = order };
        foreach (var kind in EmissionKinds)
        {
            byKind[kind] = new JsonArray();
        }

        foreach (var emission in emissions)
        {
            var kind = emission!["kind"]!.GetValue<string>();
            order.Add(emission["id"] is JsonNode id ? $"{kind}:{id}" : kind);
            byKind[kind]!.AsArray().Add(emission.DeepClone());
        }

        return byKind;
    }

    // A suspect list's order isn't part of the save's meaning.
    private static void SortSuspects(JsonObject saved)
    {
        if (saved["anger"] is not JsonObject anger || anger["suspects"] is not JsonArray suspects)
            return;

        var sorted = suspects
            .Select(suspect => suspect!.DeepClone())
            .OrderBy(suspect => suspect["uuid"]?.ToJsonString(), StringComparer.Ordinal)
            .ThenBy(suspect => suspect["anger"]?.ToJsonString(), StringComparer.Ordinal)
            .ToArray();
        anger["suspects"] = new JsonArray([.. sorted]);
    }

    private static JsonObject SavedState(NbtCompound tag)
    {
        var row = new JsonObject();
        foreach (var key in SavedKeys)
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
            NbtTag<byte> value => $"{value.Value}b",
            NbtTag<int> value => value.Value.ToString(CultureInfo.InvariantCulture),
            NbtTag<long> value => $"{value.Value}L",
            NbtTag<float> value => $"{Decimal(value.Value.ToString("R", CultureInfo.InvariantCulture))}f",
            NbtTag<double> value => $"{Decimal(value.Value.ToString("R", CultureInfo.InvariantCulture))}d",
            NbtTag<string> value => $"\"{value.Value}\"",
            _ => throw new InvalidDataException($"Unexpected tag {tag}")
        });

        static string Decimal(string number) => number.Contains('.') ? number : $"{number}.0";
    }

    private static VectorD ReadVector(JsonElement values) =>
        new(values[0].GetDouble(), values[1].GetDouble(), values[2].GetDouble());

    private static Vector ReadBlock(JsonElement values) =>
        new(values[0].GetInt32(), values[1].GetInt32(), values[2].GetInt32());

    private static JsonNode? ReadNode(JsonElement source, string name) =>
        JsonNode.Parse(source.GetProperty(name).GetRawText());

    private static JsonDocument ReadFixture([CallerFilePath] string source = "") =>
        JsonDocument.Parse(File.ReadAllText(Path.Join(Path.GetDirectoryName(source), "Assets", "warden_ticks.json")));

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
