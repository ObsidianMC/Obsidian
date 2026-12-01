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
/// Replays <c>camel_ticks.json</c>: whole vanilla camels and camel husks on a sand floor, run by their brain and
/// ticked with the other camels of the scenario in the order they joined the level (the WorldMobTicks class in
/// <c>MobAiTickFixtures.java</c>). Each scenario checks the construction draws of the observed mob and the spawn
/// draws of every mob, then compares every tick's whole mob, its pose and breeding state, its activity, running
/// behaviours and observed memories, the other camels' positions, ages and random streams, and the mob, level, gate
/// and sound random streams. A bred child joins the actors on the tick after its birth, seeded as the capture seeds
/// it; ids in the rows are vanilla's. Reload rows save the brain, build it again from the save and go on; each save
/// compares as parsed NBT, and loads and saves back equal. One test runs it all and fails once, naming every
/// differing case, tick and field.
/// </summary>
public sealed class CamelBrainReplay(ITestOutputHelper output)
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
        VanillaMemories.GazeCooldownTicks,
        VanillaMemories.BreedTarget,
        VanillaMemories.NearestVisibleAdult,
        VanillaMemories.Mobs,
    ];

    // The capture's player: new UUID(0, 1).
    private static readonly Guid PlayerUuid = new("00000000-0000-0000-0000-000000000001");

    /// <summary>A known gap the comparison leaves out, with the entry that describes it.</summary>
    private sealed record Exclusion(string Name, string Gap);

    // Vanilla's Entity.move plays a step sound per block walked (the camel's own, step_sand on sand), which Obsidian
    // doesn't play. The capture names the sound seed draws made within a step sound, heard or not; the replay drops
    // them and the step sounds the player heard from vanilla's row, and skips the same draws at the same points in
    // Obsidian's sound stream, so the seeds of the sounds around them stay comparable.
    private static readonly Exclusion StepSounds = new("step sounds", "docs/known-gaps/mob-step-sounds.md");

    // Vanilla sends a mob's sound to the players within 16 blocks (more for a louder sound); Obsidian sends it to
    // every player in entity broadcast range. The replay keeps only the sounds of Obsidian's camels that vanilla's
    // rule would let the player hear, from where the camel was as the tick began.
    private static readonly Exclusion SoundRange = new("mob sound range", "docs/known-gaps/camels.md");

    // Vanilla's server doesn't move a mob a player steers: that player's client does and sends where it went and
    // whether it's on the ground. Obsidian moves a steered mob on the server. On the ticks a player steers the camel in
    // vanilla's row, the replay leaves out its position, motion and ground state, and the rider's seat that follows
    // them, then gives Obsidian's camel vanilla's, as the client's vehicle move would, so the ticks after it compare.
    private static readonly Exclusion SteeredMounts =
        new("player-steered mounts", "docs/known-gaps/player-steered-mounts.md");

    // Vanilla sets a player who gets off a mount down beside it, where there's room (DismountHelper); Obsidian leaves
    // the player where it sat, inside the camel's box, where its push would move the camel. On a dismount, the replay
    // puts Obsidian's player where vanilla's is at the end of the tick, as the capture's harness never moves it after.
    private static readonly Exclusion PlayerDismount = new("player dismount location", "docs/known-gaps/camels.md");

    private static readonly string[] SteeredFields = ["position", "motion", "onGround", "playerPosition"];

    private static readonly Exclusion[] Exclusions = [StepSounds, SoundRange, SteeredMounts, PlayerDismount];

    [Fact]
    public async Task ReplaysCapturedVanillaCamelTicks()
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

        output.WriteLine($"Excluded: {string.Join("; ", Exclusions.Select(exclusion => $"{exclusion.Name} ({exclusion.Gap})"))}");
        Assert.True(differing.Count == 0, $"Scenarios differing from vanilla: {string.Join("; ", differing)}");
    }

    private static async Task<List<string>> ReplayAsync(JsonElement root, JsonElement input)
    {
        var ticks = input.GetProperty("ticks").GetInt32();
        var observations = input.GetProperty("observations");
        Assert.Equal(ticks, observations.GetArrayLength());

        await using var context = TestServerFactory.CreateServer($"camel-ticks-{Guid.NewGuid():N}");
        var world = context.World;
        PrepareArena(world);
        var differences = new List<string>();
        var start = root.GetProperty("startGameTime").GetInt64();
        world.LevelData.GameTime = input.TryGetProperty("spawnGameTime", out var spawnTime) ? spawnTime.GetInt64() : start;

        // Construction: vanilla's constructor draws the UUID and the starting yaw from the mob's random, then builds
        // the brain, whose sensors draw their first delays. Obsidian draws neither of the first two from the mob's
        // random (docs/known-gaps/mob-brains.md), so the replay takes those draws itself.
        var random = new TickRandom(input.GetProperty("seed").GetInt64());
        var camel = Create(world, input, root.GetProperty("entityId").GetInt32(), random);
        Compare(input.GetProperty("constructionDraws"), Draws(random), "construction draws", differences);

        // Spawn finalization, as /summon makes it, from the level's random: the observed mob, then each actor.
        var levelRandom = new TickRandom(input.GetProperty("levelSeed").GetInt64());
        world.GrowthRandom = levelRandom;
        Place(camel);
        camel.FinalizeCamelSpawnFromLevel(levelRandom);
        var gates = SeedGates(camel, input.GetProperty("gateSeed").GetInt64());

        var actors = new List<Camel>();
        var actorRandoms = new List<TickRandom>();
        var vanillaIds = new Dictionary<IEntity, int>(ReferenceEqualityComparer.Instance);
        if (input.TryGetProperty("actors", out var actorSpecs))
        {
            foreach (var spec in actorSpecs.EnumerateArray())
            {
                var actorRandom = new TickRandom(spec.GetProperty("seed").GetInt64());
                var actor = Create(world, spec, spec.GetProperty("id").GetInt32(), actorRandom);
                Place(actor);
                actor.FinalizeCamelSpawnFromLevel(levelRandom);
                SeedGates(actor, spec.GetProperty("gateSeed").GetInt64());
                actors.Add(actor);
                actorRandoms.Add(actorRandom);
            }
        }
        Compare(input.GetProperty("spawnDraws"), Draws(levelRandom), "spawn draws", differences);

        var player = AddPlayer(context, root, input.GetProperty("playerPosition"));
        Assert.True(world.TryAddEntity(camel));
        foreach (var actor in actors)
        {
            Assert.True(world.TryAddEntity(actor));
        }
        var known = new HashSet<IEntity>(actors, ReferenceEqualityComparer.Instance) { camel };

        var soundRandom = new SoundRandom(root.GetProperty("soundSeed").GetInt64());
        world.SoundSeedRandom = soundRandom;

        for (var tick = 1; tick <= ticks; tick++)
        {
            var expected = JsonNode.Parse(observations[tick - 1].GetRawText())!.AsObject();
            Assert.Equal(tick, expected["tick"]!.GetValue<int>());
            random.Draws.Clear();
            levelRandom.Draws.Clear();
            soundRandom.StartTick(DropStepSounds(expected));
            foreach (var gate in gates)
            {
                gate.Draws.Clear();
            }
            Assert.IsType<TestClient>(player.Client).ClearPackets();
            world.LevelData.GameTime = start + tick;

            NbtCompound? saved = null;
            foreach (var action in Actions(input, tick))
            {
                if (action == "reload")
                {
                    saved = Reload(camel);
                    gates = SeedGates(camel, input.GetProperty("gateSeed").GetInt64());
                }
                else
                {
                    await Act(camel, actors, player, action);
                    if (action == "dismount")
                    {
                        // Vanilla sets the player down beside the camel, where it then stays (PlayerDismount).
                        player.Position = ReadVector(expected["playerPosition"]!);
                    }
                }
            }

            // Where each camel and the player are as the tick begins, which the sound range exclusion hears from.
            var heardFrom = new List<Camel>([camel, .. actors]).ToDictionary(mob => mob.EntityId, mob => mob.Position);
            var listener = player.Position;

            // The level's entity loop, over the camels in the order they joined it.
            foreach (var mob in new List<Camel>([camel, .. actors]))
            {
                if (!mob.IsRemoved)
                    await mob.TickAsync();
            }

            // A step sound vanilla played after Obsidian's last draw of the tick is skipped now.
            soundRandom.FinishTick();

            // A child bred this tick joins the actors, seeded and with a brain built as the capture builds them.
            var born = new JsonArray();
            var expectedBorn = expected["born"]!.AsArray();
            foreach (var entity in world.GetEntitiesInRange(VectorD.Zero, 200))
            {
                if (entity is not Camel child || known.Contains(child))
                    continue;

                var childRandom = new TickRandom(input.GetProperty("childSeed").GetInt64());
                SetRandom(child, childRandom);
                child.MemoryStore = new MobMemories(child);
                child.Brain = CamelAi.CreateBrain(child);
                SeedGates(child, input.GetProperty("childGateSeed").GetInt64());
                known.Add(child);
                actors.Add(child);
                actorRandoms.Add(childRandom);
                var id = born.Count < expectedBorn.Count ? expectedBorn[born.Count]!.GetValue<int>() : child.EntityId;
                vanillaIds[child] = id;
                born.Add(id);
            }

            CompareSaved(expected, saved, $"tick {tick}", differences);
            var actual = Observe(camel, player, vanillaIds);
            actual["camel"] = ObserveCamel(camel);
            actual["actors"] = ObserveActors(actors, actorRandoms, vanillaIds);
            actual["tick"] = tick;
            actual["randomDraws"] = Draws(random);
            actual["nextRandom"] = random.Peek();
            actual["levelDraws"] = Draws(levelRandom);
            actual["nextLevel"] = levelRandom.Peek();
            actual["gates"] = new JsonArray([.. gates.Select(gate => (JsonNode)new JsonObject
            {
                ["draws"] = Draws(gate),
                ["next"] = gate.Peek()
            })]);
            actual["soundRandomDraws"] = new JsonArray([.. soundRandom.Draws.Select(draw => (JsonNode)new JsonArray(draw[0], draw[1]))]);
            actual["sounds"] = Sounds(Assert.IsType<TestClient>(player.Client), heardFrom, listener);
            actual["born"] = born;
            actual["playerPosition"] = new JsonArray(player.Position.X, player.Position.Y, player.Position.Z);
            var steered = DropSteeredMovement(expected, actual, player.EntityId);
            Compare(
                JsonSerializer.SerializeToElement(expected),
                JsonSerializer.SerializeToElement(actual),
                $"tick {tick}",
                differences);

            if (steered is SteeredMove move)
            {
                camel.Position = move.Position;
                camel.Motion = move.Motion;
                camel.MovementFlags = move.OnGround
                    ? camel.MovementFlags | MovementFlags.OnGround
                    : camel.MovementFlags & ~MovementFlags.OnGround;
            }
        }

        CompareRoundTrips(input, differences);
        return differences;
    }

    // Builds a camel as the capture does: the seeded random, the constructor's UUID and yaw draws, and its brain. It
    // is placed, and made a baby when the scenario asks for one (which vanilla does after its finalization, which
    // doesn't read it), before its AI starts, so its bounds are where vanilla's are.
    private static Camel Create(World world, JsonElement spec, int id, TickRandom random)
    {
        var type = spec.GetProperty("mob").GetString() switch
        {
            "camel" => EntityType.Camel,
            "camel_husk" => EntityType.CamelHusk,
            var name => throw new InvalidDataException($"Unknown captured mob {name}")
        };
        var camel = Assert.IsAssignableFrom<Camel>(EntitySpawner.CreateMob(world, type));
        camel.EntityId = id;
        SetRandom(camel, random);
        TakeUuidAndYawDraws(random);
        var position = spec.GetProperty("position");
        camel.Position = new VectorD(position[0].GetDouble(), position[1].GetDouble(), position[2].GetDouble());
        if (spec.TryGetProperty("baby", out var baby) && baby.GetBoolean())
            camel.IsBaby = true;
        camel.InitializeAi(false);
        return camel;
    }

    private static void SetRandom(Mob mob, TickRandom random) =>
        Field(typeof(MobRandom), "source").SetValue(Assert.IsType<MobRandom>(mob.Random), random);

    // The capture's placement: facing yaw 0 on the ground, kept from despawning.
    private static void Place(Camel camel)
    {
        camel.Yaw = 0;
        camel.Pitch = 0;
        camel.LookControl.SnapHeadYaw(0);
        camel.MovementFlags |= MovementFlags.OnGround;
        camel.PersistenceRequired = true;
    }

    // Each gate's random, in the brain's order (priority, activity, insertion), seeded from seed up.
    private static List<TickRandom> SeedGates(Camel camel, long seed)
    {
        var randoms = new List<TickRandom>();
        foreach (var behavior in camel.Brain!.Behaviors())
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

    // The capture's arena: sandstone below y 60, a sand floor at y 60 and air above, 49 blocks across.
    private static void PrepareArena(World world)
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
                    var block = y < 60 ? BlocksRegistry.Sandstone : y == 60 ? BlocksRegistry.Sand : BlocksRegistry.Air;
                    chunk.SetBlock(x, y, z, block);
                    chunk.SetLightLevel(x, y, z, LightType.Sky, 15);
                }
            }
        }

        world.DayTime = 18000;
        world.LevelData.Difficulty = Difficulty.Easy;
    }

    private static Obsidian.Entities.Player AddPlayer(RealServerContext context, JsonElement root, JsonElement position)
    {
        var at = new VectorD(position[0].GetDouble(), position[1].GetDouble(), position[2].GetDouble());
        var player = TestServerFactory.CreateConnectedPlayer(context.Server, context.World, "tick-player", at, PlayerUuid);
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

    private static async ValueTask Act(Camel camel, List<Camel> actors, Obsidian.Entities.Player player, string kind)
    {
        switch (kind)
        {
            case "cactus":
                player.Inventory.SetItem(player.CurrentHeldItemSlot, ItemsRegistry.GetSingleItem(ItemsRegistry.Cactus));
                break;
            case "rabbit_foot":
                player.Inventory.SetItem(player.CurrentHeldItemSlot, ItemsRegistry.GetSingleItem(ItemsRegistry.RabbitFoot));
                break;
            case "empty_hand":
                player.Inventory.SetItem(player.CurrentHeldItemSlot, null);
                break;
            case "hit":
                await camel.DamageCombatAsync(player, 1, CombatDamageKind.Melee);
                break;
            case "love":
                // Vanilla's setInLove: 600 ticks in love, and the hearts show.
                foreach (var animal in new List<Camel>([camel, .. actors]))
                {
                    animal.LoveTicks = 600;
                    animal.SendEntityEvent(18);
                }
                break;
            case "mount":
                Assert.True(camel.Mount(player));
                break;
            case "dismount":
                player.LeaveVehicle();
                break;
            case "saddle":
                camel.HasSaddle = true;
                break;
            case "unsaddle":
                camel.HasSaddle = false;
                break;
            default:
                throw new InvalidDataException($"Unknown captured tick action {kind}");
        }
    }

    // A reload as the capture makes one: the brain's memories are saved, and a new brain is built on a new store,
    // drawing its sensor delays again, before the save loads into it. Returns the save.
    private static NbtCompound Reload(Camel camel)
    {
        var saved = camel.MemoryStore.Save();
        camel.MemoryStore = new MobMemories(camel);
        camel.Brain = CamelAi.CreateBrain(camel);
        camel.MemoryStore.Load(saved);
        return saved;
    }

    private static JsonObject Observe(Camel camel, Obsidian.Entities.Player player, Dictionary<IEntity, int> ids)
    {
        var path = camel.NavigationBackend.CurrentPath;
        var operation = Field(typeof(MoveControl), "operation").GetValue(camel.MoveControl)!.ToString()!;
        var wantedMove = camel.MoveControl.WantedPosition;
        var wantedLook = camel.LookControl.WantedPosition;
        var targetCell = camel.NavigationBackend.TargetCell;
        return new JsonObject
        {
            ["goals"] = Goals(camel.ActionGoals),
            ["targetGoals"] = Goals(camel.TargetGoals),
            ["target"] = camel.Target?.EntityId,
            ["navigation"] = new JsonObject
            {
                ["nodes"] = path is null ? null : new JsonArray([.. path.Nodes.Select(node => (JsonNode)Vector(node.Floor()))]),
                ["next"] = path is null ? null : camel.NavigationBackend.NextNodeIndex,
                ["reached"] = path?.ReachedTarget,
                ["done"] = !camel.NavigationBackend.IsNavigating,
                ["target"] = targetCell is Vector cell ? Vector((VectorD)cell) : null
            },
            ["move"] = new JsonObject
            {
                ["operation"] = OperationName(operation),
                ["wanted"] = wantedMove is VectorD move ? Vector(move) : null,
                ["speed"] = camel.MoveControl.SpeedModifier
            },
            ["look"] = new JsonObject
            {
                ["wanted"] = wantedLook is VectorD look ? Vector(look) : null,
                ["yawSpeed"] = Get<float>(camel.LookControl, "yawSpeed"),
                ["pitchSpeed"] = Get<float>(camel.LookControl, "pitchSpeed")
            },
            ["jumpRequested"] = Get<bool>(camel.JumpControl, "requested"),
            ["jumping"] = camel.JumpControl.Jumping,
            ["position"] = Vector(camel.Position),
            ["motion"] = Vector(camel.Motion),
            ["rotation"] = new JsonArray((double)camel.Yaw, (double)camel.Pitch, (double)camel.LookControl.HeadYaw),
            ["bodyYaw"] = camel.LookControl.BodyYaw,
            ["onGround"] = camel.MovementFlags.HasFlag(MovementFlags.OnGround),
            ["ai"] = camel.AiEnabled,
            ["controller"] = camel.ControllingPassenger?.EntityId,
            ["passengers"] = camel.Passengers.Count,
            ["ambientTime"] = Get<int>(camel, "ambientSoundTime"),
            ["health"] = camel.Health,
            ["playerHealth"] = player.Health,
            ["arrows"] = 0,
            ["meleePathDelay"] = null,
            ["stillTimeout"] = null,
            ["brain"] = ObserveBrain(camel.Brain!, ids)
        };
    }

    // The camel's pose and its breeding state.
    private static JsonObject ObserveCamel(Camel camel) => new()
    {
        ["pose"] = camel.Pose switch
        {
            Pose.Sitting => "SITTING",
            Pose.Standing => "STANDING",
            var other => other.ToString()
        },
        ["lastPoseTick"] = camel.LastPoseChangeTick,
        ["dashing"] = camel.Dashing,
        ["age"] = camel.Age,
        ["inLove"] = camel.LoveTicks
    };

    private static JsonArray ObserveActors(List<Camel> actors, List<TickRandom> randoms, Dictionary<IEntity, int> ids)
    {
        var rows = new JsonArray();
        for (var index = 0; index < actors.Count; index++)
        {
            var actor = actors[index];
            rows.Add(new JsonObject
            {
                ["id"] = Id(actor, ids),
                ["removed"] = actor.IsRemoved,
                ["position"] = Vector(actor.Position),
                ["age"] = actor.Age,
                ["nextRandom"] = randoms[index].Peek()
            });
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

    // The sounds the player received this tick, of those Obsidian sent from a camel only the ones vanilla's range
    // would let the player hear (the sound range exclusion).
    private static JsonArray Sounds(TestClient client, Dictionary<int, VectorD> heardFrom, VectorD listener)
    {
        var sounds = new JsonArray();
        foreach (var packet in client.SentPackets)
        {
            if (packet is Obsidian.Net.Packets.Play.Clientbound.SoundEntityPacket entity)
            {
                if (!heardFrom.TryGetValue(entity.EntityId, out var from) || InHearingRange(from, listener, entity.Volume))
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
                    differences.Add($"{field}.{key}: only {(expectedKeys.Contains(key) ? "vanilla" : "Obsidian")} has it");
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
            var field = current.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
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

    // Where the client of the player steering the camel left it: vanilla's position, motion and ground state.
    private sealed record SteeredMove(VectorD Position, VectorD Motion, bool OnGround);

    // The player-steered mounts exclusion: on a tick a player steers the camel in vanilla's row, removes the camel's
    // position, motion and ground state from both rows and returns vanilla's.
    private static SteeredMove? DropSteeredMovement(JsonObject expected, JsonObject actual, int playerId)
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

    private static bool IsStepSound(string id) =>
        id.EndsWith(".step", StringComparison.Ordinal)
        || id.EndsWith(".step_sand", StringComparison.Ordinal);

    private static JsonDocument ReadFixture([CallerFilePath] string source = "") =>
        JsonDocument.Parse(File.ReadAllText(Path.Join(Path.GetDirectoryName(source), "Assets", "camel_ticks.json")));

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
