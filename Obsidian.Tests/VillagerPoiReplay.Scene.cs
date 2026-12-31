#nullable enable

using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System;
using System.Linq;
using Obsidian.API;
using Obsidian.API.AI;
using Obsidian.API.Blocks;
using Obsidian.API.ChunkData;
using Obsidian.Entities;
using Obsidian.Registries;
using Obsidian.Tests.Utilities;
using Obsidian.WorldData;
using Xunit;

namespace Obsidian.Tests;

public sealed partial class VillagerPoiReplay
{
    // The prepared chunks, and the box of the arena in them.
    private const int ChunkRadius = 2;
    private const int ArenaRadius = 24;
    private const int ArenaBottom = 56;
    private const int ArenaFloor = 60;
    private const int ArenaTop = 90;

    // How far above a bed's block a sleeper lies.
    private const double SleeperHeight = 0.6875;

    // Vanilla's flags for the capture's literal changes, 818.
    private const BlockUpdateFlags QuietChange = BlockUpdateFlags.Clients | BlockUpdateFlags.KnownShape
        | BlockUpdateFlags.SuppressDrops | BlockUpdateFlags.SkipBlockEntitySideEffects
        | BlockUpdateFlags.SkipOnPlace;

    private sealed partial class ScenarioRun
    {
        private void PrepareArena()
        {
            for (var x = -ChunkRadius; x <= ChunkRadius; x++)
            {
                for (var z = -ChunkRadius; z <= ChunkRadius; z++)
                {
                    // Filled before it's in the level, so that only the scenario's own blocks have light to work out.
                    var chunk = new Chunk(x, z);
                    FillArena(chunk);
                    chunk.SetChunkStatus(ChunkGenStage.full);
                    this.world.LoadRegionByChunk(x, z).SetChunk(chunk);
                }
            }

            // Vanilla's arena chunks were fully loaded and didn't tick blocks, so no literal change told a mob to find
            // a new path.
            this.world.NavigationChunksOnlyLoaded = true;
            this.world.SnapshotPlayers();
            this.world.LevelData.Difficulty = Difficulty.Easy;
            this.ApplyFarmRules();

            this.ApplySetup();
        }

        private void ApplySetup()
        {
            if (input.TryGetProperty("blocks", out var blocks))
            {
                foreach (var block in blocks.EnumerateArray())
                {
                    this.SetBlock(ReadBlock(block), BlocksRegistry.Sandstone);
                }
            }

            if (input.TryGetProperty("fills", out var fills))
            {
                foreach (var fill in fills.EnumerateArray())
                {
                    this.Fill(fill, ParseBlock(fill.GetProperty("block").GetString()!));
                }
            }

            foreach (var state in input.GetProperty("states").EnumerateArray())
            {
                this.SetBlock(ReadBlock(state.GetProperty("pos")), StateOf(state));
            }

            // Vanilla's arena had its light worked out before the villagers came: a roof keeps the sky's off.
            this.world.Lighting.Flush(TimeSpan.Zero);

            this.TakeSetupTickets();
            this.AddRemoteHome();
        }

        private void SetBlock(Vector position, IBlock block) =>
            this.world.BlockUpdates.SetBlock(position, block, QuietChange);

        private void Fill(JsonElement fill, IBlock block)
        {
            var from = ReadBlock(fill.GetProperty("from"));
            var to = ReadBlock(fill.GetProperty("to"));

            for (var x = from.X; x <= to.X; x++)
            {
                for (var y = from.Y; y <= to.Y; y++)
                {
                    for (var z = from.Z; z <= to.Z; z++)
                    {
                        this.SetBlock(new Vector(x, y, z), block);
                    }
                }
            }
        }

        // Runs an action and returns the result the capture records for it, if it records one.
        private async Task<JsonObject?> ActAsync(string kind, JsonElement action, int tick)
        {
            switch (kind)
            {
                case "clock":
                    // SetClocks applied it before the row's first action.
                    return null;

                case "block":
                    this.SetBlock(ReadBlock(action.GetProperty("pos")), StateOf(action));
                    return null;
                case "fill":
                    this.Fill(action, StateOf(action));
                    return null;

                case "job_memory":
                    this.SetClaim(action, VanillaMemories.JobSite);
                    return null;
                case "potential_memory":
                    this.SetClaim(action, VanillaMemories.PotentialJobSite);
                    return null;
                case "home_memory":
                    this.SetClaim(action, VanillaMemories.Home);
                    return null;

                case "secondary_memory":
                    this.SetSecondarySites(action);
                    return null;
                case "item_cooldown":
                    this.SetItemCooldown(action);
                    return null;
                case "clear_targets":
                    this.ClearTargets(action);
                    return null;

                case "snap":
                    var snapped = this.ActorOf(action).Villager;
                    Assert.True(snapped.MoveInstantly(this.world, ReadPoint(action.GetProperty("position"))));
                    snapped.Motion = VectorD.Zero;
                    return null;
                case "age":
                    this.ActorOf(action).Villager.Age = action.GetProperty("age").GetInt32();
                    return null;

                case "refresh_profession":
                    SetProfession(this.ActorOf(action).Villager, action.GetProperty("profession").GetString()!);
                    return null;
                case "blocked_since":
                    this.SetBlockedSince(action);
                    return null;

                case "sleep_villager":
                    var sleeper = this.ActorOf(action).Villager;
                    Assert.True(sleeper.StartSleeping(ReadBlock(action.GetProperty("pos"))));
                    return null;
                case "sleep_player":
                    this.observer.GameMode = GameMode.Survival;
                    this.SleepObserver(ReadBlock(action.GetProperty("pos")));

                    return new JsonObject
                    {
                        ["actor"] = this.observer.EntityId,
                        ["kind"] = kind,
                        ["pose"] = PoseName(this.observer.Pose)
                    };

                case "hurt":
                    await this.ActorOf(action).Villager.DamageCombatAsync(
                        null,
                        action.GetProperty("amount").GetSingle(),
                        CombatDamageKind.Generic);
                    return null;
                case "last_woken":
                    this.ActorOf(action).Villager.MemoryStore.Set(
                        VanillaMemories.LastWoken,
                        this.world.LevelData.GameTime - action.GetProperty("elapsed").GetInt64());
                    return null;
                case "use_offer":
                    UseOffer(this.ActorOf(action).Villager, action);
                    return null;

                case "completed_trade":
                    return this.CompleteTrade(kind, this.ActorOf(action));

                case "kill":
                    var killed = this.ActorOf(action).Villager;
                    await killed.KillAsync(killed);
                    return null;
                case "discard":
                    await this.ActorOf(action).Villager.RemoveAsync();
                    return null;

                case "reload":
                    return await this.ReloadBesidePoisAsync(kind, this.ActorOf(action), tick);
                case "reopen_poi":
                    return await this.ReopenPoisAsync(kind, action, tick);

                case "poi_ticket":
                    this.ChangeTicket(ReadBlock(action.GetProperty("pos")), action.GetProperty("take").GetBoolean());
                    return null;

                case "flush_poi":
                    await this.world.Pois.SaveAsync();
                    return null;
                case "unload_poi_chunk":
                    var evicted = ReadBlock(action.GetProperty("pos"));
                    await this.world.Pois.EvictAsync(evicted.X >> 4, evicted.Z >> 4);
                    return null;
                case "load_poi_chunk":
                    var restored = ReadBlock(action.GetProperty("pos"));
                    await this.world.Pois.LoadAsync(restored.X >> 4, restored.Z >> 4);
                    return null;

                default:
                    throw new InvalidOperationException($"Unknown action {kind}");
            }
        }

        private Actor ActorOf(JsonElement action)
        {
            var id = action.GetProperty("actor").GetInt32();
            return this.actors.Single(actor => actor.Villager.EntityId == id);
        }

        // Installs a claim without a ticket. Only a brain that registers the memory can hold it.
        private void SetClaim(JsonElement action, MemoryKey<GlobalPos> key)
        {
            var villager = this.ActorOf(action).Villager;
            if (!villager.MemoryStore.IsRegistered(key))
                return;

            var dimension = action.TryGetProperty("dimension", out var given)
                ? given.GetString()!
                : this.world.DimensionName;
            villager.MemoryStore.Set(key, new GlobalPos
            {
                Dimension = dimension,
                Pos = ReadBlock(action.GetProperty("pos"))
            });
        }

        private void SetBlockedSince(JsonElement action)
        {
            var memories = this.ActorOf(action).Villager.MemoryStore;
            if (!memories.IsRegistered(VanillaMemories.CantReachWalkTargetSince))
                return;

            var since = this.world.LevelData.GameTime - action.GetProperty("elapsed").GetInt64();
            memories.Erase(VanillaMemories.WalkTarget);
            memories.Set(VanillaMemories.CantReachWalkTargetSince, since);
        }

        // Puts the observer in the bed without asking whether they may sleep. The foot follows the head's occupancy.
        private void SleepObserver(Vector head)
        {
            var bed = this.world.BlockUpdates.GetBlock(head)!;
            Assert.True(this.world.BlockUpdates.SetBlock(
                head,
                bed.WithProperty("occupied", "true"),
                BlockUpdateFlags.All));

            this.observer.Position = new VectorD(head.X + 0.5, head.Y + SleeperHeight, head.Z + 0.5);
            this.observer.Motion = VectorD.Zero;
            this.observer.BedBlockPosition = head;
            this.observer.Pose = Pose.Sleeping;
        }

        // The capture's trade has no customer, so it can't go through a menu. This gives the villager what a finished
        // trade leaves with it: the ambient counter's reset, the draw for the experience orb and the offer's 2 XP.
        private JsonObject CompleteTrade(string kind, Actor actor)
        {
            const int offerExperience = 2;
            var villager = actor.Villager;

            villager.AmbientSoundTime = -80;
            var orbValue = 3 + actor.Random.NextInt(4);
            villager.VillagerXp += offerExperience;
            this.world.SpawnExperienceOrbs(villager.Position + new VectorD(0, 0.5, 0), (short)orbValue);

            return new JsonObject
            {
                ["actor"] = villager.EntityId,
                ["kind"] = kind,
                ["uses"] = 1,
                ["xp"] = villager.VillagerXp
            };
        }
    }

    // Fills what a chunk has of the arena.
    private static void FillArena(Chunk chunk)
    {
        for (var x = chunk.X * 16; x < chunk.X * 16 + 16; x++)
        {
            for (var z = chunk.Z * 16; z < chunk.Z * 16 + 16; z++)
            {
                if (Math.Abs(x) <= ArenaRadius && Math.Abs(z) <= ArenaRadius)
                    FillColumn(chunk, x, z);
            }
        }
    }

    // Sandstone, a floor of sand and air above, which is in full sky light.
    private static void FillColumn(IChunk chunk, int x, int z)
    {
        for (var y = ArenaBottom; y <= ArenaTop; y++)
        {
            var block = BlocksRegistry.Air;
            if (y < ArenaFloor)
                block = BlocksRegistry.Sandstone;
            else if (y == ArenaFloor)
                block = BlocksRegistry.Sand;

            chunk.SetBlock(x, y, z, block);
            chunk.SetLightLevel(x, y, z, LightType.Sky, y > ArenaFloor ? 15 : 0);
        }
    }

    private static IBlock StateOf(JsonElement source) => ParseBlock(source.GetProperty("state").GetString()!);

    // Vanilla's own block names come with their namespace or without it.
    private static IBlock ParseBlock(string state) =>
        BlockProbes.ParseState(state.Contains(':') ? state : $"minecraft:{state}");

    private static Vector ReadBlock(JsonElement values) =>
        new(values[0].GetInt32(), values[1].GetInt32(), values[2].GetInt32());

    private static VectorD ReadPoint(JsonElement values) =>
        new(values[0].GetDouble(), values[1].GetDouble(), values[2].GetDouble());
}
