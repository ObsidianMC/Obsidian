#nullable enable

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Obsidian.API;
using Obsidian.API.AI;
using Obsidian.API.BlockStates.Builders;
using Obsidian.API.ChunkData;
using Obsidian.API.Inventory;
using Obsidian.API.Registries;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.Commands;
using Obsidian.Entities;
using Obsidian.Entities.AI;
using Obsidian.Entities.AI.Brain;
using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.Registries;
using Obsidian.Tests.Fakes;
using Obsidian.WorldData;
using Xunit;
using Xunit.Abstractions;

namespace Obsidian.Tests;

/// <summary>
/// Replays <c>creaking_ticks.json</c>: whole vanilla creakings on a sand floor, run by their brain beside one or two
/// players who look at them, look away, come near, leave, turn creative or hit them, with glass, stone or water between
/// them; some wear a carved pumpkin or are on the creaking's team (the WorldMobTicks class in
/// <c>MobAiTickFixtures.java</c>). The creaking spawns through the level's spawn path, which finalizes it from the
/// level's random. Each scenario checks its construction and spawn draws, then compares every tick's whole mob:
/// whether it can move and is active, its activity, running behaviours and observed memories, its swing, death, air and
/// absorption, each player's health and motion, the order of the sounds and entity events the first player was sent,
/// and the mob, level, gate and sound random streams. One test runs it all and fails once, naming every differing case,
/// tick and field.
/// </summary>
public sealed class CreakingBrainReplay(ITestOutputHelper output)
{
    // The memories each row records, in the capture's order: the zoglin capture's, then the four player memories.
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
        VanillaMemories.GazeCooldownTicks,
        VanillaMemories.BreedTarget,
        VanillaMemories.NearestVisibleAdult,
        VanillaMemories.Mobs,
        VanillaMemories.AttackTarget,
        VanillaMemories.AttackCoolingDown,
        VanillaMemories.NearestPlayers,
        VanillaMemories.NearestVisiblePlayer,
        VanillaMemories.NearestVisibleTargetablePlayer,
        VanillaMemories.NearestVisibleTargetablePlayers,
    ];

    // The fields every row records besides its memories, by where they are in it.
    private static readonly string[] RowFields =
    [
        "actionDraws",
        "actors",
        "ai",
        "ambientTime",
        "arrows",
        "bodyYaw",
        "born",
        "brain.activity",
        "brain.memories",
        "brain.running",
        "controller",
        "creaking.absorption",
        "creaking.active",
        "creaking.aggressive",
        "creaking.air",
        "creaking.attackAnimationTicks",
        "creaking.broadcastOrder",
        "creaking.canMove",
        "creaking.deathTime",
        "creaking.inWater",
        "creaking.players",
        "creaking.removed",
        "creaking.swingTicks",
        "creaking.tearingDown",
        "events",
        "gates",
        "goals",
        "health",
        "jumpRequested",
        "jumping",
        "levelDraws",
        "look.pitchSpeed",
        "look.wanted",
        "look.yawSpeed",
        "meleePathDelay",
        "motion",
        "move.operation",
        "move.speed",
        "move.wanted",
        "navigation.done",
        "navigation.next",
        "navigation.nodes",
        "navigation.reached",
        "navigation.target",
        "nextLevel",
        "nextRandom",
        "onGround",
        "passengers",
        "playerHealth",
        "playerPosition",
        "position",
        "randomDraws",
        "rotation",
        "soundRandomDraws",
        "soundStepDraws",
        "sounds",
        "stillTimeout",
        "target",
        "targetGoals",
        "tick",
    ];

    private static readonly string[] PlayerFields =
        ["id", "position", "yaw", "pitch", "gameMode", "health", "motion"];

    private static readonly string[] SoundFields = ["id", "volume", "pitch", "seed"];

    // How long clients play the attack's arm swing after its event, vanilla's Creaking.ATTACK_ANIMATION_DURATION.
    private const int AttackAnimationTicks = 15;

    // The capture's players: new UUID(0, 1) and new UUID(0, 2).
    private static readonly Guid PlayerUuid = new("00000000-0000-0000-0000-000000000001");
    private static readonly Guid SecondPlayerUuid = new("00000000-0000-0000-0000-000000000002");

    /// <summary>A known gap the comparison leaves out, with the entry that describes it.</summary>
    private sealed record Exclusion(string Name, string Gap);

    // Vanilla's Entity.move plays a step sound per block walked, which Obsidian doesn't play. The capture names the
    // sound seed draws made within a step sound, heard or not; the replay drops them and the step sounds the player
    // heard from vanilla's row, and skips the same draws at the same points in Obsidian's sound stream, so the seeds of
    // the sounds around them stay comparable.
    private static readonly Exclusion StepSounds = new("step sounds", "docs/known-gaps/mob-step-sounds.md");

    // Vanilla sends a mob's sound to the players within 16 blocks (more for a louder sound); Obsidian sends it to
    // every player in entity broadcast range. The replay keeps only the sounds of Obsidian's creaking that vanilla's
    // rule would let the player hear, from where the creaking was as the tick began.
    private static readonly Exclusion SoundRange = new("mob sound range", "docs/known-gaps/camels.md");

    // A vanilla mob pushes a player it touches, which Obsidian's doesn't, and the capture's players aren't ticked, so
    // each push stays in their motion. So a player's motion is compared through the first hit's knockback, until
    // vanilla's changes a second time.
    private static readonly Exclusion LaterPlayerMotion =
        new("player motion after the first hit", "docs/known-gaps/creakings.md");

    // Vanilla's aiStep goes on for a dead mob: it's knocked back and falls, and keeps its path and target until its
    // removal, which clears its memories. Obsidian's drops both as it dies and stands still, and keeps its other
    // memories once removed. So from the death on its movement, path and target are left out, and its memories from
    // its removal on.
    private static readonly Exclusion DeadMob = new("dead mob's AI step", "docs/known-gaps/camels.md");

    // Vanilla plays a dying mob's death sound before it sends the death event; Obsidian sends the event first. On the
    // tick of the death the two are compared in Obsidian's order.
    private static readonly Exclusion DeathOrder = new("death event before its sound", "docs/known-gaps/creakings.md");

    private static readonly Exclusion[] Exclusions =
        [StepSounds, SoundRange, LaterPlayerMotion, DeadMob, DeathOrder];

    [Fact]
    public async Task ReplaysCapturedVanillaCreakingTicks()
    {
        using var fixture = ReadFixture();
        var root = fixture.RootElement;
        Assert.Equal("26.3", root.GetProperty("version").GetString());
        Assert.Matches("^[0-9A-Fa-f]{64}$", root.GetProperty("jarSha256").GetString()!);

        var scenarios = root.GetProperty("worldMobScenarios");
        Assert.True(scenarios.GetArrayLength() > 0, "The fixture has no world mob scenarios");

        var differing = new List<string>();
        var index = 0;
        foreach (var scenario in scenarios.EnumerateArray())
        {
            // An entry that isn't a scenario, or has no name, is reported by its place, so the others still run.
            JsonElement label = default;
            var named = scenario.ValueKind == JsonValueKind.Object
                && scenario.TryGetProperty("name", out label)
                && label.ValueKind == JsonValueKind.String;
            var name = named ? label.GetString()! : $"scenario {index}";
            index++;

            var differences = new List<string>();
            if (!named)
                differences.Add("the scenario has no name");

            try
            {
                await ReplayAsync(root, scenario, differences);
            }
            catch (Exception exception)
            {
                // A scenario that can't go on fails with what it found so far, and the others still run.
                differences.Add($"stopped by {exception.GetType().Name}: {exception.Message}");
            }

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

        var excluded = Exclusions.Select(exclusion => $"{exclusion.Name} ({exclusion.Gap})");
        output.WriteLine($"Excluded: {string.Join("; ", excluded)}");
        Assert.True(differing.Count == 0, $"Scenarios differing from vanilla: {string.Join("; ", differing)}");
    }

    private static async Task ReplayAsync(JsonElement root, JsonElement input, List<string> differences)
    {
        var ticks = input.GetProperty("ticks").GetInt32();
        Assert.Equal(ticks, input.GetProperty("observations").GetArrayLength());

        await using var context = TestServerFactory.CreateServer($"creaking-ticks-{Guid.NewGuid():N}");
        var run = new ScenarioRun(context, root, input, differences);
        run.Spawn();
        for (var tick = 1; tick <= ticks; tick++)
        {
            await run.TickAsync(tick);
        }
    }

    /// <summary>One scenario's level, its creaking and players, and the random streams the rows compare.</summary>
    private sealed class ScenarioRun(
        RealServerContext context,
        JsonElement root,
        JsonElement input,
        List<string> differences)
    {
        private readonly World world = context.World;
        private readonly long start = root.GetProperty("startGameTime").GetInt64();
        private readonly TickRandom random = new(input.GetProperty("seed").GetInt64());
        private readonly TickRandom levelRandom = new(input.GetProperty("levelSeed").GetInt64());
        private readonly SoundRandom soundRandom = new(root.GetProperty("soundSeed").GetInt64());
        private readonly Dictionary<IEntity, int> vanillaIds = new(ReferenceEqualityComparer.Instance);
        private readonly bool cooldownsPass =
            input.TryGetProperty("playerCooldowns", out var passes) && passes.GetBoolean();

        // The first player, whose packets the rows record, and the second when the scenario has one.
        private readonly List<PlayerTrack> players = [];
        private Creaking creaking = null!;
        private List<TickRandom> gates = [];

        // What's left of the attack animation clients play from the attack's event.
        private int attackAnimation;

        private TestClient Client => Assert.IsType<TestClient>(this.players[0].Player.Client);

        // Spawns the creaking as /summon does, through the level's spawn path, which builds its brain (drawing its
        // sensor delays from the mob's random) and finalizes it from the level's random. Vanilla's constructor also
        // draws the UUID and the starting yaw from the mob's random; Obsidian draws neither from it
        // (docs/known-gaps/mob-brains.md), so the replay takes those draws itself.
        public void Spawn()
        {
            PrepareArena(this.world, input);
            this.world.LevelData.GameTime = this.start;
            this.world.GrowthRandom = this.levelRandom;

            this.creaking = Create(this.world, input, root.GetProperty("entityId").GetInt32(), this.random);
            Assert.True(this.world.TrySpawnEntity(this.creaking));
            Compare(input.GetProperty("constructionDraws"), Draws(this.random), "construction draws", differences);
            Compare(input.GetProperty("spawnDraws"), Draws(this.levelRandom), "spawn draws", differences);
            this.gates = SeedGates(this.creaking, input.GetProperty("gateSeed").GetInt64());

            var player = AddPlayer(
                context,
                "tick-player",
                PlayerUuid,
                root.GetProperty("playerId").GetInt32(),
                input.GetProperty("playerPosition"));
            this.players.Add(new PlayerTrack(player));
            if (input.TryGetProperty("secondPlayer", out var second))
            {
                var other = AddPlayer(
                    context,
                    "second-player",
                    SecondPlayerUuid,
                    second.GetProperty("id").GetInt32(),
                    second.GetProperty("position"));
                Place(other, second);
                this.players.Add(new PlayerTrack(other));
            }

            if (input.TryGetProperty("team", out var team))
                this.JoinTeam(team);

            this.world.SoundSeedRandom = this.soundRandom;
        }

        // Puts the players the scenario's team lists by index, and the creaking when its "mob" is true, on one
        // scoreboard team.
        private void JoinTeam(JsonElement spec)
        {
            var members = spec.GetProperty("players").EnumerateArray()
                .Select(index => ScoreHolderArgument.NameOf(this.players[index.GetInt32()].Player))
                .ToList();
            if (spec.GetProperty("mob").GetBoolean())
                members.Add(ScoreHolderArgument.NameOf(this.creaking));

            context.Server.ScoreboardManager.DefaultScoreboard.CreateTeam(
                "herd",
                ChatMessage.Simple("herd"),
                NameTagVisibility.Always,
                CollisionRule.Always,
                TeamColor.White,
                [.. members]);
        }

        public async Task TickAsync(int tick)
        {
            var expected = JsonNode.Parse(input.GetProperty("observations")[tick - 1].GetRawText())!.AsObject();

            // Checked before an exclusion reads or drops a field. A row missing one isn't compared, but its tick runs.
            var missing = MissingFields(expected, this.players.Count);
            differences.AddRange(missing.Select(field => $"tick {tick}.{field}: the capture doesn't record it"));
            var complete = missing.Count == 0;
            this.StartTick(tick, complete ? DropStepSounds(expected) : []);
            foreach (var action in input.GetProperty("actions").EnumerateArray())
            {
                if (action.GetProperty("tick").GetInt32() == tick)
                    await this.ActAsync(action);
            }

            // The draws the actions took, before the level ticks the mob.
            var actionDraws = this.random.Draws.Count;

            // Where the creaking and the first player are as the tick begins, which the sound range exclusion hears
            // from.
            var heardFrom = new Dictionary<int, VectorD> { [this.creaking.EntityId] = this.creaking.Position };
            var listener = this.players[0].Player.Position;
            if (!this.creaking.IsRemoved)
                await this.creaking.TickAsync();

            // A step sound vanilla played after Obsidian's last draw of the tick is skipped now.
            this.soundRandom.FinishTick();

            var actual = this.Observe(tick, heardFrom, listener);
            actual["actionDraws"] = actionDraws;
            if (!complete)
                return;

            this.DropLaterPlayerMotion(expected, actual);
            this.DropDeadMobState(expected, actual);
            Compare(
                JsonSerializer.SerializeToElement(expected),
                JsonSerializer.SerializeToElement(actual),
                $"tick {tick}",
                differences);
        }

        private void StartTick(int tick, List<int> stepDraws)
        {
            this.random.Draws.Clear();
            this.levelRandom.Draws.Clear();
            this.soundRandom.StartTick(stepDraws);
            foreach (var gate in this.gates)
            {
                gate.Draws.Clear();
            }

            this.Client.ClearPackets();
            this.world.LevelData.GameTime = this.start + tick;
            if (this.cooldownsPass)
            {
                foreach (var track in this.players)
                {
                    track.PassHitCooldown();
                }
            }
        }

        private async ValueTask ActAsync(JsonElement action)
        {
            var index = action.TryGetProperty("player", out var chosen) ? chosen.GetInt32() : 0;
            var player = this.players[index].Player;
            var kind = action.GetProperty("kind").GetString();
            switch (kind)
            {
                case "place":
                    Place(player, action);
                    break;
                case "game_mode":
                    player.GameMode = Enum.Parse<GameMode>(action.GetProperty("mode").GetString()!, ignoreCase: true);
                    break;
                case "equip":
                    Equip(player, action);
                    break;
                case "absorb":
                    this.creaking.AbsorptionHealth = 4;
                    break;
                case "hit" when action.TryGetProperty("player", out _):
                    throw new InvalidDataException(
                        "A captured hit names a player, but the capture tool's hit is always the first player's");
                case "hit":
                    await this.creaking.DamageCombatAsync(player, 1, CombatDamageKind.Melee);
                    break;
                default:
                    throw new InvalidDataException($"Unknown captured tick action {kind}");
            }
        }

        // Moves and turns a player to an action's or a spec's position, yaw and pitch, each kept when it's absent.
        private static void Place(Obsidian.Entities.Player player, JsonElement spec)
        {
            if (spec.TryGetProperty("position", out var position))
                player.Position = ReadVector(position);

            if (spec.TryGetProperty("yaw", out var yaw))
                player.Yaw = yaw.GetSingle();

            if (spec.TryGetProperty("pitch", out var pitch))
                player.Pitch = pitch.GetSingle();
        }

        // Puts one of an action's item on a player's head, the only slot the scenarios equip.
        private static void Equip(Obsidian.Entities.Player player, JsonElement action)
        {
            Assert.Equal("head", action.GetProperty("slot").GetString());
            Assert.True(ItemsRegistry.TryGet(action.GetProperty("item").GetString()!, out var item));
            player.Inventory.SetItem(5, new ItemStack(item, 1));
        }

        // The later player motion exclusion: leaves a player's motion out of both rows from vanilla's second change of
        // it on.
        private void DropLaterPlayerMotion(JsonObject expected, JsonObject actual)
        {
            var vanilla = expected["creaking"]!["players"]!.AsArray();
            var observed = actual["creaking"]!["players"]!.AsArray();
            for (var index = 0; index < this.players.Count && index < vanilla.Count; index++)
            {
                var motion = vanilla[index]!["motion"]!.ToJsonString();
                if (!this.players[index].HasLaterMotion(motion))
                    continue;

                vanilla[index]!.AsObject().Remove("motion");
                observed[index]!.AsObject().Remove("motion");
            }
        }

        // The dead mob and death order exclusions, once the creaking is dead in both.
        private void DropDeadMobState(JsonObject expected, JsonObject actual)
        {
            if (expected["health"]!.GetValue<float>() > 0 || this.creaking.Health > 0)
                return;

            foreach (var field in (string[])["position", "motion", "onGround", "navigation", "target"])
            {
                expected.Remove(field);
                actual.Remove(field);
            }

            foreach (var row in (JsonObject[])[expected, actual])
            {
                var brain = row["brain"]!.AsObject();
                if (this.creaking.IsRemoved && expected["creaking"]!["removed"]!.GetValue<bool>())
                    brain.Remove("memories");
                else
                    brain["memories"]!.AsObject().Remove(VanillaMemories.AttackTarget.Identifier);
            }

            // A death is the sound, then the event, and nothing else that tick.
            var order = expected["creaking"]!["broadcastOrder"]!.AsArray();
            if (order.Count == 2 && order[1]!.GetValue<string>() == "event:3")
            {
                var sound = order[0]!.GetValue<string>();
                expected["creaking"]!["broadcastOrder"] = new JsonArray("event:3", sound);
            }
        }

        private JsonObject Observe(int tick, Dictionary<int, VectorD> heardFrom, VectorD listener)
        {
            var player = this.players[0].Player;
            var events = this.Events();
            var actual = ObserveMob(this.creaking, player, this.vanillaIds);
            actual["creaking"] = this.ObserveCreaking(events, heardFrom, listener);
            actual["actors"] = new JsonArray();
            actual["tick"] = tick;
            actual["randomDraws"] = Draws(this.random);
            actual["nextRandom"] = this.random.Peek();
            actual["levelDraws"] = Draws(this.levelRandom);
            actual["nextLevel"] = this.levelRandom.Peek();
            actual["gates"] = new JsonArray([.. this.gates.Select(gate => (JsonNode)new JsonObject
            {
                ["draws"] = Draws(gate),
                ["next"] = gate.Peek()
            })]);
            actual["soundRandomDraws"] = new JsonArray([.. this.soundRandom.Draws
                .Select(draw => (JsonNode)new JsonArray(draw[0], draw[1]))]);
            actual["sounds"] = Sounds(this.Client, heardFrom, listener);
            actual["born"] = new JsonArray();
            actual["events"] = events;
            actual["playerPosition"] = Vector(player.Position);
            return actual;
        }

        private JsonObject ObserveCreaking(JsonArray events, Dictionary<int, VectorD> heardFrom, VectorD listener)
        {
            var attacked = events.Any(sent => sent![1]!.GetValue<int>() == 4);
            this.attackAnimation = attacked ? AttackAnimationTicks : Math.Max(0, this.attackAnimation - 1);
            return new JsonObject
            {
                ["canMove"] = this.creaking.CanMove,
                ["active"] = this.creaking.Active,
                ["tearingDown"] = this.creaking.TearingDown,
                ["aggressive"] = this.creaking.IsAggressive,
                ["absorption"] = this.creaking.AbsorptionHealth,
                ["deathTime"] = this.creaking.DeathTicks,
                ["removed"] = this.creaking.IsRemoved,
                ["inWater"] = this.creaking.TouchingWater,
                ["air"] = this.creaking.Air,
                ["swingTicks"] = this.SwingTicks(),
                ["attackAnimationTicks"] = this.attackAnimation,
                ["players"] = new JsonArray([.. this.players.Select(track => (JsonNode)track.Observe())]),
                ["broadcastOrder"] = BroadcastOrder(this.Client, heardFrom, listener)
            };
        }

        // How long the swing has run, or null without one: vanilla ends a swing two ticks past its duration.
        private JsonNode? SwingTicks()
        {
            var swingStart = this.creaking.SwingStart;
            var elapsed = this.world.LevelData.GameTime - swingStart;
            var swinging = swingStart >= 0 && elapsed <= this.creaking.SwingDurationTicks + 1;
            return swinging ? JsonValue.Create(elapsed) : null;
        }

        // The entity events the first player received this tick.
        private JsonArray Events() => new([.. this.Client.SentPackets
            .OfType<EntityEventPacket>()
            .Select(packet => (JsonNode)new JsonArray(packet.EntityId, (int)packet.Event))]);
    }

    /// <summary>A player of the scenario, and how often vanilla's motion of them changed so far.</summary>
    private sealed class PlayerTrack(Obsidian.Entities.Player player)
    {
        private string? vanillaMotion;
        private int changes = -1;

        public Obsidian.Entities.Player Player => player;

        // The one step of a player's tick a scenario may ask for: their hit cooldown drops by one.
        public void PassHitCooldown() =>
            player.DamageCooldown = Math.Max(0, player.DamageCooldown - 1);

        // Whether vanilla's motion, given for each tick in turn, has changed twice since the first tick.
        public bool HasLaterMotion(string motion)
        {
            if (motion != this.vanillaMotion)
            {
                this.vanillaMotion = motion;
                this.changes++;
            }

            return this.changes >= 2;
        }

        public JsonObject Observe() => new()
        {
            ["id"] = player.EntityId,
            ["position"] = Vector(player.Position),
            ["yaw"] = (double)player.Yaw,
            ["pitch"] = (double)player.Pitch,
            ["gameMode"] = player.GameMode.ToString().ToLowerInvariant(),
            ["health"] = player.Health,
            ["motion"] = Vector(player.Motion)
        };
    }

    // The sounds and entity events the first player was sent this tick, in the order they were sent, with the sound
    // range exclusion's rule.
    private static JsonArray BroadcastOrder(
        TestClient client,
        Dictionary<int, VectorD> heardFrom,
        VectorD listener)
    {
        var order = new JsonArray();
        foreach (var packet in client.SentPackets)
        {
            if (packet is EntityEventPacket sent)
                order.Add($"event:{(int)sent.Event}");
            else if (HeardSound(packet, heardFrom, listener) is JsonObject sound)
                order.Add($"sound:{sound["id"]}");
        }
        return order;
    }

    // Builds the creaking as the capture does, before it spawns: the seeded random, the constructor's UUID and yaw
    // draws, and the capture's placement.
    private static Creaking Create(World world, JsonElement input, int id, TickRandom random)
    {
        Assert.Equal("creaking", input.GetProperty("mob").GetString());
        var creaking = new Creaking
        {
            Level = world,
            Random = new MobRandom(random),
            EntityId = id
        };
        TakeUuidAndYawDraws(random);
        creaking.Position = ReadVector(input.GetProperty("position"));
        creaking.Yaw = 0;
        creaking.Pitch = 0;
        creaking.LookControl.SnapHeadYaw(0);
        creaking.MovementFlags |= MovementFlags.OnGround;
        creaking.PersistenceRequired = true;
        return creaking;
    }

    // Each gate's random, in the brain's order (priority, activity, insertion), seeded from seed up.
    private static List<TickRandom> SeedGates(Mob mob, long seed)
    {
        var randoms = new List<TickRandom>();
        if (mob.Brain is null)
            return randoms;

        foreach (var behavior in mob.Brain.Behaviors())
        {
            if (behavior is not GateBehavior gate)
                continue;

            var gateRandom = new TickRandom(seed + randoms.Count);
            gate.Random = gateRandom;
            randoms.Add(gateRandom);
        }
        return randoms;
    }

    // Entity's UUID (Mth.createInsecureUUID: two longs of two 32-bit draws each), then the starting yaw (one float,
    // 24 bits).
    private static void TakeUuidAndYawDraws(TickRandom random)
    {
        for (var draw = 0; draw < 4; draw++)
        {
            random.Next(32);
        }
        random.Next(24);
    }

    // The capture's arena: sandstone below y 60, a sand floor at y 60 and air above, 49 blocks across, and the
    // scenario's fills.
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
                var chunk = world.GetLoadedChunk(x >> 4, z >> 4)!;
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
        }

        if (input.TryGetProperty("fills", out var fills))
        {
            foreach (var fill in fills.EnumerateArray())
            {
                Fill(world, fill);
            }
        }

        world.DayTime = 18000;
        world.LevelData.Difficulty = Difficulty.Easy;
    }

    // A box of one block's default state, between two opposite corners in either order, as the capture tool fills it.
    private static void Fill(World world, JsonElement fill)
    {
        var block = BlocksRegistry.Get(fill.GetProperty("block").GetString()!);
        var from = ReadBlock(fill.GetProperty("from"));
        var to = ReadBlock(fill.GetProperty("to"));
        for (var x = Math.Min(from.X, to.X); x <= Math.Max(from.X, to.X); x++)
        {
            for (var y = Math.Min(from.Y, to.Y); y <= Math.Max(from.Y, to.Y); y++)
            {
                for (var z = Math.Min(from.Z, to.Z); z <= Math.Max(from.Z, to.Z); z++)
                {
                    world.GetLoadedChunk(x >> 4, z >> 4)!.SetBlock(x, y, z, block);
                }
            }
        }
    }

    private static Obsidian.Entities.Player AddPlayer(
        RealServerContext context,
        string name,
        Guid uuid,
        int id,
        JsonElement position)
    {
        var player = TestServerFactory.CreateConnectedPlayer(
            context.Server,
            context.World,
            name,
            ReadVector(position),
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

    private static JsonObject ObserveMob(Mob mob, Obsidian.Entities.Player player, Dictionary<IEntity, int> ids)
    {
        var path = mob.NavigationBackend.CurrentPath;
        var wantedMove = mob.MoveControl.WantedPosition;
        var wantedLook = mob.LookControl.WantedPosition;
        var targetCell = mob.NavigationBackend.TargetCell;
        return new JsonObject
        {
            ["goals"] = Goals(mob.ActionGoals),
            ["targetGoals"] = Goals(mob.TargetGoals),
            ["target"] = mob.Target?.EntityId,
            ["navigation"] = new JsonObject
            {
                ["nodes"] = path is null
                    ? null
                    : new JsonArray([.. path.Nodes.Select(node => (JsonNode)Vector(node.Floor()))]),
                ["next"] = path is null ? null : mob.NavigationBackend.NextNodeIndex,
                ["reached"] = path?.ReachedTarget,
                ["done"] = !mob.NavigationBackend.IsNavigating,
                ["target"] = targetCell is Vector cell ? Vector((VectorD)cell) : null
            },
            ["move"] = new JsonObject
            {
                ["operation"] = OperationName(mob.MoveControl.CurrentOperation),
                ["wanted"] = wantedMove is VectorD move ? Vector(move) : null,
                ["speed"] = mob.MoveControl.SpeedModifier
            },
            ["look"] = new JsonObject
            {
                ["wanted"] = wantedLook is VectorD look ? Vector(look) : null,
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
            ["arrows"] = 0,
            ["meleePathDelay"] = null,
            ["stillTimeout"] = null,
            ["brain"] = mob.Brain is MobBrain brain ? ObserveBrain(brain, ids) : null
        };
    }

    private static int Id(IEntity entity, Dictionary<IEntity, int> ids) =>
        ids.TryGetValue(entity, out var id) ? id : entity.EntityId;

    private static JsonObject ObserveBrain(MobBrain brain, Dictionary<IEntity, int> ids)
    {
        var running = new JsonArray();
        foreach (var (priority, activity, index) in brain.RunningSlots())
        {
            running.Add($"{priority}:{activity.Name}:{index}");
        }

        var memories = new JsonObject();
        foreach (var key in Observed)
        {
            memories[key.Identifier] = Memory(brain.Mob.MemoryStore, key, ids);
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
    private static JsonNode? Memory(MobMemories memories, MemoryKey key, Dictionary<IEntity, int> ids)
    {
        if (!memories.IsRegistered(key))
            return null;

        var value = memories.Peek(key);
        if (value is null)
            return JsonValue.Create("absent");

        return new JsonObject
        {
            ["value"] = MemoryValue(value, ids),
            ["ttl"] = memories.GetTimeToLive(key)
        };
    }

    // The capture's value forms: entities by vanilla id, collections as their elements' forms in order, paths as
    // their nodes' blocks, damage by type, positions as coordinates, and a walk target's with its speed and
    // close-enough distance.
    private static JsonNode MemoryValue(object value, Dictionary<IEntity, int> ids) => value switch
    {
        bool flag => JsonValue.Create(flag),
        int number => JsonValue.Create(number),
        long number => JsonValue.Create(number),
        IEntity entity => JsonValue.Create(Id(entity, ids)),
        MemoryPath path => new JsonArray([.. path.Nodes.Select(node => (JsonNode)Vector((VectorD)node))]),
        ICollection collection => new JsonArray([.. collection.Cast<object>().Select(item => MemoryValue(item, ids))]),
        Obsidian.API.Entities.DamageSource source => JsonValue.Create(source.Type),
        WalkTarget walk => WalkTargetValue(walk),
        PositionTarget target => Vector(AnimalBehaviors.PositionOf(target)),
        _ => throw new InvalidDataException($"Unobserved memory value {value}")
    };

    private static JsonArray WalkTargetValue(WalkTarget walk)
    {
        var position = AnimalBehaviors.PositionOf(walk.Target);
        // The speed is vanilla's float, written as one.
        return new JsonArray(position.X, position.Y, position.Z, walk.Speed, walk.CloseEnoughDistance);
    }

    // Vanilla's MoveControl.Operation names for Obsidian's move control operations.
    private static string OperationName(MoveControl.Operation operation) => operation switch
    {
        MoveControl.Operation.Wait => "WAIT",
        MoveControl.Operation.MoveTo => "MOVE_TO",
        MoveControl.Operation.Strafe => "STRAFE",
        MoveControl.Operation.Jumping => "JUMPING",
        _ => throw new InvalidDataException($"Unknown move control operation {operation}")
    };

    private static JsonArray Goals(GoalSelector selector) => new([.. selector.Entries
        .Where(entry => entry.Running)
        .Select(entry => (JsonNode)JsonValue.Create($"{entry.Priority}:{entry.Goal.GetType().Name}")!)]);

    // The sounds the first player received this tick, with the sound range exclusion's rule.
    private static JsonArray Sounds(TestClient client, Dictionary<int, VectorD> heardFrom, VectorD listener) =>
        new([.. client.SentPackets
            .Select(packet => (JsonNode?)HeardSound(packet, heardFrom, listener))
            .Where(sound => sound is not null)]);

    // The sound a packet plays to the player, or null for another packet or a creaking's sound vanilla's range
    // wouldn't let the player hear (the sound range exclusion).
    private static JsonObject? HeardSound(
        IClientboundPacket packet,
        Dictionary<int, VectorD> heardFrom,
        VectorD listener)
    {
        if (packet is SoundPacket at)
            return Sound(at.SoundLocation, at.Volume, at.Pitch, at.Seed);

        if (packet is not SoundEntityPacket carried)
            return null;

        var heard = !heardFrom.TryGetValue(carried.EntityId, out var from)
            || InHearingRange(from, listener, carried.Volume);
        return heard ? Sound(carried.SoundLocation, carried.Volume, carried.Pitch, carried.Seed) : null;
    }

    // SoundEvent.getRange: 16 blocks, or 16 times a volume above 1; a player strictly within it hears the sound.
    private static bool InHearingRange(VectorD from, VectorD listener, float volume)
    {
        var range = volume > 1 ? 16.0 * volume : 16.0;
        return (listener - from).MagnitudeSquared() < range * range;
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

            // A field Obsidian observes and the capture doesn't hold was dropped from the capture.
            foreach (var property in actual.EnumerateObject())
            {
                if (!expected.TryGetProperty(property.Name, out _))
                    differences.Add($"{field}.{property.Name}: the capture doesn't record it");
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

    // The fields a row should record and doesn't, which the exclusions and the comparison need.
    private static List<string> MissingFields(JsonObject row, int players)
    {
        var missing = RowFields.Where(field => !Has(row, field.Split('.'))).ToList();
        if (row["brain"] is JsonObject brain && brain["memories"] is JsonObject memories)
        {
            missing.AddRange(Observed
                .Where(key => !memories.ContainsKey(key.Identifier))
                .Select(key => $"brain.memories.{key.Identifier}"));
        }
        else if (Has(row, ["brain", "memories"]))
        {
            // Present but not an object: an exclusion would drop it before the comparison saw it.
            missing.Add("brain.memories (not an object)");
        }

        if (row["creaking"] is JsonObject creaking && creaking["players"] is JsonArray observed)
        {
            AddMissing(observed, PlayerFields, "creaking.players", missing);
            for (var index = observed.Count; index < players; index++)
            {
                missing.Add($"creaking.players[{index}]");
            }
        }

        if (row["gates"] is JsonArray gates)
            AddMissing(gates, ["draws", "next"], "gates", missing);

        if (row["sounds"] is JsonArray sounds)
            AddMissing(sounds, SoundFields, "sounds", missing);

        return missing;
    }

    private static void AddMissing(JsonArray items, string[] fields, string name, List<string> missing)
    {
        for (var index = 0; index < items.Count; index++)
        {
            var item = items[index] as JsonObject;
            missing.AddRange(fields
                .Where(field => item is null || !item.ContainsKey(field))
                .Select(field => $"{name}[{index}].{field}"));
        }
    }

    // Whether the row has the field at the path, null included.
    private static bool Has(JsonObject row, string[] path)
    {
        var parent = row;
        foreach (var name in path[..^1])
        {
            if (parent[name] is not JsonObject child)
                return false;

            parent = child;
        }

        return parent.ContainsKey(path[^1]);
    }

    // The step sounds exclusion: removes the step sounds the player heard from vanilla's row, and the sound seed draws
    // the capture names as a step sound's, and returns where those draws were in the tick's sound stream, in order.
    private static List<int> DropStepSounds(JsonObject expected)
    {
        var sounds = expected["sounds"]!.AsArray();
        for (var index = sounds.Count - 1; index >= 0; index--)
        {
            if (IsStepSound(sounds[index]!["id"]!.GetValue<string>()))
                sounds.RemoveAt(index);
        }

        var draws = expected["soundRandomDraws"]!.AsArray();
        var steps = expected["soundStepDraws"]!.AsArray().Select(index => index!.GetValue<int>()).Order().ToList();
        expected.Remove("soundStepDraws");
        var order = expected["creaking"]!["broadcastOrder"]!.AsArray();
        for (var index = order.Count - 1; index >= 0; index--)
        {
            if (IsStepSound(order[index]!.GetValue<string>()))
                order.RemoveAt(index);
        }

        for (var index = steps.Count - 1; index >= 0; index--)
        {
            draws.RemoveAt(steps[index]);
        }
        return steps;
    }

    private static VectorD ReadVector(JsonElement values) =>
        new(values[0].GetDouble(), values[1].GetDouble(), values[2].GetDouble());

    private static Vector ReadBlock(JsonElement values) =>
        new(values[0].GetInt32(), values[1].GetInt32(), values[2].GetInt32());

    private static bool IsStepSound(string id) =>
        id.EndsWith(".step", StringComparison.Ordinal)
        || id.EndsWith(".step_sand", StringComparison.Ordinal);

    private static JsonDocument ReadFixture([CallerFilePath] string source = "") =>
        JsonDocument.Parse(File.ReadAllText(Path.Join(Path.GetDirectoryName(source), "Assets", "creaking_ticks.json")));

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

        public List<int[]> Draws { get; } = [];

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
            this.Draws.Add([bits, value]);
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
