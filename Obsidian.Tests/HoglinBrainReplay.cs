#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Obsidian.API;
using Obsidian.API.AI;
using Obsidian.Entities;
using Obsidian.Entities.AI;
using Obsidian.Entities.AI.Brain;
using Obsidian.Nbt;
using Obsidian.Tests.Fakes;
using Obsidian.Utilities;
using Obsidian.WorldData;
using Xunit;
using Xunit.Abstractions;

namespace Obsidian.Tests;

/// <summary>
/// Replays the named hoglin captures on a sand floor with their recorded actors, players and actions. One test
/// compares each spawn and tick, including immediate action results and herd state between mob ticks where recorded.
/// The case reports include scene set-up differences and recorded fields that have no accessor yet.
/// </summary>
public sealed partial class HoglinBrainReplay(ITestOutputHelper output)
{
    private static readonly string[] Cases =
    [
        "hoglin_spawn_adult",
        "hoglin_spawn_baby",
        "hoglin_repellent_timing_and_walk_away",
        "hoglin_pacified_expiry_and_hurt",
        "hoglin_outnumbered_retreat_on_rejected_hit",
        "hoglin_equal_herd_and_adult_melee",
        "hoglin_baby_follow_attack_and_retreat",
        "hoglin_reload_volatile_brain",
        "hoglin_breed_after_pacification",
        "hoglin_baby_conversion_and_reset",
    ];

    // The memories each row records.
    private static readonly MemoryKey[] Observed =
    [
        VanillaMemories.Mobs,
        VanillaMemories.VisibleMobs,
        VanillaMemories.NearestPlayers,
        VanillaMemories.NearestVisiblePlayer,
        VanillaMemories.NearestVisibleTargetablePlayer,
        VanillaMemories.NearestVisibleTargetablePlayers,
        VanillaMemories.NearestVisibleAdult,
        VanillaMemories.NearestVisibleAdultPiglin,
        VanillaMemories.NearestVisibleAdultHoglins,
        VanillaMemories.VisibleAdultPiglinCount,
        VanillaMemories.VisibleAdultHoglinCount,
        VanillaMemories.AttackTarget,
        VanillaMemories.AttackCoolingDown,
        VanillaMemories.CantReachWalkTargetSince,
        VanillaMemories.Pacified,
        VanillaMemories.AvoidTarget,
        VanillaMemories.BreedTarget,
        VanillaMemories.IsPanicking,
        VanillaMemories.HuntedRecently,
        VanillaMemories.HurtBy,
        VanillaMemories.HurtByEntity,
        VanillaMemories.NearestRepellent,
        VanillaMemories.LookTarget,
        VanillaMemories.WalkTarget,
        VanillaMemories.Path,
    ];

    // The capture's player: new UUID(0, 1).
    private static readonly Guid PlayerUuid = new("00000000-0000-0000-0000-000000000001");

    private const string SceneCheck = "scene";

    private const string GapPage = "docs/known-gaps/hoglins.md";
    private const int ArenaChunkRadius = 2;

    // Starts the text that stands in for a recorded field Obsidian has no accessor for.
    private const string UnobservedPrefix = "unobserved, needs ";

    /// <summary>A known gap the comparison leaves out, with the page that describes it.</summary>
    private sealed record Exclusion(string Name, string Gap);

    // Vanilla's Entity.move plays a step sound per block walked, which Obsidian doesn't play. The capture names the
    // sound seed draws made within a step sound, heard or not. The replay drops them from vanilla's row and skips the
    // same draws at the same points in Obsidian's sound stream, so the seeds of the sounds around them still compare.
    private static readonly Exclusion StepSounds = new("step sounds and their seed draws", GapPage);

    // Vanilla sends a mob's sound to the players within 16 blocks (more for a louder sound); Obsidian sends it to every
    // player in entity broadcast range. The replay leaves out the sounds vanilla's rule would keep from the player, and
    // prints how many it left out.
    private static readonly Exclusion SoundRange = new("mob sounds beyond vanilla's hearing range", GapPage);

    // Vanilla's Entity constructor draws the UUID and the starting yaw from the mob's random; Obsidian draws neither
    // from it. The replay takes those five draws itself and gives the hoglin the UUID they make.
    private static readonly Exclusion ConstructorDraws = new("who takes the UUID and yaw draws", GapPage);

    // Obsidian's player has no tick count. The capture never ticks its player, so vanilla's is 0 in every row; a row
    // with another value isn't left out.
    private static readonly Exclusion PlayerTickCount = new("the unticked player's tick count of 0", GapPage);

    // Vanilla counts a player's damage cooldown from 20 and lets a hit through at 10; Obsidian counts those 10 only.
    private static readonly Exclusion CooldownTail =
        new("the last 10 ticks of a player's damage cooldown, which protect nothing", GapPage);

    // The ordinary piglin has its own spawn and hurt draws and runs on goals. Its captured gear is applied at spawn.
    private static readonly Exclusion PiglinSpawn = new(
        "ordinary piglin spawn gear and age, spawn and hurt draws, and per-tick loot pickup, follow range, "
        + "attack damage and navigation speed", GapPage);

    // The captured horizontal velocity includes retained contact motion and the tick-26 hit in the same vector.
    private static readonly Exclusion PlayerPush = new(
        "player's horizontal motion after baby hoglin contact, including tick-26 knockback, ticks 24–44", GapPage);

    // Vanilla plays a mob's voice at the spot the mob is at; Obsidian sends every mob's sounds from the mob, so they
    // follow it. The replay takes the source position at the start of the action or mob step.
    private static readonly Exclusion SoundPackets = new("mob sounds sent from the mob, not its position", GapPage);

    // Vanilla's navigation has no speed until its first path; Obsidian's starts at 1 for the zombie.
    private static readonly Exclusion UnusedNavigationSpeed =
        new("the navigation speed of a zombie that never had a path", GapPage);

    // Vanilla moves a converted mob once more after it's discarded; Obsidian ends its tick there.
    private static readonly Exclusion DiscardedLastMove =
        new("the move a converted hoglin makes after it's discarded", GapPage);

    private static readonly Exclusion[] Exclusions =
    [
        StepSounds,
        SoundRange,
        ConstructorDraws,
        PlayerTickCount,
        PlayerPush,
        CooldownTail,
        PiglinSpawn,
        SoundPackets,
        UnusedNavigationSpeed,
        DiscardedLastMove
    ];

    [Fact]
    public async Task ReplaysCapturedVanillaHoglinTicks()
    {
        using var fixture = ReadFixture();
        var root = fixture.RootElement;
        Assert.Equal("26.3", root.GetProperty("version").GetString());
        Assert.Matches("^[0-9A-Fa-f]{64}$", root.GetProperty("jarSha256").GetString()!);

        var scenarios = root.GetProperty("worldMobScenarios").EnumerateArray().ToArray();
        var differing = new List<string>();
        foreach (var name in Cases)
        {
            var scenario = Assert.Single(scenarios, entry => entry.GetProperty("name").GetString() == name);
            var report = await ReplayAsync(root, scenario);
            this.Write(name, scenario.GetProperty("ticks").GetInt32(), report);
            if (!report.Matches)
                differing.Add($"{name}: {report.Summary}");
        }

        var excluded = Exclusions.Select(exclusion => $"{exclusion.Name} ({exclusion.Gap})");
        output.WriteLine($"Excluded: {string.Join("; ", excluded)}");
        Assert.True(
            differing.Count == 0,
            $"Cases differing from vanilla:{Environment.NewLine}{string.Join(Environment.NewLine, differing)}");
    }

    private static async Task<Report> ReplayAsync(JsonElement root, JsonElement input)
    {
        var ticks = input.GetProperty("ticks").GetInt32();
        Assert.True(ticks > 0);
        Assert.Equal(ticks, input.GetProperty("observations").GetArrayLength());

        await using var context = TestServerFactory.CreateServer($"hoglin-ticks-{Guid.NewGuid():N}");
        var run = new ScenarioRun(context, root, input);
        run.Spawn();
        for (var tick = 1; tick <= ticks; tick++)
        {
            try
            {
                await run.TickAsync(tick);
            }
            catch (Exception error)
            {
                run.Report.Differences.Add(new Difference($"tick {tick}", "tickException", "nothing", error.ToString()));
            }

            run.Report.LastTick = tick;
        }

        return run.Report;
    }

    // Writes a case's result, then every differing field once, at the first tick it differs.
    private void Write(string name, int ticks, Report report)
    {
        output.WriteLine(report.Matches ? $"MATCH: {name}" : $"DIFF: {name}: {report.Summary}");
        output.WriteLine($"  Ticks: {report.LastTick}/{ticks}");
        var scene = report.Differences.Where(IsScene).ToArray();
        var sceneUnobserved = report.Unobserved.Values.Count(IsScene);
        var sceneSummary = scene.Length > 0
            ? $"{scene.Length} differences, first at {scene[0]}"
            : "observed fields match";
        if (sceneUnobserved > 0)
            sceneSummary += $"; {sceneUnobserved} fields unobserved";
        if (scene.Length == 0 && sceneUnobserved == 0)
            sceneSummary = "matches";

        output.WriteLine($"  Scene set-up: {sceneSummary}");
        foreach (var control in report.ActorSetupControls)
        {
            output.WriteLine($"  Scene set-up control: {control}");
        }

        foreach (var field in report.Differences.GroupBy(difference => AnyIndex(difference.Field)))
        {
            output.WriteLine($"  {field.Count()}x {field.First()}");
        }

        foreach (var (field, first) in report.Unobserved)
        {
            output.WriteLine($"  UNOBSERVED {field}: {first}");
        }
        output.WriteLine($"  Sounds left out by \"{SoundRange.Name}\": {report.SoundsOutOfRange}");
    }

    private static bool IsScene(Difference difference) =>
        difference.When is SceneCheck or "spawn"
        || difference.Field.StartsWith("scene.", StringComparison.Ordinal)
        || difference.Field.StartsWith("repellentSites", StringComparison.Ordinal)
        || difference.Field.StartsWith("playerPosition", StringComparison.Ordinal)
        || difference.When == "tick 1" && difference.Field.StartsWith("players", StringComparison.Ordinal);

    private static string AnyIndex(string field) => ArrayIndex().Replace(field, "[*]");

    [GeneratedRegex(@"\[\d+\]")]
    private static partial Regex ArrayIndex();

    /// <summary>One value that differs: when (the spawn or a tick), which field, and both values as JSON.</summary>
    private sealed record Difference(string When, string Field, string Vanilla, string Obsidian)
    {
        public override string ToString() =>
            $"{this.When}, field {this.Field}: vanilla={this.Vanilla}, Obsidian={this.Obsidian}";
    }

    /// <summary>What one case's comparison found.</summary>
    private sealed class Report
    {
        public List<Difference> Differences { get; } = [];

        // The recorded fields Obsidian can't be asked for, each with the first row it was wanted in.
        public Dictionary<string, Difference> Unobserved { get; } = [];

        public List<string> ActorSetupControls { get; } = [];

        public int SoundsOutOfRange { get; set; }

        public int LastTick { get; set; }

        public bool Matches => this.Differences.Count == 0 && this.Unobserved.Count == 0;

        public string Summary
        {
            get
            {
                var first = this.Differences.Count > 0
                    ? $"{this.Differences.Count} differences, first at {this.Differences[0]}"
                    : "no observed field differs";
                return this.Unobserved.Count == 0
                    ? first
                    : $"{first}; {this.Unobserved.Count} fields unobserved: {string.Join(", ", this.Unobserved.Keys)}";
            }
        }

        public void Compare(string when, JsonNode? expected, JsonNode? actual, string field) =>
            this.Compare(
                when,
                JsonSerializer.SerializeToElement(expected),
                JsonSerializer.SerializeToElement(actual),
                field);

        public void Compare(string when, JsonElement expected, JsonElement actual, string field)
        {
            if (actual.ValueKind == JsonValueKind.String
                && actual.GetString()!.StartsWith(UnobservedPrefix, StringComparison.Ordinal))
            {
                var missing = new Difference(when, field, Format(expected), actual.GetString()!);
                this.Unobserved.TryAdd(AnyIndex(field), missing);
                return;
            }

            if (expected.ValueKind != actual.ValueKind)
            {
                this.Add(when, expected, actual, field);
                return;
            }

            switch (expected.ValueKind)
            {
                case JsonValueKind.Object:
                    this.CompareObjects(when, expected, actual, field);
                    break;
                case JsonValueKind.Array:
                    this.CompareArrays(when, expected, actual, field);
                    break;
                case JsonValueKind.Number:
                    if (!NumbersEqual(expected, actual))
                        this.Add(when, expected, actual, field);
                    break;
                default:
                    if (!JsonElement.DeepEquals(expected, actual))
                        this.Add(when, expected, actual, field);
                    break;
            }
        }

        private void CompareObjects(string when, JsonElement expected, JsonElement actual, string field)
        {
            foreach (var property in expected.EnumerateObject())
            {
                var name = field.Length == 0 ? property.Name : $"{field}.{property.Name}";
                if (actual.TryGetProperty(property.Name, out var value))
                    this.Compare(when, property.Value, value, name);
                else
                    this.Differences.Add(new Difference(when, name, Format(property.Value), "nothing"));
            }

            foreach (var property in actual.EnumerateObject())
            {
                if (expected.TryGetProperty(property.Name, out _))
                    continue;

                var name = field.Length == 0 ? property.Name : $"{field}.{property.Name}";
                this.Differences.Add(new Difference(when, name, "nothing", Format(property.Value)));
            }
        }

        // Arrays of different lengths are one difference, whole, so every missing draw, node or behaviour shows.
        private void CompareArrays(string when, JsonElement expected, JsonElement actual, string field)
        {
            if (expected.GetArrayLength() != actual.GetArrayLength())
            {
                this.Add(when, expected, actual, field);
                return;
            }

            for (var index = 0; index < expected.GetArrayLength(); index++)
            {
                this.Compare(when, expected[index], actual[index], $"{field}[{index}]");
            }
        }

        private void Add(string when, JsonElement expected, JsonElement actual, string field) =>
            this.Differences.Add(new Difference(when, field, Format(expected), Format(actual)));

        // Integers compare exactly; other numbers as doubles, which both sides' shortest float text converts to alike.
        private static bool NumbersEqual(JsonElement expected, JsonElement actual)
        {
            if (expected.TryGetInt64(out var expectedInteger) && actual.TryGetInt64(out var actualInteger))
                return expectedInteger == actualInteger;

            return expected.GetDouble() == actual.GetDouble();
        }

        private static string Format(JsonElement value) => JsonSerializer.Serialize(value);
    }

    /// <summary>A gate, its random and its children as the brain declared them, before any shuffle.</summary>
    private sealed record Gate(GateBehavior Behavior, TickRandom Random, BrainBehavior[] Declared);

    /// <summary>One case's level, participants, and random streams.</summary>
    private sealed partial class ScenarioRun(RealServerContext context, JsonElement root, JsonElement input)
    {
        private readonly World world = context.World;
        private readonly long start = root.GetProperty("startGameTime").GetInt64();
        private readonly TickRandom random = new(input.GetProperty("seed").GetInt64());
        private readonly TickRandom levelRandom = new(input.GetProperty("levelSeed").GetInt64());
        private readonly TickRandom playerRandom = new(input.GetProperty("playerSeed").GetInt64());
        private readonly SoundRandom soundRandom = new(root.GetProperty("soundSeed").GetInt64());
        private readonly HashSet<IEntity> known = new(ReferenceEqualityComparer.Instance);

        // The level's tick list: the order the mobs joined it.
        private readonly List<Mob> order = [];
        private Hoglin hoglin = null!;
        private Obsidian.Entities.Player player = null!;
        private List<Gate> gates = [];

        public Report Report { get; } = new();

        private TestClient Client => Assert.IsType<TestClient>(this.player.Client);

        private int CurrentTick => (int)(this.world.LevelData.GameTime - this.start);

        public void Spawn()
        {
            this.BuildArena();
            this.world.LevelData.GameTime = this.start;
            this.world.GrowthRandom = this.levelRandom;

            this.CompareSeeds(input, input.GetProperty("observations")[0].GetProperty("gates"), string.Empty);
            var id = root.GetProperty("entityId").GetInt32();
            this.hoglin = Assert.IsType<Hoglin>(this.SpawnMob(input, id, this.random));
            this.gates = SeedGates(this.hoglin, input.GetProperty("gateSeed").GetInt64());
            this.CompareSpawn(input, this.hoglin, this.random, string.Empty);

            this.SpawnActors();
            var spawnDraws = input.GetProperty("spawnDraws");
            this.Report.Compare("spawn",
                this.WithoutSuppliedDraws(JsonNode.Parse(spawnDraws.GetRawText())!.AsArray()),
                this.WithoutSuppliedDraws(Draws(this.levelRandom)),
                "spawnDraws");
            this.levelRandom.BeforeDraw = this.TakePiglinReactionDraws;

            this.player = AddPlayer(context, root, input.GetProperty("playerPosition"));
            if (input.TryGetProperty("childSeed", out _))
            {
                // The synthetic client already has the arena, so it can receive the real spawn packet.
                for (var x = -ArenaChunkRadius; x <= ArenaChunkRadius; x++)
                {
                    for (var z = -ArenaChunkRadius; z <= ArenaChunkRadius; z++)
                    {
                        this.player.LoadedChunks.Add(NumericsHelper.IntsToLong(x, z));
                    }
                }
            }

            this.player.ContactEffectRandom = new MobRandom(this.playerRandom);
            this.world.SoundSeedRandom = this.soundRandom;
            this.nextLifecycleId = root.GetProperty("entityCounter").GetInt32() + this.order.Count + 2;
            this.ComparePlayerPlacement(SceneCheck, input.GetProperty("playerPosition"));
        }

        // Check the declared mob and gate seeds separately from what the entities actually draw at spawn.
        private void CompareSeeds(JsonElement spec, JsonElement gates, string field)
        {
            var draws = spec.GetProperty("constructionDraws");
            var expected = new JsonObject { ["seed"] = Stream(draws, spec.GetProperty("nextSpawnRandom")) };
            var actual = new JsonObject { ["seed"] = Drawn(draws, spec.GetProperty("seed").GetInt64()) };

            if (spec.TryGetProperty("spawnDraws", out var spawnDraws))
            {
                // The shared list includes actors. The primary's continuation is at its own spawn boundary.
                var end = spec.GetProperty("spawnLevelDrawsEnd").GetInt32();
                var prefix = JsonSerializer.SerializeToElement(spawnDraws.EnumerateArray().Take(end).ToArray());
                expected["levelSeed"] = Stream(prefix, spec.GetProperty("nextSpawnLevel"));
                actual["levelSeed"] = Drawn(prefix, spec.GetProperty("levelSeed").GetInt64());
            }

            if (gates.ValueKind == JsonValueKind.Array)
            {
                var gateSeed = spec.GetProperty("gateSeed").GetInt64();
                foreach (var gate in gates.EnumerateArray())
                {
                    var name = gate.GetProperty("activity").GetString()!;
                    var gateDraws = gate.GetProperty("draws");
                    expected[name] = Stream(gateDraws, gate.GetProperty("next"));
                    var offset = GateOffset(name[..name.IndexOf(':')]);
                    actual[name] = Drawn(gateDraws, gateSeed + offset);
                }
            }

            this.Report.Compare(SceneCheck, expected, actual, field);
        }

        private static JsonObject Stream(JsonElement draws, JsonElement next) => new()
        {
            ["draws"] = JsonNode.Parse(draws.GetRawText()),
            ["next"] = next.GetInt32()
        };

        // Takes as many draws, of the same widths, from a new random.
        private static JsonObject Drawn(JsonElement draws, long seed)
        {
            var random = new TickRandom(seed);
            foreach (var draw in draws.EnumerateArray())
            {
                random.Next(draw[0].GetInt32());
            }
            return new JsonObject
            {
                ["draws"] = Draws(random),
                ["next"] = random.Peek()
            };
        }

        private void CompareSpawn(JsonElement spec, Mob mob, TickRandom mobRandom, string field)
        {
            var actual = new JsonObject
            {
                ["constructionDraws"] = Draws(mobRandom),
                ["nextSpawnRandom"] = mobRandom.Peek(),
                ["spawnLevelDrawsEnd"] = this.levelRandom.Draws.Count,
                ["nextSpawnLevel"] = this.levelRandom.Peek(),
                ["spawnState"] = ObserveActorState(mob)
            };

            if (mob is Hoglin hoglin)
            {
                var saved = Assert.IsType<NbtCompound>(EntityNbt.Save(hoglin));
                var savedBrain = saved.HasTag("Brain") ? saved["Brain"] : null;
                actual["spawnBrain"] = ObserveBrain(hoglin);
                actual["savedSpawnBrain"] = PlainNbt(savedBrain);
                actual["spawnBrainNbt"] = TypedNbt(savedBrain);
            }

            var expected = new JsonObject();
            foreach (var (name, _) in actual)
            {
                var value = spec.GetProperty(name);
                expected[name] = name == "spawnBrainNbt"
                    ? TypedNbt(ParseSaved(value.GetString()!))
                    : JsonNode.Parse(value.GetRawText());
            }

            if (mob is Piglin)
                DropPiglinSpawn(expected, actual);

            DropUnusedNavigationSpeed(expected["spawnState"]!, actual["spawnState"]!, mob);
            this.Report.Compare("spawn", expected, actual, field);
        }

        public async Task TickAsync(int tick)
        {
            var expected = JsonNode.Parse(input.GetProperty("observations")[tick - 1].GetRawText())!.AsObject();
            var lifecycle = new JsonObject();
            this.StartTick(tick, expected);
            var actionResults = await this.ActAsync(tick, expected, lifecycle);

            var actorActionDraws = this.actors.Select(actor => actor.Random.Draws.Count).ToList();
            var actionDraws = this.random.Draws.Count;
            var playerActionDraws = this.playerRandom.Draws.Count;
            var levelOffsets = new JsonArray(this.levelRandom.Draws.Count);

            var herdSteps = new JsonArray();
            foreach (var mob in (List<Mob>)[.. this.order])
            {
                if (!mob.IsRemoved)
                {
                    this.RecordSoundPositions();
                    try
                    {
                        await mob.TickAsync();
                    }
                    catch (Exception error)
                    {
                        this.Report.Differences.Add(new Difference(
                            $"tick {tick}", $"mobs[{mob.EntityId}].tickException", "nothing", error.ToString()));
                    }

                    this.ObservePackets();
                    this.TakePiglinReactionDraws();
                    this.NumberNewEntities();
                }

                levelOffsets.Add(this.levelRandom.Draws.Count);
                if (this.observeHerdSteps)
                    herdSteps.Add(new JsonObject { ["id"] = mob.EntityId, ["herd"] = this.ObserveHerd() });
            }

            this.soundRandom.FinishTick();

            var born = this.ObserveBirths(lifecycle, actorActionDraws);
            var actual = ObserveMob(this.hoglin, this.player);
            actual["tick"] = this.CurrentTick;
            actual["hoglin"] = ObserveHoglin(this.hoglin);
            actual["brain"] = ObserveBrain(this.hoglin);
            actual["actors"] = new JsonArray([.. this.actors
                .Select((actor, index) => (JsonNode)ObserveActor(actor, actorActionDraws[index]))]);
            actual["players"] = new JsonArray(this.ObservePlayer(playerActionDraws));
            actual["playerPosition"] = Vector(this.player.Position);
            actual["born"] = born;
            actual["actionResults"] = actionResults;
            if (this.observeHerdSteps)
                actual["herdSteps"] = herdSteps;
            actual["actionDraws"] = actionDraws;
            actual["levelDrawOffsets"] = levelOffsets;
            if (input.TryGetProperty("repellentSites", out var sites))
                actual["repellentSites"] = this.RepellentSites(sites);
            this.ObserveRandoms(actual);
            this.AddEvents(actual);
            foreach (var (name, value) in lifecycle)
            {
                actual[name] = value?.DeepClone();
            }

            DropPlayerTickCount(expected);
            DropCooldownTail(expected);
            this.DropContactAndHitMotion(tick, expected, actual);
            this.DropPiglinSpawnState(expected, actual);
            this.DropUnusedNavigationSpeeds(expected, actual);
            this.DropDiscardedLastMove(expected, actual);
            this.Report.Compare($"tick {tick}", expected, actual, string.Empty);
        }

        private void StartTick(int tick, JsonObject expected)
        {
            this.random.Draws.Clear();
            this.levelRandom.Draws.Clear();
            this.playerRandom.Draws.Clear();
            this.soundRandom.StartTick(DropStepSounds(expected));
            foreach (var gate in this.gates.Concat(this.actors.SelectMany(actor => actor.Gates)))
            {
                gate.Random.Draws.Clear();
            }

            foreach (var actor in this.actors)
            {
                actor.Random.Draws.Clear();
            }

            this.StartEvents();
            this.world.LevelData.GameTime = this.start + tick;
        }

        private void ObserveRandoms(JsonObject row)
        {
            row["randomDraws"] = Draws(this.random);
            row["nextRandom"] = this.random.Peek();
            row["levelDraws"] = Draws(this.levelRandom);
            row["nextLevel"] = this.levelRandom.Peek();
            row["soundRandomDraws"] = new JsonArray([.. this.soundRandom.Draws
                .Select(draw => (JsonNode)new JsonArray(draw.Bits, draw.Value))]);
            row["gates"] = new JsonArray([.. this.gates
                .Select(gate => (JsonNode)ObserveGate(this.hoglin.Brain!, gate))]);
        }
    }

    // Takes the constructor draws exclusion's draws: the UUID's two longs of two 32-bit draws each, then the starting
    // yaw's float of 24 bits. The UUID is Mth.createInsecureUUID's: version 4 and the IETF variant over the two longs.
    private static Guid TakeUuidAndYawDraws(TickRandom random)
    {
        var most = (random.NextLong() & ~0xF000L) | 0x4000L;
        var least = (random.NextLong() & 0x3FFFFFFFFFFFFFFFL) | long.MinValue;
        random.NextFloat();

        var hex = $"{most:x16}{least:x16}";
        return Guid.ParseExact(hex, "N");
    }

    // Gives each gate its own random, seeded by its activity as the capture seeds it, in the brain's order.
    private static List<Gate> SeedGates(Mob mob, long seed)
    {
        var gates = new List<Gate>();
        foreach (var behavior in mob.Brain?.Behaviors().OfType<GateBehavior>() ?? [])
        {
            var random = new TickRandom(seed + GateOffset(mob.Brain!.ActivityOf(behavior)?.Name));
            behavior.Random = random;
            gates.Add(new Gate(behavior, random, [.. behavior.Children]));
        }
        return gates;
    }

    // HoglinCapture.seedGate: the idle gate has the case's gate seed and the avoid gate the next one.
    private static int GateOffset(string? activity) => activity switch
    {
        "idle" => 0,
        "avoid" => 1,
        _ => throw new InvalidDataException($"The capture has no gate in the activity {activity}")
    };

    // Stands in for a recorded field Obsidian can't be asked for. It fails the case until the accessor exists and the
    // observation reads it.
    private static JsonValue Unobserved(string accessor) => JsonValue.Create(UnobservedPrefix + accessor);
}
