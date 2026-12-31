#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Obsidian.API;
using Obsidian.API.AI;
using Obsidian.API.Inventory;
using Obsidian.API.Loot;
using Obsidian.API.Registries;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.Entities;
using Obsidian.Entities.AI.Brain;
using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.Registries;
using Obsidian.WorldData;
using Xunit;

namespace Obsidian.Tests;

// What only the farm fixture has: inventories, loose items and pickups, the crop loot sequences and the timeline.
public sealed partial class VillagerPoiReplay
{
    // More than any row's drops take, so a sequence that left its stream ends the search for its draws.
    private const int MaxLootDraws = 64;

    // The id vanilla gave the first entity each scenario made by itself, which is one later in the trade fixture.
    private const int FirstNativeId = 3;
    private const int FirstNativeTradeId = 4;

    // The controls the timeline marks, by Obsidian's name of each.
    private static readonly Dictionary<string, string> markedControls = new()
    {
        ["work_at_composter"] = "work_at_composter",
        ["harvest_farmland"] = "harvest_farmland",
        ["use_bonemeal"] = "use_bonemeal",
        ["stroll_to_poi_list:secondary_job_site"] = "stroll_to_secondary_job_site",
        ["go_to_wanted_item"] = "go_to_wanted_item",
        ["look_and_follow_trading_player_sink"] = "look_and_follow_trading_player_sink",
        ["show_trades_to_player"] = "show_trades_to_player",
        ["trade_with_villager"] = "trade_with_villager",
    };

    /// <summary>
    /// A row's dispatches, control starts and stops, draws and emissions, in the order they happened.
    /// </summary>
    private sealed class Timeline
    {
        private readonly Dictionary<BrainBehavior, int> tries = [];

        /// <summary>Adds what happened since the last entry but can only be seen afterwards.</summary>
        public Action? CatchUp { get; set; }

        public JsonArray Entries { get; private set; } = [];

        public void Clear()
        {
            this.CatchUp?.Invoke();
            this.Entries = [];
        }

        public void Add(params JsonNode?[] entry)
        {
            this.CatchUp?.Invoke();
            this.Append(entry);
        }

        /// <summary>Adds an entry without catching up first, as catching up does.</summary>
        public void Append(params JsonNode?[] entry) => this.Entries.Add(new JsonArray(entry));

        /// <summary>A random with a source's label, whose every draw is an entry.</summary>
        public TickRandom Record(string source, TickRandom random)
        {
            random.Drawn = (bits, value) => this.Add("draw", source, new JsonArray(bits, value));
            return random;
        }

        /// <summary>
        /// Marks a control's starts and stops. A start's place is where the attempt that succeeded began, before its
        /// draws.
        /// </summary>
        public void Watch(BrainBehavior control, int actor)
        {
            if (!markedControls.TryGetValue(control.Name, out var name))
                return;

            control.Watcher = (_, step) =>
            {
                switch (step)
                {
                    case BehaviorStep.Trying:
                        this.CatchUp?.Invoke();
                        this.tries[control] = this.Entries.Count;
                        break;

                    case BehaviorStep.Started:
                        this.Entries.Insert(this.tries[control], new JsonArray("start", name, actor));
                        break;

                    case BehaviorStep.Stopping:
                        this.Add("stop", name, actor);
                        break;
                }
            };
        }
    }

    private sealed partial class ScenarioRun
    {
        private readonly Timeline timeline = new();
        private readonly List<int> itemDispatch = [];
        private readonly Dictionary<string, Seed128Bit> lootStates = [];
        private JsonArray itemTakes = [];
        private int nativeIds;

        private void ResetFarmTraces()
        {
            this.timeline.Clear();
            this.itemDispatch.Clear();
            this.itemTakes = [];
        }

        private void ApplyFarmRules()
        {
            if (input.TryGetProperty("mobGriefing", out var griefing))
                this.world.LevelData.GameRules["mob_griefing"] = griefing.GetBoolean() ? "true" : "false";
        }

        // The crop loot tables' sequences, from the start of each. Their draws show in how far they have moved.
        private void UseLootSequences()
        {
            if (!input.TryGetProperty("lootTables", out var tables))
                return;

            BlockLoot.UseSequences(this.world, new RandomSequences(root.GetProperty("lootSeed").GetInt64()));
            foreach (var table in tables.EnumerateArray())
            {
                var sequence = table.GetString()!;
                this.lootStates[sequence] = this.SequenceState(sequence);
            }

            this.timeline.CatchUp = this.AddLootDraws;
        }

        private void AddLootDraws()
        {
            foreach (var (sequence, before) in this.lootStates.ToArray())
            {
                foreach (var draw in this.DrawsSince(sequence, before, MaxLootDraws))
                {
                    this.timeline.Append("draw", sequence, draw);
                }

                this.lootStates[sequence] = this.SequenceState(sequence);
            }
        }

        // The capture's player draws its UUID and yaw as every living entity does, before the villagers are made.
        private void DrawObserver()
        {
            if (!this.isFarm)
                return;

            var seed = root.GetProperty("playerSeed").GetInt64();
            TakeUuidAndYawDraws(this.timeline.Record("player", new TickRandom(seed)));
        }

        private static void FillInventory(Villager villager, JsonElement spec)
        {
            if (!spec.TryGetProperty("inventory", out var inventory))
                return;

            foreach (var entry in inventory.EnumerateArray())
            {
                villager.Inventory[entry.GetProperty("slot").GetInt32()] = ReadStack(entry);
            }
        }

        // The scenario's own loose items. Vanilla's constructor also draws how far into its bobbing one starts, and its
        // yaw.
        private void AddItems()
        {
            if (!input.TryGetProperty("items", out var items))
                return;

            foreach (var spec in items.EnumerateArray())
            {
                var random = this.StartDropRandom();
                random.NextFloat();
                random.NextFloat();

                var item = new ItemEntity
                {
                    Level = this.world,
                    EntityId = spec.GetProperty("id").GetInt32(),
                    Position = ReadPoint(spec.GetProperty("position")),
                    Item = ReadStack(spec),
                    PickupDelay = spec.TryGetProperty("pickupDelay", out var delay) ? delay.GetInt32() : 0
                };
                Assert.True(this.world.TrySpawnEntity(item));
                this.tickOrder.Add(item);
            }
        }

        // Obsidian asks for a drop's random as it makes one: it gets vanilla's id, which decides when it moves at rest,
        // and ticks from the next row on.
        private TickRandom AdoptDrop(ItemEntity drop)
        {
            drop.EntityId = (this.isTrade ? FirstNativeTradeId : FirstNativeId) + this.nativeIds++;
            this.tickOrder.Add(drop);
            return this.StartDropRandom();
        }

        // The next drop's stream, after the UUID vanilla's constructor draws from it.
        private TickRandom StartDropRandom()
        {
            var seed = root.GetProperty("dropSeed").GetInt64() + this.dropsCreated++;
            var random = this.timeline.Record($"drop:{seed}", new TickRandom(seed));
            random.NextLong();
            random.NextLong();
            return random;
        }

        private void MarkDispatch(Entity entity)
        {
            var isItem = entity is ItemEntity;
            if (isItem)
                this.itemDispatch.Add(entity.EntityId);

            this.timeline.Add("dispatch", isItem ? "item" : "villager", entity.EntityId);
        }

        private void AddItemTake(TakeItemEntityPacket sent)
        {
            this.timeline.Add("emit", $"takeItem:{this.itemTakes.Count}");
            this.itemTakes.Add(new JsonArray(sent.CollectedEntityId, sent.CollectorEntityId, sent.PickupItemCount));
        }

        private void SetSecondarySites(JsonElement action)
        {
            var sites = action.GetProperty("sites")
                .EnumerateArray()
                .Select(site => new GlobalPos
                {
                    Dimension = site.GetProperty("dimension").GetString()!,
                    Pos = ReadBlock(site.GetProperty("pos"))
                })
                .ToArray();

            this.ActorOf(action).Villager.MemoryStore.Set(VanillaMemories.SecondaryJobSite, sites);
        }

        private void SetItemCooldown(JsonElement action)
        {
            var ticks = action.GetProperty("ttl").GetInt32();
            this.ActorOf(action).Villager.MemoryStore.Set(VanillaMemories.ItemPickupCooldownTicks, ticks, ticks);
        }

        private void ClearTargets(JsonElement action)
        {
            var memories = this.ActorOf(action).Villager.MemoryStore;
            memories.Erase(VanillaMemories.WalkTarget);
            memories.Erase(VanillaMemories.LookTarget);
        }

        // The fields the farm fixture adds to the spawn snapshot and to every row.
        private void ObserveFarmFields(JsonObject row)
        {
            if (!this.isFarm)
                return;

            var items = this.world.SnapshotEntities()
                .OfType<ItemEntity>()
                .OrderBy(item => item.EntityId)
                .Select(item => (JsonNode)new JsonObject
                {
                    ["id"] = item.EntityId,
                    ["stack"] = Stack(item.Item),
                    ["position"] = Point(item.Position),
                    ["motion"] = Point(item.Motion),
                    ["pickupDelay"] = item.PickupDelay,
                    ["age"] = item.Age
                });
            row["items"] = new JsonArray([.. items]);

            row["itemTakes"] = this.itemTakes.DeepClone();
            row["itemDispatch"] = new JsonArray([.. this.itemDispatch.Select(id => (JsonNode)id)]);

            this.timeline.CatchUp?.Invoke();
            row["farmTimeline"] = this.timeline.Entries.DeepClone();
        }

        // The fields the farm fixture adds to each villager.
        private void ObserveFarmActor(JsonObject row, Villager villager)
        {
            if (!this.isFarm)
                return;

            var slots = Enumerable.Range(0, VillagerInventory.SlotCount)
                .Select(slot => Stack(villager.Inventory[slot]));
            row["inventory"] = new JsonArray([.. slots]);
            row["mainHand"] = Stack(villager.GetEquipment(EquipmentSlot.MainHand));

            var cooldown = VanillaMemories.ItemPickupCooldownTicks;
            row["brain"]!["memories"]![cooldown.Identifier] = Memory(villager.MemoryStore, cooldown);
        }
    }

    private static ItemStack ReadStack(JsonElement spec)
    {
        var stack = ItemsRegistry.GetSingleItem($"minecraft:{spec.GetProperty("item").GetString()}");
        stack.Count = spec.GetProperty("count").GetInt32();
        return stack;
    }

    private static JsonObject? Stack(ItemStack stack) => stack.IsAir
        ? null
        : new JsonObject
        {
            ["item"] = stack.Holder.UnlocalizedName,
            ["count"] = stack.Count
        };

    // The capture names the Java method behind some of the level's draws, which only helps to read it.
    private static void DropCallSites(JsonObject row)
    {
        if (row["farmTimeline"] is not JsonArray timeline)
            return;

        foreach (var entry in timeline.Select(entry => entry!.AsArray()).Where(entry => entry.Count > 3))
        {
            entry.RemoveAt(3);
        }
    }
}
