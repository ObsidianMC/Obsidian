#nullable enable

using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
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

/// <summary>Replays the native warden captures through the server's spawn, tick and persistence paths.</summary>
/// <remarks>
/// A scenario's first difference is printed as <c>DIFF name tick n field: vanilla x, obsidian y</c>, where tick 0 is
/// the warden's construction and spawn. Fields in <see cref="PendingObservations"/> differ too, but the line names
/// one of those only when nothing else differs. The replay goes on to the last row all the same, so that every action
/// runs, and a second line gives the tick each field first differs on, with the pending ones on a third. Actors are
/// named by type and id, and emissions are compared by kind, with <c>emissions.order</c> for their order.
/// A scenario in <see cref="RowLimits"/> ends early, and a match is printed as <c>MATCH name (through row n)</c>.
/// </remarks>
public sealed partial class WardenBrainReplay(ITestOutputHelper output)
{
    private sealed record Exclusion(string Name, string Reason);

    // Something of the capture Obsidian can't show or be told yet. Path is a field's, without array places and with *
    // for any one name; it holds in the warden's snapshots too. A field here is observed as absent, so it differs until
    // the observation is wired to the member. A path under actions[] is an input the replay gives another way or not
    // at all.
    private sealed record PendingObservation(string Path, string MemberNeeded)
    {
        private readonly Regex pattern = new(
            @"^(constructed\.|spawn\.|results\[\]\.(before|after)\.)?"
            + Regex.Escape(Path).Replace(@"\*", @"[^.]+")
            + @"($|\.|\[)");

        public bool Covers(string path) => this.pattern.IsMatch(path);
    }

    private const int ScenarioCount = 58;

    // The scenarios Obsidian doesn't match yet. The test fails when one of these matches, so that it's taken out, and
    // when a scenario that isn't here differs.
    private static readonly HashSet<string> NotYetBuilt =
    [
        "reload_two_suspects",
        "hurt_near_and_melee_shield",
        "hurt_far_roar_and_target_loss",
        "reload_roaring",
        "mob_target_then_player_switch",
        "mob_suspect_unloads",
        "mob_target_and_melee",
        "sonic_armour_and_darkness",
        "reload_sonic_charge",
        "sonic_target_moves_out_of_range",
        "anger_decays_without_refresh",
        "fight_target_unloads_alive_and_returns",
        "fight_target_hitbox_crosses_border",
        "sonic_horizontal_exact_boundary",
        "sonic_horizontal_inside_boundary",
        "sonic_vertical_exact_boundary",
        "sonic_vertical_inside_boundary",
        "sonic_shield_protection_normal",
        "sonic_shield_protection_resistance",
        "sonic_shield_protection_easy",
        "sonic_shield_protection_hard",
        "sonic_charge_waits_for_sound_cooldown",
    ];

    // What Obsidian has no member for. Remove a row once the replay reads or calls the member.
    private static readonly PendingObservation[] PendingObservations = [];

    // What the replay skips or can't tell apart, and why.
    private static readonly Exclusion[] Exclusions =
    [
        new(
            "construction",
            "the replay draws each mob's UUID and starting yaw itself, places it and sets the grounded flag, so the "
            + "constructed and spawn snapshots don't check that work. The constructed bodyYaw is left out: "
            + "snapping the "
            + "head turns the body too, which vanilla's constructor leaves at 0"),
        new(
            "reload construction",
            "vanilla draws for its constructor and again as it loads. The replay takes the constructor's draws with a "
            + "second warden that never enters the level"),
        new(
            "the unknown brain entry of reload_unknown_brain_entry, in the save after the load",
            "vanilla drops it. The replay checks that Obsidian resaves the injected integer unchanged, then removes "
            + "that entry for the vanilla comparison"),
        new(
            "water, waterHeight and lava of the constructed, spawn and reload's after snapshots",
            "vanilla keeps them from the entity's last tick, so they're false and 0 before its first. Obsidian reads "
            + "them from the terrain when asked"),
        new(
            "projectile UUID draws",
            "the replay takes the UUID draws of a projectile's constructor itself"),
        new(
            "removalReason",
            "a removed mob keeps no reason, so a living one reads as DISCARDED and a dead one as KILLED"),
        new(
            "the packet type of a sound an entity makes at its own position",
            "vanilla sends it at the position, Obsidian from the entity (Mob.QueueSound). The replay gives "
            + "such a sound "
            + "the entity's position as it's sent"),
        new(
            "whole metadata packets",
            "Obsidian sends every field each time, and vanilla's first tracking pass sends again what the client got "
            + "with the spawn. The replay takes out of both the fields a client already has, and drops a packet with "
            + "none left"),
        new(
            "when metadata reaches the client",
            "Obsidian sends at once, vanilla on its next tracker pass. The replay holds what Obsidian sent until the "
            + "pass, after the row's actions and before the entity ticks. The fields and values, the row they arrive "
            + "in and their place among the other packets are compared"),
        new(
            "motion packets",
            "vanilla's tracker sends the warden's motion on some of its passes, once it has changed. Obsidian sends no "
            + "motion for a mob that moves by itself, only its moves. The motion of the warden and of every actor is "
            + "compared on every row"),
        new(
            "draws, next, damageCooldown and Y motion of an armour stand",
            "ArmorStand has no random or hurt cooldown. Vanilla's stand draws only in its constructor, and in every "
            + "row its next draw stays the same and its cooldown 0. In every row vanilla's has the Y motion of gravity "
            + "on the ground, -0.0784, where Obsidian's has none. Its UUID, which those draws make, and its place, "
            + "other motion, health and removal are compared"),
        new(
            "packets about entities over 32 blocks from the player",
            "the capture's view distance of 2 chunks ends vanilla's tracking there. Obsidian broadcasts by one range "
            + "of 100 blocks. The replay leaves such a packet out"),
        new(
            "the affected block of a scripted event",
            "EmitGameEvent fills in the block below for steps and landings, which vanilla's callers do themselves. The "
            + "replay records the script's block for these"),
        new(
            "mobs the warden touches",
            "vanilla pushes a mob only where the level's chunks tick entities. The capture marks its arena's chunks "
            + "for the entity storage alone, so no mob there counts, though each ticks. The replay's level ticks no "
            + "mob's position either, except where a snowball flies, whose own tick asks for it. No mob is near the "
            + "warden there"),
        new(
            "player ticks",
            "the capture's players don't tick either: both count down only the clocks the capture names"),
        new(
            "X and Z motion of a player from the warden's first touch",
            "a vanilla mob pushes a player it touches. Obsidian leaves that to the player's client "
            + "(docs/known-gaps/camels.md), and nothing slows the capture's players, so a push stays in their motion. "
            + "Their Y motion and what the touch does to the warden are compared"),
        new(
            "the last ten ticks of a player's damageCooldown",
            "vanilla counts it from 20 and lets every hit through at 10 or less. Obsidian counts from 10, so vanilla's "
            + "value is compared less 10, and as 0 from there on"),
        new(
            "removal packets of a row in which a player unloads",
            "the replay takes the player out of the level without the disconnect that would send them"),
        new(
            "meleePathDelay, stillTimeout",
            "always null: they belong to melee goals and happy ghasts"),
        new(
            "inlineShortValues, indentedLevels",
            "not read: they describe the capture's file"),
    ];

    // The rows a scenario is compared on: whole up to LastWholeRow, then up to LastRow by the fields in Projection.
    private sealed record RowLimit(int LastWholeRow, int LastRow, params string[] Projection);

    // The scenarios whose later rows need the roar, target lifecycle and melee of pull request 16b, which removes these
    // rows. Each stops after its last row.
    private static readonly Dictionary<string, RowLimit> RowLimits = new()
    {
        // The roar's target is chosen in row 96, after a touch, and the roar starts in 97.
        ["step_cooldown_and_investigation"] = new(96, 96),

        // The roar's target is chosen in row 124 and the roar starts in 125.
        ["snowballs_and_owner_memory"] = new(124, 124),

        // The first hurt, whose anger is 16b's, comes in row 3.
        ["saved_anger_merge_then_clamp"] = new(2, 2),

        // The anger is put in from row 21 and the roar starts in 23.
        ["stale_anger_leader_and_valid_suspect"] = new(
            20,
            22,
            "anger",
            "brain.activity",
            "brain.memories.minecraft:roar_target"),
    };

    [Fact]
    public async Task ReplaysCapturedVanillaWardenTicks()
    {
        using var fixture = ReadFixture();
        var root = fixture.RootElement;
        Assert.Equal("26.3", root.GetProperty("version").GetString());
        var scenarios = root.GetProperty("worldMobScenarios").EnumerateArray().ToArray();
        var names = scenarios.Select(scenario => scenario.GetProperty("name").GetString()!).ToArray();
        Assert.Equal(ScenarioCount, scenarios.Length);
        Assert.Equal(ScenarioCount, names.Distinct(StringComparer.Ordinal).Count());
        Assert.Empty(NotYetBuilt.Except(names));
        Assert.Empty(RowLimits.Keys.Except(names));

        var failures = new List<string>();
        for (var index = 0; index < scenarios.Length; index++)
        {
            var name = names[index];
            var result = await this.ReplayAsync(root, scenarios[index]);
            this.Print(name, result);

            var differs = result.Differences.Count > 0 || result.Unsupported is not null;
            if (result.Stopped is string stopped)
                failures.Add($"{name} {stopped}");
            else if (!differs && NotYetBuilt.Contains(name))
                failures.Add($"{name} matches vanilla now: take it out of {nameof(NotYetBuilt)}");
            else if (differs && !NotYetBuilt.Contains(name))
                failures.Add($"{name} {Headline(result)}");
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

    private static string Headline(Result result)
    {
        var first = result.Differences.FirstOrDefault(difference => !difference.IsPending)
            ?? result.Differences.FirstOrDefault();
        return first?.Text ?? result.Unsupported ?? result.Stopped ?? "nothing";
    }

    private void Print(string name, Result result)
    {
        var limit = RowLimits.GetValueOrDefault(name);
        if (result.Differences.Count == 0 && result.Unsupported is null && result.Stopped is null)
        {
            var through = limit is null ? string.Empty : $" (through row {limit.LastRow})";
            output.WriteLine($"MATCH {name}{through}");
            return;
        }

        output.WriteLine($"DIFF {name} {Headline(result)}");
        if (limit is not null)
            output.WriteLine($"    limited: whole rows through {limit.LastWholeRow}, last row {limit.LastRow}");
        if ((result.Stopped ?? result.Unsupported) is string ended)
            output.WriteLine($"    {ended}");

        output.WriteLine($"    first ticks: {FirstTicks(pending: false)}");
        output.WriteLine($"    first ticks, pending: {FirstTicks(pending: true)}");

        string FirstTicks(bool pending) => string.Join(' ', result.Differences
            .Where(difference => difference.IsPending == pending)
            .OrderBy(difference => difference.Tick)
            .Select(difference => $"{difference.Path}@{difference.Tick}"));
    }

    private async Task<Result> ReplayAsync(JsonElement root, JsonElement scenario)
    {
        var result = new Result();
        ScenarioRun? run = null;
        try
        {
            await using var context = TestServerFactory.CreateServer($"warden-ticks-{Guid.NewGuid():N}");
            run = new ScenarioRun(context, root, scenario, result);
            run.Spawn();

            var ticks = scenario.GetProperty("ticks").GetInt32();
            Assert.Equal(ticks, scenario.GetProperty("observations").GetArrayLength());
            var limit = RowLimits.GetValueOrDefault(scenario.GetProperty("name").GetString()!);
            for (var tick = 1; tick <= (limit?.LastRow ?? ticks); tick++)
            {
                await run.TickAsync(tick, tick > limit?.LastWholeRow ? limit.Projection : null);
            }
        }
        catch (NotSupportedException exception) when (exception.Message.Contains(NotSupportedYet))
        {
            result.Unsupported = $"ended at {run?.Phase}: {exception.Message}";
        }
        catch (Exception exception)
        {
            result.Stopped = $"stopped at {run?.Phase ?? "setup"} by {exception.GetType().Name}: {exception.Message}";
            output.WriteLine(exception.ToString());
        }
        return result;
    }

    private const string NotSupportedYet = "not supported by the replay yet";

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

        // The players the warden has touched, whose X and Z motion isn't compared from then on.
        private readonly HashSet<Obsidian.Entities.Player> pushedPlayers = [];

        /// <summary>What the replay is doing, for the message of a scenario that stops there.</summary>
        public string Phase { get; private set; } = "spawn";

        // Compares the whole row, or only the fields a projection names.
        public async Task TickAsync(int tick, string[]? projection)
        {
            this.Phase = $"tick {tick} start";
            var row = input.GetProperty("observations")[tick - 1];
            var expected = JsonNode.Parse(row.GetRawText())!.AsObject();
            await this.StartTickAsync(tick);

            var results = new JsonArray();
            foreach (var action in input.GetProperty("actions").EnumerateArray())
            {
                if (action.GetProperty("tick").GetInt32() != tick)
                    continue;

                var kind = action.GetProperty("kind").GetString()!;
                this.Phase = $"tick {tick} action {kind}";
                var acted = kind == "reload"
                    ? await this.ReloadAsync(action, expected["results"]![results.Count]!.AsObject(), tick)
                    : await this.ActAsync(kind, action);
                if (acted is not null)
                    results.Add(acted);
            }
            var actionMobDraws = this.lead.Random.Draws.Count;
            var actionLevelDraws = this.levelRandom.Draws.Count;

            this.SendHeldMetadata();

            this.Phase = $"tick {tick} entity ticks";
            await this.TickEntitiesAsync();

            this.Phase = $"tick {tick} observation";
            var actual = this.Observe(tick);
            actual["actionMobDraws"] = actionMobDraws;
            actual["actionLevelDraws"] = actionLevelDraws;
            actual["results"] = results;
            this.NameParts(expected);
            this.DropPushedMotion(expected["actors"]!.AsObject(), actual["actors"]!.AsObject());
            if (projection is null)
            {
                result.CompareObjects(expected, actual, tick, prefix: null);
                return;
            }

            foreach (var path in projection)
            {
                result.Compare(NodeAt(expected, path), NodeAt(actual, path), tick, path);
            }
        }

        private static JsonNode? NodeAt(JsonNode row, string path) =>
            path.Split('.').Aggregate((JsonNode?)row, (node, name) => node?[name]);

        // A mob pushes the players its box meets once it has moved, but no spectator (see Exclusions).
        private void DropPushedMotion(JsonObject expected, JsonObject actual)
        {
            foreach (var player in this.players)
            {
                var touches = player.GameMode != GameMode.Spectator
                    && this.IsPresent(this.Warden)
                    && MobTerrain.Overlaps(this.Warden.CurrentBox, player.CurrentBox);
                if (touches)
                    this.pushedPlayers.Add(player);

                if (!this.pushedPlayers.Contains(player))
                    continue;

                foreach (var row in new[] { expected, actual })
                {
                    if (row[$"player#{player.EntityId}"]?["motion"] is not JsonArray motion)
                        continue;

                    motion[0] = null;
                    motion[2] = null;
                }
            }
        }

        // Puts a row's actors and emissions in the form they're compared in.
        private void NameParts(JsonObject expected)
        {
            var actors = expected["actors"]!.AsArray();
            DropOpenCooldown(actors);
            expected["actors"] = ActorsByName(actors);
            expected["emissions"] = this.ExpectedStream(expected["emissions"]!.AsArray());
            expected["otherEmissions"] = this.ExpectedOtherStreams(expected["otherEmissions"]?.AsObject() ?? []);
        }

        // The capture's order: the players' clocks, then the actions, which TickAsync runs.
        private async Task StartTickAsync(int tick)
        {
            this.lead.Random.Draws.Clear();
            this.gate?.Random.Draws.Clear();
            this.levelRandom.Draws.Clear();
            this.soundRandom.Draws.Clear();
            foreach (var actor in this.actors)
            {
                actor.Random?.Draws.Clear();
            }

            this.emissions.Clear();
            this.hasPlayerLeft = false;
            this.dispatched.Clear();
            this.world.LevelData.GameTime = this.start + tick;

            foreach (var player in this.players)
            {
                if (this.IsPresent(player))
                    await TickClocksAsync(player);
            }
        }

        private static async Task TickClocksAsync(Obsidian.Entities.Player player)
        {
            player.DamageCooldown = Math.Max(0, player.DamageCooldown - 1);
            player.TickItemCooldowns();
            await player.TickWeaponUseAsync();
            if (player.ActivePotionEffects.TryGetValue(DarknessId, out var darkness))
                darkness.CurrentDuration = Math.Max(0, darkness.CurrentDuration - 1);
        }

        // Ticks the entities the level held as the loop began, in the order they entered it, each with its riders. The
        // warden was offered each game event as it happened. The level hands them to sculk after the entities.
        private async Task TickEntitiesAsync()
        {
            foreach (var entity in this.tickOrder.ToArray())
            {
                if (!this.IsPresent(entity) || entity.Vehicle is not null)
                    continue;

                // A mob that Peaceful takes away goes before its tick begins, which vanilla doesn't dispatch.
                var ticksBefore = (entity as Mob)?.AiTick;
                await this.TickWithRidersAsync(entity);
                if (this.IsPresent(entity) || entity is not Mob mob || mob.AiTick != ticksBefore)
                    this.dispatched.Add(entity.EntityId);
            }

            await this.world.TickMobGameEventsAsync();
            this.RegisterNewEntities();
            this.tickOrder.RemoveAll(entity => !this.IsPresent(entity));
        }

        private async Task TickWithRidersAsync(Entity entity)
        {
            entity.TickStartPosition = entity.Position;
            entity.TickBoardingCooldown();
            entity.IsBackInSeat = false;
            await entity.TickAsync();

            // The level runs the contact pass straight after each entity's tick.
            if (this.IsPresent(entity))
                await this.world.EntityContacts.TouchAsync(entity);
            if (entity.Vehicle is not null && !entity.IsBackInSeat)
                entity.ReturnToSeat();
            this.RegisterNewEntities();

            foreach (var rider in entity.Passengers.ToArray())
            {
                if (!ReferenceEquals(rider.Vehicle, entity) || !this.IsPresent(rider))
                    continue;

                if (rider is IPlayer)
                    rider.ReturnToSeat();
                else
                    await this.TickWithRidersAsync(rider);
            }
        }

        private bool IsPresent(Entity entity) => entity is IPlayer player
            ? this.world.Players.TryGetValue(player.Uuid, out var listed) && ReferenceEquals(listed, player)
            : ReferenceEquals(this.world.FindEntity(entity.Uuid), entity);
    }
}
