#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Obsidian.API;
using Obsidian.API.AI;
using Obsidian.API.Blocks;
using Obsidian.API.ChunkData;
using Obsidian.API.Inventory;
using Obsidian.API.Registries;
using Obsidian.Entities;
using Obsidian.Entities.AI;
using Obsidian.Entities.Factories;
using Obsidian.Registries;
using Obsidian.Tests.Fakes;
using Obsidian.WorldData;
using Xunit;
using GamePlayer = Obsidian.Entities.Player;

namespace Obsidian.Tests;

public sealed partial class HoglinBrainReplay
{
    private sealed record SeededActor(Mob Mob, TickRandom Random, List<Gate> Gates, string? Identity = null);

    // The capture's zombie spawn draws omit the Halloween head roll.
    private sealed class OrdinarySpawnDate : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 7, 1, 12, 0, 0, TimeSpan.Zero);
    }

    private sealed partial class ScenarioRun
    {
        private readonly List<SeededActor> actors = [];
        private readonly HashSet<int> suppliedSpawnDraws = [];
        private readonly Dictionary<int, int> piglinReactions = [];
        private readonly bool observeHerdSteps =
            input.TryGetProperty("observeHerdSteps", out var steps) && steps.GetBoolean();

        private void SpawnActors()
        {
            if (!input.TryGetProperty("actors", out var specs))
                return;

            foreach (var spec in specs.EnumerateArray())
            {
                var index = this.actors.Count;
                var path = $"actors[{index}]";
                var actorRow = input.GetProperty("observations")[0].GetProperty("actors")[index];
                actorRow.TryGetProperty("gates", out var capturedGates);
                this.CompareSeeds(spec, capturedGates, path);

                var random = new TickRandom(spec.GetProperty("seed").GetInt64());
                var levelDrawStart = this.levelRandom.Draws.Count;
                var mob = this.SpawnMob(spec, spec.GetProperty("id").GetInt32(), random);
                var gates = mob is Hoglin ? SeedGates(mob, spec.GetProperty("gateSeed").GetInt64()) : [];
                this.CompareSpawn(spec, mob, random, path);
                if (mob is Piglin piglin)
                {
                    this.PreparePiglinActuator(piglin, spec, levelDrawStart);
                    random = this.AlignPiglinRandom(piglin, spec);
                }

                this.actors.Add(new SeededActor(mob, random, gates));
            }
        }

        // The goal-driven ordinary piglin spawns from its own RNG. After comparing that native spawn, use the
        // captured age, equipment and shared stream boundary for the actor that the hoglin will sense and fight.
        private void PreparePiglinActuator(Piglin piglin, JsonElement spec, int levelDrawStart)
        {
            var spawn = spec.GetProperty("spawnState");
            var baby = spawn.GetProperty("baby").GetBoolean();
            if (piglin.IsBaby != baby)
            {
                piglin.IsBaby = baby;
                this.Report.ActorSetupControls.Add($"piglin {piglin.EntityId} age set from its captured spawn");
            }

            ApplyPiglinSpawnEquipment(piglin, spawn.GetProperty("equipment"));
            this.Report.ActorSetupControls.Add($"piglin {piglin.EntityId} equipment set from its captured spawn");

            if (this.levelRandom.Draws.Count != levelDrawStart)
                return;

            var end = spec.GetProperty("spawnLevelDrawsEnd").GetInt32();
            var captured = input.GetProperty("spawnDraws");
            for (var draw = levelDrawStart; draw < end; draw++)
            {
                this.suppliedSpawnDraws.Add(draw);
                this.levelRandom.Next(captured[draw][0].GetInt32());
            }

            if (end > levelDrawStart)
            {
                this.Report.ActorSetupControls.Add(
                    $"piglin {piglin.EntityId} used {end - levelDrawStart} captured level draw widths after spawn");
            }
        }

        private static void ApplyPiglinSpawnEquipment(Piglin piglin, JsonElement equipment)
        {
            foreach (var slot in Enum.GetValues<EquipmentSlot>())
            {
                var stack = ItemStack.Air;
                if (equipment.TryGetProperty(EquipmentSlotName(slot), out var piece))
                {
                    var captured = piece.GetProperty("stack");
                    var item = ItemsRegistry.GetSingleItem(captured.GetProperty("id").GetString()!);
                    stack = new ItemStack(item, captured.GetProperty("count").GetInt32());
                }

                piglin.SetEquipment(slot, stack);
            }
        }

        // Gives the piglin its seed's random as the captured spawn left it, so the draws it takes from then on compare.
        private TickRandom AlignPiglinRandom(Piglin piglin, JsonElement spec)
        {
            var random = new TickRandom(spec.GetProperty("seed").GetInt64());
            foreach (var draw in spec.GetProperty("constructionDraws").EnumerateArray())
            {
                random.Next(draw[0].GetInt32());
            }

            this.Report.Compare("spawn", spec.GetProperty("nextSpawnRandom"),
                JsonSerializer.SerializeToElement(random.Peek()), $"scene.mobs[{piglin.EntityId}].random");
            Assert.IsType<MobRandom>(piglin.Random).UseSource(random);
            this.Report.ActorSetupControls.Add($"piglin {piglin.EntityId} random set from its captured spawn");
            return random;
        }

        // The level draws of the spawns, without those the replay took for the ordinary piglins.
        private JsonArray WithoutSuppliedDraws(JsonArray draws) => new([.. draws
            .Where((_, index) => !this.suppliedSpawnDraws.Contains(index))
            .Select(draw => draw!.DeepClone())]);

        // An ordinary piglin a hoglin's hit hurts turns on it, which in vanilla draws how long it won't hunt from the
        // level's random, even without AI: right after its hurt, so before the next draw. Its goals here don't.
        private void TakePiglinReactionDraws()
        {
            foreach (var piglin in this.actors.Select(actor => actor.Mob).OfType<Piglin>())
            {
                var hits = piglin.AcceptedDamageCount;
                var drawn = this.piglinReactions.GetValueOrDefault(piglin.EntityId);
                this.piglinReactions[piglin.EntityId] = hits;
                for (var hit = drawn; hit < hits; hit++)
                {
                    this.levelRandom.Next(31);
                    this.Report.ActorSetupControls.Add(
                        $"piglin {piglin.EntityId} drew its hunting cooldown at tick {this.CurrentTick}");
                }
            }
        }

        // A zombie Obsidian spawns by itself draws from its own random. The capture's, spawned as a command does, draws
        // from the level's, which Obsidian's bare spawns do too.
        private void FinalizeZombieSpawn(Mob zombie)
        {
            this.world.TimeProvider = new OrdinarySpawnDate();
            zombie.InitializeAi(finalizeSpawn: false);
            var companions = zombie.FinalizeBareSpawn(this.world, this.levelRandom);
            Assert.Null(companions.Vehicle);
            Assert.Null(companions.Passenger);
        }

        private Mob SpawnMob(JsonElement spec, int id, TickRandom random)
        {
            var type = spec.GetProperty("mob").GetString() switch
            {
                "hoglin" => EntityType.Hoglin,
                "piglin" => EntityType.Piglin,
                "piglin_brute" => EntityType.PiglinBrute,
                "zombie" => EntityType.Zombie,
                var unknown => throw new InvalidDataException($"The replay has no mob {unknown}")
            };
            var mob = Assert.IsAssignableFrom<Mob>(EntitySpawner.CreateMob(this.world, type));
            mob.EntityId = id;
            Assert.IsType<MobRandom>(mob.Random).UseSource(random);
            mob.Uuid = TakeUuidAndYawDraws(random);
            mob.Position = ReadVector(spec.GetProperty("position"));
            mob.Yaw = 0;
            mob.Pitch = 0;
            mob.LookControl.SnapHeadYaw(0);
            mob.MovementFlags |= MovementFlags.OnGround;
            mob.PersistenceRequired = !spec.TryGetProperty("persistent", out var persistent) || persistent.GetBoolean();
            if (mob is Zombie)
                this.FinalizeZombieSpawn(mob);

            Assert.True(this.world.TrySpawnEntity(mob));
            mob.AiEnabled = !spec.TryGetProperty("noAi", out var noAi) || !noAi.GetBoolean();
            var immune = spec.TryGetProperty("immune", out var immunity) && immunity.GetBoolean();
            if (mob is Hoglin hoglin)
            {
                if (spec.TryGetProperty("age", out var age))
                    hoglin.Age = age.GetInt32();

                hoglin.IsImmuneToZombification = immune;
                hoglin.CannotBeHunted = spec.TryGetProperty("cannotBeHunted", out var cannot) && cannot.GetBoolean();
            }
            else if (mob is Piglin piglin)
            {
                piglin.IsImmuneToZombification = immune;
                if (spec.TryGetProperty("baby", out var baby))
                    piglin.IsBaby = baby.GetBoolean();
            }
            else if (mob is PiglinBrute brute)
            {
                brute.IsImmuneToZombification = immune;
            }

            this.known.Add(mob);
            this.order.Add(mob);
            return mob;
        }

        private async Task<JsonArray> ActAsync(int tick, JsonObject expected, JsonObject lifecycle)
        {
            var results = new JsonArray();
            var when = $"tick {tick}";
            foreach (var action in input.GetProperty("actions").EnumerateArray())
            {
                if (action.GetProperty("tick").GetInt32() != tick)
                    continue;

                this.RecordSoundPositions();

                var actor = action.TryGetProperty("actor", out var actorIndex)
                    ? this.actors[actorIndex.GetInt32()].Mob
                    : null;
                var body = actor ?? this.hoglin;
                var kind = action.GetProperty("kind").GetString();
                switch (kind)
                {
                    case "mob_place":
                        await this.PlaceMobAsync(body, action, when);
                        break;
                    case "set_block":
                        this.SetBlock(action);
                        break;
                    case "game_mode":
                        this.player.GameMode = Enum.Parse<GameMode>(action.GetProperty("mode").GetString()!, true);
                        break;
                    case "place":
                        await this.PlacePlayerAsync(action, when);
                        break;
                    case "equip":
                        this.EquipPlayer(action);
                        break;
                    case "hoglin_feed":
                        results.Add(await this.FeedHoglinAsync(Assert.IsType<Hoglin>(body)));
                        break;
                    case "mob_hurt":
                        results.Add(await this.HurtHoglinAsync(actor, action));
                        break;
                    case "mob_health":
                        body.Health = action.GetProperty("value").GetSingle();
                        break;
                    case "mob_name":
                        body.CustomName = ChatMessage.Simple(action.GetProperty("value").GetString()!);
                        break;
                    case "mob_equip":
                        var slot = Enum.Parse<EquipmentSlot>(action.GetProperty("slot").GetString()!, true);
                        body.SetEquipment(slot, ReadStack(action));
                        break;
                    case "mob_drop_chance":
                        SetMainHandDropChance(body, action.GetProperty("value").GetSingle());
                        break;
                    case "mob_effect":
                        var effect = Enum.Parse<PotionEffect>(action.GetProperty("effect").GetString()!, true);
                        body.AddPotionEffect((int)effect - 1, action.GetProperty("duration").GetInt32(),
                            action.GetProperty("amplifier").GetInt32(),
                            EntityEffectFlags.ShowParticles | EntityEffectFlags.ShowIcon);
                        break;
                    case "hoglin_exposure":
                        Assert.IsType<Hoglin>(body).TimeInOverworld = action.GetProperty("value").GetInt32();
                        break;
                    case "hoglin_immunity":
                        Assert.IsType<Hoglin>(body).IsImmuneToZombification = action.GetProperty("value").GetBoolean();
                        break;
                    case "reload":
                        await this.ReloadAsync(expected, lifecycle);
                        break;
                    case "mob_damage_cooldown":
                        this.SetHurtCooldown(body, action, when);
                        break;
                    case "hoglin_pacified_ttl":
                        this.ShortenMemory(body, VanillaMemories.Pacified, action, when);
                        break;
                    case "hoglin_avoid_ttl":
                        this.ShortenMemory(body, VanillaMemories.AvoidTarget, action, when);
                        break;
                    default:
                        throw new InvalidDataException($"The replay has no action {kind}");
                }

                this.ObservePackets();
            }

            return results;
        }

        private void SetHurtCooldown(Mob body, JsonElement action, string when)
        {
            var ticks = action.GetProperty("ticks").GetInt32();
            var lastHurt = action.GetProperty("lastHurt").GetSingle();
            body.SetHurtCooldown(ticks, lastHurt);
            this.Report.Compare(when, JsonValue.Create(ticks), JsonValue.Create(body.HurtCooldown),
                $"scene.mobs[{body.EntityId}].damageCooldown");
            this.Report.Compare(when, JsonValue.Create(lastHurt), JsonValue.Create(body.LastHurtAmount),
                $"scene.mobs[{body.EntityId}].lastHurt");
        }

        private async Task PlaceMobAsync(Mob body, JsonElement action, string when)
        {
            var position = action.GetProperty("position");
            await body.UpdatePositionAsync(ReadVector(position), body.MovementFlags | MovementFlags.OnGround);
            body.Motion = VectorD.Zero;
            this.Report.Compare(when, JsonNode.Parse(position.GetRawText()), Vector(body.Position),
                $"scene.mobs[{body.EntityId}].position");
        }

        private async Task PlacePlayerAsync(JsonElement action, string when)
        {
            if (action.TryGetProperty("position", out var position))
            {
                await this.player.UpdatePositionAsync(ReadVector(position), this.player.MovementFlags);
                this.ComparePlayerPlacement(when, position);
            }

            if (action.TryGetProperty("yaw", out var yaw))
                this.player.Yaw = yaw.GetSingle();
            if (action.TryGetProperty("pitch", out var pitch))
                this.player.Pitch = pitch.GetSingle();
        }

        private void ComparePlayerPlacement(string when, JsonElement position) =>
            this.Report.Compare(when, JsonNode.Parse(position.GetRawText()), Vector(this.player.Position),
                "scene.player.position");

        private void EquipPlayer(JsonElement action)
        {
            Assert.Equal("mainhand", action.GetProperty("slot").GetString());
            this.player.Inventory.SetItem(this.player.CurrentHeldItemSlot, ReadStack(action));
        }

        private static ItemStack ReadStack(JsonElement action)
        {
            var id = $"minecraft:{action.GetProperty("item").GetString()}";
            Assert.True(ItemsRegistry.TryGet(id, out var item));
            var count = action.TryGetProperty("count", out var value) ? value.GetInt32() : 1;
            return new ItemStack(item, count);
        }

        // The capture calls the interaction itself, without the reach a click needs, and from further than that. An
        // animal's interaction on vanilla's server is a success or a pass, which Obsidian returns as whether it was used.
        private async Task<JsonObject> FeedHoglinAsync(Hoglin body)
        {
            var heldBefore = this.player.GetHeldItem()?.Count ?? 0;
            var loveBefore = body.LoveTicks;
            var consumed = await body.FeedInReachAsync(this.player, InteractionHand.MainHand);
            return new JsonObject
            {
                ["kind"] = "feed",
                ["id"] = body.EntityId,
                ["heldBefore"] = heldBefore,
                ["loveBefore"] = loveBefore,
                ["result"] = consumed ? "Success" : "Pass",
                ["consumesAction"] = consumed,
                ["heldAfter"] = this.player.GetHeldItem()?.Count ?? 0,
                ["loveAfter"] = body.LoveTicks,
                ["persistent"] = body.PersistenceRequired
            };
        }

        private async Task<JsonObject> HurtHoglinAsync(Mob? actor, JsonElement action)
        {
            IEntity? attacker = actor;
            if (attacker is null && action.TryGetProperty("player", out var index))
            {
                Assert.Equal(0, index.GetInt32());
                attacker = this.player;
            }

            var before = this.hoglin.Health;
            var hit = new Living.HitResult();
            var kind = attacker is null ? CombatDamageKind.Generic : CombatDamageKind.Melee;
            await this.hoglin.DamageCombatAsync(attacker, action.GetProperty("amount").GetSingle(), kind, result: hit);
            return new JsonObject
            {
                ["kind"] = "hurt",
                ["healthBefore"] = before,
                ["accepted"] = hit.Accepted,
                ["healthAfter"] = this.hoglin.Health,
                ["herd"] = this.ObserveHerd()
            };
        }

        private JsonArray ObserveHerd() => new([.. this.order.Select(mob => (JsonNode)HerdState(mob))]);

        private void ShortenMemory<T>(Mob body, MemoryKey<T> key, JsonElement action, string when)
        {
            // The capture shortens an existing value. Missing retaliation can leave AVOID_TARGET empty.
            if (body.MemoryStore.TryGet(key, out var value))
            {
                body.MemoryStore.Set(key, value, action.GetProperty("value").GetInt64());
            }
            else
            {
                this.Report.Differences.Add(new Difference(
                    when, $"actions.{key.Identifier}", "existing memory to shorten", "absent"));
            }
        }

        private void BuildArena()
        {
            PrepareArena(this.world, input);
            if (!input.TryGetProperty("fills", out var fills))
                return;

            foreach (var fill in fills.EnumerateArray())
            {
                var from = ReadBlock(fill.GetProperty("from"));
                var to = ReadBlock(fill.GetProperty("to"));
                var id = $"minecraft:{fill.GetProperty("block").GetString()}";
                var block = BlocksRegistry.Get(id);
                for (var x = from.X; x <= to.X; x++)
                {
                    for (var z = from.Z; z <= to.Z; z++)
                    {
                        var chunk = this.world.GetLoadedChunk(x >> 4, z >> 4)!;
                        for (var y = from.Y; y <= to.Y; y++)
                        {
                            chunk.SetBlock(x, y, z, block);
                            this.Report.Compare(SceneCheck, JsonValue.Create(id),
                                JsonValue.Create(chunk.GetBlock(x, y, z).UnlocalizedName), $"fills[{x},{y},{z}]");
                        }
                    }
                }
            }
        }

        // The capture sets the block with these flags, so nothing around it reacts, and drops the cell's cached path
        // type. Obsidian caches path types per search only.
        private void SetBlock(JsonElement action)
        {
            const BlockUpdateFlags flags = BlockUpdateFlags.Clients | BlockUpdateFlags.KnownShape
                | BlockUpdateFlags.SuppressDrops | BlockUpdateFlags.SkipBlockEntitySideEffects
                | BlockUpdateFlags.SkipOnPlace;
            var cell = ReadBlock(action.GetProperty("position"));
            var block = BlocksRegistry.Get($"minecraft:{action.GetProperty("block").GetString()}");
            Assert.True(this.world.BlockUpdates.SetBlock(cell, block, flags));
        }

        // The blocks in the level at the cells the case watches.
        private JsonArray RepellentSites(JsonElement sites)
        {
            var row = new JsonArray();
            foreach (var site in sites.EnumerateArray())
            {
                var cell = ReadBlock(site);
                var block = this.world.GetLoadedChunk(cell.X >> 4, cell.Z >> 4)!.GetBlock(cell.X, cell.Y, cell.Z);
                row.Add(new JsonObject
                {
                    ["position"] = Vector((VectorD)cell),
                    ["state"] = BlockStateText(block)
                });
            }
            return row;
        }
    }

    // The capture's arena: sandstone below y 60, a sand floor at y 60 and air above, 49 blocks across, at midnight.
    private static void PrepareArena(World world, JsonElement input)
    {
        for (var x = -ArenaChunkRadius; x <= ArenaChunkRadius; x++)
        {
            for (var z = -ArenaChunkRadius; z <= ArenaChunkRadius; z++)
            {
                var chunk = new Chunk(x, z);
                chunk.SetChunkStatus(ChunkGenStage.full);
                world.LoadRegionByChunk(x, z).SetChunk(chunk);
            }
        }

        for (var x = -24; x <= 24; x++)
        {
            for (var z = -24; z <= 24; z++)
            {
                FillColumn(world.GetLoadedChunk(x >> 4, z >> 4)!, x, z);
            }
        }

        world.DayTime = 18000;
        world.LevelData.Difficulty = Enum.Parse<Difficulty>(input.GetProperty("difficulty").GetString()!, true);
    }

    private static void FillColumn(IChunk chunk, int x, int z)
    {
        for (var y = 56; y <= 90; y++)
        {
            var block = BlocksRegistry.Air;
            if (y < 60)
                block = BlocksRegistry.Sandstone;
            else if (y == 60)
                block = BlocksRegistry.Sand;

            chunk.SetBlock(x, y, z, block);
            chunk.SetLightLevel(x, y, z, LightType.Sky, 15);
        }
    }

    private static GamePlayer AddPlayer(RealServerContext context, JsonElement root, JsonElement position)
    {
        var player = TestServerFactory.CreateConnectedPlayer(
            context.Server,
            context.World,
            "tick-player",
            ReadVector(position),
            PlayerUuid);
        player.EntityId = root.GetProperty("playerId").GetInt32();
        player.GameMode = GameMode.Survival;
        player.Health = 20;
        player.Yaw = 0;
        player.Pitch = 0;
        Assert.True(context.Server.AddPlayer(player));
        Assert.True(context.World.TryAddPlayer(player));
        return player;
    }
}
