#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Obsidian.API;
using Obsidian.API.AI;
using Obsidian.API.Inventory;
using Obsidian.API.Loot;
using Obsidian.API.Utilities;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.Entities;
using Obsidian.Entities.AI.Brain;
using Obsidian.Nbt;
using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.Registries;
using Obsidian.Tests.Fakes;
using Obsidian.WorldData;
using Xunit;
using Xunit.Sdk;

namespace Obsidian.Tests;

public sealed partial class PiglinBrainReplay
{
    private static readonly Fixture ItemFixture = new("piglin_item_ticks.json",
    [
        "piglin_ingot_walk_and_barter",
        "piglin_barter_without_visible_player",
        "piglin_ingot_from_player",
        "piglin_loved_gold_worn_and_stored",
        "piglin_nuggets_and_full_inventory",
        "piglin_food_and_cooldown",
        "piglin_weapon_and_armor_replacement",
        "piglin_baby_ingots",
        "piglin_hit_while_admiring",
        "piglin_unreachable_ingot",
        "piglin_ingot_moved_and_removed",
        "piglin_item_death_drops",
        "piglin_item_reload",
        "piglin_pickup_disabled",
    ]);

    private static readonly MemoryKey[] ItemMemories =
    [
        VanillaMemories.NearestVisibleWantedItem,
        VanillaMemories.AdmiringItem,
        VanillaMemories.AdmiringDisabled,
        VanillaMemories.TimeTryingToReachAdmireItem,
        VanillaMemories.DisableWalkToAdmireItem,
        VanillaMemories.ItemPickupCooldownTicks,
        VanillaMemories.AteRecently,
    ];

    // Equipment and its drop chances are saved under Obsidian's own tag, which AddSavedEquipment reads.
    private static readonly string[] ItemTags = ["Inventory", "CanPickUpLoot", "PersistenceRequired"];

    private static JsonObject SavedItems(NbtCompound saved)
    {
        var row = new JsonObject();
        foreach (var tag in ItemTags)
        {
            if (saved.HasTag(tag))
                row[tag] = PlainNbt(saved[tag]);
        }

        AddSavedEquipment(saved, row);
        return row;
    }

    /// <summary>
    /// Follows the level's own random sequence for barter rolls. A sequence shows neither its draws nor its state, so
    /// this draws the sequence's next value, looks how far along the declared stream that value is, and puts the
    /// sequence back there. A roll from any other random leaves the sequence where it was.
    /// </summary>
    private sealed class BarterStream
    {
        // Far more than the two or three draws a roll takes.
        private const int MaxFrameDraws = 256;

        private readonly World world;
        private readonly string sequence;
        private readonly long worldSeed;
        private JsonArray frameDraws = [];
        private ulong low;
        private ulong high;
        private int taken;

        public BarterStream(World world, string sequence, long worldSeed)
        {
            this.world = world;
            this.sequence = sequence;
            this.worldSeed = worldSeed;
            var seed = RandomSupport.UpgradeSeedTo128BitUnmixed(worldSeed)
                .Xor(RandomSupport.SeedFromHashOf(sequence))
                .Mixed();
            this.low = unchecked((ulong)seed.SeedLo);
            this.high = unchecked((ulong)seed.SeedHi);
            this.Install();
        }

        /// <summary>
        /// The level's other declared sequences. <see cref="TakeDraws"/> reads them along with this one, since putting one
        /// sequence back replaces them all.
        /// </summary>
        public IReadOnlyList<BarterStream> SharesLevelWith { get; set; } = [];

        public string Sequence => this.sequence;

        /// <summary>The values <see cref="TakeDraws"/> last found drawn from this sequence.</summary>
        public JsonArray FrameDraws => this.frameDraws.DeepClone().AsArray();

        public JsonArray State => new(unchecked((long)this.low), unchecked((long)this.high));

        public JsonObject Declaration => new()
        {
            ["sequence"] = this.sequence,
            ["worldSeed"] = this.worldSeed,
            ["state"] = this.State,
        };

        /// <summary>The values drawn from the sequence since the last call.</summary>
        public JsonArray TakeDraws()
        {
            this.Follow();
            foreach (var other in this.SharesLevelWith)
                other.Follow();

            this.Install();
            return this.FrameDraws;
        }

        private void Follow()
        {
            var next = BlockLoot.SequencesFor(this.world).Get(this.sequence).NextLong();
            var draws = new JsonArray();
            while (this.NextValue() != next)
            {
                if (draws.Count == MaxFrameDraws)
                    throw new InvalidDataException($"The level's {this.sequence} sequence left its declared stream");

                draws.Add(this.NextValue());
                this.Advance();
            }

            this.taken += draws.Count;
            this.frameDraws = draws;
        }

        private void Install()
        {
            var sequences = new RandomSequences(this.worldSeed);
            foreach (var stream in this.SharesLevelWith.Prepend(this))
                sequences.Get(stream.sequence).ConsumeCount(stream.taken);

            BlockLoot.UseSequences(this.world, sequences);
        }

        // The output and the step of xoroshiro128++, the generator below every random sequence.
        private long NextValue() =>
            unchecked((long)(BitOperations.RotateLeft(this.low + this.high, 17) + this.low));

        private void Advance()
        {
            var mixed = this.high ^ this.low;
            this.low = BitOperations.RotateLeft(this.low, 49) ^ mixed ^ (mixed << 21);
            this.high = BitOperations.RotateLeft(mixed, 28);
        }
    }

    private sealed partial class ScenarioRun
    {
        private readonly Dictionary<Entity, int> joinOrder = new(ReferenceEqualityComparer.Instance);
        private BarterStream? barter;
        private JsonArray itemPackets = [];
        private JsonArray? carriedAfterActions;
        private string? tickFailure;

        private bool ItemTrace { get; } = input.TryGetProperty("itemTrace", out var trace) && trace.GetBoolean();

        private void PrepareItemReplay()
        {
            this.nextItemSeed = input.GetProperty("itemSeed").GetInt64();
            foreach (var actor in this.order)
                this.Join(actor.Mob);

            var declared = input.GetProperty("barterSequence");
            this.barter = new BarterStream(
                this.world,
                declared.GetProperty("sequence").GetString()!,
                input.GetProperty("barterSeed").GetInt64());
            this.Report.Compare(0, "barterSequence", ReadNode(input, "barterSequence"), this.barter.Declaration);
            this.PrepareHuntReplay();
        }

        // Vanilla reports an item once more in the frame that removed it.
        private void StartItemFrame()
        {
            this.drops.RemoveAll(item => item.Removed);
            this.itemPackets = [];
            this.carriedAfterActions = null;
            this.tickFailure = null;
            this.StartHuntFrame();
        }

        private async Task ApplyItemActionAsync(int tick, string? kind, JsonElement action, JsonArray results)
        {
            switch (kind)
            {
                case "item_drop":
                    this.DropDeclaredItem(action);
                    break;

                case "item_place":
                    var item = this.LooseItem(action);
                    var at = ReadVector(action.GetProperty("position"));

                    Assert.True(this.world.TryMoveEntity(item, item.Position, at));
                    await item.UpdatePositionAsync(at, item.MovementFlags);
                    item.Motion = VectorD.Zero;
                    break;

                case "item_remove":
                    await this.LooseItem(action).RemoveAsync();
                    break;
                default:
                    await this.ApplyHuntActionAsync(tick, kind, action, results);
                    break;
            }
        }

        private void DropDeclaredItem(JsonElement action)
        {
            var saved = VanillaLoot.CapturedCompound(string.Empty, action.GetProperty("stack"));
            var item = new ItemEntity
            {
                Level = this.world,
                Item = Assert.IsType<ItemStack>(saved.ItemFromNbt()),
                Position = ReadVector(action.GetProperty("position")),
                Motion = action.TryGetProperty("motion", out var motion) ? ReadVector(motion) : VectorD.Zero,
                PickupDelay = action.GetProperty("pickupDelay").GetInt32(),
            };

            // Its construction takes a place in the ID counter, then the capture gives it the declared ID. Vanilla's
            // constructor with a motion draws the start of its bobbing and its yaw, and nothing for the motion.
            var random = this.CreateBirthRandom(item);
            item.EntityId = action.GetProperty("id").GetInt32();
            random.NextFloat();
            item.Yaw = random.NextFloat() * 360;

            ItemEntity.PublishDrop(item);
            Assert.Same(item, this.world.FindEntity(item.Uuid));
        }

        private ItemEntity LooseItem(JsonElement action)
        {
            var id = action.GetProperty("id").GetInt32();
            return Assert.Single(this.drops, item => item.EntityId == id && !item.Removed);
        }

        private void FinishItemAction(JsonElement action)
        {
            var declared = action.GetProperty("kind").GetString() == "item_drop";
            this.FindItemBirths(declared ? "declared" : "action", source: null);
        }

        private void FinishItemActions(bool acted)
        {
            this.carriedAfterActions = acted ? this.ObserveCarried() : null;
            this.huntAfterActions = acted && this.HuntTrace ? this.ObserveHuntMobs() : null;
        }

        private void FindItemBirths(string phase, Mob? source)
        {
            var born = this.world.SnapshotEntities().OfType<ItemEntity>()
                .Where(item => !this.drops.Contains(item))
                .ToList();

            // A drop made without the level's entity random has only the server's identity. It gets the capture's here,
            // and its missing constructor draws stay missing.
            foreach (var item in born.Where(item => this.OffspringRandom(item) is null))
            {
                var random = NextBirthRandom(ref this.nextItemSeed);
                Assert.NotNull(random);
                this.Refile(item, random);
            }

            foreach (var item in born.OrderBy(item => item.EntityId))
            {
                this.drops.Add(item);
                this.Join(item);

                var birth = this.ObserveLooseItem(item);
                birth["phase"] = phase;
                birth["source"] = source?.EntityId;
                this.itemBirths.Add(birth);

                if (this.HuntTrace && phase == "action")
                    this.CheckAddedMotion(item);
            }
        }

        // The client is told of a block's drop with the motion it's born with, which the capture has.
        private void CheckAddedMotion(ItemEntity item)
        {
            var packets = Assert.IsType<TestClient>(this.Player.Client).SentPackets;
            var bundled = packets.OfType<BundledPacket>().SelectMany(bundle => bundle.Packets);
            var added = packets.Concat(bundled)
                .OfType<AddEntityPacket>()
                .Single(packet => packet.EntityId == item.EntityId);

            Assert.Equal(new Velocity(item.Motion.X, item.Motion.Y, item.Motion.Z), added.Velocity);
        }

        // Places are never given back, so a reloaded piglin joins behind everything already in the level.
        private void Join(Entity entity) => this.joinOrder.Add(entity, this.joinOrder.Count);

        // Vanilla ticks entities in the order they joined. The level ticks them by ID, which is the same order for IDs
        // it gave out itself, but not for the IDs the capture declares.
        private IEntity[] EntitiesToTick()
        {
            var snapshot = this.world.SnapshotEntities();
            if (!this.ItemTrace)
                return [.. snapshot];

            return
            [
                .. snapshot.OrderBy(entity =>
                    entity is Entity body ? this.joinOrder.GetValueOrDefault(body, int.MaxValue) : int.MaxValue),
            ];
        }

        // A tick that throws ends the level's tick on a server. The capture has no such field, so the frame differs by
        // it, and the scenarios after this one still run. The replay's own errors aren't Obsidian's and pass through.
        private async Task TickItemCaseEntityAsync(Entity body)
        {
            try
            {
                await body.TickAsync();
            }
            catch (Exception error) when (error is not (InvalidDataException or XunitException))
            {
                this.tickFailure ??= $"{body.EntityId} {error.GetType().Name}: {error.Message}";
            }
        }

        // Obsidian keeps no removal reason. Everything that removes an item here is a discard in vanilla: a pickup, a
        // merge, its lifetime, damage and an empty stack.
        private JsonObject ObserveLooseItem(ItemEntity item)
        {
            var row = this.ObserveItem(item);
            row["onGround"] = item.MovementFlags.HasFlag(MovementFlags.OnGround);
            row["thrower"] = item.Thrower is Guid thrower ? this.world.FindEntity(thrower)?.EntityId : null;
            if (item.Removed)
                row["removalReason"] = "DISCARDED";

            return row;
        }

        private JsonArray ObserveCarried() => new([.. this.actors.Prepend(this.lead)
            .Select(actor => actor.Mob)
            .OfType<Piglin>()
            .Select(ObserveCarried)]);

        private static JsonObject ObserveCarried(Piglin piglin)
        {
            var memories = new JsonObject();
            foreach (var key in ItemMemories)
                memories[key.Identifier["minecraft:".Length..]] = Memory(piglin.MemoryStore, key);

            return new JsonObject
            {
                ["id"] = piglin.EntityId,
                ["mainhand"] = Stack(piglin.GetEquipment(EquipmentSlot.MainHand)),
                ["offhand"] = Stack(piglin.GetEquipment(EquipmentSlot.OffHand)),
                ["inventory"] = new JsonArray([.. piglin.Inventory.Select(Stack)]),
                ["memories"] = memories,
            };
        }

        private void ObserveItemPacket(object packet)
        {
            JsonObject row;
            switch (packet)
            {
                case TakeItemEntityPacket take:
                    row = new JsonObject
                    {
                        ["kind"] = "takeItem",
                        ["collector"] = take.CollectorEntityId,
                        ["item"] = take.CollectedEntityId,
                        ["count"] = take.PickupItemCount,
                    };

                    break;
                case SwingAnimationPacket swing:
                    row = new JsonObject
                    {
                        ["kind"] = "swing",
                        ["entity"] = swing.EntityId,
                        ["hand"] = swing.Hand.ToString().ToSnakeCase().ToUpperInvariant(),
                        ["animation"] = swing.Animation.Type.ToString().ToUpperInvariant(),
                        ["duration"] = swing.Animation.Duration,
                    };

                    break;
                case SetEquipmentPacket equipment:
                    var slots = new JsonObject();
                    foreach (var entry in equipment.Equipment)
                        slots[SlotName(entry.Slot)] = Stack(entry.Item);

                    if (this.TakePairing(equipment.EntityId, slots))
                        return;

                    row = new JsonObject
                    {
                        ["kind"] = "equipment",
                        ["entity"] = equipment.EntityId,
                        ["slots"] = slots,
                    };

                    break;
                default:
                    return;
            }

            this.itemPackets.Add(row);
            this.broadcasts.Add((string)row["kind"]!);
        }

        private void AddReloadItems(JsonObject reload, NbtCompound saved, Piglin fresh)
        {
            if (!this.ItemTrace)
                return;

            reload["savedItems"] = SavedItems(saved);
            reload["loadedItems"] = SavedItems(Save(fresh));
        }

        private void AddItemObservations(JsonObject row)
        {
            if (this.barter is null)
                return;

            row["nativeTickOrder"] = this.nativeTickOrder;
            row["itemBirths"] = this.itemBirths;
            row["itemEntities"] = new JsonArray([.. this.drops.Select(this.ObserveLooseItem)]);
            row["itemPackets"] = this.itemPackets;
            row["carriedAfterActions"] = this.carriedAfterActions;
            row["carried"] = this.ObserveCarried();
            row["barterDraws"] = this.barter.TakeDraws();
            row["barterState"] = this.barter.State;
            if (this.tickFailure is not null)
                row["tickFailure"] = this.tickFailure;
        }
    }
}
