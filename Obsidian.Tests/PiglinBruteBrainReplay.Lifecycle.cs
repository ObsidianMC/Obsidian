#nullable enable

using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Obsidian.API;
using Obsidian.Entities;
using Obsidian.Entities.AI;
using Obsidian.Entities.Factories;
using Obsidian.Nbt;
using Xunit;

namespace Obsidian.Tests;

public sealed partial class PiglinBruteBrainReplay
{
    private sealed partial class ScenarioRun
    {
        private ZombifiedPiglin? successor;
        private int successorId;

        private async Task ReloadAsync(JsonObject expected, JsonObject actual)
        {
            var old = this.brute;
            var saved = Assert.IsType<NbtCompound>(EntityNbt.Save(old));
            var firstDraw = this.random.Draws.Count;

            var fresh = Assert.IsType<PiglinBrute>(EntitySpawner.Create(EntityType.PiglinBrute, this.world));
            Assert.IsType<MobRandom>(fresh.Random).UseSource(this.random);
            Assert.Same(fresh, EntityNbt.Restore(fresh, saved));
            fresh.EntityId = old.EntityId;

            await old.RemoveAsync();
            Assert.True(this.world.TrySpawnEntity(fresh));
            this.known.Remove(old);
            this.known.Add(fresh);
            this.order.Remove(old);
            this.order.Add(fresh);
            this.brute = fresh;
            this.gates = SeedGates(fresh, input.GetProperty("gateSeed").GetInt64());

            var loaded = Assert.IsType<NbtCompound>(EntityNbt.Save(fresh));
            var savedBrain = BrainTag(saved);
            var loadedBrain = BrainTag(loaded);
            actual["bruteReload"] = new JsonObject
            {
                ["state"] = ObserveBrute(fresh),
                ["brain"] = ObserveBrain(fresh),
                ["savedBrain"] = PlainNbt(savedBrain),
                ["loadedBrain"] = PlainNbt(loadedBrain),
                ["tickOrder"] = new JsonArray([.. this.order.Select(mob => (JsonNode)mob.EntityId)]),
                ["loadDraws"] = new JsonArray([.. this.random.Draws.Skip(firstDraw)
                    .Select(draw => (JsonNode)new JsonArray(draw.Bits, draw.Value))])
            };

            CompareReloadTag(expected, actual, "saved", TypedNbt(savedBrain));
            CompareReloadTag(expected, actual, "loaded", TypedNbt(loadedBrain));
            CompareReloadTag(expected, actual, "savedState", SavedSpeciesState(saved));
            CompareReloadTag(expected, actual, "loadedState", SavedSpeciesState(loaded));
        }

        private static INbtTag? BrainTag(NbtCompound saved) => saved.HasTag("Brain") ? saved["Brain"] : null;

        private static void CompareReloadTag(JsonObject expected, JsonObject actual, string key, JsonNode? tag)
        {
            if (expected[key] is JsonValue encoded)
                expected[key] = TypedNbt(ParseSaved(encoded.GetValue<string>()));

            actual[key] = tag;
        }

        private static JsonNode? SavedSpeciesState(NbtCompound saved)
        {
            var state = new NbtCompound();
            foreach (var key in new[]
            {
                "IsImmuneToZombification", "TimeInOverworld", "CanPickUpLoot", "PersistenceRequired", "LeftHanded",
                "equipment", "drop_chances", "ObsidianEquipment"
            })
            {
                if (saved.HasTag(key))
                    state.Add(key, saved[key]);
            }

            return TypedNbt(state);
        }

        private JsonArray ObserveBirths(JsonObject row, List<int> actorActionDraws)
        {
            var born = new JsonArray();
            foreach (var mob in this.world.SnapshotEntities().OfType<Mob>())
            {
                if (!this.known.Add(mob))
                    continue;

                if (this.brute.IsRemoved && mob is ZombifiedPiglin replacement && this.successor is null
                    && input.TryGetProperty("childSeed", out var seed))
                {
                    this.ObserveConversion(row, replacement, seed.GetInt64(), actorActionDraws);
                }

                born.Add(this.CaptureId(mob.EntityId));
            }

            return born;
        }

        private void ObserveConversion(JsonObject row, ZombifiedPiglin replacement, long seed, List<int> actionDraws)
        {
            this.successor = replacement;
            // The capture allocates an ID for each initial participant, even when it overrides it for the trace.
            var initialParticipants = 1 + this.actors.Count + this.players.Count;
            this.successorId = root.GetProperty("entityCounter").GetInt32() + initialParticipants + 1;
            var random = new TickRandom(seed);
            Assert.IsType<MobRandom>(replacement.Random).UseSource(random);
            var gates = SeedGates(replacement, input.GetProperty("childGateSeed").GetInt64());

            var state = ObserveLiving(replacement);
            AddSuccessorState(state, replacement);
            this.NormalizeSuccessorState(state);
            row["conversion"] = new JsonObject
            {
                ["fromId"] = this.brute.EntityId,
                ["toId"] = this.successorId,
                ["uuidTransferred"] = this.brute.Uuid == replacement.Uuid,
                ["state"] = state,
                ["packedBrain"] = PlainNbt(replacement.MemoryStore.Save())
            };

            this.actors.Add(new SeededActor(replacement, random, gates));
            this.order.Add(replacement);
            actionDraws.Add(0);
        }

        private int CaptureId(int id) => this.successor?.EntityId == id ? this.successorId : id;

        private void NormalizeSuccessorEvents(JsonObject row)
        {
            if (this.successor is null)
                return;

            foreach (var origin in row["soundOrigins"]!.AsArray())
            {
                if (origin!["entity"] is JsonValue id)
                    origin["entity"] = this.CaptureId(id.GetValue<int>());
            }

            foreach (var sent in row["events"]!.AsArray())
            {
                sent![0] = this.CaptureId(sent[0]!.GetValue<int>());
            }
        }

        private void NormalizeSuccessorState(JsonObject row)
        {
            row["id"] = this.successorId;
            row["uuid"] = $"conversion:{this.successorId}";
        }

        private static void AddSuccessorState(JsonObject row, ZombifiedPiglin successor)
        {
            // Obsidian tracks a remaining duration; the vanilla observation is an absolute world time.
            row["angerEndTime"] = successor.AngerTicks == 0
                ? 0
                : successor.Level.LevelData.GameTime + successor.AngerTicks;
            row["angerTarget"] = successor.AngryAt == System.Guid.Empty ? null : successor.AngryAt.ToString();
        }
    }
}
