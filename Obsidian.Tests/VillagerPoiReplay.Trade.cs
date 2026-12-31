#nullable enable

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Obsidian.API;
using Obsidian.API.AI;
using Obsidian.API.Inventory;
using Obsidian.Entities;
using Obsidian.Entities.AI.Brain;
using Obsidian.Events;
using Obsidian.Nbt;
using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.WorldData;
using Xunit;

namespace Obsidian.Tests;

// What only the trade fixture has: the customer and their menu, gossip, prices, and rows that keep only a few fields.
public sealed partial class VillagerPoiReplay
{
    // Longer than any scenario runs.
    private const int HeroTicks = 100_000;

    // The slots of the trade menu.
    private const int PaymentSlot = 0;
    private const int ResultSlot = 2;

    // The meeting's shuffled one-shots. The older fixtures don't record them, and the trade fixture seeds them last.
    private const string MeetingTriggerSlot = "2:meet:0";
    private const string MeetingTrigger = "2:meet:trigger";

    // What a quiet row keeps, besides the game events its timeline points to.
    private static readonly string[] quietFields =
        ["tick", "position", "mainHand", "nextMob", "nextLevel", "farmTimeline"];

    private sealed partial class ScenarioRun
    {
        private readonly bool isTrade = root.TryGetProperty("villagerTrade", out var trade) && trade.GetBoolean();
        private JsonArray offerPackets = [];
        private int menuState;

        private JsonElement? Customer =>
            input.TryGetProperty("customer", out var customer) ? customer : null;

        private void ResetTradeTraces() => this.offerPackets = [];

        // Turns the observer into the scenario's customer, if it has one.
        private void PrepareCustomer()
        {
            if (this.Customer is not JsonElement customer)
                return;

            this.observer.GameMode = GameMode.Survival;
            this.observer.Position = ReadPoint(customer.GetProperty("position"));
            if (customer.TryGetProperty("item", out _))
                this.HoldAsCustomer(customer);

            if (customer.TryGetProperty("heroAmplifier", out var amplifier))
            {
                this.observer.AddPotionEffect(
                    (int)PotionEffect.HeroOfTheVillage - 1,
                    HeroTicks,
                    amplifier.GetInt32());
            }
        }

        private void HoldAsCustomer(JsonElement spec)
        {
            var isEmpty = !spec.TryGetProperty("item", out _);
            this.observer.Inventory.SetItem(
                this.observer.CurrentHeldItemSlot,
                isEmpty ? null : ReadStack(spec));
        }

        // The customer entered the level before the villagers, so they tick first.
        private async Task TickCustomerAsync()
        {
            if (this.Customer is not JsonElement customer
                || !customer.TryGetProperty("ticks", out var ticks)
                || !ticks.GetBoolean())
            {
                return;
            }

            this.timeline.Add("dispatch", "player", this.observer.EntityId);
            await this.observer.TickAsync();
        }

        private async Task<JsonObject?> ActAsCustomerAsync(string kind, JsonElement action)
        {
            switch (kind)
            {
                case "open_trade":
                    return await this.OpenTradeAsync(kind, this.ActorOf(action));
                case "close_menu":
                    await this.observer.CloseContainerAsync();
                    return null;

                case "player_hold":
                    this.HoldAsCustomer(action);
                    return null;
                case "player_move":
                    this.observer.Position = ReadPoint(action.GetProperty("position"));
                    return null;
                case "player_trade":
                    return await this.TradeAsync(kind, action);

                case "player_hurt":
                    await this.ActorOf(action).Villager.DamageCombatAsync(
                        this.observer,
                        action.GetProperty("amount").GetSingle(),
                        CombatDamageKind.Melee);
                    return null;
                case "cure_reputation":
                    await this.ActorOf(action).Villager.RememberAsync(ReputationEvent.Cured, this.observer);
                    return null;

                case "interaction_target":
                    var target = this.world.FindEntity(this.UuidOf(action.GetProperty("target").GetInt32()));
                    this.ActorOf(action).Villager.MemoryStore.Set(
                        VanillaMemories.InteractionTarget,
                        Assert.IsAssignableFrom<ILiving>(target));
                    return null;
                case "meeting_memory":
                    this.SetClaim(action, VanillaMemories.MeetingPoint);
                    return null;

                default:
                    throw new InvalidOperationException($"Unknown action {kind}");
            }
        }

        // What the villager starts with of gossip, about targets given by the low half of their UUIDs.
        private static void InstallGossips(Villager villager, JsonElement spec)
        {
            if (spec.TryGetProperty("lastGossipDecay", out var decayed))
                villager.LastGossipDecay = decayed.GetInt64();

            if (!spec.TryGetProperty("gossips", out var gossips))
                return;

            foreach (var gossip in gossips.EnumerateArray())
            {
                var target = UuidWithLowHalf(gossip.GetProperty("target").GetInt64());
                var type = GossipType.Named(gossip.GetProperty("type").GetString()!);
                villager.Gossips.Add(target, type!, gossip.GetProperty("value").GetInt32());
            }
        }

        private Guid UuidOf(int id) => id == ObserverId
            ? this.observer.Uuid
            : this.actors.Single(actor => actor.Villager.EntityId == id).Villager.Uuid;

        // A click that was used is heard, which tells the outcome.
        private async Task<JsonObject> OpenTradeAsync(string kind, Actor actor)
        {
            var heard = this.emissions.GameEvents.Count;
            await MainEventHandler.InteractWithEntityAsync(
                this.observer,
                actor.Villager,
                InteractionHand.MainHand);
            var isUsed = this.emissions.GameEvents.Count > heard;

            return new JsonObject
            {
                ["kind"] = kind,
                ["actor"] = actor.Villager.EntityId,
                ["outcome"] = isUsed ? "Success" : "Pass",
                ["consumesAction"] = isUsed,
                ["menu"] = this.MenuName()
            };
        }

        private async Task<JsonObject> TradeAsync(string kind, JsonElement action)
        {
            this.observer.CarriedItem = ReadStack(action);
            await this.ClickAsync(PaymentSlot);
            await this.ClickAsync(ResultSlot);

            var menu = Assert.IsType<MerchantContainer>(this.observer.OpenedContainer);
            return new JsonObject
            {
                ["kind"] = kind,
                ["carried"] = Stack(this.observer.CarriedItem ?? ItemStack.Air),
                ["payment"] = Stack(menu.GetItem(PaymentSlot) ?? ItemStack.Air)
            };
        }

        private Task ClickAsync(int slot) =>
            MenuClicks.ClickAsync(context.Server, this.observer, (short)slot, 0, ClickType.Pickup, this.menuState);

        private string? MenuName() => this.observer.OpenedContainer is MerchantContainer ? "MerchantMenu" : null;

        private void ObserveTradePacket(object packet)
        {
            if (!this.isTrade)
                return;

            switch (packet)
            {
                case OpenScreenPacket:
                    this.timeline.Add("emit", "openScreen");
                    break;
                case ContainerClosePacket:
                    this.timeline.Add("emit", "closeScreen");
                    break;

                case ContainerSetContentPacket sent:
                    this.menuState = sent.StateId;
                    break;
                case MerchantOffersPacket sent:
                    this.timeline.Add("emit", $"merchantOffers:{this.offerPackets.Count}");
                    this.offerPackets.Add(Prices(sent.Offers));
                    break;
            }
        }

        // The fields the trade fixture adds to the spawn snapshot and to every row.
        private void ObserveTradeFields(JsonObject row)
        {
            if (!this.isTrade)
                return;

            row["menu"] = this.MenuName();
            row["customerMainHand"] = Stack(this.observer.GetHeldItem() ?? ItemStack.Air);
            row["customerPosition"] = Point(this.observer.Position);
            row["offerPackets"] = this.offerPackets.DeepClone();

            var orbs = this.world.SnapshotEntities()
                .OfType<ExperienceOrb>()
                .OrderBy(orb => orb.EntityId)
                .Select(orb => (JsonNode)new JsonObject
                {
                    ["value"] = orb.Value,
                    ["position"] = Point(orb.Position)
                })
                .ToArray();
            if (orbs.Length > 0)
                row["experienceOrbs"] = new JsonArray(orbs);
        }

        // The fields the trade fixture adds to each villager.
        private void ObserveTradeActor(JsonObject row, Villager villager)
        {
            if (!this.isTrade)
                return;

            row["gossips"] = new JsonArray([.. villager.Gossips.Entries
                .OrderBy(gossip => LowHalf(gossip.Target))
                .ThenBy(gossip => gossip.Type.Name, StringComparer.Ordinal)
                .Select(gossip => (JsonNode)new JsonArray(LowHalf(gossip.Target), gossip.Type.Name, gossip.Value))]);
            row["reputation"] = villager.Gossips.ReputationOf(this.observer.Uuid);
            row["lastGossip"] = villager.LastGossip;
            row["lastGossipDecay"] = villager.LastGossipDecay;
            row["tradingPlayer"] = villager.TradingPlayer?.EntityId;
            row["unhappy"] = villager.UnhappyTicks;
            if (villager.Offers is { } offers)
                row["prices"] = Prices(offers);
        }

        private bool IsQuiet(int tick)
        {
            if (!input.TryGetProperty("quietRows", out var rows))
                return false;

            return tick >= rows[0].GetInt32() && tick <= rows[1].GetInt32();
        }
    }

    // The capture names the targets of gossip by the low half of their UUIDs, whose high half is zero.
    private static Guid UuidWithLowHalf(long half) =>
        Guid.ParseExact(half.ToString("x32", CultureInfo.InvariantCulture), "N");

    private static long LowHalf(Guid uuid) =>
        long.Parse(uuid.ToString("N").AsSpan(16), NumberStyles.HexNumber, CultureInfo.InvariantCulture);

    private static JsonArray Prices(ImmutableArray<TradeEntry> offers) => new([.. offers
        .Select(offer => (JsonNode)new JsonArray(offer.Discount, MerchantContainer.Cost(offer)))]);

    // What a quiet row keeps of a whole one.
    private static JsonObject QuietRow(JsonObject row)
    {
        var quiet = new JsonObject();
        foreach (var field in quietFields)
        {
            quiet[field] = row[field]?.DeepClone();
        }

        var isHeard = row["farmTimeline"]!.AsArray()
            .Any(entry => entry![1]!.ToString().StartsWith("gameEvent:", StringComparison.Ordinal));
        if (isHeard)
            quiet["gameEvents"] = row["gameEvents"]!.DeepClone();

        return quiet;
    }

    // Vanilla keeps no fixed order between the types of gossip about one player, so the capture sorts them.
    private static JsonNode SortedGossips(JsonNode gossips) => new JsonArray([.. gossips.AsArray()
        .Select(gossip => gossip!.DeepClone())
        .OrderBy(gossip => gossip["Target"]!.GetValue<string>(), StringComparer.Ordinal)
        .ThenBy(gossip => gossip["Type"]!.GetValue<string>(), StringComparer.Ordinal)]);
}
