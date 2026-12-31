#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Obsidian.API;
using Obsidian.API.Loot;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.Entities;
using Obsidian.Entities.AI.Brain;
using Obsidian.Nbt;
using Obsidian.Nbt.Interfaces;
using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.Registries;
using Xunit;

namespace Obsidian.Tests;

// What only the rest fixture has: sleepers' boxes, offers and restocking, level events and the trade sequence.
public sealed partial class VillagerPoiReplay
{
    private const int ComposterEvent = 1500;

    // More than any scenario's offers take, so a sequence that left its stream ends the search for its draws.
    private const int MaxTradeDraws = 64;

    // The capture's offers: 20 wheat for an emerald, worth 2 XP.
    private const int OfferWheat = 20;
    private const int OfferXp = 2;
    private const float OfferPriceMultiplier = 0.05f;

    private sealed partial class ScenarioRun
    {
        private JsonArray levelEvents = [];
        private JsonObject? restockAtComposterEvent;

        // What shuffles the cells around in every indoor walk, in the scenarios that seed it.
        private readonly ShuffleRandom? brownianRandom =
            input.TryGetProperty("brownianSeed", out var seed) ? new ShuffleRandom(seed.GetInt64()) : null;

        // The villager whose tick is running, if one is.
        private Villager? dispatching;

        // Where the trade sequence was at the end of the last row.
        private Seed128Bit tradeState;

        private string? TradeSequence =>
            input.TryGetProperty("tradeSequence", out var sequence) ? sequence.GetString() : null;

        private void ResetRestTraces()
        {
            this.levelEvents = [];
            this.restockAtComposterEvent = null;
            this.brownianRandom?.Draws.Clear();
        }

        // Has the brains built since the last call shuffle with the scenario's random.
        private void SeedIndoorWalks()
        {
            if (this.brownianRandom is not ShuffleRandom random)
                return;

            foreach (var actor in this.actors)
            {
                foreach (var (_, walk) in actor.Gates.Children<InsideBrownianWalkBehavior>())
                {
                    walk.Random = random;
                }
            }
        }

        // What the indoor walk will find of the cells the scenario watches, before the first row's ticks.
        private JsonObject? ObserveIndoorCells(int tick)
        {
            if (tick != 1 || !input.TryGetProperty("brownianProbes", out var probes))
                return null;

            var villager = this.actors[0].Villager;
            var candidates = probes.EnumerateArray().Select(ReadBlock).Select(cell => (JsonNode)new JsonObject
            {
                ["pos"] = Point((VectorD)cell),
                ["seesSky"] = InsideBrownianWalkBehavior.SeesSky(villager, cell),
                ["standable"] = InsideBrownianWalkBehavior.CanStandOn(villager, cell)
            });

            return new JsonObject
            {
                ["bodyClear"] = InsideBrownianWalkBehavior.HasRoom(villager),
                ["candidates"] = new JsonArray([.. candidates])
            };
        }

        private void UseTradeSequence()
        {
            if (this.TradeSequence is not string sequence)
                return;

            var worldSeed = input.GetProperty("tradeWorldSeed").GetInt64();
            BlockLoot.UseSequences(this.world, new RandomSequences(worldSeed));
            this.tradeState = this.SequenceState(sequence);
        }

        private Seed128Bit SequenceState(string sequence) =>
            Assert.IsType<XoroshiroRandomSource>(BlockLoot.SequencesFor(this.world).Get(sequence)).State;

        // The fields the rest and farm fixtures add to the spawn snapshot and to every row.
        private void ObserveRestFields(JsonObject row)
        {
            if (!this.isRest && !this.isFarm)
                return;

            row["levelEvents"] = this.levelEvents.DeepClone();
            if (this.restockAtComposterEvent is JsonObject restock)
                row["restockAtComposterEvent"] = restock.DeepClone();
            if (this.brownianRandom is ShuffleRandom shuffled)
            {
                var draws = shuffled.Draws.Select(draw => (JsonNode)new JsonArray(draw.Bound, draw.Value));
                row["brownianDraws"] = new JsonArray([.. draws]);
            }

            if (this.TradeSequence is string sequence)
                row["tradeSequenceDraws"] = this.TakeTradeDraws(sequence);
        }

        // The trade sequence's draws since the last row.
        private JsonArray TakeTradeDraws(string sequence)
        {
            var draws = this.DrawsSince(sequence, this.tradeState, MaxTradeDraws);
            this.tradeState = this.SequenceState(sequence);
            return new JsonArray([.. draws.Select(draw => (JsonNode)draw)]);
        }

        // The draws that lead from a state of the sequence to where it is now.
        private List<long> DrawsSince(string sequence, Seed128Bit before, int limit)
        {
            var state = this.SequenceState(sequence);
            var stream = new XoroshiroRandomSource(before);
            var draws = new List<long>();
            while (stream.State != state)
            {
                Assert.True(draws.Count < limit, $"The sequence {sequence} left its stream");
                draws.Add(stream.NextLong());
            }

            return draws;
        }

        // The fields the rest fixture adds to each villager, and the farm fixture to those with offers.
        private void ObserveRestActor(JsonObject row, Actor actor)
        {
            if (!this.isRest && !(this.isFarm && actor.Villager.Offers is { IsEmpty: false }))
                return;

            var villager = actor.Villager;
            AddSleepFields(row, villager);
            if (input.TryGetProperty("watchBedJump", out var watched) && watched.GetBoolean())
                row["bedJump"] = ObserveBedJumps(actor.Gates);

            var saved = villager.Offers is { } traded ? MerchantOffers.ToNbt(traded) : null;
            if (this.TradeSequence is not null)
                row["generatedOffers"] = saved is null ? null : PlainNbt(saved);

            if (villager.Offers is not { } offers)
                return;

            row["offers"] = new JsonArray([.. offers.Select(offer => (JsonNode)new JsonObject
            {
                ["uses"] = offer.UsedCount,
                ["maxUses"] = offer.MaxCount,
                ["demand"] = offer.Demand
            })]);
            row["lastRestock"] = villager.LastRestock;
            row["restocksToday"] = villager.RestocksToday;
            row["lastRestockCheckDay"] = villager.LastRestockCheckDay;

            // Only an adult's brain has the control.
            foreach (var (_, work) in actor.Gates.Children<WorkAtJobSiteBehavior>())
            {
                row["lastWorkCheck"] = work.LastCheck;
            }
        }

        // The jumps running now, by their gate.
        private static JsonObject ObserveBedJumps(GateTraces gates)
        {
            var jumps = new JsonObject();
            foreach (var (gate, jump) in gates.Children<JumpOnBedBehavior>())
            {
                if (jump is not { IsRunning: true, Bed: Vector bed })
                    continue;

                jumps[gate] = new JsonObject
                {
                    ["bed"] = Point((VectorD)bed),
                    ["reachTicks"] = jump.ReachTicks,
                    ["jumps"] = jump.Jumps,
                    ["cooldown"] = jump.Cooldown
                };
            }

            return jumps;
        }

        // Where everyone sleeps between a row's actions and its ticks, in the scenarios that watch it: the first tick
        // moves a sleeper to the middle of its bed.
        private JsonArray? ObserveBeds()
        {
            if (!input.TryGetProperty("watchBedValidation", out var watched) || !watched.GetBoolean())
                return null;

            var beds = new JsonArray();
            foreach (var actor in this.actors)
            {
                var row = new JsonObject { ["id"] = actor.Villager.EntityId };
                AddSleepFields(row, actor.Villager);
                beds.Add(row);
            }

            return beds;
        }

        private void AddLevelEvent(LevelEventPacket sent)
        {
            this.timeline.Add("emit", $"levelEvent:{this.levelEvents.Count}");
            this.levelEvents.Add(new JsonObject
            {
                ["type"] = sent.Type,
                ["data"] = sent.Data,
                ["position"] = Point((VectorD)sent.Position)
            });
            this.emissions.Order.Add($"levelEvent:{sent.Type}");

            if (sent.Type != ComposterEvent || this.dispatching is not Villager worker)
                return;

            this.restockAtComposterEvent = new JsonObject
            {
                ["actor"] = worker.EntityId,
                ["restocksToday"] = worker.RestocksToday
            };
            if (worker.Offers is { } offers)
            {
                var uses = offers.Select(offer => (JsonNode)offer.UsedCount);
                this.restockAtComposterEvent["uses"] = new JsonArray([.. uses]);
            }
        }
    }

    /// <summary>A shuffle's random, which records each bounded draw since the last clear.</summary>
    private sealed class ShuffleRandom(long seed) : LegacyRandomSource(seed), IRandomSource
    {
        public List<(int Bound, int Value)> Draws { get; } = [];

        public new int NextInt(int bound)
        {
            var value = base.NextInt(bound);
            this.Draws.Add((bound, value));
            return value;
        }
    }

    // A saved tag as plain JSON, its numbers without their NBT types.
    private static JsonNode PlainNbt(INbtTag tag) => tag switch
    {
        NbtCompound compound => new JsonObject(compound.Select(entry =>
            KeyValuePair.Create(entry.Key, (JsonNode?)PlainNbt(entry.Value)))),
        NbtList list => new JsonArray([.. list.Select(PlainNbt)]),
        NbtTag<bool> value => JsonValue.Create(value.Value),
        NbtTag<int> value => JsonValue.Create(value.Value),
        NbtTag<float> value => JsonValue.Create(value.Value),
        NbtTag<string> value => JsonValue.Create(value.Value)!,
        _ => throw new InvalidDataException($"Unexpected tag {tag}")
    };

    private static void AddSleepFields(JsonObject row, Villager villager)
    {
        var box = villager.BoundingBox;
        row["sleepingPos"] = villager.BedBlockPosition is Vector bed ? Point((VectorD)bed) : null;
        row["boundingBox"] = new JsonArray(Point(box.Min), Point(box.Max));
    }

    // Gives the villager offers without drawing any, as a save in vanilla's form would.
    private static void InstallOffers(Villager villager, JsonElement specs)
    {
        var recipes = new NbtList(NbtTagType.Compound, "Recipes");
        foreach (var spec in specs.EnumerateArray())
        {
            recipes.Add(OfferRecipe(spec));
        }

        var offers = new NbtCompound("Offers") { recipes };

        villager.RestoreVillagerOffers(new NbtCompound { offers });
    }

    // One offer of wheat for an emerald, unless its scenario gives other items, with the uses and demand it gives.
    private static NbtCompound OfferRecipe(JsonElement spec)
    {
        var uses = spec.GetProperty("uses").GetInt32();
        var maxUses = spec.GetProperty("maxUses").GetInt32();
        var demand = spec.GetProperty("demand").GetInt32();
        var multiplier = spec.TryGetProperty("multiplier", out var given) ? given.GetSingle() : OfferPriceMultiplier;

        var recipe = new NbtCompound
        {
            OfferItem("buy", spec, "cost", "wheat", OfferWheat),
            OfferItem("sell", spec, "result", "emerald", 1),
            new NbtTag<int>("uses", uses),
            new NbtTag<int>("maxUses", maxUses),
            new NbtTag<int>("demand", demand),
            new NbtTag<int>("xp", OfferXp),
            new NbtTag<float>("priceMultiplier", multiplier)
        };

        if (spec.TryGetProperty("secondCost", out _))
            recipe.Add(OfferItem("buyB", spec, "secondCost", string.Empty, 0));

        return recipe;
    }

    // The item an offer's spec gives under a field, or the default without the field.
    private static NbtCompound OfferItem(string name, JsonElement spec, string field, string item, int count)
    {
        if (spec.TryGetProperty(field, out var given))
        {
            item = given.GetProperty("item").GetString()!;
            count = given.GetProperty("count").GetInt32();
        }

        return new NbtCompound(name)
        {
            new NbtTag<string>("id", $"minecraft:{item}"),
            new NbtTag<int>("count", count)
        };
    }

    private static void UseOffer(Villager villager, JsonElement action)
    {
        var offer = villager.Offers!.Value[action.GetProperty("offer").GetInt32()];
        offer.UsedCount += action.GetProperty("count").GetInt32();
        offer.IsDisabled = offer.UsedCount >= offer.MaxCount;
    }
}
