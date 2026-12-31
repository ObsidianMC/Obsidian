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
            this.ObservePoiFields(row);

            row["levelDraws"] = Draws(this.levelRandom);
            row["nextLevel"] = this.levelRandom.Peek();
            row["soundDraws"] = Draws(this.soundRandom);

            row["sounds"] = this.emissions.Sounds.DeepClone();
            row["events"] = this.emissions.Events.DeepClone();
            row["gameEvents"] = this.emissions.GameEvents.DeepClone();
            row["emissionOrder"] = this.emissions.Order.DeepClone();
            this.ObserveRestFields(row);
            this.ObserveFarmFields(row);
            this.ObserveTradeFields(row);

            return row;
        }

        // A villager's own fields.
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
            row["gates"] = actor.Gates.Observe();
            if (input.TryGetProperty("watchJobRetry", out var watched) && watched.GetBoolean())
                row["jobRetry"] = ObserveJobSearch(villager.Brain!);
            this.ObserveRestActor(row, actor);
            this.ObserveFarmActor(row, villager);
            this.ObserveTradeActor(row, villager);

            return row;
        }

        private static JsonObject ObserveJobSearch(MobBrain brain)
        {
            var search = JobSearch(brain);
            var markers = search.Markers.Select(entry => (JsonNode)new JsonObject
            {
                ["pos"] = Point((VectorD)entry.Key),
                ["previous"] = entry.Value.Previous,
                ["next"] = entry.Value.Next,
                ["delay"] = entry.Value.Delay
            });

            return new JsonObject
            {
                ["nextScan"] = search.NextScan,
                ["markers"] = new JsonArray([.. markers])
            };
        }

        private static AcquirePoiBehavior JobSearch(MobBrain brain) => brain.Behaviors()
            .OfType<AcquirePoiBehavior>()
            .Single(search => search.Name == "acquire_poi:potential_job_site");

        // Has the first villager's job search visit the types in the order the capture's row did, if it recorded one.
        private RecordedVisits? FollowRecordedVisits(JsonObject expected)
        {
            if (!input.TryGetProperty("traceJobBatch", out var traced) || !traced.GetBoolean())
                return null;

            var visits = new RecordedVisits(expected["jobBatch"] as JsonObject);
            JobSearch(this.actors[0].Gates.Brain).VisitOrder = visits;
            return visits;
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
                    this.timeline.Add("emit", $"event:{(int)sent.Event}");
                    break;
                case LevelEventPacket sent when this.isRest || this.isFarm:
                    this.AddLevelEvent(sent);
                    break;
                case TakeItemEntityPacket sent when this.isFarm:
                    this.AddItemTake(sent);
                    break;
                default:
                    this.ObserveTradePacket(packet);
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
            this.timeline.Add("emit", $"sound:{id}");
        }

        // The capture's listener. Vanilla measures its range between blocks, its edge included.
        private void HearGameEvent(MobVibration vibration)
        {
            var distance = vibration.Position.Floor() - gameEventListener;
            if (distance.MagnitudeSquared() > GameEventRange * GameEventRange)
                return;

            var place = $"gameEvent:{this.emissions.GameEvents.Count}";
            this.emissions.Order.Add(place);
            this.timeline.Add("emit", place);
            var heard = new JsonObject
            {
                ["id"] = vibration.Kind.Identifier(),
                ["position"] = Point(vibration.Position),
                ["source"] = vibration.Source?.EntityId,
                ["block"] = vibration.AffectedBlock is IBlock block ? BlockName(block) : null
            };
            if (this.isRest && vibration is { Kind: MobGameEvent.BlockClose, Source: Villager closing })
                heard["sourcePose"] = PoseName(closing.Pose);

            this.emissions.GameEvents.Add(heard);
        }
    }

    /// <summary>
    /// The capture's order of the point of interest types in a job search, which vanilla took from hash tables that
    /// differ from run to run. Places of one type keep the order Obsidian's own search has them in, and it alone says
    /// which places there are. A section holds each type's places together; a failed batch mixes the types.
    /// </summary>
    private sealed class RecordedVisits(JsonObject? recorded) : PoiVisitOrder
    {
        private JsonObject? observed;

        // The types' order is a section's own; the sections come in a fixed one.
        public override IEnumerable<Poi> Checked(IEnumerable<Poi> found)
        {
            var bySection = found.GroupBy(poi => (poi.Position.X >> 4, poi.Position.Y >> 4, poi.Position.Z >> 4));
            return this.Record("checked", bySection.SelectMany(section => this.InTypeOrder("checked", section)));
        }

        public override void OnBatch(IReadOnlyList<Poi> closest)
        {
            if (this.observed is not null)
                this.observed["batch"] = Positions(closest);
        }

        public override IEnumerable<Poi> Failed(IReadOnlyList<Poi> batch) =>
            this.Record("failureOrder", this.InTypePattern("failureOrder", batch));

        /// <summary>What the row's search visited, or null if it came to no place.</summary>
        public JsonObject? Observe() => this.observed;

        // Puts the types in the order the capture first has a place of each, those it doesn't have last.
        private IEnumerable<Poi> InTypeOrder(string list, IEnumerable<Poi> pois)
        {
            var order = this.RecordedPlaces(list);
            return pois
                .GroupBy(poi => poi.Type)
                .OrderBy(type => type.Min(PlaceOf))
                .SelectMany(type => type);

            int PlaceOf(Poi poi)
            {
                var place = order.IndexOf(KeyOf(poi));
                return place < 0 ? int.MaxValue : place;
            }
        }

        // Mixes the types as the capture does: each place it has stands for the next one of that place's type. Those
        // left over come last.
        private List<Poi> InTypePattern(string list, IReadOnlyList<Poi> pois)
        {
            var types = pois.ToDictionary(KeyOf, poi => poi.Type);
            var remaining = pois.ToList();
            var ordered = new List<Poi>();
            foreach (var place in this.RecordedPlaces(list))
            {
                if (!types.TryGetValue(place, out var type))
                    continue;

                var next = remaining.First(poi => poi.Type == type);
                remaining.Remove(next);
                ordered.Add(next);
            }

            return [.. ordered, .. remaining];
        }

        private List<string> RecordedPlaces(string list) =>
            [.. (recorded?[list]?.AsArray() ?? []).Select(position => PositionKey(position!))];

        private static string KeyOf(Poi poi) => PositionKey(Point((VectorD)poi.Position));

        private List<Poi> Record(string list, IEnumerable<Poi> pois)
        {
            var visited = pois.ToList();
            if (visited.Count > 0)
            {
                this.observed ??= [];
                this.observed[list] = Positions(visited);
            }

            return visited;
        }

        private static JsonArray Positions(IEnumerable<Poi> pois) =>
            new([.. pois.Select(poi => (JsonNode)Point((VectorD)poi.Position))]);
    }

    private static JsonObject ObserveBrain(Mob mob)
    {
        var brain = mob.Brain;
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

    private static string SensorName(BrainSensor sensor) => sensor switch
    {
        NearestLivingEntitiesSensor => "minecraft:nearest_living_entities",
        NearestPlayersSensor => "minecraft:nearest_players",
        NearestWantedItemSensor => "minecraft:nearest_items",
        NearestBedSensor => "minecraft:nearest_bed",
        HurtBySensor => "minecraft:hurt_by",
        VillagerHostilesSensor => "minecraft:villager_hostiles",
        VillagerBabiesSensor => "minecraft:villager_babies",
        SecondaryPoisSensor => "minecraft:secondary_pois",
        GolemDetectedSensor => "minecraft:golem_detected",
        _ => throw new InvalidDataException($"Unobserved sensor {sensor.GetType().Name}")
    };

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
        int number => JsonValue.Create(number),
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
        IReadOnlySet<GlobalPos> doors => new JsonArray([.. doors.Select(door => MemoryValue(door))]),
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

    // The top-level gates in the order the capture seeds them, each with its actor's gateSeed plus its place here. An
    // id is the gate's priority, activity and index among all the controls of that activity at that priority.
    private static readonly string[] adultGates =
    [
        "2:idle:0", "3:meet:2", "3:idle:3", "3:idle:4", "5:rest:0", "5:rest:1", "5:hide:0",
        "5:meet:0", "5:pre_raid:0", "5:idle:0", "5:work:0", "5:work:1", "5:raid:0", "5:panic:0",
    ];

    private static readonly string[] babyGates =
    [
        "2:idle:0", "3:meet:2", "3:idle:3", "3:idle:4", "5:play:0", "5:play:2", "5:rest:0",
        "5:rest:1", "5:hide:0", "5:meet:0", "5:pre_raid:0", "5:idle:0", "5:raid:0", "5:panic:0",
    ];

    // Vanilla's class of each control that can run inside a gate.
    private static readonly Dictionary<string, string> gateChildClasses = new()
    {
        ["do_nothing"] = "DoNothing",
        ["jump_on_bed"] = "JumpOnBed",
        ["work_at_poi"] = "WorkAtPoi",
        ["work_at_composter"] = "WorkAtComposter",
        ["harvest_farmland"] = "HarvestFarmland",
        ["use_bonemeal"] = "UseBonemeal",
        ["trade_with_villager"] = "TradeWithVillager",
    };

    /// <summary>One brain's gates, seeded as the capture seeds them, with their draws since the last clear.</summary>
    private sealed class GateTraces
    {
        private readonly List<GateTrace> gates = [];

        public GateTraces(
            MobBrain brain,
            bool isBaby,
            bool hasMeetingTrigger,
            long seed,
            int actor,
            Timeline timeline)
        {
            this.Brain = brain;
            var all = brain.Slots()
                .Where(slot => slot.Behavior is GateBehavior)
                .Select(slot => (
                    Id: $"{slot.Priority}:{slot.Activity.Name}:{slot.Index}",
                    Gate: (GateBehavior)slot.Behavior))
                .ToList();
            var found = all.Where(gate => gate.Id != MeetingTriggerSlot).ToList();
            Assert.Equal(isBaby ? babyGates : adultGates, found.Select(gate => gate.Id));

            if (hasMeetingTrigger)
            {
                found.AddRange(all
                    .Where(gate => gate.Id == MeetingTriggerSlot)
                    .Select(gate => (MeetingTrigger, gate.Gate)));
            }

            foreach (var (id, gate) in found)
            {
                var random = timeline.Record($"gate:{actor}:{id}", new TickRandom(seed + this.gates.Count));
                gate.Random = random;
                this.gates.Add(new GateTrace(id, gate, random, [.. gate.Children]));
            }

            foreach (var control in brain.Behaviors().Concat(this.gates.SelectMany(gate => gate.Original)))
            {
                timeline.Watch(control, actor);
            }
        }

        public MobBrain Brain { get; }

        public void Clear()
        {
            foreach (var gate in this.gates)
            {
                gate.Random.Draws.Clear();
            }
        }

        /// <summary>The gates' children of a type, each with its gate's id.</summary>
        public IEnumerable<(string Gate, T Child)> Children<T>()
            where T : BrainBehavior =>
            this.gates.SelectMany(gate => gate.Original.OfType<T>().Select(child => (gate.Id, child)));

        public JsonArray Observe() => new([.. this.gates.Select(gate => (JsonNode)gate.Observe())]);
    }

    /// <summary>A gate, with its children in the order it was built with, which the capture numbers them by.</summary>
    private sealed record GateTrace(string Id, GateBehavior Gate, TickRandom Random, List<BrainBehavior> Original)
    {
        public JsonObject Observe()
        {
            var row = new JsonObject
            {
                ["id"] = this.Id,
                ["draws"] = Draws(this.Random),
                ["next"] = this.Random.Peek()
            };

            if (this.Random.Draws.Count > 0)
                row["order"] = this.Places(this.Gate.Children);

            var running = this.Gate.Children.Where(child => child.IsRunning).ToList();
            if (running.Count > 0)
            {
                row["running"] = this.Places(running);
                row["runningChildren"] = new JsonArray([.. running.Select(child => (JsonNode)ClassOf(child))]);
            }

            return row;
        }

        private JsonArray Places(IEnumerable<BrainBehavior> children) =>
            new([.. children.Select(child => (JsonNode)this.Original.IndexOf(child))]);

        private static string ClassOf(BrainBehavior child) =>
            gateChildClasses.TryGetValue(child.Name, out var name)
                ? name
                : throw new InvalidDataException($"Unobserved gate child {child.Name}");
    }
}
