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

        private async Task<JsonArray> ActAsync(int tick)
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
                        results.Add(await this.HurtBruteAsync(Assert.IsAssignableFrom<Mob>(actor), action));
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
                        EquipPlayer(player, action);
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

        private async Task<JsonObject> HurtBruteAsync(Mob attacker, JsonElement action)
        {
            var before = this.brute.Health;
            var hit = new Living.HitResult();
            await this.brute.DamageCombatAsync(attacker, action.GetProperty("amount").GetSingle(),
                CombatDamageKind.Melee, result: hit);

            var anger = new JsonArray([.. this.order.OfType<PiglinBrute>().Select(brute => (JsonNode)new JsonObject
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
                var name => throw new InvalidDataException($"The replay has no player equipment slot {name}")
            };

            Assert.True(ItemsRegistry.TryGet(action.GetProperty("item").GetString()!, out var item));
            var count = action.TryGetProperty("count", out var value) ? value.GetInt32() : 1;
            var stack = new ItemStack(item, count);
            player.Inventory.SetItem(slot, stack);

            // Vanilla applies worn armour to the attributes as the player ticks, and the capture never ticks its players:
            // the helmet takes wear, but a hit of 13 takes all 13. Obsidian reads worn armour as the hit lands, so the
            // replay takes the helmet's back.
            var armor = CombatItems.Attribute(stack, "armor", action.GetProperty("slot").GetString()!);
            Assert.True(player.SetAttributeModifier(
                "minecraft:armor",
                "minecraft:unticked_player",
                -armor,
                AttributeOperation.Add));
        }

        private static JsonObject ObserveActor(SeededActor actor, int actionDraws)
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
