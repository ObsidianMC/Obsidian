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
using Obsidian.API.BlockStates.Builders;
using Obsidian.API.ChunkData;
using Obsidian.API.Registries;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.Commands;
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
/// Replays <c>zoglin_ticks.json</c>: whole vanilla zoglins on a sand floor, run by their brain beside a player who
/// is in survival or creative, dies, turns invisible, holds absorption, hits them or stands out of reach, and beside
/// mobs without AI: armadillos (a teammate and an invulnerable one among them), zoglins, a creeper and a ghast (the
/// WorldMobTicks class in <c>MobAiTickFixtures.java</c>). The zoglin spawns through the level's spawn path,
/// which finalizes it from the level's random. Each scenario checks its construction and spawn draws, then compares
/// every tick's whole mob, its baby and aggressive flags and attack damage, its activity, running behaviours and
/// observed memories (its target and attack cooldown among them), the actors' health, the motion its hits and throws
/// give the player and the actors, the entity events the player
/// received, and the mob, level, gate and sound random streams. A reload saves the whole zoglin through the entity
/// save and loads it into a new one; the Brain compounds before and after compare as parsed NBT, and each loads into a
/// new mob and saves back equal. One test runs it all and fails once, naming every differing case, tick and field.
/// </summary>
public sealed class ZoglinBrainReplay(ITestOutputHelper output)
{
    // The memories each row records, in the capture's order: the camel capture's, then the attack target and the
    // attack cooldown.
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
    ];

    // The capture's player: new UUID(0, 1).
    private static readonly Guid PlayerUuid = new("00000000-0000-0000-0000-000000000001");

    /// <summary>A known gap the comparison leaves out, with the entry that describes it.</summary>
    private sealed record Exclusion(string Name, string Gap);

    // Vanilla's Entity.move plays a step sound per block walked, which Obsidian doesn't play. The capture names the
    // sound seed draws made within a step sound, heard or not; the replay drops them and the step sounds the player
    // heard from vanilla's row, and skips the same draws at the same points in Obsidian's sound stream, so the seeds of
    // the sounds around them stay comparable.
    private static readonly Exclusion StepSounds = new("step sounds", "docs/known-gaps/mob-step-sounds.md");

    // Vanilla sends a mob's sound to the players within 16 blocks (more for a louder sound); Obsidian sends it to
    // every player in entity broadcast range. The replay keeps only the sounds of Obsidian's zoglin that vanilla's
    // rule would let the player hear, from where the zoglin was as the tick began.
    private static readonly Exclusion SoundRange = new("mob sound range", "docs/known-gaps/camels.md");

    // Vanilla's LivingEntity.die gives a dying mob the dying pose; Obsidian's dead mob keeps its pose until it's
    // removed. The replay leaves out the pose of an actor the zoglin killed, while it's dead in both.
    private static readonly Exclusion DyingPose = new("dying pose", "docs/known-gaps/camels.md");

    // The capture's player isn't ticked, so every hit after the first lands within its hurt cooldown, where vanilla
    // knocks no one back and Obsidian knocks a player back again; and a vanilla mob pushes a player it touches, which
    // Obsidian's doesn't (docs/known-gaps/camels.md). So the player's motion is compared through the first hit, its
    // knockback and throw, until vanilla's changes a second time; the actors' motion is compared on every tick.
    private static readonly Exclusion LaterPlayerMotion =
        new("player motion after the first hit", "docs/known-gaps/zoglins.md");

    private static readonly Exclusion[] Exclusions = [StepSounds, SoundRange, DyingPose, LaterPlayerMotion];

    [Fact]
    public async Task ReplaysCapturedVanillaZoglinTicks()
    {
        using var fixture = ReadFixture();
        var root = fixture.RootElement;
        Assert.Equal("26.3", root.GetProperty("version").GetString());
        Assert.Matches("^[0-9A-Fa-f]{64}$", root.GetProperty("jarSha256").GetString()!);

        var scenarios = root.GetProperty("worldMobScenarios");
        Assert.True(scenarios.GetArrayLength() > 0, "The fixture has no world mob scenarios");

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

        var excluded = Exclusions.Select(exclusion => $"{exclusion.Name} ({exclusion.Gap})");
        output.WriteLine($"Excluded: {string.Join("; ", excluded)}");
        Assert.True(differing.Count == 0, $"Scenarios differing from vanilla: {string.Join("; ", differing)}");
    }

    private static async Task<List<string>> ReplayAsync(JsonElement root, JsonElement input)
    {
        var ticks = input.GetProperty("ticks").GetInt32();
        Assert.Equal(ticks, input.GetProperty("observations").GetArrayLength());

        await using var context = TestServerFactory.CreateServer($"zoglin-ticks-{Guid.NewGuid():N}");
        var run = new ScenarioRun(context, root, input);
        run.Spawn();
        for (var tick = 1; tick <= ticks; tick++)
        {
            await run.TickAsync(tick);
        }

        CompareRoundTrips(context.World, input, run.Differences);
        return run.Differences;
    }

    /// <summary>One scenario's level, its zoglin, actors and player, and the random streams the rows compare.</summary>
    private sealed class ScenarioRun(RealServerContext context, JsonElement root, JsonElement input)
    {
        private readonly World world = context.World;
        private readonly long start = root.GetProperty("startGameTime").GetInt64();
        private readonly TickRandom random = new(input.GetProperty("seed").GetInt64());
        private readonly TickRandom levelRandom = new(input.GetProperty("levelSeed").GetInt64());
        private readonly SoundRandom soundRandom = new(root.GetProperty("soundSeed").GetInt64());
        private readonly Dictionary<IEntity, int> vanillaIds = new(ReferenceEqualityComparer.Instance);
        private readonly List<Mob> actors = [];
        private readonly List<TickRandom> actorRandoms = [];
        private readonly HashSet<IEntity> known = new(ReferenceEqualityComparer.Instance);

        // The level's tick list: the order the mobs joined it. A reloaded one leaves it and its replacement joins at
        // the end, as the capture's discard and addFreshEntity move it.
        private readonly List<Mob> order = [];
        private Zoglin zoglin = null!;
        private Obsidian.Entities.Player player = null!;
        private List<TickRandom> gates = [];

        // Vanilla's player motion so far, and how often it changed (the later player motion exclusion).
        private VectorD vanillaPlayerMotion = VectorD.Zero;
        private int playerMotionChanges;

        public List<string> Differences { get; } = [];

        private long GateSeed => input.GetProperty("gateSeed").GetInt64();

        private TestClient Client => Assert.IsType<TestClient>(this.player.Client);

        // Spawns the zoglin as /summon does, through the level's spawn path, which builds its brain (drawing its
        // sensor delays from the mob's random) and finalizes it from the level's random. Vanilla's constructor also
        // draws the UUID and the starting yaw from the mob's random; Obsidian draws neither from it
        // (docs/known-gaps/mob-brains.md), so the replay takes those draws itself.
        public void Spawn()
        {
            PrepareArena(this.world, input);
            this.world.LevelData.GameTime = this.start;
            this.world.GrowthRandom = this.levelRandom;

            var created = Create(this.world, input, root.GetProperty("entityId").GetInt32(), this.random);
            this.zoglin = Assert.IsType<Zoglin>(created);
            Assert.True(this.world.TrySpawnEntity(this.zoglin));
            Compare(input.GetProperty("constructionDraws"), Draws(this.random), "construction draws", this.Differences);
            this.gates = SeedGates(this.zoglin, this.GateSeed);
            this.known.Add(this.zoglin);
            this.order.Add(this.zoglin);

            // Actors are built and spawned after the observed zoglin, so their spawn draws follow its own; an actor
            // without AI loses it after its spawn, as the capture's does.
            if (input.TryGetProperty("actors", out var actorSpecs))
            {
                foreach (var spec in actorSpecs.EnumerateArray())
                {
                    this.SpawnActor(spec);
                }
            }
            Compare(input.GetProperty("spawnDraws"), Draws(this.levelRandom), "spawn draws", this.Differences);

            this.player = AddPlayer(context, root, input.GetProperty("playerPosition"));
            this.world.SoundSeedRandom = this.soundRandom;
        }

        private void SpawnActor(JsonElement spec)
        {
            var actorRandom = new TickRandom(spec.GetProperty("seed").GetInt64());
            var actor = Create(this.world, spec, spec.GetProperty("id").GetInt32(), actorRandom);
            Assert.True(this.world.TrySpawnEntity(actor));

            // Vanilla finalizes every mob from the level's random; Obsidian's creeper and ghast don't draw from it
            // (docs/known-gaps/zoglins.md), so the replay takes Mob.finalizeSpawn's draws for them: two doubles for
            // the follow range bonus and one float for the main hand.
            if (actor is Creeper or Ghast)
            {
                this.levelRandom.NextDouble();
                this.levelRandom.NextDouble();
                this.levelRandom.NextFloat();
            }

            if (spec.TryGetProperty("noAi", out var noAi) && noAi.GetBoolean())
                actor.AiEnabled = false;

            SeedGates(actor, spec.GetProperty("gateSeed").GetInt64());
            this.actors.Add(actor);
            this.actorRandoms.Add(actorRandom);
            this.known.Add(actor);
            this.order.Add(actor);
        }

        public async Task TickAsync(int tick)
        {
            var expected = JsonNode.Parse(input.GetProperty("observations")[tick - 1].GetRawText())!.AsObject();
            Assert.Equal(tick, expected["tick"]!.GetValue<int>());
            this.StartTick(tick, expected);
            await this.ActAsync(tick, expected);

            // The draws the actions took, before the level ticks the mobs.
            var vanillaActionDraws = expected["actionDraws"]!.GetValue<int>();
            expected.Remove("actionDraws");
            if (vanillaActionDraws != this.random.Draws.Count)
            {
                this.Differences.Add(
                    $"tick {tick}.actionDraws: vanilla={vanillaActionDraws}, Obsidian={this.random.Draws.Count}");
            }

            // Where each mob and the player are as the tick begins, which the sound range exclusion hears from.
            var heardFrom = this.order.ToDictionary(mob => mob.EntityId, mob => mob.Position);
            var listener = this.player.Position;
            foreach (var mob in (List<Mob>)[.. this.order])
            {
                if (!mob.IsRemoved)
                    await mob.TickAsync();
            }

            // A step sound vanilla played after Obsidian's last draw of the tick is skipped now.
            this.soundRandom.FinishTick();

            var actual = this.Observe(tick, heardFrom, listener);
            this.DropDyingPoses(expected);
            this.DropLaterPlayerMotion(expected, actual);
            Compare(
                JsonSerializer.SerializeToElement(expected),
                JsonSerializer.SerializeToElement(actual),
                $"tick {tick}",
                this.Differences);
        }

        private void StartTick(int tick, JsonObject expected)
        {
            this.random.Draws.Clear();
            this.levelRandom.Draws.Clear();
            this.soundRandom.StartTick(DropStepSounds(expected));
            foreach (var gate in this.gates)
            {
                gate.Draws.Clear();
            }
            this.Client.ClearPackets();
            this.world.LevelData.GameTime = this.start + tick;
        }

        private async Task ActAsync(int tick, JsonObject expected)
        {
            foreach (var action in Actions(input, tick))
            {
                if (action == "reload")
                    await this.ReloadAsync(expected, $"tick {tick}");
                else
                    await this.ActAsync(action);
            }

            if (expected.Remove("saved"))
                this.Differences.Add($"tick {tick}.saved: vanilla reloaded, Obsidian didn't");
        }

        private async ValueTask ActAsync(string kind)
        {
            switch (kind)
            {
                case "creative":
                    this.player.GameMode = GameMode.Creative;
                    break;
                case "die":
                    this.player.Health = 0;
                    break;
                case "invisible":
                    this.player.Invisible = true;
                    break;
                case "absorb_player":
                    this.player.Absorption = 40;
                    break;
                case "ally_actor":
                    this.AllyFirstActor();
                    break;
                case "invulnerable_actor":
                    this.actors[0].UnmodeledData.Add(new NbtTag<bool>("Invulnerable", true));
                    break;
                case "hit":
                    await this.zoglin.DamageCombatAsync(this.player, 1, CombatDamageKind.Melee);
                    break;
                case "hit_by_actor":
                    await this.zoglin.DamageCombatAsync(this.actors[0], 1, CombatDamageKind.Melee);
                    break;
                default:
                    throw new InvalidDataException($"Unknown captured tick action {kind}");
            }
        }

        // Puts the zoglin and the first actor on one scoreboard team.
        private void AllyFirstActor()
        {
            string[] members = [ScoreHolderArgument.NameOf(this.zoglin), ScoreHolderArgument.NameOf(this.actors[0])];
            context.Server.ScoreboardManager.DefaultScoreboard.CreateTeam(
                "herd",
                ChatMessage.Simple("herd"),
                NameTagVisibility.Always,
                CollisionRule.Always,
                TeamColor.White,
                members);
        }

        // A reload as the capture makes one, through the server's entity save and load: the zoglin is saved whole and
        // its Brain compound compared with vanilla's. A new zoglin, given the scenario's random before it loads as the
        // capture gives vanilla's, loads the save, which builds its brain again (drawing the sensor delays) and loads
        // the saved memories; its own save's Brain compound is compared with vanilla's, and it takes the old zoglin's
        // id and place in the level as a chunk load spawns it.
        private async Task ReloadAsync(JsonObject expected, string field)
        {
            var tag = Assert.IsType<NbtCompound>(EntityNbt.Save(this.zoglin));
            this.CompareSaved(expected, "saved", Assert.IsType<NbtCompound>(tag["Brain"]), field);

            var fresh = Assert.IsType<Zoglin>(EntitySpawner.Create(EntityType.Zoglin, this.world));
            fresh.Type = EntityType.Zoglin;
            SetRandom(fresh, this.random);
            Assert.Same(fresh, Restore.Invoke(null, [fresh, tag]));
            fresh.EntityId = this.zoglin.EntityId;
            var freshTag = EntityNbt.Save(fresh)!;
            this.CompareSaved(expected, "loaded", Assert.IsType<NbtCompound>(freshTag["Brain"]), field);

            await this.zoglin.RemoveAsync();
            Assert.True(this.world.TrySpawnEntity(fresh));
            this.order.Remove(this.zoglin);
            this.known.Remove(this.zoglin);
            this.order.Add(fresh);
            this.known.Add(fresh);
            this.zoglin = fresh;
            this.gates = SeedGates(fresh, this.GateSeed);
        }

        // Any mob born this tick, by id. No scenario breeds one, so a child Obsidian makes shows as a difference
        // rather than joining the actors.
        private JsonArray Born()
        {
            var born = new JsonArray();
            foreach (var entity in this.world.GetEntitiesInRange(VectorD.Zero, 200))
            {
                if (entity is Mob child && !this.known.Contains(child))
                {
                    this.known.Add(child);
                    born.Add(child.EntityId);
                }
            }
            return born;
        }

        // The dying pose exclusion: an actor dead in both keeps Obsidian's pose in vanilla's row.
        private void DropDyingPoses(JsonObject expected)
        {
            var rows = expected["actors"]!.AsArray();
            for (var index = 0; index < rows.Count && index < this.actors.Count; index++)
            {
                var row = rows[index]!.AsObject();
                var actor = this.actors[index];
                if (row["pose"]!.GetValue<string>() == "DYING" && actor.Health <= 0)
                    row["pose"] = actor.Pose.ToString().ToUpperInvariant();
            }
        }

        // The later player motion exclusion: leaves the motion out of both rows from vanilla's second change on.
        private void DropLaterPlayerMotion(JsonObject expected, JsonObject actual)
        {
            // A row without the field is left for the comparison to report.
            if (expected["zoglin"] is not JsonObject row || row["playerMotion"] is not JsonNode captured)
                return;

            var motion = ReadVector(captured);
            if (motion != this.vanillaPlayerMotion)
            {
                this.vanillaPlayerMotion = motion;
                this.playerMotionChanges++;
            }

            if (this.playerMotionChanges < 2)
                return;

            row.Remove("playerMotion");
            actual["zoglin"]!.AsObject().Remove("playerMotion");
        }

        // A Brain compound saved on a reload, compared with vanilla's in the row as parsed NBT.
        private void CompareSaved(JsonObject expected, string key, NbtCompound saved, string field)
        {
            var vanilla = expected[key]?.GetValue<string>();
            expected.Remove(key);
            if (vanilla is null)
            {
                this.Differences.Add($"{field}.{key}: Obsidian reloaded, vanilla didn't");
                return;
            }

            CompareNbt(ParseSaved(vanilla), saved, $"{field}.{key}", this.Differences);
        }

        private JsonObject Observe(int tick, Dictionary<int, VectorD> heardFrom, VectorD listener)
        {
            var actual = ObserveMob(this.zoglin, this.player, this.vanillaIds);
            actual["zoglin"] = ObserveZoglin(this.zoglin, this.actors, this.player);
            actual["actors"] = ObserveActors(this.actors, this.actorRandoms, this.vanillaIds);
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
            actual["born"] = this.Born();
            actual["events"] = this.Events();
            actual["playerPosition"] = Vector(this.player.Position);
            return actual;
        }

        // The entity events the player received this tick.
        private JsonArray Events() => new([.. this.Client.SentPackets
            .OfType<EntityEventPacket>()
            .Select(packet => (JsonNode)new JsonArray(packet.EntityId, (int)packet.Event))]);
    }

    // EntityNbt's load step after the entity is created, which the replay calls once it has given the new mob the
    // scenario's random.
    private static readonly MethodInfo Restore =
        typeof(EntityNbt).GetMethod("Restore", BindingFlags.NonPublic | BindingFlags.Static)!;

    // Builds a zoglin or an actor as the capture does, before it spawns: the seeded random, the constructor's UUID
    // and yaw draws, and the capture's placement.
    private static Mob Create(World world, JsonElement spec, int id, TickRandom random)
    {
        var type = spec.GetProperty("mob").GetString() switch
        {
            "zoglin" => EntityType.Zoglin,
            "armadillo" => EntityType.Armadillo,
            "creeper" => EntityType.Creeper,
            "ghast" => EntityType.Ghast,
            var other => throw new InvalidDataException($"Unknown captured mob {other}")
        };
        var mob = Assert.IsAssignableFrom<Mob>(EntitySpawner.CreateMob(world, type));
        mob.EntityId = id;
        SetRandom(mob, random);
        TakeUuidAndYawDraws(random);
        mob.Position = ReadVector(JsonNode.Parse(spec.GetProperty("position").GetRawText())!);
        mob.Yaw = 0;
        mob.Pitch = 0;
        mob.LookControl.SnapHeadYaw(0);
        mob.MovementFlags |= MovementFlags.OnGround;
        mob.PersistenceRequired = true;
        return mob;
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

    private static void SetRandom(Mob mob, TickRandom random) =>
        Field(typeof(MobRandom), "source").SetValue(Assert.IsType<MobRandom>(mob.Random), random);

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
    // scenario's extra sandstone blocks.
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

        if (input.TryGetProperty("blocks", out var blocks))
        {
            foreach (var at in blocks.EnumerateArray())
            {
                var (x, y, z) = (at[0].GetInt32(), at[1].GetInt32(), at[2].GetInt32());
                world.GetLoadedChunk(x >> 4, z >> 4)!.SetBlock(x, y, z, BlocksRegistry.Sandstone);
            }
        }

        world.DayTime = 18000;
        world.LevelData.Difficulty = Difficulty.Easy;
    }

    private static Obsidian.Entities.Player AddPlayer(RealServerContext context, JsonElement root, JsonElement position)
    {
        var at = new VectorD(position[0].GetDouble(), position[1].GetDouble(), position[2].GetDouble());
        var player = TestServerFactory.CreateConnectedPlayer(
            context.Server, context.World, "tick-player", at, PlayerUuid);
        player.EntityId = root.GetProperty("playerId").GetInt32();
        player.GameMode = GameMode.Survival;
        player.Health = 20;
        player.Yaw = 0;
        player.Pitch = 0;
        Assert.True(context.Server.AddPlayer(player));
        Assert.True(context.World.TryAddPlayer(player));
        return player;
    }

    private static IEnumerable<string> Actions(JsonElement input, int tick) =>
        input.GetProperty("actions")
            .EnumerateArray()
            .Where(action => action.GetProperty("tick").GetInt32() == tick)
            .Select(action => action.GetProperty("kind").GetString()!);

    private static JsonObject ObserveMob(Mob mob, Obsidian.Entities.Player player, Dictionary<IEntity, int> ids)
    {
        var path = mob.NavigationBackend.CurrentPath;
        var operation = Field(typeof(MoveControl), "operation").GetValue(mob.MoveControl)!.ToString()!;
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
                ["operation"] = OperationName(operation),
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
            ["rotation"] = new JsonArray((double)mob.Yaw, (double)mob.Pitch, (double)mob.LookControl.HeadYaw),
            ["bodyYaw"] = mob.LookControl.BodyYaw,
            ["onGround"] = mob.MovementFlags.HasFlag(MovementFlags.OnGround),
            ["ai"] = mob.AiEnabled,
            ["controller"] = mob.ControllingPassenger?.EntityId,
            ["passengers"] = mob.Passengers.Count,
            ["ambientTime"] = Get<int>(mob, "ambientSoundTime"),
            ["health"] = mob.Health,
            ["playerHealth"] = player.Health,
            ["arrows"] = 0,
            ["meleePathDelay"] = null,
            ["stillTimeout"] = null,
            ["brain"] = ObserveBrain(mob.Brain!, ids)
        };
    }

    // The zoglin's baby and aggressive flags and attack damage, each actor's health, and the player's and each actor's
    // motion.
    private static JsonObject ObserveZoglin(Zoglin zoglin, List<Mob> actors, Obsidian.Entities.Player player) => new()
    {
        ["baby"] = zoglin.IsBaby,
        ["aggressive"] = zoglin.IsAggressive,
        ["attackDamage"] = zoglin.GetAttributeValueDouble("minecraft:generic.attack_damage"),
        ["actorHealth"] = new JsonArray([.. actors.Select(actor => (JsonNode)(double)actor.Health)]),
        ["playerMotion"] = Vector(player.Motion),
        ["actorMotion"] = new JsonArray([.. actors.Select(actor => (JsonNode)Vector(actor.Motion))])
    };

    // Each actor's position, age, pose and random continuation, as the capture's rows hold them.
    private static JsonArray ObserveActors(
        List<Mob> actors,
        List<TickRandom> randoms,
        Dictionary<IEntity, int> ids)
    {
        var rows = new JsonArray();
        for (var index = 0; index < actors.Count; index++)
        {
            var actor = actors[index];
            var row = new JsonObject
            {
                ["id"] = Id(actor, ids),
                ["removed"] = actor.IsRemoved,
                ["position"] = Vector(actor.Position)
            };

            // Only an ageable actor has an age.
            if (actor is Armadillo armadillo)
                row["age"] = armadillo.Age;

            row["pose"] = actor.Pose.ToString().ToUpperInvariant();
            row["nextRandom"] = randoms[index].Peek();
            rows.Add(row);
        }
        return rows;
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

    // The sounds the player received this tick, of those Obsidian sent from the mobs only the ones vanilla's range
    // would let the player hear (the sound range exclusion).
    private static JsonArray Sounds(TestClient client, Dictionary<int, VectorD> heardFrom, VectorD listener)
    {
        var sounds = new JsonArray();
        foreach (var packet in client.SentPackets)
        {
            if (packet is Obsidian.Net.Packets.Play.Clientbound.SoundEntityPacket entity)
            {
                var heard = !heardFrom.TryGetValue(entity.EntityId, out var from)
                    || InHearingRange(from, listener, entity.Volume);
                if (heard)
                    sounds.Add(Sound(entity.SoundLocation, entity.Volume, entity.Pitch, entity.Seed));
            }
            else if (packet is Obsidian.Net.Packets.Play.Clientbound.SoundPacket position)
            {
                sounds.Add(Sound(position.SoundLocation, position.Volume, position.Pitch, position.Seed));
            }
        }
        return sounds;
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

    // Each Brain compound vanilla saved on a reload, from the old zoglin and from the new one after its load, loads
    // into a new mob of the scenario's type through the server's entity load, and saves back equal through its entity
    // save.
    private static void CompareRoundTrips(World world, JsonElement input, List<string> differences)
    {
        foreach (var row in input.GetProperty("observations").EnumerateArray())
        {
            foreach (var key in (string[])["saved", "loaded"])
            {
                if (!row.TryGetProperty(key, out var saved))
                    continue;

                var vanilla = ParseSaved(saved.GetString()!);
                var template = EntitySpawner.CreateMob(world, EntityType.Zoglin)!;
                template.InitializeAi(false);
                var tag = EntityNbt.Save(template)!;
                var brain = new NbtCompound("Brain");
                foreach (var (name, child) in vanilla)
                {
                    brain.Add(name, child);
                }
                tag.Remove("Brain");
                tag.Add(brain);

                var loaded = Assert.IsAssignableFrom<Zoglin>(EntityNbt.Load(tag, world));
                var field = $"round trip of tick {row.GetProperty("tick").GetInt32()}'s {key}";
                CompareNbt(vanilla, EntityNbt.Save(loaded)!["Brain"], field, differences);
            }
        }
    }

    // The capture's NBT: base64 of the unnamed root compound in binary form.
    private static NbtCompound ParseSaved(string base64) =>
        Assert.IsType<NbtCompound>(NbtReader.ReadTag(Convert.FromBase64String(base64), true, out _));

    // Parsed NBT equality: tag types and values, compounds by key in any order, lists in order.
    private static void CompareNbt(
        INbtTag expected,
        INbtTag actual,
        string field,
        List<string> differences)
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
                    var holder = expectedKeys.Contains(key) ? "vanilla" : "Obsidian";
                    differences.Add($"{field}.{key}: only {holder} has it");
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

    private static T Get<T>(object target, string name) => (T)Field(target.GetType(), name).GetValue(target)!;

    private static FieldInfo Field(Type type, string name)
    {
        for (Type? current = type; current is not null; current = current.BaseType)
        {
            var flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            var field = current.GetField(name, flags);
            if (field is not null)
                return field;
        }
        throw new MissingFieldException(type.FullName, name);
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
        for (var index = steps.Count - 1; index >= 0; index--)
        {
            draws.RemoveAt(steps[index]);
        }
        return steps;
    }

    private static VectorD ReadVector(JsonNode node)
    {
        var values = node.AsArray();
        return new VectorD(values[0]!.GetValue<double>(), values[1]!.GetValue<double>(), values[2]!.GetValue<double>());
    }

    private static bool IsStepSound(string id) =>
        id.EndsWith(".step", StringComparison.Ordinal)
        || id.EndsWith(".step_sand", StringComparison.Ordinal);

    private static JsonDocument ReadFixture([CallerFilePath] string source = "") =>
        JsonDocument.Parse(File.ReadAllText(Path.Join(Path.GetDirectoryName(source), "Assets", "zoglin_ticks.json")));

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
