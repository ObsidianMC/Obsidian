#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Obsidian.API;
using Obsidian.API.Configuration;
using Obsidian.API.Registries;
using Obsidian.Nbt;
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
    private const string FarmerType = "minecraft:farmer";

    // How far villagers look for a job, in blocks.
    private const int JobSearchRadius = 48;

    // A record's fields, which a watched position without one leaves out, and the distances every position has.
    private static readonly string[] recordFields = ["type", "capacity", "freeTickets"];
    private static readonly string[] distanceFields = ["sectionsToVillage", "adjacentSectionsToVillage"];

    // What a storage action's result says of the villager rather than of the points of interest.
    private static readonly string[] savedVillagerFields = ["saved", "loaded"];

    private sealed partial class ScenarioRun
    {
        // The snapshot from before the first row, which CheckPois compares together with that row.
        private JsonObject? spawnPois;
        private JsonNode? remoteHomeAfterActions;

        // What CheckPois compares with, and whether it's done: a villager of the capture claimed or released something.
        private JsonObject? lastVanillaPois;
        private bool isVillagerActing;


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

        // Reloads the villager alone. The sections are sampled before it's taken out of the level.
        private async Task<JsonObject> ReloadBesidePoisAsync(string kind, Actor actor, int tick)
        {
            var ownTickets = this.TakeCapturedTickets(tick);
            var sections = this.ObserveSections();
            var row = await this.ReloadAsync(kind, actor);
            row["poiSections"] = sections;

            this.CheckStorage(kind, row, tick);
            this.SetTickets(ownTickets);
            return row;
        }

        // Saves the points of interest, closes their files and starts over from what's on the disk, in the doc's order
        // under "Save and region comparison". The villager reloads before the files are read or after.
        private async Task<JsonObject> ReopenPoisAsync(string kind, JsonElement action, int tick)
        {
            var pois = this.world.Pois;
            var actor = this.ActorOf(action);
            var isEntityFirst = action.GetProperty("entityFirst").GetBoolean();
            var isInvalidated = action.TryGetProperty("invalidate", out var invalidated);
            var ownTickets = this.TakeCapturedTickets(tick);
            var row = new JsonObject();

            // Save and close.
            if (isInvalidated)
                this.AddUnbackedRecord(ReadBlock(invalidated));

            row["writtenSections"] = this.ObserveSections();
            await pois.SaveAsync();
            await pois.CloseAsync();

            // Open again, with nothing read yet.
            pois.Open(() => this.world.FolderPath, NullLogger.Instance);
            row["coldSections"] = pois.HeldSections;
            row["coldDistance"] = pois.SectionsToVillage(this.WatchedPositions().First());
            if (isEntityFirst)
                await ReloadVillagerAsync();

            // Read what was saved.
            row["diskChunks"] = await this.ReadSavedChunksAsync();
            row["regionPois"] = this.ObserveWatchedPois();
            row["readSections"] = this.ObserveSections();
            if (!isEntityFirst)
                await ReloadVillagerAsync();

            // Compare the section with its blocks, as when its chunk loads.
            if (isInvalidated)
            {
                var position = ReadBlock(invalidated);
                pois.CompareWithBlocks(this.world.GetLoadedChunk(position.X >> 4, position.Z >> 4)!);
                row["reconciledSections"] = this.ObserveSections();
            }

            this.CheckStorage(kind, row, tick);
            this.SetTickets(ownTickets);
            return row;

            async Task ReloadVillagerAsync()
            {
                foreach (var (name, value) in await this.ReloadAsync(kind, actor))
                {
                    row[name] = value?.DeepClone();
                }

                row["sectionsAfterEntity"] = pois.HeldSections;
            }
        }

        // A record of the same type right above one, where no such block is, in a section that isn't known to match
        // its blocks any more.
        private void AddUnbackedRecord(Vector position)
        {
            var type = Assert.NotNull(this.world.Pois.Find(position)).Type;
            Assert.True(this.world.Pois.Add(position + new Vector(0, 1, 0), type));
            this.world.Pois.Invalidate(position);
        }

        private IEnumerable<Vector> WatchedPositions() => input.GetProperty("states").EnumerateArray()
            .Where(state => state.TryGetProperty("watch", out var watch) && watch.GetBoolean())
            .Select(state => ReadBlock(state.GetProperty("pos")));

        // The watched sections in memory that have something to save, as they'd be saved.
        private JsonArray ObserveSections()
        {
            var rows = new JsonArray();
            foreach (var section in this.WatchedPositions()
                .Select(position => new Vector(position.X >> 4, position.Y >> 4, position.Z >> 4))
                .Distinct())
            {
                if (this.world.Pois.SaveSection(section * 16) is not NbtCompound saved)
                    continue;

                rows.Add(new JsonObject
                {
                    ["section"] = Point((VectorD)section),
                    ["nbt"] = TypedNbt(saved)
                });
            }

            return rows;
        }

        // The watched chunks' entries in vanilla's files, read past the index, which has no file open yet.
        private async Task<JsonArray> ReadSavedChunksAsync()
        {
            var rows = new JsonArray();
            foreach (var (x, z) in this.WatchedPositions().Select(pos => (pos.X >> 4, pos.Z >> 4)).Distinct())
            {
                var path = Path.Join(this.world.FolderPath, "poi", $"r.{x >> 5}.{z >> 5}.mca");
                if (!File.Exists(path))
                    continue;

                await using var file = new RegionFile(path, NbtCompression.ZLib);
                await file.InitializeAsync();
                if (await file.GetChunkBytesAsync(x & 31, z & 31) is not Memory<byte> saved)
                    continue;

                rows.Add(new JsonObject
                {
                    ["chunk"] = new JsonArray(x, z),
                    ["nbt"] = TypedNbt(NbtReader.ReadTag(saved.Span, readName: true, out _)!)
                });
            }

            return rows;
        }

        // Gives the watched records the free tickets the capture had as the row began, so that what's stored can be
        // compared although Obsidian's villagers may not have claimed the same. Once they do, this changes nothing.
        // Returns the free tickets there were.
        private Dictionary<Vector, int> TakeCapturedTickets(int tick)
        {
            var before = tick == 1 ? input.GetProperty("spawn") : input.GetProperty("observations")[tick - 2];
            var captured = before.GetProperty("pois").EnumerateArray()
                .Where(poi => poi.TryGetProperty("freeTickets", out _))
                .ToDictionary(
                    poi => (Vector)ReadPoint(poi.GetProperty("pos")),
                    poi => poi.GetProperty("freeTickets").GetInt32());

            var own = captured.Keys
                .Where(position => this.world.Pois.Find(position) is not null)
                .ToDictionary(position => position, position => this.world.Pois.Find(position)!.Value.FreeTickets);

            this.SetTickets(captured);
            return own;
        }

        private void SetTickets(Dictionary<Vector, int> freeTickets)
        {
            foreach (var (position, wanted) in freeTickets)
            {
                while (this.world.Pois.Find(position) is Poi poi && poi.FreeTickets != wanted)
                {
                    this.ChangeTicket(position, take: poi.FreeTickets > wanted);
                }
            }
        }

        // Compares a storage action's result with the capture's, but for the villager's own data. Any difference fails
        // the test, listed in NotYetBuilt or not.
        private void CheckStorage(string kind, JsonObject actual, int tick)
        {
            var recorded = input.GetProperty("observations")[tick - 1].GetProperty("results").EnumerateArray()
                .Single(entry => entry.GetProperty("kind").GetString() == kind);
            var expected = JsonNode.Parse(recorded.GetRawText())!.AsObject();
            var compared = actual.DeepClone().AsObject();
            foreach (var field in savedVillagerFields)
            {
                expected.Remove(field);
                compared.Remove(field);
            }

            KeyUnorderedLists(expected);
            KeyUnorderedLists(compared);
            var differences = new Result();
            differences.CompareObjects(expected, compared, tick, kind);
            foreach (var difference in differences.Differences)
            {
                this.FailOnPois(difference.Text);
            }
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
            foreach (var position in this.WatchedPositions())
            {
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

            if (expected["jobBatch"] is JsonObject batch)
                this.CheckQueryOrder(batch, tick);

            if (this.isVillagerActing)
                return;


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


        // Compares the order the index finds and sorts free composters in with that of the villager's search in the
        // capture, which recorded every position it looked at and the ones it then tried to reach. The villager
        // reached none of them, so they're still as they were for the search.
        private void CheckQueryOrder(JsonObject recorded, int tick)
        {
            var snap = input.GetProperty("actions").EnumerateArray().Single(action =>
                action.GetProperty("tick").GetInt32() == tick && action.GetProperty("kind").GetString() == "snap");
            var origin = (Vector)ReadPoint(snap.GetProperty("position")).Floor();
            var farmer = PoiType.Get(FarmerType);

            var found = new List<Vector>();
            var sorted = this.world.Pois.ClosestFirst(
                origin,
                JobSearchRadius,
                type => type == farmer,
                position =>
                {
                    found.Add(position);
                    return true;
                },
                PoiOccupancy.HasSpace).ToArray();

            var tried = ReadPositions("batch");
            Compare("checked", ReadPositions("checked"), found);
            Compare("batch", tried, sorted.Take(tried.Length).Select(poi => poi.Position));

            Vector[] ReadPositions(string field) => recorded[field]!.AsArray()
                .Select(position => (Vector)ReadPoint(position.Deserialize<JsonElement>()))
                .ToArray();

            void Compare(string field, IEnumerable<Vector> expected, IEnumerable<Vector> actual)
            {
                var vanilla = string.Join(' ', expected);
                var obsidian = string.Join(' ', actual);
                if (vanilla != obsidian)
                    this.FailOnPois($"tick {tick} jobBatch.{field}: vanilla {vanilla}, obsidian {obsidian}");
            }
        }

        private void FailOnPoiDifferences(
            Dictionary<string, string> expected,
            Dictionary<string, string> actual,
            int tick)
        {
            foreach (var field in expected.Keys.Union(actual.Keys))
            {

                var vanilla = expected.GetValueOrDefault(field, "nothing");
                var obsidian = actual.GetValueOrDefault(field, "nothing");
                if (vanilla == obsidian)
                    continue;

                this.FailOnPois($"tick {tick} {field}: vanilla {vanilla}, obsidian {obsidian}");
            }
        }

        private void FailOnPois(string difference) =>
            result.Stopped = result.Stopped is string earlier
                ? $"{earlier}; {difference}"
                : $"POI fields differ whatever the villagers do: {difference}";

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
