#nullable enable

using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System;
using Obsidian.API;
using Obsidian.API.AI;
using Obsidian.API.Blocks;
using Obsidian.API.ChunkData;
using Obsidian.API.Entities;
using Obsidian.API.Inventory;
using Obsidian.API.Inventory.DataComponents;
using Obsidian.API.Registries;
using Obsidian.Entities;
using Obsidian.Entities.AI.Brain;
using Obsidian.Nbt;
using Obsidian.Registries;
using Obsidian.WorldData;
using Xunit;

namespace Obsidian.Tests;

public sealed partial class WardenBrainReplay
{
    // Status effects as their registry numbers them, from 0.
    private const int DarknessId = (int)PotionEffect.Darkness - 1;
    private const int ResistanceId = (int)PotionEffect.Resistance - 1;

    // A player's armour slots in the inventory, from the helmet's.
    private const int HelmetSlot = 5;
    private const int OffHandSlot = 45;

    // Vanilla's flags for a quiet change, 818.
    private const BlockUpdateFlags QuietChange = BlockUpdateFlags.Clients | BlockUpdateFlags.KnownShape
        | BlockUpdateFlags.SuppressDrops | BlockUpdateFlags.SkipBlockEntitySideEffects
        | BlockUpdateFlags.SkipOnPlace;

    private sealed partial class ScenarioRun
    {
        // Runs an action and returns the result the capture records for it, if it records one.
        private async Task<JsonObject?> ActAsync(string kind, JsonElement action)
        {
            switch (kind)
            {
                case "event":
                    return this.EmitEvent(action);
                case "snowball":
                    this.LaunchSnowball(action);
                    return null;

                case "hurt":
                    return await this.HurtAsync(action);
                case "ride":
                    return this.Ride(action);

                case "move_actor":
                    this.ActorOf(action).Position = ReadVector(action.GetProperty("position"));
                    return null;
                case "move_warden":
                    this.MoveWarden(action);
                    return null;
                case "place":
                    Place(this.PlayerOf(action), action);
                    return null;

                case "game_mode":
                    this.PlayerOf(action).GameMode = ParseGameMode(action.GetProperty("mode"));
                    return null;
                case "set_block":
                    this.world.BlockUpdates.SetBlock(
                        ReadBlock(action.GetProperty("position")),
                        BlockOf(action, "block"),
                        QuietChange);
                    return null;

                case "sneak":
                    this.ActorOf(action).Sneaking = action.GetProperty("value").GetBoolean();
                    return null;
                case "invulnerable":
                    this.SetInvulnerable(action);
                    return null;
                case "no_ai":
                    this.Warden.AiEnabled = !action.GetProperty("value").GetBoolean();
                    return null;

                case "kill":
                    // The capture empties the entity's health without the death's own effects.
                    this.ActorOf(action).Health = 0;
                    return null;
                case "unload":
                    this.Unload(this.ActorOf(action));
                    return null;
                case "return_mob":
                    this.Return(this.ActorOf(action));
                    return null;

                case "difficulty":
                    this.world.LevelData.Difficulty = ParseDifficulty(action.GetProperty("difficulty"));
                    return null;

                case "block_with_shield":
                    await this.RaiseShieldAsync(action);
                    return null;
                case "armour":
                    this.EquipArmour(action);
                    return null;
                case "resistance":
                    ((Living)this.ActorOf(action)).AddPotionEffect(
                        ResistanceId,
                        action.GetProperty("duration").GetInt32(),
                        action.GetProperty("amplifier").GetInt32());
                    return null;

                case "anger":
                    await this.Warden.IncreaseAngerAsync(
                        this.ActorOf(action),
                        action.GetProperty("amount").GetInt32(),
                        playSound: false);
                    return null;
                case "sonic_sound_cooldown":
                    this.SetFlagMemory(VanillaMemories.SonicBoomSoundCooldown, action.GetProperty("ttl").GetInt64());
                    return null;

                case "equip":
                    this.Equip(action);
                    return null;

                default:
                    throw new NotSupportedException($"Action {kind} is {NotSupportedYet}");
            }
        }

        private Entity ActorOf(JsonElement action)
        {
            var id = action.GetProperty("actor").GetInt32();
            return id == this.Warden.EntityId
                ? this.Warden
                : this.actors.Single(actor => actor.Entity.EntityId == id).Entity;
        }

        private Obsidian.Entities.Player PlayerOf(JsonElement action) =>
            this.players[action.TryGetProperty("player", out var index) ? index.GetInt32() : 0];

        // Offers a game event with the script's origin, source and block, which may differ from where the source is.
        private JsonObject EmitEvent(JsonElement action)
        {
            var id = $"minecraft:{action.GetProperty("event").GetString()}";
            var kind = Enum.GetValues<MobGameEvent>().Single(known => known.Identifier() == id);
            var source = action.TryGetProperty("actor", out _) ? this.ActorOf(action) : null;
            var position = action.TryGetProperty("position", out var at) ? ReadVector(at) : source!.Position;
            var block = action.TryGetProperty("affectedBlock", out _) ? BlockOf(action, "affectedBlock") : null;

            this.isScriptedEvent = true;
            this.scriptedBlock = block;
            this.world.EmitGameEvent(kind, position, source, affectedBlock: block);
            this.isScriptedEvent = false;
            return new JsonObject
            {
                ["kind"] = "offer",
                ["id"] = id,
                ["selector"] = ObserveSelector(this.Warden.Vibrations)
            };
        }

        // Vanilla shoots the snowball along the motion, at its length as a float.
        private void LaunchSnowball(JsonElement action)
        {
            var motion = ReadVector(action.GetProperty("motion"));
            var (random, uuid) = this.NextProjectileRandom();
            var constructionDraws = Draws(random);

            this.launching = random;
            var snowball = new MobProjectile(
                this.ActorOf(action),
                EntityType.Snowball,
                ReadVector(action.GetProperty("position")),
                motion,
                (float)motion.Magnitude)
            {
                EntityId = this.NextEntityId(),
                Uuid = uuid
            };

            this.launching = null;
            this.actors.Add(new Actor(snowball, random));
            this.tickOrder.Add(snowball);

            var launch = new JsonObject
            {
                ["kind"] = "launch",
                ["entity"] = snowball.EntityId,
                ["constructionDraws"] = constructionDraws
            };

            this.AddForAll(launch);
            if (action.TryGetProperty("alreadyShot", out var shot) && shot.GetBoolean())
                MarkShot(snowball);

            Assert.True(this.world.TrySpawnEntity(snowball));
            launch["launchDraws"] = Draws(random);
        }

        // Has the snowball count its shot as emitted, unheard. Without a level it has nobody to emit it to.
        private static void MarkShot(MobProjectile snowball)
        {
            var level = snowball.Level;
            snowball.Level = null!;
            snowball.EmitShotOnce(snowball.Owner);
            snowball.Level = level;
        }

        private async Task<JsonObject> HurtAsync(JsonElement action)
        {
            var source = this.ActorOf(action);
            var healthBefore = this.Warden.Health;
            var hit = new Living.HitResult();
            var indirect = action.TryGetProperty("indirect", out _);

            await this.Warden.DamageCombatAsync(
                source,
                action.GetProperty("damage").GetSingle(),
                indirect ? CombatDamageKind.Projectile : CombatDamageKind.Melee,
                directSource: indirect ? this.CreateArrow(source) : null,
                result: hit);

            return new JsonObject
            {
                ["kind"] = "hurt",
                ["source"] = source.EntityId,
                ["healthBefore"] = healthBefore,
                ["accepted"] = hit.Accepted,
                ["healthAfter"] = this.Warden.Health
            };
        }

        // The arrow an indirect hit comes by, which never enters the level. It takes a projectile seed and an id.
        private Arrow CreateArrow(Entity owner)
        {
            this.projectilesCreated++;
            return new Arrow
            {
                Level = this.world,
                Type = EntityType.Arrow,
                Owner = owner,
                Position = owner.Position,
                EntityId = this.NextEntityId()
            };
        }

        private JsonObject Ride(JsonElement action)
        {
            var actor = this.ActorOf(action);
            var wardenRides = action.GetProperty("wardenRides").GetBoolean();
            if (wardenRides && actor is IPlayer)
                throw new NotSupportedException($"Action ride with the warden on a player is {NotSupportedYet}");

            var rider = wardenRides ? this.Warden : actor;
            var mount = wardenRides ? actor : this.Warden;
            return new JsonObject
            {
                ["kind"] = "ride",
                ["rider"] = rider.EntityId,
                ["mount"] = mount.EntityId,
                ["accepted"] = rider.Ride(mount, force: true)
            };
        }

        private void MoveWarden(JsonElement action)
        {
            this.Warden.Position = ReadVector(action.GetProperty("position"));
            this.Warden.Motion = VectorD.Zero;
            if (action.GetProperty("ground").GetBoolean())
                this.Warden.MovementFlags |= MovementFlags.OnGround;
            else
                this.Warden.MovementFlags &= ~MovementFlags.OnGround;
            this.Warden.NavigationBackend.Stop();
        }

        // The saved flag, which a player's own invulnerability is apart from.
        private void SetInvulnerable(JsonElement action)
        {
            var data = this.ActorOf(action).UnmodeledData;
            data["Invulnerable"] = new NbtTag<bool>("Invulnerable", action.GetProperty("value").GetBoolean());
        }

        // Takes the entity out of the level as an unloaded chunk or a leaving player does, alive and unchanged.
        private void Unload(Entity entity)
        {
            if (entity is Obsidian.Entities.Player player)
            {
                Assert.True(this.world.TryRemovePlayer(player));
                this.hasPlayerLeft = true;
            }
            else
            {
                Assert.True(this.world.RemoveEntity(entity, transferring: true));
            }
        }

        private void Return(Entity entity)
        {
            Assert.False(this.IsPresent(entity));
            Assert.True(this.world.TrySpawnEntity(entity));
            this.tickOrder.Remove(entity);
            this.tickOrder.Add(entity);
        }

        private async Task RaiseShieldAsync(JsonElement action)
        {
            var player = Assert.IsType<Obsidian.Entities.Player>(this.ActorOf(action));
            player.Inventory.SetItem(player.CurrentHeldItemSlot, new ItemStack(ItemsRegistry.Shield));
            await player.StartUsingItemAsync(InteractionHand.MainHand);
        }

        private void EquipArmour(JsonElement action)
        {
            var player = Assert.IsType<Obsidian.Entities.Player>(this.ActorOf(action));
            Item[] pieces =
            [
                ItemsRegistry.NetheriteHelmet,
                ItemsRegistry.NetheriteChestplate,
                ItemsRegistry.NetheriteLeggings,
                ItemsRegistry.NetheriteBoots
            ];

            for (var index = 0; index < pieces.Length; index++)
            {
                var piece = action.TryGetProperty("protection", out var level)
                    ? new ItemStack(pieces[index], 1, ProtectedBy(level.GetInt32()))
                    : new ItemStack(pieces[index]);
                player.Inventory.SetItem(HelmetSlot + index, piece);
            }

            player.UpdateEquipmentAttributes();
        }

        private void Equip(JsonElement action)
        {
            var player = this.PlayerOf(action);
            var count = action.TryGetProperty("count", out var given) ? given.GetInt32() : 1;
            var name = action.GetProperty("item").GetString()!;
            var item = ItemsRegistry.Get(name.Contains(':') ? name : $"minecraft:{name}");

            var slot = action.GetProperty("slot").GetString()!.ToLowerInvariant() switch
            {
                "mainhand" => player.CurrentHeldItemSlot,
                "offhand" => OffHandSlot,
                "head" => HelmetSlot,
                "chest" => HelmetSlot + 1,
                "legs" => HelmetSlot + 2,
                "feet" => HelmetSlot + 3,
                var other => throw new InvalidDataException($"Unknown player slot {other}")
            };

            player.Inventory.SetItem(slot, new ItemStack(item, count));
            player.UpdateEquipmentAttributes();
        }

        // Only a brain that registers the memory can hold it (see PendingObservations).
        private void SetFlagMemory(MemoryKey<MemoryFlag> key, long timeToLive)
        {
            if (this.Warden.MemoryStore.IsRegistered(key))
                this.Warden.MemoryStore.Set(key, MemoryFlag.Value, timeToLive);
        }
    }

    private static DataComponent ProtectedBy(int level) => ComponentBuilder.Enchantments with
    {
        Value = [new Enchantment { Id = EnchantmentsRegistry.Protection.Id, Level = level }]
    };

    private static void Place(Obsidian.Entities.Player player, JsonElement spec)
    {
        if (spec.TryGetProperty("position", out var position))
            player.Position = ReadVector(position);
        if (spec.TryGetProperty("yaw", out var yaw))
            player.Yaw = yaw.GetSingle();
        if (spec.TryGetProperty("pitch", out var pitch))
            player.Pitch = pitch.GetSingle();
    }

    // The capture's arena: sandstone below y 60, a sand floor at y 60 and air above, 49 blocks across, with the
    // scenario's blocks and then its fills.
    private static void PrepareArena(World world, JsonElement input)
    {
        for (var x = -2; x <= 2; x++)
        {
            for (var z = -2; z <= 2; z++)
            {
                var chunk = new Chunk(x, z);
                chunk.SetChunkStatus(ChunkGenStage.full);
                world.LoadRegionByChunk(x, z).SetChunk(chunk);
            }
        }

        TakeSimulatedChunks(world, input);

        for (var x = -24; x <= 24; x++)
        {
            for (var z = -24; z <= 24; z++)
            {
                FillColumn(world.GetLoadedChunk(x >> 4, z >> 4)!, x, z);
            }
        }

        if (input.TryGetProperty("blocks", out var blocks))
        {
            foreach (var block in blocks.EnumerateArray())
            {
                SetTerrain(world, ReadBlock(block), BlocksRegistry.Sandstone);
            }
        }

        if (input.TryGetProperty("fills", out var fills))
        {
            foreach (var fill in fills.EnumerateArray())
            {
                var block = BlockOf(fill, "block");
                foreach (var cell in Cells(fill))
                {
                    SetTerrain(world, cell, block);
                }
            }
        }

        world.DayTime = 18000;
        world.LevelData.Difficulty = ParseDifficulty(input.GetProperty("difficulty"));
        if (input.TryGetProperty("borderSize", out var border))
            world.LevelData.BorderSize = border.GetDouble();
    }

    // The capture's players join a level that never works out which chunks tick entities. The replay's works that out
    // before they join, and so finds none. A snowball only flies where mobs tick, so its scenarios tick the arena.
    private static void TakeSimulatedChunks(World world, JsonElement input)
    {
        world.SnapshotPlayers();
        var flies = input.GetProperty("actions").EnumerateArray()
            .Any(action => action.GetProperty("kind").GetString() == "snowball");
        if (!flies)
            return;

        for (var x = -2; x <= 2; x++)
        {
            for (var z = -2; z <= 2; z++)
            {
                world.AddChunkTicket(x, z);
            }
        }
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

    private static void SetTerrain(World world, Vector cell, IBlock block) =>
        world.GetLoadedChunk(cell.X >> 4, cell.Z >> 4)!.SetBlock(cell.X, cell.Y, cell.Z, block);

    // The cells of a box between two opposite corners.
    private static IEnumerable<Vector> Cells(JsonElement fill)
    {
        var from = ReadBlock(fill.GetProperty("from"));
        var to = ReadBlock(fill.GetProperty("to"));

        for (var x = from.X; x <= to.X; x++)
        {
            for (var y = from.Y; y <= to.Y; y++)
            {
                for (var z = from.Z; z <= to.Z; z++)
                {
                    yield return new Vector(x, y, z);
                }
            }
        }
    }

    private static IBlock BlockOf(JsonElement source, string property)
    {
        var name = source.GetProperty(property).GetString()!;
        return BlocksRegistry.Get(name.Contains(':') ? name : $"minecraft:{name}");
    }

    private static Difficulty ParseDifficulty(JsonElement difficulty) =>
        Enum.Parse<Difficulty>(difficulty.GetString()!, ignoreCase: true);

    private static GameMode ParseGameMode(JsonElement mode) =>
        Enum.Parse<GameMode>(mode.GetString()!, ignoreCase: true);
}
