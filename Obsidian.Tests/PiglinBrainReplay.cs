#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.Entities;
using Obsidian.Entities.AI.Brain;
using Obsidian.Tests.Fakes;
using Obsidian.WorldData;
using Xunit;
using Xunit.Abstractions;
using GamePlayer = Obsidian.Entities.Player;

namespace Obsidian.Tests;

/// <summary>Replays recorded vanilla ordinary-piglin spawns, actions and whole-mob ticks.</summary>
public sealed partial class PiglinBrainReplay(ITestOutputHelper output)
{
    private sealed record Fixture(string File, string[] Cases);

    private static readonly Fixture TickFixture = new("piglin_ticks.json",
        [
            "piglin_spawn_crossbow",
            "piglin_spawn_sword",
            "piglin_spawn_baby",
            "piglin_spawn_structure",
            "piglin_idle_look_and_stroll",
            "piglin_sword_chase_and_melee",
            "piglin_target_priority",
            "piglin_retaliation_and_alerts",
            "piglin_universal_anger",
            "piglin_avoid_zombified_and_zoglin",
            "piglin_baby_hurt_and_nemesis_fear",
            "piglin_hoglin_outnumbered_retreat",
            "piglin_target_loss_and_death",
            "piglin_repellent_and_door",
        ]);

    [Fact]
    public Task ReplaysCapturedVanillaPiglinTicks() => this.ReplayFixtureAsync(TickFixture);

    [Fact]
    public Task ReplaysCapturedVanillaPiglinWeaponTicks() => this.ReplayFixtureAsync(WeaponFixture);

    [Fact]
    public Task ReplaysCapturedVanillaPiglinItemTicks() => this.ReplayFixtureAsync(ItemFixture);

    [Fact]
    public Task ReplaysCapturedVanillaPiglinHuntTicks() => this.ReplayFixtureAsync(HuntFixture);

    private async Task ReplayFixtureAsync(Fixture fixture)
    {
        var differing = new List<string>();
        using var document = ReadFixture(fixture.File);
        var root = document.RootElement;
        Assert.Equal("26.3", root.GetProperty("version").GetString());
        Assert.Matches("^[0-9A-Fa-f]{64}$", root.GetProperty("jarSha256").GetString()!);

        var scenarios = root.GetProperty("worldMobScenarios").EnumerateArray().ToArray();
        Assert.Equal(fixture.Cases, scenarios.Select(spec => spec.GetProperty("name").GetString()));
        foreach (var scenario in scenarios)
        {
            var name = scenario.GetProperty("name").GetString()!;
            await using var context = TestServerFactory.CreateServer($"piglin-ticks-{Guid.NewGuid():N}");
            var run = new ScenarioRun(context, root, scenario);
            await run.ReplayAsync();

            var first = run.Report.Fields.Values.FirstOrDefault();
            if (first is null)
            {
                output.WriteLine($"MATCH {name}");
                this.WriteNotes(run);
                continue;
            }

            var summary = $"DIFF {name} {first}";
            differing.Add(summary);
            output.WriteLine(summary);
            foreach (var detail in run.Report.Fields.Values.Skip(1))
                output.WriteLine($"  {detail}");

            this.WriteNotes(run);
        }

        foreach (var exclusion in Exclusions)
            output.WriteLine($"Excluded {exclusion}");

        Assert.True(differing.Count == 0, string.Join(Environment.NewLine, differing));
    }

    private void WriteNotes(ScenarioRun run)
    {
        foreach (var note in run.Notes)
            output.WriteLine($"  Note: {note}");
    }

    private static JsonDocument ReadFixture(string file, [CallerFilePath] string source = "")
    {
        var path = Path.Join(Path.GetDirectoryName(source), "Assets", file);
        using var stream = File.OpenRead(path);
        return JsonDocument.Parse(stream);
    }

    private sealed record Difference(int Tick, string Field, string Expected, string Actual)
    {
        public override string ToString() => $"tick {Tick} {Field}: expected {Expected}, got {Actual}";
    }

    // Compare every frame, retaining the earliest difference for each field across array entries.
    private sealed class Comparison
    {
        public Dictionary<string, Difference> Fields { get; } = new(StringComparer.Ordinal);

        public void Compare(int tick, string field, JsonNode? expected, JsonNode? actual) =>
            this.Compare(
                tick,
                field,
                JsonSerializer.SerializeToElement(expected),
                JsonSerializer.SerializeToElement(actual));

        private void Compare(int tick, string field, JsonElement expected, JsonElement actual)
        {
            if (expected.ValueKind != actual.ValueKind)
            {
                this.Add(tick, field, expected, actual);
                return;
            }

            switch (expected.ValueKind)
            {
                case JsonValueKind.Object:
                    foreach (var entry in expected.EnumerateObject())
                    {
                        var path = $"{field}.{entry.Name}";
                        if (actual.TryGetProperty(entry.Name, out var value))
                            this.Compare(tick, path, entry.Value, value);
                        else
                            this.Add(tick, path, entry.Value, default);
                    }

                    foreach (var entry in actual.EnumerateObject())
                    {
                        if (!expected.TryGetProperty(entry.Name, out _))
                            this.Add(tick, $"{field}.{entry.Name}", default, entry.Value);
                    }

                    break;
                case JsonValueKind.Array:
                    var count = expected.GetArrayLength();
                    var observed = actual.GetArrayLength();
                    if (count != observed)
                        this.Record(tick, $"{field}.length", count.ToString(), observed.ToString());

                    for (var index = 0; index < Math.Min(count, observed); index++)
                        this.Compare(tick, $"{field}[{index}]", expected[index], actual[index]);

                    break;
                case JsonValueKind.Number:
                    if (!EqualNumbers(expected, actual))
                        this.Add(tick, field, expected, actual);

                    break;
                default:
                    if (!JsonElement.DeepEquals(expected, actual))
                        this.Add(tick, field, expected, actual);

                    break;
            }
        }

        private static bool EqualNumbers(JsonElement expected, JsonElement actual)
        {
            if (expected.TryGetInt64(out var left) && actual.TryGetInt64(out var right))
                return left == right;

            return expected.GetDouble() == actual.GetDouble();
        }

        private void Add(int tick, string field, JsonElement expected, JsonElement actual) =>
            this.Record(tick, field, Format(expected), Format(actual));

        private void Record(int tick, string field, string expected, string actual) =>
            this.Fields.TryAdd(ArrayIndex().Replace(field, "[*]"), new Difference(tick, field, expected, actual));

        private static string Format(JsonElement value) =>
            value.ValueKind == JsonValueKind.Undefined ? "<missing field>" : value.GetRawText();
    }

    [GeneratedRegex(@"\[\d+\]")]
    private static partial Regex ArrayIndex();

    private sealed record Gate(string? Label, GateBehavior Behavior, TickRandom Random, BrainBehavior[] Declared);

    private class TickRandom(long seed) : LegacyRandomSource(seed)
    {
        public List<(int Bits, int Value)> Draws { get; } = [];

        public int ActionEnd { get; private set; }

        public void MarkActionEnd() => this.ActionEnd = this.Draws.Count;

        public override int Next(int bits)
        {
            var value = base.Next(bits);
            this.Draws.Add((bits, value));
            return value;
        }

        public int Peek() => new LegacyRandomSource(this.State ^ 0x5DEECE66DL).NextInt();
    }

    // The level's sound seeds. Obsidian plays no step sounds, so the draws the capture names as a step sound's are taken
    // where vanilla took them, and every other seed is still Obsidian's own draw.
    private sealed class SoundRandom(long seed) : TickRandom(seed)
    {
        private bool stepping;

        public IReadOnlySet<int> StepDraws { get; set; } = new HashSet<int>();

        /// <summary>Takes the step sounds' draws that come next, no further than vanilla's stream was at.</summary>
        public void TakeStepSounds(int end)
        {
            this.stepping = true;
            while (this.Draws.Count < end && this.StepDraws.Contains(this.Draws.Count))
                base.Next(32);

            this.stepping = false;
        }

        public override int Next(int bits)
        {
            if (!this.stepping)
                this.TakeStepSounds(int.MaxValue);

            return base.Next(bits);
        }
    }

    private sealed partial class ScenarioRun(RealServerContext context, JsonElement root, JsonElement input)
    {
        private readonly World world = context.World;
        private readonly string name = input.GetProperty("name").GetString()!;
        private readonly long start = (input.TryGetProperty("startGameTime", out var own)
            ? own
            : root.GetProperty("startGameTime")).GetInt64();
        private readonly TickRandom levelRandom = new(input.GetProperty("levelSeed").GetInt64());
        private readonly SoundRandom soundRandom = new(root.GetProperty("soundSeed").GetInt64());

        // Registration order, including inert actors. The primary actor has a separate row in the fixture.
        private readonly List<SeededActor> order = [];
        private readonly List<SeededActor> actors = [];
        private readonly List<SeededPlayer> players = [];
        private readonly HashSet<Mob> known = new(ReferenceEqualityComparer.Instance);
        private SeededActor lead = null!;

        public Comparison Report { get; } = new();

        private GamePlayer Player => this.players[0].Player;

        public async Task ReplayAsync()
        {
            await this.SpawnAsync();
            var frames = input.GetProperty("observations");
            Assert.Equal(input.GetProperty("ticks").GetInt32(), frames.GetArrayLength());
            for (var tick = 1; tick <= frames.GetArrayLength(); tick++)
            {
                var expected = JsonNode.Parse(frames[tick - 1].GetRawText())!.AsObject();
                DecodeFrameNbt(expected);
                if (this.HuntTrace)
                    ExpandRepeatedSteps(expected);

                this.soundRandom.StepDraws = StepDraws(expected);
                if (this.WeaponTrace == "crossbow")
                    ExpandChargedStackCounts(expected);

                var actual = await this.TickAsync(tick, StepSoundCursors(expected));
                this.ApplyFrameExclusions(tick, expected, actual);
                this.DropUnreadAtRest(expected, actual);
                this.Report.Compare(tick, "frame", expected, actual);
            }

            this.FinishRiders();
        }

        private async Task<JsonObject> TickAsync(int tick, IReadOnlyList<int> soundCursors)
        {
            this.StartTick(tick);
            this.StartWeaponFrame();
            var actual = new JsonObject();
            actual["actionResults"] = await this.ActAsync(tick, actual);
            foreach (var actor in this.order)
                MarkActionSwing(actor.Mob);

            foreach (var random in this.EntityRandoms())
                random.MarkActionEnd();

            var offsets = new JsonArray(this.levelRandom.Draws.Count);
            var steps = new JsonArray(new JsonObject { ["combatMemories"] = this.ObserveCombatMemories() });
            this.AddHuntStep(steps[0]!.AsObject(), first: true);
            if (this.TicksNatively)
            {
                await this.TickNativeEntitiesAsync(offsets, steps, soundCursors);
            }
            else
            {
                foreach (var actor in this.order)
                {
                    if (!actor.Mob.IsRemoved)
                        await actor.Mob.TickAsync();

                    this.soundRandom.TakeStepSounds(soundCursors[steps.Count]);
                    offsets.Add(this.levelRandom.Draws.Count);
                    steps.Add(this.ObserveStep(actor));
                }
            }

            foreach (var (name, value) in ObserveMob(this.lead.Mob, this.Player))
                actual.Add(name, value?.DeepClone());

            actual["tick"] = this.world.LevelData.GameTime - this.start;
            actual["piglin"] = ObserveState(this.lead.Mob);
            actual["brain"] = ObserveBrain(this.lead.Mob);
            actual["actors"] = new JsonArray([.. this.actors.Select(this.ObserveActor)]);
            actual["players"] = new JsonArray([.. this.players.Select(this.ObservePlayer)]);
            actual["playerPosition"] = Vector(this.Player.Position);

            actual["actorSteps"] = steps;
            actual["levelDrawOffsets"] = offsets;
            actual["levelDraws"] = Draws(this.levelRandom);
            actual["nextLevel"] = this.levelRandom.Peek();

            actual["born"] = new JsonArray([.. this.world.SnapshotEntities().OfType<Mob>()
                .Where(this.known.Add)
                .Select(mob => (JsonNode)mob.EntityId)]);

            actual["gates"] = new JsonArray([.. this.lead.OwnGates.Select(ObserveGate)]);
            AddRandom(actual, this.lead.Random);

            this.AddEvents(actual);
            this.ObserveBlocks(actual);
            this.AddWeaponObservations(actual);
            this.AddItemObservations(actual);
            this.AddHuntObservations(actual);

            return actual;
        }

        private void StartTick(int tick)
        {
            this.world.LevelData.GameTime = this.start + tick;
            this.levelRandom.Draws.Clear();
            this.soundRandom.Draws.Clear();
            foreach (var random in this.EntityRandoms())
                random.Draws.Clear();

            foreach (var gate in this.order.SelectMany(actor => actor.Gates))
                gate.Random.Draws.Clear();

            var stepCooldowns = input.TryGetProperty("playerCooldowns", out var cooldown) && cooldown.GetBoolean();
            foreach (var player in this.players)
            {
                Assert.IsType<TestClient>(player.Player.Client).ClearPackets();
                if (stepCooldowns)
                    player.Player.DamageCooldown = Math.Max(0, player.Player.DamageCooldown - 1);
            }

            this.StartEvents();
        }

        private IEnumerable<TickRandom> EntityRandoms() =>
            this.order.Select(actor => actor.Random).Concat(this.players.Select(player => player.Random));

        private JsonObject ObserveStep(SeededActor actor)
        {
            this.ObservePackets();

            var step = new JsonObject
            {
                ["id"] = actor.Mob.EntityId,
                ["combatMemories"] = this.ObserveCombatMemories(),
                ["leadStream"] = ObserveStream(this.lead),
                ["actorStreams"] = new JsonArray([.. this.actors.Select(ObserveStream)]),
                ["playerStreams"] = new JsonArray([.. this.players.Select(player => Cursor(player.Random))]),
                ["levelDrawsEnd"] = this.levelRandom.Draws.Count,
                ["nextLevel"] = this.levelRandom.Peek(),
                ["soundDrawsEnd"] = this.soundRandom.Draws.Count,
                ["nextSound"] = this.soundRandom.Peek(),
                ["broadcastEnd"] = this.broadcasts.Count,
            };

            this.AddHuntStep(step);
            return step;
        }

        private static JsonObject ObserveStream(SeededActor actor)
        {
            var stream = Cursor(actor.Random);
            var gates = new JsonArray();
            foreach (var gate in actor.OwnGates)
            {
                var state = ObserveGate(gate);
                state.Remove("draws");
                state["drawsEnd"] = gate.Random.Draws.Count;
                gates.Add(state);
            }

            stream["gates"] = gates;
            return stream;
        }

        private static JsonObject Cursor(TickRandom random) => new()
        {
            ["drawsEnd"] = random.Draws.Count,
            ["next"] = random.Peek(),
        };
    }
}
