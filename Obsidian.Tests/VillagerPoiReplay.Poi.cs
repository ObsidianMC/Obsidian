#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Obsidian.API;
using Obsidian.API.Configuration;
using Obsidian.API.Registries;
using Obsidian.Registries;
using Obsidian.Tests.Fakes;
using Obsidian.WorldData;
using Obsidian.WorldData.Generators;
using Xunit;
using Dimension = Obsidian.WorldData.Dimension;

namespace Obsidian.Tests;

public sealed partial class VillagerPoiReplay
{
    private const string HomeType = "minecraft:home";

    // A record's fields, which a watched position without one leaves out, and the distances every position has.
    private static readonly string[] recordFields = ["type", "capacity", "freeTickets"];
    private static readonly string[] distanceFields = ["sectionsToVillage", "adjacentSectionsToVillage"];

    private sealed partial class ScenarioRun
    {
        // The snapshot from before the first row, which CheckPois compares together with that row.
        private JsonObject? spawnPois;
        private JsonNode? remoteHomeAfterActions;

        // What CheckPois compares with, and whether it's done: a villager of the capture claimed or released something.
        private JsonObject? lastVanillaPois;
        private bool isVillagerActing;

        // The storage actions aren't built, so between these two the capture has no records of a chunk Obsidian keeps.
        private bool isChunkEvicted;

        private void TakeSetupTickets()
        {
            foreach (var state in input.GetProperty("states").EnumerateArray())
            {
                if (!state.TryGetProperty("taken", out var taken))
                    continue;

                for (var ticket = 0; ticket < taken.GetInt32(); ticket++)
                {
                    this.ChangeTicket(ReadBlock(state.GetProperty("pos")), take: true);
                }
            }
        }

        private void ChangeTicket(Vector position, bool take)
        {
            var isChanged = take ? this.world.Pois.TryTake(position) : this.world.Pois.Release(position);
            Assert.True(isChanged, $"No ticket to {(take ? "take" : "release")} at {position}");
        }

        // A home that only the other dimension's index knows of, with its ticket taken. No block or chunk backs it.
        private void AddRemoteHome()
        {
            if (!input.TryGetProperty("remoteHome", out var remote))
                return;

            var identifier = remote.GetProperty("dimension").GetString()!;
            var level = new Dimension(
                NullLogger<Dimension>.Instance,
                this.world.PacketBroadcaster,
                new TestOptionsMonitor<ServerConfiguration>(new ServerConfiguration()),
                this.world.EventDispatcher,
                new EmptyWorldGenerator(),
                identifier,
                this.world);
            level.Initialize(CodecRegistry.Dimensions.All[identifier]);
            this.world.RegisterDimension(level);

            var position = ReadBlock(remote.GetProperty("pos"));
            Assert.True(level.Pois.Add(position, PoiType.Get(HomeType)!));
            Assert.True(level.Pois.TryTake(position));
        }

        // The POI fields of the spawn snapshot and of every row.
        private void ObservePoiFields(JsonObject row)
        {
            row["pois"] = this.ObserveWatchedPois();
            if (this.ObserveRemoteHome() is JsonObject remoteHome)
                row["remoteHome"] = remoteHome;

            if (input.TryGetProperty("graphSections", out var sections))
            {
                var distances = sections.EnumerateArray()
                    .Select(section => this.world.Pois.SectionsToVillage(ReadBlock(section) * 16))
                    .Select(distance => (JsonNode)distance);
                row["graphDistances"] = new JsonArray([.. distances]);
            }

            this.spawnPois ??= row.DeepClone().AsObject();
        }

        // The watched positions between a row's actions and its ticks.
        private JsonArray ObservePois()
        {
            this.remoteHomeAfterActions = this.ObserveRemoteHome();
            return this.ObserveWatchedPois();
        }

        // The watched positions in the scenario's order.
        private JsonArray ObserveWatchedPois()
        {
            var rows = new JsonArray();
            foreach (var state in input.GetProperty("states").EnumerateArray())
            {
                if (!state.TryGetProperty("watch", out var watch) || !watch.GetBoolean())
                    continue;

                var position = ReadBlock(state.GetProperty("pos"));
                var block = this.world.BlockUpdates.GetBlock(position)!;
                var row = new JsonObject
                {
                    ["pos"] = Point((VectorD)position),
                    ["block"] = BlockName(block)
                };
                if (block.GetProperties().Any(property => property.Key == "occupied"))
                    row["bedOccupied"] = block.GetProperty("occupied") == "true";

                AddRecord(row, this.world.Pois.Find(position));
                row["sectionsToVillage"] = this.world.Pois.SectionsToVillage(position);
                row["adjacentSectionsToVillage"] = this.world.Pois.SectionsToVillage(position + new Vector(0, 0, 16));
                rows.Add(row);
            }

            return rows;
        }

        private JsonObject? ObserveRemoteHome()
        {
            if (!input.TryGetProperty("remoteHome", out var remote))
                return null;

            var identifier = remote.GetProperty("dimension").GetString()!;
            var level = Assert.IsType<Dimension>(this.world.GetLevel(identifier));
            var position = ReadBlock(remote.GetProperty("pos"));
            var row = new JsonObject
            {
                ["dimension"] = identifier,
                ["pos"] = Point((VectorD)position)
            };
            AddRecord(row, level.Pois.Find(position));
            return row;
        }

        private static void AddRecord(JsonObject row, Poi? record)
        {
            if (record is not Poi poi)
                return;

            row["type"] = poi.Type.Id;
            row["capacity"] = poi.Type.MaxTickets;
            row["freeTickets"] = poi.FreeTickets;
        }

        // Compares the POI fields up to the capture's first claim or release by a villager, which until the brain is
        // whole Obsidian can't follow. Any difference before that fails the test, listed in NotYetBuilt or not. The
        // row of that claim is still compared as its actions left it.
        private void CheckPois(JsonObject expected, JsonObject actual, int tick)
        {
            if (this.remoteHomeAfterActions is JsonNode remoteHome && actual.ContainsKey("poisAfterActions"))
                actual["remoteHomeAfterActions"] = remoteHome.DeepClone();

            if (tick == 1)
            {
                this.lastVanillaPois = JsonNode.Parse(input.GetProperty("spawn").GetRawText())!.AsObject();
                this.FailOnPoiDifferences(PoiFields(this.lastVanillaPois), PoiFields(this.spawnPois!), tick: 0);
            }

            if (this.isVillagerActing)
                return;

            this.FollowEviction(tick);

            var before = Records(this.lastVanillaPois!, "pois", "remoteHome");
            if (expected.ContainsKey("poisAfterActions"))
            {
                this.FailOnPoiDifferences(ActionPoiFields(expected), ActionPoiFields(actual), tick);
                before = Records(expected, "poisAfterActions", "remoteHomeAfterActions");
            }

            this.isVillagerActing = before != Records(expected, "pois", "remoteHome");
            this.lastVanillaPois = expected;
            if (!this.isVillagerActing)
                this.FailOnPoiDifferences(PoiFields(expected), PoiFields(actual), tick);
        }

        private void FollowEviction(int tick)
        {
            foreach (var action in input.GetProperty("actions").EnumerateArray())
            {
                if (action.GetProperty("tick").GetInt32() != tick)
                    continue;

                var kind = action.GetProperty("kind").GetString();
                if (kind == "unload_poi_chunk")
                    this.isChunkEvicted = true;
                else if (kind == "load_poi_chunk")
                    this.isChunkEvicted = false;
            }
        }

        private void FailOnPoiDifferences(
            Dictionary<string, string> expected,
            Dictionary<string, string> actual,
            int tick)
        {
            foreach (var field in expected.Keys.Union(actual.Keys))
            {
                if (this.isChunkEvicted && field == "graphDistances")
                    continue;

                var vanilla = expected.GetValueOrDefault(field, "nothing");
                var obsidian = actual.GetValueOrDefault(field, "nothing");
                if (vanilla == obsidian)
                    continue;

                var difference = $"tick {tick} {field}: vanilla {vanilla}, obsidian {obsidian}";
                result.Stopped = result.Stopped is string earlier
                    ? $"{earlier}; {difference}"
                    : $"POI fields differ before a villager acts: {difference}";
            }
        }

        private static Dictionary<string, string> PoiFields(JsonObject row) =>
            ReadPoiFields(row, "pois", "remoteHome", "graphDistances");

        private static Dictionary<string, string> ActionPoiFields(JsonObject row) =>
            ReadPoiFields(row, "poisAfterActions", "remoteHomeAfterActions", graph: null);

        private static Dictionary<string, string> ReadPoiFields(
            JsonObject row,
            string watched,
            string remote,
            string? graph)
        {
            var fields = new Dictionary<string, string>();
            var pois = row[watched]!.AsArray();
            for (var index = 0; index < pois.Count; index++)
            {
                Read(pois[index]!.AsObject(), $"{watched}[{index}]", [.. recordFields, .. distanceFields]);
            }

            if (row[remote] is JsonObject remoteHome)
                Read(remoteHome, remote, recordFields);

            if (graph is not null && row[graph] is JsonArray distances)
                fields[graph] = string.Join(',', distances.Select(Format));

            return fields;

            void Read(JsonObject poi, string path, string[] names)
            {
                foreach (var name in names)
                {
                    if (poi.TryGetPropertyValue(name, out var value))
                        fields[$"{path}.{name}"] = Format(value);
                }
            }
        }

        // The records of a snapshot alone, to tell whether one changed.
        private static string Records(JsonObject row, string watched, string remote)
        {
            var records = row[watched]!.AsArray().Append(row[remote]).Select(poi => string.Join(
                ' ',
                recordFields.Select(field => poi is null ? "none" : Format(poi[field]))));
            return string.Join('|', records);
        }
    }
}
