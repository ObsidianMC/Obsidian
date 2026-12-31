#nullable enable

using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System;
using Obsidian.API;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.Entities;
using Obsidian.Entities.AI;
using Obsidian.Entities.AI.Brain;
using Obsidian.Entities.Factories;
using Obsidian.Nbt;
using Obsidian.Tests.Fakes;
using Obsidian.Utilities;
using Xunit;

namespace Obsidian.Tests;

public sealed partial class VillagerPoiReplay
{
    // The capture's unticked player, who receives the packets and watches from the side.
    private const int ObserverId = 2100;
    private static readonly VectorD observerPosition = new(0.5, 61, 18.5);

    // Within hearing of the workstation's sounds.
    private static readonly VectorD restObserverPosition = new(0.5, 61, 12.5);

    /// <summary>One of the scenario's villagers, whose mob a reload replaces, with its random stream.</summary>
    private sealed class Actor(
        Villager villager,
        TickRandom random,
        long gateSeed,
        bool hasMeetingTrigger,
        Timeline timeline)
    {
        private GateTraces? gates;

        /// <summary>The villager's gates with the draws and orders of the row.</summary>
        public GateTraces Gates => this.gates!;

        public Villager Villager { get; set; } = villager;

        public TickRandom Random { get; } = random;

        /// <summary>How many of the row's draws its actions took, before the villager ticked.</summary>
        public int ActionDraws { get; set; }

        /// <summary>Seeds the gates of a brain the villager has had built since the last call, if there is one.</summary>
        public void SeedNewBrain()
        {
            var brain = Assert.IsType<MobBrain>(this.Villager.Brain);
            if (!ReferenceEquals(this.gates?.Brain, brain))
            {
                this.gates = new GateTraces(
                    brain,
                    this.Villager.IsBaby,
                    hasMeetingTrigger,
                    gateSeed,
                    this.Villager.EntityId,
                    timeline);
            }
        }
    }

    private sealed partial class ScenarioRun
    {
        // The villagers in the capture's order, and with the loose items in the order they last entered the level.
        private readonly List<Actor> actors = [];
        private readonly List<Entity> tickOrder = [];
        private Obsidian.Entities.Player observer = null!;
        private int dropsCreated;

        public void Spawn()
        {
            Assert.Equal("villager", input.GetProperty("mob").GetString());
            this.PrepareArena();
            this.world.LevelData.GameTime = this.start;
            this.world.LevelData.Time = input.GetProperty("dayTime").GetInt32();
            this.UseSeededRandoms();
            this.UseTradeSequence();
            this.UseLootSequences();
            this.AddObserver();
            this.world.GameEventQueued = this.HearGameEvent;

            this.emissions.Clear();
            foreach (var spec in input.GetProperty("actors").EnumerateArray())
            {
                this.AddVillager(spec);
            }

            this.AddItems();

            var expected = JsonNode.Parse(input.GetProperty("spawn").GetRawText())!.AsObject();
            this.Compare(expected, this.Observe(), tick: 0);
        }

        // Dropped items and experience each get the next stream of their own, counted up from the capture's seed.
        private void UseSeededRandoms()
        {
            this.world.GrowthRandom = this.timeline.Record("level", this.levelRandom);
            this.world.SoundSeedRandom = this.timeline.Record("sound", this.soundRandom);
            var dropSeed = root.GetProperty("dropSeed").GetInt64();
            var levelSource = this.world.CreateEntityRandom;
            this.world.CreateEntityRandom = entity => entity switch
            {
                ItemEntity drop when this.isFarm => this.AdoptDrop(drop),
                ExperienceOrb when this.isTrade => this.StartDropRandom(),
                ItemEntity or ExperienceOrb => new LegacyRandomSource(dropSeed + this.dropsCreated++),
                _ => levelSource(entity)
            };
        }

        private void AddObserver()
        {
            this.DrawObserver();
            this.observer = TestServerFactory.CreateConnectedPlayer(
                context.Server,
                this.world,
                "poi-observer",
                this.isRest || this.isFarm ? restObserverPosition : observerPosition,
                Guid.ParseExact(ObserverId.ToString("x32", CultureInfo.InvariantCulture), "N"));
            this.observer.EntityId = ObserverId;
            this.observer.GameMode = GameMode.Spectator;
            this.observer.Health = 20;
            this.PrepareCustomer();

            // A client is only sent entities in the chunks it has.
            for (var x = -ChunkRadius; x <= ChunkRadius; x++)
            {
                for (var z = -ChunkRadius; z <= ChunkRadius; z++)
                {
                    this.observer.LoadedChunks.Add(NumericsHelper.IntsToLong(x, z));
                }
            }

            Assert.True(context.Server.AddPlayer(this.observer));
            Assert.True(this.world.TryAddPlayer(this.observer));
            this.ObserveClient();
        }

        // The capture's order: construct, place, finalize, then the motion, the baby flag, the age, the profession and
        // level, the XP, the offers and the join.
        private void AddVillager(JsonElement spec)
        {
            var id = spec.GetProperty("id").GetInt32();
            var random = new TickRandom(spec.GetProperty("seed").GetInt64());
            this.timeline.Record($"mob:{id}", random);

            var position = ReadPoint(spec.GetProperty("position"));
            var villager = this.Construct(id, random, position);
            villager.Yaw = 0;
            villager.Pitch = 0;
            villager.LookControl.SnapHeadYaw(0);
            villager.MovementFlags |= MovementFlags.OnGround;
            villager.FinalizeBareSpawn(this.world, this.levelRandom);
            FillInventory(villager, spec);
            if (spec.TryGetProperty("motion", out var motion))
                villager.Motion = ReadPoint(motion);

            if (spec.TryGetProperty("baby", out var baby) && baby.GetBoolean())
                villager.IsBaby = true;

            if (spec.TryGetProperty("age", out var age))
                villager.Age = age.GetInt32();

            var hasProfession = spec.TryGetProperty("profession", out var profession);
            var hasLevel = spec.TryGetProperty("villagerLevel", out var level);
            if (hasProfession)
                villager.VillagerProfession = ProfessionNumber(profession.GetString()!);

            if (hasLevel)
                villager.VillagerLevel = level.GetInt32();

            if (hasProfession || hasLevel)
                villager.RefreshBrain();

            if (spec.TryGetProperty("xp", out var xp))
                villager.VillagerXp = xp.GetInt32();

            if (spec.TryGetProperty("offers", out var offers))
                InstallOffers(villager, offers);

            InstallGossips(villager, spec);

            Assert.True(this.world.TrySpawnEntity(villager));
            var gateSeed = spec.GetProperty("gateSeed").GetInt64();
            var actor = new Actor(villager, random, gateSeed, this.isTrade, this.timeline);
            actor.SeedNewBrain();
            this.actors.Add(actor);
            this.tickOrder.Add(villager);
        }

        // A villager as its constructor leaves it, but placed already: Obsidian makes its box as its AI starts, and
        // nothing in vanilla's constructor depends on the place.
        private Villager Construct(int id, TickRandom random, VectorD position)
        {
            var villager = Assert.IsType<Villager>(EntitySpawner.CreateMob(this.world, EntityType.Villager));
            villager.EntityId = id;
            villager.Position = position;
            ((MobRandom)villager.Random).UseSource(random);

            var (uuid, yaw) = TakeUuidAndYawDraws(random);
            villager.Uuid = uuid;
            villager.Yaw = yaw;
            villager.LookControl.SnapHeadYaw(yaw);
            villager.InitializeAi(finalizeSpawn: false);
            return villager;
        }

        // Sets the profession and has the brain built again for it, as the capture does.
        private static void SetProfession(Villager villager, string profession)
        {
            villager.VillagerProfession = ProfessionNumber(profession);
            villager.RefreshBrain();
        }

        private static int ProfessionNumber(string profession)
        {
            var index = Array.IndexOf(Villager.Professions, profession.Replace("minecraft:", string.Empty));
            Assert.True(index >= 0, $"Unknown profession {profession}");
            return index;
        }

        // Saves the villager and loads it into a new one that takes its place at the end of the level's list, with
        // the same id and the same random.
        private async Task<JsonObject> ReloadAsync(string kind, Actor actor)
        {
            var old = actor.Villager;
            var saved = Assert.IsType<NbtCompound>(EntityNbt.Save(old));
            var savedState = this.SavedState(saved);

            // Obsidian's constructor draws neither, and the load replaces both.
            TakeUuidAndYawDraws(actor.Random);
            // Vanilla's constructor also took the next id, before the load put the saved villager's in its place.
            this.nativeIds++;
            var fresh = Assert.IsType<Villager>(EntitySpawner.Create(EntityType.Villager, this.world));
            ((MobRandom)fresh.Random).UseSource(actor.Random);
            Assert.Same(fresh, EntityNbt.Restore(fresh, saved));
            fresh.EntityId = old.EntityId;

            // Taken out as an unloading chunk does, which releases no claim.
            Assert.True(this.world.RemoveEntity(old, transferring: true));
            Assert.True(this.world.TrySpawnEntity(fresh));
            this.tickOrder.Remove(old);
            this.tickOrder.Add(fresh);
            actor.Villager = fresh;

            return new JsonObject
            {
                ["kind"] = kind,
                ["actor"] = fresh.EntityId,
                ["saved"] = savedState,
                ["loaded"] = this.SavedState(Assert.IsType<NbtCompound>(EntityNbt.Save(fresh)))
            };
        }
    }

    // An entity's UUID, of two longs, then a living entity's starting yaw: one float times a full turn in radians.
    // Vanilla's constructors draw these first.
    private static (Guid Uuid, float Yaw) TakeUuidAndYawDraws(TickRandom random)
    {
        var most = (unchecked((ulong)random.NextLong()) & 0xffff_ffff_ffff_0fffUL) | 0x4000UL;
        var least = (unchecked((ulong)random.NextLong()) & 0x3fff_ffff_ffff_ffffUL) | 0x8000_0000_0000_0000UL;
        var uuid = Guid.ParseExact($"{most:x16}{least:x16}", "N");
        return (uuid, random.NextFloat() * MathF.Tau);
    }
}
