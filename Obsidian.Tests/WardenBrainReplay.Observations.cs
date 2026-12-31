#nullable enable

using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System;
using Obsidian.API;
using Obsidian.API.AI;
using Obsidian.API.Entities;
using Obsidian.API.Utilities;
using Obsidian.Entities;
using Obsidian.Entities.AI;
using Obsidian.Entities.AI.Brain;
using Obsidian.Net;
using Obsidian.Net.Packets;
using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.Registries;
using Obsidian.Tests.Fakes;
using Obsidian.WorldData;
using Xunit;

namespace Obsidian.Tests;

public sealed partial class WardenBrainReplay
{
    // How far the capture's game event listener hears, in blocks, and where it is.
    private const int GameEventRange = 48;
    private static readonly VectorD gameEventListener = new(0, 64, 0);

    // The metadata fields the capture's rows hold: air, pose, health, mob flags and the warden's synced anger. Each
    // starts at the value a new client assumes.
    private const string AirField = "1";
    private const string PoseField = "6";
    private const string HealthField = "9";
    private const string MobFlagsField = "15";
    private const string AngerField = "16";

    private static readonly Dictionary<string, string> defaultMetadata = new()
    {
        [AirField] = "300",
        [PoseField] = "STANDING",
        [HealthField] = "1.0",
        [MobFlagsField] = "0",
        [AngerField] = "0"
    };

    // The memories each row records, in the capture's order.
    private static readonly MemoryKey[] Observed =
    [
        VanillaMemories.Mobs,
        VanillaMemories.VisibleMobs,
        VanillaMemories.NearestPlayers,
        VanillaMemories.NearestVisiblePlayer,
        VanillaMemories.NearestVisibleTargetablePlayer,
        VanillaMemories.NearestVisibleTargetablePlayers,
        VanillaMemories.NearestVisibleNemesis,
        VanillaMemories.NearestAttackable,
        VanillaMemories.RoarTarget,
        VanillaMemories.AttackTarget,
        VanillaMemories.AttackCoolingDown,
        VanillaMemories.WalkTarget,
        VanillaMemories.LookTarget,
        VanillaMemories.Path,
        VanillaMemories.CantReachWalkTargetSince,
        VanillaMemories.IsEmerging,
        VanillaMemories.IsSniffing,
        VanillaMemories.DigCooldown,
        VanillaMemories.SniffCooldown,
        VanillaMemories.RoarSoundDelay,
        VanillaMemories.RoarSoundCooldown,
        VanillaMemories.TouchCooldown,
        VanillaMemories.VibrationCooldown,
        VanillaMemories.RecentProjectile,
        VanillaMemories.SonicBoomCooldown,
        VanillaMemories.SonicBoomSoundDelay,
        VanillaMemories.SonicBoomSoundCooldown,
        VanillaMemories.DisturbanceLocation,
    ];

    private static readonly string[] EmissionKinds =
    [
        "gameEvent", "launch", "sound", "entityEvent", "damage", "particles", "effect", "metadata", "addWarden",
        "remove"
    ];

    // How far from a player vanilla tracks entities at the capture's view distance, in blocks, heights left out.
    private const double TrackingRange = 32;

    // Takes out of a client's stream the metadata it already has, which known holds, and packets left with none.
    private static void DropKnownMetadata(JsonArray stream, Dictionary<string, string> known)
    {
        foreach (var emission in stream.ToArray())
        {
            var row = emission!.AsObject();
            var kind = row["kind"]!.GetValue<string>();
            if (kind == "addWarden")
            {
                foreach (var (field, value) in defaultMetadata)
                {
                    known[field] = value;
                }
            }

            if (kind != "metadata")
                continue;

            var fields = row.Select(entry => entry.Key).Where(defaultMetadata.ContainsKey).ToArray();
            foreach (var field in fields)
            {
                var value = row[field]!.GetValue<string>();
                if (known.TryGetValue(field, out var held) && held == value)
                    row.Remove(field);

                known[field] = value;
            }

            if (!row.Any(entry => char.IsAsciiDigit(entry.Key[0])))
                stream.Remove(row);
        }
    }

    private static void DropKind(JsonArray stream, string kind)
    {
        foreach (var emission in stream.ToArray())
        {
            if (emission!["kind"]!.GetValue<string>() == kind)
                stream.Remove(emission);
        }
    }

    private sealed partial class ScenarioRun
    {
        // What was sent and heard since the tick began, in order. Items for one player have its id as "to".
        private readonly List<JsonObject> emissions = [];

        // The warden's metadata each client has, by its player's id, in vanilla and here.
        private readonly Dictionary<int, Dictionary<string, string>> vanillaMetadata = [];
        private readonly Dictionary<int, Dictionary<string, string>> obsidianMetadata = [];

        // The metadata each client was sent since the last tracker pass, as it was last sent, by its player's id.
        private readonly Dictionary<int, JsonObject> heldMetadata = [];

        // Whether vanilla tracks each entity for each player, by their ids.
        private readonly Dictionary<(int Entity, int Player), bool> tracked = [];

        // Whether an action of the tick took a player out of the level (see Exclusions).
        private bool hasPlayerLeft;

        // The script's event being emitted, whose block is the script's (see Exclusions).
        private bool isScriptedEvent;
        private IBlock? scriptedBlock;

        private JsonObject Observe(int tick)
        {
            var actual = this.ObserveWarden();
            actual["tick"] = tick;
            actual["gameTime"] = this.world.LevelData.GameTime;
            actual["dispatch"] = new JsonArray([.. this.dispatched.Select(id => (JsonNode)id)]);

            // The random streams.
            actual["mobDraws"] = Draws(this.lead.Random);
            actual["levelDraws"] = Draws(this.levelRandom);
            actual["soundDraws"] = Draws(this.soundRandom);
            actual["gate"] = this.gate is null ? null : ObserveGate(this.gate);

            // What clients and the listener got, and the other entities.
            actual["emissions"] = this.StreamOf(this.players[0]);
            actual["otherEmissions"] = this.OtherStreams();
            actual["actors"] = ActorsByName(new JsonArray([.. this.actors.Select(this.ObserveActor)]));
            return actual;
        }

        // The warden's snapshot, as rows, construction, spawn and reloads record it.
        private JsonObject ObserveWarden()
        {
            var warden = this.Warden;
            var row = ObserveMob(warden, this.players[0]);
            row["target"] = warden.ValidTarget?.EntityId;
            row["brain"] = ObserveBrain(warden);
            row["anger"] = ObserveAnger(warden);
            row["vibration"] = ObserveVibrations(warden.Vibrations);

            row["pose"] = PoseName(warden.Pose);
            row["tickCount"] = warden.AiTick;
            row["removed"] = warden.IsRemoved;
            row["removalReason"] = warden.IsRemoved ? RemovalReason(warden) : null;

            row["water"] = warden.InWater;
            row["waterHeight"] = warden.WaterHeight;
            row["lava"] = warden.InLava;
            row["horizontalCollision"] = warden.MovementFlags.HasFlag(MovementFlags.HorizontalCollision);
            row["verticalCollision"] = warden.VerticalCollision;
            row["vehicle"] = warden.Vehicle?.EntityId;

            row["leftHanded"] = warden.MobBitMask.HasFlag(MobBitmask.LeftHanded);
            row["followRange"] = warden.GetAttributeValueDouble("minecraft:generic.follow_range");
            row["eyeHeight"] = warden.EyeHeight;

            row["nextMob"] = this.lead.Random.Peek();
            row["nextLevel"] = this.levelRandom.Peek();

            return row;
        }

        private JsonNode ObserveActor(Actor actor)
        {
            var entity = actor.Entity;
            var headYaw = entity is Mob mob ? mob.LookControl.HeadYaw : entity.Yaw;

            var row = new JsonObject
            {
                ["id"] = entity.EntityId,
                ["uuid"] = entity.Uuid.ToString(),
                ["type"] = TypeId(entity),
                ["position"] = Vector(entity.Position),
                ["motion"] = Vector(entity.Motion),
                ["rotation"] = new JsonArray((double)entity.Yaw, (double)entity.Pitch, (double)headYaw),
                ["removed"] = !this.IsPresent(entity),
                ["vehicle"] = entity.Vehicle?.EntityId
            };

            if (entity is Living living)
                AddLiving(row, living);
            if (entity is Obsidian.Entities.Player player)
            {
                row["mode"] = player.GameMode.ToString().ToLowerInvariant();
                row["sneaking"] = player.Sneaking;
                row["shieldCooldown"] = player.ShieldCooldownFraction;
            }

            if (entity is MobProjectile or Arrow)
                row["owner"] = this.OwnerId(entity);
            if (entity is ItemEntity item)
            {
                row["item"] = item.Item.Holder.UnlocalizedName;
                row["count"] = item.Item.Count;
            }

            row["draws"] = actor.Random is null ? null : Draws(actor.Random);
            row["next"] = actor.Random?.Peek();
            return row;
        }

        // Vanilla looks an owner up in the level, so one that has left it reads as none.
        private int? OwnerId(Entity projectile)
        {
            var owner = (projectile as MobProjectile)?.Owner ?? (projectile as Arrow)?.Owner;
            return owner is Entity entity && this.IsPresent(entity) ? entity.EntityId : null;
        }

        private static void AddLiving(JsonObject row, Living living)
        {
            row["health"] = living.Health;
            row["armour"] = (int)Math.Floor(living.GetAttributeValueDouble("minecraft:armor"));
            row["knockbackResistance"] = living.GetAttributeValueDouble("minecraft:knockback_resistance");
            row["damageCooldown"] = living switch
            {
                Obsidian.Entities.Player player => player.DamageCooldown,
                Mob mob => mob.HurtCooldown,
                _ => null
            };

            row["blocking"] = living is Obsidian.Entities.Player { IsShieldRaised: true };

            var darkness = living.ActivePotionEffects.TryGetValue(DarknessId, out var dark) ? dark : null;
            row["darkness"] = darkness?.CurrentDuration;
            if (living.ActivePotionEffects.TryGetValue(ResistanceId, out var resistance))
                row["resistanceAmplifier"] = resistance.EffectData.Amplifier;
        }

        // Records what the player's client is given, as it is: metadata packets read their entity when written.
        private void ObserveClient(Obsidian.Entities.Player player)
        {
            var client = Assert.IsType<TestClient>(player.Client);
            client.BeforeSend = packet => this.ObservePacket(packet, player.EntityId);
            client.AfterQueue = packet =>
            {
                this.ObservePacket(packet, player.EntityId);
                return ValueTask.CompletedTask;
            };
        }

        private void ObservePacket(IClientboundPacket packet, int recipient)
        {
            if (packet is BundledPacket bundle)
            {
                foreach (var part in bundle.Packets)
                {
                    this.ObservePacket(part, recipient);
                }

                return;
            }

            if (this.PacketRow(packet) is not { } row || !this.IsTracked(row, recipient))
                return;

            row["to"] = recipient;
            var kind = row["kind"]!.GetValue<string>();
            if (kind == "metadata" && !this.IsSpawning(recipient))
            {
                this.heldMetadata[recipient] = row;
                return;
            }

            if (packet is RemoveEntitiesPacket removed && removed.Entities.Contains(this.WardenId))
                this.heldMetadata.Remove(recipient);

            this.emissions.Add(row);
        }

        // Whether the player's client was just sent the warden itself. The metadata that comes with it isn't the
        // tracker's.
        private bool IsSpawning(int recipient)
        {
            var last = this.emissions.LastOrDefault(emission => emission["to"]?.GetValue<int>() == recipient);
            return last?["kind"]!.GetValue<string>() == "addWarden";
        }

        // Vanilla's tracker pass, which gives each client still there what changed since the last (see Exclusions).
        private void SendHeldMetadata()
        {
            foreach (var player in this.players)
            {
                if (this.IsPresent(player) && this.heldMetadata.TryGetValue(player.EntityId, out var row))
                    this.emissions.Add(row);
            }

            this.heldMetadata.Clear();
        }

        // Whether vanilla tracks the entity the packet is about for the player, settled by how far apart they are at
        // the first packet about it, and again when the warden spawns (see Exclusions). A packet for anywhere in
        // hearing or sight, such as a sound's, always counts.
        private bool IsTracked(JsonObject row, int recipient)
        {
            var kind = row["kind"]!.GetValue<string>();
            if (kind is not ("addWarden" or "metadata" or "entityEvent" or "damage"))
                return true;

            var id = (row["entity"] ?? row["victim"])!.GetValue<int>();
            if (kind != "addWarden" && this.tracked.TryGetValue((id, recipient), out var isTracked))
                return isTracked;

            var subject = this.Find(id);
            var player = this.Find(recipient);
            if (subject is null || player is null)
                return true;

            var apart = subject.Position - player.Position;
            isTracked = apart.X * apart.X + apart.Z * apart.Z <= TrackingRange * TrackingRange;
            this.tracked[(id, recipient)] = isTracked;
            return isTracked;
        }

        // The packets of the capture that are compared, or null for another.
        private JsonObject? PacketRow(IClientboundPacket packet)
        {
            switch (packet)
            {
                case SoundEntityPacket sound:
                {
                    var row = Sound(sound.SoundLocation, sound.Category, sound.Volume, sound.Pitch, sound.Seed);

                    if (this.Find(sound.EntityId) is Entity source)
                    {
                        var at = source.Position;
                        row["position"] = SoundVector(new SoundPosition(at.X, at.Y, at.Z));
                    }
                    else
                    {
                        row["entity"] = sound.EntityId;
                    }

                    return row;
                }

                case SoundPacket sound:
                {
                    var row = Sound(sound.SoundLocation, sound.Category, sound.Volume, sound.Pitch, sound.Seed);
                    row["position"] = SoundVector(sound.SoundPosition);
                    return row;
                }

                case EntityEventPacket sent:
                    return new JsonObject
                    {
                        ["kind"] = "entityEvent",
                        ["entity"] = sent.EntityId,
                        ["id"] = (int)sent.Event
                    };

                case DamageEventPacket damage:
                    return new JsonObject
                    {
                        ["kind"] = "damage",
                        ["victim"] = damage.EntityId,
                        ["source"] = damage.SourceCauseEntityId,
                        ["direct"] = damage.SourceDirectEntityId,
                        ["id"] = damage.DamageType
                    };

                case LevelParticlesPacket particles:
                    return ParticlesRow(particles);
                case UpdateMobEffectPacket effect:
                    return new JsonObject
                    {
                        ["kind"] = "effect",
                        ["entity"] = effect.EntityId,
                        ["id"] = $"minecraft:{((PotionEffect)(effect.EffectId + 1)).ToString().ToSnakeCase()}",
                        ["amplifier"] = effect.Amplifier,
                        ["duration"] = effect.Duration
                    };

                case SetEntityDataPacket { Entity: Warden warden } data when data.EntityId == this.WardenId:
                    return MetadataRow(warden);
                case AddEntityPacket added when added.EntityId == this.WardenId:
                    return new JsonObject
                    {
                        ["kind"] = "addWarden",
                        ["entity"] = added.EntityId,
                        ["data"] = added.Data
                    };

                case RemoveEntitiesPacket removed:
                    return new JsonObject
                    {
                        ["kind"] = "remove",
                        ["entities"] = new JsonArray([.. removed.Entities.Select(id => (JsonNode)id)])
                    };

                default:
                    return null;
            }
        }

        private int WardenId => root.GetProperty("entityId").GetInt32();

        private Entity? Find(int id) => id == this.WardenId
            ? this.Warden
            : this.actors.LastOrDefault(actor => actor.Entity.EntityId == id)?.Entity;

        private static JsonObject MetadataRow(Warden warden)
        {
            var row = new JsonObject { ["kind"] = "metadata", ["entity"] = warden.EntityId };
            foreach (var (field, value) in ReadMetadata(warden))
            {
                row[field] = value;
            }

            return row;
        }

        // The capture's listener. Vanilla measures its range between blocks, its edge included.
        private void HearGameEvent(MobVibration vibration)
        {
            var distance = vibration.Position.Floor() - gameEventListener;
            if (distance.MagnitudeSquared() > GameEventRange * GameEventRange)
                return;

            var block = this.isScriptedEvent ? this.scriptedBlock : vibration.AffectedBlock;
            this.AddForAll(new JsonObject
            {
                ["kind"] = "gameEvent",
                ["id"] = vibration.Kind.Identifier(),
                ["position"] = Vector(vibration.Position),
                ["source"] = vibration.Source?.EntityId,
                ["block"] = block is null ? null : BlockName(block)
            });
        }

        private void AddForAll(JsonObject emission) => this.emissions.Add(emission);

        // What the player was sent and the listener heard, in the form it's compared in.
        private JsonObject StreamOf(Obsidian.Entities.Player player)
        {
            var own = this.emissions
                .Where(emission => emission["to"] is not JsonNode to || to.GetValue<int>() == player.EntityId)
                .Select(emission => emission.DeepClone());
            return this.Compared(new JsonArray([.. own]), this.obsidianMetadata, player.EntityId);
        }

        private JsonObject OtherStreams()
        {
            var others = new JsonObject();
            foreach (var player in this.players.Skip(1))
            {
                others[player.EntityId.ToString()] = this.StreamOf(player);
            }

            return others;
        }

        // The capture's stream for the first player in the form it's compared in.
        private JsonObject ExpectedStream(JsonArray stream) =>
            this.Compared(stream, this.vanillaMetadata, this.players[0].EntityId);

        private JsonObject ExpectedOtherStreams(JsonObject streams)
        {
            var others = new JsonObject();
            foreach (var (recipient, stream) in streams)
            {
                others[recipient] = this.Compared(stream!.AsArray(), this.vanillaMetadata, int.Parse(recipient));
            }

            return others;
        }

        private JsonObject Compared(
            JsonArray stream,
            Dictionary<int, Dictionary<string, string>> metadata,
            int recipient)
        {
            if (!metadata.TryGetValue(recipient, out var known))
            {
                known = new(defaultMetadata);
                metadata[recipient] = known;
            }

            DropKnownMetadata(stream, known);
            DropKind(stream, "motion");
            if (this.hasPlayerLeft)
                DropKind(stream, "remove");

            return EmissionsByKind(stream);
        }
    }

    private static JsonObject ObserveMob(Mob mob, Obsidian.Entities.Player player)
    {
        var path = mob.NavigationBackend.CurrentPath;
        var wantedMove = mob.MoveControl.WantedPosition;
        var wantedLook = mob.LookControl.WantedPosition;
        var targetCell = mob.NavigationBackend.TargetCell;

        return new JsonObject
        {
            ["goals"] = Goals(mob.ActionGoals),
            ["targetGoals"] = Goals(mob.TargetGoals),
            ["target"] = mob.Target?.EntityId,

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
            ["rotation"] = new JsonArray((double)mob.Yaw, (double)mob.Pitch, (double)mob.LookControl.HeadYaw),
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
            ["stillTimeout"] = null
        };
    }

    private static JsonObject ObserveAnger(Warden warden)
    {
        var suspects = new JsonArray();
        foreach (var (entity, amount) in warden.Anger.Suspects)
        {
            suspects.Add(new JsonObject
            {
                ["id"] = entity.EntityId,
                ["uuid"] = entity.Uuid.ToString(),
                ["amount"] = amount
            });
        }

        var unresolved = new JsonObject();
        foreach (var (uuid, amount) in warden.Anger.Unresolved)
        {
            unresolved[uuid.ToString()] = amount;
        }

        return new JsonObject
        {
            ["active"] = warden.ActiveAnger,
            ["level"] = warden.ActiveAnger switch
            {
                >= WardenAnger.AngryThreshold => "ANGRY",
                >= WardenAnger.AgitatedThreshold => "AGITATED",
                _ => "CALM"
            },
            ["client"] = int.Parse(ReadMetadata(warden)[AngerField]),
            ["conversionDelay"] = warden.Anger.LookupDelay,
            ["suspects"] = suspects,
            ["unresolved"] = unresolved
        };
    }

    private static JsonObject ObserveVibrations(WardenVibrations vibrations) => new()
    {
        ["destination"] = Vector(vibrations.Position),
        ["event"] = VibrationRow(vibrations.InFlight),
        ["travel"] = vibrations.TravelTicks,
        ["reloadParticle"] = vibrations.ResendsParticle,
        ["selector"] = ObserveSelector(vibrations)
    };

    private static JsonObject ObserveSelector(WardenVibrations vibrations)
    {
        if (vibrations.Candidate is null)
            return [];

        return new JsonObject
        {
            ["gameTime"] = vibrations.CandidateTime,
            ["event"] = VibrationRow(vibrations.Candidate)
        };
    }

    private static JsonObject? VibrationRow(WardenVibrations.Vibration? vibration)
    {
        if (vibration is null)
            return null;

        return new JsonObject
        {
            ["id"] = vibration.EventId,
            ["position"] = Vector(vibration.Origin),
            ["distance"] = vibration.Distance,
            ["source"] = vibration.SourceId?.ToString(),
            ["owner"] = vibration.OwnerId?.ToString()
        };
    }

    // A warden without a brain has no activity and no registered memories, so each field differs by itself.
    private static JsonObject ObserveBrain(Mob mob)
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
            memories[key.Identifier] = Memory(mob.MemoryStore, key);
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

    // A sensor of the warden's own goes by vanilla's name if its class is named as the others are.
    private static string SensorName(BrainSensor sensor) => sensor is NearestPlayersSensor
        ? "minecraft:nearest_players"
        : $"minecraft:{sensor.GetType().Name.ToSnakeCase()}";

    // Unregistered is null, registered and empty is "absent", and a value comes with its time to live (null when
    // it never expires).
    private static JsonNode? Memory(MobMemories memories, MemoryKey key)
    {
        if (!memories.IsRegistered(key))
            return null;

        var value = memories.Peek(key);
        if (value is null)
            return JsonValue.Create("absent");

        return new JsonObject
        {
            ["value"] = MemoryValue(value),
            ["ttl"] = memories.GetTimeToLive(key)
        };
    }

    // The capture's value forms: entities by id, collections as their elements' forms in order, paths as their nodes'
    // blocks, and targets as trackers.
    private static JsonNode MemoryValue(object value) => value switch
    {
        VisibleLivingEntities visible => MemoryValue(visible.Nearby.ToArray()),
        MemoryFlag => new JsonObject(),
        bool flag => JsonValue.Create(flag),
        long number => JsonValue.Create(number),
        Vector cell => Vector((VectorD)cell),
        IEntity entity => JsonValue.Create(entity.EntityId),
        MemoryPath path => new JsonArray([.. path.Nodes.Select(node => (JsonNode)Vector((VectorD)node))]),
        ICollection collection => new JsonArray([.. collection.Cast<object>().Select(MemoryValue)]),
        WalkTarget walk => WalkTargetValue(walk),
        PositionTarget target => TrackerValue(target),
        _ => throw new InvalidDataException($"Unobserved memory value {value}")
    };

    private static JsonObject WalkTargetValue(WalkTarget walk)
    {
        var row = TrackerValue(walk.Target);
        row["speed"] = walk.Speed;
        row["closeEnough"] = walk.CloseEnoughDistance;
        return row;
    }

    private static JsonObject TrackerValue(PositionTarget target)
    {
        var position = AnimalBehaviors.PositionOf(target);
        if (target is PositionTarget.Entity tracked)
        {
            return new JsonObject
            {
                ["kind"] = "entity",
                ["block"] = Vector(tracked.Target.Position.Floor()),
                ["position"] = Vector(position),
                ["entity"] = tracked.Target.EntityId,
                ["trackEyeHeight"] = tracked.TrackEyeHeight
            };
        }

        return new JsonObject
        {
            ["kind"] = "block",
            ["block"] = Vector(position.Floor()),
            ["position"] = Vector(position)
        };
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

    private static JsonObject ParticlesRow(LevelParticlesPacket particles)
    {
        var speed = particles.Speed ?? new VectorF(particles.MaxSpeed, particles.MaxSpeed, particles.MaxSpeed);
        var row = new JsonObject
        {
            ["kind"] = "particles",
            ["id"] = $"minecraft:{particles.Data.ParticleType.ToString().ToSnakeCase()}",
            ["count"] = particles.ParticleCount,
            ["position"] = Vector(particles.Position),
            ["offset"] = Vector(particles.Offset),
            ["speed"] = Vector(speed),
            ["overrideLimiter"] = particles.OverrideLimiter,
            ["alwaysShow"] = particles.AlwaysShow
        };

        if (particles.Data is VibrationParticle vibration)
        {
            row["arrivalTicks"] = vibration.ArrivalTicks;
            row["destination"] = Vector(vibration.Destination);
        }

        return row;
    }

    private static JsonObject Sound(string id, SoundCategory category, float volume, float pitch, long seed) => new()
    {
        ["kind"] = "sound",
        ["id"] = id,
        ["category"] = category switch
        {
            SoundCategory.Players => "player",
            SoundCategory.Blocks => "block",
            SoundCategory.Records => "record",
            _ => category.ToString().ToLowerInvariant()
        },
        ["volume"] = volume,
        ["pitch"] = pitch,
        ["seed"] = seed
    };

    // The metadata fields the capture's rows hold, as Java prints them. Air and anger come from what the warden writes
    // for clients.
    private static Dictionary<string, string> ReadMetadata(Warden warden)
    {
        var written = new MetadataWriter();
        warden.Write(written);
        return new Dictionary<string, string>
        {
            [AirField] = written.VarInt(byte.Parse(AirField)).ToString(),
            [PoseField] = PoseName(warden.Pose),
            [HealthField] = JavaFloat(warden.Health),
            [MobFlagsField] = ((int)warden.MobBitMask).ToString(),
            [AngerField] = written.VarInt(byte.Parse(AngerField)).ToString()
        };

        static string JavaFloat(float value)
        {
            var text = value.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
            return text.Contains('.') ? text : $"{text}.0";
        }
    }

    // Notes where each field's value starts. Only the header method is implemented again, on the interface; the values
    // are written as for clients.
    private sealed class MetadataWriter : NetworkBuffer, INetStreamWriter
    {
        private readonly Dictionary<byte, int> valueOffsets = [];

        public new void WriteEntityMetadataType(byte index, EntityMetadataType type)
        {
            base.WriteEntityMetadataType(index, type);
            this.valueOffsets[index] = (int)this.Offset;
        }

        public int VarInt(byte index)
        {
            var bytes = this.ToArray();
            var value = 0;
            var shift = 0;
            for (var offset = this.valueOffsets[index]; ; offset++)
            {
                value |= (bytes[offset] & 0x7F) << shift;
                shift += 7;
                if ((bytes[offset] & 0x80) == 0)
                    return value;
            }
        }
    }

    private static string PoseName(Pose pose) => pose.ToString().ToSnakeCase().ToUpperInvariant();

    private static string RemovalReason(Warden warden) => warden.Alive ? "DISCARDED" : "KILLED";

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

    private static string TypeId(IEntity entity) => $"minecraft:{entity.Type.ToString().ToSnakeCase()}";

    private static JsonArray Vector(VectorD position) => new(position.X, position.Y, position.Z);

    private static JsonArray Vector(VectorF values) => new((double)values.X, (double)values.Y, (double)values.Z);

    // A sound packet's position in blocks. The packet holds eighths of one.
    private static JsonArray SoundVector(SoundPosition position) =>
        new(position.X / 8.0, position.Y / 8.0, position.Z / 8.0);

    private static JsonArray Draws(TickRandom random) =>
        new([.. random.Draws.Select(draw => (JsonNode)new JsonArray(draw.Bits, draw.Value))]);
}
