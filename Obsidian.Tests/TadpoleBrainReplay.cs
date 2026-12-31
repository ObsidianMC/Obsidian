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
using Obsidian.API.ChunkData;
using Obsidian.API.Registries;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.Commands;
using Obsidian.Entities;
using Obsidian.Entities.AI;
using Obsidian.Entities.AI.Brain;
using Obsidian.Entities.Factories;
using Obsidian.Nbt;
using Obsidian.Registries;
using Obsidian.Tests.Fakes;
using Obsidian.WorldData;
using Xunit;
using Xunit.Abstractions;

namespace Obsidian.Tests;

/// <summary>
/// Replays <c>tadpole_ticks.json</c>: whole vanilla tadpoles in a pool, ticked with their fish goals and their brain
/// (the BrainMobTicks class in <c>MobAiTickFixtures.java</c>). Each scenario checks the brain's construction draws
/// and the spawn draws, then compares every tick's whole mob, its activity, running behaviours and observed memories,
/// and the mob, level and sound random streams. Reload rows save the brain, build it again from the save and go on;
/// each save compares as parsed NBT, and loads and saves back equal. One test runs it all and fails once, naming
/// every differing case, tick and field.
/// </summary>
public sealed class TadpoleBrainReplay(ITestOutputHelper output)
{
    // The memories each row records, in the capture's order.
    private static readonly MemoryKey[] Observed =
    [
        VanillaMemories.WalkTarget,
        VanillaMemories.LookTarget,
        VanillaMemories.Path,
        VanillaMemories.CantReachWalkTargetSince,
        VanillaMemories.IsPanicking,
        VanillaMemories.HurtBy,
        VanillaMemories.HurtByEntity,
        VanillaMemories.TemptingPlayer,
        VanillaMemories.TemptationCooldownTicks,
        VanillaMemories.NearestPlayers,
        VanillaMemories.NearestVisiblePlayer,
        VanillaMemories.Mobs,
    ];

    private static readonly MemoryKey[] PlayerSensorObserved =
    [
        .. Observed,
        VanillaMemories.NearestVisibleTargetablePlayer,
        VanillaMemories.NearestVisibleTargetablePlayers,
    ];

    // The capture's player: new UUID(0, 1).
    private static readonly Guid PlayerUuid = new("00000000-0000-0000-0000-000000000001");

    [Fact]
    public async Task ReplaysCapturedVanillaTadpoleTicks()
    {
        using var fixture = ReadFixture();
        var root = fixture.RootElement;
        Assert.Equal("26.3", root.GetProperty("version").GetString());
        Assert.Matches("^[0-9A-Fa-f]{64}$", root.GetProperty("jarSha256").GetString()!);

        var scenarios = root.GetProperty("brainMobScenarios");
        Assert.True(scenarios.GetArrayLength() > 0, "The fixture has no brain mob scenarios");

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
            foreach (var difference in differences.Take(200))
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
        var observed = input.TryGetProperty("observeAttackablePlayers", out var attackable) && attackable.GetBoolean()
            ? PlayerSensorObserved
            : Observed;

        await using var context = TestServerFactory.CreateServer($"tadpole-ticks-{Guid.NewGuid():N}");
        PreparePool(context.World);
        if (input.TryGetProperty("difficulty", out var difficulty))
        {
            context.World.LevelData.Difficulty = Enum.Parse<Difficulty>(difficulty.GetString()!, ignoreCase: true);
        }

        var differences = new List<string>();

        // Construction: vanilla's constructor draws the UUID and the starting yaw from the mob's random, then builds
        // the brain, whose sensors draw their first delays. Obsidian draws neither of the first two from the mob's
        // random (docs/known-gaps/mob-brains.md), so the replay takes those five draws itself.
        var tadpole = Assert.IsType<Tadpole>(EntitySpawner.CreateMob(context.World, EntityType.Tadpole));
        tadpole.EntityId = root.GetProperty("entityId").GetInt32();
        var random = new TickRandom(input.GetProperty("seed").GetInt64());
        Field(typeof(MobRandom), "source").SetValue(Assert.IsType<MobRandom>(tadpole.Random), random);
        TakeUuidAndYawDraws(random);
        tadpole.Position = new VectorD(0.5, 61, 0.5);
        tadpole.PersistenceRequired = true;
        tadpole.InitializeAi(false);
        Compare(input.GetProperty("constructionDraws"), Draws(random), "construction draws", differences);

        // Spawn finalization, from the level's random.
        var levelRandom = new TickRandom(input.GetProperty("levelSeed").GetInt64());
        context.World.GrowthRandom = levelRandom;
        tadpole.FinalizeMobSpawnFromLevel(levelRandom);
        Compare(input.GetProperty("spawnDraws"), Draws(levelRandom), "spawn draws", differences);

        Assert.True(context.World.TryAddEntity(tadpole));
        var player = AddPlayer(context, root);
        if (input.TryGetProperty("team", out var team))
        {
            JoinTeam(context, tadpole, player, team);
        }

        var soundRandom = new TickRandom(root.GetProperty("soundSeed").GetInt64());
        context.World.SoundSeedRandom = soundRandom;

        for (var tick = 1; tick <= ticks; tick++)
        {
            var expected = JsonNode.Parse(observations[tick - 1].GetRawText())!.AsObject();
            Assert.Equal(tick, expected["tick"]!.GetValue<int>());
            random.Draws.Clear();
            levelRandom.Draws.Clear();
            soundRandom.Draws.Clear();
            Assert.IsType<TestClient>(player.Client).ClearPackets();
            context.World.LevelData.GameTime = root.GetProperty("startGameTime").GetInt64() + tick;

            NbtCompound? saved = null;

            foreach (var action in Actions(input, tick))
            {
                var kind = action.GetProperty("kind").GetString()!;
                if (kind == "reload")
                {
                    saved = Reload(tadpole);
                }
                else if (kind == "game_mode")
                {
                    var mode = action.GetProperty("mode").GetString()!;
                    player.GameMode = Enum.Parse<GameMode>(mode, ignoreCase: true);
                }
                else
                {
                    await Act(tadpole, player, kind);
                }
            }

            await tadpole.TickAsync();

            CompareSaved(expected, saved, $"tick {tick}", differences);
            var actual = Observe(tadpole, player, random, levelRandom, soundRandom, tick, observed);
            Compare(
                JsonSerializer.SerializeToElement(expected),
                JsonSerializer.SerializeToElement(actual),
                $"tick {tick}",
                differences);
        }

        CompareRoundTrips(input, differences);
        return differences;
    }

    // Entity's UUID (Mth.createInsecureUUID: two longs of two 32-bit draws each), then LivingEntity's starting yaw
    // (one float, 24 bits).
    private static void TakeUuidAndYawDraws(TickRandom random)
    {
        for (var draw = 0; draw < 4; draw++)
        {
            random.Next(32);
        }

        random.Next(24);
    }

    // The capture's pool: grass to y 59, water to y 65 within 12 blocks of the centre and grass around it, air above.
    private static void PreparePool(World world)
    {
        for (var x = -2; x <= 2; x++)
        {
            for (var z = -2; z <= 2; z++)
            {
                var chunk = new Chunk(x, z);
                chunk.SetChunkStatus(ChunkGenStage.full);
                world.LoadRegionByChunk(x, z).SetChunk(chunk);
            }
        }

        for (var x = -24; x <= 24; x++)
        {
            for (var z = -24; z <= 24; z++)
            {
                var chunk = world.GetLoadedChunk(x >> 4, z >> 4)!;
                for (var y = 56; y <= 90; y++)
                {
                    chunk.SetBlock(x, y, z, PoolBlock(x, y, z));
                    chunk.SetLightLevel(x, y, z, LightType.Sky, 15);
                }
            }
        }

        world.DayTime = 18000;
        world.LevelData.Difficulty = Difficulty.Easy;
    }

    // The pool's block at a position: grass below y 60, water to y 65 within 12 blocks of the centre and grass
    // around it, air above.
    private static IBlock PoolBlock(int x, int y, int z)
    {
        if (y <= 59)
            return BlocksRegistry.GrassBlock;

        if (y > 65)
            return BlocksRegistry.Air;

        var inside = Math.Abs(x) <= 12 && Math.Abs(z) <= 12;
        return inside ? BlocksRegistry.Water : BlocksRegistry.GrassBlock;
    }

    private static Obsidian.Entities.Player AddPlayer(RealServerContext context, JsonElement root)
    {
        var player = TestServerFactory.CreateConnectedPlayer(
            context.Server, context.World, "tick-player", new VectorD(9.5, 62, 0.5), PlayerUuid);
        player.EntityId = root.GetProperty("playerId").GetInt32();
        player.GameMode = GameMode.Survival;
        player.Health = 20;
        Assert.True(context.Server.AddPlayer(player));
        Assert.True(context.World.TryAddPlayer(player));
        return player;
    }

    private static void JoinTeam(
        RealServerContext context,
        Tadpole mob,
        Obsidian.Entities.Player player,
        JsonElement spec)
    {
        var players = new[] { player };
        var members = spec.GetProperty("players").EnumerateArray()
            .Select(index => ScoreHolderArgument.NameOf(players[index.GetInt32()]))
            .ToList();
        if (spec.GetProperty("mob").GetBoolean())
        {
            members.Add(ScoreHolderArgument.NameOf(mob));
        }

        context.Server.ScoreboardManager.DefaultScoreboard.CreateTeam(
            "herd", ChatMessage.Simple("herd"), NameTagVisibility.Always, CollisionRule.Always, TeamColor.White,
            [.. members]);
    }

    private static IEnumerable<JsonElement> Actions(JsonElement input, int tick) =>
        input.GetProperty("actions").EnumerateArray().Where(action => action.GetProperty("tick").GetInt32() == tick);

    private static async ValueTask Act(Tadpole tadpole, Obsidian.Entities.Player player, string kind)
    {
        switch (kind)
        {
            case "slime_ball":
                player.Inventory.SetItem(
                    player.CurrentHeldItemSlot,
                    ItemsRegistry.GetSingleItem(ItemsRegistry.SlimeBall));
                break;
            case "empty_hand":
                player.Inventory.SetItem(player.CurrentHeldItemSlot, null);
                break;

            case "hit":
                await tadpole.DamageCombatAsync(player, 1, CombatDamageKind.Melee);
                break;
            default:
                throw new InvalidDataException($"Unknown captured tick action {kind}");
        }
    }

    // A reload as the capture makes one: the brain's memories are saved, and a new brain is built on a new store,
    // drawing its sensor delays again, before the save loads into it. Returns the save.
    private static NbtCompound Reload(Tadpole tadpole)
    {
        var saved = tadpole.MemoryStore.Save();
        tadpole.MemoryStore = new MobMemories(tadpole);
        tadpole.Brain = TadpoleAi.CreateBrain(tadpole);
        tadpole.MemoryStore.Load(saved);
        return saved;
    }

    private static JsonObject Observe(
        Tadpole tadpole,
        Obsidian.Entities.Player player,
        TickRandom random,
        TickRandom levelRandom,
        TickRandom soundRandom,
        int tick,
        MemoryKey[] observed)
    {
        var path = tadpole.NavigationBackend.CurrentPath;
        var operation = Field(typeof(MoveControl), "operation").GetValue(tadpole.MoveControl)!.ToString()!;
        var wantedMove = tadpole.MoveControl.WantedPosition;
        var wantedLook = tadpole.LookControl.WantedPosition;
        var targetCell = tadpole.NavigationBackend.TargetCell;

        return new JsonObject
        {
            ["goals"] = Goals(tadpole.ActionGoals),
            ["targetGoals"] = Goals(tadpole.TargetGoals),
            ["target"] = tadpole.Target?.EntityId,
            ["navigation"] = new JsonObject
            {
                ["nodes"] = path is null
                    ? null
                    : new JsonArray([.. path.Nodes.Select(node => (JsonNode)Vector(node.Floor()))]),
                ["next"] = path is null ? null : tadpole.NavigationBackend.NextNodeIndex,
                ["reached"] = path?.ReachedTarget,
                ["done"] = !tadpole.NavigationBackend.IsNavigating,
                ["target"] = targetCell is Vector cell ? Vector((VectorD)cell) : null
            },
            ["move"] = new JsonObject
            {
                ["operation"] = OperationName(operation),
                ["wanted"] = wantedMove is VectorD move ? Vector(move) : null,
                ["speed"] = tadpole.MoveControl.SpeedModifier
            },
            ["look"] = new JsonObject
            {
                ["wanted"] = wantedLook is VectorD look ? Vector(look) : null,
                ["yawSpeed"] = Get<float>(tadpole.LookControl, "yawSpeed"),
                ["pitchSpeed"] = Get<float>(tadpole.LookControl, "pitchSpeed")
            },
            ["jumpRequested"] = Get<bool>(tadpole.JumpControl, "requested"),
            ["jumping"] = tadpole.JumpControl.Jumping,
            ["position"] = Vector(tadpole.Position),
            ["motion"] = Vector(tadpole.Motion),
            ["rotation"] = new JsonArray(
                (double)tadpole.Yaw,
                (double)tadpole.Pitch,
                (double)tadpole.LookControl.HeadYaw),
            ["bodyYaw"] = tadpole.LookControl.BodyYaw,
            ["onGround"] = tadpole.MovementFlags.HasFlag(MovementFlags.OnGround),
            ["ai"] = tadpole.AiEnabled,
            ["controller"] = tadpole.ControllingPassenger?.EntityId,
            ["passengers"] = tadpole.Passengers.Count,
            ["ambientTime"] = Get<int>(tadpole, "ambientSoundTime"),
            ["health"] = tadpole.Health,
            ["playerHealth"] = player.Health,
            ["arrows"] = 0,
            ["meleePathDelay"] = null,
            ["stillTimeout"] = null,
            ["brain"] = ObserveBrain(tadpole.Brain!, observed),
            ["tick"] = tick,
            ["randomDraws"] = Draws(random),
            ["nextRandom"] = random.Peek(),
            ["levelDraws"] = Draws(levelRandom),
            ["nextLevel"] = levelRandom.Peek(),
            ["soundRandomDraws"] = Draws(soundRandom),
            ["sounds"] = Sounds(Assert.IsType<TestClient>(player.Client))
        };
    }

    private static JsonObject ObserveBrain(MobBrain brain, MemoryKey[] observed)
    {
        var running = new JsonArray();
        foreach (var (priority, activity, index) in brain.RunningSlots())
        {
            running.Add($"{priority}:{activity.Name}:{index}");
        }

        var memories = new JsonObject();
        foreach (var key in observed)
        {
            memories[key.Identifier] = Memory(brain.Mob.MemoryStore, key);
        }

        return new JsonObject
        {
            ["activity"] = brain.Activity?.Name,
            ["running"] = running,
            ["memories"] = memories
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

    // The capture's value forms: entities by id, collections as their elements' forms in order, paths as their
    // nodes' blocks, damage by type, positions as coordinates, and a walk target's with its speed and close-enough
    // distance.
    private static JsonNode MemoryValue(object value) => value switch
    {
        bool flag => JsonValue.Create(flag),
        int number => JsonValue.Create(number),
        long number => JsonValue.Create(number),
        IEntity entity => JsonValue.Create(entity.EntityId),
        MemoryPath path => new JsonArray([.. path.Nodes.Select(node => (JsonNode)Vector((VectorD)node))]),
        ICollection collection => new JsonArray([.. collection.Cast<object>().Select(MemoryValue)]),
        Obsidian.API.Entities.DamageSource source => JsonValue.Create(source.Type),
        WalkTarget walk => WalkTargetValue(walk),
        PositionTarget target => Vector(AnimalBehaviors.PositionOf(target)),
        _ => throw new InvalidDataException($"Unobserved memory value {value}")
    };

    private static JsonArray WalkTargetValue(WalkTarget walk)
    {
        var position = AnimalBehaviors.PositionOf(walk.Target);
        return new JsonArray(position.X, position.Y, position.Z, (double)walk.Speed, walk.CloseEnoughDistance);
    }

    // Vanilla's MoveControl.Operation names for Obsidian's move control operations.
    private static string OperationName(string operation) => operation switch
    {
        "Wait" => "WAIT",
        "MoveTo" => "MOVE_TO",
        "Strafe" => "STRAFE",
        "Jumping" => "JUMPING",
        _ => throw new InvalidDataException($"Unknown move control operation {operation}")
    };

    private static JsonArray Goals(GoalSelector selector) => new([.. selector.Entries
        .Where(entry => entry.Running)
        .Select(entry => (JsonNode)JsonValue.Create($"{entry.Priority}:{entry.Goal.GetType().Name}")!)]);

    private static JsonArray Sounds(TestClient client)
    {
        var sounds = new JsonArray();
        foreach (var packet in client.SentPackets)
        {
            if (packet is Obsidian.Net.Packets.Play.Clientbound.SoundEntityPacket entity)
                sounds.Add(Sound(entity.SoundLocation, entity.Volume, entity.Pitch, entity.Seed));
            else if (packet is Obsidian.Net.Packets.Play.Clientbound.SoundPacket position)
                sounds.Add(Sound(position.SoundLocation, position.Volume, position.Pitch, position.Seed));
        }

        return sounds;
    }

    private static JsonObject Sound(string id, float volume, float pitch, long seed) => new()
    {
        ["id"] = id,
        ["volume"] = volume,
        ["pitch"] = pitch,
        ["seed"] = seed
    };

    private static JsonArray Vector(VectorD position) => new(position.X, position.Y, position.Z);

    private static JsonArray Draws(TickRandom random) =>
        new([.. random.Draws.Select(draw => (JsonNode)new JsonArray(draw.Bits, draw.Value))]);

    private static void Compare(JsonElement expected, JsonArray actual, string field, List<string> differences) =>
        Compare(expected, JsonSerializer.SerializeToElement(actual), field, differences);

    // A reload row holds vanilla's Brain compound as it was saved before the tick, compared as parsed NBT.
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

    // Loads each of vanilla's saved compounds into a store with its keys registered and checks it saves back equal.
    private static void CompareRoundTrips(JsonElement input, List<string> differences)
    {
        foreach (var row in input.GetProperty("observations").EnumerateArray())
        {
            if (!row.TryGetProperty("saved", out var saved))
                continue;

            var vanilla = ParseSaved(saved.GetString()!);
            var store = new MobMemories();
            foreach (var (identifier, _) in (NbtCompound)vanilla["memories"])
            {
                Assert.True(MemoryKey.TryGet(identifier, out var key));
                store.Register(key);
            }

            store.Load(vanilla);
            CompareNbt(vanilla, store.Save(), $"round trip at tick {row.GetProperty("tick").GetInt32()}", differences);
        }
    }

    // The capture's NBT: base64 of the unnamed root compound in binary form.
    private static NbtCompound ParseSaved(string base64) =>
        Assert.IsType<NbtCompound>(NbtReader.ReadTag(Convert.FromBase64String(base64), true, out _));

    // Parsed NBT equality: tag types and values, compounds by key in any order, lists in order.
    private static void CompareNbt(INbtTag expected, INbtTag actual, string field, List<string> differences)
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
                    differences.Add(
                        $"{field}.{key}: only {(expectedKeys.Contains(key) ? "vanilla" : "Obsidian")} has it");
                    continue;
                }

                CompareNbt(expectedCompound[key], actualCompound[key], $"{field}.{key}", differences);
            }

            return;
        }

        var expectedValue = NbtValue(expected);
        var actualValue = NbtValue(actual);
        if (expectedValue != actualValue)
            differences.Add($"{field}: vanilla={expectedValue}, Obsidian={actualValue}");
    }

    private static string NbtValue(INbtTag tag) => tag switch
    {
        NbtTag<bool> flag => flag.Value ? "1" : "0",
        NbtTag<byte> value => value.Value.ToString(),
        NbtTag<int> value => value.Value.ToString(),
        NbtTag<long> value => value.Value.ToString(),
        NbtTag<string> value => value.Value ?? string.Empty,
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
                if (!actual.TryGetProperty(property.Name, out var value))
                {
                    differences.Add($"{field}.{property.Name}: Obsidian doesn't observe it");
                    continue;
                }

                Compare(property.Value, value, $"{field}.{property.Name}", differences);
            }

            return;
        }

        if (expected.ValueKind == JsonValueKind.Array)
        {
            var common = Math.Min(expected.GetArrayLength(), actual.GetArrayLength());
            for (var index = 0; index < common; index++)
            {
                Compare(expected[index], actual[index], $"{field}[{index}]", differences);
            }

            // Whole unequal arrays, so missing draws, nodes and behaviours are all reviewable.
            if (expected.GetArrayLength() != actual.GetArrayLength())
                differences.Add($"{field}: vanilla={Format(expected)}, Obsidian={Format(actual)}");
            return;
        }

        var equal = expected.ValueKind == JsonValueKind.Number
            ? NumbersEqual(expected, actual)
            : expected.GetRawText() == actual.GetRawText();
        if (!equal)
            differences.Add($"{field}: vanilla={Format(expected)}, Obsidian={Format(actual)}");
    }

    // Integers compare exactly; other numbers as doubles, which every float the rows hold converts to exactly.
    private static bool NumbersEqual(JsonElement expected, JsonElement actual)
    {
        if (expected.TryGetInt64(out var expectedInteger) && actual.TryGetInt64(out var actualInteger))
            return expectedInteger == actualInteger;

        return expected.GetDouble() == actual.GetDouble();
    }

    private static string Format(JsonElement value) => JsonSerializer.Serialize(value);

    private static T Get<T>(object target, string name) => (T)Field(target.GetType(), name).GetValue(target)!;

    private static FieldInfo Field(Type type, string name)
    {
        for (Type? current = type; current is not null; current = current.BaseType)
        {
            var field = current.GetField(
                name,
                BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
            if (field is not null)
                return field;
        }

        throw new MissingFieldException(type.FullName, name);
    }

    private static JsonDocument ReadFixture([CallerFilePath] string source = "") =>
        JsonDocument.Parse(File.ReadAllText(Path.Join(Path.GetDirectoryName(source), "Assets", "tadpole_ticks.json")));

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
