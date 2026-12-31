#nullable enable

using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System;
using Obsidian.API;
using Obsidian.Entities;
using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.Tests.Fakes;
using Obsidian.WorldData;
using Xunit.Abstractions;
using Xunit;

namespace Obsidian.Tests;

/// <summary>Replays the native breeze captures through the server's spawn, tick and persistence paths.</summary>
/// <remarks>
/// A scenario's first difference is printed as <c>DIFF name tick n field: vanilla x, obsidian y</c>, where tick 0 is
/// the breeze's construction and spawn. The replay goes on to the last row all the same, so that every action runs,
/// and a second line gives the tick each field of the row first differs on. Later differences follow from earlier ones.
/// </remarks>
public sealed partial class BreezeBrainReplay(ITestOutputHelper output)
{
    private sealed record Exclusion(string Name, string Reason);

    // A field of the capture Obsidian has nothing to compare with yet. Path is where it is in a row and in the
    // breeze's snapshots, with [] for each element of an array. A path under actions[] is an action the replay carries
    // out by another way than vanilla's until the member exists; it takes nothing out of the comparison.
    private sealed record PendingObservation(string Path, string MemberNeeded);

    private const int ScenarioCount = 38;

    // The scenarios Obsidian doesn't match yet. The test fails when one of these matches, so that it's taken out, and
    // when a scenario that isn't here differs.
    private static readonly HashSet<string> NotYetBuilt = [];

    // What isn't compared until production code has the member named. Remove a row once ObserveBreeze, ObserveBrain or
    // ObserveProjectile reads the member.
    private static readonly PendingObservation[] PendingObservations = [];

    // What the replay skips or can't tell apart, and why.
    private static readonly Exclusion[] Exclusions =
    [
        new(
            "construction",
            "the replay draws each mob's UUID and starting yaw itself, places it and sets the grounded and persistent "
            + "flags, so the constructed and spawn snapshots don't check that work"),
        new(
            "reload construction",
            "vanilla draws for its constructor and again as it loads. Obsidian builds a loaded mob's brain once, so the "
            + "replay takes the constructor's draws with a second breeze that never enters the level"),
        new(
            "the unknown brain entry of reload_unknown_brain_entry, in the save after the load",
            "vanilla drops it. The replay checks that Obsidian resaves the injected integer unchanged, then removes "
            + "that entry for the vanilla comparison"),
        new(
            "breeze.water and breeze.waterHeight of the constructed, spawn and reload's after snapshots",
            "vanilla keeps both from the entity's last tick, so they're false and 0 before its first, even in water. "
            + "Obsidian reads them from the terrain when asked"),
        new(
            "direct breeze.water on water exit ticks",
            "in jump_leaving_water tick 14 and shoot_occluded_after_acquisition ticks 102 and 108, vanilla retains "
            + "the tick-start sample while Obsidian's InWater reads the dry end position. Allow the retained depth "
            + "to count as water contact on those three rows; compare waterHeight directly"),
        new(
            "projectile UUID draws",
            "the replay takes the UUID draws of a projectile's constructor itself, as it hands out the random"),
        new(
            "projectile movement packets",
            "the capture omits teleport and motion packets, including arrow_deflection tick 1"),
        new(
            "entity ids",
            "normalised to the fixture's counter, so a gap in the server's own ids doesn't show"),
        new(
            "impact entries of broadcastOrder",
            "impacts are inferred from the state after the projectile's tick, so their place among the packets "
            + "isn't known. A projectile removed by another path at the same place can produce the same impact "
            + "entry in the impacts field"),
        new(
            "the packet type of a sound the breeze makes at its own position",
            "vanilla sends it at the position, Obsidian from the entity, as for every mob (Mob.QueueSound). The replay "
            + "takes one for the other only where vanilla's position is the breeze's at the start or the end of the "
            + "tick; a sound vanilla sends from the entity has to come from it here too"),
        new(
            "sound category, particle speed and particle block-state payload",
            "the capture omits both sound packet types' category and the particle packet's speed and block state"),
        new(
            "game event delivery",
            "events are seen as they're queued, within the capture listener's range; whether a listener gets them "
            + "isn't seen"),
        new(
            "contact pass checks",
            "the replay calls the contact pass itself for every entity, so the level's ticking-range and grid checks "
            + "before it aren't exercised"),
        new(
            "player ticks",
            "the capture's players don't tick either: both count down only the players' damage cooldown"),
        new(
            "the last ten ticks of a player's damageCooldown",
            "vanilla counts it from 20 and lets every hit through at 10 or less. Obsidian counts only the ticks that "
            + "hold hits back, from 10, so vanilla's value is compared less 10, and as 0 from there on"),
        new(
            "meleePathDelay, stillTimeout",
            "always null: they belong to melee goals and happy ghasts, and a breeze has neither"),
        new(
            "indentedLevels, inlineShortValues",
            "not read: they describe the capture's file"),
    ];

    [Fact]
    public async Task ReplaysCapturedVanillaBreezeTicks()
    {
        using var fixture = ReadFixture();
        var root = fixture.RootElement;
        Assert.Equal("26.3", root.GetProperty("version").GetString());
        var scenarios = root.GetProperty("worldMobScenarios").EnumerateArray().ToArray();
        var names = scenarios.Select(scenario => scenario.GetProperty("name").GetString()!).ToArray();
        Assert.Equal(ScenarioCount, scenarios.Length);
        Assert.Equal(ScenarioCount, names.Distinct(StringComparer.Ordinal).Count());
        Assert.Empty(NotYetBuilt.Except(names));

        // The server counts its own entity ids up from 1. It is moved past the capture's ids first, so that nothing a scenario
        // spawns takes the id of one of its mobs or players.
        Obsidian.Server.ReserveEntityIds(HighestCapturedId(root, scenarios));

        var failures = new List<string>();
        for (var index = 0; index < scenarios.Length; index++)
        {
            var name = names[index];
            var result = await this.ReplayAsync(root, scenarios[index]);
            this.Print(name, result);

            if (result.Stopped is string stopped)
                failures.Add($"{name} {stopped}");
            else if (result.Differences.Count == 0 && NotYetBuilt.Contains(name))
                failures.Add($"{name} matches vanilla now: take it out of {nameof(NotYetBuilt)}");
            else if (result.Differences.Count > 0 && !NotYetBuilt.Contains(name))
                failures.Add($"{name} {result.Differences[0]}");
        }

        foreach (var pending in PendingObservations)
        {
            output.WriteLine($"Pending: {pending.Path} ({pending.MemberNeeded})");
        }

        foreach (var exclusion in Exclusions)
        {
            output.WriteLine($"Excluded: {exclusion.Name} ({exclusion.Reason})");
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    // The highest id the scenarios give a mob or a player.
    private static int HighestCapturedId(JsonElement root, JsonElement[] scenarios)
    {
        var highest = root.GetProperty("entityId").GetInt32();
        foreach (var scenario in scenarios)
        {
            foreach (var player in scenario.GetProperty("players").EnumerateArray())
            {
                highest = Math.Max(highest, player.GetProperty("id").GetInt32());
            }

            foreach (var name in new[] { "golem", "secondBreeze" })
            {
                if (scenario.TryGetProperty(name, out var mob))
                    highest = Math.Max(highest, mob.GetProperty("id").GetInt32());
            }
        }

        return highest;
    }

    // What a scenario's replay found: its differences in order, the tick each field first differs on, and what
    // stopped it before the last row, if anything did.
    private sealed class Result
    {
        public List<string> Differences { get; } = [];

        public Dictionary<string, int> FirstTicks { get; } = [];

        public string? Stopped { get; set; }
    }

    private void Print(string name, Result result)
    {
        if (result.Differences.Count == 0 && result.Stopped is null)
        {
            output.WriteLine($"MATCH {name}");
            return;
        }

        output.WriteLine($"DIFF {name} {result.Differences.FirstOrDefault() ?? result.Stopped}");
        if (result.Stopped is not null)
            output.WriteLine($"    {result.Stopped}");

        var fields = result.FirstTicks
            .OrderBy(entry => entry.Value)
            .Select(entry => $"{entry.Key}@{entry.Value}");
        output.WriteLine($"    first ticks: {string.Join(' ', fields)}");
    }

    private async Task<Result> ReplayAsync(JsonElement root, JsonElement scenario)
    {
        var result = new Result();
        ScenarioRun? run = null;
        try
        {
            await using var context = TestServerFactory.CreateServer($"breeze-ticks-{Guid.NewGuid():N}");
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
        private readonly long start = root.GetProperty("startGameTime").GetInt64();
        private readonly TickRandom levelRandom = new(input.GetProperty("levelSeed").GetInt64());
        private readonly TickRandom soundRandom = new(root.GetProperty("soundSeed").GetInt64());

        // How far the advance_game_time actions have moved the clock past the tick's own time.
        private long clockAdvance;

        // Each game event of the tick the capture's listener hears, with how many packets the player had been sent
        // before it.
        private readonly List<(int PacketsBefore, MobVibration Event)> gameEvents = [];

        /// <summary>What the replay is doing, for the message of a scenario that stops there.</summary>
        public string Phase { get; private set; } = "spawn";

        public async Task TickAsync(int tick)
        {
            this.Phase = $"tick {tick} start";
            var row = input.GetProperty("observations")[tick - 1];
            var expected = JsonNode.Parse(row.GetRawText())!.AsObject();
            this.StartTick(tick);

            var results = new JsonArray();
            foreach (var action in input.GetProperty("actions").EnumerateArray())
            {
                if (action.GetProperty("tick").GetInt32() != tick)
                    continue;

                var kind = action.GetProperty("kind").GetString()!;
                this.Phase = $"tick {tick} action {kind}";
                var acted = kind == "reload"
                    ? await this.ReloadAsync(action, expected["actionResults"]![results.Count]!.AsObject(), tick)
                    : await this.ActAsync(kind, action);
                if (acted is not null)
                    results.Add(acted);
            }

            var actionDraws = this.lead.Random.Draws.Count;

            this.Phase = $"tick {tick} entity ticks";
            await this.TickEntitiesAsync();

            this.Phase = $"tick {tick} observation";
            var actual = this.Observe(tick);
            actual["actionDraws"] = actionDraws;
            actual["actionResults"] = results;
            DropImpactOrder(expected);
            DropOpenCooldown(expected);
            RemovePending(expected, isRow: true);
            this.PlaceMobSounds(expected["sounds"]!.AsArray(), actual["sounds"]!.AsArray());
            this.CompareFields(expected, actual, tick, prefix: null);
        }

        private void StartTick(int tick)
        {
            this.lead.Random.Draws.Clear();
            foreach (var gate in this.gates)
            {
                gate.Random.Draws.Clear();
            }

            foreach (var bystander in this.bystanders)
            {
                bystander.Random.Draws.Clear();
            }

            foreach (var random in this.projectileRandoms.Values)
            {
                random.Draws.Clear();
            }

            this.levelRandom.Draws.Clear();
            this.soundRandom.Draws.Clear();
            foreach (var player in this.players)
            {
                player.Random.Draws.Clear();
                player.Player.DamageCooldown = Math.Max(0, player.Player.DamageCooldown - 1);
            }

            this.Client.ClearPackets();
            this.gameEvents.Clear();
            this.tickedIds.Clear();
            this.born.Clear();
            this.impacts.Clear();
            this.world.LevelData.GameTime = this.start + this.clockAdvance + tick;
        }

        // Ticks the entities the level held as the loop began, in the order they entered it. That's vanilla's order
        // too, and the row's tickOrder checks it.
        private async Task TickEntitiesAsync()
        {
            this.RegisterNewEntities();
            foreach (var entity in this.tickOrder.ToArray())
            {
                if (!this.InLevel(entity))
                    continue;

                this.tickedIds.Add(this.vanillaIds[entity]);
                entity.TickStartPosition = entity.Position;
                if (entity is Arrow or BreezeWindCharge)
                    await this.TickProjectileAsync(entity);
                else
                    await entity.TickAsync();

                // The level runs the contact pass straight after each entity's tick.
                if (this.InLevel(entity))
                    await this.world.EntityContacts.TouchAsync(entity);

                this.RegisterNewEntities();
            }

            this.lastProjectiles = [.. this.tickOrder.Where(entity => entity is Arrow or BreezeWindCharge)];
            this.tickOrder.RemoveAll(entity => !this.InLevel(entity));
        }

        private bool InLevel(Entity entity) => ReferenceEquals(this.world.FindEntity(entity.Uuid), entity);

        // Compares each field on its own, so that the tick it first differs on is known.
        private void CompareFields(JsonObject expected, JsonObject actual, int tick, string? prefix)
        {
            foreach (var name in expected.Select(field => field.Key).Union(actual.Select(field => field.Key)))
            {
                var path = prefix is null ? name : $"{prefix}.{name}";
                this.CompareField(path, tick, differences =>
                {
                    if (!expected.TryGetPropertyValue(name, out var vanilla))
                        differences.Add($"tick {tick} {path}: vanilla doesn't record it");
                    else if (!actual.TryGetPropertyValue(name, out var obsidian))
                        differences.Add($"tick {tick} {path}: obsidian doesn't observe it");
                    else
                        Compare(vanilla, obsidian, $"tick {tick} {path}", differences);
                });
            }
        }

        private void CompareField(string path, int tick, Action<List<string>> compare)
        {
            var before = result.Differences.Count;
            compare(result.Differences);
            if (result.Differences.Count > before)
                result.FirstTicks.TryAdd(path, tick);
        }
    }
}
