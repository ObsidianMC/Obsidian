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
using Obsidian.API.BlockEntities;
using Obsidian.API.Blocks;
using Obsidian.API.BlockStates.Builders;
using Obsidian.API.ChunkData;
using Obsidian.API.Containers;
using Obsidian.API.Inventory;
using Obsidian.API.Inventory.DataComponents;
using Obsidian.API.Registries;
using Obsidian.API.Utilities;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.Commands;
using Obsidian.Entities;
using Obsidian.Entities.AI;
using Obsidian.Entities.AI.Brain;
using Obsidian.Entities.Factories;
using Obsidian.Events;
using Obsidian.Nbt;
using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.Registries;
using Obsidian.Tests.Fakes;
using Obsidian.Tests.Utilities;
using Obsidian.Utilities;
using Obsidian.WorldData;
using Xunit;
using Xunit.Abstractions;

namespace Obsidian.Tests;

/// <summary>Replays the captured copper golem ticks through the server's entity and block-event paths.</summary>
public sealed class CopperGolemBrainReplay(ITestOutputHelper output)
{
    private static readonly string[] WeatherNames = ["unaffected", "exposed", "weathered", "oxidized"];

    private sealed record Exclusion(string Name, string Gap);

    private static readonly Exclusion StepSounds =
        new("movement step sounds and events", "docs/known-gaps/mob-step-sounds.md");
    private static readonly Exclusion HurtSoundPacketOrigin =
        new("hurt sound packet origin", "docs/known-gaps/copper-golems.md#hurt-sound-packet-origin");
    private static readonly Exclusion DoorBehavior =
        new("core door behavior at priority 3", "docs/known-gaps/copper-golems.md#doors");

    private static readonly MemoryKey[] Observed =
    [
        VanillaMemories.Mobs,
        VanillaMemories.HurtBy,
        VanillaMemories.HurtByEntity,
        VanillaMemories.CantReachWalkTargetSince,
        VanillaMemories.GazeCooldownTicks,
        VanillaMemories.IsPanicking,
        VanillaMemories.TransportItemsCooldownTicks,
        VanillaMemories.LookTarget,
        VanillaMemories.WalkTarget,
        VanillaMemories.Path,
        VanillaMemories.VisibleMobs,
        VanillaMemories.DoorsToClose,
        VanillaMemories.VisitedBlockPositions,
        VanillaMemories.UnreachableTransportBlockPositions,
    ];

    [Fact]
    public async Task ReplaysCapturedVanillaCopperGolemTicks()
    {
        Exclusion[] exclusions = [StepSounds, HurtSoundPacketOrigin, DoorBehavior];
        var excluded = exclusions.Select(exclusion => $"{exclusion.Name} ({exclusion.Gap})");
        output.WriteLine($"Excluded: {string.Join(", ", excluded)}");

        using var fixture = ReadFixture();
        var root = fixture.RootElement;
        Assert.Equal("26.3", root.GetProperty("version").GetString());
        Assert.Matches("^[0-9A-Fa-f]{64}$", root.GetProperty("jarSha256").GetString()!);
        var cases = root.GetProperty("worldMobScenarios");
        Assert.NotEmpty(cases.EnumerateArray());

        var failed = new List<string>();
        foreach (var scenario in cases.EnumerateArray())
        {
            var name = scenario.GetProperty("name").GetString()!;
            var differences = new List<string>();
            try
            {
                await using var context = TestServerFactory.CreateServer($"copper-golem-ticks-{Guid.NewGuid():N}");
                using var run = new ScenarioRun(context, root, scenario, differences);
                await run.SpawnAsync();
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

            foreach (var difference in differences.Take(250))
            {
                output.WriteLine($"{name}: {difference}");
            }
            failed.Add($"{name} ({differences.Count}, first {differences[0]})");
        }

        Assert.True(failed.Count == 0, $"Scenarios differing from vanilla: {string.Join("; ", failed)}");
    }

    private sealed class ScenarioRun(
        RealServerContext context,
        JsonElement root,
        JsonElement input,
        List<string> differences) : IDisposable
    {
        private readonly World world = context.World;
        private readonly long start = root.GetProperty("startGameTime").GetInt64();
        private readonly TickRandom random = new(input.GetProperty("seed").GetInt64());
        private readonly TickRandom levelRandom = new(input.GetProperty("levelSeed").GetInt64());
        private readonly SoundRandom soundRandom = new(root.GetProperty("soundSeed").GetInt64());
        private readonly Dictionary<IEntity, int> ids = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<ContainerBlockEntity, int> containerIds = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<Vector, JsonObject?[]> lastSlots = [];
        private readonly List<Vector> containers = [];
        private readonly List<IDisposable> tickets = [];
        private readonly List<Chunk> scheduledChunks = [];
        private readonly JsonArray packets = [];
        private readonly JsonArray gameEvents = [];
        private readonly JsonArray order = [];
        private readonly JsonArray sounds = [];
        private readonly JsonArray events = [];
        private readonly JsonArray mobBirths = [];
        private readonly List<Entity> entityOrder = [];
        private readonly Dictionary<ItemEntity, TickRandom> itemRandoms = [];
        private readonly long itemSeed = input.GetProperty("itemSeed").GetInt64();
        private readonly Vector? statuePosition = input.TryGetProperty("statuePosition", out var statue)
            ? ReadBlock(statue) : null;
        private int entityCounter = root.GetProperty("entityCounter").GetInt32();
        private CopperGolem golem = null!;
        private Obsidian.Entities.Player player = null!;
        private TickRandom gateRandom = null!;
        private int seenPackets;
        private JsonObject? golemReload;
        private JsonObject? storageReload;
        private string? savedBrain;
        private string? loadedBrain;

        private TestClient Client => Assert.IsType<TestClient>(this.player.Client);

        internal async Task SpawnAsync()
        {
            PrepareArena(this.world, input);
            this.world.LevelData.GameTime = this.start;
            foreach (var chunk in input.GetProperty("blockTickChunks").EnumerateArray())
            {
                var x = chunk[0].GetInt32();
                var z = chunk[1].GetInt32();
                this.tickets.Add(this.world.AddChunkTicket(x, z));
                this.scheduledChunks.Add(Assert.IsType<Chunk>(this.world.GetLoadedChunk(x, z)));
                for (var dx = -1; dx <= 1; dx++)
                {
                    for (var dz = -1; dz <= 1; dz++)
                    {
                        this.world.BlockUpdates.Ticks.Track(this.world.GetLoadedChunk(x + dx, z + dz)!);
                    }
                }
            }

            foreach (var spec in input.GetProperty("containers").EnumerateArray())
            {
                var position = ReadBlock(spec.GetProperty("position"));
                var block = ReadBlockState(spec.GetProperty("block").GetString()!);
                if (spec.TryGetProperty("facing", out var facing))
                    block = block.WithProperty("facing", facing.GetString()!);
                if (spec.TryGetProperty("type", out var type))
                    block = block.WithProperty("type", type.GetString()!.ToLowerInvariant());

                this.SetSetupBlock(position, block);
                var chest = Assert.IsAssignableFrom<ContainerBlockEntity>(
                    await this.world.GetOrCreateBlockEntityAsync(position));
                if (spec.TryGetProperty("slots", out var slots))
                {
                    foreach (var slot in slots.EnumerateObject())
                    {
                        chest.Inventory[int.Parse(slot.Name)] = ReadStack(slot.Value);
                    }
                }

                this.containers.Add(position);
                this.containerIds.Add(chest, this.containerIds.Count + 1);
            }

            this.world.GrowthRandom = this.levelRandom;
            this.world.SoundSeedRandom = this.soundRandom;
            var golemId = root.GetProperty("entityId").GetInt32();
            this.golem = Assert.IsType<CopperGolem>(EntitySpawner.CreateMob(this.world, EntityType.CopperGolem));
            this.golem.EntityId = golemId;
            ((MobRandom)this.golem.Random).UseSource(this.random);
            this.golem.Uuid = TakeUuidAndYawDraws(this.random);
            this.golem.Position = ReadVector(input.GetProperty("position"));
            this.golem.MovementFlags = MovementFlags.OnGround;
            this.golem.Yaw = input.TryGetProperty("yaw", out var yaw) ? yaw.GetSingle() : 0;
            this.golem.Pitch = 0;
            this.golem.LookControl.SnapHeadYaw(this.golem.Yaw);
            if (input.TryGetProperty("noAi", out var noAi))
                this.golem.AiEnabled = !noAi.GetBoolean();
            if (input.TryGetProperty("customName", out var name))
                this.golem.CustomName = ChatMessage.Simple(name.GetString()!);
            if (input.TryGetProperty("mainHand", out var hand) && ReadStack(hand) is ItemStack carried)
            {
                this.golem.SetEquipment(EquipmentSlot.MainHand, carried);
                this.golem.GuaranteeDrop(EquipmentSlot.MainHand);
            }

            Assert.True(this.world.TrySpawnEntity(this.golem));
            this.ids.Add(this.golem, golemId);
            this.entityOrder.Add(this.golem);
            this.entityCounter++;

            var brain = this.golem.Brain!;
            this.SeedGate(brain);
            Compare(input.GetProperty("constructionDraws"), Draws(this.random), "constructionDraws", differences);
            CompareNode(input.GetProperty("spawnGolem"), this.ObserveGolem(), "spawnGolem", differences);
            CompareNode(input.GetProperty("spawnBrain"), ObserveBrain(brain, this.ids), "spawnBrain", differences);
            CompareNode(input.GetProperty("spawnContainers"), this.ObserveContainers(full: true),
                "spawnContainers", differences);

            var activityOrder = new JsonObject();
            foreach (var (priority, activities) in brain.ActivityOrder())
            {
                activityOrder[priority.ToString()] = new JsonArray([.. activities
                    .Select(activity => (JsonNode)JsonValue.Create(activity.Name)!)]);
            }

            // Vanilla runs InteractWithDoor at priority 3. Row 12 captures the shared behavior with the piglin brute.
            var expectedOrder = JsonNode.Parse(input.GetProperty("activityOrder").GetRawText())!.AsObject();
            expectedOrder.Remove("3");
            var expectedActivities = JsonSerializer.SerializeToElement(expectedOrder);
            CompareNode(expectedActivities, activityOrder, "activityOrder", differences);
            Compare(input.GetProperty("spawnDraws"), Draws(this.levelRandom), "spawnDraws", differences);
            CompareNode(input.GetProperty("spawnSoundDraws"), JsonSerializer.SerializeToNode(this.soundRandom.Draws)!,
                "spawnSoundDraws", differences);

            var playerId = root.GetProperty("playerId").GetInt32();
            var playerRandom = new TickRandom(input.GetProperty("playerSeed").GetInt64());
            this.player = AddPlayer(
                context, "golem-replay-player", TakeUuidAndYawDraws(playerRandom),
                playerId, input.GetProperty("playerPosition"));
            this.ids.Add(this.player, playerId);
            this.entityCounter++;
            foreach (var chunk in input.GetProperty("blockTickChunks").EnumerateArray())
            {
                this.player.LoadedChunks.Add(NumericsHelper.IntsToLong(chunk[0].GetInt32(), chunk[1].GetInt32()));
            }

            this.world.GameEventQueued = this.ObserveGameEvent;
        }

        private void SetSetupBlock(Vector position, IBlock block) =>
            this.world.GetLoadedChunk(position.X >> 4, position.Z >> 4)!.SetBlock(position, block);

        private void SeedGate(MobBrain brain)
        {
            this.gateRandom = new TickRandom(input.GetProperty("gateSeed").GetInt64());
            brain.Behaviors().OfType<GateBehavior>().Single().Random = this.gateRandom;
        }

        internal async Task TickAsync(int tick)
        {
            var expected = JsonNode.Parse(input.GetProperty("observations")[tick - 1].GetRawText())!.AsObject();
            this.StartTick(tick, DropMovementSteps(expected));
            var interactions = new JsonArray();
            var births = new JsonArray();
            foreach (var action in input.GetProperty("actions").EnumerateArray())
            {
                if (action.GetProperty("tick").GetInt32() == tick)
                {
                    await this.ActAsync(action, interactions);
                    this.ObserveBirths(births, "action");
                }
            }

            var actionDraws = this.random.Draws.Count;
            var actions = this.levelRandom.Draws.Count;
            var beforeScheduled = this.ObservePendingBlockEvents();
            var scheduled = this.TickScheduledBlocks();
            var scheduledBlocks = this.levelRandom.Draws.Count;
            var beforeEvents = this.ObservePendingBlockEvents();
            await this.world.ProcessBlockEventsAsync();
            var blockEvents = this.levelRandom.Draws.Count;

            // A birth in this pass joins the following pass.
            foreach (var entity in this.entityOrder.ToArray())
            {
                if (entity is Mob { IsRemoved: true } or ItemEntity { Removed: true })
                    continue;

                await entity.TickAsync();
                await this.world.EntityContacts.TouchAsync(entity);
                this.ObserveBirths(births, "entity");
            }

            var entityDraws = this.levelRandom.Draws.Count;
            await this.world.TickBlockEntitiesAsync();
            this.ObserveBirths(births, "blockEntity");
            this.ObservePackets();
            this.soundRandom.FinishTick();

            var row = ObserveMob(this.golem, this.player, this.ids);
            row["golem"] = this.ObserveGolem();
            if (this.statuePosition is Vector statue)
                row["statue"] = this.ObserveStatue(statue);

            row["gameTime"] = this.world.LevelData.GameTime;
            row["containers"] = this.ObserveContainers(full: false);
            row["scheduledBlocks"] = scheduled;
            row["pendingBlockEvents"] = new JsonObject
            {
                ["beforeScheduledBlocks"] = beforeScheduled,
                ["beforeBlockEvents"] = beforeEvents,
                ["end"] = this.ObservePendingBlockEvents(),
            };
            row["gameEvents"] = this.gameEvents.DeepClone();
            row["golemPackets"] = this.packets.DeepClone();
            row["broadcastOrder"] = this.order.DeepClone();
            row["interactions"] = interactions;
            row["levelDrawOffsets"] = new JsonObject
            {
                ["actions"] = actions,
                ["scheduledBlocks"] = scheduledBlocks,
                ["blockEvents"] = blockEvents,
                ["entities"] = entityDraws,
            };
            row["itemBirths"] = births;
            row["items"] = new JsonArray([.. this.itemRandoms.Keys.Select(this.ObserveItem)]);
            row["players"] = new JsonArray(this.ObservePlayer());
            row["actors"] = new JsonArray([.. this.entityOrder.OfType<Mob>()
                .Where(mob => mob != this.golem).Select(mob => (JsonNode)ObserveMob(mob, this.player, this.ids))]);
            row["tick"] = tick;
            row["randomDraws"] = Draws(this.random);
            row["actionDraws"] = actionDraws;
            row["nextRandom"] = this.random.Peek();
            row["levelDraws"] = Draws(this.levelRandom);
            row["nextLevel"] = this.levelRandom.Peek();
            row["gates"] = new JsonArray(new JsonObject
            {
                ["draws"] = Draws(this.gateRandom),
                ["next"] = this.gateRandom.Peek(),
            });
            row["soundRandomDraws"] = JsonSerializer.SerializeToNode(this.soundRandom.Draws);
            row["sounds"] = this.sounds.DeepClone();
            row["born"] = this.mobBirths.DeepClone();
            row["events"] = this.events.DeepClone();
            row["playerPosition"] = Vector(this.player.Position);
            if (this.golemReload is not null)
            {
                row["golemReload"] = this.golemReload;
                row["saved"] = this.savedBrain;
                row["loaded"] = this.loadedBrain;
                foreach (var key in new[] { "saved", "loaded" })
                {
                    var bytes = Convert.FromBase64String(expected[key]!.GetValue<string>());
                    expected[key] = Snbt.Write(NbtReader.ReadTag(bytes, true, out _)!);
                }
            }
            if (this.storageReload is not null)
                row["storageReload"] = this.storageReload;

            CompareNode(JsonSerializer.SerializeToElement(expected), row, $"tick {tick}", differences);
        }

        private JsonArray ObservePendingBlockEvents() => new([.. this.world.SnapshotBlockEvents()
            .Select(key => (JsonNode)BlockEvent(key.Position, key.Block, key.Id, key.Parameter))]);

        private JsonArray TickScheduledBlocks()
        {
            // The capture records dequeued ticks before the live block check, including ticks for removed blocks. The
            // level keeps no record of what it dispatched, so this infers it: the due ticks that left the queues, in
            // the order each chunk held them.
            var due = this.scheduledChunks.SelectMany(chunk => chunk.BlockTicks.Pack())
                .Where(tick => tick.Delay <= 0).ToArray();
            this.world.BlockUpdates.Ticks.DispatchDueTicks();
            var pending = this.scheduledChunks.SelectMany(chunk => chunk.BlockTicks.Pack())
                .Where(tick => tick.Delay <= 0).Select(tick => (tick.Position, tick.Block)).ToHashSet();
            return new JsonArray([.. due.Where(tick => !pending.Contains((tick.Position, tick.Block)))
                .Select(tick => (JsonNode)new JsonObject
                {
                    ["position"] = Vector(tick.Position),
                    ["block"] = tick.Block,
                })]);
        }

        private void StartTick(int tick, IReadOnlyList<int> stepDraws)
        {
            this.world.LevelData.GameTime = this.start + tick;
            this.world.BlockUpdates.Ticks.AdvanceClock();
            this.random.Draws.Clear();
            this.levelRandom.Draws.Clear();
            this.soundRandom.StartTick(stepDraws);
            this.gateRandom.Draws.Clear();

            this.Client.ClearPackets();
            this.seenPackets = 0;
            this.packets.Clear();
            this.gameEvents.Clear();
            this.order.Clear();
            this.sounds.Clear();
            this.events.Clear();
            this.mobBirths.Clear();
            this.golemReload = null;
            this.storageReload = null;
            foreach (var item in this.itemRandoms.Keys.Where(item => item.Removed).ToArray())
            {
                this.itemRandoms.Remove(item);
            }

            foreach (var random in this.itemRandoms.Values)
            {
                random.Draws.Clear();
            }
        }

        private void ObserveBirths(JsonArray births, string phase)
        {
            foreach (var entity in this.world.SnapshotEntities().OfType<Entity>()
                .Where(entity => !this.ids.ContainsKey(entity)).OrderBy(entity => entity.EntityId))
            {
                this.entityOrder.Add(entity);
                var id = ++this.entityCounter;
                this.ids.Add(entity, id);
                if (entity is Mob)
                    this.mobBirths.Add(id);

                if (entity is not ItemEntity item)
                    continue;

                item.RestPhase = id;
                this.itemRandoms.Add(item, new TickRandom(this.itemSeed + id));
                var row = this.ObserveItem(item);
                row["phase"] = phase;
                births.Add(row);
            }
        }

        private JsonObject ObserveItem(ItemEntity item)
        {
            var random = this.itemRandoms[item];
            return new JsonObject
            {
                ["id"] = this.ids[item],
                ["stack"] = Stack(item.Item),
                ["position"] = Vector(item.Position),
                ["motion"] = Vector(item.Motion),
                ["age"] = item.Age,
                ["pickupDelay"] = item.PickupDelay,
                ["removed"] = item.Removed,
                ["randomDraws"] = Draws(random),
                ["nextRandom"] = random.Peek(),
            };
        }

        private async ValueTask ActAsync(JsonElement action, JsonArray interactions)
        {
            var kind = action.GetProperty("kind").GetString();
            switch (kind)
            {
                case "golem_cooldown":
                    this.golem.MemoryStore.Set(
                        VanillaMemories.TransportItemsCooldownTicks, action.GetProperty("value").GetInt32());
                    break;
                case "golem_weather":
                    var state = action.GetProperty("state").GetString()!.ToLowerInvariant();
                    var weather = Array.IndexOf(WeatherNames, state);
                    Assert.InRange(weather, 0, WeatherNames.Length - 1);
                    this.golem.Weather = weather;
                    this.golem.WeatherDeadline = action.GetProperty("deadline").GetInt64();
                    break;
                case "golem_set_block":
                    await this.world.SetBlockAsync(
                        ReadBlock(action.GetProperty("position")),
                        ReadBlockState(action.GetProperty("block").GetString()!), true);
                    break;
                case "golem_hurt":
                    var before = this.golem.Health;
                    await this.golem.DamageAsync(this.player, action.GetProperty("amount").GetSingle());
                    interactions.Add(new JsonObject
                    {
                        ["kind"] = kind,
                        ["player"] = this.player.EntityId,
                        ["applied"] = this.golem.Health < before,
                        ["health"] = this.golem.Health,
                        ["state"] = GolemState(this.golem.InteractionState),
                    });
                    break;
                case "place":
                    this.player.Position = ReadVector(action.GetProperty("position"));
                    break;
                case "equip":
                    Assert.Equal("mainhand", action.GetProperty("slot").GetString());
                    var item = ItemsRegistry.Get(action.GetProperty("item").GetString()!);
                    this.player.Inventory.SetItem(this.player.CurrentHeldItemSlot, new ItemStack(item, 1));
                    break;
                case "golem_break":
                    Assert.True(this.world.DestroyBlock(
                        ReadBlock(action.GetProperty("position")), action.GetProperty("dropBlockItem").GetBoolean(),
                        this.player));
                    await this.world.RunQueuedEntityActionsAsync();
                    break;
                case "reload":
                    await this.ReloadGolemAsync();
                    break;
                case "golem_storage_reload":
                    await this.ReloadStorageAsync(action);
                    break;
                case "golem_open_chest":
                    await this.OpenChestAsync(ReadBlock(action.GetProperty("position")), interactions);
                    break;
                case "golem_close_chest":
                    await this.player.CloseContainerAsync();
                    await this.world.RunQueuedEntityActionsAsync();
                    interactions.Add(new JsonObject
                    {
                        ["kind"] = kind,
                        ["player"] = this.player.EntityId,
                    });
                    break;
                case "golem_interact":
                    var hand = action.TryGetProperty("hand", out var handName) && handName.GetString() == "off"
                        ? InteractionHand.OffHand : InteractionHand.MainHand;
                    var firstEvent = this.gameEvents.Count;
                    await MainEventHandler.InteractWithEntityAsync(this.player, this.golem, hand);
                    var consumed = this.gameEvents.Skip(firstEvent).Any(gameEvent =>
                        gameEvent!["event"]!.GetValue<string>() == MobGameEvent.EntityInteract.Identifier());
                    interactions.Add(new JsonObject
                    {
                        ["kind"] = kind,
                        ["player"] = this.player.EntityId,
                        ["hand"] = hand == InteractionHand.MainHand ? "MAIN_HAND" : "OFF_HAND",
                        ["result"] = consumed ? "Success" : "Pass",
                        ["mainHand"] = Stack(this.golem.Carried),
                        ["playerHand"] = Stack(hand == InteractionHand.MainHand
                            ? this.player.GetHeldItem() : this.player.GetOffHandItem()),
                        ["weatherState"] = WeatherNames[this.golem.Weather],
                        ["nextWeatheringTick"] = this.golem.WeatherDeadline,
                    });
                    break;
                default:
                    throw new InvalidDataException($"Unknown copper golem action {kind}");
            }

            this.ObservePackets();
        }

        private async ValueTask OpenChestAsync(Vector position, JsonArray interactions)
        {
            var block = this.world.GetLoadedBlock(position)!;
            var use = new BlockUse
            {
                Server = context.Server,
                Level = this.world,
                Player = this.player,
                Position = position,
                Block = block,
                BlockEntity = this.world.GetResidentBlockEntity(position),
                Face = BlockFace.Up,
                Cursor = new VectorD(0.5, 0.5, 0.5),
                Hand = InteractionHand.MainHand,
                HandSlot = this.player.CurrentHeldItemSlot,
                Item = this.player.GetHeldItem(),
                UsedItem = null,
                Sequence = 0,
            };
            var result = await UseBehaviors.ChestBlock.UseWithoutItemAsync(use);
            await this.world.RunQueuedEntityActionsAsync();
            interactions.Add(new JsonObject
            {
                ["kind"] = "golem_open_chest",
                ["player"] = this.player.EntityId,
                ["position"] = Vector(position),
                ["result"] = result.ToString(),
            });
        }

        private async ValueTask ReloadGolemAsync()
        {
            var saved = Assert.IsType<NbtCompound>(EntityNbt.Save(this.golem));
            var before = this.ObserveGolemSave(saved);
            var constructionStart = this.random.Draws.Count;
            var fresh = Assert.IsType<CopperGolem>(EntitySpawner.CreateMob(this.world, EntityType.CopperGolem));
            ((MobRandom)fresh.Random).UseSource(this.random);
            // A load consumes the constructor draws, then adopts the UUID read from saved data.
            _ = TakeUuidAndYawDraws(this.random);
            fresh.InitializeAi(false);
            Assert.True(fresh.MemoryStore.TryGet(VanillaMemories.TransportItemsCooldownTicks, out var cooldown));
            var loadStart = this.random.Draws.Count;
            Assert.Same(fresh, EntityNbt.Restore(fresh, saved));
            var loadEnd = this.random.Draws.Count;

            var id = this.golem.EntityId;
            await this.golem.RemoveAsync();
            this.entityOrder.Remove(this.golem);
            this.golem = fresh;
            fresh.EntityId = id;
            Assert.True(this.world.TrySpawnEntity(fresh));
            this.ids.Add(fresh, id);
            this.entityOrder.Add(fresh);
            this.entityCounter++;
            this.SeedGate(fresh.Brain!);

            var loaded = Assert.IsType<NbtCompound>(EntityNbt.Save(fresh));
            this.savedBrain = Snbt.Write(saved["Brain"]);
            this.loadedBrain = Snbt.Write(loaded["Brain"]);
            this.golemReload = new JsonObject
            {
                ["before"] = before,
                ["constructorCooldown"] = cooldown,
                ["constructionDrawStart"] = constructionStart,
                ["loadDrawStart"] = loadStart,
                ["loadDrawEnd"] = loadEnd,
                ["after"] = this.ObserveGolemSave(loaded),
            };
        }

        private JsonObject ObserveGolemSave(NbtCompound saved)
        {
            var state = new NbtCompound();
            foreach (var name in new[] { "Brain", "equipment", "drop_chances", "weather_state", "next_weather_age" })
            {
                if (saved.TryGetTag(name, out var tag))
                    state.Add(name, tag);
            }

            return new JsonObject
            {
                ["golem"] = this.ObserveGolem(),
                ["brain"] = ObserveBrain(this.golem.Brain!, this.ids),
                ["position"] = Vector(this.golem.Position),
                ["motion"] = Vector(this.golem.Motion),
                ["rotation"] = new JsonArray(
                    (double)this.golem.Yaw, (double)this.golem.Pitch, (double)this.golem.LookControl.HeadYaw),
                ["stateSnbt"] = Snbt.Write(state),
            };
        }

        private async ValueTask ReloadStorageAsync(JsonElement action)
        {
            var position = ReadBlock(action.GetProperty("position"));
            var chunk = Assert.IsType<Chunk>(this.world.GetLoadedChunk(position.X >> 4, position.Z >> 4));
            var chest = Assert.IsAssignableFrom<ContainerBlockEntity>(this.world.GetResidentBlockEntity(position));
            var savedChest = Assert.IsType<NbtCompound>(BlockEntityNbt.Save(chest));
            var freshChest = Assert.IsAssignableFrom<ContainerBlockEntity>(
                BlockEntityNbt.Load(savedChest, chest.Id, position));
            Assert.True(chunk.ReplaceBlockEntity(chest, freshChest));
            this.world.AttachBlockEntity(freshChest);
            this.containerIds.Add(freshChest, this.containerIds.Count + 1);
            var chestMatches = Snbt.Write(savedChest) == Snbt.Write(BlockEntityNbt.Save(freshChest)!);
            // Chunk saves include the default keepPacked header, which is absent from saveWithFullMetadata.
            savedChest.Remove("keepPacked");

            var id = action.GetProperty("item").GetInt32();
            var item = this.itemRandoms.Keys.Single(item => this.ids[item] == id);
            var savedItem = Assert.IsType<NbtCompound>(EntityNbt.Save(item));
            var before = this.ObserveItem(item);
            var freshItem = Assert.IsType<ItemEntity>(EntityNbt.Load(savedItem, this.world));
            freshItem.RestPhase = id;
            await item.RemoveAsync();
            this.entityOrder.Remove(item);
            Assert.True(this.world.TrySpawnEntity(freshItem));
            this.entityOrder.Add(freshItem);
            this.ids.Add(freshItem, id);
            this.entityCounter++;
            this.itemRandoms.Remove(item, out var rng);
            this.itemRandoms.Add(freshItem, rng!);

            this.storageReload = new JsonObject
            {
                ["chestBefore"] = this.containerIds[chest],
                ["chestNbt"] = Snbt.Write(savedChest),
                ["chestAfter"] = this.containerIds[freshChest],
                ["chestNbtMatches"] = chestMatches,
                ["itemBefore"] = before,
                ["itemAfter"] = this.ObserveItem(freshItem),
                ["itemNbtMatches"] = Snbt.Write(savedItem) == Snbt.Write(EntityNbt.Save(freshItem)!),
            };
        }

        private JsonObject ObserveGolem()
        {
            var brain = this.golem.Brain!;
            var transport = brain.Behaviors().OfType<CopperTransportBehavior>().Single();
            var transportRow = new JsonObject
            {
                ["status"] = Status(transport),
                ["mode"] = transport.Mode,
                ["interaction"] = transport.Interaction,
                ["frame"] = transport.Frame,
            };
            if (transport.TargetPosition is Vector target)
            {
                transportRow["target"] = Vector(target);
                transportRow["targetState"] = State(transport.TargetState!);
                transportRow["targetContainer"] = this.containerIds[transport.TargetEntity!];
            }

            var gate = brain.Behaviors().OfType<GateBehavior>().Single();
            var gateRow = new JsonArray();
            foreach (var child in gate.Children)
            {
                var row = new JsonObject
                {
                    ["behavior"] = child is DoNothingBehavior ? "DoNothing" : "RandomStroll",
                    ["status"] = Status(child),
                };
                if (child is TimedBehavior { IsRunning: true } timed)
                    row["endTime"] = timed.EndTime;

                gateRow.Add(row);
            }

            var result = new JsonObject
            {
                ["id"] = this.golem.EntityId,
                ["tickCount"] = this.golem.AiTick,
                ["removed"] = this.golem.IsRemoved,
                ["pose"] = this.golem.Pose.ToString().ToUpperInvariant(),
                ["state"] = GolemState(this.golem.InteractionState),
                ["weatherState"] = WeatherNames[this.golem.Weather],
                ["nextWeatheringTick"] = this.golem.WeatherDeadline,
                ["mainHand"] = Stack(this.golem.Carried),
                ["antenna"] = Stack(this.golem.GetEquipment(EquipmentSlot.Saddle)),
                ["mainHandDropChance"] = this.golem.GetEquipmentDropChance(EquipmentSlot.MainHand),
                ["openedChest"] = this.golem.OpenedChest is Vector opened ? Vector(opened) : null,
                ["idleGate"] = gateRow,
                ["transport"] = transportRow,
            };
            if (this.golem.CustomName is ChatMessage name)
                result["customName"] = name.Text;

            var panic = brain.Behaviors().OfType<AnimalPanicBehavior>().Single();
            if (panic.IsRunning)
                result["panicEndTime"] = panic.EndTime;

            return result;
        }

        private JsonObject ObserveStatue(Vector position)
        {
            var row = new JsonObject
            {
                ["position"] = Vector(position),
                ["state"] = State(this.world.GetLoadedBlock(position)!),
            };
            if (this.world.GetResidentBlockEntity(position) is DataBlockEntity statue
                && statue.Id == "minecraft:copper_golem_statue")
            {
                var components = statue.SnapshotTag<NbtCompound>("components");
                row["customName"] = components?.TryGetTag("minecraft:custom_name", out var name) == true
                    ? name.TextFromNbt()?.Text : null;
            }

            return row;
        }

        private JsonArray ObserveContainers(bool full)
        {
            var rows = new JsonArray();
            foreach (var position in this.containers)
            {
                var block = this.world.GetLoadedBlock(position)!;
                var row = new JsonObject
                {
                    ["position"] = Vector(position),
                    ["state"] = State(block),
                };
                JsonObject?[] slots;
                if (this.world.GetResidentBlockEntity(position) is ContainerBlockEntity chest)
                {
                    row["id"] = this.containerIds[chest];
                    row["openers"] = this.world.ChestOpenerCount(position);
                    row["lidOpen"] = this.world.GolemChestLidOpen(position);
                    row["locked"] = chest is VanillaContainerBlockEntity { LockPredicate: not null };
                    slots = chest.Inventory.Select(Stack).ToArray();
                }
                else
                {
                    slots = new JsonObject?[this.lastSlots[position].Length];
                }

                if (block.RegistryId == BlockIds.TrappedChest)
                {
                    row["signal"] = this.world.GetSignal(position, BlockFace.North);
                    row["directSignalUp"] = this.world.GetDirectSignal(position, BlockFace.Up);
                }

                if (full)
                {
                    row["slots"] = new JsonArray([.. slots.Select(slot => slot?.DeepClone())]);
                }
                else
                {
                    var changed = new JsonObject();
                    for (var index = 0; index < slots.Length; index++)
                    {
                        if (!JsonNode.DeepEquals(this.lastSlots[position][index], slots[index]))
                            changed[index.ToString()] = slots[index]?.DeepClone();
                    }

                    if (changed.Count > 0)
                        row["changedSlots"] = changed;
                }

                this.lastSlots[position] = slots;
                rows.Add(row);
            }

            return rows;
        }

        private JsonObject ObservePlayer()
        {
            var inventory = new JsonObject();
            // The capture lists vanilla's player inventory, with the hotbar first and equipment after the main slots.
            for (var slot = 5; slot < this.player.Inventory.Size; slot++)
            {
                if (Stack(this.player.Inventory[slot]) is not JsonObject stack)
                    continue;

                var vanillaSlot = slot switch
                {
                    <= 8 => 44 - slot,
                    >= 36 and <= 44 => slot - 36,
                    45 => 40,
                    _ => slot,
                };
                inventory[vanillaSlot.ToString()] = stack;
            }

            // An Obsidian player has one yaw, which it also sends as the head's. Vanilla keeps the two apart.
            var bodyYaw = (double)this.player.Yaw;
            var headYaw = bodyYaw;
            return new JsonObject
            {
                ["id"] = this.player.EntityId,
                ["mode"] = this.player.GameMode.ToString().ToLowerInvariant(),
                ["position"] = Vector(this.player.Position),
                ["rotation"] = new JsonArray(bodyYaw, (double)this.player.Pitch, headYaw),
                ["mainHand"] = Stack(this.player.GetHeldItem()),
                ["offHand"] = Stack(this.player.GetOffHandItem()),
                ["menu"] = this.player.OpenedContainer switch
                {
                    null => "InventoryMenu",
                    DoubleChestContainer => "ChestMenu",
                    var menu => menu.GetType().Name,
                },
                ["inventory"] = inventory,
            };
        }

        private void ObserveGameEvent(MobVibration vibration)
        {
            if (vibration.Kind == MobGameEvent.Step)
                return;

            this.ObservePackets();
            this.order.Add($"gameEvent:{this.gameEvents.Count}");
            this.gameEvents.Add(new JsonObject
            {
                ["event"] = vibration.Kind.Identifier(),
                ["position"] = Vector(vibration.Position),
                ["actor"] = vibration.Source is IEntity entity ? Id(entity, this.ids) : null,
            });
        }

        private void ObservePackets()
        {
            foreach (var packet in this.Client.SentPackets.Skip(this.seenPackets))
            {
                switch (packet)
                {
                    case EntityEventPacket entityEvent:
                        this.order.Add($"event:{entityEvent.Event}");
                        this.events.Add(new JsonArray(entityEvent.EntityId, (int)entityEvent.Event));
                        break;
                    case BlockEventPacket block:
                        this.order.Add($"blockEvent:{this.packets.Count}");
                        var blockEvent = BlockEvent(
                            block.Position,
                            block.BlockType,
                            block.ActionId,
                            block.ActionParam);
                        this.packets.Add(blockEvent);
                        break;
                    case LevelEventPacket levelEvent:
                        this.order.Add($"levelEvent:{this.packets.Count}");
                        this.packets.Add(new JsonObject
                        {
                            ["kind"] = "levelEvent",
                            ["event"] = levelEvent.Type,
                            ["data"] = levelEvent.Data,
                            ["position"] = Vector(levelEvent.Position),
                        });
                        break;
                    case SoundPacket sound:
                        this.order.Add($"sound:{sound.SoundLocation}");
                        var coordinates = sound.SoundPosition;
                        var row = Sound(sound.SoundLocation, sound.Volume, sound.Pitch, sound.Seed);
                        row["source"] = Category(sound.Category);
                        row["position"] = new JsonArray(coordinates.X / 8d, coordinates.Y / 8d, coordinates.Z / 8d);
                        this.sounds.Add(row);
                        break;
                    case SoundEntityPacket sound:
                        this.order.Add($"sound:{sound.SoundLocation}");
                        var entitySound = Sound(sound.SoundLocation, sound.Volume, sound.Pitch, sound.Seed);
                        entitySound["source"] = Category(sound.Category);
                        entitySound["entity"] = sound.EntityId;
                        this.sounds.Add(entitySound);
                        break;
                }
            }

            this.seenPackets = this.Client.SentPackets.Count;
        }

        public void Dispose()
        {
            this.world.GameEventQueued = null;
            foreach (var ticket in this.tickets)
            {
                ticket.Dispose();
            }
        }
    }

    private static string Category(SoundCategory category) =>
        category == SoundCategory.Blocks ? "block" : category.ToString().ToLowerInvariant();

    private static JsonObject BlockEvent(Vector position, int block, int action, int data) => new()
    {
        ["kind"] = "blockEvent",
        ["block"] = BlocksRegistry.GetDefault(block).UnlocalizedName,
        ["position"] = Vector(position),
        ["event"] = action,
        ["data"] = data,
    };

    private static string Status(BrainBehavior behavior) => behavior.IsRunning ? "RUNNING" : "STOPPED";

    // No capture holds the text of an unknown code, so it fails the comparison and names the code.
    private static string GolemState(int state) => state switch
    {
        0 => "idle",
        1 => "getting_item",
        2 => "getting_no_item",
        3 => "dropping_item",
        4 => "dropping_no_item",
        _ => $"unknown animation code {state}",
    };

    private static IBlock ReadBlockState(string specification)
    {
        var start = specification.IndexOf('[');
        if (start < 0)
            return BlocksRegistry.Get(specification);

        var block = BlocksRegistry.Get(specification[..start]);
        foreach (var property in specification[(start + 1)..^1].Split(','))
        {
            var separator = property.IndexOf('=');
            block = block.WithProperty(property[..separator], property[(separator + 1)..]);
        }

        return block;
    }

    private static string State(IBlock block)
    {
        var properties = new[] { "copper_golem_pose", "facing", "type", "waterlogged" }
            .Select(name => (Name: name, Value: block.GetProperty(name)))
            .Where(property => property.Value is not null)
            .Select(property => $"{property.Name}={property.Value}").ToArray();
        var name = $"Block{{{block.UnlocalizedName}}}";
        return properties.Length == 0 ? name : $"{name}[{string.Join(",", properties)}]";
    }

    private static ItemStack? ReadStack(JsonElement spec)
    {
        if (spec.ValueKind == JsonValueKind.Null)
            return null;

        var item = ItemsRegistry.Get(spec.GetProperty("id").GetString()!);
        var count = spec.GetProperty("count").GetInt32();
        if (!spec.TryGetProperty("components", out var components))
            return new ItemStack(item, count);

        var patch = components.EnumerateObject().Select(property => property.Name switch
        {
            "minecraft:custom_name" => ComponentBuilder.CustomName with
            {
                Value = ChatMessage.Simple(property.Value.GetString()!),
            },
            _ => throw new InvalidDataException($"Unknown stack component {property.Name}"),
        });
        return new ItemStack(item, count, patch);
    }

    private static JsonObject? Stack(ItemStack? stack)
    {
        if (stack is null or { IsAir: true } or { Count: <= 0 })
            return null;

        var row = new JsonObject
        {
            ["id"] = stack.Holder.UnlocalizedName,
            ["count"] = stack.Count,
        };
        var components = new JsonObject();
        if (stack.CustomName is ChatMessage name)
            components["minecraft:custom_name"] = name.Text;
        if (stack.Damage != 0)
            components["minecraft:damage"] = stack.Damage;
        if (components.Count > 0)
            row["components"] = components;

        return row;
    }

    private static JsonObject ObserveBrain(MobBrain brain, Dictionary<IEntity, int> ids)
    {
        var memories = new JsonObject();
        foreach (var key in Observed)
        {
            memories[key.Identifier] = Memory(brain.Mob, key, ids);
        }

        var sensors = new JsonObject();
        foreach (var sensor in brain.Sensors)
        {
            var name = sensor switch
            {
                NearestLivingEntitiesSensor => "minecraft:nearest_living_entities",

                HurtBySensor => "minecraft:hurt_by",

                _ => throw new InvalidDataException($"Unknown copper golem sensor {sensor.GetType().Name}"),
            };
            sensors[name] = sensor.TicksUntilScan;
        }

        return new JsonObject
        {
            ["activity"] = brain.Activity?.Name,
            ["running"] = new JsonArray([.. brain.RunningSlots()
                .Select(slot => (JsonNode)JsonValue.Create($"{slot.Priority}:{slot.Activity.Name}:{slot.Index}")!)]),
            ["memories"] = memories,
            ["activities"] = new JsonArray([.. new[] { BrainActivity.Core, BrainActivity.Idle }
                .Where(brain.IsActive).Select(activity => (JsonNode)JsonValue.Create(activity.Name)!)]),
            ["sensors"] = sensors,
        };
    }

    private static JsonNode MemoryValue(object value, Dictionary<IEntity, int> ids) => value switch
    {
        bool flag => JsonValue.Create(flag),
        int number => JsonValue.Create(number),
        long number => JsonValue.Create(number),
        Guid uuid => JsonValue.Create(uuid.ToString()),
        GlobalPos global => new JsonObject
        {
            ["dimension"] = global.Dimension,
            ["position"] = Vector(global.Pos),
        },
        IEntity entity => JsonValue.Create(Id(entity, ids)),
        VisibleLivingEntities visible => new JsonArray([.. visible.Nearby
            .Select(entity => MemoryValue(entity, ids))]),
        IReadOnlySet<GlobalPos> positions => new JsonArray([.. positions
            .OrderBy(position => position.Dimension, StringComparer.Ordinal)
            .ThenBy(position => position.Pos.Y)
            .ThenBy(position => position.Pos.Z)
            .ThenBy(position => position.Pos.X)
            .Select(position => MemoryValue(position, ids))]),
        IEnumerable collection => new JsonArray([.. collection.Cast<object>().Select(item => MemoryValue(item, ids))]),
        Obsidian.API.Entities.DamageSource source => JsonValue.Create(source.Type),
        WalkTarget walk => ObserveWalk(walk, ids),
        PositionTarget target => ObserveTarget(target, ids),
        VectorD position => Vector(position),
        _ => throw new InvalidDataException($"Unobserved copper golem memory value {value}"),
    };

    // Vanilla's memory and navigation share one path and its cursor. Obsidian's memory keeps a copy of the nodes and no
    // cursor, so the caller passes navigation's.
    private static JsonObject PathMemory(MemoryPath path, int next) => new()
    {
        ["nodes"] = new JsonArray([.. path.Nodes.Select(node => (JsonNode)Vector(node))]),
        ["next"] = next,
        ["reached"] = path.CanReach,
        ["target"] = Vector(path.Target),
    };

    private static JsonObject ObserveWalk(WalkTarget walk, Dictionary<IEntity, int> ids)
    {
        var target = ObserveTarget(walk.Target, ids);
        target["speed"] = walk.Speed;
        target["closeEnough"] = walk.CloseEnoughDistance;
        return target;
    }

    private static JsonObject ObserveTarget(PositionTarget target, Dictionary<IEntity, int> ids)
    {
        var position = AnimalBehaviors.PositionOf(target);
        var row = new JsonObject
        {
            ["kind"] = target is PositionTarget.Entity ? "entity" : "block",
            ["block"] = Vector(position.Floor()),
            ["position"] = Vector(position),
        };
        if (target is PositionTarget.Entity entity)
        {
            row["entity"] = Id(entity.Target, ids);
            row["trackEyeHeight"] = entity.TrackEyeHeight;
            row["block"] = Vector(entity.Target.Position.Floor());
        }

        return row;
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

        // The capture builds its single blocks before its fills, so a fill wins where the two overlap.
        if (input.TryGetProperty("blocks", out var blocks))
        {
            foreach (var coordinates in blocks.EnumerateArray())
            {
                var position = ReadBlock(coordinates);
                world.GetLoadedChunk(position.X >> 4, position.Z >> 4)!.SetBlock(position, BlocksRegistry.Sandstone);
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
            ["arrows"] = CountArrows((AbstractLevel)mob.Level),
            ["meleePathDelay"] = MeleePathDelay(mob),

            // The capture writes null for every mob but a happy ghast.
            ["stillTimeout"] = mob is HappyGhast ghast ? ghast.StillTimeout : null,
            ["brain"] = mob.Brain is MobBrain brain ? ObserveBrain(brain, ids) : null
        };
    }

    // Vanilla's arrows of every kind, tridents included, in the box the capture counts them in. The capture counts
    // AbstractArrow, which a wither skull and a shulker bullet aren't; here both inherit Arrow.
    private static int CountArrows(AbstractLevel level)
    {
        var area = new BoundingBox(new VectorD(-64, 0, -64), new VectorD(64, 128, 64));
        return level.SnapshotEntities()
            .OfType<Arrow>()
            .Where(arrow => arrow is not (WitherSkull or ShulkerBullet))
            .Count(arrow => MobTerrain.Overlaps(area, arrow.BoundingBox));
    }

    // The capture writes null for a mob with no melee goal, and a copper golem has none in vanilla. The goal keeps its
    // delay private here, so a mob that did have one gets a text no capture holds.
    private static JsonNode? MeleePathDelay(Mob mob)
    {
        var hasMeleeGoal = mob.ActionGoals.Entries.Any(entry => entry.Goal is MeleeAttackGoal);
        return hasMeleeGoal ? JsonValue.Create("has a melee goal") : null;
    }

    private static int Id(IEntity entity, Dictionary<IEntity, int> ids) =>
        ids.TryGetValue(entity, out var id) ? id : entity.EntityId;

    // Unregistered is null, registered and empty is "absent", and a value comes with its time to live (null when
    // it never expires).
    private static JsonNode? Memory(Mob mob, MemoryKey key, Dictionary<IEntity, int> ids)
    {
        var memories = mob.MemoryStore;
        if (!memories.IsRegistered(key))
            return null;

        var value = memories.Peek(key);
        if (value is null)
            return JsonValue.Create("absent");

        var observed = value is MemoryPath path
            ? PathMemory(path, mob.NavigationBackend.NextNodeIndex)
            : MemoryValue(value, ids);
        return new JsonObject
        {
            ["value"] = observed,
            ["ttl"] = memories.GetTimeToLive(key)
        };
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
            var skipsOrigin = IsHurtSoundWithOtherOrigin(expected, actual, field);

            foreach (var property in expected.EnumerateObject())
            {
                if (skipsOrigin && property.Name == "position")
                    continue;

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
                if (skipsOrigin && property.Name == "entity")
                    continue;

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

        var equal = expected.ValueKind switch
        {
            JsonValueKind.Number => NumbersEqual(expected, actual),
            JsonValueKind.String when field.EndsWith(".stateSnbt", StringComparison.Ordinal)
                || field.EndsWith(".chestNbt", StringComparison.Ordinal) =>
                Snbt.Write(SnbtReader.ReadCompound(expected.GetString()!)) == actual.GetString(),
            JsonValueKind.String => expected.GetString() == actual.GetString(),
            _ => expected.GetRawText() == actual.GetRawText(),
        };
        if (!equal)
            differences.Add($"{field}: vanilla={Format(expected)}, Obsidian={Format(actual)}");
    }

    // The hurt sound packet origin exclusion: vanilla's sound has a position where Obsidian's follows the golem.
    private static bool IsHurtSoundWithOtherOrigin(JsonElement expected, JsonElement actual, string field)
    {
        if (!field.Contains(".sounds[", StringComparison.Ordinal) || !expected.TryGetProperty("id", out var sound))
            return false;

        return sound.GetString() == "minecraft:entity.copper_golem.hurt"
            && expected.TryGetProperty("position", out _)
            && actual.TryGetProperty("entity", out _);
    }

    // Integers compare exactly; other numbers as doubles, which every float the rows hold converts to exactly.
    private static bool NumbersEqual(JsonElement expected, JsonElement actual)
    {
        if (expected.TryGetInt64(out var expectedInteger) && actual.TryGetInt64(out var actualInteger))
            return expectedInteger == actualInteger;

        return expected.GetDouble() == actual.GetDouble();
    }

    private static string Format(JsonElement value) => JsonSerializer.Serialize(value);

    private static VectorD ReadVector(JsonElement values) =>
        new(values[0].GetDouble(), values[1].GetDouble(), values[2].GetDouble());

    private static Vector ReadBlock(JsonElement values) =>
        new(values[0].GetInt32(), values[1].GetInt32(), values[2].GetInt32());

    private static IReadOnlyList<int> DropMovementSteps(JsonObject expected)
    {
        var stepDraws = expected["soundStepDraws"]!.AsArray().Select(draw => draw!.GetValue<int>()).ToArray();
        var draws = expected["soundRandomDraws"]!.AsArray();
        foreach (var draw in stepDraws.OrderDescending())
        {
            draws.RemoveAt(draw);
        }

        expected.Remove("soundStepDraws");
        var sounds = expected["sounds"]!.AsArray();
        var gameEvents = expected["gameEvents"]!.AsArray();
        var order = expected["broadcastOrder"]!.AsArray();
        var soundIndex = 0;
        var eventIndex = 0;
        for (var index = 0; index < order.Count;)
        {
            var entry = order[index]!.GetValue<string>();
            if (entry.StartsWith("sound:", StringComparison.Ordinal))
            {
                var sound = sounds[soundIndex]!["id"]!.GetValue<string>();
                Assert.Equal($"sound:{sound}", entry);
                if (sound.EndsWith(".step", StringComparison.Ordinal))
                {
                    sounds.RemoveAt(soundIndex);
                    order.RemoveAt(index);
                    continue;
                }

                soundIndex++;
            }
            else if (entry.StartsWith("gameEvent:", StringComparison.Ordinal))
            {
                var originalIndex = int.Parse(entry.AsSpan("gameEvent:".Length));
                if (gameEvents[originalIndex]!["event"]!.GetValue<string>() == "minecraft:step")
                {
                    order.RemoveAt(index);
                    continue;
                }

                order[index] = $"gameEvent:{eventIndex++}";
            }

            index++;
        }

        for (var index = gameEvents.Count - 1; index >= 0; index--)
        {
            if (gameEvents[index]!["event"]!.GetValue<string>() == "minecraft:step")
                gameEvents.RemoveAt(index);
        }

        return stepDraws;
    }

    private static JsonDocument ReadFixture([CallerFilePath] string source = "")
    {
        var path = Path.Join(Path.GetDirectoryName(source), "Assets", "copper_golem_ticks.json");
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
