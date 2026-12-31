#nullable enable

using System.Collections.Generic;
using System.Collections;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Text.Json;
using System.Threading.Tasks;
using System;
using Obsidian.API.AI;
using Obsidian.API.BlockStates.Builders;
using Obsidian.API.Blocks;
using Obsidian.API.ChunkData;
using Obsidian.API.Entities;
using Obsidian.API.Inventory.DataComponents;
using Obsidian.API.Inventory;
using Obsidian.API.Loot;
using Obsidian.API.Registries;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.API;
using Obsidian.Entities.AI.Brain;
using Obsidian.Entities.AI;
using Obsidian.Entities.Factories;
using Obsidian.Entities;
using Obsidian.Nbt.Interfaces;
using Obsidian.Nbt;
using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.Registries;
using Obsidian.Tests.Fakes;
using Obsidian.API.Utilities;
using Obsidian.WorldData;
using Xunit.Abstractions;
using Xunit;

namespace Obsidian.Tests;

/// <summary>Replays the native sniffer captures through the server's spawn, tick and persistence paths.</summary>
public sealed partial class SnifferBrainReplay(ITestOutputHelper output)
{
    private sealed record Exclusion(string Name, string Reason);

    private const string DigLoot = "minecraft:gameplay/sniffer_digging";

    // How far the capture's game event listener hears, in blocks.
    private const int GameEventRange = 24;

    // How far a tick's loot draws are followed; a dig draws one.
    private const int MaxLootDraws = 16;

    // What the replay skips or can't tell apart, and why.
    private static readonly Exclusion[] Exclusions =
    [
        new(
            "movement step sounds",
            "docs/known-gaps/mob-step-sounds.md; heard steps are dropped by volume and id, not matched to the draws "
            + "soundStepDraws skips, so another sound of that shape would be dropped too"),
        new(
            "mob sound range",
            "docs/known-gaps/camels.md; measured from where the mob stood before its tick, or after it for a swim, "
            + "so a sound made elsewhere in the tick can be clipped wrongly"),
        new(
            "game event delivery",
            "events are seen as they're queued, within the capture listener's range; whether a listener gets them "
            + "isn't seen"),
        new(
            "contact pass checks",
            "the replay calls the contact pass itself for every actor, so the level's ticking-range and grid checks "
            + "before it aren't exercised"),
        new(
            "lead construction",
            "the replay draws the UUID and starting yaw itself and sets the grounded and persistent flags, as the goat "
            + "replay does, so constructedSniffer and constructedBrain don't check that work"),
        new(
            "drop UUID draws",
            "the replay takes the two UUID draws of an item's or orb's constructor itself"),
        new(
            "entity ids",
            "normalised to the fixture's counter, so a gap in the server's own ids doesn't show"),
        new(
            "entities gone within their tick",
            "drops, experience and born are read after the tick, as the capture reads them"),
        new(
            "meleePathDelay, stillTimeout",
            "always null: they belong to melee goals and happy ghasts, and a sniffer has neither"),
        new(
            "playerSeed, spawn, indentedLevels, inlineShortValues",
            "not read: the player never ticks, and the rest describe the capture and its file"),
    ];

    private static readonly Guid PlayerUuid = new("00000000-0000-0000-0000-000000000001");

    private readonly record struct Hearing(VectorD Before, VectorD After);

    // The memories each row records, in the capture's order.
    private static readonly MemoryKey[] Observed =
    [
        VanillaMemories.Mobs,
        VanillaMemories.VisibleMobs,
        VanillaMemories.NearestPlayers,
        VanillaMemories.NearestVisiblePlayer,
        VanillaMemories.NearestVisibleTargetablePlayer,
        VanillaMemories.NearestVisibleTargetablePlayers,
        VanillaMemories.HurtBy,
        VanillaMemories.HurtByEntity,
        VanillaMemories.TemptingPlayer,
        VanillaMemories.TemptationCooldownTicks,
        VanillaMemories.WalkTarget,
        VanillaMemories.LookTarget,
        VanillaMemories.Path,
        VanillaMemories.CantReachWalkTargetSince,
        VanillaMemories.BreedTarget,
        VanillaMemories.IsPanicking,
        VanillaMemories.SnifferDigging,
        VanillaMemories.SnifferHappy,
        VanillaMemories.SniffCooldown,
        VanillaMemories.SnifferSniffingTarget,
        VanillaMemories.SnifferExploredPositions,
    ];

    [Fact]
    public async Task ReplaysCapturedVanillaSnifferTicks()
    {
        using var fixture = ReadFixture();
        var root = fixture.RootElement;
        Assert.Equal("26.3", root.GetProperty("version").GetString());
        Assert.Matches("^[0-9A-Fa-f]{64}$", root.GetProperty("jarSha256").GetString()!);
        var scenarios = root.GetProperty("worldMobScenarios").EnumerateArray().ToArray();
        Assert.NotEmpty(scenarios);

        var differing = new List<string>();
        foreach (var scenario in scenarios)
        {
            var name = scenario.GetProperty("name").GetString()!;
            var differences = await this.ReplayAsync(root, scenario);
            if (differences.Count == 0)
            {
                output.WriteLine($"MATCH {name}");
                continue;
            }

            output.WriteLine($"DIFF {name} {differences[0]}");
            foreach (var difference in differences.Skip(1).Take(5))
            {
                output.WriteLine($"    {difference}");
            }

            differing.Add($"{name} ({differences[0]})");
        }

        foreach (var exclusion in Exclusions)
        {
            output.WriteLine($"Excluded: {exclusion.Name} ({exclusion.Reason})");
        }

        Assert.True(differing.Count == 0, $"Scenarios differing from vanilla: {string.Join("; ", differing)}");
    }

    private async Task<List<string>> ReplayAsync(JsonElement root, JsonElement scenario)
    {
        var differences = new List<string>();
        ScenarioRun? run = null;
        try
        {
            await using var context = TestServerFactory.CreateServer($"sniffer-ticks-{Guid.NewGuid():N}");
            run = new ScenarioRun(context, root, scenario, differences);
            run.Spawn();

            var ticks = scenario.GetProperty("ticks").GetInt32();
            Assert.Equal(ticks, scenario.GetProperty("observations").GetArrayLength());

            // Later ticks follow from the first that differs, so the replay stops there.
            for (var tick = 1; tick <= ticks && differences.Count == 0; tick++)
            {
                await run.TickAsync(tick);
            }
        }
        catch (Exception exception)
        {
            var phase = run?.Phase ?? "setup";
            differences.Add($"stopped at {phase} by {exception.GetType().Name}: {exception.Message}");
            output.WriteLine(exception.ToString());
        }

        return differences;
    }

    // An actor with its random and gates.
    private sealed record Actor(Mob Mob, TickRandom Random)
    {
        public List<Gate> Gates { get; set; } = [];

        public JsonArray ConstructionDraws { get; set; } = [];
    }

    // A gate, its random and its children in the order the brain declared them.
    private sealed record Gate(GateBehavior Behavior, TickRandom Random, string Activity, BrainBehavior[] Declared);

    private sealed class ScenarioRun(
        RealServerContext context,
        JsonElement root,
        JsonElement input,
        List<string> differences)
    {
        private readonly World world = context.World;
        private readonly long start = root.GetProperty("startGameTime").GetInt64();
        private readonly TickRandom levelRandom = new(input.GetProperty("levelSeed").GetInt64());
        private readonly SoundRandom soundRandom = new(root.GetProperty("soundSeed").GetInt64());
        private readonly Dictionary<IEntity, int> vanillaIds = new(ReferenceEqualityComparer.Instance);
        private readonly HashSet<IEntity> known = new(ReferenceEqualityComparer.Instance);
        private readonly List<Actor> actors = [];

        // The lead ticks first, then the actors. A reload takes the old lead out and adds the new one at the end.
        private readonly List<Actor> tickOrder = [];
        private readonly Dictionary<Entity, TickRandom> dropRandoms = new(ReferenceEqualityComparer.Instance);

        // Each game event of the tick the capture's listener hears, with how many packets the player had been sent
        // before it.
        private readonly List<(int PacketsBefore, MobVibration Event)> gameEvents = [];
        private readonly JsonArray feeding = [];
        private int entityCounter = root.GetProperty("entityCounter").GetInt32();
        private int dropsCreated;

        // Where the dig loot sequence was at the end of the last row.
        private Seed128Bit lootState;
        private Actor lead = null!;
        private Obsidian.Entities.Player player = null!;

        /// <summary>What the replay is doing, for the message of a scenario that stops there.</summary>
        public string Phase { get; private set; } = "spawn";

        private TestClient Client => Assert.IsType<TestClient>(this.player.Client);

        private Sniffer Sniffer => (Sniffer)this.lead.Mob;

        private XoroshiroRandomSource LootSequence =>
            Assert.IsType<XoroshiroRandomSource>(BlockLoot.SequencesFor(this.world).Get(DigLoot));

        public void Spawn()
        {
            PrepareArena(this.world, input);
            this.world.LevelData.GameTime = this.start;
            this.world.GrowthRandom = this.levelRandom;
            BlockLoot.UseSequences(
                this.world,
                new RandomSequences(input.GetProperty("lootWorldSeed").GetInt64()));

            this.lead = this.SpawnMob(input, root.GetProperty("entityId").GetInt32(), compareConstruction: true);
            this.tickOrder.Add(this.lead);
            this.CompareLead();

            if (input.TryGetProperty("actors", out var specs))
            {
                foreach (var spec in specs.EnumerateArray())
                {
                    var actor = this.SpawnMob(spec, spec.GetProperty("id").GetInt32(), compareConstruction: false);
                    this.actors.Add(actor);
                    this.tickOrder.Add(actor);
                }
            }

            Compare(input.GetProperty("spawnDraws"), Draws(this.levelRandom), "spawnDraws", differences);
            this.CompareSpawn("spawnActors", new JsonArray([.. this.actors.Select(this.ObserveSpawnedActor)]));

            this.entityCounter++;
            this.player = AddPlayer(
                context,
                "tick-player",
                PlayerUuid,
                root.GetProperty("playerId").GetInt32(),
                input.GetProperty("playerPosition"));
            this.world.SoundSeedRandom = this.soundRandom;
            this.world.GameEventQueued = this.HearGameEvent;
        }

        // The capture's listener stands at the scenario's position and hears sniffers alone. Vanilla measures a
        // listener's range between blocks, its edge included.
        private void HearGameEvent(MobVibration vibration)
        {
            if (vibration.Source is not Obsidian.Entities.Sniffer)
                return;

            // The capture reads the listener's block as whole numbers, which drops a fraction toward zero.
            var at = input.TryGetProperty("snifferEventPosition", out var named)
                ? named
                : input.GetProperty("position");
            var listener = new VectorD(Math.Truncate(at[0].GetDouble()), Math.Truncate(at[1].GetDouble()),
                Math.Truncate(at[2].GetDouble()));
            var distance = vibration.Position.Floor() - listener;
            if (distance.MagnitudeSquared() > GameEventRange * GameEventRange)
                return;

            this.gameEvents.Add((this.Client.SentPackets.Count(), vibration));
        }

        public async Task TickAsync(int tick)
        {
            this.Phase = $"tick {tick} start";
            var expected = JsonNode.Parse(input.GetProperty("observations")[tick - 1].GetRawText())!.AsObject();
            this.StartTick(tick, expected);

            foreach (var action in input.GetProperty("actions").EnumerateArray())
            {
                if (action.GetProperty("tick").GetInt32() != tick)
                    continue;

                var kind = action.GetProperty("kind").GetString();
                this.Phase = $"tick {tick} action {kind}";
                if (kind == "reload")
                    await this.ReloadAsync(expected, tick);
                else
                    await this.ActAsync(action);
            }

            var actionDraws = this.lead.Random.Draws.Count;

            this.Phase = $"tick {tick} mob ticks";
            var listener = this.player.Position;
            var heardFrom = await this.TickMobsAsync();
            this.soundRandom.FinishTick();

            this.Phase = $"tick {tick} observation";
            var actual = this.Observe(tick, heardFrom, listener);
            actual["actionDraws"] = actionDraws;
            this.ObserveLoot(actual);
            CompareNode(JsonSerializer.SerializeToElement(expected), actual, $"tick {tick}", differences);
        }

        // Ticks the mobs in order, and returns where each was before and after. The capture seeds only the items and
        // experience orbs made in this loop; what an action makes before it keeps the level's own random.
        private async Task<Dictionary<int, Hearing>> TickMobsAsync()
        {
            var levelSource = this.world.CreateEntityRandom;
            this.world.CreateEntityRandom = entity => entity is ItemEntity or ExperienceOrb
                ? this.CreateDropRandom(entity)
                : levelSource(entity);

            var heardFrom = new Dictionary<int, Hearing>();
            foreach (var mob in this.tickOrder.Select(actor => actor.Mob).ToArray())
            {
                var before = mob.Position;
                if (!mob.IsRemoved)
                {
                    // The level runs the contact pass straight after each entity's tick.
                    await mob.TickAsync();
                    await this.world.EntityContacts.TouchAsync(mob);
                }

                heardFrom[mob.EntityId] = new Hearing(before, mob.Position);
            }

            this.world.CreateEntityRandom = levelSource;
            return heardFrom;
        }

        private Actor SpawnMob(JsonElement spec, int id, bool compareConstruction)
        {
            this.entityCounter++;
            var type = spec.GetProperty("mob").GetString() switch
            {
                "sniffer" => EntityType.Sniffer,
                "pig" => EntityType.Pig,
                var other => throw new InvalidDataException($"Unknown captured mob {other}")
            };

            var mob = Assert.IsAssignableFrom<Mob>(EntitySpawner.CreateMob(this.world, type));
            var actor = new Actor(mob, new TickRandom(spec.GetProperty("seed").GetInt64()));
            mob.EntityId = id;
            ((MobRandom)mob.Random).UseSource(actor.Random);
            mob.Uuid = TakeUuidAndYawDraws(actor.Random);
            mob.Position = ReadVector(spec.GetProperty("position"));
            mob.Yaw = 0;
            mob.Pitch = 0;
            mob.LookControl.SnapHeadYaw(0);
            mob.MovementFlags |= MovementFlags.OnGround;
            mob.PersistenceRequired = true;

            mob.InitializeAi(finalizeSpawn: false);
            actor.ConstructionDraws = Draws(actor.Random);
            if (compareConstruction)
            {
                this.CompareSpawn("constructionDraws", actor.ConstructionDraws.DeepClone());
                this.CompareSpawn("constructedSniffer", ObserveSniffer((Sniffer)mob, this.vanillaIds));
                this.CompareSpawn("constructedBrain", ObserveBrain(mob.Brain!, this.vanillaIds));
            }

            mob.FinalizeBareSpawn(this.world, this.levelRandom);
            if (spec.TryGetProperty("baby", out var baby) && baby.GetBoolean())
                ((AgeableMob)mob).IsBaby = true;
            mob.AiEnabled = !spec.TryGetProperty("noAi", out var noAi) || !noAi.GetBoolean();
            Assert.True(this.world.TrySpawnEntity(mob));
            this.known.Add(mob);
            actor.Gates = SeedGates(mob, spec.GetProperty("gateSeed").GetInt64());
            return actor;
        }

        private void CompareLead()
        {
            this.CompareSpawn("spawnSniffer", ObserveSniffer(this.Sniffer, this.vanillaIds));
            this.CompareSpawn("spawnBrain", ObserveBrain(this.Sniffer.Brain!, this.vanillaIds));
            this.CompareSpawn("nextSpawnRandom", this.lead.Random.Peek());
            this.CompareSpawn("nextSpawnLevel", this.levelRandom.Peek());

            this.lootState = this.LootSequence.State;
            this.CompareSpawn("initialLootState", StateWords(this.lootState));
        }

        private void CompareSpawn(string field, JsonNode actual) =>
            CompareNode(input.GetProperty(field), actual, $"spawn {field}", differences);

        private void StartTick(int tick, JsonObject expected)
        {
            foreach (var actor in this.tickOrder)
            {
                actor.Random.Draws.Clear();
                foreach (var gate in actor.Gates)
                {
                    gate.Random.Draws.Clear();
                }
            }

            this.levelRandom.Draws.Clear();
            this.soundRandom.StartTick(DropMovementSteps(expected));
            this.Client.ClearPackets();
            this.gameEvents.Clear();
            this.feeding.Clear();
            this.world.LevelData.GameTime = this.start + tick;
        }

        private async ValueTask ActAsync(JsonElement action)
        {
            var kind = action.GetProperty("kind").GetString();

            switch (kind)
            {
                case "set_block":
                    // The capture's flags, 818.
                    const BlockUpdateFlags flags = BlockUpdateFlags.Clients | BlockUpdateFlags.KnownShape
                        | BlockUpdateFlags.SuppressDrops | BlockUpdateFlags.SkipBlockEntitySideEffects
                        | BlockUpdateFlags.SkipOnPlace;
                    var block = BlocksRegistry.Get(action.GetProperty("block").GetString()!);
                    this.world.BlockUpdates.SetBlock(ReadBlock(action.GetProperty("position")), block, flags);
                    break;

                case "hit":
                    await this.Sniffer.DamageCombatAsync(this.player, 1, CombatDamageKind.Melee);
                    break;
                case "place":
                    this.player.Position = ReadVector(action.GetProperty("position"));
                    break;

                case "equip":
                    Assert.Equal("mainhand", action.GetProperty("slot").GetString());
                    var item = ItemsRegistry.Get(action.GetProperty("item").GetString()!);
                    var stack = new ItemStack(item, action.GetProperty("count").GetInt32());
                    this.player.Inventory.SetItem(this.player.CurrentHeldItemSlot, stack);
                    break;
                case "empty_hand":
                    this.player.Inventory.SetItem(this.player.CurrentHeldItemSlot, null);
                    break;

                case "sniffer_explored":
                    this.Explore(action.GetProperty("positions"));
                    break;
                case "sniffer_cooldown":
                    Assert.True(this.Sniffer.MemoryStore.Has(VanillaMemories.SniffCooldown));
                    this.Sniffer.MemoryStore.Set(
                        VanillaMemories.SniffCooldown,
                        MemoryFlag.Value,
                        action.GetProperty("ttl").GetInt64());
                    break;

                case "sniffer_feed":
                    await this.FeedAsync(action);
                    break;
                case "sniffer_ride":
                    var vehicle = this.actors[action.GetProperty("actor").GetInt32()].Mob;
                    Assert.True(this.Sniffer.StartRiding(vehicle));
                    break;
                case "sniffer_dismount":
                    this.Sniffer.StopRiding();
                    break;

                case "sniffer_leash":
                    this.Sniffer.LeashTo(this.player);
                    break;
                case "sniffer_unleash":
                    this.Sniffer.DropLeash(dropItem: false);
                    break;
                default:
                    throw new InvalidDataException($"Unknown captured tick action {kind}");
            }
        }

        private void Explore(JsonElement positions)
        {
            GlobalPos[] sites =
            [
                .. positions.EnumerateArray().Select(position => new GlobalPos
                {
                    Dimension = this.world.DimensionName,
                    Pos = ReadBlock(position)
                })
            ];
            this.Sniffer.MemoryStore.Set(VanillaMemories.SnifferExploredPositions, sites);
        }

        private async ValueTask FeedAsync(JsonElement action)
        {
            var target = action.TryGetProperty("actor", out var actor)
                ? this.actors[actor.GetInt32()].Mob
                : this.Sniffer;
            var before = this.player.GetHeldItem()?.Count ?? 0;

            // The capture calls the mob's interaction itself, without the click's reach check.
            var consumed = await ((Animal)target).FeedInReachAsync(this.player, InteractionHand.MainHand);
            this.feeding.Add(new JsonObject
            {
                ["target"] = Id(target, this.vanillaIds),
                ["before"] = before,
                ["consumedAction"] = consumed,
                ["after"] = this.player.GetHeldItem()?.Count ?? 0
            });
        }

        private async Task ReloadAsync(JsonObject expected, int tick)
        {
            this.entityCounter++;
            var old = this.Sniffer;
            var saved = Assert.IsType<NbtCompound>(EntityNbt.Save(old));
            this.CompareSave(expected, "saved", saved, tick);

            var fresh = Assert.IsType<Sniffer>(EntitySpawner.Create(EntityType.Sniffer, this.world));
            var draws = this.lead.Random.Draws.Count;
            ((MobRandom)fresh.Random).UseSource(this.lead.Random);
            Assert.Same(fresh, EntityNbt.Restore(fresh, saved));
            fresh.EntityId = old.EntityId;
            this.CompareSave(expected, "loaded", EntityNbt.Save(fresh)!, tick);

            await old.RemoveAsync();
            Assert.True(this.world.TrySpawnEntity(fresh));
            this.known.Remove(old);
            this.known.Add(fresh);

            this.tickOrder.Remove(this.lead);
            this.lead = new Actor(fresh, this.lead.Random)
            {
                Gates = SeedGates(fresh, input.GetProperty("gateSeed").GetInt64())
            };

            this.tickOrder.Add(this.lead);

            var order = this.tickOrder.Select(actor => (JsonNode)Id(actor.Mob, this.vanillaIds));
            var loadDraws = Draws(this.lead.Random)
                .Skip(draws)
                .Select(draw => draw!.DeepClone());
            var reload = new JsonObject
            {
                ["sniffer"] = ObserveSniffer(fresh, this.vanillaIds),
                ["brain"] = ObserveBrain(fresh.Brain!, this.vanillaIds),
                ["tickOrder"] = new JsonArray([.. order]),
                ["loadDraws"] = new JsonArray([.. loadDraws])
            };

            CompareNode(
                JsonSerializer.SerializeToElement(expected["snifferReload"]),
                reload,
                $"tick {tick}.snifferReload",
                differences);
            expected.Remove("snifferReload");
        }

        private void CompareSave(JsonObject expected, string key, NbtCompound tag, int tick)
        {
            var native = ParseSaved(expected[key]!.GetValue<string>());
            CompareNbt(native, tag["Brain"], $"tick {tick}.{key}", differences);
            expected.Remove(key);
        }

        private JsonObject Observe(int tick, Dictionary<int, Hearing> heardFrom, VectorD listener)
        {
            var drops = new JsonArray();
            var experience = new JsonArray();
            var born = new JsonArray();
            this.ObserveNewEntities(drops, experience, born);

            // The mobs.
            var actual = ObserveMob(this.Sniffer, this.player, this.vanillaIds);
            actual["tick"] = tick;
            actual["sniffer"] = ObserveSniffer(this.Sniffer, this.vanillaIds);
            actual["actors"] = new JsonArray([.. this.actors.Select(this.ObserveActor)]);
            actual["playerPosition"] = Vector(this.player.Position);

            // The random streams.
            var soundDraws = this.soundRandom.Draws.Select(draw => (JsonNode)new JsonArray(draw[0], draw[1]));
            actual["randomDraws"] = Draws(this.lead.Random);
            actual["nextRandom"] = this.lead.Random.Peek();
            actual["levelDraws"] = Draws(this.levelRandom);
            actual["nextLevel"] = this.levelRandom.Peek();
            actual["gates"] = ObserveGates(this.lead.Gates);
            actual["soundRandomDraws"] = new JsonArray([.. soundDraws]);

            // What the tick made.
            actual["drops"] = drops;
            actual["experience"] = experience;
            actual["born"] = born;
            if (this.feeding.Count > 0)
                actual["feeding"] = this.feeding.DeepClone();

            this.ObserveBroadcasts(actual, heardFrom, listener);
            return actual;
        }

        // What the player was sent and the game event listener heard.
        private void ObserveBroadcasts(JsonObject actual, Dictionary<int, Hearing> heardFrom, VectorD listener)
        {
            var packets = this.Client.SentPackets.ToArray();

            var heardEvents = this.gameEvents.Select(entry => this.ObserveGameEvent(entry.Event));
            var levelEvents = packets.OfType<LevelEventPacket>().Select(ObserveLevelEvent);
            var particles = packets.OfType<LevelParticlesPacket>().Select(ObserveParticles);
            var entityEvents = packets
                .OfType<EntityEventPacket>()
                .Select(packet => (JsonNode)new JsonArray(packet.EntityId, (int)packet.Event));
            var sounds = packets
                .Select(packet => (JsonNode?)HeardSound(packet, heardFrom, listener))
                .Where(sound => sound is not null);

            actual["gameEvents"] = new JsonArray([.. heardEvents]);
            actual["levelEvents"] = new JsonArray([.. levelEvents]);
            actual["particles"] = new JsonArray([.. particles]);
            actual["events"] = new JsonArray([.. entityEvents]);
            actual["sounds"] = new JsonArray([.. sounds]);
            actual["broadcastOrder"] = this.BroadcastOrder(packets, heardFrom, listener);
        }

        private JsonNode ObserveActor(Actor actor)
        {
            var row = new JsonObject
            {
                ["id"] = Id(actor.Mob, this.vanillaIds),
                ["type"] = $"minecraft:{actor.Mob.Type.ToString().ToSnakeCase()}",
                ["position"] = Vector(actor.Mob.Position),
                ["motion"] = Vector(actor.Mob.Motion),
                ["health"] = actor.Mob.Health,
                ["randomDraws"] = Draws(actor.Random),
                ["nextRandom"] = actor.Random.Peek()
            };

            if (actor.Mob is Sniffer sniffer)
            {
                row["sniffer"] = ObserveSniffer(sniffer, this.vanillaIds);
                row["brain"] = ObserveBrain(sniffer.Brain!, this.vanillaIds);
                row["gates"] = ObserveGates(actor.Gates);
            }

            return row;
        }

        private JsonNode ObserveSpawnedActor(Actor actor)
        {
            var row = this.ObserveActor(actor);
            row["constructionDraws"] = actor.ConstructionDraws.DeepClone();
            return row;
        }

        private JsonNode ObserveGameEvent(MobVibration vibration) => new JsonObject
        {
            ["id"] = vibration.Kind.Identifier(),
            ["source"] = vibration.Source is IEntity source ? Id(source, this.vanillaIds) : null,
            ["position"] = Vector(vibration.Position)
        };

        // The game events among the packets the player was sent, in the order they happened.
        private JsonArray BroadcastOrder(
            IClientboundPacket[] packets,
            Dictionary<int, Hearing> heardFrom,
            VectorD listener)
        {
            var order = new JsonArray();
            var nextEvent = 0;

            for (var index = 0; index <= packets.Length; index++)
            {
                while (nextEvent < this.gameEvents.Count && this.gameEvents[nextEvent].PacketsBefore <= index)
                {
                    order.Add($"gameEvent:{this.gameEvents[nextEvent].Event.Kind.Identifier()}");
                    nextEvent++;
                }

                if (index < packets.Length && BroadcastName(packets[index], heardFrom, listener) is string name)
                    order.Add(name);
            }

            return order;
        }

        private static string? BroadcastName(
            IClientboundPacket packet,
            Dictionary<int, Hearing> heardFrom,
            VectorD listener) => packet switch
        {
            EntityEventPacket sent => $"event:{(int)sent.Event}",
            LevelEventPacket level => $"levelEvent:{level.Type}",
            LevelParticlesPacket particles => $"particle:{ParticleId(particles)}",
            _ => HeardSound(packet, heardFrom, listener) is JsonObject sound ? $"sound:{sound["id"]}" : null
        };

        private void ObserveNewEntities(JsonArray drops, JsonArray experience, JsonArray born)
        {
            // The native counter is local to each scenario; Obsidian's is shared by the test process.
            var spawned = this.world.SnapshotEntities()
                .Where(entity => entity is not IPlayer && this.known.Add(entity))
                .OrderBy(entity => entity.EntityId);

            foreach (var entity in spawned)
            {
                var id = ++this.entityCounter;
                this.vanillaIds.Add(entity, id);

                if (entity is ItemEntity item)
                {
                    var row = this.ObserveSpawned(item, id);
                    row["item"] = item.Item.Holder.UnlocalizedName;
                    row["count"] = item.Item.Count;
                    row["pickupDelay"] = item.PickupDelay;

                    drops.Add(row);
                }
                else if (entity is ExperienceOrb orb)
                {
                    var row = this.ObserveSpawned(orb, id);
                    row["value"] = orb.Value;
                    experience.Add(row);
                }
                else
                {
                    born.Add(id);
                }
            }
        }

        // A drop that never asked the level for its random shows no draws, which differs from the capture.
        private JsonObject ObserveSpawned(Entity entity, int id)
        {
            this.dropRandoms.TryGetValue(entity, out var random);
            return new JsonObject
            {
                ["id"] = id,
                ["position"] = Vector(entity.Position),
                ["motion"] = Vector(entity.Motion),
                ["constructionDraws"] = random is null ? null : Draws(random),
                ["nextRandom"] = random?.Peek()
            };
        }

        private IRandomSource CreateDropRandom(Entity entity)
        {
            var random = new TickRandom(input.GetProperty("dropSeed").GetInt64() + this.dropsCreated++);
            this.dropRandoms[entity] = random;

            // Vanilla's Entity constructor takes two longs for the UUID before the item's or orb's own draws.
            random.NextLong();
            random.NextLong();
            return random;
        }

        // The capture writes the loot fields only on the rows that draw, so a sequence that moved on any other row
        // shows as a field the capture doesn't record. The draws are those that lead from the last row's state to
        // this one's.
        private void ObserveLoot(JsonObject actual)
        {
            var state = this.LootSequence.State;
            if (state == this.lootState)
                return;

            var stream = new XoroshiroRandomSource(this.lootState);
            var draws = new JsonArray();
            while (stream.State != state && draws.Count < MaxLootDraws)
            {
                draws.Add(stream.NextLong());
            }

            actual["lootDraws"] = draws;
            actual["lootState"] = StateWords(state);
            this.lootState = state;
        }
    }

    private static JsonArray StateWords(Seed128Bit state) => new(state.SeedLo, state.SeedHi);

    private static JsonObject ObserveSniffer(Sniffer sniffer, Dictionary<IEntity, int> ids) => new()
    {
        ["state"] = (int)sniffer.State,
        ["dropSeedAt"] = sniffer.DropSeedAt,
        ["entityTick"] = sniffer.AiTick,
        ["age"] = sniffer.Age,
        ["baby"] = sniffer.IsBaby,
        ["inLove"] = sniffer.LoveTicks,
        ["pose"] = sniffer.Pose.ToString().ToUpperInvariant(),
        ["width"] = sniffer.Dimension.Width,
        ["height"] = sniffer.Dimension.Height,
        ["eyeHeight"] = sniffer.EyeHeight,
        ["leftHanded"] = sniffer.MobBitMask.HasFlag(MobBitmask.LeftHanded),
        ["followRange"] = sniffer.GetAttributeValueDouble("minecraft:generic.follow_range"),
        ["water"] = sniffer.InWater,
        ["lava"] = sniffer.InLava,
        ["leashed"] = sniffer.LeashHolder is not null,
        ["vehicle"] = sniffer.Vehicle is IEntity vehicle ? Id(vehicle, ids) : null
    };

    private static JsonNode ObserveLevelEvent(LevelEventPacket packet) => new JsonObject
    {
        ["id"] = packet.Type,
        ["data"] = packet.Data,
        ["position"] = Vector((VectorD)packet.Position)
    };

    private static JsonNode ObserveParticles(LevelParticlesPacket packet) => new JsonObject
    {
        ["id"] = ParticleId(packet),
        ["position"] = Vector(packet.Position),
        ["offset"] = new JsonArray(packet.Offset.X, packet.Offset.Y, packet.Offset.Z),
        ["count"] = packet.ParticleCount
    };

    private static string ParticleId(LevelParticlesPacket packet) =>
        $"minecraft:{packet.Data.ParticleType.ToString().ToSnakeCase()}";

    // Each gate's random, in the brain's order (priority, activity, insertion), seeded from seed up.
    private static List<Gate> SeedGates(Mob mob, long seed)
    {
        var gates = new List<Gate>();
        if (mob.Brain is not MobBrain brain)
            return gates;

        foreach (var behavior in brain.Behaviors().OfType<GateBehavior>())
        {
            var random = new TickRandom(seed + gates.Count);
            behavior.Random = random;
            gates.Add(new Gate(behavior, random, brain.ActivityOf(behavior)!.Name, [.. behavior.Children]));
        }

        return gates;
    }

    private static JsonArray ObserveGates(List<Gate> gates) => new([.. gates.Select(ObserveGate)]);

    // A gate's children are named by their place in the order the brain declared them.
    private static JsonNode ObserveGate(Gate gate)
    {
        var order = gate.Behavior.Children.Select(child => Array.IndexOf(gate.Declared, child)).ToArray();
        var running = order.Where(child => gate.Declared[child].IsRunning);

        return new JsonObject
        {
            ["draws"] = Draws(gate.Random),
            ["next"] = gate.Random.Peek(),
            ["activity"] = gate.Activity,
            ["order"] = new JsonArray([.. order.Select(child => (JsonNode)child)]),
            ["running"] = new JsonArray([.. running.Select(child => (JsonNode)child)])
        };
    }
}
