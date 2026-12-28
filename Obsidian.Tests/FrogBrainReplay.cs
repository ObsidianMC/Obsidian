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
using Obsidian.API.Registry.Codecs.Biomes;
using Obsidian.API.Utilities;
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
    private static readonly string[] Matching =
    [
        "spawn_temperate",
        "idle_land_wander_and_croak",
        "tempt_then_panic",
        "tongue_reach_slime",
        "tongue_magma_and_survivor",
        "tongue_unreachable_then_retry",
        "preferred_jump_uses_lily_pad",
        "preferred_jump_exhausts_fallback",
        "feed_mate_and_become_pregnant",
        "shore_water_sensor_and_swim",
        "shore_search_and_lay_spawn",
        "pregnant_reload_then_lay",
        "reload_swimming_panic_cooldown",
        "tadpole_conversion_frog_spawn"
    ];

    private static readonly Exclusion DeadTarget = new("dead target", "docs/known-gaps/axolotls.md");

    // Every mob's save names some shared values differently from vanilla's, or keeps them at their defaults. The
    // replay leaves these keys out of both lists of a saved frog's keys; every other key is compared.
    private static readonly Exclusion SharedSaveKeys = new("save keys every mob shares", "docs/known-gaps/frogs.md");

    private static readonly HashSet<string> SharedKeys =
    [
        "DeathTime", "FallFlying", "HurtTime", "Invulnerable", "current_impulse_context_reset_grace_time",
        "fall_distance", "CustomNameVisible", "FallDistance", "Glowing", "NoAI", "NoGravity", "ObsidianEffects",
        "ObsidianEquipment", "Silent", "TicksFrozen", "obsidian:attachments", "last_hurt_by_mob",
        "last_hurt_by_player", "last_hurt_by_player_memory_time", "ticks_since_last_hurt_by_mob"
    ];

    private static readonly Exclusion FollowRangePrecision = new(
        "follow range beyond a float's precision",
        "docs/known-gaps/frogs.md");

    private const string MaxHealth = "minecraft:generic.max_health";

    private static readonly Guid PlayerUuid = new("00000000-0000-0000-0000-000000000001");

    private readonly record struct Hearing(VectorD Before, VectorD After);

    /// <summary>
    /// A mob the scenario drives, with the randoms the capture gave it. A converted frog's UUID isn't seeded, so the
    /// capture names it by <paramref name="Identity"/> instead.
    /// </summary>
    private sealed record Driven(Mob Mob, TickRandom Random, List<TickRandom> Gates, string? Identity = null)
    {
        // Each gate's children as the brain declares them, which the capture's indexes count from.
        public BrainBehavior[][] GateChildren { get; } =
            [.. GatesOf(Mob).Select(gate => gate.Children.ToArray())];
    }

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
            + $"{FollowRangePrecision.Name} ({FollowRangePrecision.Gap}), {DeadTarget.Name} ({DeadTarget.Gap}), "
            + $"{SharedSaveKeys.Name} ({SharedSaveKeys.Gap})");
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
        private readonly List<Driven> actors = [];
        private readonly JsonArray frogspawn = [];
        private readonly Queue<(int Bound, int Index)> angleSwaps = [];
        private readonly JsonArray usedSwaps = [];
        private int entityCounter = root.GetProperty("entityCounter").GetInt32();
        private Driven observed = null!;
        private JsonObject? reload;
        private Obsidian.Entities.Player player = null!;

        private TestClient Client => Assert.IsType<TestClient>(this.player.Client);

        private Mob Mob => this.observed.Mob;

        private long GateSeed => input.GetProperty("gateSeed").GetInt64();

        public void Spawn()
        {
            PrepareArena(this.world, input);
            this.world.LevelData.GameTime = this.start;
            this.world.GrowthRandom = this.levelRandom;
            var mob = this.SpawnMob(input, root.GetProperty("entityId").GetInt32(), this.random);
            Compare(input.GetProperty("constructionDraws"), Draws(this.random), "constructionDraws", differences);
            this.observed = new Driven(mob, this.random, SeedGates(mob, this.GateSeed));
            this.CompareSpawn();

            var spawnActors = new JsonArray();
            foreach (var spec in input.GetProperty("actors").EnumerateArray())
            {
                var actor = this.SpawnActor(spec);
                this.actors.Add(actor);
                spawnActors.Add(this.ObserveActor(actor));
            }
            CompareNode(RoundFollowRanges(input.GetProperty("spawnActors")), spawnActors, "spawnActors", differences);
            Compare(input.GetProperty("spawnDraws"), Draws(this.levelRandom), "spawnDraws", differences);

            this.entityCounter++;
            this.player = AddPlayer(context, "tick-player", PlayerUuid, root.GetProperty("playerId").GetInt32(),
                input.GetProperty("playerPosition"));
            this.world.SoundSeedRandom = this.soundRandom;
            this.world.GameEventQueued = this.RecordFrogspawn;
        }

        private void CompareSpawn()
        {
            if (this.Mob is Tadpole tadpole)
            {
                tadpole.Age = input.GetProperty("tadpoleAge").GetInt32();
                CompareNode(
                    input.GetProperty("spawnTadpole"),
                    this.ObserveTadpole(tadpole),
                    "spawnTadpole",
                    differences);
                return;
            }

            var frog = (Frog)this.Mob;
            this.SupplyAngles();
            CompareNode(
                RoundFollowRanges(input.GetProperty("spawnFrog")),
                ObserveFrog(frog, this.world),
                "spawnFrog",
                differences);
            CompareNode(
                input.GetProperty("spawnBrain"),
                ObserveBrain(frog.Brain!, this.vanillaIds),
                "spawnBrain",
                differences);
            CompareNode(input.GetProperty("nextSpawnRandom"), this.random.Peek(), "nextSpawnRandom", differences);
            CompareNode(input.GetProperty("nextSpawnLevel"), this.levelRandom.Peek(), "nextSpawnLevel", differences);
        }

        private Driven SpawnActor(JsonElement spec)
        {
            var actorRandom = new TickRandom(spec.GetProperty("seed").GetInt64());
            var actor = this.SpawnMob(spec, spec.GetProperty("id").GetInt32(), actorRandom);
            actor.AiEnabled = !spec.GetProperty("noAi").GetBoolean();
            if (actor is Slime cube)
                SizeCube(cube, spec);
            return new Driven(actor, actorRandom, SeedGates(actor, spec.GetProperty("gateSeed").GetInt64()));
        }

        // The capture sizes a cube after its spawn setup, so the size doesn't depend on the setup's draws.
        private static void SizeCube(Slime cube, JsonElement spec)
        {
            cube.Size = spec.GetProperty("size").GetInt32();
            if (spec.TryGetProperty("maxHealth", out var maxHealth))
                Assert.True(cube.TryUpdateAttribute(MaxHealth, maxHealth.GetSingle()));
            cube.Health = cube.GetAttributeValue(MaxHealth);
        }

        private Mob SpawnMob(JsonElement spec, int id, TickRandom rng)
        {
            this.entityCounter++;
            var mob = Create(this.world, spec, id, rng);
            Place(mob, spec);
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
            var observation = RoundFollowRanges(input.GetProperty("observations")[tick - 1]);
            var expected = JsonNode.Parse(observation.GetRawText())!.AsObject();
            this.StartTick(tick, expected);

            foreach (var action in input.GetProperty("actions").EnumerateArray())
            {
                if (action.GetProperty("tick").GetInt32() != tick)
                    continue;

                await this.ActAsync(action, expected, tick);
            }
            var actionDraws = this.random.Draws.Count;

            var heardFrom = new Dictionary<int, Hearing>();
            var listener = this.player.Position;
            foreach (var mob in this.order.ToArray())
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
            this.frogspawn.Clear();
            this.reload = null;
            foreach (var driven in this.actors.Append(this.observed))
            {
                driven.Random.Draws.Clear();
                foreach (var gate in driven.Gates)
                {
                    gate.Draws.Clear();
                }
            }

            this.world.LevelData.GameTime = this.start + tick;
            this.usedSwaps.Clear();
            this.angleSwaps.Clear();
            foreach (var draw in expected["longJumpShuffleDraws"]?.AsArray() ?? [])
            {
                this.angleSwaps.Enqueue((draw![0]!.GetValue<int>(), draw[1]!.GetValue<int>()));
            }
        }

        private static JsonArray ObserveGates(Driven driven)
        {
            string[] activities = ["idle", "lay_spawn", "swim"];
            var gates = GatesOf(driven.Mob).ToArray();
            var rows = new JsonArray();
            for (var index = 0; index < gates.Length; index++)
            {
                var row = new JsonObject
                {
                    ["draws"] = Draws(driven.Gates[index]),
                    ["next"] = driven.Gates[index].Peek()
                };
                rows.Add(row);

                // The capture records only the random of a tadpole's gate.
                if (driven.Mob is not Frog)
                    continue;

                var declared = driven.GateChildren[index];
                var order = gates[index].Children.Select(child => Array.IndexOf(declared, child)).ToArray();
                var running = order.Where(child => declared[child].IsRunning);
                row["activity"] = activities[index];
                row["order"] = new JsonArray([.. order.Select(child => (JsonNode)child)]);
                row["running"] = new JsonArray([.. running.Select(child => (JsonNode)child)]);
            }
            return rows;
        }

        private void SupplyAngles()
        {
            var jump = Assert.Single(this.Mob.Brain!.Behaviors().OfType<LongJumpSearchBehavior>());
            jump.NextAngleSwap = bound =>
            {
                Assert.True(this.angleSwaps.TryDequeue(out var draw), $"unexpected angle shuffle with bound {bound}");
                Assert.Equal(bound, draw.Bound);
                Assert.InRange(draw.Index, 0, bound - 1);
                this.usedSwaps.Add(new JsonArray(bound, draw.Index));
                return draw.Index;
            };
        }

        private async ValueTask ActAsync(JsonElement action, JsonObject expected, int tick)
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
                    Move(this.ActorOf(action), action);
                    break;
                case "frog_place":
                    Move(this.Mob, action);
                    break;
                case "hit":
                    await this.Mob.DamageCombatAsync(this.player, 1, CombatDamageKind.Melee);
                    break;
                case "equip":
                    this.Equip(action);
                    break;
                case "frog_feed":
                    var fed = action.TryGetProperty("actor", out _) ? this.ActorOf(action) : this.Mob;
                    var hand = action.GetProperty("hand").GetString() switch
                    {
                        "MAIN_HAND" => InteractionHand.MainHand,
                        "OFF_HAND" => InteractionHand.OffHand,
                        var other => throw new InvalidDataException($"Unknown captured hand {other}")
                    };
                    await fed.InteractAsync(this.player, hand);
                    break;
                case "reload":
                    await this.ReloadAsync(expected, tick, pregnant: false);
                    break;
                case "frog_load_pregnant":
                    await this.ReloadAsync(expected, tick, pregnant: true);
                    break;
                default:
                    throw new InvalidDataException($"Unknown captured tick action {kind}");
            }
        }

        private Mob ActorOf(JsonElement action) => this.actors[action.GetProperty("actor").GetInt32()].Mob;

        private static void Move(Mob mob, JsonElement action)
        {
            mob.Position = ReadVector(action.GetProperty("position"));
            if (action.TryGetProperty("resetMotion", out var reset) && reset.GetBoolean())
                mob.Motion = VectorD.Zero;
        }

        private void Equip(JsonElement action)
        {
            const int offHandSlot = 45;
            var slot = action.GetProperty("slot").GetString() switch
            {
                "mainhand" => this.player.CurrentHeldItemSlot,
                "offhand" => offHandSlot,
                var other => throw new InvalidDataException($"Unknown captured slot {other}")
            };
            var item = action.GetProperty("item").GetString()!;
            var stack = item == "minecraft:air" ? ItemStack.Air : ItemsRegistry.GetSingleItem(item);
            this.player.Inventory.SetItem(slot, stack);
        }

        // Replaces the frog with one loaded from its save, which joins the end of the tick order. A pregnant load
        // adds the pregnancy to the save first.
        private async Task ReloadAsync(JsonObject expected, int tick, bool pregnant)
        {
            this.entityCounter++;
            var firstDraw = this.random.Draws.Count;
            var old = this.Mob;
            var saved = Assert.IsType<NbtCompound>(EntityNbt.Save(old));
            if (pregnant)
            {
                var memories = (NbtCompound)((NbtCompound)saved["Brain"])["memories"];
                memories.Add("minecraft:is_pregnant", new NbtCompound { { "value", new NbtCompound() } });
            }
            this.CompareSave(expected, "saved", saved, tick);

            var fresh = Assert.IsType<Frog>(EntitySpawner.Create(EntityType.Frog, this.world));
            ((MobRandom)fresh.Random).UseSource(this.random);
            Assert.Same(fresh, EntityNbt.Restore(fresh, saved));
            fresh.EntityId = old.EntityId;
            var loaded = EntityNbt.Save(fresh)!;
            this.CompareSave(expected, "loaded", loaded, tick);

            await old.RemoveAsync();
            Assert.True(this.world.TrySpawnEntity(fresh));
            this.known.Remove(old);
            this.order.Remove(old);
            this.known.Add(fresh);
            this.order.Add(fresh);
            this.observed = new Driven(fresh, this.random, SeedGates(fresh, this.GateSeed));
            this.SupplyAngles();

            this.reload = new JsonObject
            {
                ["frog"] = ObserveFrog(fresh, this.world),
                ["brain"] = ObserveBrain(fresh.Brain!, this.vanillaIds),
                ["savedKeys"] = SavedKeys(saved),
                ["loadedKeys"] = SavedKeys(loaded),
                ["tickOrder"] = this.TickOrder(),
                ["loadDraws"] = Draws(this.random.Draws.Skip(firstDraw))
            };
            DropSharedSaveKeys(expected);
        }

        // The shared save keys exclusion: leaves them out of vanilla's lists, as SavedKeys leaves them out of ours.
        private static void DropSharedSaveKeys(JsonObject expected)
        {
            if (expected["frogReload"] is not JsonObject captured)
                return;

            foreach (var list in new[] { "savedKeys", "loadedKeys" })
            {
                var kept = captured[list]!.AsArray()
                    .Select(key => key!.GetValue<string>())
                    .Where(key => !SharedKeys.Contains(key))
                    .ToArray();
                captured[list] = new JsonArray([.. kept.Select(key => (JsonNode)key)]);
            }
        }

        private void CompareSave(JsonObject expected, string key, NbtCompound tag, int tick)
        {
            var nativeBrain = ParseSaved(expected[key]!.GetValue<string>());
            CompareNbt(nativeBrain, tag["Brain"], $"tick {tick}.{key}", differences);

            var state = new NbtCompound();
            foreach (var name in new[] { "variant", "Age", "ForcedAge", "AgeLocked", "InLove", "LoveCause" })
            {
                if (tag.TryGetTag(name, out var value))
                    state.Add(name, value);
            }
            var nativeState = ParseSaved(expected[key + "State"]!.GetValue<string>());
            CompareNbt(nativeState, state, $"tick {tick}.{key}State", differences);

            expected.Remove(key);
            expected.Remove(key + "State");
        }

        // The capture saves the frog without its type, which Obsidian's save starts with.
        private static JsonArray SavedKeys(NbtCompound tag) => new([.. tag
            .Select(entry => entry.Key)
            .Where(key => key != "id" && !SharedKeys.Contains(key))
            .Order(StringComparer.Ordinal)
            .Select(key => (JsonNode)key)]);

        private JsonArray TickOrder() => new([.. this.order
            .Where(mob => !mob.IsRemoved)
            .Select(mob => (JsonNode)Id(mob, this.vanillaIds))]);

        // The capture's listener hears frogspawn being placed, and reads its hatch from the chunk's block ticks then.
        private void RecordFrogspawn(MobVibration vibration)
        {
            if (vibration.Kind != MobGameEvent.BlockPlace
                || vibration.AffectedBlock?.RegistryId != BlocksRegistry.Frogspawn.RegistryId)
            {
                return;
            }

            var cell = (Vector)vibration.Position.Floor();
            var chunk = (Chunk)this.world.GetLoadedChunk(cell.X >> 4, cell.Z >> 4)!;
            var hatch = chunk.BlockTicks.Pack().First(tick => tick.Position == cell);
            this.frogspawn.Add(new JsonObject
            {
                ["event"] = vibration.Kind.Identifier(),
                ["source"] = vibration.Source is IEntity source ? Id(source, this.vanillaIds) : null,
                ["block"] = $"Block{{{chunk.GetBlock(cell.X, cell.Y, cell.Z).UnlocalizedName}}}",
                ["position"] = Vector((VectorD)cell),
                ["hatchDelay"] = hatch.Delay
            });
        }

        private void PrimeCooldown(JsonElement action)
        {
            var key = action.GetProperty("memory").GetString() switch
            {
                "long_jump_cooling_down" => VanillaMemories.LongJumpCoolingDown,
                "temptation_cooldown_ticks" => VanillaMemories.TemptationCooldownTicks,
                var other => throw new InvalidDataException($"Unknown frog cooldown {other}")
            };
            var value = action.GetProperty("value");
            if (value.ValueKind == JsonValueKind.Null)
                this.Mob.MemoryStore.Erase(key);
            else
                this.Mob.MemoryStore.Set(key, value.GetInt32());
        }

        private JsonObject Observe(int tick, Dictionary<int, Hearing> heardFrom, VectorD listener)
        {
            var created = this.ObserveNewEntities();

            var actual = ObserveMob(this.Mob, this.player, this.vanillaIds);
            if (this.Mob is Frog frog)
            {
                actual["frog"] = ObserveFrog(frog, this.world);
            }
            else
            {
                // The capture records no brain for the tadpole.
                actual.Remove("brain");
                actual["tadpole"] = this.ObserveTadpole((Tadpole)this.Mob);
            }
            actual["actors"] = new JsonArray([.. this.actors.Select(this.ObserveActor)]);
            actual["tick"] = tick;
            actual["randomDraws"] = Draws(this.random);
            actual["nextRandom"] = this.random.Peek();
            actual["levelDraws"] = Draws(this.levelRandom);
            actual["nextLevel"] = this.levelRandom.Peek();
            // Only the scenarios that reach a jump search record its angle shuffle.
            if (input.TryGetProperty("longJumpShuffleSeed", out _))
                actual["longJumpShuffleDraws"] = this.usedSwaps.DeepClone();
            actual["gates"] = ObserveGates(this.observed);
            actual["soundRandomDraws"] = new JsonArray([.. this.soundRandom.Draws
                .Select(draw => (JsonNode)new JsonArray(draw[0], draw[1]))]);
            actual["sounds"] = Sounds(this.Client, heardFrom, listener);
            actual["born"] = created.Born;
            actual["players"] = new JsonArray(ObservePlayer(this.player));
            actual["drops"] = created.Drops;
            actual["experience"] = created.Experience;
            if (created.Conversion is not null)
                actual["conversion"] = created.Conversion;
            if (input.TryGetProperty("frogspawnListener", out _))
                actual["frogspawn"] = this.frogspawn.DeepClone();
            if (this.reload is not null)
                actual["frogReload"] = this.reload;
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

        private JsonObject ObserveActor(Driven driven)
        {
            var actor = driven.Mob;
            var row = this.ObserveEntity(actor);
            row["randomDraws"] = Draws(driven.Random);
            row["nextRandom"] = driven.Random.Peek();
            if (actor is Slime cube)
            {
                row["size"] = cube.Size;
                row["maxHealth"] = cube.GetAttributeValue(MaxHealth);
            }

            if (actor is Frog other)
            {
                row["frog"] = ObserveFrog(other, this.world);
                row["brain"] = ObserveBrain(other.Brain!, this.vanillaIds);
                row["gates"] = ObserveGates(driven);
                row["frog"]!["id"] = Id(other, this.vanillaIds);
            }

            if (driven.Identity is not null)
            {
                row["uuid"] = driven.Identity;
                row["frog"]!["uuid"] = driven.Identity;
            }
            return row;
        }

        private JsonObject ObserveTadpole(Tadpole tadpole)
        {
            var row = this.ObserveEntity(tadpole);
            row["age"] = tadpole.Age;
            row["ageLocked"] = tadpole.AgeLocked;
            // Vanilla's water flag is false until the first tick checks for water.
            row["inWater"] = tadpole.AiTick > 0 && tadpole.InWater;
            return row;
        }

        private JsonObject ObserveEntity(Mob mob) => new()
        {
            ["id"] = Id(mob, this.vanillaIds),
            ["uuid"] = mob.Uuid.ToString(),
            ["type"] = "minecraft:" + mob.Type.ToString().ToSnakeCase(),
            ["alive"] = mob.Alive && !mob.IsRemoved,
            ["removed"] = mob.IsRemoved,
            ["pose"] = PoseName(mob.Pose),
            ["width"] = mob.Dimension.Width,
            ["height"] = mob.Dimension.Height,
            ["health"] = mob.Health,
            ["position"] = Vector(mob.Position),
            ["motion"] = Vector(mob.Motion)
        };

        private CreatedEntities ObserveNewEntities()
        {
            var created = new CreatedEntities();

            // The native counter is local to each scenario; Obsidian's is shared by the test process.
            var spawned = this.world.SnapshotEntities()
                .Where(entity => entity is not IPlayer && this.known.Add(entity))
                .OrderBy(entity => entity.EntityId);
            foreach (var entity in spawned)
            {
                var id = ++this.entityCounter;
                this.vanillaIds.Add(entity, id);
                if (entity is Mob child)
                {
                    created.Born.Add(id);
                    this.AdoptChild(child, id, created);
                }
                else if (entity is ItemEntity item)
                {
                    var drop = Hand(item.Item);
                    drop["id"] = id;
                    drop["position"] = Vector(item.Position);
                    created.Drops.Add(drop);
                }
                else if (entity is ExperienceOrb orb)
                {
                    created.Experience.Add(new JsonObject
                    {
                        ["id"] = id,
                        ["value"] = orb.Value,
                        ["position"] = Vector(orb.Position)
                    });
                }
            }
            return created;
        }

        // The capture seeds a new mob's random, brain and gates once it has joined the level, then ticks it last.
        private void AdoptChild(Mob child, int id, CreatedEntities created)
        {
            // A birth vanilla didn't have is a difference in the born row; the capture has no seeds for it.
            if (!input.TryGetProperty("childSeed", out var seed))
                return;

            var childRandom = new TickRandom(seed.GetInt64());
            ((MobRandom)child.Random).UseSource(childRandom);
            var identity = default(string);
            if (child is Frog converted)
            {
                RebuildBrain(converted);
                identity = $"conversion:{id}";
            }

            var gates = SeedGates(child, input.GetProperty("childGateSeed").GetInt64());
            this.actors.Add(new Driven(child, childRandom, gates, identity));
            this.order.Add(child);
            if (identity is null)
                return;

            created.Conversion = new JsonObject
            {
                ["fromId"] = Id(this.Mob, this.vanillaIds),
                ["toId"] = id,
                ["fromUuid"] = this.Mob.Uuid.ToString(),
                ["toUuid"] = identity,
                ["uuidTransferred"] = this.Mob.Uuid == child.Uuid,
                ["firstTickPending"] = child.AiTick == 0,
                ["persistent"] = child.PersistenceRequired,
                ["nextTickOrder"] = this.TickOrder()
            };
        }

        // The conversion's spawn setup set the jump cooldown before the capture reseeded the sensors.
        private static void RebuildBrain(Frog child)
        {
            var oldMemories = child.MemoryStore;
            child.MemoryStore = new MobMemories(child);
            child.Brain = FrogAi.CreateBrain(child);
            if (oldMemories.TryGet(VanillaMemories.LongJumpCoolingDown, out var jump))
                child.MemoryStore.Set(VanillaMemories.LongJumpCoolingDown, jump);
        }
    }

    // The rows of the entities a tick added to the level.
    private sealed class CreatedEntities
    {
        public JsonArray Born { get; } = [];

        public JsonArray Drops { get; } = [];

        public JsonArray Experience { get; } = [];

        public JsonObject? Conversion { get; set; }
    }

    // The follow range exclusion's rule: Obsidian's spawn bonus is stored as a float, so vanilla's is rounded to one,
    // in every frog the row holds.
    private static JsonElement RoundFollowRanges(JsonElement row)
    {
        var rounded = JsonNode.Parse(row.GetRawText())!;
        RoundFollowRanges(rounded);
        return JsonSerializer.SerializeToElement(rounded);
    }

    private static void RoundFollowRanges(JsonNode? node)
    {
        if (node is JsonArray items)
        {
            foreach (var item in items)
            {
                RoundFollowRanges(item);
            }
        }

        if (node is not JsonObject row)
            return;

        if (row["followRange"] is JsonValue range)
            row["followRange"] = (double)(float)range.GetValue<double>();

        foreach (var (_, value) in row)
        {
            RoundFollowRanges(value);
        }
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

    private static JsonObject ObserveFrog(Frog frog, World world) => new()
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
        ["inWater"] = frog.TouchingWater,
        ["inLava"] = frog.InLava,
        ["onGround"] = frog.MovementFlags.HasFlag(MovementFlags.OnGround),
        ["health"] = frog.Health,
        ["leftHanded"] = frog.MobBitMask.HasFlag(MobBitmask.LeftHanded),
        ["followRange"] = frog.GetAttributeValueDouble("minecraft:follow_range"),
        ["speed"] = frog.MoveControl.Speed,
        ["inputs"] = Vector(frog.MoveControl.Input),
        ["tongueTargetId"] = frog.TongueTargetId,
        ["tongueTarget"] = ResolveTongueTarget(frog, world)
    };

    // Vanilla's Frog.getTongueTarget: the ID's living entity, or none once it has left the level.
    private static int? ResolveTongueTarget(Frog frog, World world) => world.SnapshotEntities()
        .FirstOrDefault(entity => entity.EntityId == frog.TongueTargetId && entity is ILiving)
        ?.EntityId;

    private static string PoseName(Pose pose) => pose == Pose.LongJumper
        ? "LONG_JUMPING"
        : pose.ToString().ToSnakeCase().ToUpperInvariant();

    private static Mob Create(World world, JsonElement spec, int id, TickRandom random)
    {
        var type = spec.GetProperty("mob").GetString() switch
        {
            "frog" => EntityType.Frog,
            "slime" => EntityType.Slime,
            "magma_cube" => EntityType.MagmaCube,
            "tadpole" => EntityType.Tadpole,
            var other => throw new InvalidDataException($"Unknown captured mob {other}")
        };
        var mob = Assert.IsAssignableFrom<Mob>(EntitySpawner.CreateMob(world, type));
        mob.EntityId = id;
        ((MobRandom)mob.Random).UseSource(random);
        mob.Uuid = TakeUuidAndYawDraws(random);
        return mob;
    }

    // Where the capture puts a mob it has made, before its spawn setup.
    private static void Place(Mob mob, JsonElement spec)
    {
        mob.Position = ReadVector(spec.GetProperty("position"));
        mob.Yaw = 0;
        mob.Pitch = 0;
        mob.LookControl.SnapHeadYaw(0);
        mob.MovementFlags |= MovementFlags.OnGround;
        mob.PersistenceRequired = true;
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
        foreach (var gate in GatesOf(mob))
        {
            var gateRandom = new TickRandom(seed + randoms.Count);
            gate.Random = gateRandom;
            randoms.Add(gateRandom);
        }
        return randoms;
    }

    private static IEnumerable<GateBehavior> GatesOf(Mob mob) =>
        mob.Brain is MobBrain brain ? brain.Behaviors().OfType<GateBehavior>() : [];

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

        if (input.TryGetProperty("arenaBiome", out var biomeName))
        {
            Assert.True(CodecRegistry.TryGetBiome(biomeName.GetString()!, out var biome));
            FillBiome(world, biome!);
        }

        // Single sandstone blocks, before the fills as the capture places them.
        if (input.TryGetProperty("blocks", out var blocks))
        {
            foreach (var at in blocks.EnumerateArray())
            {
                var cell = ReadBlock(at);
                world.GetLoadedChunk(cell.X >> 4, cell.Z >> 4)!.SetBlock(cell, BlocksRegistry.Sandstone);
            }
        }

        if (input.TryGetProperty("fills", out var fills))
        {
            foreach (var fill in fills.EnumerateArray())
            {
                Fill(world, fill);
            }
        }

        // Sky light as vanilla's engine leaves it straight down a column: full until a block absorbs some, as water
        // does by one level a block.
        for (var x = -24; x <= 24; x++)
        {
            for (var z = -24; z <= 24; z++)
            {
                var chunk = world.GetLoadedChunk(x >> 4, z >> 4)!;
                var light = 15;
                for (var y = 90; y >= 56; y--)
                {
                    light = Math.Max(0, light - chunk.GetBlock(x, y, z).LightBlock());
                    chunk.SetLightLevel(x, y, z, LightType.Sky, light);
                }
            }
        }

        world.DayTime = 18000;
        world.LevelData.Difficulty = Difficulty.Easy;
    }

    // Sets the biome of the arena's chunks, over the heights a scenario uses. Biomes are stored per 4-block cube.
    private static void FillBiome(World world, BiomeCodec biome)
    {
        for (var x = -32; x < 48; x += 4)
        {
            for (var z = -32; z < 48; z += 4)
            {
                var chunk = world.GetLoadedChunk(x >> 4, z >> 4)!;
                for (var y = 56; y <= 90; y += 4)
                {
                    chunk.SetBiome(x, y, z, biome);
                }
            }
        }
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
            // The dead target exclusion: vanilla's getTarget gives no target that died.
            ["target"] = mob.Target is ILiving { Health: > 0 } target ? Id(target, ids) : null,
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

        foreach (var behavior in brain.Behaviors().Where(behavior => behavior.IsRunning))
        {
            switch (behavior)
            {
                case AnimalPanicBehavior panic:
                    row["panicDeadline"] = panic.EndTime;
                    break;
                case AnimalMakeLoveBehavior love:
                    row["mateDeadline"] = love.SpawnChildAt;
                    break;
                case ShootTongueBehavior tongue:
                    row["tongue"] = ObserveTongue(tongue);
                    break;
                case FrogJumpSearchBehavior jump:
                    row["longJump"] = ObserveJumpSearch(jump);
                    break;
            }
        }
        return row;
    }

    private static JsonObject ObserveTongue(ShootTongueBehavior tongue)
    {
        var (phase, walkRefresh, phaseTicks) = tongue.State;
        return new JsonObject
        {
            ["state"] = phase switch
            {
                ShootTongueBehavior.Phase.Chasing => "MOVE_TO_TARGET",
                ShootTongueBehavior.Phase.Catching => "CATCH_ANIMATION",
                ShootTongueBehavior.Phase.Eating => "EAT_ANIMATION",
                _ => "DONE"
            },
            ["pathCounter"] = walkRefresh,
            ["eatTimer"] = phaseTicks
        };
    }

    private static JsonObject ObserveJumpSearch(FrogJumpSearchBehavior jump)
    {
        var row = new JsonObject
        {
            ["prefersSupport"] = jump.Prefers,
            ["rawRemaining"] = jump.CandidateCount,
            ["deferredRemaining"] = jump.Deferred.Count,
            ["tries"] = jump.Attempts
        };
        if (jump.Deferred.Count > 0)
            row["firstDeferred"] = Vector((VectorD)jump.Deferred.First());

        // Vanilla keeps the time it chose the launch, 40 ticks before it jumps.
        if (jump.Launch is VectorD launch)
        {
            row["chosenVector"] = Vector(launch);
            row["prepareStart"] = jump.LaunchAt - 40;
        }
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

        // Vanilla's water and pregnancy memories hold a unit, which the capture writes as an empty object.
        var isUnit = key == VanillaMemories.IsInWater || key == VanillaMemories.IsPregnant;
        return new JsonObject
        {
            ["value"] = isUnit ? new JsonObject() : MemoryValue(value, ids),
            ["ttl"] = memories.GetTimeToLive(key)
        };
    }

    // The capture's value forms: entities by vanilla id, collections as their elements' forms in order, paths as
    // their nodes' blocks, damage by type, positions as coordinates, and a walk target's with its speed and
    // close-enough distance.
    private static JsonNode MemoryValue(object value, Dictionary<IEntity, int> ids) => value switch
    {
        // Vanilla's snapshot holds everything nearby and checks sight only when asked, so the row lists it unchecked.
        VisibleLivingEntities visible => MemoryValue(visible.Nearby.ToArray(), ids),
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

    private static JsonArray Draws(TickRandom random) => Draws(random.Draws);

    private static JsonArray Draws(IEnumerable<(int Bits, int Value)> draws) =>
        new([.. draws.Select(draw => (JsonNode)new JsonArray(draw.Bits, draw.Value))]);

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
        NbtArray<int> values => string.Join(',', values.GetArray()),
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
