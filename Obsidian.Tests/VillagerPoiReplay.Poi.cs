#nullable enable

using System.Linq;
using System.Text.Json.Nodes;
using Obsidian.API;
using Obsidian.Registries;

namespace Obsidian.Tests;

public sealed partial class VillagerPoiReplay
{
    private sealed partial class ScenarioRun
    {
        // The watched positions in the scenario's order. Obsidian has no POI records and no village distances yet, so
        // a row only has the block, and the fields of a record and the distances differ.
        private JsonArray ObservePois()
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

                rows.Add(row);
            }

            return rows;
        }
    }
}
