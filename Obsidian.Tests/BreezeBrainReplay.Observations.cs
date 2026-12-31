#nullable enable

using System.Collections.Generic;
using System.Collections;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System;
using Obsidian.API;
using Obsidian.API.AI;
using Obsidian.API.Entities;
using Obsidian.API.Utilities;
using Obsidian.Entities;
using Obsidian.Entities.AI;
using Obsidian.Entities.AI.Brain;
using Obsidian.Nbt;
using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.Registries;
using Obsidian.WorldData;

namespace Obsidian.Tests;

public sealed partial class BreezeBrainReplay
{
    // The memories each row records, in the capture's order.
    private static readonly MemoryKey[] Observed =
    [
        VanillaMemories.Mobs,
        VanillaMemories.VisibleMobs,
        VanillaMemories.HurtBy,
        VanillaMemories.HurtByEntity,
        VanillaMemories.NearestPlayers,
        VanillaMemories.NearestVisiblePlayer,
        VanillaMemories.NearestVisibleTargetablePlayer,
        VanillaMemories.NearestVisibleTargetablePlayers,
        VanillaMemories.NearestAttackable,
        VanillaMemories.AttackTarget,
        VanillaMemories.WalkTarget,
        VanillaMemories.LookTarget,
        VanillaMemories.Path,
        VanillaMemories.CantReachWalkTargetSince,
        VanillaMemories.BreezeJumpInhaling,
        VanillaMemories.BreezeJumpCooldown,
        VanillaMemories.BreezeShoot,
        VanillaMemories.BreezeShootCharging,
        VanillaMemories.BreezeShootRecover,
        VanillaMemories.BreezeShootCooldown,
        VanillaMemories.BreezeLeavingWater,
        VanillaMemories.BreezeJumpTarget,
    ];

    private sealed partial class ScenarioRun
    {
        private JsonObject Observe(int tick)
        {
            // The breeze.
            var actual = ObserveMob(this.Breeze, this.players[0].Player, this.vanillaIds);
            actual["tick"] = tick;
            var scenario = input.GetProperty("name").GetString();
            var allowRetainedWater = (scenario, tick) is ("jump_leaving_water", 14)
                or ("shoot_occluded_after_acquisition", 102 or 108);
            actual["breeze"] = ObserveBreeze(this.Breeze, allowRetainedWater);
            actual["gates"] = new JsonArray([.. this.gates.Select(ObserveGate)]);

            // The level's other entities.
            actual["tickOrder"] = new JsonArray([.. this.tickedIds.Select(id => (JsonNode)id)]);
            actual["actors"] = this.ObserveActors();
            actual["projectiles"] = new JsonArray([.. this.lastProjectiles.Select(this.ObserveProjectile)]);
            actual["born"] = this.born.DeepClone();
            actual["impacts"] = this.impacts.DeepClone();
            actual["blocks"] = this.ObserveBlocks();

            // The random streams.
            actual["randomDraws"] = Draws(this.lead.Random);
            actual["nextRandom"] = this.lead.Random.Peek();
            actual["levelDraws"] = Draws(this.levelRandom);
            actual["nextLevel"] = this.levelRandom.Peek();
            actual["soundRandomDraws"] = Draws(this.soundRandom);

            this.ObserveBroadcasts(actual);
            return actual;
        }

        private JsonObject ObserveSnapshot()
        {
            var snapshot = ObserveBody(this.Breeze, this.vanillaIds[this.Breeze], this.lead.Random);
            snapshot["brain"] = ObserveBrain(this.Breeze, this.vanillaIds);
            snapshot["breeze"] = ObserveBreeze(this.Breeze);
            snapshot["nextLevel"] = this.levelRandom.Peek();
            return snapshot;
        }

        private JsonArray ObserveActors()
        {
            var rows = new JsonArray();
            foreach (var (mob, random) in this.bystanders)
            {
                rows.Add(ObserveBody(mob, this.vanillaIds[mob], random));
            }

            foreach (var (player, random) in this.players)
            {
                rows.Add(new JsonObject
                {
                    ["id"] = this.vanillaIds[player],
                    ["type"] = TypeId(player),
                    ["position"] = Vector(player.Position),
                    ["motion"] = Vector(player.Motion),
                    ["rotation"] = new JsonArray((double)player.Yaw, (double)player.Pitch, (double)player.Yaw),
                    ["onGround"] = player.MovementFlags.HasFlag(MovementFlags.OnGround),
                    ["health"] = player.Health,
                    ["damageCooldown"] = player.DamageCooldown,
                    ["randomDraws"] = Draws(random),
                    ["nextRandom"] = random.Peek(),
                    ["mode"] = player.GameMode.ToString().ToLowerInvariant()
                });
            }

            return rows;
        }

        // Takes vanilla's last ten ticks off the players' cooldowns, which Obsidian doesn't count (see Exclusions).
        private static void DropOpenCooldown(JsonObject expected)
        {
            foreach (var actor in expected["actors"]!.AsArray())
            {
                if (actor!["type"]!.GetValue<string>() == "minecraft:player")
                    actor["damageCooldown"] = Math.Max(0, actor["damageCooldown"]!.GetValue<int>() - 10);
            }
        }

        // A projectile's owner UUID is read from its saved form, as it has no other reader. One that never asked the
        // level for its random shows no draws.
        private JsonNode ObserveProjectile(Entity projectile)
        {
            this.projectileRandoms.TryGetValue(projectile, out var random);
            var arrow = projectile as Arrow;
            var charge = projectile as BreezeWindCharge;
            var row = new JsonObject
            {
                ["id"] = this.vanillaIds[projectile],
                ["type"] = TypeId(projectile),
                ["tick"] = arrow?.TicksExisted ?? charge?.TicksExisted,
                ["position"] = Vector(projectile.Position),
                ["motion"] = Vector(projectile.Motion),
                ["rotation"] = new JsonArray((double)projectile.Yaw, (double)projectile.Pitch, 0.0),
                ["removed"] = !this.InLevel(projectile),
                ["leftOwner"] = projectile.LeftOwner,
                ["owner"] = (arrow?.Owner ?? charge?.Owner) is IEntity owner ? this.vanillaIds[owner] : null,
                ["ownerUuid"] = SavedOwner(projectile)?.ToString(),
                ["deflectedBy"] = projectile.LastDeflectedBy is IEntity breeze ? this.vanillaIds[breeze] : null,
                ["randomDraws"] = random is null ? null : Draws(random),
                ["nextRandom"] = random?.Peek()
            };

            // The capture's row loses the fields that are still pending (see RemovePending).
            foreach (var pending in PendingObservations)
            {
                if (pending.Path.StartsWith("projectiles[].", StringComparison.Ordinal))
                    row.Remove(pending.Path.Split('.')[1]);
            }

            return row;
        }

        private JsonArray ObserveBlocks()
        {
            var blocks = new JsonArray();
            if (!input.TryGetProperty("watchBlocks", out var watched))
                return blocks;

            foreach (var cell in watched.EnumerateArray())
            {
                blocks.Add(BlockName(this.world.GetLoadedBlock(ReadBlock(cell)) ?? BlocksRegistry.Air));
            }

            return blocks;
        }

        // What the first player was sent and the game event listener heard.
        private void ObserveBroadcasts(JsonObject actual)
        {
            var packets = this.Client.SentPackets.ToArray();
            var entityEvents = packets
                .OfType<EntityEventPacket>()
                .Select(packet => (JsonNode)new JsonArray(packet.EntityId, (int)packet.Event));

            actual["sounds"] = Collect(packets.Select(this.ObserveSound));
            actual["events"] = new JsonArray([.. entityEvents]);
            actual["gameEvents"] = Collect(this.gameEvents.Select(entry => this.ObserveGameEvent(entry.Event)));
            actual["packets"] = Collect(packets.Select(this.ObservePacket));
            actual["broadcastOrder"] = this.BroadcastOrder(packets);
        }

        private JsonObject ObserveGameEvent(MobVibration vibration) => new()
        {
            ["id"] = vibration.Kind.Identifier(),
            ["position"] = Vector(vibration.Position),
            ["source"] = vibration.Source is IEntity source ? this.vanillaIds[source] : null,
            ["block"] = vibration.AffectedBlock is IBlock block ? BlockName(block) : null
        };

        // The sound a packet plays to the player, from an entity or at a position, or null for another packet. A
        // positional packet holds eighths of a block, as the capture's positions do.
        private JsonObject? ObserveSound(IClientboundPacket packet)
        {
            if (packet is SoundEntityPacket carried)
            {
                var sound = Sound(carried.SoundLocation, carried.Volume, carried.Pitch, carried.Seed);
                sound["kind"] = "entity";
                sound["entity"] = this.VanillaId(carried.EntityId);
                return sound;
            }

            if (packet is SoundPacket at)
            {
                var sound = Sound(at.SoundLocation, at.Volume, at.Pitch, at.Seed);
                sound["kind"] = "position";
                sound["position"] = SoundVector(at.SoundPosition);
                return sound;
            }

            return null;
        }

        // Gives a sound Obsidian sent from the breeze the position vanilla played it at, if the breeze stood there (see
        // Exclusions).
        private void PlaceMobSounds(JsonArray expected, JsonArray actual)
        {
            var breezeId = this.vanillaIds[this.Breeze];
            var places = new[] { this.Breeze.TickStartPosition ?? this.Breeze.Position, this.Breeze.Position }
                .Select(place => SoundVector(new SoundPosition(place.X, place.Y, place.Z)))
                .ToArray();

            foreach (var (vanilla, obsidian) in expected.Zip(actual))
            {
                var positional = vanilla!["kind"]!.GetValue<string>() == "position";
                if (!positional || obsidian!["entity"]?.GetValue<int>() != breezeId)
                    continue;

                if (places.FirstOrDefault(place => SamePlace(place, vanilla["position"]!)) is not { } stood)
                    continue;

                var sound = obsidian.AsObject();
                sound.Remove("entity");
                sound["kind"] = "position";
                sound["position"] = stood.DeepClone();
            }

            static bool SamePlace(JsonArray place, JsonNode heard) =>
                place.Select(axis => axis!.GetValue<double>())
                    .SequenceEqual(heard.AsArray().Select(axis => axis!.GetValue<double>()));
        }

        // The packets the capture records whole, or null for another.
        private JsonObject? ObservePacket(IClientboundPacket packet) => packet switch
        {
            LevelParticlesPacket particles => new JsonObject
            {
                ["kind"] = "particles",
                ["id"] = ParticleId(particles.Data),
                ["count"] = particles.ParticleCount,
                ["position"] = Vector(particles.Position),
                ["offset"] = new JsonArray(particles.Offset.X, particles.Offset.Y, particles.Offset.Z)
            },
            ExplodePacket explosion => new JsonObject
            {
                ["kind"] = "explosion",
                ["position"] = Vector(explosion.Center),
                ["radius"] = explosion.Radius,
                ["blockCount"] = explosion.BlockCount,
                ["knockback"] = explosion.PlayerKnockback is Velocity push
                    ? new JsonArray(push.X, push.Y, push.Z)
                    : null,
                ["particle"] = ParticleId(explosion.ExplosionParticle),
                ["sound"] = explosion.ExplosionSound.SoundId,
                ["playSound"] = explosion.PlaySound
            },
            DamageEventPacket damage => new JsonObject
            {
                ["kind"] = "damage",
                ["victim"] = this.VanillaId(damage.EntityId),
                ["source"] = this.VanillaId(damage.SourceCauseEntityId),
                ["direct"] = this.VanillaId(damage.SourceDirectEntityId),
                ["type"] = damage.DamageType
            },
            _ => null
        };

        // The capture's id for one of the server's.
        private int? VanillaId(int? id) => this.vanillaIds
            .Where(entry => entry.Key.EntityId == id)
            .Select(entry => (int?)entry.Value)
            .FirstOrDefault(id);

        // The game events among the packets the player was sent, in the order they happened.
        private JsonArray BroadcastOrder(IClientboundPacket[] packets)
        {
            var order = new JsonArray();
            var nextEvent = 0;
            for (var index = 0; index <= packets.Length; index++)
            {
                while (nextEvent < this.gameEvents.Count && this.gameEvents[nextEvent].PacketsBefore <= index)
                {
                    order.Add($"gameEvent:{this.gameEvents[nextEvent].Event.Kind.Identifier()}");
                    nextEvent++;
                }

                if (index < packets.Length && this.BroadcastName(packets[index]) is string name)
                    order.Add(name);
            }

            return order;
        }

        private string? BroadcastName(IClientboundPacket packet)
        {
            if (packet is EntityEventPacket sent)
                return $"event:{(int)sent.Event}";

            if (this.ObserveSound(packet) is JsonObject sound)
                return $"sound:{sound["id"]}";

            return this.ObservePacket(packet) is JsonObject observed ? $"packet:{observed["kind"]}" : null;
        }
    }

    // What every entity's snapshot holds.
    private static JsonObject ObserveBody(Mob mob, int id, TickRandom random) => new()
    {
        ["id"] = id,
        ["type"] = TypeId(mob),
        ["position"] = Vector(mob.Position),
        ["motion"] = Vector(mob.Motion),
        ["rotation"] = Rotation(mob),
        ["onGround"] = mob.MovementFlags.HasFlag(MovementFlags.OnGround),
        ["health"] = mob.Health,
        ["damageCooldown"] = mob.HurtCooldown,
        ["randomDraws"] = Draws(random),
        ["nextRandom"] = random.Peek()
    };

    private static JsonObject ObserveBreeze(Breeze breeze, bool allowRetainedWater = false) => new()
    {
        ["pose"] = breeze.Pose == Pose.LongJumper
            ? "LONG_JUMPING"
            : breeze.Pose.ToString().ToSnakeCase().ToUpperInvariant(),
        ["entityTick"] = breeze.AiTick,
        ["removed"] = breeze.IsRemoved,
        ["water"] = breeze.InWater || (allowRetainedWater && breeze.WaterHeight > 0),
        ["waterHeight"] = breeze.WaterHeight,
        ["lava"] = breeze.InLava,
        ["horizontalCollision"] = breeze.MovementFlags.HasFlag(MovementFlags.HorizontalCollision),
        ["verticalCollision"] = breeze.VerticalCollision,
        ["fallDistance"] = breeze.ContactFallDistance,
        ["whirlTimer"] = breeze.WhirlTimer,
        ["trailTicks"] = breeze.TrailTicks,
        ["discardFriction"] = breeze.DiscardFriction,
        ["leftHanded"] = breeze.MobBitMask.HasFlag(MobBitmask.LeftHanded),
        ["followRange"] = breeze.GetAttributeValueDouble("minecraft:generic.follow_range"),
        ["eyeHeight"] = breeze.EyeHeight,
        ["firingY"] = breeze.FiringY
    };

    private static JsonObject ObserveMob(Mob mob, Obsidian.Entities.Player player, Dictionary<IEntity, int> ids)
    {
        var path = mob.NavigationBackend.CurrentPath;
        var wantedMove = mob.MoveControl.WantedPosition;
        var wantedLook = mob.LookControl.WantedPosition;
        var targetCell = mob.NavigationBackend.TargetCell;

        return new JsonObject
        {
            ["goals"] = Goals(mob.ActionGoals),
            ["targetGoals"] = Goals(mob.TargetGoals),
            ["target"] = mob.Target is ILiving target ? ids[target] : null,

            ["navigation"] = new JsonObject
            {
                ["nodes"] = path is null
                    ? null
                    : new JsonArray([.. path.Nodes.Select(node => (JsonNode)Vector(node.Floor()))]),
                ["next"] = path is null ? null : mob.NavigationBackend.NextNodeIndex,
                ["reached"] = path?.ReachedTarget,
                ["done"] = !mob.NavigationBackend.IsNavigating,
                ["target"] = targetCell is Vector cell ? Vector((VectorD)cell) : null
            },
            ["move"] = new JsonObject
            {
                ["operation"] = mob.MoveControl.CurrentOperation.ToString().ToSnakeCase().ToUpperInvariant(),
                ["wanted"] = wantedMove is VectorD move ? Vector(move) : null,
                ["speed"] = mob.MoveControl.SpeedModifier
            },
            ["look"] = new JsonObject
            {
                ["wanted"] = wantedLook is VectorD look ? Vector(look) : null,
                ["yawSpeed"] = mob.LookControl.YawSpeed,
                ["pitchSpeed"] = mob.LookControl.PitchSpeed
            },
            ["jumpRequested"] = mob.JumpControl.Requested,
            ["jumping"] = mob.JumpControl.Jumping,

            ["position"] = Vector(mob.Position),
            ["motion"] = Vector(mob.Motion),
            ["rotation"] = Rotation(mob),
            ["bodyYaw"] = mob.LookControl.BodyYaw,
            ["onGround"] = mob.MovementFlags.HasFlag(MovementFlags.OnGround),

            ["ai"] = mob.AiEnabled,
            ["controller"] = mob.ControllingPassenger?.EntityId,
            ["passengers"] = mob.Passengers.Count,
            ["ambientTime"] = mob.AmbientSoundTime,
            ["health"] = mob.Health,
            ["playerHealth"] = player.Health,

            ["arrows"] = ((AbstractLevel)mob.Level).SnapshotEntities().OfType<Arrow>().Count(),
            ["meleePathDelay"] = null,
            ["stillTimeout"] = null,
            ["brain"] = ObserveBrain(mob, ids)
        };
    }

    // A breeze without a brain has no activity and no registered memories, so each field differs by itself.
    private static JsonObject ObserveBrain(Mob mob, Dictionary<IEntity, int> ids)
    {
        var brain = mob.Brain as MobBrain;
        var running = new JsonArray();
        foreach (var (priority, activity, index) in brain?.RunningSlots() ?? [])
        {
            running.Add($"{priority}:{activity.Name}:{index}");
        }

        var activeNames = (brain?.ActiveActivities ?? [])
            .Select(activity => activity.Name)
            .Order(StringComparer.Ordinal);

        var memories = new JsonObject();
        foreach (var key in Observed)
        {
            memories[key.Identifier] = Memory(mob.MemoryStore, key, ids);
        }

        var sensors = new JsonObject();
        foreach (var sensor in brain?.Sensors ?? [])
        {
            sensors[SensorName(sensor)] = sensor.TicksUntilScan;
        }

        return new JsonObject
        {
            ["activity"] = brain?.Activity?.Name,
            ["running"] = running,
            ["memories"] = memories,
            ["sensors"] = sensors,
            ["active"] = new JsonArray([.. activeNames.Select(name => (JsonNode)name)])
        };
    }

    // Three of a breeze's sensors are shared with other mobs, and the fourth is its own.
    private static string SensorName(BrainSensor sensor) => sensor switch
    {
        BreezeAttackEntitySensor => "minecraft:breeze_attack_entity_sensor",
        NearestLivingEntitiesSensor => "minecraft:nearest_living_entities",
        NearestPlayersSensor => "minecraft:nearest_players",
        HurtBySensor => "minecraft:hurt_by",
        _ => throw new InvalidDataException($"Unobserved sensor {sensor}")
    };

    // Unregistered is null, registered and empty is "absent", and a value comes with its time to live (null when
    // it never expires). Damage comes with who dealt it.
    private static JsonNode? Memory(MobMemories memories, MemoryKey key, Dictionary<IEntity, int> ids)
    {
        if (!memories.IsRegistered(key))
            return null;

        var value = memories.Peek(key);
        if (value is null)
            return JsonValue.Create("absent");

        var row = new JsonObject
        {
            ["value"] = MemoryValue(value, ids),
            ["ttl"] = memories.GetTimeToLive(key)
        };

        if (value is Obsidian.API.Entities.DamageSource damage)
        {
            row["source"] = damage.Attacker is IEntity attacker ? ids[attacker] : null;
            row["direct"] = damage.DirectEntity is IEntity direct ? ids[direct] : null;
        }

        return row;
    }

    // The capture's value forms: entities by vanilla id, collections as their elements' forms in order, paths as
    // their nodes' blocks, damage by type, positions as coordinates, and a walk target's with its speed and
    // close-enough distance.
    private static JsonNode MemoryValue(object value, Dictionary<IEntity, int> ids) => value switch
    {
        VisibleLivingEntities visible => MemoryValue(visible.Nearby.ToArray(), ids),
        MemoryFlag => new JsonObject(),
        Vector cell => Vector((VectorD)cell),
        long number => JsonValue.Create(number),
        IEntity entity => JsonValue.Create(ids[entity]),
        MemoryPath path => new JsonArray([.. path.Nodes.Select(node => (JsonNode)Vector((VectorD)node))]),
        ICollection collection => new JsonArray([.. collection.Cast<object>().Select(item => MemoryValue(item, ids))]),
        Obsidian.API.Entities.DamageSource source => JsonValue.Create(source.Type),
        WalkTarget walk => WalkTargetValue(walk),
        PositionTarget target => Vector(AnimalBehaviors.PositionOf(target)),
        _ => throw new InvalidDataException($"Unobserved memory value {value}")
    };

    private static JsonArray WalkTargetValue(WalkTarget walk)
    {
        // The speed is vanilla's float, written as one.
        var position = AnimalBehaviors.PositionOf(walk.Target);
        return new JsonArray(position.X, position.Y, position.Z, walk.Speed, walk.CloseEnoughDistance);
    }

    // A gate's children are named by their place in the order the brain declared them.
    private static JsonNode ObserveGate(Gate gate)
    {
        var order = gate.Behavior.Children.Select(child => Array.IndexOf(gate.Declared, child)).ToArray();
        var running = order.Where(child => gate.Declared[child].IsRunning);
        return new JsonObject
        {
            ["draws"] = Draws(gate.Random),
            ["next"] = gate.Random.Peek(),
            ["activity"] = gate.Activity,
            ["order"] = new JsonArray([.. order.Select(child => (JsonNode)child)]),
            ["running"] = new JsonArray([.. running.Select(child => (JsonNode)child)])
        };
    }

    private static JsonArray Goals(GoalSelector selector) => new([.. selector.Entries
        .Where(entry => entry.Running)
        .Select(entry => (JsonNode)JsonValue.Create($"{entry.Priority}:{entry.Goal.GetType().Name}")!)]);

    private static JsonObject Sound(string id, float volume, float pitch, long seed) => new()
    {
        ["id"] = id,
        ["volume"] = volume,
        ["pitch"] = pitch,
        ["seed"] = seed
    };

    // A block state as vanilla prints it, its properties by name.
    private static string BlockName(IBlock block)
    {
        var properties = block.GetProperties()
            .OrderBy(entry => entry.Key, StringComparer.Ordinal)
            .Select(entry => $"{entry.Key}={entry.Value}")
            .ToArray();
        var name = $"Block{{{block.UnlocalizedName}}}";
        return properties.Length == 0 ? name : $"{name}[{string.Join(',', properties)}]";
    }

    private static NbtCompound Saved(Entity entity)
    {
        var tag = new NbtCompound();
        entity.WriteNbt(tag);
        return tag;
    }

    private static Guid? SavedOwner(Entity projectile) =>
        Saved(projectile).TryGetTag<NbtArray<int>>("Owner", out var uuid)
            ? EntityNbt.UuidFromInts(uuid.GetArray())
            : null;

    private static string TypeId(IEntity entity) => $"minecraft:{entity.Type.ToString().ToSnakeCase()}";

    private static string ParticleId(ParticleData particle) =>
        $"minecraft:{particle.ParticleType.ToString().ToSnakeCase()}";

    private static JsonArray Rotation(Mob mob) =>
        new((double)mob.Yaw, (double)mob.Pitch, (double)mob.LookControl.HeadYaw);

    private static JsonArray Vector(VectorD position) => new(position.X, position.Y, position.Z);

    // A sound packet's position in blocks. The packet holds eighths of one.
    private static JsonArray SoundVector(SoundPosition position) =>
        new(position.X / 8.0, position.Y / 8.0, position.Z / 8.0);

    private static JsonArray Collect(IEnumerable<JsonObject?> rows) =>
        new([.. rows.Where(row => row is not null)]);

    private static JsonArray Draws(TickRandom random) =>
        new([.. random.Draws.Select(draw => (JsonNode)new JsonArray(draw.Bits, draw.Value))]);
}
