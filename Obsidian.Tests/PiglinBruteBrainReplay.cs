#nullable enable

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Obsidian.API;
using Obsidian.API.AI;
using Obsidian.API.Inventory;
using Obsidian.API.Utilities;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.Entities;
using Obsidian.Entities.AI;
using Obsidian.Entities.AI.Brain;
using Obsidian.Entities.Factories;
using Obsidian.Nbt;
using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.Tests.Fakes;
using Obsidian.Utilities;
using Obsidian.WorldData;
using Xunit;
using Xunit.Abstractions;
using GamePlayer = Obsidian.Entities.Player;

namespace Obsidian.Tests;

/// <summary>
/// Replays the cases of <c>piglin_brute_ticks.json</c> named in <see cref="Cases"/>: whole vanilla piglin brutes on a
/// sand floor, with the players, actors and actions declared by WorldMobTicks in <c>MobAiTickFixtures.java</c>.
/// Each case compares the construction and spawn draws, mob state, brain and saved Brain compound at spawn,
/// and then every tick's mobs, brains, players, random streams, sounds and events. One test runs every case and
/// fails once, naming each case's first differing tick and field. A recorded field with no accessor fails its
/// case too, listed with the accessor it needs.
/// </summary>
public sealed partial class PiglinBruteBrainReplay(ITestOutputHelper output)
{
    private static readonly string[] Cases =
    [
        "piglin_brute_spawn_and_idle",
        "piglin_brute_stroll_home",
        "piglin_brute_stroll_around_home",
        "piglin_brute_oak_and_copper_doors",
        "piglin_brute_hold_door_for_brute",
        "piglin_brute_target_priority_and_melee",
        "piglin_brute_retaliation_and_nearby_alert",
        "piglin_brute_universal_anger_and_forgiveness",
        "piglin_brute_reload_home_and_expiring_anger",
        "piglin_brute_exposure_reset_and_conversion",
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
        VanillaMemories.NearestVisibleWantedItem,
        VanillaMemories.HurtBy,
        VanillaMemories.HurtByEntity,
        VanillaMemories.NearestVisibleNemesis,
        VanillaMemories.NearbyAdultPiglins,
        VanillaMemories.NearestVisibleAdultPiglins,
        VanillaMemories.AttackTarget,
        VanillaMemories.AttackCoolingDown,
        VanillaMemories.CantReachWalkTargetSince,
        VanillaMemories.InteractionTarget,
        VanillaMemories.AngryAt,
        VanillaMemories.UniversalAnger,
        VanillaMemories.HuntedRecently,
        VanillaMemories.AvoidTarget,
        VanillaMemories.Home,
        VanillaMemories.LookTarget,
        VanillaMemories.WalkTarget,
        VanillaMemories.Path,
        VanillaMemories.DoorsToClose,
    ];

    // The capture's player: new UUID(0, 1).
    private static readonly Guid PlayerUuid = new("00000000-0000-0000-0000-000000000001");

    private const string GapPage = "docs/known-gaps/piglin-brutes.md";
    private const int ArenaChunkRadius = 2;

    // Starts the text that stands in for a recorded field Obsidian has no accessor for.
    private const string UnobservedPrefix = "unobserved, needs ";

    /// <summary>A known gap the comparison leaves out, with the page that describes it.</summary>
    private sealed record Exclusion(string Name, string Gap);

    // Vanilla's Entity.move plays a step sound per block walked, which Obsidian doesn't play. The capture names the
    // sound seed draws made within a step sound, heard or not. The replay drops them from vanilla's row and skips the
    // same draws at the same points in Obsidian's sound stream, so the seeds of the sounds around them still compare.
    private static readonly Exclusion StepSounds = new("step sounds and their seed draws", GapPage);

    // Vanilla sends a mob's sound to players within 16 blocks (more for a louder sound); Obsidian sends it to
    // players in entity broadcast range. The replay counts the sounds vanilla would keep from the player.
    private static readonly Exclusion SoundRange = new("mob sounds beyond vanilla's hearing range", GapPage);

    // Vanilla's Entity constructor draws the UUID and the starting yaw from the mob's random; Obsidian draws neither
    // from it. The replay takes those five draws itself and gives the brute the UUID they make.
    private static readonly Exclusion ConstructorDraws = new("who takes the UUID and yaw draws", GapPage);

    // Obsidian's player has no tick count. The capture never ticks its player, so vanilla's is 0 in every row; a row
    // with another value isn't left out.
    private static readonly Exclusion PlayerTickCount = new("the unticked player's tick count of 0", GapPage);

    // Built when asked for: the class's other files initialize some of these.
    private static Exclusion[] Exclusions =>
    [
        StepSounds,
        SoundRange,
        SoundAddress,
        ConstructorDraws,
        PlayerTickCount,
        CooldownTail,
        PlayerPush,
        UnusedNavigationSpeed,
        EquipmentSaveFormat,
        DiscardedLastMove,
    ];

    [Fact]
    public async Task ReplaysCapturedVanillaPiglinBruteTicks()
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
            this.Write(name, report);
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

        await using var context = TestServerFactory.CreateServer($"piglin-brute-ticks-{Guid.NewGuid():N}");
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
                run.Report.TickError(tick, "replay", error);
            }

            run.Report.LastTick = tick;
        }

        return run.Report;
    }

    // Writes a case's result, then every differing field once, at the first tick it differs.
    private void Write(string name, Report report)
    {
        output.WriteLine(report.Matches ? $"MATCH: {name}" : $"DIFF: {name}: {report.Summary}");
        output.WriteLine($"  Scene: {report.SceneSummary}");
        foreach (var rule in report.GameRules)
        {
            output.WriteLine($"  {rule}");
        }

        output.WriteLine($"  Ran through tick {report.LastTick}");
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

        public int SoundsOutOfRange { get; set; }

        public int LastTick { get; set; }

        public string SceneSummary { get; set; } = "";

        public List<string> GameRules { get; } = [];

        public void TickError(int tick, string field, Exception error) =>
            this.Differences.Add(new Difference($"tick {tick}", field, "completed",
                $"{error.GetType().Name}: {error.Message}"));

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

    /// <summary>One case's level, its mobs and players, and the random streams the rows compare.</summary>
    private sealed partial class ScenarioRun(RealServerContext context, JsonElement root, JsonElement input)
    {
        private readonly World world = context.World;
        private readonly long start = root.GetProperty("startGameTime").GetInt64();
        private readonly TickRandom random = new(input.GetProperty("seed").GetInt64());
        private readonly TickRandom levelRandom = new(input.GetProperty("levelSeed").GetInt64());
        private readonly SoundRandom soundRandom = new(root.GetProperty("soundSeed").GetInt64());
        private readonly HashSet<IEntity> known = new(ReferenceEqualityComparer.Instance);

        // The level's tick list: the order the mobs joined it.
        private readonly List<Mob> order = [];
        private PiglinBrute brute = null!;
        private List<Gate> gates = [];

        public Report Report { get; } = new();

        private GamePlayer Player => this.players[0].Player;

        // Spawns the brute through the level's spawn path, which builds its brain (drawing its sensor delays from the
        // mob's random) and finalizes it from the level's random, and compares what vanilla recorded of the spawn.
        public void Spawn()
        {
            PrepareArena(this.world, input);
            this.SetGameRule(0, "universal_anger", false);
            this.SetGameRule(0, "forgive_dead_players", true);
            this.BuildDoors();
            this.world.LevelData.GameTime = this.start;
            this.world.GrowthRandom = this.levelRandom;

            this.brute = Assert.IsType<PiglinBrute>(
                CreateMob(this.world, input, root.GetProperty("entityId").GetInt32(), this.random));
            Assert.True(this.world.TrySpawnEntity(this.brute));
            this.brute.IsImmuneToZombification = input.GetProperty("immune").GetBoolean();
            this.gates = SeedGates(this.brute, input.GetProperty("gateSeed").GetInt64());
            this.known.Add(this.brute);
            this.order.Add(this.brute);

            this.CompareSpawn(input, this.brute, this.random, string.Empty);
            this.SpawnActors();
            this.Report.Compare("spawn", input.GetProperty("spawnDraws"),
                JsonSerializer.SerializeToElement(Draws(this.levelRandom)), "spawnDraws");

            if (this.doorPositions.Count > 0)
            {
                this.Report.Compare("spawn", JsonNode.Parse(input.GetProperty("spawnDoors").GetRawText()),
                    this.ObserveDoors(), "spawnDoors");
                this.world.GameEventQueued = this.ObserveDoorEvent;
            }

            this.SpawnPlayers();
            if (input.TryGetProperty("childSeed", out _))
            {
                // The synthetic client already has the arena, so it can receive the real spawn packet.
                for (var x = -ArenaChunkRadius; x <= ArenaChunkRadius; x++)
                {
                    for (var z = -ArenaChunkRadius; z <= ArenaChunkRadius; z++)
                    {
                        this.Player.LoadedChunks.Add(NumericsHelper.IntsToLong(x, z));
                    }
                }
            }

            this.CheckScene();
            this.world.SoundSeedRandom = this.soundRandom;
        }

        private void CompareSpawn(JsonElement spec, Mob mob, TickRandom mobRandom, string field)
        {
            var actual = new JsonObject
            {
                ["constructionDraws"] = Draws(mobRandom),
                ["nextSpawnRandom"] = mobRandom.Peek(),
                ["spawnLevelDrawsEnd"] = this.levelRandom.Draws.Count,
                ["nextSpawnLevel"] = this.levelRandom.Peek(),
                ["spawnState"] = mob is PiglinBrute piglin ? ObserveBrute(piglin) : ObserveLiving(mob),
            };

            if (mob is PiglinBrute)
            {
                var saved = Assert.IsType<NbtCompound>(EntityNbt.Save(mob));
                var savedBrain = saved.HasTag("Brain") ? saved["Brain"] : null;
                actual["spawnBrain"] = ObserveBrain(mob);
                actual["savedSpawnBrain"] = PlainNbt(savedBrain);
                actual["spawnBrainNbt"] = TypedNbt(savedBrain);
            }

            var expected = new JsonObject();
            foreach (var property in spec.EnumerateObject())
            {
                var name = property.Name;
                if (IsSceneField(name))
                    continue;

                var value = property.Value;
                expected[name] = name == "spawnBrainNbt"
                    ? TypedNbt(ParseSaved(value.GetString()!))
                    : JsonNode.Parse(value.GetRawText());
            }

            DropUnusedNavigationSpeed(expected["spawnState"]!, actual["spawnState"]!, mob);
            this.Report.Compare("spawn", expected, actual, field);
        }

        // The fixture keeps scene inputs, other observations and spawn observations in the same object.
        private static bool IsSceneField(string name) => name is
            "name" or "difficulty" or "mob" or "id" or "seed" or "levelSeed" or "gateSeed" or "playerSeed" or
            "childSeed" or "childGateSeed" or "immune" or "noAi" or "ticks" or "position" or "playerPosition" or
            "playerCooldowns" or "secondPlayer" or "actions" or "actors" or "doors" or "fills" or "observations" or
            "spawnDraws" or "spawnDoors";

        public async Task TickAsync(int tick)
        {
            var expected = JsonNode.Parse(input.GetProperty("observations")[tick - 1].GetRawText())!.AsObject();
            this.StartTick(tick, expected);
            var reload = new JsonObject();
            var actionResults = await this.ActAsync(tick, expected, reload);

            var actionDraws = this.random.Draws.Count;
            var actorActionDraws = this.actors.Select(actor => actor.Random.Draws.Count).ToList();
            var playerActionDraws = this.players.Select(player => player.Random.Draws.Count).ToArray();
            var levelOffsets = new JsonArray(this.levelRandom.Draws.Count);

            // Where each mob and the player are as the tick begins, which the sound range exclusion hears from.
            this.RecordSoundPositions();
            this.ObservePackets();
            foreach (var mob in (List<Mob>)[.. this.order])
            {
                try
                {
                    if (!mob.IsRemoved)
                        await mob.TickAsync();
                }
                catch (Exception error)
                {
                    this.Report.TickError(tick, $"mob {mob.EntityId}", error);
                }

                levelOffsets.Add(this.levelRandom.Draws.Count);
            }

            // A step sound vanilla played after Obsidian's last draw of the tick is skipped now.
            this.soundRandom.FinishTick();

            var actual = ObserveMob(this.brute, this.Player);
            actual["born"] = this.ObserveBirths(actual, actorActionDraws);
            foreach (var (name, value) in reload)
            {
                actual[name] = value?.DeepClone();
            }

            actual["tick"] = (int)(this.world.LevelData.GameTime - this.start);
            actual["brute"] = ObserveBrute(this.brute);
            actual["brain"] = ObserveBrain(this.brute);
            actual["actors"] = new JsonArray([.. this.actors
                .Select((actor, index) => (JsonNode)ObserveActor(actor, actorActionDraws[index]))]);
            actual["players"] = new JsonArray([.. this.players
                .Select((player, index) => (JsonNode)this.ObservePlayer(player, playerActionDraws[index]))]);
            actual["playerPosition"] = Vector(this.Player.Position);
            actual["actionResults"] = actionResults;
            actual["actionDraws"] = actionDraws;
            actual["levelDrawOffsets"] = levelOffsets;
            this.ObserveRandoms(actual);
            this.AddEvents(actual);

            this.ApplyExclusions(tick, expected, actual);
            this.Report.Compare($"tick {tick}", expected, actual, string.Empty);
        }

        private void StartTick(int tick, JsonObject expected)
        {
            this.random.Draws.Clear();
            this.levelRandom.Draws.Clear();
            this.soundRandom.StartTick(DropStepSounds(expected));
            foreach (var gate in this.gates.Concat(this.actors.SelectMany(actor => actor.Gates)))
                gate.Random.Draws.Clear();

            foreach (var actor in this.actors)
                actor.Random.Draws.Clear();

            foreach (var player in this.players)
            {
                player.Random.Draws.Clear();
                Assert.IsType<TestClient>(player.Player.Client).ClearPackets();

                // The capture advances only the damage cooldown for these otherwise unticked players.
                if (input.TryGetProperty("playerCooldowns", out var cooldowns) && cooldowns.GetBoolean())
                    player.Player.DamageCooldown = Math.Max(0, player.Player.DamageCooldown - 1);
            }

            this.StartEvents();
            this.world.LevelData.GameTime = this.start + tick;
        }

        // The player tick count exclusion: leaves out vanilla's 0, and nothing else.
        private static void DropPlayerTickCount(JsonObject expected)
        {
            foreach (var row in expected["players"]!.AsArray())
            {
                if (row!["tickCount"]!.GetValue<int>() == 0)
                    row.AsObject().Remove("tickCount");
            }
        }

        private JsonObject ObservePlayer(SeededPlayer participant, int actionDraws)
        {
            var player = participant.Player;
            var row = ObserveLiving(player);
            row["absorption"] = player.Absorption;
            row["maxHealth"] = player.MaxHealth;
            row["alive"] = player.Alive;
            row["removed"] = !this.world.Players.ContainsKey(player.Uuid);
            row["hurtTime"] = (int)player.HurtTime;
            row["damageCooldown"] = player.DamageCooldown;

            row["mode"] = player.GameMode.ToString().ToLowerInvariant();
            row["equipment"] = PlayerEquipment(player);
            AddMobRandom(row, participant.Random, actionDraws);

            return row;
        }

        // The player's occupied slots: the armour slots of the inventory menu (5 to 8, from the head down) and hands.
        private static JsonObject PlayerEquipment(GamePlayer player)
        {
            var slots = new (string Name, ItemStack? Item)[]
            {
                ("mainhand", player.GetHeldItem()),
                ("offhand", player.GetOffHandItem()),
                ("head", player.Inventory.GetItem(5)),
                ("chest", player.Inventory.GetItem(6)),
                ("legs", player.Inventory.GetItem(7)),
                ("feet", player.Inventory.GetItem(8)),
            };

            var equipment = new JsonObject();
            foreach (var (name, item) in slots)
            {
                if (Stack(item) is JsonObject stack)
                    equipment[name] = new JsonObject { ["stack"] = stack };
            }

            return equipment;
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
                .Select(gate => (JsonNode)ObserveGate(this.brute.Brain!, gate))]);
        }

    }

    // Builds each mob as the capture does before it spawns: the seeded random, the constructor's UUID and yaw draws,
    // and the capture's placement.
    private static Mob CreateMob(World world, JsonElement input, int id, TickRandom random)
    {
        var type = input.GetProperty("mob").GetString() switch
        {
            "piglin_brute" => EntityType.PiglinBrute,
            "zombie" => EntityType.Zombie,
            "wither_skeleton" => EntityType.WitherSkeleton,
            var unknown => throw new InvalidDataException($"The replay has no mob {unknown}")
        };

        var mob = Assert.IsAssignableFrom<Mob>(EntitySpawner.CreateMob(world, type));
        mob.EntityId = id;
        Assert.IsType<MobRandom>(mob.Random).UseSource(random);
        mob.Uuid = TakeUuidAndYawDraws(random);
        mob.Position = ReadVector(input.GetProperty("position"));
        mob.Yaw = 0;
        mob.Pitch = 0;
        mob.LookControl.SnapHeadYaw(0);
        mob.MovementFlags |= MovementFlags.OnGround;
        mob.PersistenceRequired = true;
        return mob;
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

    // Gives each gate its own random, in the brain's order (priority, activity, insertion), seeded from seed up.
    private static List<Gate> SeedGates(Mob mob, long seed)
    {
        var gates = new List<Gate>();
        foreach (var behavior in mob.Brain?.Behaviors().OfType<GateBehavior>() ?? [])
        {
            var random = new TickRandom(seed + gates.Count);
            behavior.Random = random;
            gates.Add(new Gate(behavior, random, [.. behavior.Children]));
        }

        return gates;
    }

    // The capture's arena: sandstone below y 60, a sand floor at y 60 and air above, 49 blocks across, at midnight.
    private static void PrepareArena(World world, JsonElement input)
    {
        for (var x = -ArenaChunkRadius; x <= ArenaChunkRadius; x++)
        {
            for (var z = -ArenaChunkRadius; z <= ArenaChunkRadius; z++)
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
                FillColumn(world.GetLoadedChunk(x >> 4, z >> 4)!, x, z);
            }
        }

        world.DayTime = 18000;
        world.LevelData.Difficulty = Enum.Parse<Difficulty>(input.GetProperty("difficulty").GetString()!, true);
        if (input.TryGetProperty("fills", out var fills))
        {
            foreach (var fill in fills.EnumerateArray())
                FillBox(world, fill);
        }
    }

    private static GamePlayer AddPlayer(RealServerContext context, int id, Guid uuid, VectorD position, string name)
    {
        var player = TestServerFactory.CreateConnectedPlayer(
            context.Server,
            context.World,
            name,
            position,
            uuid);

        player.EntityId = id;
        player.GameMode = GameMode.Survival;
        player.Health = 20;
        player.Yaw = 0;
        player.Pitch = 0;

        Assert.True(context.Server.AddPlayer(player));
        Assert.True(context.World.TryAddPlayer(player));

        return player;
    }

    // Stands in for a recorded field Obsidian can't be asked for. It fails the case until the accessor exists and the
    // observation reads it.
    private static JsonValue Unobserved(string accessor) => JsonValue.Create(UnobservedPrefix + accessor);

    private static JsonObject ObserveMob(Mob mob, GamePlayer player)
    {
        var navigator = mob.NavigationBackend;
        var path = navigator.CurrentPath;
        return new JsonObject
        {
            ["goals"] = Goals(mob.ActionGoals),
            ["targetGoals"] = Goals(mob.TargetGoals),

            // Vanilla's Mob.getTarget hides a target the mob can't attack, such as one that just died, though the brain
            // keeps it until its next check. The brain's own memory is compared as it is.
            ["target"] = mob.Target is ILiving target && CombatBehaviors.CanAttack(mob, target)
                ? target.EntityId
                : null,
            ["navigation"] = new JsonObject
            {
                ["nodes"] = path is null ? null : Nodes(path),
                ["next"] = path is null ? null : navigator.NextNodeIndex,
                ["reached"] = path?.ReachedTarget,
                ["done"] = !navigator.IsNavigating,
                ["target"] = navigator.TargetCell is Vector cell ? Vector((VectorD)cell) : null
            },
            ["move"] = new JsonObject
            {
                ["operation"] = OperationName(mob.MoveControl.CurrentOperation),
                ["wanted"] = mob.MoveControl.WantedPosition is VectorD move ? Vector(move) : null,
                ["speed"] = mob.MoveControl.SpeedModifier
            },
            ["look"] = new JsonObject
            {
                ["wanted"] = mob.LookControl.WantedPosition is VectorD look ? Vector(look) : null,
                ["yawSpeed"] = mob.LookControl.YawSpeed,
                ["pitchSpeed"] = mob.LookControl.PitchSpeed
            },
            ["jumpRequested"] = mob.JumpControl.Requested,
            ["jumping"] = mob.JumpControl.Jumping,
            ["position"] = Vector(mob.Position),
            ["motion"] = Vector(mob.Motion),
            ["rotation"] = new JsonArray((double)mob.Yaw, (double)mob.Pitch, (double)mob.LookControl.HeadYaw),
            ["bodyYaw"] = mob.LookControl.BodyYaw,
            ["onGround"] = mob.MovementFlags.HasFlag(MovementFlags.OnGround),
            ["ai"] = mob.AiEnabled,
            ["controller"] = mob.ControllingPassenger?.EntityId,
            ["passengers"] = mob.Passengers.Count,
            ["ambientTime"] = mob.AmbientSoundTime,
            ["health"] = mob.Health,
            ["playerHealth"] = player.Health,
            ["arrows"] = CountArrows((AbstractLevel)mob.Level),
            ["meleePathDelay"] = MeleePathDelay(mob),
            ["stillTimeout"] = StillTimeout(mob)
        };
    }

    // Vanilla's arrows of every kind, in the box the capture counts them in.
    private static int CountArrows(AbstractLevel level)
    {
        var area = new BoundingBox(new VectorD(-64, 0, -64), new VectorD(64, 128, 64));
        return level.SnapshotEntities()
            .OfType<Arrow>()
            .Count(arrow => MobTerrain.Overlaps(area, arrow.BoundingBox));
    }

    // The capture writes null for a mob without a melee goal. The goal keeps its delay private here, so a mob that has
    // one gets a text no capture holds.
    private static JsonNode? MeleePathDelay(Mob mob)
    {
        var hasMeleeGoal = mob.ActionGoals.Entries.Any(entry => entry.Goal is MeleeAttackGoal);
        return hasMeleeGoal ? JsonValue.Create("has a melee goal") : null;
    }

    // The capture writes null for every mob but a happy ghast.
    private static int? StillTimeout(Mob mob) => mob is HappyGhast ghast ? ghast.StillTimeout : null;

    // The state the capture records of every living entity. A player's row then replaces what only a mob holds.
    private static JsonObject ObserveLiving(Living entity)
    {
        var (swinging, swingAnimation) = Swing(entity);

        var row = new JsonObject
        {
            ["id"] = entity.EntityId,
            ["uuid"] = entity.Uuid.ToString(),
            ["type"] = $"minecraft:{entity.Type.ToString().ToSnakeCase()}",
            ["health"] = entity.Health,
            ["swinging"] = swinging,
            ["swingAnimation"] = swingAnimation,
            ["pose"] = PoseName(entity.Pose),
            ["name"] = entity.CustomName?.Text,
            ["position"] = Vector(entity.Position),
            ["motion"] = Vector(entity.Motion),
            ["effects"] = Effects(entity)
        };

        if (entity is not Mob mob)
            return row;

        var navigator = mob.NavigationBackend;
        row["tickCount"] = mob.AiTick;
        row["maxHealth"] = mob.GetAttributeValueDouble("minecraft:max_health");
        row["absorption"] = mob.AbsorptionHealth;
        row["alive"] = mob.Alive && !mob.IsRemoved;
        row["removed"] = mob.IsRemoved;
        row["hurtTime"] = mob.HurtTime;
        row["damageCooldown"] = mob.HurtCooldown;
        row["equipment"] = Equipment(mob);
        row["persistent"] = mob.PersistenceRequired;
        row["canPickUpLoot"] = mob.CanPickUpLoot;
        row["followRange"] = mob.GetAttributeValueDouble("minecraft:generic.follow_range");

        // What the mob's hits deal, weapon included, as vanilla's attack damage attribute holds it.
        row["attackDamage"] = mob.AttackDamage;
        row["aggressive"] = mob.IsAggressive;
        row["leftHanded"] = mob.MobBitMask.HasFlag(MobBitmask.LeftHanded);
        row["noAi"] = !mob.AiEnabled;
        row["navigationPath"] = NavigationPath(navigator);
        row["navigationSpeed"] = navigator.Speed;
        return row;
    }

    private static JsonObject ObserveBrute(PiglinBrute brute)
    {
        var row = ObserveLiving(brute);
        row["armPose"] = brute.ArmPose.ToString().ToSnakeCase().ToUpperInvariant();
        row["immune"] = brute.IsImmuneToZombification;
        row["exposure"] = brute.TimeInOverworld;
        return row;
    }

    // Whether a swing is under way at the end of the tick, and how far it is from 0 to 1. The capture's swings show 0
    // in the tick they start and the next, a step of 1/length per tick after that, and 1 for one tick past the end.
    private static (bool Swinging, float Animation) Swing(Living entity)
    {
        if (entity.SwingStart < 0)
            return (false, 0);

        var length = entity.SwingDurationTicks;
        var elapsed = entity.Level.LevelData.GameTime - entity.SwingStart;
        var swinging = elapsed <= length + 1;
        if (elapsed > length + 2)
            return (swinging, 0);

        return (swinging, Math.Clamp((elapsed - 1) / (float)length, 0, 1));
    }

    private static JsonArray Effects(Living entity) => new([.. entity.ActivePotionEffects
        .Select(effect => (
            Id: $"minecraft:{((PotionEffect)(effect.Key + 1)).ToString().ToSnakeCase()}",
            Duration: effect.Value.CurrentDuration,
            effect.Value.EffectData.Amplifier))
        .OrderBy(effect => effect.Id, StringComparer.Ordinal)
        .Select(effect => (JsonNode)new JsonArray(effect.Id, effect.Duration, effect.Amplifier))]);

    private static JsonObject Equipment(Mob mob)
    {
        var equipment = new JsonObject();
        foreach (var slot in Enum.GetValues<EquipmentSlot>())
        {
            if (Stack(mob.GetEquipment(slot)) is not JsonObject stack)
                continue;

            equipment[slot.ToString().ToLowerInvariant()] = new JsonObject
            {
                ["stack"] = stack,
                ["dropChance"] = mob.GetEquipmentDropChance(slot)
            };
        }

        return equipment;
    }

    private static JsonObject? Stack(ItemStack? stack)
    {
        if (stack is null or { IsAir: true } or { Count: <= 0 })
            return null;

        return PlainNbt(stack.ToNbt())!.AsObject();
    }

    private static string PoseName(Pose pose) => pose.ToString().ToSnakeCase().ToUpperInvariant();

    private static JsonArray Nodes(MobPath path) =>
        new([.. path.Nodes.Select(node => (JsonNode)Vector(node.Floor()))]);

    // The path the navigator follows, with vanilla's reading of its cursor: not started before the second node, done
    // past the last.
    private static JsonObject? NavigationPath(Navigator navigator)
    {
        if (navigator.CurrentPath is not MobPath path)
            return null;

        var next = navigator.NextNodeIndex;
        return new JsonObject
        {
            ["nodes"] = Nodes(path),
            ["target"] = navigator.TargetCell is Vector cell ? Vector((VectorD)cell) : null,
            ["canReach"] = path.ReachedTarget,
            ["nextIndex"] = next,
            ["notStarted"] = next <= 0,
            ["done"] = next >= path.Nodes.Count,
            ["previous"] = NodeAt(path, next - 1),
            ["next"] = NodeAt(path, next)
        };
    }

    private static JsonArray? NodeAt(MobPath path, int index) =>
        index >= 0 && index < path.Nodes.Count ? Vector(path.Nodes[index].Floor()) : null;

    // A gate's random and its children, named by their place in the order the brain declared them.
    private static JsonObject ObserveGate(MobBrain brain, Gate gate)
    {
        var order = gate.Behavior.Children.Select(child => Array.IndexOf(gate.Declared, child)).ToArray();
        var running = order.Where(child => gate.Declared[child].IsRunning);
        return new JsonObject
        {
            ["draws"] = Draws(gate.Random),
            ["next"] = gate.Random.Peek(),
            ["activity"] = $"{brain.ActivityOf(gate.Behavior)?.Name}:{gate.Behavior.Name}",
            ["order"] = new JsonArray([.. order.Select(child => (JsonNode)child)]),
            ["running"] = new JsonArray([.. running.Select(child => (JsonNode)child)])
        };
    }

    // Reads the memories from the mob, so a mob without a brain differs in each field rather than as a whole.
    private static JsonObject ObserveBrain(Mob mob)
    {
        var memories = new JsonObject();
        foreach (var key in Observed)
        {
            memories[key.Identifier] = Memory(mob.MemoryStore, key);
        }

        var running = mob.Brain?.RunningSlots().Select(slot => $"{slot.Priority}:{slot.Activity.Name}:{slot.Index}");
        var sensors = new JsonObject();
        foreach (var sensor in mob.Brain?.Sensors ?? [])
        {
            sensors[SensorName(sensor)] = sensor.TicksUntilScan;
        }

        return new JsonObject
        {
            ["activity"] = mob.Brain?.Activity?.Name,
            ["activities"] = Texts(ActiveActivities(mob.Brain)),
            ["running"] = Texts(running ?? []),
            ["memories"] = memories,
            ["sensors"] = sensors
        };
    }

    private static IEnumerable<string> ActiveActivities(MobBrain? brain)
    {
        if (brain is null)
            return [];

        return brain.ActivityOrder()
            .SelectMany(entry => entry.Activities)
            .Distinct()
            .Where(brain.IsActive)
            .Select(activity => activity.Name)
            .Order(StringComparer.Ordinal);
    }

    // A sensor type not named here shows under its C# name, which no capture holds.
    private static string SensorName(BrainSensor sensor) => sensor switch
    {
        NearestLivingEntitiesSensor => "minecraft:nearest_living_entities",
        NearestPlayersSensor => "minecraft:nearest_players",
        NearestWantedItemSensor => "minecraft:nearest_items",
        HurtBySensor => "minecraft:hurt_by",
        PiglinBruteSensor => "minecraft:piglin_brute_specific_sensor",
        _ => sensor.GetType().Name
    };

    // Unregistered is null, registered and empty is "absent", and a value comes with its time to live (null when it
    // never expires).
    private static JsonNode? Memory(MobMemories memories, MemoryKey key)
    {
        if (!memories.IsRegistered(key))
            return null;

        if (memories.Peek(key) is not object value)
            return JsonValue.Create("absent");

        return new JsonObject
        {
            ["value"] = MemoryValue(value),
            ["ttl"] = memories.GetTimeToLive(key)
        };
    }

    // The capture's value forms. A value of another type shows as its C# type, which no capture holds. The visible
    // mobs are read as the raw candidates, which leaves the visibility checks the brain caches unasked.
    private static JsonNode MemoryValue(object value) => value switch
    {
        bool flag => JsonValue.Create(flag),
        int number => JsonValue.Create(number),
        long number => JsonValue.Create(number),
        Guid uuid => JsonValue.Create(uuid.ToString()),
        IEntity entity => JsonValue.Create(entity.EntityId),
        VisibleLivingEntities visible => MemoryValue(visible.Nearby),
        MemoryPath path => PathMemory(path),
        WalkTarget walk => WalkMemory(walk),
        PositionTarget target => Tracker(target),
        GlobalPos position => GlobalPosition(position),
        Obsidian.API.Entities.DamageSource source => JsonValue.Create(source.Type),
        IEnumerable<GlobalPos> positions => new JsonArray([.. positions
            .OrderBy(position => position.Dimension, StringComparer.Ordinal)
            .ThenBy(position => position.Pos.X)
            .ThenBy(position => position.Pos.Y)
            .ThenBy(position => position.Pos.Z)
            .Select(position => (JsonNode)GlobalPosition(position))]),
        IEnumerable values and not string => new JsonArray([.. values.Cast<object>().Select(MemoryValue)]),
        _ => JsonValue.Create(value.GetType().Name)
    };

    // The cursor is read through the memory's own path, which vanilla's memory holds with its cursor.
    private static JsonObject PathMemory(MemoryPath path)
    {
        var next = path.NextNodeIndex;

        return new JsonObject
        {
            ["nodes"] = new JsonArray([.. path.Nodes.Select(node => (JsonNode)Vector((VectorD)node))]),
            ["target"] = Vector((VectorD)path.Target),
            ["canReach"] = path.CanReach,
            ["nextIndex"] = next,
            ["notStarted"] = next <= 0,
            ["done"] = next >= path.Nodes.Count,
            ["previous"] = CellAt(path, next - 1),
            ["next"] = CellAt(path, next)
        };
    }

    private static JsonArray? CellAt(MemoryPath path, int index) =>
        index >= 0 && index < path.Nodes.Count ? Vector((VectorD)path.Nodes[index]) : null;

    private static JsonObject WalkMemory(WalkTarget walk)
    {
        var row = Tracker(walk.Target);
        row["speed"] = walk.Speed;
        row["closeEnough"] = walk.CloseEnoughDistance;
        return row;
    }

    private static JsonObject Tracker(PositionTarget target)
    {
        var position = Vector(AnimalBehaviors.PositionOf(target));

        return target switch
        {
            PositionTarget.Entity entity => new JsonObject
            {
                ["kind"] = "entity",
                ["entity"] = entity.Target.EntityId,
                ["trackEyeHeight"] = entity.TrackEyeHeight,
                ["block"] = Vector(entity.Target.Position.Floor()),
                ["position"] = position
            },
            PositionTarget.Block block => new JsonObject
            {
                ["kind"] = "block",
                ["block"] = Vector((VectorD)block.Position),
                ["position"] = position
            },
            _ => new JsonObject
            {
                ["kind"] = target.GetType().Name,
                ["position"] = position
            }
        };
    }

    private static JsonObject GlobalPosition(GlobalPos position) => new()
    {
        ["dimension"] = position.Dimension,
        ["position"] = Vector((VectorD)position.Pos)
    };

    // Vanilla's MoveControl.Operation names for Obsidian's move control operations.
    private static string OperationName(MoveControl.Operation operation) =>
        operation.ToString().ToSnakeCase().ToUpperInvariant();

    private static JsonArray Goals(GoalSelector selector) => Texts(selector.Entries
        .Where(entry => entry.Running)
        .Select(entry => $"{entry.Priority}:{entry.Goal.GetType().Name}"));

    // SoundEvent.getRange: 16 blocks, or 16 times a volume above 1; a player strictly within it hears the sound.
    private static bool IsHeard(SoundEntityPacket sound, Dictionary<int, VectorD> heardFrom, VectorD listener)
    {
        if (!heardFrom.TryGetValue(sound.EntityId, out var from))
            return true;

        var range = sound.Volume > 1 ? 16.0 * sound.Volume : 16.0;
        return (listener - from).MagnitudeSquared() < range * range;
    }

    private static JsonObject Sound(string id, float volume, float pitch, long seed) => new()
    {
        ["id"] = id,
        ["volume"] = volume,
        ["pitch"] = pitch,
        ["seed"] = seed
    };

    private static JsonArray Texts(IEnumerable<string> texts) =>
        new([.. texts.Select(text => (JsonNode)JsonValue.Create(text))]);

    private static JsonArray Vector(VectorD position) => new(position.X, position.Y, position.Z);

    private static JsonArray Draws(TickRandom random) =>
        new([.. random.Draws.Select(draw => (JsonNode)new JsonArray(draw.Bits, draw.Value))]);

    private static VectorD ReadVector(JsonElement values) =>
        new(values[0].GetDouble(), values[1].GetDouble(), values[2].GetDouble());

    // The step sounds exclusion: removes the step sounds the player heard from vanilla's row, and the sound seed draws
    // the capture names as a step sound's, and returns where those draws were in the tick's sound stream, in order.
    private static List<int> DropStepSounds(JsonObject expected)
    {
        var sounds = expected["sounds"]!.AsArray();
        var origins = expected["soundOrigins"]!.AsArray();
        for (var index = sounds.Count - 1; index >= 0; index--)
        {
            if (!IsStepSound(sounds[index]!["id"]!.GetValue<string>()))
                continue;

            sounds.RemoveAt(index);
            origins.RemoveAt(index);
        }

        var broadcast = expected["broadcastOrder"]!.AsArray();
        for (var index = broadcast.Count - 1; index >= 0; index--)
        {
            if (IsStepSound(broadcast[index]!.GetValue<string>()))
                broadcast.RemoveAt(index);
        }

        var draws = expected["soundRandomDraws"]!.AsArray();
        var steps = expected["soundStepDraws"]!.AsArray().Select(index => index!.GetValue<int>()).Order().ToList();
        expected.Remove("soundStepDraws");
        for (var index = steps.Count - 1; index >= 0; index--)
        {
            draws.RemoveAt(steps[index]);
        }

        return steps;
    }

    private static bool IsStepSound(string id) =>
        id.EndsWith(".step", StringComparison.Ordinal)
        || id.EndsWith(".step_sand", StringComparison.Ordinal);

    // The capture's NBT: base64 of the unnamed root compound in binary form.
    private static NbtCompound ParseSaved(string base64) =>
        Assert.IsType<NbtCompound>(NbtReader.ReadTag(Convert.FromBase64String(base64), true, out _));

    // A tag as JSON with each tag's type, so two compare as NBT: compounds by key in any order, lists in order.
    private static JsonNode? TypedNbt(INbtTag? tag)
    {
        if (tag is null)
            return null;

        return new JsonObject
        {
            ["type"] = tag.Type.ToString(),
            ["value"] = NbtValue(tag, TypedNbt)
        };
    }

    // A tag as plain JSON, as the capture parses a saved Brain.
    private static JsonNode? PlainNbt(INbtTag? tag) => tag is null ? null : NbtValue(tag, PlainNbt);

    private static JsonNode? NbtValue(INbtTag tag, Func<INbtTag, JsonNode?> child)
    {
        if (tag is NbtCompound compound)
        {
            var row = new JsonObject();
            foreach (var (name, value) in compound)
            {
                row[name] = child(value);
            }

            return row;
        }

        return tag switch
        {
            NbtList list => new JsonArray([.. list.Select(child)]),
            NbtArray<byte> array => new JsonArray([.. array.GetArray().Select(value => (JsonNode)value)]),
            NbtArray<int> array => new JsonArray([.. array.GetArray().Select(value => (JsonNode)value)]),
            NbtArray<long> array => new JsonArray([.. array.GetArray().Select(value => (JsonNode)value)]),
            NbtTag<bool> value => JsonValue.Create(value.Value ? 1 : 0),
            NbtTag<byte> value => JsonValue.Create(value.Value),
            NbtTag<int> value => JsonValue.Create(value.Value),
            NbtTag<long> value => JsonValue.Create(value.Value),
            NbtTag<float> value => JsonValue.Create(value.Value),
            NbtTag<string> value => JsonValue.Create(value.Value),
            _ => throw new InvalidDataException($"The replay can't write the tag {tag}")
        };
    }

    private static JsonDocument ReadFixture([CallerFilePath] string source = "")
    {
        var path = Path.Join(Path.GetDirectoryName(source), "Assets", "piglin_brute_ticks.json");
        return JsonDocument.Parse(File.ReadAllText(path));
    }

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

    /// <summary>
    /// The level's sound seed random: records each draw, and skips the draws vanilla's step sounds took, at the points
    /// in the tick's stream where vanilla took them.
    /// </summary>
    private sealed class SoundRandom(long seed) : LegacyRandomSource(seed)
    {
        // Where in vanilla's draws of the tick the draws to skip are, and how many draws this tick has taken, skipped
        // ones included.
        private readonly Queue<int> skips = new();
        private int position;

        public List<(int Bits, int Value)> Draws { get; } = [];

        // Starts a tick: clears its draws and sets the draws to skip, by where they were in vanilla's.
        public void StartTick(IEnumerable<int> skipAt)
        {
            this.Draws.Clear();
            this.skips.Clear();
            this.position = 0;
            foreach (var at in skipAt)
            {
                this.skips.Enqueue(at);
            }
        }

        // Skips the draws left at the tick's end, those vanilla drew after Obsidian's last draw.
        public void FinishTick()
        {
            while (this.skips.Count > 0)
            {
                this.Skip();
            }
        }

        public override int Next(int bits)
        {
            while (this.skips.Count > 0 && this.skips.Peek() <= this.position)
            {
                this.Skip();
            }

            var value = base.Next(bits);
            this.position++;
            this.Draws.Add((bits, value));
            return value;
        }

        private void Skip()
        {
            this.skips.Dequeue();
            base.Next(32);
            this.position++;
        }
    }
}
