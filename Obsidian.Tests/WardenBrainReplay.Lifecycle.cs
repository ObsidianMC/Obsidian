#nullable enable

using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System;
using Obsidian.API;
using Obsidian.API.AI;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.Entities;
using Obsidian.Entities.AI;
using Obsidian.Entities.AI.Brain;
using Obsidian.Entities.Factories;
using Obsidian.Nbt;
using Obsidian.Tests.Fakes;
using Obsidian.Utilities;
using Obsidian.WorldData;
using Xunit;

namespace Obsidian.Tests;

public sealed partial class WardenBrainReplay
{
    // A mob with its random.
    private sealed record SeededMob(Mob Mob, TickRandom Random);

    // Anything the rows record besides the warden, with its random if it has one of its own.
    private sealed record Actor(Entity Entity, TickRandom? Random);

    // The idle gate, its random and its children in the order the brain declared them.
    private sealed record Gate(GateBehavior Behavior, TickRandom Random, string Activity, BrainBehavior[] Declared);

    private sealed partial class ScenarioRun
    {
        private readonly List<Obsidian.Entities.Player> players = [];

        // The players, the scenario's other actors and the projectiles and drops it made, in the capture's order.
        private readonly List<Actor> actors = [];

        // The entities in the order they entered the level, the players left out.
        private readonly List<Entity> tickOrder = [];
        private readonly List<int> dispatched = [];
        private int lastEntityId = root.GetProperty("entityId").GetInt32();
        private int projectilesCreated;

        // The random of the snowball being launched, which draws from it as it's made.
        private TickRandom? launching;
        private Gate? gate;
        private SeededMob lead = null!;

        private Warden Warden => (Warden)this.lead.Mob;

        // What the capture sets the delay to on a new or loaded warden, instead of vanilla's unseeded draw.
        private int AngerLookupDelay => (input.TryGetProperty("angerConversionDelay", out var delay)
            ? delay
            : root.GetProperty("angerConversionDelay")).GetInt32();

        public void Spawn()
        {
            PrepareArena(this.world, input);
            this.world.LevelData.GameTime = this.start;
            this.world.GrowthRandom = this.levelRandom;
            this.world.SoundSeedRandom = this.soundRandom;

            var levelSource = this.world.CreateEntityRandom;
            this.world.CreateEntityRandom = entity =>
                (entity is MobProjectile ? this.launching : null)
                ?? this.actors.FirstOrDefault(actor => actor.Entity == entity)?.Random
                ?? levelSource(entity);

            foreach (var player in input.GetProperty("players").EnumerateArray())
            {
                this.AddPlayer(player);
            }

            this.emissions.Clear();
            this.world.GameEventQueued = this.HearGameEvent;
            this.SpawnWarden();
            this.CompareSpawn();

            if (input.TryGetProperty("actors", out var specs))
                this.AddActors(specs);

            if (input.TryGetProperty("digTtl", out var digTtl))
                this.SetFlagMemory(VanillaMemories.DigCooldown, digTtl.GetInt64());
            if (input.TryGetProperty("persistent", out _))
                this.Warden.PersistenceRequired = true;
        }

        private void SpawnWarden()
        {
            Assert.Equal("warden", input.GetProperty("mob").GetString());
            var random = new TickRandom(input.GetProperty("seed").GetInt64());

            Warden warden;
            if (input.TryGetProperty("triggerAt", out var trigger))
            {
                Assert.Equal("TRIGGERED", input.GetProperty("spawnReason").GetString());
                var shrieker = (Vector)ReadVector(trigger).Floor();
                warden = Assert.IsType<Warden>(this.world.TrySummonWarden(shrieker, ConstructLead));
            }
            else
            {
                Assert.Equal("COMMAND", input.GetProperty("spawnReason").GetString());
                warden = ConstructLead();

                var constructed = ReadNode(input, "constructed")!.AsObject();
                constructed["bodyYaw"] = warden.LookControl.BodyYaw;
                this.CompareSnapshot("constructed", constructed, tick: 0, ticked: false);

                PutAt(warden, ReadVector(input.GetProperty("position")));
                EntitySpawner.SpawnBareSummon(this.world, warden);
            }

            this.tickOrder.Add(warden);
            this.gate = SeedGate(warden, input.GetProperty("gateSeed").GetInt64());

            // The packets of a summon are observed before it returns, so the warden is the lead from its construction.
            Warden ConstructLead()
            {
                var id = root.GetProperty("entityId").GetInt32();
                var constructed = (Warden)this.Construct(EntityType.Warden, id, random);
                this.lead = new SeededMob(constructed, random);
                return constructed;
            }
        }

        private void CompareSpawn()
        {
            this.CompareSnapshot("spawn", ReadNode(input, "spawn")!.AsObject(), tick: 0, ticked: false);
            result.Compare(
                ReadNode(input, "constructionAndSpawnMobDraws"),
                Draws(this.lead.Random),
                tick: 0,
                "constructionAndSpawnMobDraws");
            result.Compare(ReadNode(input, "spawnLevelDraws"), Draws(this.levelRandom), tick: 0, "spawnLevelDraws");
            result.Compare(ReadNode(input, "spawnSoundDraws"), Draws(this.soundRandom), tick: 0, "spawnSoundDraws");

            result.Compare(
                this.ExpectedStream(ReadNode(input, "spawnEmissions")!.AsArray()),
                this.StreamOf(this.players[0]),
                tick: 0,
                "spawnEmissions");
            result.Compare(
                this.ExpectedOtherStreams(ReadNode(input, "spawnOtherEmissions")!.AsObject()),
                this.OtherStreams(),
                tick: 0,
                "spawnOtherEmissions");
            this.CompareSave(ReadNode(input, "spawnNbt"), EntityNbt.Save(this.Warden)!, tick: 0, "spawnNbt");
        }

        // A mob as its constructor leaves it.
        private Mob Construct(EntityType type, int id, TickRandom random)
        {
            var mob = Assert.IsAssignableFrom<Mob>(EntitySpawner.CreateMob(this.world, type));
            mob.EntityId = id;
            ((MobRandom)mob.Random).UseSource(random);
            var (uuid, yaw) = TakeUuidAndYawDraws(random);
            mob.Uuid = uuid;
            mob.Yaw = yaw;
            mob.LookControl.SnapHeadYaw(yaw);
            mob.InitializeAi(finalizeSpawn: false);
            if (mob is Warden warden)
                warden.Anger.LookupDelay = this.AngerLookupDelay;

            return mob;
        }

        private static void PutAt(Entity entity, VectorD position)
        {
            entity.Position = position;
            entity.Yaw = 0;
            entity.Pitch = 0;
            entity.MovementFlags |= MovementFlags.OnGround;
            if (entity is Mob mob)
                mob.LookControl.SnapHeadYaw(0);
        }

        private void AddPlayer(JsonElement spec)
        {
            var index = this.players.Count;
            var id = spec.GetProperty("id").GetInt32();
            var player = TestServerFactory.CreateConnectedPlayer(
                context.Server,
                this.world,
                $"warden-player-{index}",
                ReadVector(spec.GetProperty("position")),
                Guid.ParseExact(id.ToString("x32", CultureInfo.InvariantCulture), "N"));

            player.EntityId = id;
            player.GameMode = ParseGameMode(spec.GetProperty("mode"));
            player.Health = 20;
            player.Yaw = 0;
            player.Pitch = 0;

            Place(player, spec);
            if (spec.TryGetProperty("maxHealth", out var maxHealth))
                SetMaxHealth(player, maxHealth.GetInt32());

            // A client is only sent entities in the chunks it has.
            for (var x = -2; x <= 2; x++)
            {
                for (var z = -2; z <= 2; z++)
                {
                    player.LoadedChunks.Add(NumericsHelper.IntsToLong(x, z));
                }
            }

            Assert.True(context.Server.AddPlayer(player));
            Assert.True(this.world.TryAddPlayer(player));
            this.ObserveClient(player);

            // Vanilla's player constructor takes these from the random the capture seeds.
            var random = new TickRandom(root.GetProperty("playerSeed").GetInt64() + index);
            TakeUuidAndYawDraws(random);
            player.ContactEffectRandom = new MobRandom(random);
            this.players.Add(player);
            this.actors.Add(new Actor(player, random));
        }

        private void AddActors(JsonElement specs)
        {
            var spawned = new JsonArray();
            foreach (var spec in specs.EnumerateArray())
            {
                this.NextEntityId();
                var id = spec.GetProperty("id").GetInt32();
                var name = spec.GetProperty("type").GetString()!.Replace("minecraft:", string.Empty);
                var type = Enum.Parse<EntityType>(name.Replace("_", string.Empty), ignoreCase: true);
                var actor = this.CreateActor(type, id);
                PutAt(actor.Entity, ReadVector(spec.GetProperty("position")));
                if (spec.TryGetProperty("maxHealth", out var maxHealth))
                    SetMaxHealth((Living)actor.Entity, maxHealth.GetInt32());

                if (actor.Entity is Mob mob)
                {
                    mob.AiEnabled = false;
                    mob.PersistenceRequired = true;
                }

                // The capture adds these without finalizing them.
                Assert.True(this.world.TrySpawnEntity(actor.Entity));
                this.actors.Add(actor);
                this.tickOrder.Add(actor.Entity);
                spawned.Add(this.ObserveActor(actor));
            }

            var expected = ReadNode(input, "actorSpawns")!.AsArray();
            result.Compare(ActorsByName(expected), ActorsByName(spawned), tick: 0, "actorSpawns");
        }

        // An armour stand is no mob: it has no random of its own, but its UUID comes from vanilla's.
        private Actor CreateActor(EntityType type, int id)
        {
            var random = new TickRandom(root.GetProperty("actorSeed").GetInt64() + id);
            if (type != EntityType.ArmorStand)
                return new Actor(this.Construct(type, id, random), random);

            var stand = EntitySpawner.Create(type, this.world);
            stand.EntityId = id;
            stand.Uuid = TakeUuidAndYawDraws(random).Uuid;
            return new Actor(stand, Random: null);
        }

        private static void SetMaxHealth(Living living, int value)
        {
            const string MaxHealth = "minecraft:max_health";
            Assert.True(living.TryUpdateAttribute(MaxHealth, value) || living.TryAddAttribute(MaxHealth, value));
            living.Health = value;
        }

        // Saves the warden and loads it into a new one that takes its place at the end of the level's list, with the
        // same id and the same random, and returns the action's result without the parts compared here. The action may
        // put an entry the brain doesn't know, or other suspects, into the save before the load.
        private async Task<JsonObject> ReloadAsync(JsonElement action, JsonObject expected, int tick)
        {
            var old = this.Warden;
            var random = this.lead.Random;
            this.CompareSnapshot("results[].before", expected["before"]!.AsObject(), tick);
            var saved = Assert.IsType<NbtCompound>(EntityNbt.Save(old));
            if (action.TryGetProperty("savedSuspects", out var suspects))
                this.SetSavedSuspects(saved, suspects);
            if (action.TryGetProperty("unknownBrainEntry", out var unknown))
                AddUnknownMemory(saved, unknown.GetString()!);
            this.CompareSave(expected["saved"], saved, tick, "results[].saved");

            // Vanilla's constructor and its load each build a brain. The first of those takes its draws here.
            this.NextEntityId();
            var constructorDrawStart = random.Draws.Count;
            this.Construct(EntityType.Warden, old.EntityId, random);

            var loadDrawStart = random.Draws.Count;
            var fresh = Assert.IsType<Warden>(EntitySpawner.Create(EntityType.Warden, this.world));
            ((MobRandom)fresh.Random).UseSource(random);
            Assert.Same(fresh, EntityNbt.Restore(fresh, saved));
            fresh.EntityId = old.EntityId;
            fresh.Anger.LookupDelay = this.AngerLookupDelay;
            var loadDrawEnd = random.Draws.Count;
            var loaded = Assert.IsType<NbtCompound>(EntityNbt.Save(fresh));
            if (action.TryGetProperty("unknownBrainEntry", out var kept))
                CheckAndRemoveUnknownMemory(loaded, kept.GetString()!);
            this.CompareSave(expected["loaded"], loaded, tick, "results[].loaded");

            await old.RemoveAsync();
            Assert.True(this.world.TrySpawnEntity(fresh));
            this.tickOrder.Remove(old);
            this.tickOrder.Add(fresh);
            this.lead = new SeededMob(fresh, random);
            this.gate = SeedGate(fresh, input.GetProperty("gateSeed").GetInt64());
            this.CompareSnapshot("results[].after", expected["after"]!.AsObject(), tick, ticked: false);

            foreach (var compared in new[] { "before", "after", "saved", "loaded" })
            {
                expected.Remove(compared);
            }

            return new JsonObject
            {
                ["kind"] = "reload",
                ["constructorDrawStart"] = constructorDrawStart,
                ["loadDrawStart"] = loadDrawStart,
                ["loadDrawEnd"] = loadDrawEnd
            };
        }

        // The capture's unknown entry: an integer 1 among the saved brain's memories.
        private static void AddUnknownMemory(NbtCompound saved, string name)
        {
            Assert.True(saved.TryGetTag<NbtCompound>("Brain", out var brain));
            Assert.True(brain.TryGetTag<NbtCompound>("memories", out var memories));
            memories.Set(new NbtTag<int>(name, 1));
        }

        // Check Obsidian's saved value before removing the entry that vanilla drops.
        private static void CheckAndRemoveUnknownMemory(NbtCompound loaded, string name)
        {
            Assert.True(loaded.TryGetTag<NbtCompound>("Brain", out var brain));
            Assert.True(brain.TryGetTag<NbtCompound>("memories", out var memories));
            Assert.True(
                memories.TryGetTag<NbtTag<int>>(name, out var entry) && entry.Value == 1,
                $"Expected the resaved Brain memory '{name}' to be the injected integer 1.");
            memories.Remove(name);
        }

        // Replaces the saved anger with the script's suspects, in vanilla's form.
        private void SetSavedSuspects(NbtCompound saved, JsonElement entries)
        {
            var suspects = new NbtList(NbtTagType.Compound, "suspects");
            foreach (var entry in entries.EnumerateArray())
            {
                var suspect = new NbtCompound();
                suspect.Set(new NbtArray<int>("uuid", EntityNbt.UuidToInts(this.ActorOf(entry).Uuid)));
                suspect.Set(new NbtTag<int>("anger", entry.GetProperty("amount").GetInt32()));
                suspects.Add(suspect);
            }

            var anger = new NbtCompound("anger");
            anger.Set(suspects);
            saved.Set(anger);
        }

        private void CompareSave(JsonNode? expected, NbtCompound tag, int tick, string path)
        {
            var vanilla = expected!.DeepClone().AsObject();
            var obsidian = SavedState(tag);
            SortSuspects(vanilla);
            SortSuspects(obsidian);
            result.Compare(vanilla, obsidian, tick, path);
        }

        // Ticked is whether the warden has ticked since it was built: until then its fluids aren't compared (see
        // Exclusions).
        private void CompareSnapshot(string name, JsonObject expected, int tick, bool ticked = true)
        {
            var actual = this.ObserveWarden();
            if (!ticked)
            {
                foreach (var field in new[] { "water", "waterHeight", "lava" })
                {
                    Assert.True(expected.Remove(field), $"The capture has no {field}");
                    actual.Remove(field);
                }
            }

            result.CompareObjects(expected, actual, tick, name);
        }

        // Vanilla counts an id for every entity it constructs, those that are given another afterwards included.
        private int NextEntityId() => ++this.lastEntityId;

        // A projectile's random, seeded by the count of them. Vanilla's Entity constructor takes two longs for the
        // UUID before the projectile's own draws.
        private (TickRandom Random, Guid Uuid) NextProjectileRandom()
        {
            var random = new TickRandom(root.GetProperty("projectileSeed").GetInt64() + this.projectilesCreated++);
            return (random, TakeUuidDraws(random));
        }

        // Lists the entities the level has taken in by itself since the last look, such as drops.
        private void RegisterNewEntities()
        {
            var known = this.tickOrder.ToHashSet<Entity>(ReferenceEqualityComparer.Instance);
            var spawned = this.world.SnapshotEntities()
                .OfType<Entity>()
                .Where(entity => entity is not IPlayer && !known.Contains(entity))
                .OrderBy(entity => entity.EntityId)
                .ToArray();

            foreach (var entity in spawned)
            {
                this.tickOrder.Add(entity);
                this.actors.Add(new Actor(entity, Random: null));
            }
        }
    }

    // A living entity's UUID, then its starting yaw (one float, 24 bits, times a full turn in radians).
    private static (Guid Uuid, float Yaw) TakeUuidAndYawDraws(TickRandom random)
    {
        var uuid = TakeUuidDraws(random);
        return (uuid, random.NextFloat() * MathF.Tau);
    }

    // Entity's UUID (Mth.createInsecureUUID): two longs of two 32-bit draws each.
    private static Guid TakeUuidDraws(TickRandom random)
    {
        var most = (unchecked((ulong)random.NextLong()) & 0xffff_ffff_ffff_0fffUL) | 0x4000UL;
        var least = (unchecked((ulong)random.NextLong()) & 0x3fff_ffff_ffff_ffffUL) | 0x8000_0000_0000_0000UL;
        return Guid.ParseExact($"{most:x16}{least:x16}", "N");
    }

    // The warden's one gate, with the capture's random.
    private static Gate SeedGate(Warden warden, long seed)
    {
        var brain = Assert.IsType<MobBrain>(warden.Brain);
        var behavior = Assert.Single(brain.Behaviors().OfType<GateBehavior>());
        var random = new TickRandom(seed);
        behavior.Random = random;
        return new Gate(behavior, random, brain.ActivityOf(behavior)!.Name, [.. behavior.Children]);
    }
}
