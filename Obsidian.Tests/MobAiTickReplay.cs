#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Obsidian.API;
using Obsidian.API.ChunkData;
using Obsidian.API.Inventory;
using Obsidian.API.Registries;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.Entities;
using Obsidian.Entities.AI;
using Obsidian.Entities.Factories;
using Obsidian.Registries;
using Obsidian.Tests.Fakes;
using Obsidian.WorldData;
using Obsidian.WorldData.Structures;
using Xunit;
using Xunit.Abstractions;

namespace Obsidian.Tests;

/// <summary>
/// Replays every captured vanilla mob tick and compares the whole observed state. One test runs every scenario,
/// collects each differing field and fails once naming them all. The only differences it leaves out are the named
/// <see cref="Exclusions"/>, each pointing at its known-gaps entry.
/// </summary>
public sealed class MobAiTickReplay(ITestOutputHelper output)
{
    /// <summary>A known gap the comparison leaves out, with the entry that describes it.</summary>
    private sealed record Exclusion(string Name, string Gap);

    // Vanilla's Entity.move plays a step sound per block walked (playStepSound and each mob's override), which
    // Obsidian doesn't play. The replay drops those sounds from vanilla's row with the two sound seed draws that make
    // up each one's seed, and skips the same two draws at the same point in Obsidian's sound stream, so the seeds of
    // the sounds around them stay comparable.
    private static readonly Exclusion StepSounds = new("step sounds", "docs/known-gaps/mob-step-sounds.md");

    // Vanilla's server doesn't move a mob a player steers: that player's client does and sends where it went and
    // whether it's on the ground, and LivingEntity.travelRidden zeroes the server's motion. Obsidian moves a steered
    // mob on the server. On the ticks a player steers the mob in vanilla's row, the replay leaves out the mob's
    // position, motion and ground state, then gives Obsidian's mob vanilla's, as the client's vehicle move would, so
    // the ticks after it compare.
    private static readonly Exclusion SteeredMounts =
        new("player-steered mounts", "docs/known-gaps/player-steered-mounts.md");

    private static readonly string[] SteeredFields = ["position", "motion", "onGround"];

    private static readonly Exclusion[] Exclusions = [StepSounds, SteeredMounts];

    [Fact]
    public async Task ReplaysCapturedVanillaTicks()
    {
        using var fixture = ReadFixture();
        var root = fixture.RootElement;
        Assert.Equal("26.3", root.GetProperty("version").GetString());
        Assert.Matches("^[0-9A-Fa-f]{64}$", root.GetProperty("jarSha256").GetString()!);

        var differing = new List<string>();
        foreach (var scenario in root.GetProperty("scenarios").EnumerateArray())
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

        output.WriteLine(
            $"Excluded: {string.Join("; ", Exclusions.Select(exclusion => $"{exclusion.Name} ({exclusion.Gap})"))}");
        Assert.True(differing.Count == 0, $"Scenarios differing from vanilla: {string.Join("; ", differing)}");
    }

    private static async Task<List<string>> ReplayAsync(JsonElement root, JsonElement input)
    {
        var ticks = input.GetProperty("ticks").GetInt32();
        var observations = input.GetProperty("observations");
        Assert.InRange(ticks, 100, 300);
        Assert.Equal(ticks, observations.GetArrayLength());

        await using var context = TestServerFactory.CreateServer($"mob-ai-ticks-{Guid.NewGuid():N}");
        Prepare(context.World);
        var mobName = input.GetProperty("mob").GetString()!;
        var type = Enum.Parse<EntityType>(mobName.Replace("_", ""), true);
        var mob = Assert.IsAssignableFrom<Mob>(EntitySpawner.CreateMob(context.World, type));
        mob.EntityId = root.GetProperty("entityId").GetInt32();
        mob.Position = new VectorD(0.5, mob is HappyGhast ? 70 : 64, 0.5);
        mob.MovementFlags = MovementFlags.OnGround;
        mob.PersistenceRequired = true;
        mob.InitializeAi(false);
        if (mob is AbstractHorse horse)
        {
            horse.HorseMask |= HorseMask.Tamed;
        }

        if (mob is Skeleton)
        {
            mob.SetEquipment(EquipmentSlot.MainHand, ItemsRegistry.GetSingleItem(ItemsRegistry.Bow));
        }

        // Obsidian lands a hit only on a mob among its level's entities. The level itself never ticks it here.
        Assert.True(context.World.TryAddEntity(mob));

        var player = TestServerFactory.CreateConnectedPlayer(
            context.Server, context.World, "tick-player", new VectorD(6.5, 64, 0.5), new Guid(1, 0, 0, new byte[8]));
        player.EntityId = root.GetProperty("playerId").GetInt32();
        player.GameMode = GameMode.Survival;
        player.Health = 20;
        Assert.True(context.Server.AddPlayer(player));
        Assert.True(context.World.TryAddPlayer(player));

        // Replace only the bit source behind the real MobRandom. Its public operations, rejection loops and
        // Gaussian cache remain production code. Recording and peeking consume no additional random values.
        var random = Assert.IsType<MobRandom>(mob.Random);
        var trace = new TickRandom(input.GetProperty("seed").GetInt64());
        Field(typeof(MobRandom), "source").SetValue(random, trace);

        // Vanilla's Level.soundSeedGenerator, which the capture seeds the same way after setup.
        var soundTrace = new TickRandom(root.GetProperty("soundSeed").GetInt64());
        context.World.SoundSeedRandom = soundTrace;

        var differences = new List<string>();
        for (var tick = 1; tick <= ticks; tick++)
        {
            var expected = JsonNode.Parse(observations[tick - 1].GetRawText())!.AsObject();
            Assert.Equal(tick, expected["tick"]!.GetValue<int>());
            trace.StartTick([]);
            soundTrace.StartTick(DropStepSounds(expected, tick));
            Assert.IsType<TestClient>(player.Client).ClearPackets();
            context.World.LevelData.GameTime = root.GetProperty("startGameTime").GetInt64() + tick;

            foreach (var action in input.GetProperty("actions").EnumerateArray())
            {
                if (action.GetProperty("tick").GetInt32() == tick)
                {
                    await Act(mob, player, action.GetProperty("kind").GetString()!);
                }
            }

            await mob.TickAsync();

            // A step sound vanilla played after Obsidian's last draw of the tick is skipped now.
            soundTrace.FinishTick();
            var actual = Observe(mob, player, trace, soundTrace, tick);
            var steered = DropSteeredMovement(expected, actual, player.EntityId);
            Compare(
                JsonSerializer.SerializeToElement(expected),
                JsonSerializer.SerializeToElement(actual),
                $"tick {tick}",
                differences);

            if (steered is SteeredMove move)
            {
                MoveLikeTheClient(mob, move);
            }
        }

        return differences;
    }

    // The step sounds exclusion: removes vanilla's step sounds from the row, each with the two sound seed draws its
    // seed is made of, and returns where those draws began in the tick's sound stream, in order. The capture doesn't
    // say which draws a sound took, but a sound's seed is its two draws (nextLong), so the pair is found by value.
    private static List<int> DropStepSounds(JsonObject expected, int tick)
    {
        var sounds = expected["sounds"]!.AsArray();
        var draws = expected["soundRandomDraws"]!.AsArray();
        var claimed = new List<int>();
        for (var index = sounds.Count - 1; index >= 0; index--)
        {
            var id = sounds[index]!["id"]!.GetValue<string>();
            if (!IsStepSound(id))
                continue;

            var seed = sounds[index]!["seed"]!.GetValue<long>();
            var start = SeedDraws(draws, seed, claimed);
            Assert.True(start >= 0, $"tick {tick}: the seed of step sound {id} is no pair of sound seed draws");
            claimed.Add(start);
            sounds.RemoveAt(index);
        }

        claimed.Sort();
        for (var index = claimed.Count - 1; index >= 0; index--)
        {
            draws.RemoveAt(claimed[index] + 1);
            draws.RemoveAt(claimed[index]);
        }

        return claimed;
    }

    // Where in the tick's sound stream the two 32-bit draws that make up seed, as nextLong combines them, begin: the
    // last such pair not already claimed, or -1 when there is none.
    private static int SeedDraws(JsonArray draws, long seed, List<int> claimed)
    {
        for (var start = draws.Count - 2; start >= 0; start--)
        {
            if (claimed.Any(other => Math.Abs(other - start) < 2))
                continue;

            var high = draws[start]!.AsArray();
            var low = draws[start + 1]!.AsArray();
            if (high[0]!.GetValue<int>() != 32 || low[0]!.GetValue<int>() != 32)
                continue;

            var combined = ((long)high[1]!.GetValue<int>() << 32) + low[1]!.GetValue<int>();
            if (combined == seed)
                return start;
        }

        return -1;
    }

    // Where the client of the player steering the mob left it: vanilla's position, motion and ground state.
    private sealed record SteeredMove(VectorD Position, VectorD Motion, bool OnGround);

    // The player-steered mounts exclusion: on a tick a player steers the mob in vanilla's row, removes the mob's
    // position, motion and ground state from both rows and returns vanilla's.
    private static SteeredMove? DropSteeredMovement(
        JsonObject expected,
        JsonObject actual,
        int playerId)
    {
        if (expected["controller"]?.GetValue<int>() != playerId)
            return null;

        var move = new SteeredMove(
            ReadVector(expected["position"]!),
            ReadVector(expected["motion"]!),
            expected["onGround"]!.GetValue<bool>());
        foreach (var field in SteeredFields)
        {
            expected.Remove(field);
            actual.Remove(field);
        }

        return move;
    }

    private static VectorD ReadVector(JsonNode node)
    {
        var values = node.AsArray();
        return new VectorD(values[0]!.GetValue<double>(), values[1]!.GetValue<double>(), values[2]!.GetValue<double>());
    }

    private static void MoveLikeTheClient(Mob mob, SteeredMove move)
    {
        mob.Position = move.Position;
        mob.Motion = move.Motion;
        mob.MovementFlags = move.OnGround
            ? mob.MovementFlags | MovementFlags.OnGround
            : mob.MovementFlags & ~MovementFlags.OnGround;
        typeof(Entity).GetProperty(nameof(Entity.BoundingBox))!
            .SetValue(mob, mob.Dimension.CreateBBFromPosition(mob.Position));
    }

    private static bool IsStepSound(string id) =>
        id.EndsWith(".step", StringComparison.Ordinal)
        || id.EndsWith(".step_wood", StringComparison.Ordinal)
        || id.EndsWith(".gallop", StringComparison.Ordinal);

    private static void Prepare(World world)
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
                for (var y = 60; y <= 90; y++)
                {
                    chunk.SetBlock(x, y, z, y <= 63 ? BlocksRegistry.GrassBlock : BlocksRegistry.Air);
                    chunk.SetLightLevel(x, y, z, LightType.Sky, 15);
                }
            }
        }

        world.DayTime = 18000;
        world.LevelData.Difficulty = Difficulty.Easy;
    }

    private static async ValueTask Act(Mob mob, Obsidian.Entities.Player player, string kind)
    {
        switch (kind)
        {
            case "wheat":
                player.Inventory.SetItem(player.CurrentHeldItemSlot, ItemsRegistry.GetSingleItem(ItemsRegistry.Wheat));
                break;
            case "empty_hand":
                player.Inventory.SetItem(player.CurrentHeldItemSlot, null);
                break;
            case "carrot_stick":
                player.Inventory.SetItem(player.CurrentHeldItemSlot,
                    ItemsRegistry.GetSingleItem(ItemsRegistry.CarrotOnAStick));
                break;
            case "hit":
                await mob.DamageCombatAsync(player, 1, CombatDamageKind.Melee);
                break;
            case "creative":
                player.GameMode = GameMode.Creative;
                break;
            case "survival":
                player.GameMode = GameMode.Survival;
                break;
            case "player_near":
                mob.Position = new VectorD(mob.Position.X, 64, mob.Position.Z);
                mob.NoGravity = false;
                mob.MovementFlags |= MovementFlags.OnGround;
                player.Position = mob.Position + new VectorD(0.8, 0, 0);
                break;
            case "player_far":
                player.Position = new VectorD(16.5, 64, 0.5);
                break;
            case "player_unreachable":
                player.Position = new VectorD(12.5, 64, 0.5);
                mob.Position = new VectorD(mob.Position.X, 67, mob.Position.Z);
                mob.NoGravity = true;
                mob.MovementFlags &= ~MovementFlags.OnGround;
                break;
            case "mount":
                Assert.True(mob.Mount(player));
                break;
            case "dismount":
                player.LeaveVehicle();
                player.Position = new VectorD(6.5, 64, 0.5);
                break;
            case "saddle":
                mob.SetEquipment(EquipmentSlot.Saddle, ItemsRegistry.GetSingleItem(ItemsRegistry.Saddle));
                break;
            case "unsaddle":
                mob.SetEquipment(EquipmentSlot.Saddle, ItemStack.Air);
                break;
            case "no_ai":
                mob.AiEnabled = false;
                break;
            case "ai":
                mob.AiEnabled = true;
                break;
            case "stand_on_ghast":
                player.Position = mob.Position + new VectorD(0, mob.Dimension.Height, 0);
                break;
            case "leave_ghast":
                player.Position = new VectorD(20.5, 64, 0.5);
                break;
            default:
                throw new InvalidDataException($"Unknown captured tick action {kind}");
        }

        typeof(Entity).GetProperty(nameof(Entity.BoundingBox))!
            .SetValue(mob, mob.Dimension.CreateBBFromPosition(mob.Position));
        typeof(Entity).GetProperty(nameof(Entity.BoundingBox))!
            .SetValue(player, player.Dimension.CreateBBFromPosition(player.Position));
    }

    private static JsonObject Observe(
        Mob mob,
        Obsidian.Entities.Player player,
        TickRandom random,
        TickRandom soundRandom,
        int tick)
    {
        var path = mob.NavigationBackend.CurrentPath;
        var operation = Field(typeof(MoveControl), "operation").GetValue(mob.MoveControl)!.ToString();
        var wantedMove = mob.MoveControl.WantedPosition;
        var wantedLook = mob.LookControl.WantedPosition;
        var melee = mob.ActionGoals.Entries.Select(entry => entry.Goal).OfType<MeleeAttackGoal>().FirstOrDefault();

        return new JsonObject
        {
            ["goals"] = Goals(mob.ActionGoals),
            ["targetGoals"] = Goals(mob.TargetGoals),
            ["target"] = mob.Target?.EntityId,

            ["navigation"] = new JsonObject
            {
                ["nodes"] = path is null ? null : new JsonArray(path.Nodes.Select(node =>
                    (JsonNode)Vector(node.Floor())).ToArray()),
                ["next"] = path is null ? null : mob.NavigationBackend.NextNodeIndex,
                ["reached"] = path?.ReachedTarget,
                ["done"] = !mob.NavigationBackend.IsNavigating,
                // Vanilla's getTargetPos: the cell of the last move it found a path for, kept when a search fails.
                ["target"] = Get<Vector?>(mob.NavigationBackend, "targetCell") is Vector cell
                    ? Vector((VectorD)cell) : null
            },

            ["move"] = new JsonObject
            {
                ["operation"] = OperationName(operation!),
                ["wanted"] = wantedMove is VectorD move ? Vector(move) : null,
                ["speed"] = mob.MoveControl.SpeedModifier
            },

            ["look"] = new JsonObject
            {
                ["wanted"] = wantedLook is VectorD look ? Vector(look) : null,
                ["yawSpeed"] = Get<float>(mob.LookControl, "yawSpeed"),
                ["pitchSpeed"] = Get<float>(mob.LookControl, "pitchSpeed")
            },

            ["jumpRequested"] = Get<bool>(mob.JumpControl, "requested"),
            ["jumping"] = mob.JumpControl.Jumping,
            ["position"] = Vector(mob.Position),
            ["motion"] = Vector(mob.Motion),
            ["rotation"] = new JsonArray((double)(float)mob.Yaw, (double)(float)mob.Pitch,
                (double)mob.LookControl.HeadYaw),
            ["bodyYaw"] = mob.LookControl.BodyYaw,
            ["onGround"] = mob.MovementFlags.HasFlag(MovementFlags.OnGround),
            ["ai"] = mob.AiEnabled,
            ["controller"] = mob.ControllingPassenger?.EntityId,
            ["passengers"] = mob.Passengers.Count,
            ["ambientTime"] = Get<int>(mob, "ambientSoundTime"),

            ["health"] = mob.Health,
            ["playerHealth"] = player.Health,
            ["arrows"] = mob.Level.GetEntitiesInRange(new VectorD(0, 64, 0), 64)
                .Count(entity => entity.Type == EntityType.Arrow),
            ["meleePathDelay"] = melee is null ? null : Math.Max(0, Get<long>(melee, "nextPathTick") - mob.AiTick),
            ["stillTimeout"] = mob is HappyGhast ? Get<int>(mob, "stillTimeout") : null,

            ["tick"] = tick,
            ["randomDraws"] = JsonSerializer.SerializeToNode(random.Draws),
            ["soundRandomDraws"] = JsonSerializer.SerializeToNode(soundRandom.Draws),
            ["sounds"] = Sounds(Assert.IsType<TestClient>(player.Client)),
            ["nextRandom"] = random.Peek()
        };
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

    private static JsonArray Goals(GoalSelector selector) => new(selector.Entries
        .Where(entry => entry.Running)
        .Select(entry => (JsonNode)JsonValue.Create($"{entry.Priority}:{GoalName(entry.Goal.GetType().Name)}")!)
        .ToArray());

    // These names denote the same goal across the two codebases; priorities and all behavior remain compared.
    private static string GoalName(string name) => name == "BowAttackGoal" ? "RangedBowAttackGoal" : name;

    private static JsonArray Sounds(TestClient client)
    {
        var sounds = new JsonArray();
        foreach (var packet in client.SentPackets)
        {
            if (packet is Obsidian.Net.Packets.Play.Clientbound.SoundEntityPacket entity)
            {
                sounds.Add(Sound(entity.SoundLocation, entity.Volume, entity.Pitch, entity.Seed));
            }
            else if (packet is Obsidian.Net.Packets.Play.Clientbound.SoundPacket position)
            {
                sounds.Add(Sound(position.SoundLocation, position.Volume, position.Pitch, position.Seed));
            }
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
                Compare(property.Value, actual.GetProperty(property.Name), $"{field}.{property.Name}", differences);
            }

            Assert.Equal(expected.EnumerateObject().Count(), actual.EnumerateObject().Count());
            return;
        }

        if (expected.ValueKind == JsonValueKind.Array)
        {
            if (expected.GetArrayLength() != actual.GetArrayLength())
            {
                differences.Add(
                    $"{field}.length: vanilla={expected.GetArrayLength()}, Obsidian={actual.GetArrayLength()}");
            }

            var common = Math.Min(expected.GetArrayLength(), actual.GetArrayLength());
            for (var index = 0; index < common; index++)
            {
                Compare(expected[index], actual[index], $"{field}[{index}]", differences);
            }

            // Include complete unequal arrays so missing nodes, goals and random draws are all reviewable.
            if (expected.GetArrayLength() != actual.GetArrayLength())
            {
                differences.Add($"{field}: vanilla={Format(expected)}, Obsidian={Format(actual)}");
            }

            return;
        }

        var equal = expected.ValueKind == JsonValueKind.Number
            ? NumbersEqual(expected, actual)
            : expected.GetRawText() == actual.GetRawText();
        if (!equal)
        {
            differences.Add($"{field}: vanilla={Format(expected)}, Obsidian={Format(actual)}");
        }
    }

    // Integers, such as 64-bit sound seeds, compare exactly as integers; other numbers as doubles, which every
    // float the rows hold converts to exactly.
    private static bool NumbersEqual(JsonElement expected, JsonElement actual)
    {
        if (expected.TryGetInt64(out var expectedInteger) && actual.TryGetInt64(out var actualInteger))
            return expectedInteger == actualInteger;

        return expected.GetDouble() == actual.GetDouble();
    }

    private static string Format(JsonElement value) => JsonSerializer.Serialize(value);

    private sealed class TickRandom(long seed) : LegacyRandomSource(seed)
    {
        // Where in vanilla's draws of the tick the pairs to skip begin, and how many draws this tick has taken,
        // skipped ones included.
        private readonly Queue<int> skips = new();
        private int position;

        public List<int[]> Draws { get; } = [];

        // Starts a tick: clears its draws and sets the pairs of draws to skip, by where they began in vanilla's.
        public void StartTick(IEnumerable<int> skipAt)
        {
            Draws.Clear();
            skips.Clear();
            position = 0;
            foreach (var start in skipAt)
            {
                skips.Enqueue(start);
            }
        }

        // Skips the pairs left at the tick's end, those vanilla drew after Obsidian's last draw.
        public void FinishTick()
        {
            while (skips.Count > 0)
            {
                SkipPair();
            }
        }

        public override int Next(int bits)
        {
            while (skips.Count > 0 && skips.Peek() <= position)
            {
                SkipPair();
            }

            var value = base.Next(bits);
            position++;
            Draws.Add([bits, value]);
            return value;
        }

        // Advances past one skipped seed's two draws without recording them.
        private void SkipPair()
        {
            skips.Dequeue();
            base.Next(32);
            base.Next(32);
            position += 2;
        }

        public int Peek() => new LegacyRandomSource(State ^ 0x5DEECE66DL).NextInt();
    }

    // CallerFilePath makes the fixture discoverable when --artifacts-path is outside the checkout. No existing
    // project file needs modification to copy/embed this new diagnostic fixture.
    private static JsonDocument ReadFixture([CallerFilePath] string source = "") =>
        JsonDocument.Parse(File.ReadAllText(Path.Join(Path.GetDirectoryName(source), "Assets", "mob_ai_ticks.json")));
}
