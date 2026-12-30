#nullable enable

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Obsidian.API;
using Obsidian.API.AI;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.Entities;
using Obsidian.Entities.AI;
using Obsidian.Entities.AI.Brain;
using Obsidian.Entities.Factories;
using Obsidian.Nbt;
using Obsidian.Tests.Fakes;
using Xunit;
using Xunit.Abstractions;

namespace Obsidian.Tests;

/// <summary>
/// Replays <c>brain_ticks.json</c>: vanilla's brain machinery running a small test brain (the BrainTicks class in
/// <c>MobAiTickFixtures.java</c>), rebuilt here on Obsidian's brain with the same sensors, activities and
/// behaviours. Every tick compares the activity, running behaviours, observed memories with their times to live, and
/// the mob, level and gate random streams; each save compares the <c>Brain</c> compound as parsed NBT. One test runs
/// it all and fails once, naming every differing tick.
/// </summary>
public sealed class BrainTickReplay(ITestOutputHelper output)
{
    private static readonly BrainActivity Panic = new("panic");

    private static readonly BrainActivity Rest = new("rest");

    private static readonly BrainActivity[] ActivityOrder = [Panic, BrainActivity.Idle];

    // The memories each row records, in the capture's order.
    private static readonly MemoryKey[] Observed =
    [
        VanillaMemories.HeardBellTime,
        VanillaMemories.LastSlept,
        VanillaMemories.IsPanicking,
        VanillaMemories.HasHuntingCooldown,
        VanillaMemories.HuntedRecently,
        VanillaMemories.AngryAt,
        VanillaMemories.Home,
        VanillaMemories.NearestPlayers,
        VanillaMemories.GazeCooldownTicks,
        VanillaMemories.TemptationCooldownTicks,
        VanillaMemories.PlayDeadTicks,
        VanillaMemories.AttackCoolingDown,
        VanillaMemories.UniversalAnger,
        VanillaMemories.IsInWater,
        VanillaMemories.BreezeJumpTarget,
        VanillaMemories.IsPregnant,
        VanillaMemories.Dancing,
        VanillaMemories.VisibleAdultPiglinCount,
        VanillaMemories.VisibleAdultHoglinCount,
    ];

    // The capture's player: new UUID(0, 1).
    private static readonly Guid PlayerUuid = new("00000000-0000-0000-0000-000000000001");

    [Fact]
    public async Task ReplaysCapturedVanillaBrainTicks()
    {
        using var fixture = ReadFixture();
        var root = fixture.RootElement;
        Assert.Equal("26.3", root.GetProperty("version").GetString());
        Assert.Matches("^[0-9A-Fa-f]{64}$", root.GetProperty("jarSha256").GetString()!);

        var scenarios = root.GetProperty("brainScenarios");
        Assert.True(scenarios.GetArrayLength() > 0, "The fixture has no brain scenarios");

        var differing = new List<string>();
        foreach (var scenario in scenarios.EnumerateArray())
        {
            var name = scenario.GetProperty("name").GetString()!;
            var differences = await ReplayAsync(root, scenario);
            if (differences.Count == 0)
            {
                output.WriteLine($"MATCH: {name}");
                continue;
            }

            output.WriteLine($"DIFF: {name}; {differences.Count} differences. First: {differences[0]}");
            foreach (var difference in differences)
            {
                output.WriteLine(difference);
            }

            differing.Add($"{name} ({differences.Count}, first {differences[0]})");
        }

        Assert.True(differing.Count == 0, $"Scenarios differing from vanilla: {string.Join("; ", differing)}");
    }

    private static async Task<List<string>> ReplayAsync(JsonElement root, JsonElement input)
    {
        var ticks = input.GetProperty("ticks").GetInt32();
        var observations = input.GetProperty("observations");
        Assert.Equal(ticks, observations.GetArrayLength());

        await using var context = TestServerFactory.CreateServer($"brain-ticks-{Guid.NewGuid():N}");
        var type = Enum.Parse<EntityType>(input.GetProperty("mob").GetString()!.Replace("_", ""), true);
        var mob = Assert.IsAssignableFrom<Mob>(EntitySpawner.CreateMob(context.World, type));
        mob.EntityId = root.GetProperty("entityId").GetInt32();
        mob.Position = new VectorD(0.5, 64, 0.5);
        var player = TestServerFactory.CreateConnectedPlayer(
            context.Server, context.World, "tick-player", new VectorD(6.5, 64, 0.5), PlayerUuid);
        player.EntityId = root.GetProperty("playerId").GetInt32();

        // The three streams, seeded before the brain is built: the mob's (sensor delays and the behaviours' own
        // checks), the level's (run durations) and each shuffled gate's own, which TestBrain seeds.
        var mobRandom = new TickRandom(input.GetProperty("seed").GetInt64());
        Field(typeof(MobRandom), "source").SetValue(Assert.IsType<MobRandom>(mob.Random), mobRandom);
        var levelRandom = new TickRandom(input.GetProperty("levelSeed").GetInt64());
        context.World.GrowthRandom = levelRandom;
        var gateSeed = input.GetProperty("gateSeed").GetInt64();

        var differences = new List<string>();
        var brain = new TestBrain(mob, gateSeed);
        Compare(
            input.GetProperty("buildDraws"),
            JsonSerializer.SerializeToElement(Draws(mobRandom)),
            "build draws",
            differences);

        for (var tick = 1; tick <= ticks; tick++)
        {
            var expected = JsonNode.Parse(observations[tick - 1].GetRawText())!.AsObject();
            Assert.Equal(tick, expected["tick"]!.GetValue<int>());
            mobRandom.Draws.Clear();
            levelRandom.Draws.Clear();
            brain.ClearGateDraws();
            var gameTime = root.GetProperty("startGameTime").GetInt64() + tick;

            NbtCompound? saved = null;
            foreach (var action in Actions(input, tick))
            {
                if (action == "save")
                    saved = mob.MemoryStore.Save();
                else if (action == "reload")
                    brain = Reload(mob, brain, gateSeed);
                else
                    Act(mob, player, action);
            }

            brain.Brain.Tick(gameTime);
            brain.Brain.SetFirstValidActivity(ActivityOrder);

            CompareSaved(expected, saved, $"tick {tick}", differences);
            var actual = Observe(brain, mobRandom, levelRandom, tick);
            Compare(
                JsonSerializer.SerializeToElement(expected),
                JsonSerializer.SerializeToElement(actual),
                $"tick {tick}",
                differences);
        }

        CompareRoundTrips(input, differences);
        return differences;
    }

    private static IEnumerable<string> Actions(JsonElement input, int tick) =>
        input.GetProperty("actions")
            .EnumerateArray()
            .Where(action => action.GetProperty("tick").GetInt32() == tick)
            .Select(action => action.GetProperty("kind").GetString()!);

    // The capture's actions, each a memory write on the brain.
    private static void Act(Mob mob, IPlayer player, string kind)
    {
        var memories = mob.MemoryStore;
        switch (kind)
        {
            case "panic_long":
                memories.Set(VanillaMemories.IsPanicking, true, 10);
                break;
            case "panic_short":
                memories.Set(VanillaMemories.IsPanicking, true, 4);
                break;
            case "ttl0":
                memories.Set(VanillaMemories.HasHuntingCooldown, true, 0);
                break;
            case "ttl1":
                memories.Set(VanillaMemories.HuntedRecently, true, 1);
                break;
            case "permanent":
                memories.Set(VanillaMemories.AngryAt, player.Uuid);
                var home = new GlobalPos { Dimension = "minecraft:overworld", Pos = new Vector(1, 64, 2) };
                memories.Set(VanillaMemories.Home, home);
                memories.Set(VanillaMemories.IsInWater, MemoryFlag.Value);
                memories.Set(VanillaMemories.BreezeJumpTarget, new Vector(3, 64, -4), 100);
                break;
            case "cooldown":
                memories.Set(VanillaMemories.TemptationCooldownTicks, 3);
                break;
            case "players":
                memories.Set(VanillaMemories.NearestPlayers, [player]);
                break;
            case "players_empty":
                memories.Set(VanillaMemories.NearestPlayers, []);
                break;
            case "unregistered":
                memories.Set(VanillaMemories.UniversalAnger, true);
                break;
            case "cooling":
                memories.Set(VanillaMemories.AttackCoolingDown, true);
                break;
            case "switch":
                memories.Set(VanillaMemories.Dancing, true, 1);
                break;
            default:
                throw new InvalidDataException($"Unknown brain action {kind}");
        }
    }

    // A reload as the capture makes one: the brain's memories are saved, a new brain is built on a new store,
    // drawing its sensor delays again and seeding new gates, and the saved memories load into it. A tick's gate
    // draws so far carry over, as the capture's do.
    private static TestBrain Reload(Mob mob, TestBrain previous, long gateSeed)
    {
        var saved = mob.MemoryStore.Save();
        mob.MemoryStore = new MobMemories(mob);
        var rebuilt = new TestBrain(mob, gateSeed);
        mob.MemoryStore.Load(saved);
        rebuilt.TakeGateDraws(previous);
        return rebuilt;
    }

    private static JsonObject Observe(TestBrain brain, TickRandom mobRandom, TickRandom levelRandom, int tick)
    {
        var running = new JsonArray();
        foreach (var behavior in brain.Brain.Running)
        {
            running.Add(behavior.Name);
        }

        var memories = new JsonObject();
        foreach (var key in Observed)
        {
            memories[key.Identifier] = Memory(brain.Brain.Mob.MemoryStore, key);
        }

        var gates = new JsonObject();
        foreach (var (name, random) in brain.GateRandoms)
        {
            gates[name] = new JsonObject
            {
                ["draws"] = Draws(random),
                ["next"] = random.Peek()
            };
        }

        return new JsonObject
        {
            ["activity"] = brain.Brain.Activity?.Name,
            ["running"] = running,
            ["memories"] = memories,
            ["tick"] = tick,
            ["mobDraws"] = Draws(mobRandom),
            ["nextMob"] = mobRandom.Peek(),
            ["levelDraws"] = Draws(levelRandom),
            ["nextLevel"] = levelRandom.Peek(),
            ["gates"] = gates
        };
    }

    // Unregistered is null, registered and empty is "absent", and a value comes with its time to live (null when
    // it never expires).
    private static JsonNode? Memory(MobMemories memories, MemoryKey key)
    {
        if (!memories.IsRegistered(key))
            return null;

        var value = memories.Peek(key);
        if (value is null)
            return JsonValue.Create("absent");

        return new JsonObject
        {
            ["value"] = MemoryValue(value),
            ["ttl"] = memories.GetTimeToLive(key)
        };
    }

    private static JsonNode MemoryValue(object value) => value switch
    {
        bool flag => JsonValue.Create(flag),
        int number => JsonValue.Create(number),
        long number => JsonValue.Create(number),
        Guid uuid => JsonValue.Create(uuid.ToString()),
        MemoryFlag => JsonValue.Create("unit"),
        ICollection collection => JsonValue.Create(collection.Count),
        Vector position => new JsonArray(position.X, position.Y, position.Z),
        GlobalPos global => new JsonArray(global.Pos.X, global.Pos.Y, global.Pos.Z, global.Dimension),
        _ => throw new InvalidDataException($"Unobserved memory value {value}")
    };

    private static JsonArray Draws(TickRandom random) =>
        new([.. random.Draws.Select(draw => (JsonNode)new JsonArray(draw.Bits, draw.Value))]);

    // A row saved before its tick holds vanilla's Brain compound, compared as parsed NBT; the row's other fields
    // compare as JSON.
    private static void CompareSaved(JsonObject expected, NbtCompound? saved, string field, List<string> differences)
    {
        var vanilla = expected["saved"]?.GetValue<string>();
        expected.Remove("saved");
        if (vanilla is null && saved is null)
            return;

        if (vanilla is null || saved is null)
        {
            differences.Add($"{field}.saved: vanilla saved={vanilla is not null}, Obsidian saved={saved is not null}");
            return;
        }

        CompareNbt(ParseSaved(vanilla), saved, $"{field}.saved", differences);
    }

    // Loads each of vanilla's saved compounds into a store that registers every key in it but one, saves it, and
    // checks it comes back equal: registered keys through their codecs, the other kept as it was loaded.
    private static void CompareRoundTrips(JsonElement input, List<string> differences)
    {
        var observations = input.GetProperty("observations");
        foreach (var row in observations.EnumerateArray())
        {
            if (!row.TryGetProperty("saved", out var saved))
                continue;

            var tick = row.GetProperty("tick").GetInt32();
            var field = $"round trip at tick {tick}";
            var vanilla = ParseSaved(saved.GetString()!);
            var entries = (NbtCompound)vanilla["memories"];
            Assert.True(
                entries.HasTag(VanillaMemories.Home.Identifier),
                "The round trip's unregistered key isn't saved");

            var store = new MobMemories();
            foreach (var (identifier, _) in entries)
            {
                Assert.True(MemoryKey.TryGet(identifier, out var key));
                if (key != VanillaMemories.Home)
                    store.Register(key);
            }

            store.Load(vanilla);
            CompareNbt(vanilla, store.Save(), field, differences);

            // A value whose decoding failed would still save back as kept NBT, so each loaded key's value and time
            // to live are checked too. The save is its tick's first action, so they're the previous row's memories.
            Assert.Equal("save", Actions(input, tick).First());
            var before = observations[tick - 2].GetProperty("memories");
            foreach (var key in store.Keys)
            {
                Assert.True(before.TryGetProperty(key.Identifier, out var expected), $"{key} isn't observed");
                var actual = JsonSerializer.SerializeToElement(Memory(store, key));
                Compare(expected, actual, $"{field}.{key.Identifier}", differences);
            }
        }
    }

    // The capture's NBT: base64 of the unnamed root compound in binary form.
    private static NbtCompound ParseSaved(string base64) =>
        Assert.IsType<NbtCompound>(NbtReader.ReadTag(Convert.FromBase64String(base64), true, out _));

    // Parsed NBT equality: tag types and values, compounds by key in any order, lists and arrays in order.
    private static void CompareNbt(INbtTag expected, INbtTag actual, string field, List<string> differences)
    {
        if (expected.Type != actual.Type)
        {
            differences.Add($"{field}: vanilla tag {expected.Type}, Obsidian tag {actual.Type}");
            return;
        }

        if (expected is NbtCompound expectedCompound)
        {
            CompareCompounds(expectedCompound, (NbtCompound)actual, field, differences);
            return;
        }

        if (expected is NbtList expectedList)
        {
            CompareLists(expectedList, (NbtList)actual, field, differences);
            return;
        }

        var expectedValue = NbtValue(expected);
        var actualValue = NbtValue(actual);
        if (expectedValue != actualValue)
            differences.Add($"{field}: vanilla={expectedValue}, Obsidian={actualValue}");
    }

    private static void CompareCompounds(
        NbtCompound expected,
        NbtCompound actual,
        string field,
        List<string> differences)
    {
        var expectedKeys = expected.Select(entry => entry.Key).ToHashSet();
        var actualKeys = actual.Select(entry => entry.Key).ToHashSet();
        foreach (var key in expectedKeys.Except(actualKeys))
        {
            differences.Add($"{field}.{key}: only vanilla has it");
        }

        foreach (var key in actualKeys.Except(expectedKeys))
        {
            differences.Add($"{field}.{key}: only Obsidian has it");
        }

        foreach (var key in expectedKeys.Intersect(actualKeys))
        {
            CompareNbt(expected[key], actual[key], $"{field}.{key}", differences);
        }
    }

    private static void CompareLists(NbtList expected, NbtList actual, string field, List<string> differences)
    {
        if (expected.Count != actual.Count)
        {
            differences.Add($"{field}.length: vanilla={expected.Count}, Obsidian={actual.Count}");
            return;
        }

        for (var index = 0; index < expected.Count; index++)
        {
            CompareNbt(expected[index], actual[index], $"{field}[{index}]", differences);
        }
    }

    // A leaf tag's value as text; an array's values in order.
    private static string NbtValue(INbtTag tag) => tag switch
    {
        NbtTag<bool> flag => flag.Value ? "1" : "0",
        NbtTag<byte> value => value.Value.ToString(),
        NbtTag<short> value => value.Value.ToString(),
        NbtTag<int> value => value.Value.ToString(),
        NbtTag<long> value => value.Value.ToString(),
        NbtTag<float> value => value.Value.ToString("R"),
        NbtTag<double> value => value.Value.ToString("R"),
        NbtTag<string> value => value.Value ?? string.Empty,
        IEnumerable array => string.Join(",", array.Cast<object>()),
        _ => throw new InvalidDataException($"Unexpected tag {tag}")
    };

    private static void Compare(JsonElement expected, JsonElement actual, string field, List<string> differences)
    {
        if (expected.ValueKind != actual.ValueKind)
        {
            differences.Add($"{field}: vanilla={Format(expected)}, Obsidian={Format(actual)}");
            return;
        }

        if (expected.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in expected.EnumerateObject())
            {
                if (actual.TryGetProperty(property.Name, out var value))
                    Compare(property.Value, value, $"{field}.{property.Name}", differences);
                else
                    differences.Add($"{field}.{property.Name}: Obsidian has no such field");
            }

            foreach (var property in actual.EnumerateObject())
            {
                if (!expected.TryGetProperty(property.Name, out _))
                    differences.Add($"{field}.{property.Name}: only Obsidian has it");
            }

            return;
        }

        if (expected.ValueKind == JsonValueKind.Array)
        {
            // Unequal arrays are reported whole, so missing draws and behaviours are all reviewable.
            if (expected.GetArrayLength() != actual.GetArrayLength())
            {
                differences.Add($"{field}: vanilla={Format(expected)}, Obsidian={Format(actual)}");
                return;
            }

            for (var index = 0; index < expected.GetArrayLength(); index++)
            {
                Compare(expected[index], actual[index], $"{field}[{index}]", differences);
            }

            return;
        }

        var equal = expected.ValueKind == JsonValueKind.Number
            ? NumbersEqual(expected, actual)
            : expected.GetRawText() == actual.GetRawText();
        if (!equal)
            differences.Add($"{field}: vanilla={Format(expected)}, Obsidian={Format(actual)}");
    }

    // Integers, such as game times, compare exactly; other numbers as doubles, so 1 and 1.0 are equal.
    private static bool NumbersEqual(JsonElement expected, JsonElement actual)
    {
        if (expected.TryGetInt64(out var expectedInteger) && actual.TryGetInt64(out var actualInteger))
            return expectedInteger == actualInteger;

        return expected.GetDouble() == actual.GetDouble();
    }

    private static string Format(JsonElement value) => JsonSerializer.Serialize(value);

    private static FieldInfo Field(Type type, string name) =>
        type.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new MissingFieldException(type.FullName, name);

    // CallerFilePath finds the fixture when --artifacts-path is outside the checkout.
    private static JsonDocument ReadFixture([CallerFilePath] string source = "") =>
        JsonDocument.Parse(File.ReadAllText(Path.Join(Path.GetDirectoryName(source), "Assets", "brain_ticks.json")));

    /// <summary>
    /// The capture's test brain (BrainTicks.build): three sensors, a core activity with a one-shot, timed
    /// behaviours and three gates, an idle activity with a behaviour that switches to rest as it starts, a rest
    /// activity, and a panic activity entered while the mob panics.
    /// </summary>
    private sealed class TestBrain
    {
        private readonly List<(string Name, GateBehavior Gate)> gates = [];

        public TestBrain(Mob mob, long gateSeed)
        {
            BrainSensor[] sensors =
            [
                new TestSensor(
                    20,
                    [
                        VanillaMemories.HeardBellTime,
                        VanillaMemories.NearestPlayers,
                        VanillaMemories.HasHuntingCooldown,
                        VanillaMemories.HuntedRecently,
                        VanillaMemories.AngryAt,
                        VanillaMemories.BreezeJumpTarget,
                    ],
                    VanillaMemories.HeardBellTime),
                new TestSensor(40, [VanillaMemories.LastSlept], VanillaMemories.LastSlept),
                new TestSensor(7, [VanillaMemories.IsPanicking, VanillaMemories.Home], null),
            ];

            var failing = this.Gate("failing_gate", new GateBehavior(
                "failing_gate",
                [],
                [VanillaMemories.AttackCoolingDown],
                shuffled: true,
                runOne: true,
                [(Pregnant(1), 1), (Pregnant(2), 2), (Pregnant(3), 3)]), gateSeed);

            var ordered = this.Gate("ordered_gate", new GateBehavior(
                "ordered_gate",
                [(VanillaMemories.Home, MemoryState.Present)],
                [],
                shuffled: false,
                runOne: false,
                [
                    (new TestTimed("ordered_long", [], 2, 4) { KeepsRunning = true }, 1),
                    (new TestTimed("ordered_short", [], 1, 1), 1),
                ]),
                gateSeed + 1);

            // Every child can start, so the weighted shuffle alone picks the one that does.
            var weighted = this.Gate("weighted_gate", new GateBehavior(
                "weighted_gate",
                [],
                [],
                shuffled: true,
                runOne: true,
                [(Counted(1), 1), (Counted(2), 2), (Counted(3), 3)]), gateSeed + 2);

            ActivityGraph[] activities =
            [
                new(BrainActivity.Core,
                    [
                        (0, CountDown()),
                        (1, GazeCounter()),
                        (1, BellHold()),
                        (2, new TestTimed("picky", [], 3, 3) { Check = context => context.Mob.Random.Next(4) == 0 }),
                        (3, failing),
                        (4, ordered),
                        (5, weighted),
                    ],
                    [],
                    []),
                new(BrainActivity.Idle,
                    [
                        (1, new TestTimed("idle_wait", [], 10, 30) { KeepsRunning = true }),
                        (2, Switcher()),
                        (2, AfterSwitch()),
                    ],
                    [],
                    []),
                new(Rest,
                    [(3, new TestTimed("rest_wait", [], 2, 2) { KeepsRunning = true })],
                    [],
                    []),
                new(Panic,
                    [(0, PanicStart()), (1, PanicHold())],
                    [(VanillaMemories.IsPanicking, MemoryState.Present)],
                    [VanillaMemories.IsPanicking, VanillaMemories.PlayDeadTicks]),
            ];

            this.Brain = new MobBrain(mob, sensors, activities);
            mob.Brain = this.Brain;
        }

        public MobBrain Brain { get; }

        public IEnumerable<(string Name, TickRandom Random)> GateRandoms =>
            this.gates.Select(entry => (entry.Name, (TickRandom)entry.Gate.Random));

        public void ClearGateDraws()
        {
            foreach (var (_, random) in this.GateRandoms)
            {
                random.Draws.Clear();
            }
        }

        public void TakeGateDraws(TestBrain previous)
        {
            var draws = previous.GateRandoms.ToDictionary(entry => entry.Name, entry => entry.Random.Draws);
            foreach (var (name, random) in this.GateRandoms)
            {
                random.Draws.AddRange(draws[name]);
            }
        }

        private GateBehavior Gate(string name, GateBehavior gate, long seed)
        {
            gate.Random = new TickRandom(seed);
            this.gates.Add((name, gate));
            return gate;
        }

        // count_down: present temptation_cooldown_ticks, absent attack_cooling_down, registered is_in_water; counts
        // the cooldown down and erases it after zero.
        private static OneShotBehavior CountDown() => new(
            "count_down",
            [
                (VanillaMemories.TemptationCooldownTicks, MemoryState.Present),
                (VanillaMemories.AttackCoolingDown, MemoryState.Absent),
                (VanillaMemories.IsInWater, MemoryState.Registered),
            ],
            context =>
            {
                var memories = context.Memories;
                Assert.True(memories.TryGet(VanillaMemories.TemptationCooldownTicks, out var left));
                if (left <= 0)
                    memories.Erase(VanillaMemories.TemptationCooldownTicks);
                else
                    memories.Set(VanillaMemories.TemptationCooldownTicks, left - 1);

                return true;
            });

        // timed_a: counts gaze_cooldown_ticks up every tick it runs.
        private static TestTimed GazeCounter() => new(
            "timed_a",
            [
                (VanillaMemories.LastSlept, MemoryState.Present),
                (VanillaMemories.GazeCooldownTicks, MemoryState.Registered),
            ],
            5,
            10)
        {
            KeepsRunning = true,
            OnTick = context =>
            {
                var memories = context.Memories;
                var ticks = memories.TryGet(VanillaMemories.GazeCooldownTicks, out var value) ? value : 0;
                memories.Set(VanillaMemories.GazeCooldownTicks, ticks + 1);
            }
        };

        // timed_b: runs its whole 20 ticks once the bell time is heard.
        private static TestTimed BellHold() => new(
            "timed_b",
            [(VanillaMemories.HeardBellTime, MemoryState.Present)],
            20,
            20)
        {
            KeepsRunning = true
        };

        // panic_start: sets play_dead_ticks, which isn't registered, and runs while the mob panics.
        private static TestTimed PanicStart() => new(
            "panic_start",
            [(VanillaMemories.IsPanicking, MemoryState.Present)],
            4,
            8)
        {
            OnStart = context => context.Memories.Set(VanillaMemories.PlayDeadTicks, 7),
            Continues = context => context.Memories.Has(VanillaMemories.IsPanicking)
        };

        // panic_hold: registers play_dead_ticks, so leaving panic erases a present exit memory.
        private static TestTimed PanicHold() => new(
            "panic_hold",
            [(VanillaMemories.PlayDeadTicks, MemoryState.Registered)],
            3,
            3)
        {
            KeepsRunning = true
        };

        // switcher: switches to rest as it starts, while the brain is still starting idle's behaviours.
        private static TestTimed Switcher() => new(
            "switcher",
            [(VanillaMemories.Dancing, MemoryState.Present)],
            1,
            1)
        {
            OnStart = context => context.Mob.Brain!.SetActivityIfPossible(Rest)
        };

        // after_switch: starts after switcher in the same pass and writes whether rest was already active then.
        private static TestTimed AfterSwitch() => new(
            "after_switch",
            [
                (VanillaMemories.Dancing, MemoryState.Present),
                (VanillaMemories.VisibleAdultHoglinCount, MemoryState.Registered),
            ],
            1,
            1)
        {
            OnStart = context =>
            {
                var restActive = context.Mob.Brain!.IsActive(Rest) ? 1 : 0;
                context.Memories.Set(VanillaMemories.VisibleAdultHoglinCount, restActive);
            }
        };

        // A weighted gate's child: writes its index when it starts.
        private static TestTimed Counted(int index) => new(
            $"counted_{index}",
            [(VanillaMemories.VisibleAdultPiglinCount, MemoryState.Registered)],
            1,
            1)
        {
            OnStart = context => context.Memories.Set(VanillaMemories.VisibleAdultPiglinCount, index)
        };

        private static TestTimed Pregnant(int index) =>
            new($"pregnant_{index}", [(VanillaMemories.IsPregnant, MemoryState.Present)], 1, 1);
    }

    /// <summary>
    /// The capture's TestSensor: registers its memories and writes the game time to its clock memory on each scan.
    /// </summary>
    private sealed class TestSensor(int interval, MemoryKey[] memories, MemoryKey<long>? clock) : BrainSensor(interval)
    {
        public override IEnumerable<MemoryKey> Memories => memories;

        protected override void Scan(in BrainContext context)
        {
            if (clock is not null)
                context.Memories.Set(clock, context.GameTime);
        }
    }

    /// <summary>
    /// The capture's TestTimed: an optional extra start check, start and tick actions, and whether it keeps running.
    /// </summary>
    private sealed class TestTimed(
        string name,
        IReadOnlyList<(MemoryKey Key, MemoryState State)> conditions,
        int minDuration,
        int maxDuration) : TimedBehavior(name, conditions, minDuration, maxDuration)
    {
        public bool KeepsRunning { get; init; }

        public Func<BrainContext, bool>? Check { get; init; }

        public Func<BrainContext, bool>? Continues { get; init; }

        public Action<BrainContext>? OnStart { get; init; }

        public Action<BrainContext>? OnTick { get; init; }

        protected override bool CanStart(in BrainContext context) => this.Check is null || this.Check(context);

        protected override void Start(in BrainContext context) => this.OnStart?.Invoke(context);

        protected override bool CanContinue(in BrainContext context) =>
            this.Continues is null ? this.KeepsRunning : this.Continues(context);

        protected override void Tick(in BrainContext context) => this.OnTick?.Invoke(context);
    }

    /// <summary>
    /// A Java LCG that records each draw as [bits, value] and peeks at the next signed int without taking it.
    /// </summary>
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
