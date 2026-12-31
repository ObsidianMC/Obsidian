#nullable enable

using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System;
using Obsidian.API;
using Obsidian.API.Entities;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.Entities;
using Obsidian.Entities.AI;
using Obsidian.Entities.AI.Brain;
using Obsidian.Entities.Factories;
using Obsidian.Nbt;
using Obsidian.Tests.Fakes;
using Obsidian.WorldData;
using Xunit;

namespace Obsidian.Tests;

public sealed partial class BreezeBrainReplay
{
    // A mob with its random.
    private sealed record SeededMob(Mob Mob, TickRandom Random);

    private sealed record SeededPlayer(Obsidian.Entities.Player Player, TickRandom Random);

    // A gate, its random and its children in the order the brain declared them.
    private sealed record Gate(GateBehavior Behavior, TickRandom Random, string Activity, BrainBehavior[] Declared);

    private sealed partial class ScenarioRun
    {
        private readonly Dictionary<IEntity, int> vanillaIds = new(ReferenceEqualityComparer.Instance);
        private readonly List<SeededPlayer> players = [];

        // The entities in the order they entered the level, the players left out.
        private readonly List<Entity> tickOrder = [];
        private readonly Dictionary<Entity, TickRandom> projectileRandoms = new(ReferenceEqualityComparer.Instance);
        private int entityCounter = root.GetProperty("entityCounter").GetInt32();
        private int arrowsCreated;
        private int breezeChargesCreated;
        private int playerChargesCreated;
        private List<Gate> gates = [];
        private SeededMob lead = null!;

        // The scenario's other mobs, which run no AI: a golem or a second breeze.
        private readonly List<SeededMob> bystanders = [];

        private Breeze Breeze => (Breeze)this.lead.Mob;

        private TestClient Client => Assert.IsType<TestClient>(this.players[0].Player.Client);

        public void Spawn()
        {
            PrepareArena(this.world, input);
            this.world.LevelData.GameTime = this.start;
            this.world.GrowthRandom = this.levelRandom;
            var levelSource = this.world.CreateEntityRandom;
            this.world.CreateEntityRandom = entity => entity is Arrow or BreezeWindCharge
                ? this.CreateProjectileRandom(entity)
                : levelSource(entity);

            this.SpawnBreeze();
            if (input.TryGetProperty("golem", out var golem))
            {
                var seed = root.GetProperty("actorSeed").GetInt64();
                this.SpawnBystander(EntityType.IronGolem, golem, seed, "golemSpawn", "golemConstructionDraws");
            }

            if (input.TryGetProperty("secondBreeze", out var second))
            {
                var seed = second.GetProperty("seed").GetInt64();
                this.SpawnBystander(EntityType.Breeze, second, seed, "secondBreezeSpawn", constructionDraws: null);
            }

            CompareSpawnDraws();

            foreach (var player in input.GetProperty("players").EnumerateArray())
            {
                this.AddPlayer(player);
            }

            this.world.SoundSeedRandom = this.soundRandom;
            this.world.GameEventQueued = this.HearGameEvent;

            void CompareSpawnDraws() => this.CompareField("spawnDraws", tick: 0, differences =>
                Compare(ReadNode(input, "spawnDraws"), Draws(this.levelRandom), "tick 0 spawnDraws", differences));
        }

        private void SpawnBreeze()
        {
            Assert.Equal("breeze", input.GetProperty("mob").GetString());
            var random = new TickRandom(input.GetProperty("seed").GetInt64());
            var breeze = (Breeze)this.Construct(EntityType.Breeze, root.GetProperty("entityId").GetInt32(), random);
            this.lead = new SeededMob(breeze, random);
            this.CompareSnapshot("constructed", ReadNode(input, "constructed")!.AsObject(), tick: 0, ticked: false);
            this.CompareField("constructionDraws", tick: 0, differences =>
                Compare(
                    ReadNode(input, "constructionDraws"),
                    Draws(random),
                    "tick 0 constructionDraws",
                    differences));

            var airborne = input.TryGetProperty("airborne", out var inAir) && inAir.GetBoolean();
            this.Place(breeze, input, onGround: !airborne);
            this.gates = SeedGates(breeze, input.GetProperty("gateSeed").GetInt64());
            this.CompareSnapshot("spawn", ReadNode(input, "spawn")!.AsObject(), tick: 0, ticked: false);
        }

        // Spawns a mob without AI and compares it with the fixture's snapshot of that name. The constructor's draws are
        // compared on their own where the fixture has a field for them; the snapshot's draws include them.
        private void SpawnBystander(
            EntityType type,
            JsonElement spec,
            long seed,
            string snapshot,
            string? constructionDraws)
        {
            var random = new TickRandom(seed);
            var mob = this.Construct(type, spec.GetProperty("id").GetInt32(), random);

            if (constructionDraws is not null)
            {
                this.CompareField(constructionDraws, tick: 0, differences =>
                    Compare(
                        ReadNode(input, constructionDraws),
                        Draws(random),
                        $"tick 0 {constructionDraws}",
                        differences));
            }

            this.Place(mob, spec, onGround: true);
            mob.AiEnabled = false;
            this.bystanders.Add(new SeededMob(mob, random));
            this.CompareFields(
                ReadNode(input, snapshot)!.AsObject(),
                ObserveBody(mob, mob.EntityId, random),
                tick: 0,
                prefix: snapshot);
        }

        // A mob as its constructor leaves it.
        private Mob Construct(EntityType type, int id, TickRandom random)
        {
            this.entityCounter++;

            var mob = Assert.IsAssignableFrom<Mob>(EntitySpawner.CreateMob(this.world, type));
            mob.EntityId = id;
            ((MobRandom)mob.Random).UseSource(random);

            var (uuid, yaw) = TakeUuidAndYawDraws(random);
            mob.Uuid = uuid;
            mob.Yaw = yaw;
            mob.LookControl.SnapHeadYaw(yaw);
            mob.InitializeAi(finalizeSpawn: false);

            this.vanillaIds.Add(mob, id);
            return mob;
        }

        private void Place(Mob mob, JsonElement spec, bool onGround)
        {
            Assert.Equal("COMMAND", spec.GetProperty("spawnReason").GetString());
            mob.Position = ReadVector(spec.GetProperty("position"));
            mob.Yaw = 0;
            mob.Pitch = 0;
            mob.LookControl.SnapHeadYaw(0);
            if (onGround)
                mob.MovementFlags |= MovementFlags.OnGround;
            mob.PersistenceRequired = true;

            EntitySpawner.SpawnBareSummon(this.world, mob);
            this.tickOrder.Add(mob);
        }

        private void AddPlayer(JsonElement spec)
        {
            this.entityCounter++;
            var index = this.players.Count;
            var player = TestServerFactory.CreateConnectedPlayer(
                context.Server,
                this.world,
                $"tick-player-{index}",
                ReadVector(spec.GetProperty("position")),
                new Guid(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, (byte)(index + 1)));

            player.EntityId = spec.GetProperty("id").GetInt32();
            player.GameMode = spec.TryGetProperty("mode", out var mode)
                ? ParseGameMode(mode)
                : GameMode.Survival;
            player.Health = 20;
            player.Yaw = spec.TryGetProperty("yaw", out var yaw) ? yaw.GetSingle() : 0;
            player.Pitch = 0;

            Assert.True(context.Server.AddPlayer(player));
            Assert.True(this.world.TryAddPlayer(player));

            var random = new TickRandom(root.GetProperty("playerSeed").GetInt64() + index);

            // Vanilla's player constructor takes these from the random the capture seeds. The rows start after them.
            TakeUuidAndYawDraws(random);
            random.Draws.Clear();

            player.ContactEffectRandom = new MobRandom(random);
            this.players.Add(new SeededPlayer(player, random));
            this.vanillaIds.Add(player, player.EntityId);
        }

        // Saves the breeze and loads it into a new one that takes its place at the end of the level's list, with the
        // same id and the same random, and returns the action's result. The binary compounds are compared as parsed. An
        // action may name an entry the brain doesn't know, which goes into the save before the load.
        private async Task<JsonObject> ReloadAsync(JsonElement action, JsonObject expected, int tick)
        {
            var old = this.Breeze;
            var random = this.lead.Random;
            this.CompareSnapshot("actionResults.before", expected["before"]!.AsObject(), tick);
            var saved = Assert.IsType<NbtCompound>(EntityNbt.Save(old));
            if (action.TryGetProperty("unknownBrainEntry", out var unknown))
                AddUnknownMemory(saved, unknown.GetString()!);
            this.CompareSave(expected, "saved", saved, tick);

            // Vanilla's constructor and its load each build a brain. The first of those takes its draws here.
            var constructorDrawStart = random.Draws.Count;
            var constructed = this.Construct(EntityType.Breeze, old.EntityId, random);
            this.vanillaIds.Remove(constructed);

            var loadDrawStart = random.Draws.Count;
            var fresh = Assert.IsType<Breeze>(EntitySpawner.Create(EntityType.Breeze, this.world));
            ((MobRandom)fresh.Random).UseSource(random);
            Assert.Same(fresh, EntityNbt.Restore(fresh, saved));
            fresh.EntityId = old.EntityId;
            var loadDrawEnd = random.Draws.Count;
            var loaded = Assert.IsType<NbtCompound>(EntityNbt.Save(fresh));
            if (action.TryGetProperty("unknownBrainEntry", out var kept))
                CheckAndRemoveUnknownMemory(loaded, kept.GetString()!);
            this.CompareSave(expected, "loaded", loaded, tick);

            await old.RemoveAsync();
            Assert.True(this.world.TrySpawnEntity(fresh));
            this.tickOrder.Remove(old);
            this.tickOrder.Add(fresh);
            this.vanillaIds.Remove(old);
            this.vanillaIds.Add(fresh, fresh.EntityId);

            this.lead = new SeededMob(fresh, random);
            this.gates = SeedGates(fresh, input.GetProperty("gateSeed").GetInt64());
            this.CompareSnapshot("actionResults.after", expected["after"]!.AsObject(), tick, ticked: false);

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

        private void CompareSave(JsonObject expected, string key, NbtCompound tag, int tick)
        {
            var native = ParseSaved(expected[key]!.GetValue<string>());
            var path = $"actionResults.{key}";
            this.CompareField(path, tick, differences =>
            {
                if (tag.TryGetTag("Brain", out var brain))
                    CompareNbt(native, brain, $"tick {tick} {path}", differences);
                else
                    differences.Add($"tick {tick} {path}: vanilla saves a Brain compound, obsidian none");
            });
        }

        // Ticked is whether the breeze has ticked since it was built: until then its water isn't compared (see
        // Exclusions).
        private void CompareSnapshot(string name, JsonObject expected, int tick, bool ticked = true)
        {
            RemovePending(expected, isRow: false);
            var actual = this.ObserveSnapshot();
            if (!ticked)
            {
                foreach (var field in new[] { "water", "waterHeight" })
                {
                    Assert.True(expected["breeze"]!.AsObject().Remove(field), $"The capture has no breeze.{field}");
                    actual["breeze"]!.AsObject().Remove(field);
                }
            }

            this.CompareFields(expected, actual, tick, name);
        }

        // A projectile's random, seeded by its type's counter. Vanilla's Entity constructor takes two longs for the
        // UUID before the projectile's own draws.
        private IRandomSource CreateProjectileRandom(Entity entity)
        {
            var random = new TickRandom(this.NextProjectileSeed(entity));
            this.projectileRandoms[entity] = random;
            random.NextLong();
            random.NextLong();
            return random;
        }

        // Arrows, breezes' wind charges and players' wind charges each count from their own seed.
        private long NextProjectileSeed(Entity entity)
        {
            if (entity is Arrow)
                return root.GetProperty("arrowSeed").GetInt64() + this.arrowsCreated++;

            if (entity.Type == EntityType.WindCharge)
                return root.GetProperty("playerChargeSeed").GetInt64() + this.playerChargesCreated++;

            return root.GetProperty("chargeSeed").GetInt64() + this.breezeChargesCreated++;
        }

        // Gives the projectiles the level has taken in since the last look the capture's ids and their place in the
        // tick order.
        private void RegisterNewEntities()
        {
            // The capture's counter is local to each scenario; Obsidian's is shared by the test process.
            var spawned = this.world.SnapshotEntities()
                .OfType<Entity>()
                .Where(entity => entity is not IPlayer && !this.vanillaIds.ContainsKey(entity))
                .OrderBy(entity => entity.EntityId)
                .ToArray();
            foreach (var entity in spawned)
            {
                this.vanillaIds.Add(entity, ++this.entityCounter);
                this.tickOrder.Add(entity);
                this.born.Add(this.ObserveProjectile(entity));
            }
        }
    }

    // Entity's UUID (Mth.createInsecureUUID: two longs of two 32-bit draws each), then the starting yaw (one float,
    // 24 bits, times a full turn in radians).
    private static (Guid Uuid, float Yaw) TakeUuidAndYawDraws(TickRandom random)
    {
        var most = (unchecked((ulong)random.NextLong()) & 0xffff_ffff_ffff_0fffUL) | 0x4000UL;
        var least = (unchecked((ulong)random.NextLong()) & 0x3fff_ffff_ffff_ffffUL) | 0x8000_0000_0000_0000UL;
        var yaw = random.NextFloat() * MathF.Tau;
        return (Guid.ParseExact($"{most:x16}{least:x16}", "N"), yaw);
    }

    // Each gate's random, in the brain's order (priority, activity, insertion), seeded from seed up.
    private static List<Gate> SeedGates(Mob mob, long seed)
    {
        var gates = new List<Gate>();
        if (mob.Brain is not MobBrain brain)
            return gates;

        foreach (var behavior in brain.Behaviors().OfType<GateBehavior>())
        {
            var random = new TickRandom(seed + gates.Count);
            behavior.Random = random;
            gates.Add(new Gate(behavior, random, brain.ActivityOf(behavior)!.Name, [.. behavior.Children]));
        }

        return gates;
    }

    private static JsonNode? ReadNode(JsonElement source, string name) =>
        JsonNode.Parse(source.GetProperty(name).GetRawText());

    private static GameMode ParseGameMode(JsonElement mode) =>
        Enum.Parse<GameMode>(mode.GetString()!, ignoreCase: true);
}
