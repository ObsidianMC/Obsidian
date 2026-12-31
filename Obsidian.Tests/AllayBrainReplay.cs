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
using Obsidian.API.BlockEntities;
using Obsidian.API.BlockStates.Builders;
using Obsidian.API.ChunkData;
using Obsidian.API.Inventory;
using Obsidian.API.Inventory.DataComponents;
using Obsidian.API.Registries;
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
using Obsidian.Tests.Utilities;
using Obsidian.WorldData;
using Xunit;
using Xunit.Abstractions;

namespace Obsidian.Tests;

/// <summary>Replays the captured allay ticks through the server's entity and block-event paths.</summary>
public sealed class AllayBrainReplay(ITestOutputHelper output)
{
    private const int OffHandSlot = 45;

    private sealed record Exclusion(string Name, string Gap);

    // Vanilla's Entity.move plays a step sound per block walked, which Obsidian doesn't play, so the replay has no step
    // sound draws of Obsidian's to compare. The captured allays make none either; a capture with one would fail.
    private static readonly Exclusion StepSounds = new("step sounds", "docs/known-gaps/mob-step-sounds.md");

    // Vanilla leaves NoGravity out of a save when it's false, and Obsidian writes it.
    private static readonly Exclusion FalseNoGravity = new(
        "NoGravity saved as false",
        "docs/known-gaps/allays.md#what-the-replay-leaves-out");

    // The capture keeps only the keys in SavedFields of what vanilla saved.
    private static readonly Exclusion OtherSavedKeys = new(
        "saved keys other than the seven compared",
        "docs/known-gaps/allays.md#what-the-replay-leaves-out");

    private static readonly Exclusion[] Exclusions = [StepSounds, FalseNoGravity, OtherSavedKeys];

    // The OtherSavedKeys exclusion leaves out every key but these.
    private static readonly string[] SavedFields =
        ["Brain", "equipment", "Inventory", "listener", "DuplicationCooldown", "NoGravity", "CanPickUpLoot"];

    private static readonly MemoryKey[] Observed =
    [
        VanillaMemories.Mobs,
        VanillaMemories.NearestPlayers,
        VanillaMemories.NearestVisiblePlayer,
        VanillaMemories.NearestVisibleTargetablePlayer,
        VanillaMemories.NearestVisibleTargetablePlayers,
        VanillaMemories.Path,
        VanillaMemories.HurtBy,
        VanillaMemories.HurtByEntity,
        VanillaMemories.CantReachWalkTargetSince,
        VanillaMemories.NearestVisibleWantedItem,
        VanillaMemories.IsPanicking,
        VanillaMemories.ItemPickupCooldownTicks,
        VanillaMemories.LikedNoteblockCooldownTicks,
        VanillaMemories.LikedPlayer,
        VanillaMemories.LikedNoteblock,
        VanillaMemories.VisibleMobs,
        VanillaMemories.LookTarget,
        VanillaMemories.WalkTarget,
    ];

    [Fact]
    public async Task ReplaysCapturedVanillaAllayTicks()
    {
        using var fixture = ReadFixture();
        var root = fixture.RootElement;
        Assert.Equal("26.3", root.GetProperty("version").GetString());
        Assert.Matches("^[0-9A-Fa-f]{64}$", root.GetProperty("jarSha256").GetString()!);
        var scenarios = root.GetProperty("worldMobScenarios").EnumerateArray().ToArray();
        var names = scenarios.Select(scenario => scenario.GetProperty("name").GetString()!).ToArray();
        Assert.NotEmpty(names);
        Assert.Equal(names.Length, names.Distinct(StringComparer.Ordinal).Count());

        var failed = new List<string>();
        foreach (var (scenario, name) in scenarios.Zip(names))
        {
            var differences = new List<string>();
            try
            {
                await using var context = TestServerFactory.CreateServer($"allay-ticks-{Guid.NewGuid():N}");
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

            foreach (var difference in differences.Take(40))
            {
                output.WriteLine($"{name}: {difference}");
            }

            failed.Add($"{name} ({differences.Count}, first {differences[0]})");
        }

        var excluded = Exclusions.Select(exclusion => $"{exclusion.Name} ({exclusion.Gap})");
        output.WriteLine($"Excluded: {string.Join("; ", excluded)}");
        Assert.True(failed.Count == 0, $"Scenarios differing from vanilla: {string.Join("; ", failed)}");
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
        private readonly TickRandom soundRandom = new(root.GetProperty("soundSeed").GetInt64());
        private readonly long itemSeed = input.GetProperty("itemSeed").GetInt64();

        private readonly Dictionary<IEntity, int> ids = new(ReferenceEqualityComparer.Instance);
        private readonly List<Entity> order = [];
        private readonly List<ChildReplay> children = [];
        private readonly List<Obsidian.Entities.Player> players = [];
        private int entityCounter = root.GetProperty("entityCounter").GetInt32();
        private Allay allay = null!;
        private DataBlockEntity? jukebox;
        private List<TickRandom> gates = [];

        private TestClient Client => Assert.IsType<TestClient>(this.players[0].Client);

        public void Spawn()
        {
            PrepareArena(this.world, input);
            this.world.LevelData.GameTime = this.start;
            this.world.GrowthRandom = this.levelRandom;
            this.world.SoundSeedRandom = this.soundRandom;

            var id = root.GetProperty("entityId").GetInt32();
            var mob = Assert.IsType<Allay>(EntitySpawner.CreateMob(this.world, EntityType.Allay));
            mob.EntityId = id;
            ((MobRandom)mob.Random).UseSource(this.random);
            mob.Uuid = TakeUuidAndYawDraws(this.random, out _);
            mob.Position = ReadVector(input.GetProperty("position"));
            mob.Yaw = 0;
            mob.Pitch = 0;
            mob.LookControl.SnapHeadYaw(0);
            mob.MovementFlags |= MovementFlags.OnGround;
            mob.PersistenceRequired = true;

            Assert.True(this.world.TrySpawnEntity(mob));
            this.allay = mob;
            this.Register(mob, id);
            this.gates = SeedGates(mob, input.GetProperty("gateSeed").GetInt64());

            Compare(input.GetProperty("constructionDraws"), Draws(this.random), "constructionDraws", differences);
            CompareNode(input.GetProperty("spawnAllay"), this.ObserveAllay(this.allay), "spawnAllay", differences);
            CompareNode(input.GetProperty("spawnBrain"), ObserveBrain(mob.Brain!, this.ids), "spawnBrain", differences);

            var activityOrder = new JsonObject();
            foreach (var (priority, activities) in mob.Brain!.ActivityOrder())
            {
                activityOrder[priority.ToString()] = new JsonArray([.. activities
                    .Select(activity => (JsonNode)JsonValue.Create(activity.Name)!)]);
            }

            CompareNode(input.GetProperty("activityOrder"), activityOrder, "activityOrder", differences);
            Compare(input.GetProperty("spawnDraws"), Draws(this.levelRandom), "spawnDraws", differences);

            this.AddPlayer(root.GetProperty("playerId").GetInt32(), input.GetProperty("playerPosition"));
            if (input.TryGetProperty("secondPlayer", out var second))
                this.AddPlayer(second.GetProperty("id").GetInt32(), second.GetProperty("position"));
        }

        private void AddPlayer(int id, JsonElement position)
        {
            var index = this.players.Count + 1;
            var uuid = Guid.Parse($"00000000-0000-0000-0000-{index:D12}");
            var player = AllayBrainReplay.AddPlayer(context, $"allay-player-{index}", uuid, id, position);
            this.ids.Add(player, id);
            this.players.Add(player);
            this.entityCounter++;
        }

        public async Task TickAsync(int tick)
        {
            var expected = JsonNode.Parse(input.GetProperty("observations")[tick - 1].GetRawText())!.AsObject();
            this.StartTick(tick);

            var interactions = new JsonArray();
            var births = new JsonArray();
            var pickups = new JsonArray();
            var childBirths = new JsonArray();
            JsonObject? reload = null;

            foreach (var action in input.GetProperty("actions").EnumerateArray())
            {
                if (action.GetProperty("tick").GetInt32() == tick)
                {
                    if (action.GetProperty("kind").GetString() == "reload")
                        reload = await this.ReloadAsync(expected, tick);
                    else
                        await this.ActAsync(action, interactions, births);
                    this.ObserveNewItems(births, "action");
                    this.ObserveNewAllays(childBirths, "action");
                }
            }

            var actionDraws = this.random.Draws.Count;
            var actionLevelDraws = this.levelRandom.Draws.Count;
            await this.world.ProcessBlockEventsAsync();
            var beforeEntityLevelDraws = this.levelRandom.Draws.Count;

            // The snapshot delays the first tick of items thrown during this pass until the next pass.
            foreach (var entity in this.order.ToArray())
            {
                if (WasRemoved(entity))
                    continue;

                if (entity is Allay carrier)
                    await this.TickCarrierAsync(carrier, pickups);
                else
                    await entity.TickAsync();

                this.ObserveNewItems(births, "entity");
                this.ObserveNewAllays(childBirths, "entity");
            }

            var afterEntityLevelDraws = this.levelRandom.Draws.Count;
            await this.world.TickMobGameEventsAsync();
            await this.world.TickBlockEntitiesAsync();

            var actual = this.ObserveTick(tick, interactions, births);
            actual["pickups"] = pickups;
            actual["actionDraws"] = actionDraws;
            actual["actionLevelDraws"] = actionLevelDraws;
            actual["beforeEntityLevelDraws"] = beforeEntityLevelDraws;
            actual["afterEntityLevelDraws"] = afterEntityLevelDraws;
            if (this.children.Count > 0)
            {
                actual["allayBirths"] = childBirths;
                actual["allayChildren"] = this.ObserveChildren();
            }

            if (this.jukebox is DataBlockEntity box)
            {
                var songTick = AbstractLevel.SongTicks(box);
                actual["jukebox"] = new JsonObject
                {
                    ["position"] = Vector(box.BlockPosition),
                    ["disc"] = Stack(box.SnapshotTag<NbtCompound>("RecordItem")?.ItemFromNbt()),
                    ["playing"] = songTick.HasValue,

                    // Vanilla's song player still has a count once stopped, which the capture writes as 0. Obsidian
                    // drops the count with the song, and "playing" above tells the two apart.
                    ["songTick"] = songTick ?? 0,
                };
            }

            if (reload is not null)
                actual["reload"] = reload;
            CompareNode(JsonSerializer.SerializeToElement(expected), actual, $"tick {tick}", differences);
        }

        private void StartTick(int tick)
        {
            this.order.RemoveAll(WasRemoved);
            this.random.Draws.Clear();
            this.levelRandom.Draws.Clear();
            this.soundRandom.Draws.Clear();
            this.Client.ClearPackets();
            foreach (var gate in this.gates)
            {
                gate.Draws.Clear();
            }

            foreach (var child in this.children)
            {
                child.Random.Draws.Clear();
                foreach (var gate in child.Gates)
                {
                    gate.Draws.Clear();
                }
            }

            this.world.LevelData.GameTime = this.start + tick;
        }

        private async ValueTask TickCarrierAsync(Allay carrier, JsonArray pickups)
        {
            var stacks = this.order.OfType<ItemEntity>()
                .Where(item => !item.Removed)
                .Select(item => (Item: item, Count: item.Item.Count))
                .ToArray();

            await carrier.TickAsync();

            foreach (var (item, count) in stacks)
            {
                var remaining = item.Removed ? 0 : item.Item.Count;
                if (remaining >= count)
                    continue;

                pickups.Add(new JsonObject
                {
                    ["collector"] = this.ids[carrier],
                    ["item"] = this.ids[item],
                    ["count"] = count - remaining,
                    ["remaining"] = remaining,
                });
            }
        }

        private async ValueTask ActAsync(JsonElement action, JsonArray interactions, JsonArray births)
        {
            var player = action.TryGetProperty("player", out var index)
                ? this.players[index.GetInt32()]
                : this.players[0];

            switch (action.GetProperty("kind").GetString())
            {
                case "allay_player_hold":
                    var held = ReadHand(action) == InteractionHand.OffHand ? OffHandSlot : player.CurrentHeldItemSlot;
                    player.Inventory.SetItem(held, ReadStack(action.GetProperty("stack")));
                    break;

                case "allay_interact":
                    var hand = ReadHand(action);
                    var consumed = await this.allay.InteractAsync(player, hand);
                    interactions.Add(new JsonObject
                    {
                        ["player"] = this.ids[player],
                        ["hand"] = hand == InteractionHand.OffHand ? "OFF_HAND" : "MAIN_HAND",

                        // The capture names vanilla's result class. Obsidian only says whether the click was used.
                        ["result"] = consumed ? "Success" : "Pass",
                        ["consumesAction"] = consumed,
                    });

                    break;

                case "allay_drop":
                    this.Drop(action, births);
                    break;

                case "place":
                    player.Position = ReadVector(action.GetProperty("position"));
                    break;

                case "game_mode":
                    player.GameMode = Enum.Parse<GameMode>(action.GetProperty("mode").GetString()!, ignoreCase: true);
                    break;

                case "burn":
                    await this.allay.DamageCombatAsync(this.allay, 1, CombatDamageKind.Fire);
                    break;

                case "allay_set_block":
                    var point = ReadBlock(action.GetProperty("position"));
                    var block = BlocksRegistry.Get(action.GetProperty("block").GetString()!);
                    this.world.BlockUpdates.SetBlock(point, block,
                        BlockUpdateFlags.KnownShape | BlockUpdateFlags.SkipOnPlace);
                    break;

                case "allay_jukebox_start":
                    this.InsertRecord(action);
                    break;

                case "allay_jukebox_stop":
                    var box = Assert.IsType<DataBlockEntity>(this.jukebox);
                    this.world.StopJukebox(box.BlockPosition, box);
                    break;

                case "allay_play_note":
                    this.world.PlayNoteBlock(ReadBlock(action.GetProperty("position")), player);
                    break;

                case "allay_note_cooldown":
                    this.allay.MemoryStore.Set(VanillaMemories.LikedNoteblockCooldownTicks,
                        action.GetProperty("value").GetInt32());
                    break;

                case "allay_place":
                    this.allay.Position = ReadVector(action.GetProperty("position"));
                    this.allay.Motion = VectorD.Zero;
                    break;

                default:
                    throw new InvalidDataException($"Unknown allay action {action.GetRawText()}");
            }
        }

        private void InsertRecord(JsonElement action)
        {
            var point = ReadBlock(action.GetProperty("position"));
            var chunk = Assert.IsType<Chunk>(this.world.GetLoadedChunk(point.X >> 4, point.Z >> 4));
            var box = Assert.IsType<DataBlockEntity>(chunk.GetBlockEntity(point.X, point.Y, point.Z));
            var stack = ReadStack(action.GetProperty("stack"));

            // The fixture inserts the disc directly into the block entity, with no player inventory action.
            box.Set(stack.ToNbt("RecordItem"));
            box.Set(AbstractLevel.SongTicksField, 0L);
            this.world.BlockUpdates.SetBlock(point, BlocksRegistry.Jukebox.WithProperty("has_record", true),
                BlockUpdateFlags.Clients);
            this.world.StartJukebox(point, JukeboxSongsRegistry.GetSong(stack));
            this.jukebox = box;
        }

        private async Task<JsonObject> ReloadAsync(JsonObject expected, int tick)
        {
            var old = this.allay;
            var saved = Assert.IsType<NbtCompound>(EntityNbt.Save(old));
            var before = this.ObserveReload();
            var expectedReload = expected["reload"]!.AsObject();
            CompareSaved(expectedReload["before"]!.AsObject(), saved, $"tick {tick}.reload.before", differences);

            var fresh = Assert.IsType<Allay>(EntitySpawner.Create(EntityType.Allay, this.world));
            ((MobRandom)fresh.Random).UseSource(this.random);
            Assert.Same(fresh, EntityNbt.Restore(fresh, saved));
            fresh.EntityId = old.EntityId;

            await old.RemoveAsync();
            Assert.True(this.world.TrySpawnEntity(fresh));
            this.order.Remove(old);
            this.Register(fresh, this.ids[old]);
            this.allay = fresh;
            this.gates = SeedGates(fresh, input.GetProperty("gateSeed").GetInt64());

            var loaded = Assert.IsType<NbtCompound>(EntityNbt.Save(fresh));
            CompareSaved(expectedReload["after"]!.AsObject(), loaded, $"tick {tick}.reload.after", differences);
            CompareNbt(ParseSaved(expected["saved"]!.GetValue<string>()), saved["Brain"],
                $"tick {tick}.saved", differences);
            CompareNbt(ParseSaved(expected["loaded"]!.GetValue<string>()), loaded["Brain"],
                $"tick {tick}.loaded", differences);
            expected.Remove("saved");
            expected.Remove("loaded");
            return new JsonObject { ["before"] = before, ["after"] = this.ObserveReload() };
        }

        private JsonObject ObserveReload() => new()
        {
            ["allay"] = this.ObserveAllay(this.allay),
            ["brain"] = ObserveBrain(this.allay.Brain!, this.ids),
            ["position"] = Vector(this.allay.Position),
            ["motion"] = Vector(this.allay.Motion),
            ["rotation"] = new JsonArray((double)this.allay.Yaw, (double)this.allay.Pitch,
                (double)this.allay.LookControl.HeadYaw),
        };

        private void Drop(JsonElement action, JsonArray births)
        {
            var id = action.GetProperty("id").GetInt32();
            var rng = new TickRandom(this.itemSeed + id);
            var uuid = TakeUuidAndYawDraws(rng, out _);
            rng.NextFloat(); // The explicit-velocity constructor also draws the item's visual bob.

            var item = new ItemEntity
            {
                Level = this.world,
                EntityId = id,
                Uuid = uuid,
                Position = ReadVector(action.GetProperty("position")),
                Motion = action.TryGetProperty("motion", out var motion) ? ReadVector(motion) : VectorD.Zero,
                Item = ReadStack(action.GetProperty("stack"))!,
                PickupDelay = action.GetProperty("pickupDelay").GetInt32(),
            };

            Assert.True(this.world.TrySpawnEntity(item));
            this.Register(item, id);
            this.RegisterBirth(item, rng, births, "drop");
        }

        private void ObserveNewAllays(JsonArray births, string phase)
        {
            foreach (var child in this.world.SnapshotEntities().OfType<Allay>()
                .Where(child => !this.ids.ContainsKey(child)).OrderBy(child => child.EntityId))
            {
                this.Register(child, this.entityCounter + 1);

                // The native child keeps its UUID, but the capture seeds the constructor's yaw and sensor draws.
                var random = new TickRandom(input.GetProperty("childSeed").GetInt64());
                TakeUuidAndYawDraws(random, out var yaw);
                ((MobRandom)child.Random).UseSource(random);
                child.Yaw = yaw;
                child.LookControl.HeadYaw = yaw;
                foreach (var sensor in child.Brain!.Sensors)
                {
                    sensor.DelayStart(child.Random);
                }

                var gates = SeedGates(child, input.GetProperty("childGateSeed").GetInt64());
                this.children.Add(new ChildReplay(child, random, gates));
                var birth = this.ObserveChild(child);
                birth["phase"] = phase;
                birth["yaw"] = child.Yaw;
                birth["position"] = Vector(child.Position);
                birth["brain"] = ObserveBrain(child.Brain, this.ids);
                birth["constructionDraws"] = Draws(random);
                birth["nextRandom"] = random.Peek();
                births.Add(birth);
                random.Draws.Clear();
            }
        }

        private JsonArray ObserveChildren()
        {
            var rows = new JsonArray();
            foreach (var (child, random, gates) in this.children)
            {
                var row = ObserveMob(child, this.players[0], this.ids);
                row["allay"] = this.ObserveChild(child);
                row["brain"] = ObserveBrain(child.Brain!, this.ids);
                row["randomDraws"] = Draws(random);
                row["nextRandom"] = random.Peek();
                row["gates"] = ObserveGates(gates);
                rows.Add(row);
            }

            return rows;
        }

        // The capture's format has no UUID for a child: vanilla makes it from the child's own random before the capture
        // can seed that, so the harness takes it out of both the birth rows and the child rows.
        private JsonObject ObserveChild(Allay child)
        {
            var row = this.ObserveAllay(child);
            row.Remove("uuid");
            return row;
        }

        private sealed record ChildReplay(Allay Entity, TickRandom Random, List<TickRandom> Gates);

        private void ObserveNewItems(JsonArray births, string phase)
        {
            foreach (var item in this.world.SnapshotEntities().OfType<ItemEntity>()
                .Where(item => !this.ids.ContainsKey(item)).OrderBy(item => item.EntityId))
            {
                var id = this.entityCounter + 1;
                this.Register(item, id);
                this.RegisterBirth(item, new TickRandom(this.itemSeed + id), births, phase);
            }
        }

        private void Register(Entity entity, int id)
        {
            this.entityCounter++;
            this.ids.Add(entity, id);
            this.order.Add(entity);
        }

        private void RegisterBirth(ItemEntity item, TickRandom rng, JsonArray births, string phase)
        {
            item.RestPhase = this.ids[item];
            var row = this.ObserveItem(item);
            row["phase"] = phase;
            row["constructionDraws"] = Draws(rng);
            row["nextRandom"] = rng.Peek();
            births.Add(row);
        }

        private JsonObject ObserveTick(int tick, JsonArray interactions, JsonArray births)
        {
            // Duplicates have rows of their own, so the capture's actors and born list only mobs that are neither the
            // allay nor its duplicates. The replay registers both, which leaves any other mob in the level.
            var others = this.world.SnapshotEntities()
                .OfType<Mob>()
                .Where(mob => !this.ids.ContainsKey(mob))
                .Select(mob => mob.EntityId)
                .ToArray();

            var row = ObserveMob(this.allay, this.players[0], this.ids);
            row["gameTime"] = this.world.LevelData.GameTime;
            row["allay"] = this.ObserveAllay(this.allay);
            row["interactions"] = interactions;
            row["itemBirths"] = births;

            row["items"] = new JsonArray([.. this.order.OfType<ItemEntity>().Select(this.ObserveItem)]);
            row["players"] = new JsonArray([.. this.players.Select(this.ObservePlayer)]);
            row["actors"] = new JsonArray([.. others.Select(id => (JsonNode)JsonValue.Create(id))]);
            row["tick"] = tick;

            row["randomDraws"] = Draws(this.random);
            row["nextRandom"] = this.random.Peek();
            row["levelDraws"] = Draws(this.levelRandom);
            row["nextLevel"] = this.levelRandom.Peek();
            row["gates"] = ObserveGates(this.gates);
            row["soundRandomDraws"] = Draws(this.soundRandom);

            // The StepSounds exclusion: Obsidian draws nothing for a step, so this is a constant and not a reading.
            row["soundStepDraws"] = new JsonArray();
            row["born"] = new JsonArray([.. others.Select(id => (JsonNode)JsonValue.Create(id))]);
            row["playerPosition"] = Vector(this.players[0].Position);
            this.ObservePackets(row);
            return row;
        }

        private JsonObject ObserveAllay(Allay allay)
        {
            var control = (AllayMoveControl)allay.MoveControl;

            return new JsonObject
            {
                ["id"] = this.ids[allay],
                ["uuid"] = allay.Uuid.ToString(),
                ["tickCount"] = allay.AiTick,
                ["noGravity"] = allay.NoGravity,
                ["dancing"] = allay.Dancing,
                ["duplicationCooldown"] = allay.DuplicationCooldown,
                ["canDuplicate"] = allay.DuplicationCooldown == 0,
                ["jukebox"] = allay.Jukebox is Vector jukebox ? Vector(jukebox) : null,
                ["vibration"] = ObserveNotes(allay.Notes),
                ["reloadVibrationParticle"] = allay.Notes.ReloadVibrationParticle,
                ["mainHand"] = Stack(allay.GetEquipment(EquipmentSlot.MainHand)),
                ["offHand"] = Stack(allay.GetEquipment(EquipmentSlot.OffHand)),
                ["inventory"] = Stack(allay.Carried),
                ["flightInput"] = Vector(control.Input),
                ["lastFlightWaypoint"] = Vector(control.LastWaypoint),
                ["navigationSpeed"] = allay.NavigationBackend.Speed,
            };
        }

        private JsonObject ObserveItem(ItemEntity item) => new()
        {
            ["id"] = this.ids[item],
            ["stack"] = Stack(item.Item),
            ["position"] = Vector(item.Position),
            ["motion"] = Vector(item.Motion),
            ["pickupDelay"] = item.PickupDelay,
            ["age"] = item.Age,
            ["tickCount"] = item.TicksExisted,
            ["removed"] = item.Removed,
            ["thrower"] = item.Thrower?.ToString(),
            ["pickupTarget"] = item.PickupTarget?.ToString(),
        };

        private JsonObject ObservePlayer(Obsidian.Entities.Player player)
        {
            var inventory = new JsonArray();
            for (var slot = 9; slot < player.Inventory.Size; slot++)
            {
                if (Stack(player.Inventory.GetItem(slot)) is JsonObject item)
                {
                    inventory.Add(new JsonObject
                    {
                        ["slot"] = VanillaSlot(slot),
                        ["stack"] = item,
                    });
                }
            }

            return new JsonObject
            {
                ["id"] = this.ids[player],
                ["uuid"] = player.Uuid.ToString(),
                ["mode"] = player.GameMode.ToString().ToLowerInvariant(),
                ["position"] = Vector(player.Position),
                ["eyes"] = Vector(LookControl.EyePosition(player)),
                ["mainHand"] = Stack(player.GetHeldItem()),
                ["offHand"] = Stack(player.GetOffHandItem()),
                ["inventory"] = inventory,
            };
        }

        private void ObservePackets(JsonObject row)
        {
            var sounds = new JsonArray();
            var allayPackets = new JsonArray();
            var events = new JsonArray();
            var broadcast = new JsonArray();

            foreach (var packet in this.Client.SentPackets)
            {
                switch (packet)
                {
                    case SoundPacket sound:
                        sounds.Add(Sound(sound.SoundLocation, sound.Volume, sound.Pitch, sound.Seed));
                        broadcast.Add($"sound:{sound.SoundLocation}");
                        break;

                    case SoundEntityPacket sound:
                        sounds.Add(Sound(sound.SoundLocation, sound.Volume, sound.Pitch, sound.Seed));
                        broadcast.Add($"sound:{sound.SoundLocation}");
                        break;

                    case TakeItemEntityPacket take:
                        var id = this.PacketEntityId(take.CollectedEntityId);
                        var collector = this.PacketEntityId(take.CollectorEntityId);
                        allayPackets.Add(new JsonObject
                        {
                            ["kind"] = "takeItem",
                            ["collector"] = collector,
                            ["item"] = id,
                            ["count"] = take.PickupItemCount,
                        });

                        broadcast.Add($"takeItem:{id}");
                        break;

                    case EntityEventPacket sent:
                        events.Add(new JsonArray(this.PacketEntityId(sent.EntityId), (int)sent.Event));
                        broadcast.Add($"event:{(int)sent.Event}");
                        break;

                    case BlockEventPacket blockEvent:
                        var block = BlocksRegistry.GetDefault(blockEvent.BlockType).UnlocalizedName;
                        allayPackets.Add(new JsonObject
                        {
                            ["kind"] = "blockEvent",
                            ["block"] = block,
                            ["position"] = Vector(blockEvent.Position),
                            ["a"] = (int)blockEvent.ActionId,
                            ["b"] = (int)blockEvent.ActionParam,
                        });

                        broadcast.Add($"blockEvent:{block}");
                        break;

                    case LevelEventPacket levelEvent:
                        allayPackets.Add(new JsonObject
                        {
                            ["kind"] = "levelEvent",
                            ["event"] = levelEvent.Type,
                            ["data"] = levelEvent.Data,
                            ["position"] = Vector(levelEvent.Position),
                        });

                        broadcast.Add($"levelEvent:{levelEvent.Type}");
                        break;

                    case LevelParticlesPacket particle:
                        var type = $"minecraft:{particle.Data.ParticleType.ToString().ToSnakeCase()}";
                        allayPackets.Add(new JsonObject
                        {
                            ["kind"] = "particle",
                            ["particle"] = type,
                            ["position"] = Vector(particle.Position),
                            ["offset"] = Vector(particle.Offset),
                            ["count"] = particle.ParticleCount,
                        });

                        broadcast.Add($"particle:{type}");
                        break;
                }
            }

            row["sounds"] = sounds;
            row["allayPackets"] = allayPackets;
            row["events"] = events;
            row["broadcastOrder"] = broadcast;
        }

        private int PacketEntityId(int actualId)
        {
            foreach (var (entity, id) in this.ids)
            {
                if (entity.EntityId == actualId)
                    return id;
            }

            throw new InvalidDataException($"No captured id for the packet's entity {actualId}");
        }
    }

    private static bool WasRemoved(Entity entity) => entity is ItemEntity { Removed: true } or Mob { IsRemoved: true };

    private static void CompareSaved(JsonObject expected, NbtCompound saved, string field, List<string> differences)
    {
        var binary = ParseSaved(expected["state"]!.GetValue<string>());
        var readable = SnbtReader.ReadCompound(expected["stateSnbt"]!.GetValue<string>());
        foreach (var key in SavedFields)
        {
            saved.TryGetTag(key, out var actual);

            // The FalseNoGravity exclusion: a saved false counts as the tag vanilla leaves out.
            if (key == "NoGravity" && saved.TryGetBool(key, out var noGravity) && !noGravity)
                actual = null;

            binary.TryGetTag(key, out var binaryTag);
            readable.TryGetTag(key, out var readableTag);
            CompareNbt(binaryTag, actual, $"{field}.state.{key}", differences);
            CompareNbt(readableTag, actual, $"{field}.stateSnbt.{key}", differences);
        }

        expected.Remove("state");
        expected.Remove("stateSnbt");
    }

    private static JsonObject ObserveNotes(AllayNoteListener listener)
    {
        var selector = new JsonObject { ["tick"] = listener.CandidateTick };
        if (listener.Candidate is AllayNoteListener.Note candidate)
            selector["event"] = ObserveNote(candidate);

        var state = new JsonObject
        {
            ["selector"] = selector,
            ["event_delay"] = listener.RemainingTicks,
        };

        if (listener.InFlight is AllayNoteListener.Note current)
            state["event"] = ObserveNote(current);
        return state;
    }

    private static JsonObject ObserveNote(AllayNoteListener.Note note)
    {
        var row = new JsonObject
        {
            ["game_event"] = MobGameEvent.NoteBlockPlay.Identifier(),
            ["distance"] = note.Distance,
            ["pos"] = Vector(note.Origin),
        };

        if (note.Source is Guid source)
            row["source"] = UuidArray(source);
        if (note.ProjectileOwner is Guid owner)
            row["projectile_owner"] = UuidArray(owner);
        return row;
    }

    private static JsonArray UuidArray(Guid uuid) =>
        new([.. EntityNbt.UuidToInts(uuid).Select(part => (JsonNode)JsonValue.Create(part)!)]);

    // The capture tool's rule: the off hand when the action says so, and the main hand otherwise.
    private static InteractionHand ReadHand(JsonElement action) =>
        action.TryGetProperty("hand", out var hand) && hand.GetString() == "off"
            ? InteractionHand.OffHand
            : InteractionHand.MainHand;

    // The index vanilla's Inventory gives a slot of the player's menu from the main rows on: the hotbar comes first
    // there, and the off hand follows the armor.
    private static int VanillaSlot(int slot) => slot switch
    {
        OffHandSlot => 40,
        >= 36 => slot - 36,
        _ => slot,
    };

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

        if (stack.CustomName is ChatMessage name)
            row["components"] = new JsonObject { ["minecraft:custom_name"] = name.Text };
        return row;
    }

    private static JsonObject ObserveBrain(MobBrain brain, Dictionary<IEntity, int> ids)
    {
        var memories = new JsonObject();
        foreach (var key in Observed)
        {
            memories[key.Identifier] = Memory(brain.Mob.MemoryStore, key, ids);
        }

        var sensors = new JsonObject();
        foreach (var sensor in brain.Sensors)
        {
            var name = sensor switch
            {
                NearestLivingEntitiesSensor => "minecraft:nearest_living_entities",
                NearestPlayersSensor => "minecraft:nearest_players",
                HurtBySensor => "minecraft:hurt_by",
                NearestWantedItemSensor => "minecraft:nearest_items",
                _ => throw new InvalidDataException($"Unknown allay sensor {sensor.GetType().Name}"),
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
        MemoryPath path => new JsonArray([.. path.Nodes.Select(node => (JsonNode)Vector(node))]),
        VisibleLivingEntities visible => new JsonArray([.. visible.Nearby
            .Select(entity => MemoryValue(entity, ids))]),
        IEnumerable collection => new JsonArray([.. collection.Cast<object>().Select(item => MemoryValue(item, ids))]),
        Obsidian.API.Entities.DamageSource source => JsonValue.Create(source.Type),
        WalkTarget walk => ObserveWalk(walk, ids),
        PositionTarget target => ObserveTarget(target, ids),
        VectorD position => Vector(position),
        _ => throw new InvalidDataException($"Unobserved allay memory value {value}"),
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
    private static Guid TakeUuidAndYawDraws(TickRandom random, out float yaw)
    {
        var most = (unchecked((ulong)random.NextLong()) & 0xffff_ffff_ffff_0fffUL) | 0x4000UL;
        var least = (unchecked((ulong)random.NextLong()) & 0x3fff_ffff_ffff_ffffUL) | 0x8000_0000_0000_0000UL;
        yaw = random.NextFloat() * MathF.Tau;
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

    // The capture writes null for a mob with no melee goal, and an allay has none in vanilla. The goal keeps its delay
    // private here, so a mob that did have one gets a text no capture holds.
    private static JsonNode? MeleePathDelay(Mob mob)
    {
        var hasMeleeGoal = mob.ActionGoals.Entries.Any(entry => entry.Goal is MeleeAttackGoal);
        return hasMeleeGoal ? JsonValue.Create("has a melee goal") : null;
    }

    // The capture's ids are the scenario's, so an entity the replay never gave one can't be compared and fails here.
    private static int Id(IEntity entity, Dictionary<IEntity, int> ids) =>
        ids.TryGetValue(entity, out var id)
            ? id
            : throw new InvalidDataException($"No captured id for {entity.Type} {entity.EntityId}");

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

    private static JsonArray ObserveGates(List<TickRandom> gates) => new([.. gates.Select(ObserveGate)]);

    private static JsonNode ObserveGate(TickRandom gate) => new JsonObject
    {
        ["draws"] = Draws(gate),
        ["next"] = gate.Peek(),
    };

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
        INbtTag? expected,
        INbtTag? actual,
        string field,
        List<string> differences)
    {
        if (expected is null || actual is null)
        {
            if (expected is not null || actual is not null)
            {
                var holder = expected is null ? "Obsidian" : "vanilla";
                differences.Add($"{field}: only {holder} has it");
            }

            return;
        }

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

        if (expected is NbtList expectedList)
        {
            var actualList = (NbtList)actual;
            if (expectedList.Count != actualList.Count)
                differences.Add($"{field}: vanilla list length {expectedList.Count}, Obsidian {actualList.Count}");

            var count = Math.Min(expectedList.Count, actualList.Count);
            for (var index = 0; index < count; index++)
            {
                CompareNbt(expectedList[index], actualList[index], $"{field}[{index}]", differences);
            }

            return;
        }

        var expectedValue = NbtValue(expected);
        var actualValue = NbtValue(actual);
        if (expectedValue != actualValue)
            differences.Add($"{field}: vanilla={expectedValue}, Obsidian={actualValue}");
    }

    // NbtTag lets a string tag hold no text, which vanilla's can't, so such a tag throws instead of reading as empty.
    private static string NbtValue(INbtTag tag) => tag switch
    {
        NbtTag<bool> flag => flag.Value ? "1" : "0",
        NbtTag<byte> value => value.Value.ToString(),
        NbtTag<short> value => value.Value.ToString(),
        NbtTag<int> value => value.Value.ToString(),
        NbtTag<long> value => value.Value.ToString(),
        NbtTag<float> value => value.Value.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
        NbtTag<double> value => value.Value.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
        NbtTag<string> { Value: string text } => text,
        NbtArray<byte> array => string.Join(",", array.GetArray()),
        NbtArray<int> array => string.Join(",", array.GetArray()),
        NbtArray<long> array => string.Join(",", array.GetArray()),
        _ => throw new InvalidDataException($"Unexpected tag {tag}")
    };

    private static VectorD ReadVector(JsonElement values) =>
        new(values[0].GetDouble(), values[1].GetDouble(), values[2].GetDouble());

    private static Vector ReadBlock(JsonElement values) =>
        new(values[0].GetInt32(), values[1].GetInt32(), values[2].GetInt32());

    private static JsonDocument ReadFixture([CallerFilePath] string source = "") =>
        JsonDocument.Parse(File.ReadAllText(Path.Join(Path.GetDirectoryName(source), "Assets", "allay_ticks.json")));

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
}
