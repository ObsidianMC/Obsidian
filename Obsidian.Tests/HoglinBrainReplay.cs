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
using Obsidian.API.Blocks;
using Obsidian.API.BlockStates.Builders;
using Obsidian.API.ChunkData;
using Obsidian.API.Inventory;
using Obsidian.API.Registries;
using Obsidian.API.Utilities;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.Entities;
using Obsidian.Entities.AI;
using Obsidian.Entities.AI.Brain;
using Obsidian.Entities.Factories;
using Obsidian.Nbt;
using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.Registries;
using Obsidian.Tests.Fakes;
using Obsidian.WorldData;
using Xunit;
using Xunit.Abstractions;

namespace Obsidian.Tests;

/// <summary>
/// Replays the cases of <c>hoglin_ticks.json</c> named in <see cref="Cases"/>: whole vanilla hoglins on a sand floor,
/// run by their brain beside a survival player who stands still (the HoglinCapture class in
/// <c>MobAiTickFixtures.java</c>). The hoglin spawns through the level's spawn path. Each case compares its
/// construction and spawn draws, its state, brain and saved Brain compound at the spawn, and then every tick's whole
/// mob, brain, player, random streams, sounds and entity events. One test runs every case and fails once, naming for
/// each the first tick and field that differ, and whether the scene the replay set up matches the capture's. A recorded
/// field Obsidian has no way to read yet fails its case too, listed with the accessor it needs.
/// </summary>
public sealed partial class HoglinBrainReplay(ITestOutputHelper output)
{
    // The fixture's cases this test replays. The other seven need inputs or actions the replay doesn't set up yet.
    private static readonly string[] Cases =
    [
        "hoglin_spawn_adult",
        "hoglin_spawn_baby",
        "hoglin_repellent_timing_and_walk_away",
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

    // The fields the replay sets up from the case's inputs rather than Obsidian deciding them. SceneCheck is the check
    // of the seeds. The first tick's players come before anything can have acted on them.
    private const string SceneCheck = "scene";
    private static readonly string[] SceneSpawnFields =
    [
        "spawnState.id",
        "spawnState.uuid",
        "spawnState.type",
        "spawnState.position",
        "spawnState.motion",
        "spawnState.persistent",
        "spawnState.noAi",
        "spawnState.immune",
        "spawnState.cannotBeHunted",
    ];

    private static readonly string[] SceneTickFields = ["playerPosition", "repellentSites"];

    private const string GapPage = "docs/known-gaps/hoglins.md";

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

    // Vanilla marks an entity whose velocity a hit or throw changed (syncVelocity) and sends it with the entity's next
    // update. Obsidian sends it at once and keeps no mark, so there's nothing to compare vanilla's false with; a row
    // with true isn't left out.
    private static readonly Exclusion VelocityMark = new("the velocity mark (syncVelocity) while it's false", GapPage);

    // Vanilla plays a mob's voice at the spot the mob is at; Obsidian sends every mob's sounds from the mob, so they
    // follow it. The replay reads such a sound as one at the spot the mob began the tick at, so what stays compared is
    // that it came from where vanilla's did.
    private static readonly Exclusion SoundPackets = new("mob sounds sent from the mob, not its position", GapPage);

    private static readonly Exclusion[] Exclusions =
    [
        StepSounds,
        SoundRange,
        ConstructorDraws,
        PlayerTickCount,
        VelocityMark,
        SoundPackets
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

        await using var context = TestServerFactory.CreateServer($"hoglin-ticks-{Guid.NewGuid():N}");
        var run = new ScenarioRun(context, root, input);
        run.Spawn();
        for (var tick = 1; tick <= ticks; tick++)
        {
            await run.TickAsync(tick);
        }
        return run.Report;
    }

    // Writes a case's result, then every differing field once, at the first tick it differs.
    private void Write(string name, Report report)
    {
        output.WriteLine(report.Matches ? $"MATCH: {name}" : $"DIFF: {name}: {report.Summary}");
        var scene = report.Differences.Where(IsScene).ToArray();
        output.WriteLine(scene.Length == 0
            ? "  Scene set-up: matches"
            : $"  Scene set-up: {scene.Length} differences, first at {scene[0]}");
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

    private static bool IsScene(Difference difference)
    {
        if (difference.When == SceneCheck)
            return true;

        if (difference.When == "spawn")
            return SceneSpawnFields.Any(field => difference.Field.StartsWith(field, StringComparison.Ordinal));

        return SceneTickFields.Any(field => difference.Field.StartsWith(field, StringComparison.Ordinal))
            || difference.When == "tick 1" && difference.Field.StartsWith("players", StringComparison.Ordinal);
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

    /// <summary>One case's level, its hoglin and player, and the random streams the rows compare.</summary>
    private sealed class ScenarioRun(RealServerContext context, JsonElement root, JsonElement input)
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

        // Spawns the hoglin through the level's spawn path, which builds its brain (drawing its sensor delays from the
        // mob's random) and finalizes it from the level's random, and compares what vanilla recorded of the spawn.
        public void Spawn()
        {
            RequireSupportedInputs(input);
            this.CompareSeeds();
            PrepareArena(this.world, input);
            this.world.LevelData.GameTime = this.start;
            this.world.GrowthRandom = this.levelRandom;

            this.hoglin = CreateHoglin(this.world, input, root.GetProperty("entityId").GetInt32(), this.random);
            Assert.True(this.world.TrySpawnEntity(this.hoglin));
            if (input.TryGetProperty("age", out var age))
                this.hoglin.Age = age.GetInt32();
            this.hoglin.IsImmuneToZombification = input.GetProperty("immune").GetBoolean();
            this.gates = SeedGates(this.hoglin, input.GetProperty("gateSeed").GetInt64());
            this.known.Add(this.hoglin);
            this.order.Add(this.hoglin);
            this.CompareSpawn();

            this.player = AddPlayer(context, root, input.GetProperty("playerPosition"));
            this.player.ContactEffectRandom = new MobRandom(this.playerRandom);
            this.world.SoundSeedRandom = this.soundRandom;
        }

        // Checks the case's seeds before anything draws from them: each stream's captured draws are the first ones of a
        // random with its seed.
        private void CompareSeeds()
        {
            var expected = new JsonObject
            {
                ["seed"] = Stream(input.GetProperty("constructionDraws"), input.GetProperty("nextSpawnRandom")),
                ["levelSeed"] = Stream(input.GetProperty("spawnDraws"), input.GetProperty("nextSpawnLevel"))
            };
            var actual = new JsonObject
            {
                ["seed"] = Drawn(input.GetProperty("constructionDraws"), input.GetProperty("seed").GetInt64()),
                ["levelSeed"] = Drawn(input.GetProperty("spawnDraws"), input.GetProperty("levelSeed").GetInt64())
            };

            var gateSeed = input.GetProperty("gateSeed").GetInt64();
            foreach (var gate in input.GetProperty("observations")[0].GetProperty("gates").EnumerateArray())
            {
                var name = gate.GetProperty("activity").GetString()!;
                var draws = gate.GetProperty("draws");
                expected[name] = Stream(draws, gate.GetProperty("next"));
                actual[name] = Drawn(draws, gateSeed + GateOffset(name[..name.IndexOf(':')]));
            }

            this.Report.Compare(SceneCheck, expected, actual, string.Empty);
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

        private void CompareSpawn()
        {
            var saved = Assert.IsType<NbtCompound>(EntityNbt.Save(this.hoglin));
            var savedBrain = saved.HasTag("Brain") ? saved["Brain"] : null;
            var actual = new JsonObject
            {
                ["constructionDraws"] = Draws(this.random),
                ["nextSpawnRandom"] = this.random.Peek(),
                ["spawnDraws"] = Draws(this.levelRandom),
                ["spawnLevelDrawsEnd"] = this.levelRandom.Draws.Count,
                ["nextSpawnLevel"] = this.levelRandom.Peek(),
                ["spawnState"] = ObserveHoglin(this.hoglin),
                ["spawnBrain"] = ObserveBrain(this.hoglin),
                ["savedSpawnBrain"] = PlainNbt(savedBrain),
                ["spawnBrainNbt"] = TypedNbt(savedBrain)
            };

            var expected = new JsonObject();
            foreach (var (field, _) in actual)
            {
                expected[field] = JsonNode.Parse(input.GetProperty(field).GetRawText());
            }
            DropVelocityMark(expected["spawnState"]!);
            expected["spawnBrainNbt"] = TypedNbt(ParseSaved(input.GetProperty("spawnBrainNbt").GetString()!));

            this.Report.Compare("spawn", expected, actual, string.Empty);
        }

        public async Task TickAsync(int tick)
        {
            var expected = JsonNode.Parse(input.GetProperty("observations")[tick - 1].GetRawText())!.AsObject();
            this.StartTick(tick, expected);
            this.Act(tick);

            var actionDraws = this.random.Draws.Count;
            var playerActionDraws = this.playerRandom.Draws.Count;
            var levelOffsets = new JsonArray(this.levelRandom.Draws.Count);

            // Where each mob and the player are as the tick begins, which the sound range exclusion hears from.
            var heardFrom = this.order.ToDictionary(mob => mob.EntityId, mob => mob.Position);
            var listener = this.player.Position;
            foreach (var mob in (List<Mob>)[.. this.order])
            {
                if (!mob.IsRemoved)
                    await mob.TickAsync();

                levelOffsets.Add(this.levelRandom.Draws.Count);
            }

            // A step sound vanilla played after Obsidian's last draw of the tick is skipped now.
            this.soundRandom.FinishTick();

            var actual = ObserveMob(this.hoglin, this.player);
            actual["tick"] = (int)(this.world.LevelData.GameTime - this.start);
            actual["hoglin"] = ObserveHoglin(this.hoglin);
            actual["brain"] = ObserveBrain(this.hoglin);
            actual["actors"] = new JsonArray([.. this.order
                .Where(mob => mob != this.hoglin)
                .Select(mob => (JsonNode)ObserveLiving(mob))]);
            actual["players"] = new JsonArray(this.ObservePlayer(playerActionDraws));
            actual["playerPosition"] = Vector(this.player.Position);
            actual["born"] = this.Born();
            actual["actionResults"] = new JsonArray();
            actual["actionDraws"] = actionDraws;
            actual["levelDrawOffsets"] = levelOffsets;
            if (input.TryGetProperty("repellentSites", out var sites))
                actual["repellentSites"] = this.RepellentSites(sites);
            this.ObserveRandoms(actual);
            this.ObservePackets(actual, heardFrom, listener);

            DropPlayerTickCount(expected);
            DropVelocityMark(expected["hoglin"]!);
            this.Report.Compare($"tick {tick}", expected, actual, string.Empty);
        }

        private void StartTick(int tick, JsonObject expected)
        {
            this.random.Draws.Clear();
            this.levelRandom.Draws.Clear();
            this.playerRandom.Draws.Clear();
            this.soundRandom.StartTick(DropStepSounds(expected));
            foreach (var gate in this.gates)
            {
                gate.Random.Draws.Clear();
            }
            this.Client.ClearPackets();
            this.world.LevelData.GameTime = this.start + tick;
        }

        private void Act(int tick)
        {
            foreach (var action in input.GetProperty("actions").EnumerateArray())
            {
                if (action.GetProperty("tick").GetInt32() != tick)
                    continue;

                var kind = action.GetProperty("kind").GetString();
                switch (kind)
                {
                    case "mob_place":
                        this.hoglin.Position = ReadVector(action.GetProperty("position"));
                        this.hoglin.Motion = VectorD.Zero;
                        this.hoglin.MovementFlags |= MovementFlags.OnGround;
                        break;
                    case "set_block":
                        this.SetBlock(action);
                        break;
                    default:
                        throw new InvalidDataException($"The replay has no action {kind}");
                }
            }
        }

        // The capture sets the block with these flags, so nothing around it reacts, and drops the cell's cached path
        // type. Obsidian caches path types per search only.
        private void SetBlock(JsonElement action)
        {
            const BlockUpdateFlags flags = BlockUpdateFlags.Clients | BlockUpdateFlags.KnownShape
                | BlockUpdateFlags.SuppressDrops | BlockUpdateFlags.SkipBlockEntitySideEffects
                | BlockUpdateFlags.SkipOnPlace;
            var cell = ReadBlock(action.GetProperty("position"));
            var block = BlocksRegistry.Get($"minecraft:{action.GetProperty("block").GetString()}");
            Assert.True(this.world.BlockUpdates.SetBlock(cell, block, flags));
        }

        // The blocks in the level at the cells the case watches.
        private JsonArray RepellentSites(JsonElement sites)
        {
            var row = new JsonArray();
            foreach (var site in sites.EnumerateArray())
            {
                var cell = ReadBlock(site);
                var block = this.world.GetLoadedChunk(cell.X >> 4, cell.Z >> 4)!.GetBlock(cell.X, cell.Y, cell.Z);
                row.Add(new JsonObject
                {
                    ["position"] = Vector((VectorD)cell),
                    ["state"] = BlockStateText(block)
                });
            }
            return row;
        }

        // Any mob that joined the level this tick, by id.
        private JsonArray Born()
        {
            var born = new JsonArray();
            foreach (var mob in this.world.SnapshotEntities().OfType<Mob>())
            {
                if (this.known.Add(mob))
                    born.Add(mob.EntityId);
            }
            return born;
        }

        // The sound packet exclusion: a mob's sound as one at the spot it began the tick at, in the eighths of a block
        // a positioned sound's packet holds. A sound of an entity that isn't in the tick list keeps its ID, which no
        // capture holds.
        private static JsonObject MobSoundOrigin(SoundEntityPacket sound, Dictionary<int, VectorD> heardFrom)
        {
            var row = new JsonObject { ["category"] = sound.Category.ToString().ToLowerInvariant() };
            if (heardFrom.TryGetValue(sound.EntityId, out var from))
            {
                var at = new SoundPosition(from.X, from.Y, from.Z);
                row["position"] = new JsonArray(at.X / 8.0, at.Y / 8.0, at.Z / 8.0);
            }
            else
            {
                row["entity"] = sound.EntityId;
            }

            return row;
        }

        // The velocity mark exclusion: leaves out vanilla's false, and nothing else.
        private static void DropVelocityMark(JsonNode row)
        {
            if (!row["syncVelocity"]!.GetValue<bool>())
                row.AsObject().Remove("syncVelocity");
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

        private JsonObject ObservePlayer(int actionDraws)
        {
            var row = ObserveLiving(this.player);
            row["absorption"] = this.player.Absorption;
            row["maxHealth"] = this.player.MaxHealth;
            row["alive"] = this.player.Alive;
            row["removed"] = !this.world.Players.ContainsKey(this.player.Uuid);
            row["hurtTime"] = (int)this.player.HurtTime;
            row["damageCooldown"] = this.player.DamageCooldown;
            row["mode"] = this.player.GameMode.ToString().ToLowerInvariant();
            row["equipment"] = this.PlayerEquipment();
            row["randomDraws"] = Draws(this.playerRandom);
            row["actionDraws"] = actionDraws;
            row["nextRandom"] = this.playerRandom.Peek();
            return row;
        }

        // The player's occupied slots: the armour slots of the inventory menu (5 to 8, from the head down) and hands.
        private JsonObject PlayerEquipment()
        {
            var slots = new (string Name, ItemStack? Item)[]
            {
                ("mainhand", this.player.GetHeldItem()),
                ("offhand", this.player.GetOffHandItem()),
                ("head", this.player.Inventory.GetItem(5)),
                ("chest", this.player.Inventory.GetItem(6)),
                ("legs", this.player.Inventory.GetItem(7)),
                ("feet", this.player.Inventory.GetItem(8)),
            };

            var equipment = new JsonObject();
            foreach (var (name, item) in slots)
            {
                if (Stack(item) is JsonObject stack)
                    equipment[name] = stack;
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
                .Select(gate => (JsonNode)ObserveGate(this.hoglin.Brain!, gate))]);
        }

        // The sounds and entity events the player received this tick, less the sounds the sound range exclusion names.
        private void ObservePackets(JsonObject row, Dictionary<int, VectorD> heardFrom, VectorD listener)
        {
            var sounds = new JsonArray();
            var origins = new JsonArray();
            var events = new JsonArray();
            var broadcast = new JsonArray();
            foreach (var packet in this.Client.SentPackets)
            {
                switch (packet)
                {
                    case SoundEntityPacket sound when !IsHeard(sound, heardFrom, listener):
                        this.Report.SoundsOutOfRange++;
                        break;
                    case SoundEntityPacket sound:
                        sounds.Add(Sound(sound.SoundLocation, sound.Volume, sound.Pitch, sound.Seed));
                        origins.Add(MobSoundOrigin(sound, heardFrom));
                        broadcast.Add($"sound:{sound.SoundLocation}");
                        break;
                    case SoundPacket sound:
                        var at = sound.SoundPosition;
                        sounds.Add(Sound(sound.SoundLocation, sound.Volume, sound.Pitch, sound.Seed));
                        origins.Add(new JsonObject
                        {
                            // The packet holds eighths of a block.
                            ["position"] = new JsonArray(at.X / 8.0, at.Y / 8.0, at.Z / 8.0),
                            ["category"] = sound.Category.ToString().ToLowerInvariant()
                        });
                        broadcast.Add($"sound:{sound.SoundLocation}");
                        break;
                    case EntityEventPacket sent:
                        events.Add(new JsonArray(sent.EntityId, (int)sent.Event));
                        broadcast.Add($"event:{(int)sent.Event}");
                        break;
                }
            }

            row["sounds"] = sounds;
            row["soundOrigins"] = origins;
            row["events"] = events;
            row["broadcastOrder"] = broadcast;
        }
    }

    // The inputs the captured cases outside Cases use, which the replay doesn't set up yet.
    private static void RequireSupportedInputs(JsonElement input)
    {
        string[] unsupported =
        [
            "fills",
            "actors",
            "persistent",
            "cannotBeHunted",
            "childSeed",
            "childGateSeed",
            "observeHerdSteps",
        ];
        foreach (var name in unsupported)
        {
            if (input.TryGetProperty(name, out _))
                throw new InvalidDataException($"The replay doesn't set up the input {name}");
        }
    }

    // Builds the hoglin as the capture does before it spawns: the seeded random, the constructor's UUID and yaw draws,
    // and the capture's placement.
    private static Hoglin CreateHoglin(World world, JsonElement input, int id, TickRandom random)
    {
        Assert.Equal("hoglin", input.GetProperty("mob").GetString());
        var hoglin = Assert.IsType<Hoglin>(EntitySpawner.CreateMob(world, EntityType.Hoglin));
        hoglin.EntityId = id;
        Assert.IsType<MobRandom>(hoglin.Random).UseSource(random);
        hoglin.Uuid = TakeUuidAndYawDraws(random);
        hoglin.Position = ReadVector(input.GetProperty("position"));
        hoglin.Yaw = 0;
        hoglin.Pitch = 0;
        hoglin.LookControl.SnapHeadYaw(0);
        hoglin.MovementFlags |= MovementFlags.OnGround;
        hoglin.PersistenceRequired = true;
        return hoglin;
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

    // The capture's arena: sandstone below y 60, a sand floor at y 60 and air above, 49 blocks across, at midnight.
    private static void PrepareArena(World world, JsonElement input)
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
                FillColumn(world.GetLoadedChunk(x >> 4, z >> 4)!, x, z);
            }
        }

        world.DayTime = 18000;
        world.LevelData.Difficulty = Enum.Parse<Difficulty>(input.GetProperty("difficulty").GetString()!, true);
    }

    private static void FillColumn(IChunk chunk, int x, int z)
    {
        for (var y = 56; y <= 90; y++)
        {
            var block = BlocksRegistry.Air;
            if (y < 60)
                block = BlocksRegistry.Sandstone;
            else if (y == 60)
                block = BlocksRegistry.Sand;

            chunk.SetBlock(x, y, z, block);
            chunk.SetLightLevel(x, y, z, LightType.Sky, 15);
        }
    }

    private static Obsidian.Entities.Player AddPlayer(RealServerContext context, JsonElement root, JsonElement position)
    {
        var player = TestServerFactory.CreateConnectedPlayer(
            context.Server,
            context.World,
            "tick-player",
            ReadVector(position),
            PlayerUuid);
        player.EntityId = root.GetProperty("playerId").GetInt32();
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
}
