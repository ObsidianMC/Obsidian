#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Obsidian.API;
using Obsidian.API.Blocks;
using Obsidian.API.ChunkData;
using Obsidian.API.Inventory;
using Obsidian.API.Registries;
using Obsidian.Entities;
using Obsidian.Entities.AI;
using Obsidian.Entities.AI.Brain;
using Obsidian.Entities.Factories;
using Obsidian.Registries;
using Obsidian.Tests.Fakes;
using Obsidian.Utilities;
using Obsidian.WorldData;
using Xunit;
using GamePlayer = Obsidian.Entities.Player;

namespace Obsidian.Tests;

public sealed partial class PiglinBrainReplay
{
    private static readonly HashSet<string> ActorFields = new(StringComparer.Ordinal)
    {
        "id", "mob", "seed", "gateSeed", "spawnReason", "position", "immune", "noAi", "age",
        "constructionDraws", "constructedNbt", "spawnState", "spawnBrain", "spawnNbt", "savedSpawnBrain",
        "spawnBrainNbt", "spawnMobDraws", "nextSpawnRandom", "nextSpawnLevel", "spawnLevelDrawsEnd",
    };

    private static readonly HashSet<string> CaseFields = new(ActorFields, StringComparer.Ordinal)
    {
        "name", "ticks", "actions", "actors", "playerPosition", "playerSeed", "secondPlayer", "playerCooldowns",
        "difficulty", "levelSeed", "universalAnger", "forgiveDeadPlayers", "mobGriefing", "fills",
        "repellentSite", "doorSite", "beforeFirstTick", "spawnDraws", "observations",
        "weaponTrace", "projectileSeed", "childSeed", "childGateSeed", "itemSeed", "kineticWeapon",
        "kineticAttackRange",
        "itemTrace", "barterSeed", "barterSequence",
        "huntTrace", "lootSeed", "lootTables", "lootSequences", "startGameTime",
    };

    private sealed record SeededActor(Mob Mob, TickRandom Random, List<Gate> Gates)
    {
        /// <summary>The gate a piglin looks around with while it rides, which the capture lists apart.</summary>
        public Gate? RideGate => this.Gates.Find(gate => gate.Label == RideGateLabel);

        /// <summary>The gates the capture lists with the mob.</summary>
        public IEnumerable<Gate> OwnGates => this.Gates.Where(gate => gate.Label != RideGateLabel);
    }

    private sealed record SeededPlayer(GamePlayer Player, TickRandom Random);

    private sealed class OrdinarySpawnDate : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 7, 1, 12, 0, 0, TimeSpan.Zero);
    }

    private sealed partial class ScenarioRun
    {
        private Vector? doorPosition;
        private Vector? repellentPosition;

        public async Task SpawnAsync()
        {
            AssertKnownFields(input, CaseFields);
            this.PrepareArena();
            this.world.LevelData.GameTime = this.start;
            this.world.TimeProvider = new OrdinarySpawnDate();
            this.world.GrowthRandom = this.levelRandom;
            this.world.SoundSeedRandom = this.soundRandom;
            this.SetRule(0, "universal_anger", input.GetProperty("universalAnger").GetBoolean());
            this.SetRule(0, "forgive_dead_players", input.GetProperty("forgiveDeadPlayers").GetBoolean());
            this.SetRule(0, "mob_griefing", input.GetProperty("mobGriefing").GetBoolean());

            this.lead = await this.SpawnActorAsync(input, root.GetProperty("entityId").GetInt32(), "lead");
            Assert.IsType<Piglin>(this.lead.Mob);
            if (input.TryGetProperty("actors", out var additional))
            {
                foreach (var spec in additional.EnumerateArray())
                {
                    AssertKnownFields(spec, ActorFields);
                    var id = spec.GetProperty("id").GetInt32();
                    var actor = await this.SpawnActorAsync(spec, id, $"actors[{this.actors.Count}]");
                    this.actors.Add(actor);
                }
            }

            this.Report.Compare(0, "spawnDraws", ReadNode(input, "spawnDraws"), Draws(this.levelRandom));
            this.SpawnPlayers();
            this.PrepareWeaponReplay();
            foreach (var actor in this.order)
                Assert.True(this.world.TrySpawnEntity(actor.Mob));

            this.Report.Compare(0, "beforeFirstTick", ReadNode(input, "beforeFirstTick"), this.ObserveCombatMemories());
            if (this.doorPosition is not null)
                this.world.GameEventQueued = this.ObserveDoorEvent;
        }

        private async Task<SeededActor> SpawnActorAsync(JsonElement spec, int id, string field)
        {
            var type = MobType(spec.GetProperty("mob").GetString());
            var mob = Assert.IsAssignableFrom<Mob>(EntitySpawner.CreateMob(this.world, type));

            var random = new TickRandom(spec.GetProperty("seed").GetInt64());
            Assert.IsType<MobRandom>(mob.Random).UseSource(random);
            mob.EntityId = id;

            var reason = spec.TryGetProperty("spawnReason", out var spawnReason)
                ? Enum.Parse<PiglinSpawnReason>(spawnReason.GetString()!, ignoreCase: true)
                : PiglinSpawnReason.Command;
            if (mob is Piglin piglin)
                piglin.SpawnReason = reason;
            // Vanilla's brute and wither skeleton spawn the same for every reason, which the recorded spawn confirms.
            else if (reason != PiglinSpawnReason.Command && mob is not (PiglinBrute or WitherSkeleton))
                throw new InvalidDataException($"No spawn reason seam for {type} with {reason}");

            // The vanilla capture reseeds an existing mob, then takes the constructor identity and yaw draws
            // and builds the brain on the same stream before performing any spawn finalization.
            mob.Uuid = SeededUuid(random);
            mob.Yaw = random.NextFloat() * (float)(2 * Math.PI);
            mob.LookControl.SnapHeadYaw(mob.Yaw);
            mob.InitializeAi(finalizeSpawn: false);
            this.Report.Compare(0, $"{field}.constructionDraws", ReadNode(spec, "constructionDraws"), Draws(random));
            var constructed = ObserveSpawnNbt(Save(mob));
            this.DropDefaultAttributes(ReadNode(spec, "constructedNbt")!.AsObject(), constructed, mob);
            this.Report.Compare(0, $"{field}.constructedNbt", ReadNode(spec, "constructedNbt"), constructed);

            random.Draws.Clear();
            var position = ReadVector(spec.GetProperty("position"));
            await mob.UpdatePositionAsync(position, 0, 0, MovementFlags.OnGround);
            mob.LookControl.SnapHeadYaw(0);
            // The item capture undoes the persistence its placement gives, so what a piglin takes has to give it.
            mob.PersistenceRequired = !this.ItemTrace;
            var companions = mob.FinalizeBareSpawn(this.world, this.levelRandom);
            Assert.Null(companions.Vehicle);
            Assert.Null(companions.Passenger);
            if (spec.TryGetProperty("age", out var age))
                Assert.IsType<Hoglin>(mob).Age = age.GetInt32();

            this.CompareSpawn(spec, mob, random, field);
            this.CompareKineticComponents(spec, mob, field);

            var immune = spec.TryGetProperty("immune", out var immunity) && immunity.GetBoolean();
            if (mob is Piglin ordinary)
                ordinary.IsImmuneToZombification = immune;
            else if (mob is PiglinBrute brute)
                brute.IsImmuneToZombification = immune;
            else if (this.HuntTrace && mob is Hoglin hoglin)
                hoglin.IsImmuneToZombification = immune;

            mob.AiEnabled = !spec.TryGetProperty("noAi", out var noAi) || !noAi.GetBoolean();
            var actor = new SeededActor(mob, random, SeedGates(mob, spec.GetProperty("gateSeed").GetInt64()));
            this.order.Add(actor);
            this.known.Add(mob);
            return actor;
        }

        private void SpawnPlayers()
        {
            var id = root.GetProperty("playerId").GetInt32();
            this.AddPlayer(id, ReadVector(input.GetProperty("playerPosition")), "tick-player");
            if (input.TryGetProperty("secondPlayer", out var spec))
            {
                var second = ReadVector(spec.GetProperty("position"));
                this.AddPlayer(spec.GetProperty("id").GetInt32(), second, "second-player");
            }
        }

        private void AddPlayer(int id, VectorD position, string name)
        {
            var index = this.players.Count;
            var uuid = new Guid(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, (byte)(index + 1));
            var player = TestServerFactory.CreateConnectedPlayer(context.Server, this.world, name, position, uuid);
            player.EntityId = id;
            player.GameMode = GameMode.Survival;
            player.Health = 20;
            player.Yaw = 0;
            player.Pitch = 0;
            Assert.True(context.Server.AddPlayer(player));
            Assert.True(this.world.TryAddPlayer(player));

            var random = new TickRandom(input.GetProperty("playerSeed").GetInt64() + index);
            player.ContactEffectRandom = new MobRandom(random);
            this.players.Add(new SeededPlayer(player, random));
        }

        private void SetRule(int tick, string key, bool value)
        {
            this.world.LevelData.GameRules[key] = value ? "true" : "false";
            this.Report.Compare(tick, $"gameRules.{key}", JsonValue.Create(value),
                JsonValue.Create(this.world.LevelData.GetBooleanRule(key)));
        }

        private async Task<JsonArray> ActAsync(int tick, JsonObject row)
        {
            var results = new JsonArray();
            var acted = false;
            foreach (var action in input.GetProperty("actions").EnumerateArray())
            {
                if (action.GetProperty("tick").GetInt32() != tick)
                    continue;

                acted = true;
                await this.ApplyActionAsync(tick, action, results, row);
                if (this.ItemTrace)
                    this.FinishItemAction(action);
            }

            this.FinishItemActions(acted);

            return results;
        }

        private async Task ApplyActionAsync(int tick, JsonElement action, JsonArray hits, JsonObject row)
        {
            var kind = action.GetProperty("kind").GetString();
            var value = action.TryGetProperty("value", out var declared) ? declared : default;

            switch (kind)
            {
                case "place":
                    await PlacePlayerAsync(this.RecipientPlayer(action), action);
                    break;
                case "game_mode":
                    this.RecipientPlayer(action).GameMode =
                        Enum.Parse<GameMode>(action.GetProperty("mode").GetString()!, ignoreCase: true);
                    break;
                case "equip":
                    EquipPlayer(this.RecipientPlayer(action), action);
                    break;

                case "player_max_health":
                    var player = this.RecipientPlayer(action);
                    Assert.True(player.TryUpdateAttribute("minecraft:max_health", value.GetSingle()));
                    player.Health = player.MaxHealth;
                    break;
                case "mob_place":
                    var body = this.Recipient(action);
                    var at = ReadVector(action.GetProperty("position"));

                    // The level files a mob under its region, so one placed across a border has to change regions too.
                    // Otherwise the level refuses its first step back over that border.
                    Assert.True(this.world.TryMoveEntity(body, body.Position, at));
                    await body.UpdatePositionAsync(at, body.MovementFlags | MovementFlags.OnGround);
                    body.Motion = VectorD.Zero;
                    break;

                case "mob_equip":
                    var slot = action.GetProperty("slot").GetString();
                    var equipmentSlot = Assert.Single(Enum.GetValues<EquipmentSlot>(), candidate =>
                        SlotName(candidate) == slot);
                    this.Recipient(action).SetEquipment(equipmentSlot, ReadStack(action));
                    break;

                case "piglin_baby":
                    Assert.IsType<Piglin>(this.Recipient(action)).IsBaby = value.GetBoolean();
                    break;
                case "hoglin_baby":
                    Assert.IsType<Hoglin>(this.Recipient(action)).IsBaby = value.GetBoolean();
                    break;
                case "mob_effect":
                    AddEffect(this.Recipient(action), action);
                    break;

                case "mob_hurt":
                    var attacker = this.Attacker(action);
                    hits.Add(await this.HurtAsync(this.Recipient(action), attacker, action));
                    break;
                case "player_hurt":
                    hits.Add(await this.HurtAsync(this.RecipientPlayer(action), null, action));
                    break;

                case "discard":
                case "mob_remove":
                    await this.Recipient(action).RemoveAsync();
                    break;

                case "universal_anger":
                case "forgive_dead_players":
                case "mob_griefing":
                    this.SetRule(tick, kind, value.GetBoolean());
                    break;

                case "set_block":
                    var position = ReadBlock(action.GetProperty("position"));
                    this.SetBlock(position, BlocksRegistry.Get(BlockId(action.GetProperty("block"))));
                    break;
                case "campfire_lit":
                    var campfire = BlocksRegistry.Get("minecraft:soul_campfire")
                        .WithProperty("lit", value.GetBoolean());
                    this.SetBlock(this.repellentPosition!.Value, campfire);
                    break;
                case "place_door":
                    this.PlaceDoor();
                    break;

                case "reload":
                    await this.ReloadAsync(row);
                    break;
                default:
                    await this.ApplyWeaponActionAsync(tick, kind, action, hits);
                    break;
            }
        }

        private Mob Recipient(JsonElement action) => action.TryGetProperty("actor", out var actor)
            ? this.actors[actor.GetInt32()].Mob
            : this.lead.Mob;

        private GamePlayer RecipientPlayer(JsonElement action) =>
            this.players[action.TryGetProperty("player", out var player) ? player.GetInt32() : 0].Player;

        private Living? Attacker(JsonElement action)
        {
            if (action.TryGetProperty("attacker", out var actor))
                return this.actors[actor.GetInt32()].Mob;

            return action.TryGetProperty("player", out _) ? this.RecipientPlayer(action) : null;
        }

        private async Task<JsonObject> HurtAsync(Living victim, Living? attacker, JsonElement action)
        {
            var before = victim.Health;
            var hit = new Living.HitResult();
            var damage = attacker is null ? CombatDamageKind.Generic : CombatDamageKind.Melee;
            // The player damage-event map has Magic as its unarmored, unattributed direct damage entry.
            if (attacker is null && victim is GamePlayer)
                damage = CombatDamageKind.Magic;

            await victim.DamageCombatAsync(attacker, action.GetProperty("amount").GetSingle(), damage, result: hit);
            this.ObservePackets();
            return new JsonObject
            {
                ["kind"] = "hurt",
                ["victim"] = victim.EntityId,
                ["attacker"] = attacker?.EntityId,
                ["healthBefore"] = before,
                ["accepted"] = hit.Accepted,
                ["healthAfter"] = victim.Health,
                ["combatMemories"] = this.ObserveCombatMemories(),
            };
        }

        private static async Task PlacePlayerAsync(GamePlayer player, JsonElement action)
        {
            if (action.TryGetProperty("position", out var position))
                await player.UpdatePositionAsync(ReadVector(position), player.MovementFlags);

            if (action.TryGetProperty("yaw", out var yaw))
                player.Yaw = yaw.GetSingle();

            if (action.TryGetProperty("pitch", out var pitch))
                player.Pitch = pitch.GetSingle();
        }

        private static void EquipPlayer(GamePlayer player, JsonElement action)
        {
            var slot = action.GetProperty("slot").GetString() switch
            {
                "head" => 5,
                "chest" => 6,
                "legs" => 7,
                "feet" => 8,
                "mainhand" => player.CurrentHeldItemSlot,
                "offhand" => 45,
                var name => throw new InvalidDataException($"Unknown player equipment slot '{name}'"),
            };

            var item = ReadStack(action);

            // Vanilla applies what a player wears in the player's own tick, which the capture never runs, so its armor
            // protects nobody. Obsidian applies it as a hit lands, so the replay's armor comes without the modifiers.
            if (slot is >= 5 and <= 8)
                item.RemoveComponents.Add(DataComponentType.AttributeModifiers);

            player.Inventory.SetItem(slot, item);
        }

        private static ItemStack ReadStack(JsonElement action)
        {
            Assert.True(ItemsRegistry.TryGet(BlockId(action.GetProperty("item")), out var item));
            var count = action.TryGetProperty("count", out var amount) ? amount.GetInt32() : 1;
            return new ItemStack(item, count);
        }

        private static void AddEffect(Mob mob, JsonElement action)
        {
            var id = action.GetProperty("effect").GetString()!;
            var effect = Enum.Parse<PotionEffect>(id[(id.IndexOf(':') + 1)..], ignoreCase: true);
            var duration = action.GetProperty("duration").GetInt32();
            var amplifier = action.GetProperty("amplifier").GetInt32();
            mob.AddPotionEffect((int)effect - 1, duration, amplifier);
        }

        private void PrepareArena()
        {
            const int chunkRadius = 2;
            for (var x = -chunkRadius; x <= chunkRadius; x++)
            {
                for (var z = -chunkRadius; z <= chunkRadius; z++)
                {
                    var chunk = new Chunk(x, z);
                    chunk.SetChunkStatus(ChunkGenStage.full);
                    this.world.LoadRegionByChunk(x, z).SetChunk(chunk);
                }
            }

            // Vanilla only had the capture's chunks fully loaded, so a block change told no mob to find a new path.
            this.world.NavigationChunksOnlyLoaded = true;
            this.world.DayTime = 18000;
            this.world.LevelData.Difficulty = Enum.Parse<Difficulty>(
                input.GetProperty("difficulty").GetString()!,
                true);
            this.FillBox(new Vector(-24, 56, -24), new Vector(24, 59, 24), BlocksRegistry.Sandstone);
            this.FillBox(new Vector(-24, 60, -24), new Vector(24, 60, 24), BlocksRegistry.Sand);
            foreach (var fill in input.GetProperty("fills").EnumerateArray())
            {
                var from = ReadBlock(fill.GetProperty("from"));
                var to = ReadBlock(fill.GetProperty("to"));
                this.FillBox(from, to, BlocksRegistry.Get(BlockId(fill.GetProperty("block"))));
            }

            if (input.TryGetProperty("repellentSite", out var repellent))
                this.repellentPosition = ReadBlock(repellent);

            if (input.TryGetProperty("doorSite", out var door))
                this.doorPosition = ReadBlock(door.GetProperty("position"));
        }

        private void FillBox(Vector from, Vector to, IBlock block)
        {
            for (var x = from.X; x <= to.X; x++)
            {
                for (var z = from.Z; z <= to.Z; z++)
                {
                    var chunk = this.world.GetLoadedChunk(x >> 4, z >> 4)!;

                    for (var y = from.Y; y <= to.Y; y++)
                    {
                        var position = new Vector(x, y, z);
                        chunk.SetBlock(position, block);
                        this.world.UpdateBlockEntity(chunk, position, block);
                    }
                }
            }
        }

        private void PlaceDoor()
        {
            var position = this.doorPosition!.Value;
            var spec = input.GetProperty("doorSite");
            var facing = spec.GetProperty("facing").GetString()!;
            var door = BlocksRegistry.Get("minecraft:oak_door").WithProperty("facing", facing);
            this.SetBlock(position, door.WithProperty("half", "lower"));
            this.SetBlock(position + Obsidian.API.Vector.Up, door.WithProperty("half", "upper"));
        }

        private void SetBlock(Vector position, IBlock block)
        {
            const BlockUpdateFlags flags = BlockUpdateFlags.Clients | BlockUpdateFlags.KnownShape
                | BlockUpdateFlags.SuppressDrops | BlockUpdateFlags.SkipBlockEntitySideEffects
                | BlockUpdateFlags.SkipOnPlace;
            this.world.BlockUpdates.SetBlock(position, block, flags);
        }

        private void ObserveBlocks(JsonObject row)
        {
            if (this.repellentPosition is Vector repellent)
                row["repellentState"] = this.BlockState(repellent);

            if (this.doorPosition is Vector door)
            {
                row["door"] = new JsonObject
                {
                    ["lower"] = this.BlockState(door),
                    ["upper"] = this.BlockState(door + Obsidian.API.Vector.Up),
                };
            }
        }

        private string BlockState(Vector position)
        {
            var block = this.world.GetLoadedBlock(position) ?? BlocksRegistry.Air;
            var properties = block.GetProperties().OrderBy(entry => entry.Key, StringComparer.Ordinal)
                .Select(entry => $"{entry.Key}={entry.Value}").ToArray();
            var name = $"Block{{{block.UnlocalizedName}}}";
            return properties.Length == 0 ? name : $"{name}[{string.Join(',', properties)}]";
        }
    }

    private static string BlockId(JsonElement property)
    {
        var name = property.GetString()!;
        return name.Contains(':') ? name : $"minecraft:{name}";
    }

    private static Vector ReadBlock(JsonElement values) => (Vector)ReadVector(values);

    private static JsonNode? ReadNode(JsonElement source, string name) =>
        JsonNode.Parse(source.GetProperty(name).GetRawText());

    private static void AssertKnownFields(JsonElement spec, HashSet<string> known)
    {
        foreach (var property in spec.EnumerateObject())
        {
            if (!known.Contains(property.Name))
                throw new InvalidDataException($"Unknown piglin replay field '{property.Name}'");
        }
    }

    private static EntityType MobType(string? name) => name switch
    {
        "piglin" => EntityType.Piglin,
        "piglin_brute" => EntityType.PiglinBrute,
        "hoglin" => EntityType.Hoglin,
        "zoglin" => EntityType.Zoglin,
        "zombified_piglin" => EntityType.ZombifiedPiglin,
        "zombie" => EntityType.Zombie,
        "wither_skeleton" => EntityType.WitherSkeleton,
        _ => throw new InvalidDataException($"Unknown piglin replay actor '{name}'"),
    };

    private static Guid SeededUuid(TickRandom random)
    {
        var most = (random.NextLong() & ~0xF000L) | 0x4000L;
        var least = (random.NextLong() & 0x3FFFFFFFFFFFFFFFL) | long.MinValue;
        return Guid.ParseExact($"{most:x16}{least:x16}", "N");
    }

    private static List<Gate> SeedGates(Mob mob, long seed)
    {
        var gates = new List<Gate>();

        foreach (var behavior in mob.Brain?.Behaviors().OfType<GateBehavior>() ?? [])
        {
            var activity = mob.Brain!.ActivityOf(behavior)?.Name;
            var label = $"{activity}:{behavior.Name}";

            var offset = mob switch
            {
                Piglin => label switch
                {
                    "idle:15" => 0,
                    "idle:16" => 1,
                    "avoid:11" => 2,
                    "avoid:12" => 3,
                    "celebrate:15" => 4,
                    RideGateLabel => 5,
                    _ => throw new InvalidDataException($"Unknown ordinary piglin gate '{label}'"),
                },
                Hoglin => activity switch
                {
                    "idle" => 0,
                    "avoid" => 1,
                    _ => throw new InvalidDataException($"Unknown hoglin gate '{label}'"),
                },
                _ => gates.Count,
            };

            var random = new TickRandom(seed + offset);
            behavior.Random = random;
            // The capture records only random draws and the cursor for species outside these three profiles.
            var observed = mob is Piglin or PiglinBrute or Hoglin ? label : null;
            gates.Add(new Gate(observed, behavior, random, [.. behavior.Children]));
        }

        // The capture lists a mob's gates by name.
        return [.. gates.OrderBy(gate => gate.Label, StringComparer.Ordinal)];
    }
}
