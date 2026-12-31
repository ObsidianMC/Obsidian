#nullable enable

using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System;
using Obsidian.API;
using Obsidian.Entities;
using Obsidian.Entities.AI;
using Obsidian.Tests.Fakes;
using Obsidian.WorldData;
using Xunit.Abstractions;
using Xunit;

namespace Obsidian.Tests;

/// <summary>
/// Replays the native villager captures: points of interest and claims, then rest, work and restocking, then farming
/// and items, then trading, gossip and meeting.
/// </summary>
/// <remarks>
/// The contract is docs/scenario-captures.md, "Villager POI ticks", "Villager rest ticks", "Villager farm
/// ticks" and "Villager trade ticks". Each scenario prints one line: <c>MATCH name</c>, or
/// <c>DIFF name tick n field: vanilla x, obsidian y</c> for the first field that differs, where tick 0 is the spawn
/// snapshot. The lines under a DIFF give the tick each field first differs on. The replay goes on after a difference,
/// so that every action and row runs.
/// </remarks>
public sealed partial class VillagerPoiReplay(ITestOutputHelper output)
{
    private const int PoiScenarioCount = 46;
    private const int RestScenarioCount = 36;
    private const int FarmScenarioCount = 50;
    private const int TradeScenarioCount = 68;

    // The scenarios whose villagers enter REST, with the last row that is compared whole. Their later rows are
    // compared on the doc's projection (see Project). Every other scenario is compared whole to its end.
    private static readonly Dictionary<string, int> lastWholeRows = new()
    {
        ["bed_claim_and_occupancy"] = 21,
        ["bed_break_clears_home"] = 21,
        ["blocked_home_deadline"] = 21,
        ["occupied_home_villager"] = 21,
        ["occupied_home_player"] = 21,
        ["home_validation_radius"] = 21,
        ["blocked_home_other_dimension"] = 21,
    };

    [Fact]
    public async Task ReplaysCapturedVanillaVillagerPoiTicks()
    {
        var names = await this.ReplayFixtureAsync("villager_poi_ticks.json", PoiScenarioCount, NotYetBuilt);
        Assert.Empty(lastWholeRows.Keys.Except(names));
    }

    [Fact]
    public async Task ReplaysCapturedVanillaVillagerRestTicks() =>
        await this.ReplayFixtureAsync("villager_rest_ticks.json", RestScenarioCount, RestNotYetBuilt);

    [Fact]
    public async Task ReplaysCapturedVanillaVillagerFarmTicks() =>
        await this.ReplayFixtureAsync("villager_farm_ticks.json", FarmScenarioCount, FarmNotYetBuilt);

    [Fact]
    public async Task ReplaysCapturedVanillaVillagerTradeTicks() =>
        await this.ReplayFixtureAsync("villager_trade_ticks.json", TradeScenarioCount, TradeNotYetBuilt);

    // Replays every scenario of a fixture, fails naming those that differ, and returns the names of them all.
    private async Task<string[]> ReplayFixtureAsync(
        string file,
        int scenarioCount,
        Dictionary<string, string> notYetBuilt)
    {
        using var fixture = ReadFixture(file);
        var root = fixture.RootElement;
        Assert.Equal("26.3", root.GetProperty("version").GetString());
        var scenarios = root.GetProperty("worldMobScenarios").EnumerateArray().ToArray();
        var names = scenarios.Select(scenario => scenario.GetProperty("name").GetString()!).ToArray();
        Assert.Equal(scenarioCount, scenarios.Length);
        Assert.Equal(scenarioCount, names.Distinct(StringComparer.Ordinal).Count());
        Assert.Empty(notYetBuilt.Keys.Except(names));

        // Keeps the ids the server gives out by itself apart from the capture's.
        Obsidian.Server.ReserveEntityIds(ObserverId);

        var failures = new List<string>();
        var matches = 0;
        for (var index = 0; index < scenarios.Length; index++)
        {
            var name = names[index];
            var result = await this.ReplayAsync(root, scenarios[index]);
            this.Print(name, result);

            if (result.Stopped is string stopped)
            {
                failures.Add($"{name} {stopped}");
                continue;
            }

            var first = result.Differences.FirstOrDefault();
            if (first is null)
                matches++;

            var listed = notYetBuilt.GetValueOrDefault(name);
            if (listed == first?.Place)
                continue;

            failures.Add(first is null
                ? $"{name} matches vanilla now: take it out of the ones not built yet"
                : $"{name} {first.Text} (the ones not built yet say {listed ?? "nothing"})");
        }

        output.WriteLine($"Total: {matches} of {scenarios.Length} scenarios match");
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
        return names;
    }

    private void Print(string name, Result result)
    {
        if (result.Differences.Count == 0 && result.Stopped is null)
        {
            output.WriteLine($"MATCH {name}");
            return;
        }

        var first = result.Differences.FirstOrDefault();
        output.WriteLine($"DIFF {name} {first?.Text ?? result.Stopped}");
        if (result.Stopped is string stopped)
            output.WriteLine($"    {stopped}");

        var ticks = result.Differences
            .OrderBy(difference => difference.Tick)
            .Select(difference => $"{difference.Path}@{difference.Tick}");
        output.WriteLine($"    first ticks: {string.Join(' ', ticks)}");
    }

    private async Task<Result> ReplayAsync(JsonElement root, JsonElement scenario)
    {
        var result = new Result();
        ScenarioRun? run = null;
        try
        {
            await using var context = TestServerFactory.CreateServer($"villager-poi-{Guid.NewGuid():N}");
            run = new ScenarioRun(context, root, scenario, result);
            run.Spawn();

            var ticks = scenario.GetProperty("ticks").GetInt32();
            Assert.Equal(ticks, scenario.GetProperty("observations").GetArrayLength());
            for (var tick = 1; tick <= ticks; tick++)
            {
                await run.TickAsync(tick);
            }
        }
        catch (Exception exception)
        {
            result.Stopped = $"stopped at {run?.Phase ?? "setup"} by {exception.GetType().Name}: {exception.Message}";
            output.WriteLine(exception.ToString());
        }

        return result;
    }

    private sealed partial class ScenarioRun(
        RealServerContext context,
        JsonElement root,
        JsonElement input,
        Result result)
    {
        private readonly World world = context.World;
        private readonly string name = input.GetProperty("name").GetString()!;
        private readonly bool isRest = root.TryGetProperty("villagerRest", out var rest) && rest.GetBoolean();

        // The trade fixture has everything the farm fixture has.
        private readonly bool isFarm =
            root.TryGetProperty("villagerFarm", out var farm) && farm.GetBoolean()
            || root.TryGetProperty("villagerTrade", out var trading) && trading.GetBoolean();

        private readonly long start = root.GetProperty("startGameTime").GetInt64();
        private readonly TickRandom levelRandom = new(input.GetProperty("levelSeed").GetInt64());
        private readonly TickRandom soundRandom = new(root.GetProperty("soundSeed").GetInt64());

        // The ids the row ticked, with the level's draw count after the actions and after each of them.
        private readonly List<int> dispatched = [];
        private readonly List<int> levelDrawOffsets = [];
        private long skippedGameTicks;

        /// <summary>What the replay is doing, for the message of a scenario that stops there.</summary>
        public string Phase { get; private set; } = "spawn";

        public async Task TickAsync(int tick)
        {
            this.Phase = $"tick {tick} start";
            var expected = JsonNode.Parse(input.GetProperty("observations")[tick - 1].GetRawText())!.AsObject();
            var actions = input.GetProperty("actions").EnumerateArray()
                .Where(action => action.GetProperty("tick").GetInt32() == tick)
                .ToArray();

            this.SetClocks(tick, actions);
            this.ResetTraces();

            var results = new JsonArray();
            foreach (var action in actions)
            {
                var kind = action.GetProperty("kind").GetString()!;
                this.Phase = $"tick {tick} action {kind}";
                if (await this.ActAsync(kind, action, tick) is JsonObject acted)
                    results.Add(acted);
            }

            var poisAfterActions = actions.Length > 0 ? this.ObservePois() : null;
            var bedsAfterActions = actions.Length > 0 ? this.ObserveBeds() : null;
            foreach (var actor in this.actors)
            {
                actor.ActionDraws = actor.Random.Draws.Count;

                // A brain an action had built ticks this row, with gates of its own.
                actor.SeedNewBrain();
            }

            this.SeedIndoorWalks();
            var indoorCells = this.ObserveIndoorCells(tick);

            var visits = this.FollowRecordedVisits(expected);
            this.Phase = $"tick {tick} entity ticks";
            await this.TickEntitiesAsync();

            this.Phase = $"tick {tick} observation";
            var actual = this.Observe();
            actual["tick"] = tick;
            actual["gameTime"] = this.world.LevelData.GameTime;
            actual["dayTime"] = this.world.LevelData.Time;
            actual["dispatch"] = new JsonArray([.. this.dispatched.Select(id => (JsonNode)id)]);
            actual["levelDrawOffsets"] = new JsonArray([.. this.levelDrawOffsets.Select(count => (JsonNode)count)]);

            actual["results"] = results;

            if (visits?.Observe() is JsonObject visited)
                actual["jobBatch"] = visited;
            if (poisAfterActions is not null)
                actual["poisAfterActions"] = poisAfterActions;
            if (bedsAfterActions is not null)
                actual["bedsAfterActions"] = bedsAfterActions;
            if (indoorCells is not null)
                actual["brownianBeforeDispatch"] = indoorCells;

            // A brain built while the villagers ticked is seeded after the row, which has the old one's gates.
            foreach (var actor in this.actors)
            {
                actor.SeedNewBrain();
            }

            this.CheckPois(expected, actual, tick);
            this.Compare(expected, actual, tick);
        }

        private void Compare(JsonObject expected, JsonObject actual, int tick)
        {
            DropCallSites(expected);
            KeyUnorderedLists(expected);
            KeyUnorderedLists(actual);
            if (this.IsQuiet(tick))
                actual = QuietRow(actual);

            if (lastWholeRows.TryGetValue(this.name, out var lastWholeRow) && tick > lastWholeRow)
            {
                expected = this.Project(expected);
                actual = this.Project(actual);
            }

            result.CompareObjects(expected, actual, tick, prefix: null);
        }

        // A row's clock edits all apply before its first action.
        private void SetClocks(int tick, JsonElement[] actions)
        {
            var dayTime = this.world.LevelData.Time + 1;
            foreach (var action in actions)
            {
                if (action.TryGetProperty("skipGameTicks", out var skipped))
                    this.skippedGameTicks += skipped.GetInt64();

                if (action.GetProperty("kind").GetString() == "clock"
                    && action.TryGetProperty("dayTime", out var edited))
                {
                    dayTime = edited.GetInt32();
                }
            }

            this.world.LevelData.Time = dayTime;
            this.world.LevelData.GameTime = this.start + tick + this.skippedGameTicks;
        }

        private void ResetTraces()
        {
            this.levelRandom.Draws.Clear();
            this.soundRandom.Draws.Clear();
            foreach (var actor in this.actors)
            {
                actor.Random.Draws.Clear();
                actor.Gates.Clear();
            }

            this.emissions.Clear();
            this.ResetRestTraces();
            this.ResetFarmTraces();
            this.ResetTradeTraces();
            this.dispatched.Clear();
            this.levelDrawOffsets.Clear();
        }

        // Ticks the customer, then the villagers and loose items the level held as the loop began, in the order they
        // entered it.
        private async Task TickEntitiesAsync()
        {
            this.levelDrawOffsets.Add(this.levelRandom.Draws.Count);
            await this.TickCustomerAsync();
            foreach (var entity in this.tickOrder.ToArray())
            {
                if (!this.IsPresent(entity) || entity.Vehicle is not null)
                    continue;

                entity.TickStartPosition = entity.Position;
                entity.TickBoardingCooldown();
                this.MarkDispatch(entity);
                this.dispatching = entity as Villager;
                await entity.TickAsync();
                this.dispatching = null;

                // The level runs the contact pass straight after each entity's tick.
                if (this.IsPresent(entity))
                    await this.world.EntityContacts.TouchAsync(entity);

                if (entity is not Villager)
                    continue;

                this.dispatched.Add(entity.EntityId);
                this.levelDrawOffsets.Add(this.levelRandom.Draws.Count);
            }

            await this.world.TickMobGameEventsAsync();
            this.tickOrder.RemoveAll(entity => !this.IsPresent(entity));
        }

        private bool IsPresent(Entity entity) => ReferenceEquals(this.world.FindEntity(entity.Uuid), entity);
    }
}
