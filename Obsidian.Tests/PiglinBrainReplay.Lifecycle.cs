#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Obsidian.API;
using Obsidian.API.Inventory;
using Obsidian.Entities;
using Obsidian.Entities.AI;
using Obsidian.Entities.Factories;
using Obsidian.Nbt;
using Obsidian.Nbt.Interfaces;
using Obsidian.Net;
using Obsidian.Utilities;
using Xunit;

namespace Obsidian.Tests;

public sealed partial class PiglinBrainReplay
{
    private static readonly string[] SpawnTags =
    [
        "Brain", "UUID", "Rotation", "LeftHanded", "CanPickUpLoot", "PersistenceRequired", "IsBaby",
        "Age", "CannotHunt", "IsImmuneToZombification", "TimeInOverworld",
    ];

    private sealed partial class ScenarioRun
    {
        private void CompareSpawn(JsonElement spec, Mob mob, TickRandom random, string field)
        {
            var saved = Save(mob);
            var brain = BrainTag(saved);

            this.Report.Compare(0, $"{field}.spawnMobDraws", ReadNode(spec, "spawnMobDraws"), Draws(random));
            this.Report.Compare(0, $"{field}.nextSpawnRandom", ReadNode(spec, "nextSpawnRandom"), random.Peek());
            this.Report.Compare(
                0,
                $"{field}.nextSpawnLevel",
                ReadNode(spec, "nextSpawnLevel"),
                this.levelRandom.Peek());
            this.Report.Compare(
                0,
                $"{field}.spawnLevelDrawsEnd",
                ReadNode(spec, "spawnLevelDrawsEnd"),
                this.levelRandom.Draws.Count);

            var expectedState = ReadNode(spec, "spawnState")!.AsObject();
            var actualState = ObserveState(mob);
            if (mob is WitherSkeleton && InertSkeletons.Any(skeleton => skeleton.Case == this.name))
                DropIdleNavigationSpeed(expectedState, actualState);

            this.Report.Compare(0, $"{field}.spawnState", expectedState, actualState);
            this.Report.Compare(0, $"{field}.spawnBrain", ReadNode(spec, "spawnBrain"), ObserveBrain(mob));
            var savedState = ObserveSpawnNbt(saved);
            var expectedSave = ReadNode(spec, "spawnNbt")!.AsObject();
            this.DropDefaultAttributes(expectedSave, savedState, mob);

            this.Report.Compare(0, $"{field}.spawnNbt", expectedSave, savedState);
            this.Report.Compare(0, $"{field}.savedSpawnBrain", ReadNode(spec, "savedSpawnBrain"), PlainNbt(brain));
            var expectedBrain = ParseBrain(spec.GetProperty("spawnBrainNbt").GetString()!);
            this.Report.Compare(0, $"{field}.spawnBrainNbt", TypedNbt(expectedBrain), TypedNbt(brain));
        }

        private async Task ReloadAsync(JsonObject row)
        {
            var old = this.lead;
            var weaponBefore = this.WeaponTrace is null ? null : this.ObserveWeapon((Piglin)old.Mob);
            var saved = Save(old.Mob);
            var firstDraw = old.Random.Draws.Count;
            var fresh = Assert.IsType<Piglin>(EntitySpawner.Create(EntityType.Piglin, this.world));
            this.PrepareWeaponReload();
            Assert.IsType<MobRandom>(fresh.Random).UseSource(old.Random);
            Assert.Same(fresh, EntityNbt.Restore(fresh, saved));
            fresh.EntityId = old.Mob.EntityId;

            await old.Mob.RemoveAsync();

            // The packets are read on both sides of the spawn, so only one it sent, after the one that adds the piglin,
            // can pass as the pairing packet.
            this.ObservePackets();
            this.AwaitPairing(fresh);

            // A client is only told of a mob in a chunk it has, and the replay sends its players no chunks.
            var (chunkX, chunkZ) = fresh.Position.ToChunkCoord();
            this.Player.LoadedChunks.Add(NumericsHelper.IntsToLong(chunkX, chunkZ));
            Assert.True(this.world.TrySpawnEntity(fresh));
            this.ObservePackets();
            this.FinishPairing();
            this.known.Remove(old.Mob);
            this.known.Add(fresh);
            this.order.Remove(old);
            var gates = SeedGates(fresh, input.GetProperty("gateSeed").GetInt64());
            this.lead = new SeededActor(fresh, old.Random, gates);
            this.order.Add(this.lead);
            this.Join(fresh);

            var savedBrain = BrainTag(saved);
            var loadedBrain = BrainTag(Save(fresh));
            row["saved"] = TypedNbt(savedBrain);
            row["loaded"] = TypedNbt(loadedBrain);
            row["piglinReload"] = new JsonObject
            {
                ["state"] = ObserveState(fresh),
                ["brain"] = ObserveBrain(fresh),
                ["savedBrain"] = PlainNbt(savedBrain),
                ["loadedBrain"] = PlainNbt(loadedBrain),
                ["tickOrder"] = new JsonArray([.. this.order.Select(actor => (JsonNode)actor.Mob.EntityId)]),
                ["loadDraws"] = new JsonArray([.. old.Random.Draws.Skip(firstDraw)
                    .Select(draw => (JsonNode)new JsonArray(draw.Bits, draw.Value))]),
            };

            this.AddReloadWeapon(row["piglinReload"]!.AsObject(), weaponBefore, fresh);
            this.AddReloadItems(row["piglinReload"]!.AsObject(), saved, fresh);
        }
    }

    private static NbtCompound Save(Mob mob) => Assert.IsType<NbtCompound>(EntityNbt.Save(mob));

    private static INbtTag? BrainTag(NbtCompound saved) => saved.HasTag("Brain") ? saved["Brain"] : null;

    private static NbtCompound ParseBrain(string encoded) =>
        Assert.IsType<NbtCompound>(NbtReader.ReadTag(Convert.FromBase64String(encoded), true, out _));

    private static void DecodeFrameNbt(JsonObject frame)
    {
        foreach (var field in new[] { "saved", "loaded" })
        {
            if (frame[field] is JsonValue binary)
                frame[field] = TypedNbt(ParseBrain(binary.GetValue<string>()));
        }
    }

    private static JsonObject ObserveSpawnNbt(NbtCompound saved)
    {
        var row = new JsonObject();
        foreach (var tag in SpawnTags)
        {
            if (saved.HasTag(tag))
                row[tag] = PlainNbt(saved[tag]);
        }

        if (saved.TryGetTag<NbtList>("attributes", out var attributes))
        {
            row["attributes"] = new JsonArray([.. attributes.OfType<NbtCompound>()
                .OrderBy(entry => ((NbtTag<string>)entry["id"]).Value, StringComparer.Ordinal)
                .Select(PlainNbt)]);
        }

        AddSavedEquipment(saved, row);
        return row;
    }

    // Decode the actual saved equipment payload to recover its stack, including its component patch.
    private static void AddSavedEquipment(NbtCompound saved, JsonObject row)
    {
        if (!saved.TryGetTag<NbtList>("ObsidianEquipment", out var entries))
            return;

        var stacks = new JsonObject();
        var dropChances = new JsonObject();
        foreach (var entry in entries.OfType<NbtCompound>())
        {
            var slot = (EquipmentSlot)((NbtTag<int>)entry["slot"]).Value;
            var name = SlotName(slot);
            var bytes = ((NbtArray<byte>)entry["data"]).GetArray();
            var stack = new NetworkBuffer(bytes).ReadItemStack();
            stacks[name] = Stack(stack);
            var chance = ((NbtTag<float>)entry["drop_chance"]).Value;
            if (chance != 0.085f)
                dropChances[name] = chance;
        }

        if (stacks.Count > 0)
            row["equipment"] = stacks;

        if (dropChances.Count > 0)
            row["drop_chances"] = dropChances;
    }

    private static JsonNode? TypedNbt(INbtTag? tag)
    {
        if (tag is null)
            return null;

        return new JsonObject
        {
            ["type"] = tag.Type.ToString(),
            ["value"] = NbtValue(tag, TypedNbt),
        };
    }

    private static JsonNode? PlainNbt(INbtTag? tag) => tag is null ? null : NbtValue(tag, PlainNbt);

    private static JsonNode? NbtValue(INbtTag tag, Func<INbtTag, JsonNode?> child)
    {
        if (tag is NbtCompound compound)
        {
            var row = new JsonObject();
            foreach (var (name, value) in compound)
                row[name] = child(value);

            return row;
        }

        return tag switch
        {
            NbtList list => new JsonArray([.. list.Select(child)]),
            NbtArray<byte> array => new JsonArray([.. array.GetArray().Select(value => (JsonNode)(sbyte)value)]),
            NbtArray<int> array => new JsonArray([.. array.GetArray().Select(value => (JsonNode)value)]),
            NbtArray<long> array => new JsonArray([.. array.GetArray().Select(value => (JsonNode)value)]),
            NbtTag<bool> value => JsonValue.Create(value.Value ? 1 : 0),
            NbtTag<byte> value => JsonValue.Create((sbyte)value.Value),
            NbtTag<short> value => JsonValue.Create(value.Value),
            NbtTag<int> value => JsonValue.Create(value.Value),
            NbtTag<long> value => JsonValue.Create(value.Value),
            NbtTag<float> value => JsonValue.Create(value.Value),
            NbtTag<double> value => JsonValue.Create(value.Value),
            NbtTag<string> value => JsonValue.Create(value.Value),
            _ => throw new InvalidDataException($"Unknown piglin replay NBT tag '{tag.Type}'"),
        };
    }
}
