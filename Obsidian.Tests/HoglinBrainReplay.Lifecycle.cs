#nullable enable

using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Obsidian.API;
using Obsidian.API.Inventory;
using Obsidian.Entities;
using Obsidian.Entities.AI;
using Obsidian.Entities.AI.Brain;
using Obsidian.Entities.Factories;
using Obsidian.Nbt;
using Obsidian.Nbt.Interfaces;
using Xunit;

namespace Obsidian.Tests;

public sealed partial class HoglinBrainReplay
{
    private static readonly string[] ReloadStateTags =
    [
        "IsImmuneToZombification", "TimeInOverworld", "CannotBeHunted", "Age", "ForcedAge", "AgeLocked",
        "InLove", "LoveCause", "PersistenceRequired"
    ];

    private sealed partial class ScenarioRun
    {
        private int nextLifecycleId;

        // The new mobs and orbs that have their captured IDs already, by reference: an entity's hash follows its ID.
        private readonly HashSet<IEntity> numbered = new(ReferenceEqualityComparer.Instance);

        private async Task ReloadAsync(JsonObject expected, JsonObject actual)
        {
            var old = this.hoglin;
            var saved = Assert.IsType<NbtCompound>(EntityNbt.Save(old));
            var firstDraw = this.random.Draws.Count;

            var fresh = Assert.IsType<Hoglin>(EntitySpawner.Create(EntityType.Hoglin, this.world));
            Assert.IsType<MobRandom>(fresh.Random).UseSource(this.random);
            Assert.Same(fresh, EntityNbt.Restore(fresh, saved));
            fresh.EntityId = old.EntityId;

            // A loaded body rejoins at the end of the tick list and keeps the old body's trace identity.
            await old.RemoveAsync();
            Assert.True(this.world.TrySpawnEntity(fresh));
            this.known.Remove(old);
            this.known.Add(fresh);
            this.order.Remove(old);
            this.order.Add(fresh);
            this.hoglin = fresh;
            this.gates = SeedGates(fresh, input.GetProperty("gateSeed").GetInt64());

            var loaded = Assert.IsType<NbtCompound>(EntityNbt.Save(fresh));
            var savedBrain = BrainTag(saved);
            var loadedBrain = BrainTag(loaded);
            actual["hoglinReload"] = new JsonObject
            {
                ["state"] = ObserveHoglin(fresh),
                ["brain"] = ObserveBrain(fresh),
                ["savedBrain"] = PlainNbt(savedBrain),
                ["loadedBrain"] = PlainNbt(loadedBrain),
                ["tickOrder"] = new JsonArray([.. this.order.Select(mob => (JsonNode)mob.EntityId)]),
                ["loadDraws"] = Draws(this.random, firstDraw)
            };
            CompareReloadTag(expected, actual, "saved", savedBrain);
            CompareReloadTag(expected, actual, "loaded", loadedBrain);
            CompareReloadTag(expected, actual, "savedState", ReloadState(saved));
            CompareReloadTag(expected, actual, "loadedState", ReloadState(loaded));
        }

        private static INbtTag? BrainTag(NbtCompound saved) => saved.HasTag("Brain") ? saved["Brain"] : null;

        private static void CompareReloadTag(JsonObject expected, JsonObject actual, string key, INbtTag? tag)
        {
            if (expected[key] is JsonValue encoded)
                expected[key] = TypedNbt(ParseSaved(encoded.GetValue<string>()));

            actual[key] = TypedNbt(tag);
        }

        private static NbtCompound ReloadState(NbtCompound saved)
        {
            var state = new NbtCompound();
            foreach (var name in ReloadStateTags)
            {
                if (saved.HasTag(name))
                    state.Add(name, saved[name]);
            }
            return state;
        }

        private JsonArray ObserveBirths(JsonObject actual, List<int> actionDraws)
        {
            var born = new JsonArray();
            var experience = new JsonArray();
            var hasChildSeed = input.TryGetProperty("childSeed", out var seed);
            foreach (var entity in this.world.SnapshotEntities().OrderBy(entity => entity.EntityId))
            {
                if (entity is Mob mob && this.known.Add(mob))
                {
                    if (hasChildSeed && mob is Hoglin or Zoglin)
                        this.ObserveNewMob(actual, mob, seed.GetInt64(), actionDraws);

                    born.Add(mob.EntityId);
                }
                else if (hasChildSeed && entity is ExperienceOrb orb && this.known.Add(orb))
                {
                    experience.Add(new JsonObject
                    {
                        ["id"] = orb.EntityId,
                        ["value"] = orb.Value,
                        ["position"] = Vector(orb.Position)
                    });
                }
            }

            if (experience.Count > 0)
                actual["experience"] = experience;

            return born;
        }

        private void ObserveNewMob(JsonObject actual, Mob mob, long seed, List<int> actionDraws)
        {
            var kind = mob is Zoglin ? "conversion" : "birth";
            var identity = $"{kind}:{mob.EntityId}";
            var state = ObserveActorState(mob);
            state["uuid"] = identity;
            var lifecycle = new JsonObject
            {
                ["state"] = state,
                ["packedBrain"] = PlainNbt(mob.MemoryStore.Save())
            };

            if (mob is Zoglin)
            {
                lifecycle["fromId"] = this.hoglin.EntityId;
                lifecycle["toId"] = mob.EntityId;
                lifecycle["uuidTransferred"] = this.hoglin.Uuid == mob.Uuid;
            }

            // The capture records native state first, then rebuilds from an empty brain using the child seeds.
            var random = new TickRandom(seed);
            Assert.IsType<MobRandom>(mob.Random).UseSource(random);
            mob.MemoryStore = new MobMemories(mob);
            mob.Brain = mob switch
            {
                Hoglin child => HoglinAi.CreateBrain(child),
                Zoglin zoglin => ZoglinAi.CreateBrain(zoglin),
                _ => throw new System.InvalidOperationException($"Unexpected new mob {mob.Type}")
            };
            var gates = SeedGates(mob, input.GetProperty("childGateSeed").GetInt64());
            lifecycle["seededBrain"] = ObserveBrain(mob);
            lifecycle["seededDraws"] = Draws(random);
            actual[kind] = lifecycle;

            this.actors.Add(new SeededActor(mob, random, gates, identity));
            this.order.Add(mob);
            actionDraws.Add(0);
        }

        // Gives what the last mob's tick brought into the level its captured IDs, before the next mob looks around: a
        // sensor lists two mobs at the same distance by ID, and vanilla's newborn has a higher one than its parents.
        private void NumberNewEntities()
        {
            if (!input.TryGetProperty("childSeed", out _))
                return;

            foreach (var entity in this.world.SnapshotEntities().OrderBy(entity => entity.EntityId).ToArray())
            {
                if (entity is Hoglin or Zoglin or ExperienceOrb
                    && entity is Entity added
                    && !this.known.Contains(added)
                    && this.numbered.Add(added))
                {
                    this.GiveCapturedId(added);
                }
            }
        }

        private void GiveCapturedId(Entity entity)
        {
            // The capture's local counter starts after its initial participants. Obsidian's counter is shared.
            using var transfer = this.world.TransferLock.Enter();
            Assert.True(this.world.RemoveEntity(entity, transferring: true));
            entity.EntityId = this.nextLifecycleId++;
            Assert.True(this.world.TryAddEntity(entity));
        }

        private static void SetMainHandDropChance(Mob body, float chance)
        {
            // The setter is protected. Use the mob's equipment save format to apply the scripted chance.
            var saved = Assert.IsType<NbtCompound>(EntityNbt.Save(body));
            var equipment = Assert.IsType<NbtList>(saved["ObsidianEquipment"]);
            var mainHand = Assert.Single(equipment.OfType<NbtCompound>(),
                entry => entry.GetInt("slot") == (int)EquipmentSlot.MainHand);
            mainHand.Set(new NbtTag<float>("drop_chance", chance));
            body.ReadSave(saved);
        }
    }
}
