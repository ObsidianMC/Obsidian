#nullable enable

using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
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
using Obsidian.Net.Packets;
using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.Registries;
using Obsidian.Tests.Fakes;
using Obsidian.WorldData;
using Xunit;

namespace Obsidian.Tests;

public sealed partial class VillagerPoiReplay
{
    // How far the capture's game event listener hears, in blocks, and where it is.
    private const int GameEventRange = 48;
    private static readonly VectorD gameEventListener = new(0, 64, 0);

    // The box the capture counts arrows in.
    private static readonly BoundingBox arrowBox = new(new VectorD(-64, 0, -64), new VectorD(64, 128, 64));

    // The memories each row records.
    private static readonly MemoryKey[] observedMemories =
    [
        VanillaMemories.Mobs,
        VanillaMemories.VisibleMobs,
        VanillaMemories.NearestPlayers,
        VanillaMemories.NearestVisiblePlayer,
        VanillaMemories.NearestVisibleTargetablePlayer,
        VanillaMemories.NearestVisibleTargetablePlayers,
        VanillaMemories.NearestVisibleWantedItem,
        VanillaMemories.HurtBy,
        VanillaMemories.HurtByEntity,
        VanillaMemories.NearestHostile,
        VanillaMemories.VisibleVillagerBabies,
        VanillaMemories.GolemDetectedRecently,
        VanillaMemories.WalkTarget,
        VanillaMemories.LookTarget,
        VanillaMemories.Path,
        VanillaMemories.CantReachWalkTargetSince,
        VanillaMemories.LastSlept,
        VanillaMemories.LastWoken,
        VanillaMemories.LastWorkedAtPoi,
        VanillaMemories.HeardBellTime,
        VanillaMemories.InteractionTarget,
        VanillaMemories.BreedTarget,
        VanillaMemories.Home,
        VanillaMemories.JobSite,
        VanillaMemories.PotentialJobSite,
        VanillaMemories.MeetingPoint,
        VanillaMemories.HidingPlace,
        VanillaMemories.NearestBed,
        VanillaMemories.SecondaryJobSite,
        VanillaMemories.DoorsToClose,
    ];

    /// <summary>What the observer's client was sent, and the listener heard, since the row began.</summary>
    private sealed class Emissions
    {
        public JsonArray Events { get; private set; } = [];

        public JsonArray Sounds { get; private set; } = [];

        public JsonArray GameEvents { get; private set; } = [];

        public JsonArray Order { get; private set; } = [];

        public void Clear()
        {
            this.Events = [];
            this.Sounds = [];
            this.GameEvents = [];
            this.Order = [];
        }
    }

    private sealed partial class ScenarioRun
    {
        private readonly Emissions emissions = new();

        // The fields the spawn snapshot and every row have.
        private JsonObject Observe()
        {
            var lead = this.actors[0];
            var row = this.ObserveActor(lead);
            row["actors"] = new JsonArray([.. this.actors.Skip(1).Select(this.ObserveActor)]);
            row["pois"] = this.ObservePois();
            row["levelDraws"] = Draws(this.levelRandom);
            row["nextLevel"] = this.levelRandom.Peek();
            row["soundDraws"] = Draws(this.soundRandom);
            row["sounds"] = this.emissions.Sounds.DeepClone();
            row["events"] = this.emissions.Events.DeepClone();
            row["gameEvents"] = this.emissions.GameEvents.DeepClone();
            row["emissionOrder"] = this.emissions.Order.DeepClone();
            return row;
        }

        // A villager's own fields. The retry table of a watched job search has no member in Obsidian yet, so a row
        // that records one differs on jobRetry.
        private JsonObject ObserveActor(Actor actor)
        {
            var villager = actor.Villager;
            var row = this.ObserveMob(villager);
            row["id"] = villager.EntityId;
            row["tickCount"] = villager.AiTick;
            row["age"] = villager.Age;
            row["xp"] = villager.VillagerXp;
            row["villagerType"] = $"minecraft:{Villager.BiomeTypes[villager.VillagerType]}";
            row["profession"] = $"minecraft:{Villager.Professions[villager.VillagerProfession]}";
            row["villagerLevel"] = villager.VillagerLevel;
            row["pose"] = PoseName(villager.Pose);
            row["removalReason"] = RemovalReason(villager);
            row["brain"] = ObserveBrain(villager);

            row["mobDraws"] = Draws(actor.Random);
            row["actionMobDraws"] = actor.ActionDraws;
            row["nextMob"] = actor.Random.Peek();

            // Obsidian's villager has no brain and so no gates. Once it has, each gate needs its seed as it's built.
            row["gates"] = new JsonArray();
            return row;
        }

        private JsonObject ObserveMob(Mob mob)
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
                        : new JsonArray([.. path.Nodes.Select(node => (JsonNode)Point(node.Floor()))]),
                    ["next"] = path is null ? null : mob.NavigationBackend.NextNodeIndex,
                    ["reached"] = path?.ReachedTarget,
                    ["done"] = !mob.NavigationBackend.IsNavigating,
                    ["target"] = targetCell is Vector cell ? Point((VectorD)cell) : null
                },
                ["move"] = new JsonObject
                {
                    ["operation"] = mob.MoveControl.CurrentOperation.ToString().ToSnakeCase().ToUpperInvariant(),
                    ["wanted"] = wantedMove is VectorD move ? Point(move) : null,
                    ["speed"] = mob.MoveControl.SpeedModifier
                },
                ["look"] = new JsonObject
                {
                    ["wanted"] = wantedLook is VectorD look ? Point(look) : null,
                    ["yawSpeed"] = mob.LookControl.YawSpeed,
                    ["pitchSpeed"] = mob.LookControl.PitchSpeed
                },
                ["jumpRequested"] = mob.JumpControl.Requested,
                ["jumping"] = mob.JumpControl.Jumping,

                ["position"] = Point(mob.Position),
                ["motion"] = Point(mob.Motion),
                ["rotation"] = new JsonArray((float)mob.Yaw, (float)mob.Pitch, (float)mob.LookControl.HeadYaw),
                ["bodyYaw"] = (float)mob.LookControl.BodyYaw,
                ["onGround"] = mob.MovementFlags.HasFlag(MovementFlags.OnGround),

                ["ai"] = mob.AiEnabled,
                ["controller"] = mob.ControllingPassenger?.EntityId,
                ["passengers"] = mob.Passengers.Count,
                ["ambientTime"] = mob.AmbientSoundTime,
                ["health"] = mob.Health,
                ["playerHealth"] = this.observer.Health,

                ["arrows"] = this.world.SnapshotEntities()
                    .OfType<Arrow>()
                    .Count(arrow => arrowBox.Contains(arrow.Position)),

                // The probe's fields for other mobs, always null for a villager.
                ["meleePathDelay"] = null,
                ["stillTimeout"] = null
            };
        }

        // The watched positions in the scenario's order. Obsidian has no POI records and no village distances yet, so
        // a row only has the block, and the fields of a record and the distances differ.
        private JsonArray ObservePois()
        {
            var rows = new JsonArray();
            foreach (var state in input.GetProperty("states").EnumerateArray())
            {
                if (!state.TryGetProperty("watch", out var watch) || !watch.GetBoolean())
                    continue;

                var position = ReadBlock(state.GetProperty("pos"));
                var block = this.world.BlockUpdates.GetBlock(position)!;
                var row = new JsonObject
                {
                    ["pos"] = Point((VectorD)position),
                    ["block"] = BlockName(block)
                };
                if (block.GetProperties().Any(property => property.Key == "occupied"))
                    row["bedOccupied"] = block.GetProperty("occupied") == "true";

                rows.Add(row);
            }

            return rows;
        }

        // Records what the observer's client is given, as it is.
        private void ObserveClient()
        {
            var client = Assert.IsType<TestClient>(this.observer.Client);
            client.BeforeSend = this.ObservePacket;
            client.AfterQueue = packet =>
            {
                this.ObservePacket(packet);
                return ValueTask.CompletedTask;
            };
        }

        private void ObservePacket(IClientboundPacket packet)
        {
            switch (packet)
            {
                case BundledPacket bundle:
                    foreach (var part in bundle.Packets)
                    {
                        this.ObservePacket(part);
                    }
                    break;
                case SoundEntityPacket sound:
                    this.AddSound(sound.SoundLocation, sound.Volume, sound.Pitch, sound.Seed);
                    break;
                case SoundPacket sound:
                    this.AddSound(sound.SoundLocation, sound.Volume, sound.Pitch, sound.Seed);
                    break;
                case EntityEventPacket sent:
                    this.emissions.Events.Add(new JsonArray(sent.EntityId, (int)sent.Event));
                    this.emissions.Order.Add($"event:{(int)sent.Event}");
                    break;
            }
        }

        private void AddSound(string id, float volume, float pitch, long seed)
        {
            this.emissions.Sounds.Add(new JsonObject
            {
                ["id"] = id,
                ["volume"] = volume,
                ["pitch"] = pitch,
                ["seed"] = seed
            });
            this.emissions.Order.Add($"sound:{id}");
        }

        // The capture's listener. Vanilla measures its range between blocks, its edge included.
        private void HearGameEvent(MobVibration vibration)
        {
            var distance = vibration.Position.Floor() - gameEventListener;
            if (distance.MagnitudeSquared() > GameEventRange * GameEventRange)
                return;

            this.emissions.Order.Add($"gameEvent:{this.emissions.GameEvents.Count}");
            this.emissions.GameEvents.Add(new JsonObject
            {
                ["id"] = vibration.Kind.Identifier(),
                ["position"] = Point(vibration.Position),
                ["source"] = vibration.Source?.EntityId,
                ["block"] = vibration.AffectedBlock is IBlock block ? BlockName(block) : null
            });
        }
    }

    // A villager without a brain has no activity, no sensors and no registered memories.
    private static JsonObject ObserveBrain(Mob mob)
    {
        var brain = mob.Brain as MobBrain;
        var running = new JsonArray();
        foreach (var (priority, activity, index) in brain?.RunningSlots() ?? [])
        {
            running.Add($"{priority}:{activity.Name}:{index}");
        }

        var memories = new JsonObject();
        foreach (var key in observedMemories)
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
            ["sensors"] = sensors
        };
    }

    // A sensor of the villager's own goes by vanilla's name if its class is named as the others are.
    private static string SensorName(BrainSensor sensor) => sensor is NearestPlayersSensor
        ? "minecraft:nearest_players"
        : $"minecraft:{sensor.GetType().Name.ToSnakeCase()}";

    // Unregistered is null, registered and empty is "absent", and a value comes with its time to live (null when it
    // never expires).
    private static JsonNode? Memory(MobMemories memories, MemoryKey key)
    {
        if (!memories.IsRegistered(key))
            return null;

        var value = memories.Peek(key);
        if (value is null)
            return JsonValue.Create("absent");

        var encoded = MemoryValue(value);
        if (key == VanillaMemories.DoorsToClose)
            encoded = SortedByText(encoded.AsArray());

        return new JsonObject
        {
            ["value"] = encoded,
            ["ttl"] = memories.GetTimeToLive(key)
        };
    }

    private static JsonNode MemoryValue(object value) => value switch
    {
        VisibleLivingEntities visible => MemoryValue(visible.Nearby.ToArray()),
        MemoryFlag => new JsonObject(),
        bool flag => JsonValue.Create(flag),
        long number => JsonValue.Create(number),
        Vector cell => Point((VectorD)cell),
        GlobalPos claim => new JsonObject
        {
            ["dimension"] = claim.Dimension,
            ["pos"] = Point((VectorD)claim.Pos)
        },
        IEntity entity => JsonValue.Create(entity.EntityId),
        DamageSource source => JsonValue.Create(source.Type),
        MemoryPath path => new JsonArray([.. path.Nodes.Select(node => (JsonNode)Point((VectorD)node))]),
        ICollection collection => new JsonArray([.. collection.Cast<object>().Select(MemoryValue)]),
        WalkTarget walk => WalkTargetValue(walk),
        PositionTarget target => Point(AnimalBehaviors.PositionOf(target)),
        _ => throw new InvalidDataException($"Unobserved memory value {value}")
    };

    private static JsonArray WalkTargetValue(WalkTarget walk)
    {
        var row = Point(AnimalBehaviors.PositionOf(walk.Target));
        row.Add((float)walk.Speed);
        row.Add(walk.CloseEnoughDistance);
        return row;
    }

    private static JsonArray SortedByText(JsonArray values) => new([.. values
        .Select(value => value!.DeepClone())
        .OrderBy(value => value.ToJsonString(), StringComparer.Ordinal)]);

    private static JsonArray Goals(GoalSelector selector) => new([.. selector.Entries
        .Where(entry => entry.Running)
        .Select(entry => (JsonNode)JsonValue.Create($"{entry.Priority}:{entry.Goal.GetType().Name}")!)]);

    private static string PoseName(Pose pose) => pose.ToString().ToSnakeCase().ToUpperInvariant();

    // A removed mob keeps no reason, so a living one reads as discarded and a dead one as killed.
    private static string? RemovalReason(Mob mob)
    {
        if (!mob.IsRemoved)
            return null;

        return mob.Alive ? "DISCARDED" : "KILLED";
    }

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

    private static JsonArray Point(VectorD position) => new(position.X, position.Y, position.Z);

    private static JsonArray Draws(TickRandom random) =>
        new([.. random.Draws.Select(draw => (JsonNode)new JsonArray(draw.Bits, draw.Value))]);
}
