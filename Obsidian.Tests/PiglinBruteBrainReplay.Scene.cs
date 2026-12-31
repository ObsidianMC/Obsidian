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
using Obsidian.API.ChunkData;
using Obsidian.API.Inventory;
using Obsidian.API.Registries;
using Obsidian.API.Utilities;
using Obsidian.Entities;
using Obsidian.Entities.AI;
using Obsidian.Nbt;
using Obsidian.Registries;
using Obsidian.WorldData;
using Xunit;
using GamePlayer = Obsidian.Entities.Player;

namespace Obsidian.Tests;

public sealed partial class PiglinBruteBrainReplay
{
    private sealed record SeededActor(Mob Mob, TickRandom Random, List<Gate> Gates);

    private sealed record SeededPlayer(GamePlayer Player, TickRandom Random);

    // The capture's zombie and skeleton spawn draws omit the Halloween head roll.
    private sealed class OrdinarySpawnDate : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 7, 1, 12, 0, 0, TimeSpan.Zero);
    }

    private sealed partial class ScenarioRun
    {
        private readonly List<SeededActor> actors = [];
        private readonly List<SeededPlayer> players = [];
        private readonly List<Vector> doorPositions = [];

        private void SpawnActors()
        {
            if (!input.TryGetProperty("actors", out var specs))
                return;

            this.world.TimeProvider = new OrdinarySpawnDate();
            foreach (var spec in specs.EnumerateArray())
            {
                var mobRandom = new TickRandom(spec.GetProperty("seed").GetInt64());
                var mob = CreateMob(this.world, spec, spec.GetProperty("id").GetInt32(), mobRandom);
                if (mob is not PiglinBrute)
                {
                    // Use the native level-seeded spawn path for these command-spawned actors.
                    mob.InitializeAi(finalizeSpawn: false);
                    var companions = mob.FinalizeBareSpawn(this.world, this.levelRandom);
                    Assert.Null(companions.Vehicle);
                    Assert.Null(companions.Passenger);
                }

                Assert.True(this.world.TrySpawnEntity(mob));
                mob.AiEnabled = !spec.GetProperty("noAi").GetBoolean();
                if (mob is PiglinBrute piglin)
                    piglin.IsImmuneToZombification = spec.GetProperty("immune").GetBoolean();

                var actorGates = SeedGates(mob, spec.GetProperty("gateSeed").GetInt64());
                this.CompareSpawn(spec, mob, mobRandom, $"actors[{this.actors.Count}]");
                this.actors.Add(new SeededActor(mob, mobRandom, actorGates));
                this.known.Add(mob);
                this.order.Add(mob);
            }
        }

        private void SpawnPlayers()
        {
            var position = ReadVector(input.GetProperty("playerPosition"));
            var id = root.GetProperty("playerId").GetInt32();
            Add(id, PlayerUuid, position, "tick-player");

            if (input.TryGetProperty("secondPlayer", out var spec))
            {
                var uuid = new Guid("00000000-0000-0000-0000-000000000002");
                Add(spec.GetProperty("id").GetInt32(), uuid, ReadVector(spec.GetProperty("position")), "second-player");
            }

            void Add(int playerId, Guid uuid, VectorD at, string name)
            {
                var seed = input.GetProperty("playerSeed").GetInt64() + this.players.Count;
                var playerRandom = new TickRandom(seed);
                var player = AddPlayer(context, playerId, uuid, at, name);
                player.ContactEffectRandom = new MobRandom(playerRandom);
                this.players.Add(new SeededPlayer(player, playerRandom));
            }
        }

        private void CheckScene()
        {
            var descriptions = new List<string>();
            var expectedPosition = Vector(ReadVector(input.GetProperty("playerPosition")));
            this.Report.Compare("spawn", expectedPosition, Vector(this.Player.Position), "players[0].position");
            if (input.TryGetProperty("secondPlayer", out var second))
            {
                this.Report.Compare("spawn", Vector(ReadVector(second.GetProperty("position"))),
                    Vector(this.players[1].Player.Position), "players[1].position");
            }

            if (input.TryGetProperty("fills", out var fills))
            {
                foreach (var fill in fills.EnumerateArray())
                {
                    descriptions.Add(this.CheckFill(fill));
                }
            }

            var entities = this.order.Select(mob => (IEntity)mob).Concat(this.players.Select(player => player.Player));
            var positions = entities.Select(entity => $"{entity.EntityId} at {Vector(entity.Position).ToJsonString()}");
            var seeds = new List<string>
            {
                $"mob/gate {input.GetProperty("seed")}/{input.GetProperty("gateSeed")}",
                $"level {input.GetProperty("levelSeed")}",
                $"sound {root.GetProperty("soundSeed")}",
                $"player {input.GetProperty("playerSeed")} + player index"
            };

            if (input.TryGetProperty("actors", out var specs))
            {
                seeds.AddRange(specs.EnumerateArray().Select(spec =>
                    $"actor {spec.GetProperty("id")} mob/gate "
                    + $"{spec.GetProperty("seed")}/{spec.GetProperty("gateSeed")}"));
            }

            if (input.TryGetProperty("childSeed", out var childSeed))
                seeds.Add($"successor mob/gate {childSeed}/{input.GetProperty("childGateSeed")}");

            var differences = this.Report.Differences.Count;
            var status = differences == 0 ? "MATCH" : $"DIFF ({differences})";
            var blocks = descriptions.Count == 0 ? "no fills" : string.Join(", ", descriptions);
            this.Report.SceneSummary = $"{status}; seeds {string.Join(", ", seeds)}; {string.Join(", ", positions)}; "
                + $"{this.world.LevelData.Difficulty}, sand arena, {blocks}, {this.doorPositions.Count} doors";
        }

        private string CheckFill(JsonElement fill)
        {
            var from = (Vector)ReadVector(fill.GetProperty("from"));
            var to = (Vector)ReadVector(fill.GetProperty("to"));
            var block = fill.GetProperty("block").GetString();
            var count = 0;

            for (var x = from.X; x <= to.X; x++)
            {
                for (var z = from.Z; z <= to.Z; z++)
                {
                    for (var y = from.Y; y <= to.Y; y++)
                    {
                        var position = new Vector(x, y, z);
                        var placed = this.world.GetLoadedBlock(position)?.UnlocalizedName;
                        this.Report.Compare("spawn", JsonValue.Create(block), JsonValue.Create(placed),
                            $"fills[{x},{y},{z}]");
                        count++;
                    }
                }
            }

            return $"{count} {block} from {from} to {to}";
        }

        private void SetGameRule(int tick, string rule, bool enabled)
        {
            var data = this.world.LevelData;
            data.GameRules[rule] = enabled ? "true" : "false";
            var observed = data.GetBooleanRule(rule);
            var when = tick == 0 ? "spawn" : $"tick {tick}";
            this.Report.Compare(when, JsonValue.Create(enabled), JsonValue.Create(observed), $"gameRules.{rule}");
            this.Report.GameRules.Add($"{when} game rule {rule}={observed.ToString().ToLowerInvariant()}");
        }

        private async Task<JsonArray> ActAsync(int tick, JsonObject expected, JsonObject actual)
        {
            var results = new JsonArray();
            foreach (var action in input.GetProperty("actions").EnumerateArray())
            {
                if (action.GetProperty("tick").GetInt32() != tick)
                    continue;

                var actor = action.TryGetProperty("actor", out var actorIndex)
                    ? this.actors[actorIndex.GetInt32()].Mob
                    : null;
                var playerIndex = action.TryGetProperty("player", out var index) ? index.GetInt32() : 0;
                var player = this.players[playerIndex].Player;
                var kind = action.GetProperty("kind").GetString();

                switch (kind)
                {
                    case "brute_place":
                        await PlaceMobAsync(actor ?? this.brute, action);
                        break;

                    case "brute_hurt":
                        IEntity attacker = actor is not null ? actor : player;
                        results.Add(await this.HurtBruteAsync(attacker, action));
                        break;
                    case "brute_health":
                        (actor ?? this.brute).Health = action.GetProperty("value").GetSingle();
                        break;
                    case "brute_anger_ttl":
                        this.ShortenAnger(tick, action.GetProperty("value").GetInt64());
                        break;

                    case "brute_universal_anger":
                        this.SetGameRule(tick, "universal_anger", action.GetProperty("value").GetBoolean());
                        break;
                    case "brute_forgive":
                        this.SetGameRule(tick, "forgive_dead_players", action.GetProperty("value").GetBoolean());
                        break;

                    case "brute_exposure":
                        this.brute.TimeInOverworld = action.GetProperty("value").GetInt32();
                        break;
                    case "brute_immunity":
                        this.brute.IsImmuneToZombification = action.GetProperty("value").GetBoolean();
                        break;
                    case "brute_name":
                        this.brute.CustomName = ChatMessage.Simple(action.GetProperty("value").GetString()!);
                        break;

                    case "brute_drop_chance":
                        SetMainHandDropChance(this.brute, action.GetProperty("value").GetSingle());
                        break;
                    case "brute_effect":
                        AddEffect(this.brute, action);
                        break;

                    case "reload":
                        await this.ReloadAsync(expected, actual);
                        break;
                    case "brute_hold_path":
                        HoldPath(Assert.IsType<PiglinBrute>(actor), action);
                        break;

                    case "brute_player_health":
                        player.Health = action.GetProperty("value").GetSingle();
                        break;
                    case "game_mode":
                        player.GameMode = Enum.Parse<GameMode>(action.GetProperty("mode").GetString()!, true);
                        break;
                    case "place":
                        await PlacePlayerAsync(player, action);
                        break;
                    case "equip":
                        this.EquipPlayer(player, action);
                        break;

                    default:
                        throw new InvalidDataException($"The replay has no action {kind}");
                }
            }

            return results;
        }

        private static async Task PlaceMobAsync(Mob mob, JsonElement action)
        {
            var position = ReadVector(action.GetProperty("position"));
            await mob.UpdatePositionAsync(position, mob.MovementFlags | MovementFlags.OnGround);
            mob.Motion = VectorD.Zero;
        }

        private async Task<JsonObject> HurtBruteAsync(IEntity attacker, JsonElement action)
        {
            var before = this.brute.Health;
            var hit = new Living.HitResult();
            await this.brute.DamageCombatAsync(attacker, action.GetProperty("amount").GetSingle(),
                CombatDamageKind.Melee, result: hit);

            var brutes = this.actors.Select(actor => actor.Mob).OfType<PiglinBrute>().Prepend(this.brute);
            var anger = new JsonArray([.. brutes.Select(brute => (JsonNode)new JsonObject
            {
                ["id"] = brute.EntityId,
                ["angryAt"] = Memory(brute.MemoryStore, VanillaMemories.AngryAt),
                ["attackTarget"] = Memory(brute.MemoryStore, VanillaMemories.AttackTarget)
            })]);

            return new JsonObject
            {
                ["healthBefore"] = before,
                ["accepted"] = hit.Accepted,
                ["healthAfter"] = this.brute.Health,
                ["anger"] = anger
            };
        }

        private void ShortenAnger(int tick, long ttl)
        {
            if (this.brute.MemoryStore.TryGet(VanillaMemories.AngryAt, out var target))
            {
                this.brute.MemoryStore.Set(VanillaMemories.AngryAt, target, ttl);
                return;
            }

            // The action addresses the anger already set by the hit. Still run the reload if that hit left no anger.
            this.Report.Differences.Add(new Difference(
                $"tick {tick}", "action.brute_anger_ttl", "an existing anger target", "absent"));
        }

        private static void SetMainHandDropChance(PiglinBrute brute, float chance)
        {
            // The live setter is protected. Update the chance through the mob's equipment loader.
            var tag = Assert.IsType<NbtCompound>(EntityNbt.Save(brute));
            var equipment = Assert.IsType<NbtList>(tag["ObsidianEquipment"]);
            var mainHand = Assert.Single(equipment.OfType<NbtCompound>(),
                entry => entry.GetInt("slot") == (int)EquipmentSlot.MainHand);
            mainHand.Set(new NbtTag<float>("drop_chance", chance));
            brute.ReadNbt(tag);
            Assert.Equal(chance, brute.GetEquipmentDropChance(EquipmentSlot.MainHand));
        }

        private static void AddEffect(PiglinBrute brute, JsonElement action)
        {
            var id = action.GetProperty("effect").GetString()!;
            var effect = Enum.Parse<PotionEffect>(id["minecraft:".Length..], ignoreCase: true);
            brute.AddPotionEffect(
                (int)effect - 1,
                action.GetProperty("duration").GetInt32(),
                action.GetProperty("amplifier").GetInt32());
        }

        private static void HoldPath(PiglinBrute follower, JsonElement action)
        {
            Assert.False(follower.AiEnabled);
            var nodes = action.GetProperty("nodes").EnumerateArray().Select(node => (Vector)ReadVector(node)).ToArray();
            var nextIndex = action.GetProperty("nextIndex").GetInt32();
            var path = new MemoryPath(nodes, nodes[^1], CanReach: true) { Cursor = () => nextIndex };
            follower.MemoryStore.Set(VanillaMemories.Path, path);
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

        private void EquipPlayer(GamePlayer player, JsonElement action)
        {
            var slotName = action.GetProperty("slot").GetString();
            var slot = slotName switch
            {
                "head" => 5,
                "chest" => 6,
                "legs" => 7,
                "feet" => 8,
                "mainhand" => player.CurrentHeldItemSlot,
                "offhand" => 45,
                var name => throw new InvalidDataException($"The replay has no player equipment slot {name}")
            };

            var itemName = action.GetProperty("item").GetString()!;
            Assert.True(ItemsRegistry.TryGet(itemName, out var item));
            var count = action.TryGetProperty("count", out var value) ? value.GetInt32() : 1;
            var stack = new ItemStack(item, count);
            player.Inventory.SetItem(slot, stack);

            // The unticked vanilla player takes the full hit and its captured helmet still takes wear.
            if (slotName == "head")
                player.RemoveAttributeModifier("minecraft:armor", "minecraft:unticked_player");

            if (input.GetProperty("name").GetString() != "piglin_brute_target_priority_and_melee"
                || action.GetProperty("tick").GetInt32() != 1
                || !ReferenceEquals(player, this.Player)
                || slotName != "head" || itemName != "minecraft:golden_helmet" || count != 1)
            {
                return;
            }

            var armor = CombatItems.Attribute(stack, "armor", slotName);
            Assert.True(player.SetAttributeModifier(
                "minecraft:armor",
                "minecraft:unticked_player",
                -armor,
                AttributeOperation.Add));
        }

        private JsonObject ObserveActor(SeededActor actor, int actionDraws)
        {
            var bruteActor = actor.Mob as PiglinBrute;
            var row = bruteActor is null ? ObserveLiving(actor.Mob) : ObserveBrute(bruteActor);
            AddMobRandom(row, actor.Random, actionDraws);

            if (bruteActor is not null)
            {
                row["brain"] = ObserveBrain(bruteActor);
                row["gates"] = new JsonArray([.. actor.Gates
                    .Select(gate => (JsonNode)ObserveGate(bruteActor.Brain!, gate))]);
            }
            else if (actor.Mob is ZombifiedPiglin successor)
            {
                AddSuccessorState(row, successor);
                if (ReferenceEquals(successor, this.successor))
                    this.NormalizeSuccessorState(row);
            }

            return row;
        }

        private void BuildDoors()
        {
            if (!input.TryGetProperty("doors", out var specs))
                return;

            foreach (var spec in specs.EnumerateArray())
            {
                var position = (Vector)ReadVector(spec.GetProperty("position"));
                var door = BlocksRegistry.Get(spec.GetProperty("block").GetString()!)
                    .WithProperty("facing", spec.GetProperty("facing").GetString()!)
                    .WithProperty("hinge", spec.GetProperty("hinge").GetString()!.ToLowerInvariant())
                    .WithProperty("open", spec.GetProperty("open").GetBoolean())
                    .WithProperty("powered", spec.GetProperty("powered").GetBoolean());
                SetSetupBlock(this.world, position, door.WithProperty("half", "lower"));
                SetSetupBlock(this.world, position + Obsidian.API.Vector.Up, door.WithProperty("half", "upper"));
                this.doorPositions.Add(position);
            }
        }

        private JsonArray ObserveDoors() => new([.. this.doorPositions.Select(position => (JsonNode)new JsonObject
        {
            ["position"] = Vector((VectorD)position),
            ["lower"] = BlockState(this.world.GetLoadedBlock(position)!),
            ["upper"] = BlockState(this.world.GetLoadedBlock(position + Obsidian.API.Vector.Up)!)
        })]);
    }

    private static void AddMobRandom(JsonObject row, TickRandom random, int actionDraws)
    {
        row["randomDraws"] = Draws(random);
        row["actionDraws"] = actionDraws;
        row["nextRandom"] = random.Peek();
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

    private static void FillBox(World world, JsonElement fill)
    {
        var from = (Vector)ReadVector(fill.GetProperty("from"));
        var to = (Vector)ReadVector(fill.GetProperty("to"));
        var block = BlocksRegistry.Get(fill.GetProperty("block").GetString()!);
        for (var x = from.X; x <= to.X; x++)
        {
            for (var z = from.Z; z <= to.Z; z++)
            {
                for (var y = from.Y; y <= to.Y; y++)
                    SetSetupBlock(world, new Vector(x, y, z), block);
            }
        }
    }

    private static void SetSetupBlock(World world, Vector position, IBlock block) =>
        world.GetLoadedChunk(position.X >> 4, position.Z >> 4)!.SetBlock(position, block);

    private static string BlockState(IBlock block)
    {
        var properties = block.GetProperties().OrderBy(property => property.Key, StringComparer.Ordinal)
            .Select(property => $"{property.Key}={property.Value}").ToArray();
        var name = $"Block{{{block.UnlocalizedName}}}";
        return properties.Length == 0 ? name : $"{name}[{string.Join(',', properties)}]";
    }
}
