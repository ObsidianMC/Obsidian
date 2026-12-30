#nullable enable

using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System;
using Obsidian.API;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.Nbt;
using Obsidian.Nbt.Interfaces;
using Xunit;

namespace Obsidian.Tests;

public sealed partial class BreezeBrainReplay
{
    // The longest value a difference prints whole.
    private const int MaxPrinted = 200;

    // The capture's impact markers have no counterpart (see Exclusions).
    private static void DropImpactOrder(JsonObject expected)
    {
        var order = expected["broadcastOrder"]!.AsArray();
        for (var index = order.Count - 1; index >= 0; index--)
        {
            if (order[index]!.GetValue<string>().StartsWith("impact:", StringComparison.Ordinal))
                order.RemoveAt(index);
        }
    }

    // Takes the pending fields out of a row or a snapshot. A snapshot holds the breeze alone, so it has no field for
    // the paths that start elsewhere, and an action's path names no field; every other path must lead to a recorded
    // field.
    private static void RemovePending(JsonObject expected, bool isRow)
    {
        foreach (var pending in PendingObservations)
        {
            if (pending.Path.StartsWith("actions[]", StringComparison.Ordinal))
                continue;

            var steps = pending.Path.Split('.');
            var parent = steps[0].Replace("[]", string.Empty);
            if (!isRow && !expected.ContainsKey(parent))
                continue;

            var holder = expected[parent];
            JsonNode?[] holders = steps[0].EndsWith("[]", StringComparison.Ordinal)
                ? [.. holder!.AsArray()]
                : [holder];
            foreach (var node in holders)
            {
                Assert.True(node!.AsObject().Remove(steps[1]), $"The capture has no {pending.Path}");
            }
        }
    }

    private static void Compare(JsonNode? expected, JsonNode? actual, string field, List<string> differences) =>
        Compare(
            JsonSerializer.SerializeToElement(expected),
            JsonSerializer.SerializeToElement(actual),
            field,
            differences);

    private static void Compare(JsonElement expected, JsonElement actual, string field, List<string> differences)
    {
        if (expected.ValueKind == JsonValueKind.Object && actual.ValueKind == JsonValueKind.Object)
        {
            CompareObjects(expected, actual, field, differences);
            return;
        }

        var bothArrays = expected.ValueKind == JsonValueKind.Array && actual.ValueKind == JsonValueKind.Array;
        if (bothArrays && expected.GetArrayLength() == actual.GetArrayLength())
        {
            for (var index = 0; index < expected.GetArrayLength(); index++)
            {
                Compare(expected[index], actual[index], $"{field}[{index}]", differences);
            }

            return;
        }

        var bothNumbers = expected.ValueKind == JsonValueKind.Number && actual.ValueKind == JsonValueKind.Number;
        var equal = bothNumbers
            ? NumbersEqual(expected, actual)
            : !bothArrays && Format(expected) == Format(actual);
        if (!equal)
            differences.Add($"{field}: vanilla {Shorten(Format(expected))}, obsidian {Shorten(Format(actual))}");
    }

    private static void CompareObjects(JsonElement expected, JsonElement actual, string field, List<string> differences)
    {
        foreach (var property in expected.EnumerateObject())
        {
            var path = $"{field}.{property.Name}";
            if (actual.TryGetProperty(property.Name, out var value))
                Compare(property.Value, value, path, differences);
            else
                differences.Add($"{path}: obsidian doesn't observe it");
        }

        foreach (var property in actual.EnumerateObject())
        {
            if (!expected.TryGetProperty(property.Name, out _))
                differences.Add($"{field}.{property.Name}: vanilla doesn't record it");
        }
    }

    private static string Shorten(string value) =>
        value.Length <= MaxPrinted ? value : $"{value[..MaxPrinted]}...";

    // Integers compare exactly; other numbers as doubles, which every float the rows hold converts to exactly.
    private static bool NumbersEqual(JsonElement expected, JsonElement actual)
    {
        if (expected.TryGetInt64(out var expectedInteger) && actual.TryGetInt64(out var actualInteger))
            return expectedInteger == actualInteger;

        return expected.GetDouble() == actual.GetDouble();
    }

    private static string Format(JsonElement value) => JsonSerializer.Serialize(value);

    private static NbtCompound ParseSaved(string base64) =>
        Assert.IsType<NbtCompound>(NbtReader.ReadTag(Convert.FromBase64String(base64), true, out _));

    // Parsed NBT equality: tag types and values, compounds by key in any order, lists by element type and count, then
    // element by element.
    private static void CompareNbt(
        INbtTag expected,
        INbtTag actual,
        string field,
        List<string> differences)
    {
        if (expected.Type != actual.Type)
        {
            differences.Add($"{field}: vanilla tag {expected.Type}, Obsidian tag {actual.Type}");
            return;
        }

        if (expected is NbtCompound expectedCompound)
        {
            var actualCompound = (NbtCompound)actual;
            var expectedKeys = expectedCompound.Select(entry => entry.Key).ToHashSet();
            var actualKeys = actualCompound.Select(entry => entry.Key).ToHashSet();
            foreach (var key in expectedKeys.Union(actualKeys))
            {
                if (!expectedKeys.Contains(key) || !actualKeys.Contains(key))
                {
                    var holder = expectedKeys.Contains(key) ? "vanilla" : "Obsidian";
                    differences.Add($"{field}.{key}: only {holder} has it");
                    continue;
                }

                CompareNbt(expectedCompound[key], actualCompound[key], $"{field}.{key}", differences);
            }

            return;
        }

        if (expected is NbtList expectedList)
        {
            CompareNbtLists(expectedList, (NbtList)actual, field, differences);
            return;
        }

        var expectedValue = NbtValue(expected);
        var actualValue = NbtValue(actual);
        if (expectedValue != actualValue)
            differences.Add($"{field}: vanilla={expectedValue}, Obsidian={actualValue}");
    }

    private static void CompareNbtLists(NbtList expected, NbtList actual, string field, List<string> differences)
    {
        if (expected.ListType != actual.ListType || expected.Count != actual.Count)
        {
            differences.Add(
                $"{field}: vanilla has {expected.Count} of {expected.ListType}, "
                + $"Obsidian {actual.Count} of {actual.ListType}");
            return;
        }

        for (var index = 0; index < expected.Count; index++)
        {
            CompareNbt(expected[index], actual[index], $"{field}[{index}]", differences);
        }
    }

    // The value of a scalar or array tag. Only tags of one type are compared, so equal texts are equal values.
    private static string NbtValue(INbtTag tag) => tag switch
    {
        NbtArray<int> values => string.Join(" ", values.GetArray()),
        NbtTag<bool> flag => flag.Value ? "1" : "0",
        NbtTag<byte> value => value.Value.ToString(),
        NbtTag<int> value => value.Value.ToString(),
        NbtTag<long> value => value.Value.ToString(),
        NbtTag<string> value => value.Value ?? string.Empty,
        _ => throw new InvalidDataException($"Unexpected tag {tag}")
    };

    private static VectorD ReadVector(JsonElement values) =>
        new(values[0].GetDouble(), values[1].GetDouble(), values[2].GetDouble());

    private static Vector ReadBlock(JsonElement values) =>
        new(values[0].GetInt32(), values[1].GetInt32(), values[2].GetInt32());

    private static JsonDocument ReadFixture([CallerFilePath] string source = "") =>
        JsonDocument.Parse(File.ReadAllText(Path.Join(Path.GetDirectoryName(source), "Assets", "breeze_ticks.json")));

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
