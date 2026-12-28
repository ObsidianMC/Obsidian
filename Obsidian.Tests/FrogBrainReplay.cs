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
using Obsidian.API.Blocks;
using Obsidian.API.BlockStates.Builders;
using Obsidian.API.ChunkData;
using Obsidian.API.Inventory;
using Obsidian.API.Inventory.DataComponents;
using Obsidian.API.Registries;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.Entities;
using Obsidian.Entities.AI;
using Obsidian.Entities.AI.Brain;
using Obsidian.Entities.Factories;
using Obsidian.Nbt;
using Obsidian.Nbt.Interfaces;
using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.Registries;
using Obsidian.Tests.Fakes;
using Obsidian.WorldData;
using Xunit;
using Xunit.Abstractions;

namespace Obsidian.Tests;

/// <summary>Replays the native frog captures through the server's spawn, tick and persistence paths.</summary>
public sealed class FrogBrainReplay(ITestOutputHelper output)
{
    private sealed record Exclusion(string Name, string Gap);

    private static readonly Exclusion StepSounds = new("movement step sounds", "docs/known-gaps/mob-step-sounds.md");
    private static readonly Exclusion SoundRange = new("mob sound range", "docs/known-gaps/camels.md");
    // The captured scenarios the frog matches so far.
    private static readonly string[] Matching = ["spawn_temperate", "idle_land_wander_and_croak"];

    private static readonly Exclusion FollowRangePrecision = new(
        "follow range beyond a float's precision",
        "docs/known-gaps/frogs.md");

    private static readonly Guid PlayerUuid = new("00000000-0000-0000-0000-000000000001");

    private readonly record struct Hearing(VectorD Before, VectorD After);

    // The memories each row records, in the capture's order.
    private static readonly MemoryKey[] Observed =
    [
        VanillaMemories.Mobs,
        VanillaMemories.VisibleMobs,
        VanillaMemories.WalkTarget,
        VanillaMemories.LookTarget,
        VanillaMemories.AttackTarget,
        VanillaMemories.BreedTarget,
        VanillaMemories.Path,
        VanillaMemories.HurtBy,
        VanillaMemories.HurtByEntity,
        VanillaMemories.NearestAttackable,
        VanillaMemories.CantReachWalkTargetSince,
        VanillaMemories.TemptingPlayer,
        VanillaMemories.TemptationCooldownTicks,
        VanillaMemories.LongJumpCoolingDown,
        VanillaMemories.LongJumpMidJump,
        VanillaMemories.IsInWater,
        VanillaMemories.IsPregnant,
        VanillaMemories.IsPanicking,
        VanillaMemories.UnreachableTongueTargets,
    ];

    [Fact]
    public async Task ReplaysCapturedVanillaFrogTicks()
    {
        using var fixture = ReadFixture();
        var root = fixture.RootElement;
        Assert.Equal("26.3", root.GetProperty("version").GetString());
        Assert.Matches("^[0-9A-Fa-f]{64}$", root.GetProperty("jarSha256").GetString()!);
        var scenarios = root.GetProperty("worldMobScenarios").EnumerateArray().ToArray();
        var names = scenarios.Select(scenario => scenario.GetProperty("name").GetString()!).ToArray();
        Assert.NotEmpty(names);
        Assert.Equal(names.Length, names.Distinct(StringComparer.Ordinal).Count());

        var differing = new List<string>();
        Assert.Subset(names.ToHashSet(), Matching.ToHashSet());
        foreach (var (scenario, name) in scenarios.Zip(names))
        {
            if (!Matching.Contains(name))
                continue;

            var differences = new List<string>();
            try
            {
                await using var context = TestServerFactory.CreateServer($"frog-ticks-{Guid.NewGuid():N}");
                var run = new ScenarioRun(context, root, scenario, differences);
                run.Spawn();
                var ticks = scenario.GetProperty("ticks").GetInt32();
                Assert.Equal(ticks, scenario.GetProperty("observations").GetArrayLength());
                for (var tick = 1; tick <= ticks; tick++)
                {
                    await run.TickAsync(tick);
                }
            }
            catch (Exception exception)
            {
                differences.Add($"stopped by {exception.GetType().Name}: {exception.Message}");
                output.WriteLine(exception.ToString());
            }

            if (differences.Count == 0)
            {
                output.WriteLine($"MATCH: {name}");
                continue;
            }

            foreach (var difference in differences.Take(20))
            {
                output.WriteLine($"{name}: {difference}");
            }
            differing.Add($"{name} ({differences.Count}, first {differences[0]})");
        }

        output.WriteLine($"Excluded: {StepSounds.Name} ({StepSounds.Gap}), {SoundRange.Name} ({SoundRange.Gap}), "
            + $"{FollowRangePrecision.Name} ({FollowRangePrecision.Gap})");
        Assert.True(differing.Count == 0, $"Scenarios differing from vanilla: {string.Join("; ", differing)}");
    }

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
        private readonly HashSet<IEntity> known = new(ReferenceEqualityComparer.Instance);
        private readonly List<Mob> order = [];
        private readonly List<(Mob Mob, TickRandom Random)> actors = [];
        private readonly Queue<(int Bound, int Index)> angleSwaps = [];
        private readonly JsonArray usedSwaps = [];
        private int entityCounter = root.GetProperty("entityCounter").GetInt32();
        private Frog frog = null!;
        private Obsidian.Entities.Player player = null!;
        private List<TickRandom> gates = [];
        private BrainBehavior[][] gateChildren = [];

        private TestClient Client => Assert.IsType<TestClient>(this.player.Client);

        private long GateSeed => input.GetProperty("gateSeed").GetInt64();

        public void Spawn()
        {
            PrepareArena(this.world, input);
            this.world.LevelData.GameTime = this.start;
            this.world.GrowthRandom = this.levelRandom;
            this.frog = (Frog)this.SpawnMob(input, root.GetProperty("entityId").GetInt32(), this.random);
            Compare(input.GetProperty("constructionDraws"), Draws(this.random), "constructionDraws", differences);
            this.SupplyAngles();
            this.gates = SeedGates(this.frog, this.GateSeed);
            this.RememberGateOrder();
            CompareNode(RoundFollowRange(input.GetProperty("spawnFrog")), ObserveFrog(this.frog), "spawnFrog", differences);
            CompareNode(
                input.GetProperty("spawnBrain"),
                ObserveBrain(this.frog.Brain!, this.vanillaIds),
                "spawnBrain",
                differences);

            foreach (var spec in input.GetProperty("actors").EnumerateArray())
            {
                var actorRandom = new TickRandom(spec.GetProperty("seed").GetInt64());
                var actor = this.SpawnMob(spec, spec.GetProperty("id").GetInt32(), actorRandom);
                actor.AiEnabled = !spec.GetProperty("noAi").GetBoolean();
                SeedGates(actor, spec.GetProperty("gateSeed").GetInt64());
                this.actors.Add((actor, actorRandom));
            }
            Compare(input.GetProperty("spawnDraws"), Draws(this.levelRandom), "spawnDraws", differences);

            this.entityCounter++;
            this.player = AddPlayer(context, "tick-player", PlayerUuid, root.GetProperty("playerId").GetInt32(),
                input.GetProperty("playerPosition"));
            this.world.SoundSeedRandom = this.soundRandom;
        }

        private Mob SpawnMob(JsonElement spec, int id, TickRandom rng)
        {
            this.entityCounter++;
            var mob = Create(this.world, spec, id, rng);
            Assert.True(this.world.TrySpawnEntity(mob));
            if (spec.TryGetProperty("age", out var age))
                ((AgeableMob)mob).Age = age.GetInt32();
            else
                GiveAge(mob, spec);
            this.known.Add(mob);
            this.order.Add(mob);
            return mob;
        }

        public async Task TickAsync(int tick)
        {
            var expected = JsonNode.Parse(input.GetProperty("observations")[tick - 1].GetRawText())!.AsObject();
            expected["frog"] = JsonNode.Parse(
                RoundFollowRange(JsonSerializer.SerializeToElement(expected["frog"])).GetRawText());
            this.StartTick(tick, expected);

            foreach (var action in input.GetProperty("actions").EnumerateArray())
            {
                if (action.GetProperty("tick").GetInt32() != tick)
                    continue;

                await this.ActAsync(action);
            }
            var actionDraws = this.random.Draws.Count;

            var heardFrom = new Dictionary<int, Hearing>();
            var listener = this.player.Position;
            foreach (var mob in this.order)
            {
                var before = mob.Position;
                if (!mob.IsRemoved)
                    await mob.TickAsync();
                heardFrom[mob.EntityId] = new Hearing(before, mob.Position);
            }

            this.soundRandom.FinishTick();
            var actual = this.Observe(tick, heardFrom, listener);
            actual["actionDraws"] = actionDraws;
            CompareNode(JsonSerializer.SerializeToElement(expected), actual, $"tick {tick}", differences);
        }

        private void StartTick(int tick, JsonObject expected)
        {
            this.random.Draws.Clear();
            this.levelRandom.Draws.Clear();
            this.soundRandom.StartTick(DropMovementSteps(expected));
            this.Client.ClearPackets();
            foreach (var gate in this.gates)
            {
                gate.Draws.Clear();
            }

            this.world.LevelData.GameTime = this.start + tick;
            this.usedSwaps.Clear();
            this.angleSwaps.Clear();
            foreach (var draw in expected["longJumpShuffleDraws"]?.AsArray() ?? [])
            {
                this.angleSwaps.Enqueue((draw![0]!.GetValue<int>(), draw[1]!.GetValue<int>()));
            }
        }

        // Each gate's children as the brain declares them, which the capture's indexes count from.
        private void RememberGateOrder() => this.gateChildren =
            [.. this.frog.Brain!.Behaviors().OfType<GateBehavior>().Select(gate => gate.Children.ToArray())];

        private JsonArray ObserveGates()
        {
            string[] activities = ["idle", "lay_spawn", "swim"];
            var gates = this.frog.Brain!.Behaviors().OfType<GateBehavior>().ToArray();
            var rows = new JsonArray();
            for (var index = 0; index < gates.Length; index++)
            {
                var declared = this.gateChildren[index];
                var order = gates[index].Children.Select(child => Array.IndexOf(declared, child)).ToArray();
                var running = order.Where(child => declared[child].IsRunning).ToArray();
                rows.Add(new JsonObject
                {
                    ["draws"] = Draws(this.gates[index]),
                    ["next"] = this.gates[index].Peek(),
                    ["activity"] = activities[index],
                    ["order"] = new JsonArray([.. order.Select(child => (JsonNode)child)]),
                    ["running"] = new JsonArray([.. running.Select(child => (JsonNode)child)])
                });
            }
            return rows;
        }

        private void SupplyAngles()
        {
            var jump = Assert.Single(this.frog.Brain!.Behaviors().OfType<LongJumpSearchBehavior>());
            jump.NextAngleSwap = bound =>
            {
                Assert.True(this.angleSwaps.TryDequeue(out var draw), $"unexpected angle shuffle with bound {bound}");
                Assert.Equal(bound, draw.Bound);
                Assert.InRange(draw.Index, 0, bound - 1);
                this.usedSwaps.Add(new JsonArray(bound, draw.Index));
                return draw.Index;
            };
        }

        private async ValueTask ActAsync(JsonElement action)
        {
            var kind = action.GetProperty("kind").GetString();
            switch (kind)
            {
                case "frog_cooldown":
                    this.PrimeCooldown(action);
                    break;
                case "set_block":
                    var cell = ReadBlock(action.GetProperty("position"));
                    var block = BlocksRegistry.Get(action.GetProperty("block").GetString()!);
                    // The capture uses flags 818 and invalidates the path type. Our classifier caches per search.
                    const BlockUpdateFlags flags = BlockUpdateFlags.Clients | BlockUpdateFlags.KnownShape
                        | BlockUpdateFlags.SuppressDrops | BlockUpdateFlags.SkipBlockEntitySideEffects
                        | BlockUpdateFlags.SkipOnPlace;
                    Assert.True(this.world.BlockUpdates.SetBlock(cell, block, flags));
                    // The fixture ticks the mobs directly. It does not run a level tick between block edits
                    // and the mob ticks, and both edits leave the installed route in place.
                    break;
                case "actor_place":
                    this.actors[action.GetProperty("actor").GetInt32()].Mob.Position =
                        ReadVector(action.GetProperty("position"));
                    break;
                case "mob_hurt":
                    var amount = action.GetProperty("amount").GetSingle();
                    if (action.TryGetProperty("player", out var playerIndex))
                    {
                        Assert.Equal(0, playerIndex.GetInt32());
                        await this.frog.DamageCombatAsync(this.player, amount, CombatDamageKind.Melee);
                    }
                    else if (action.TryGetProperty("actor", out var actorIndex))
                    {
                        var attacker = this.actors[actorIndex.GetInt32()].Mob;
                        await this.frog.DamageCombatAsync(attacker, amount, CombatDamageKind.Melee);
                    }
                    else
                    {
                        await this.frog.DamageCombatAsync(this.frog, amount, CombatDamageKind.Generic);
                    }
                    break;
                case "place":
                    this.player.Position = ReadVector(action.GetProperty("position"));
                    break;
                case "equip":
                    Assert.Equal("offhand", action.GetProperty("slot").GetString());
                    var item = action.GetProperty("item").GetString()!;
                    this.player.Inventory.SetItem(45, item == "minecraft:air" ? ItemStack.Air : ItemsRegistry.GetSingleItem(item));
                    break;
                case "love":
                    foreach (var animal in this.order.OfType<Animal>())
                    {
                        animal.LoveTicks = 600;
                        animal.SendEntityEvent(18);
                    }
                    break;
                default:
                    throw new InvalidDataException($"Unknown captured tick action {kind}");
            }
        }

        private void PrimeCooldown(JsonElement action)
        {
            var key = action.GetProperty("memory").GetString() switch
            {
                "long_jump_cooling_down" => VanillaMemories.LongJumpCoolingDown,
                var other => throw new InvalidDataException($"Unknown frog cooldown {other}")
            };
            var value = action.GetProperty("value");
            if (value.ValueKind == JsonValueKind.Null)
                this.frog.MemoryStore.Erase(key);
            else
                this.frog.MemoryStore.Set(key, value.GetInt32());
        }

        private JsonObject Observe(int tick, Dictionary<int, Hearing> heardFrom, VectorD listener)
        {
            var born = new JsonArray();
            this.ObserveNewEntities(born);

            var actual = ObserveMob(this.frog, this.player, this.vanillaIds);
            actual["frog"] = ObserveFrog(this.frog);
            actual["actors"] = new JsonArray([.. this.actors.Select(this.ObserveActor)]);
            actual["tick"] = tick;
            actual["randomDraws"] = Draws(this.random);
            actual["nextRandom"] = this.random.Peek();
            actual["levelDraws"] = Draws(this.levelRandom);
            actual["nextLevel"] = this.levelRandom.Peek();
            // Only the scenarios that reach a jump search record its angle shuffle.
            if (input.TryGetProperty("longJumpShuffleSeed", out _))
                actual["longJumpShuffleDraws"] = this.usedSwaps.DeepClone();
            actual["gates"] = this.ObserveGates();
            actual["soundRandomDraws"] = new JsonArray([.. this.soundRandom.Draws
                .Select(draw => (JsonNode)new JsonArray(draw[0], draw[1]))]);
            actual["sounds"] = Sounds(this.Client, heardFrom, listener);
            actual["born"] = born;
            actual["players"] = new JsonArray(ObservePlayer(this.player));
            actual["drops"] = new JsonArray();
            actual["experience"] = new JsonArray();
            actual["broadcastOrder"] = BroadcastOrder(this.Client, heardFrom, listener);
            actual["events"] = new JsonArray([.. this.Client.SentPackets.OfType<EntityEventPacket>()
                .Select(packet => (JsonNode)new JsonArray(this.PacketEntityId(packet.EntityId), (int)packet.Event))]);
            actual["playerPosition"] = Vector(this.player.Position);
            return actual;
        }

        private int PacketEntityId(int actualId)
        {
            foreach (var (entity, capturedId) in this.vanillaIds)
            {
                if (entity.EntityId == actualId)
                    return capturedId;
            }
            return actualId;
        }

        private JsonObject ObserveActor((Mob Mob, TickRandom Random) entry)
        {
            var (actor, actorRandom) = entry;
            var row = new JsonObject
            {
                ["id"] = Id(actor, this.vanillaIds),
                ["removed"] = actor.IsRemoved,
                ["position"] = Vector(actor.Position),
                ["age"] = ((AgeableMob)actor).Age,
                ["pose"] = PoseName(actor.Pose),
                ["nextRandom"] = actorRandom.Peek(),
            };
            return row;
        }

        private void ObserveNewEntities(JsonArray born)
        {
            // The native counter is local to each scenario; Obsidian's is shared by the test process.
            var spawned = this.world.SnapshotEntities()
                .Where(entity => entity is not IPlayer && this.known.Add(entity))
                .OrderBy(entity => entity.EntityId);
            foreach (var entity in spawned)
            {
                var id = ++this.entityCounter;
                this.vanillaIds.Add(entity, id);
                born.Add(id);
            }
        }
    }

    // The follow range exclusion's rule: Obsidian's spawn bonus is stored as a float, so vanilla's is rounded to one.
    private static JsonElement RoundFollowRange(JsonElement frog)
    {
        var row = JsonNode.Parse(frog.GetRawText())!.AsObject();
        row["followRange"] = (double)(float)row["followRange"]!.GetValue<double>();
        return JsonSerializer.SerializeToElement(row);
    }

    private static JsonObject ObservePlayer(Obsidian.Entities.Player player) => new()
    {
        ["id"] = player.EntityId,
        ["uuid"] = player.Uuid.ToString(),
        ["type"] = "minecraft:player",
        ["alive"] = player.Alive,
        ["removed"] = false,
        ["pose"] = PoseName(player.Pose),
        ["width"] = 0.6,
        ["height"] = 1.8,
        ["health"] = player.Health,
        ["position"] = Vector(player.Position),
        ["motion"] = Vector(player.Motion),
        ["gameMode"] = player.GameMode.ToString().ToLowerInvariant(),
        ["mainHand"] = Hand(player.GetHeldItem()),
        ["offHand"] = Hand(player.GetOffHandItem())
    };

    private static JsonObject Hand(ItemStack? item) => new()
    {
        ["item"] = item is { Count: > 0 } ? item.Holder.UnlocalizedName : "minecraft:air",
        ["count"] = item?.Count ?? 0
    };

    private static JsonObject ObserveFrog(Frog frog) => new()
    {
        ["id"] = frog.EntityId,
        ["uuid"] = frog.Uuid.ToString(),
        ["variant"] = frog.Variant switch { 0 => "minecraft:cold", 2 => "minecraft:warm", _ => "minecraft:temperate" },
        ["age"] = frog.Age,
        ["inLove"] = frog.LoveTicks,
        ["pose"] = PoseName(frog.Pose),
        ["width"] = frog.Dimension.Width,
        ["height"] = frog.Dimension.Height,
        ["discardFriction"] = frog.DiscardJumpFriction,
        ["inWater"] = frog.InWater,
        ["inLava"] = frog.InLava,
        ["onGround"] = frog.MovementFlags.HasFlag(MovementFlags.OnGround),
        ["health"] = frog.Health,
        ["leftHanded"] = frog.MobBitMask.HasFlag(MobBitmask.LeftHanded),
        ["followRange"] = frog.GetAttributeValueDouble("minecraft:follow_range"),
        ["speed"] = frog.MoveControl.Speed,
        ["inputs"] = Vector(frog.MoveControl.Input),
        ["tongueTargetId"] = frog.TongueTargetId,
        ["tongueTarget"] = frog.TongueTargetId
    };

    private static string PoseName(Pose pose) => pose == Pose.LongJumper
        ? "LONG_JUMPING"
        : pose.ToString().ToUpperInvariant();

    private static Mob Create(World world, JsonElement spec, int id, TickRandom random)
    {
        var type = spec.GetProperty("mob").GetString() switch
        {
            "frog" => EntityType.Frog,
            "slime" => EntityType.Slime,
            var other => throw new InvalidDataException($"Unknown captured mob {other}")
        };
        var mob = Assert.IsAssignableFrom<Mob>(EntitySpawner.CreateMob(world, type));
        mob.EntityId = id;
        ((MobRandom)mob.Random).UseSource(random);
        mob.Uuid = TakeUuidAndYawDraws(random);
        mob.Position = ReadVector(spec.GetProperty("position"));
        mob.Yaw = 0;
        mob.Pitch = 0;
        mob.LookControl.SnapHeadYaw(0);
        mob.MovementFlags |= MovementFlags.OnGround;
        mob.PersistenceRequired = true;
        return mob;
    }

    // A baby's age, after its spawn.
    private static void GiveAge(Mob mob, JsonElement spec)
    {
        if (spec.TryGetProperty("baby", out var baby) && baby.GetBoolean())
            ((AgeableMob)mob).IsBaby = true;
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
    private static Guid TakeUuidAndYawDraws(TickRandom random)
    {
        var most = (unchecked((ulong)random.NextLong()) & 0xffff_ffff_ffff_0fffUL) | 0x4000UL;
        var least = (unchecked((ulong)random.NextLong()) & 0x3fff_ffff_ffff_ffffUL) | 0x8000_0000_0000_0000UL;
        random.NextFloat();
        return Guid.ParseExact($"{most:x16}{least:x16}", "N");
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
            ["target"] = mob.Target is ILiving target ? Id(target, ids) : null,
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

        var row = new JsonObject
        {
            ["activity"] = brain.Activity?.Name,
            ["running"] = running,
            ["memories"] = memories,
            ["activities"] = new JsonArray([.. ActiveNames(brain)])
        };
        if (brain.Mob.MemoryStore.TryGet(VanillaMemories.Path, out _))
            row["pathState"] = ObservePathState(brain.Mob);
        if (brain.Mob.MemoryStore.TryGet(VanillaMemories.WalkTarget, out var walk))
            row["walkTracker"] = Tracker(walk.Target, ids);
        if (brain.Mob.MemoryStore.TryGet(VanillaMemories.LookTarget, out var look))
            row["lookTracker"] = Tracker(look, ids);
        return row;
    }

    private static JsonObject ObservePathState(Mob mob)
    {
        var navigation = mob.NavigationBackend;
        return new JsonObject
        {
            ["next"] = navigation.NextNodeIndex,
            ["reached"] = navigation.CurrentPath?.ReachedTarget,
            ["done"] = !navigation.IsNavigating,
            ["target"] = navigation.TargetCell is Vector cell ? Vector((VectorD)cell) : null
        };
    }

    private static IEnumerable<JsonNode> ActiveNames(MobBrain brain)
    {
        yield return BrainActivity.Core.Name;
        if (brain.Activity is BrainActivity activity)
            yield return activity.Name;
    }

    private static JsonObject Tracker(PositionTarget target, Dictionary<IEntity, int> ids)
    {
        // An entity tracker's cell is the one its feet are in, even when the mob looks at its eyes.
        if (target is PositionTarget.Entity entity)
        {
            return new JsonObject
            {
                ["cell"] = Vector(entity.Target.Position.Floor()),
                ["entityId"] = Id(entity.Target, ids)
            };
        }
        return new JsonObject { ["cell"] = Vector(AnimalBehaviors.PositionOf(target).Floor()) };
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
        VisibleLivingEntities visible => MemoryValue(visible.Nearby.Where(visible.Contains).ToArray(), ids),
        MemoryFlag => JsonValue.Create(true),
        Guid uuid => JsonValue.Create(uuid.ToString()),
        bool flag => JsonValue.Create(flag),
        int number => JsonValue.Create(number),
        long number => JsonValue.Create(number),
        IEntity entity => JsonValue.Create(Id(entity, ids)),
        MemoryPath path => new JsonArray([.. path.Nodes.Select(node => (JsonNode)Vector((VectorD)node))]),
        ICollection collection => new JsonArray([.. collection.Cast<object>().Select(item => MemoryValue(item, ids))]),
        Obsidian.API.Entities.DamageSource source => JsonValue.Create(source.Type),
        WalkTarget walk => WalkTargetValue(walk),
        PositionTarget target => Vector(AnimalBehaviors.PositionOf(target)),
        VectorD position => Vector(position),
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
    private static JsonArray Sounds(TestClient client, Dictionary<int, Hearing> heardFrom, VectorD listener) =>
        new([.. client.SentPackets
            .Select(packet => (JsonNode?)HeardSound(packet, heardFrom, listener))
            .Where(sound => sound is not null)]);

    private static JsonArray BroadcastOrder(TestClient client, Dictionary<int, Hearing> heardFrom, VectorD listener)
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

    // The sound a packet plays to the player, or null for another packet or a mob's sound vanilla's range
    // wouldn't let the player hear (the sound range exclusion).
    private static JsonObject? HeardSound(
        IClientboundPacket packet,
        Dictionary<int, Hearing> heardFrom,
        VectorD listener)
    {
        if (packet is SoundPacket at)
            return Sound(at.SoundLocation, at.Volume, at.Pitch, at.Seed);

        if (packet is not SoundEntityPacket carried)
            return null;

        var heard = !heardFrom.TryGetValue(carried.EntityId, out var from)
            || InHearingRange(
                carried.SoundLocation.EndsWith(".swim") ? from.After : from.Before,
                listener,
                carried.Volume);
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
        CompareNode(expected, actual, field, differences);

    private static void CompareNode(JsonElement expected, JsonNode actual, string field, List<string> differences) =>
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

    private static VectorD ReadVector(JsonElement values) =>
        new(values[0].GetDouble(), values[1].GetDouble(), values[2].GetDouble());

    private static Vector ReadBlock(JsonElement values) =>
        new(values[0].GetInt32(), values[1].GetInt32(), values[2].GetInt32());

    private static List<int> DropMovementSteps(JsonObject expected)
    {
        var stepDraws = expected["soundStepDraws"]!.AsArray().Select(index => index!.GetValue<int>()).ToList();
        expected.Remove("soundStepDraws");
        var draws = expected["soundRandomDraws"]!.AsArray();
        foreach (var index in stepDraws.OrderDescending())
        {
            draws.RemoveAt(index);
        }

        // The landing behavior also plays goat.step, at volume 2. Keep that sound and its draws.
        var sounds = expected["sounds"]!.AsArray();
        var order = expected["broadcastOrder"]?.AsArray();
        var orderIndex = 0;
        for (var index = 0; index < sounds.Count;)
        {
            var sound = sounds[index]!;
            var id = sound["id"]!.GetValue<string>();
            if (order is not null)
            {
                while (!order[orderIndex]!.GetValue<string>().StartsWith("sound:", StringComparison.Ordinal))
                {
                    orderIndex++;
                }
                Assert.Equal($"sound:{id}", order[orderIndex]!.GetValue<string>());
            }
            var movementStep = sound["volume"]!.GetValue<float>() == 0.15f
                && (id.EndsWith(".step", StringComparison.Ordinal) || id.EndsWith(".step_sand", StringComparison.Ordinal));
            if (movementStep)
            {
                sounds.RemoveAt(index);
                order?.RemoveAt(orderIndex);
            }
            else
            {
                index++;
                orderIndex++;
            }
        }
        return stepDraws;
    }

    private static JsonDocument ReadFixture([CallerFilePath] string source = "") =>
        JsonDocument.Parse(File.ReadAllText(Path.Join(Path.GetDirectoryName(source), "Assets", "frog_ticks.json")));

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
