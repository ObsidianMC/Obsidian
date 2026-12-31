#nullable enable

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Obsidian.API;
using Obsidian.API.AI;
using Obsidian.API.Inventory;
using Obsidian.API.Utilities;
using Obsidian.Entities;
using Obsidian.Entities.AI;
using Obsidian.Entities.AI.Brain;
using Obsidian.Utilities;
using Obsidian.WorldData;
using GamePlayer = Obsidian.Entities.Player;
using System.Runtime.CompilerServices;

namespace Obsidian.Tests;

public sealed partial class PiglinBrainReplay
{
    private static JsonObject ObserveMob(Mob mob, GamePlayer player)
    {
        var navigator = mob.NavigationBackend;
        var path = navigator.CurrentPath;
        return new JsonObject
        {
            ["goals"] = Goals(mob.ActionGoals),
            ["targetGoals"] = Goals(mob.TargetGoals),

            // Vanilla's Mob.getTarget hides a target the mob can't attack, such as one that just died, though the brain
            // keeps it until its next check. The brain's own memory is compared as it is.
            ["target"] = mob.Target is ILiving target && CombatBehaviors.CanAttack(mob, target)
                ? target.EntityId
                : null,
            ["navigation"] = new JsonObject
            {
                ["nodes"] = path is null ? null : Nodes(path),
                ["next"] = path is null ? null : navigator.NextNodeIndex,
                ["reached"] = path?.ReachedTarget,
                ["done"] = !navigator.IsNavigating,
                ["target"] = navigator.TargetCell is Vector cell ? Vector((VectorD)cell) : null
            },
            ["move"] = new JsonObject
            {
                ["operation"] = OperationName(mob.MoveControl.CurrentOperation),
                ["wanted"] = mob.MoveControl.WantedPosition is VectorD move ? Vector(move) : null,
                ["speed"] = mob.MoveControl.SpeedModifier
            },
            ["look"] = new JsonObject
            {
                ["wanted"] = mob.LookControl.WantedPosition is VectorD look ? Vector(look) : null,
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
            ["arrows"] = CountArrows((AbstractLevel)mob.Level),
            ["meleePathDelay"] = MeleePathDelay(mob),
            ["stillTimeout"] = mob is HappyGhast ghast ? ghast.StillTimeout : null
        };
    }

    // Vanilla's arrows of every kind, in the box the capture counts them in.
    private static int CountArrows(AbstractLevel level)
    {
        var area = new BoundingBox(new VectorD(-64, 0, -64), new VectorD(64, 128, 64));
        return level.SnapshotEntities()
            .OfType<Arrow>()
            .Count(arrow => MobTerrain.Overlaps(area, arrow.BoundingBox));
    }

    private static JsonValue? MeleePathDelay(Mob mob)
    {
        var goal = mob.ActionGoals.Entries.Select(entry => entry.Goal).OfType<MeleeAttackGoal>().FirstOrDefault();
        return goal is null ? null : JsonValue.Create(goal.PathDelay);
    }

    // The state the capture records of every living entity. A player's row then replaces what only a mob holds.
    private static JsonObject ObserveLiving(Living entity)
    {
        var (swinging, swingAnimation) = Swing(entity);

        var row = new JsonObject
        {
            ["id"] = entity.EntityId,
            ["uuid"] = entity.Uuid.ToString(),
            ["type"] = $"minecraft:{entity.Type.ToString()!.ToSnakeCase()}",
            ["health"] = entity.Health,
            ["swinging"] = swinging,
            ["swingAnimation"] = swingAnimation,
            ["pose"] = entity.Pose.ToString().ToSnakeCase().ToUpperInvariant(),
            ["name"] = entity.CustomName?.Text,
            ["position"] = Vector(entity.Position),
            ["motion"] = Vector(entity.Motion),
            ["effects"] = Effects(entity)
        };

        if (entity is not Mob mob)
            return row;

        var navigator = mob.NavigationBackend;
        row["tickCount"] = mob.AiTick;
        row["maxHealth"] = mob.GetAttributeValueDouble("minecraft:max_health");
        row["absorption"] = mob.AbsorptionHealth;
        row["alive"] = mob.Alive && !mob.IsRemoved;
        row["removed"] = mob.IsRemoved;
        row["hurtTime"] = mob.HurtTime;
        row["damageCooldown"] = mob.HurtCooldown;
        row["equipment"] = Equipment(mob);
        row["persistent"] = mob.PersistenceRequired;
        row["canPickUpLoot"] = mob.CanPickUpLoot;
        row["followRange"] = mob.GetAttributeValueDouble("minecraft:generic.follow_range");

        // What the mob's hits deal, weapon included, as vanilla's attack damage attribute holds it.
        row["attackDamage"] = mob.AttackDamage;
        row["aggressive"] = mob.IsAggressive;
        row["leftHanded"] = mob.MobBitMask.HasFlag(MobBitmask.LeftHanded);
        row["noAi"] = !mob.AiEnabled;
        row["navigationPath"] = NavigationPath(navigator);
        row["navigationSpeed"] = navigator.Speed;
        return row;
    }

    // The start of each piglin's last swing that an action began, before the piglin's own tick.
    private static readonly ConditionalWeakTable<Living, StrongBox<long>> actionSwings = [];

    private static void MarkActionSwing(Living entity)
    {
        if (entity.SwingStart == entity.Level.LevelData.GameTime)
            actionSwings.AddOrUpdate(entity, new StrongBox<long>(entity.SwingStart));
    }

    // The start of each player's last swing that using a block began, which the capture's own use leaves out.
    private static readonly ConditionalWeakTable<Living, StrongBox<long>> useSwings = [];

    private static void MarkUseSwing(Living player) =>
        useSwings.AddOrUpdate(player, new StrongBox<long>(player.SwingStart));

    // Obsidian keeps when a swing began. Vanilla counts it on in each of the entity's ticks (LivingEntity.baseTick), so
    // one that began before the tick is a step further than one that began in it.
    private static (bool Swinging, float Animation) Swing(Living entity)
    {
        if (entity.SwingStart < 0)
            return (false, 0);

        if (useSwings.TryGetValue(entity, out var use) && use.Value == entity.SwingStart)
            return (false, 0);

        var length = entity.SwingDurationTicks;
        var elapsed = entity.Level.LevelData.GameTime - entity.SwingStart;
        if (actionSwings.TryGetValue(entity, out var early) && early.Value == entity.SwingStart)
            elapsed++;

        var swinging = elapsed <= length + 1;
        if (elapsed > length + 2)
            return (swinging, 0);

        return (swinging, Math.Clamp((elapsed - 1) / (float)length, 0, 1));
    }

    private static JsonArray Effects(Living entity) => new([.. entity.ActivePotionEffects
        .Select(effect => (
            Id: $"minecraft:{((PotionEffect)(effect.Key + 1)).ToString().ToSnakeCase()}",
            Duration: effect.Value.CurrentDuration,
            effect.Value.EffectData.Amplifier))
        .OrderBy(effect => effect.Id, StringComparer.Ordinal)
        .Select(effect => (JsonNode)new JsonArray(effect.Id, effect.Duration, effect.Amplifier))]);

    private static JsonObject Equipment(Mob mob)
    {
        var equipment = new JsonObject();
        foreach (var slot in Enum.GetValues<EquipmentSlot>())
        {
            if (Stack(mob.GetEquipment(slot)) is not JsonObject stack)
                continue;

            equipment[SlotName(slot)] = new JsonObject
            {
                ["stack"] = stack,
                ["dropChance"] = mob.GetEquipmentDropChance(slot)
            };
        }

        return equipment;
    }

    private static JsonObject? Stack(ItemStack? stack)
    {
        if (stack is null or { IsAir: true } or { Count: <= 0 })
            return null;

        return PlainNbt(stack.ToNbt())!.AsObject();
    }

    private static JsonArray Nodes(MobPath path) =>
        new([.. path.Nodes.Select(node => (JsonNode)Vector(node.Floor()))]);

    // The path the navigator follows, with vanilla's reading of its cursor: not started before the second node, done
    // past the last.
    private static JsonObject? NavigationPath(Navigator navigator)
    {
        if (navigator.CurrentPath is not MobPath path)
            return null;

        var next = navigator.NextNodeIndex;
        return new JsonObject
        {
            ["nodes"] = Nodes(path),
            ["target"] = navigator.TargetCell is Vector cell ? Vector((VectorD)cell) : null,
            ["canReach"] = path.ReachedTarget,
            ["nextIndex"] = next,
            ["notStarted"] = next <= 0,
            ["done"] = next >= path.Nodes.Count,
            ["previous"] = NodeAt(path, next - 1),
            ["next"] = NodeAt(path, next)
        };
    }

    private static JsonArray? NodeAt(MobPath path, int index) =>
        index >= 0 && index < path.Nodes.Count ? Vector(path.Nodes[index].Floor()) : null;

    // A gate's random and its children, named by their place in the order the brain declared them.
    private static JsonObject ObserveGate(Gate gate)
    {
        var row = new JsonObject
        {
            ["draws"] = Draws(gate.Random),
            ["next"] = gate.Random.Peek(),
        };

        if (gate.Label is null)
            return row;

        var order = gate.Behavior.Children.Select(child => Array.IndexOf(gate.Declared, child)).ToArray();
        var running = order.Where(child => gate.Declared[child].IsRunning);
        row["activity"] = gate.Label;
        row["order"] = new JsonArray([.. order.Select(child => (JsonNode)child)]);
        row["running"] = new JsonArray([.. running.Select(child => (JsonNode)child)]);
        return row;
    }

    // Reads the memories from the mob, so a mob without a brain differs in each field rather than as a whole.
    private static JsonObject ObserveBrain(Mob mob)
    {
        var memories = new JsonObject();
        var store = mob.MemoryStore;
        foreach (var key in Observed)
        {
            memories[key.Identifier] = Memory(store, key);
        }

        if (mob is Piglin || Trackers.All(store.IsRegistered))
        {
            foreach (var key in Trackers)
                memories[key.Identifier] = Memory(store, key);
        }

        var running = mob.Brain?.RunningSlots().Select(slot => $"{slot.Priority}:{slot.Activity.Name}:{slot.Index}");
        var sensors = new JsonObject();
        foreach (var sensor in mob.Brain?.Sensors ?? [])
        {
            sensors[SensorName(sensor)] = sensor.TicksUntilScan;
        }

        return new JsonObject
        {
            // Vanilla gives a mob that runs on goals an empty brain, which idles.
            ["activity"] = mob.Brain is null ? "idle" : mob.Brain.Activity?.Name,
            ["activities"] = mob.Brain is null ? new JsonArray("core", "idle") : Texts(ActiveActivities(mob.Brain)),
            ["running"] = Texts(running ?? []),
            ["memories"] = memories,
            ["sensors"] = sensors
        };
    }

    private static IEnumerable<string> ActiveActivities(MobBrain? brain)
    {
        if (brain is null)
            return [];

        return brain.ActivityOrder()
            .SelectMany(entry => entry.Activities)
            .Distinct()
            .Where(brain.IsActive)
            .Union(brain.Activity is BrainActivity active ? [active] : [])
            .Select(activity => activity.Name)
            .Order(StringComparer.Ordinal);
    }

    // A sensor type not named here shows under its C# name, which no capture holds.
    private static string SensorName(BrainSensor sensor) => sensor switch
    {
        NearestLivingEntitiesSensor => "minecraft:nearest_living_entities",
        NearestPlayersSensor => "minecraft:nearest_players",
        NearestWantedItemSensor => "minecraft:nearest_items",
        HurtBySensor => "minecraft:hurt_by",
        PiglinBruteSensor => "minecraft:piglin_brute_specific_sensor",
        HoglinSensor => "minecraft:hoglin_specific_sensor",
        AdultSensor => "minecraft:nearest_adult",
        PiglinSensor => "minecraft:piglin_specific_sensor",
        _ => sensor.GetType().Name
    };

    // Unregistered is null, registered and empty is "absent", and a value comes with its time to live (null when it
    // never expires).
    private static JsonNode? Memory(MobMemories memories, MemoryKey key)
    {
        if (!memories.IsRegistered(key))
            return null;

        if (memories.Peek(key) is not object value)
            return JsonValue.Create("absent");

        return new JsonObject
        {
            ["value"] = MemoryValue(value),
            ["ttl"] = memories.GetTimeToLive(key)
        };
    }

    // The capture's value forms. A value of another type shows as its C# type, which no capture holds. The visible
    // mobs are read as the raw candidates, which leaves the visibility checks the brain caches unasked.
    private static JsonNode MemoryValue(object value) => value switch
    {
        bool flag => JsonValue.Create(flag),
        MemoryFlag => JsonValue.Create(true),
        Vector block => Vector((VectorD)block),
        int number => JsonValue.Create(number),
        long number => JsonValue.Create(number),
        Guid uuid => JsonValue.Create(uuid.ToString()),
        IEntity entity => JsonValue.Create(entity.EntityId),
        VisibleLivingEntities visible => MemoryValue(visible.Nearby),
        MemoryPath path => PathMemory(path),
        WalkTarget walk => WalkMemory(walk),
        PositionTarget target => Tracker(target),
        GlobalPos position => GlobalPosition(position),
        Obsidian.API.Entities.DamageSource source => JsonValue.Create(source.Type),
        IEnumerable<GlobalPos> positions => new JsonArray([.. positions
            .OrderBy(position => position.Dimension, StringComparer.Ordinal)
            .ThenBy(position => position.Pos.X)
            .ThenBy(position => position.Pos.Y)
            .ThenBy(position => position.Pos.Z)
            .Select(position => (JsonNode)GlobalPosition(position))]),
        IEnumerable values and not string => new JsonArray([.. values.Cast<object>().Select(MemoryValue)]),
        _ => JsonValue.Create(value.GetType().Name)
    };

    // The cursor is read through the memory's own path, which vanilla's memory holds with its cursor.
    private static JsonObject PathMemory(MemoryPath path)
    {
        var next = path.NextNodeIndex;

        return new JsonObject
        {
            ["nodes"] = new JsonArray([.. path.Nodes.Select(node => (JsonNode)Vector((VectorD)node))]),
            ["target"] = Vector((VectorD)path.Target),
            ["canReach"] = path.CanReach,
            ["nextIndex"] = next,
            ["notStarted"] = next <= 0,
            ["done"] = next >= path.Nodes.Count,
            ["previous"] = CellAt(path, next - 1),
            ["next"] = CellAt(path, next)
        };
    }

    private static JsonArray? CellAt(MemoryPath path, int index) =>
        index >= 0 && index < path.Nodes.Count ? Vector((VectorD)path.Nodes[index]) : null;

    private static JsonObject WalkMemory(WalkTarget walk)
    {
        var row = Tracker(walk.Target);
        row["speed"] = walk.Speed;
        row["closeEnough"] = walk.CloseEnoughDistance;
        return row;
    }

    private static JsonObject Tracker(PositionTarget target)
    {
        var position = Vector(AnimalBehaviors.PositionOf(target));

        return target switch
        {
            PositionTarget.Entity entity => new JsonObject
            {
                ["kind"] = "entity",
                ["entity"] = entity.Target.EntityId,
                ["trackEyeHeight"] = entity.TrackEyeHeight,
                ["block"] = Vector(entity.Target.Position.Floor()),
                ["position"] = position
            },
            PositionTarget.Block block => new JsonObject
            {
                ["kind"] = "block",
                ["block"] = Vector((VectorD)block.Position),
                ["position"] = position
            },
            PositionTarget.Point point => new JsonObject
            {
                ["kind"] = "block",
                ["block"] = Vector(point.Position.Floor()),
                ["position"] = position,
            },
            _ => new JsonObject
            {
                ["kind"] = target.GetType().Name,
                ["position"] = position
            }
        };
    }

    private static JsonObject GlobalPosition(GlobalPos position) => new()
    {
        ["dimension"] = position.Dimension,
        ["position"] = Vector((VectorD)position.Pos)
    };

    // Vanilla's MoveControl.Operation names for Obsidian's move control operations.
    private static string OperationName(MoveControl.Operation operation) =>
        operation.ToString().ToSnakeCase().ToUpperInvariant();

    private static JsonArray Goals(GoalSelector selector) => Texts(selector.Entries
        .Where(entry => entry.Running)
        .Select(entry => $"{entry.Priority}:{entry.Goal.GetType().Name}"));

    private static JsonObject Sound(string id, float volume, float pitch, long seed) => new()
    {
        ["id"] = id,
        ["volume"] = volume,
        ["pitch"] = pitch,
        ["seed"] = seed
    };

    private static JsonArray Texts(IEnumerable<string> texts) =>
        new([.. texts.Select(text => (JsonNode)JsonValue.Create(text))]);

    private static JsonArray Vector(VectorD position) => new(position.X, position.Y, position.Z);

    private static JsonArray Draws(TickRandom random) =>
        new([.. random.Draws.Select(draw => (JsonNode)new JsonArray(draw.Bits, draw.Value))]);

    private static VectorD ReadVector(JsonElement values) =>
        new(values[0].GetDouble(), values[1].GetDouble(), values[2].GetDouble());

    private static readonly MemoryKey[] Observed =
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
        VanillaMemories.NearestVisibleNemesis,
        VanillaMemories.NearestVisibleZombified,
        VanillaMemories.NearestTargetablePlayerNotWearingGold,
        VanillaMemories.NearestPlayerHoldingWantedItem,
        VanillaMemories.NearestVisibleHuntableHoglin,
        VanillaMemories.NearestVisibleBabyHoglin,
        VanillaMemories.NearbyAdultPiglins,
        VanillaMemories.NearestVisibleAdultPiglins,
        VanillaMemories.VisibleAdultHoglinCount,
        VanillaMemories.VisibleAdultPiglinCount,
        VanillaMemories.AttackTarget,
        VanillaMemories.AttackCoolingDown,
        VanillaMemories.CantReachWalkTargetSince,
        VanillaMemories.AvoidTarget,
        VanillaMemories.InteractionTarget,
        VanillaMemories.AngryAt,
        VanillaMemories.UniversalAnger,
        VanillaMemories.HuntedRecently,
        VanillaMemories.AdmiringItem,
        VanillaMemories.AdmiringDisabled,
        VanillaMemories.RideTarget,
        VanillaMemories.Dancing,
        VanillaMemories.CelebrateLocation,
        VanillaMemories.NearestRepellent,
        VanillaMemories.DoorsToClose,
        VanillaMemories.Home,
    ];

    private static readonly MemoryKey[] Trackers =
        [VanillaMemories.LookTarget, VanillaMemories.WalkTarget, VanillaMemories.Path];

    private static readonly MemoryKey[] CombatMemories =
    [
        VanillaMemories.AttackTarget,
        VanillaMemories.AttackCoolingDown,
        VanillaMemories.AvoidTarget,
        VanillaMemories.AngryAt,
        VanillaMemories.UniversalAnger,
        VanillaMemories.HuntedRecently,
        VanillaMemories.WalkTarget,
    ];

    private static readonly string[] ControlFields =
    [
        "target", "navigation", "move", "look", "jumpRequested", "jumping", "rotation", "bodyYaw", "onGround",
        "controller", "passengers", "ambientTime",
    ];

    private static JsonObject ObserveState(Mob mob)
    {
        var row = ObserveLiving(mob);
        row["baby"] = mob is IAgeable { IsBaby: true };
        row["width"] = mob.Dimension.Width;
        row["height"] = mob.Dimension.Height;
        row["eyeHeight"] = mob.EyeHeight;
        row["movementSpeed"] = mob.GetAttributeValueDouble("minecraft:movement_speed");
        row["syncVelocity"] = mob.VelocityMarked;

        if (mob is Piglin piglin)
        {
            row["armPose"] = PoseText(piglin.ArmPose);
            row["immune"] = piglin.IsImmuneToZombification;
            row["exposure"] = piglin.TimeInOverworld;
            row["cannotHunt"] = piglin.CannotHunt;
        }
        else if (mob is PiglinBrute brute)
        {
            row["armPose"] = PoseText(brute.ArmPose);
            row["immune"] = brute.IsImmuneToZombification;
            row["exposure"] = brute.TimeInOverworld;
        }

        if (mob is Piglin || mob.MemoryStore.IsRegistered(VanillaMemories.AttackTarget))
        {
            var target = mob.MemoryStore.Peek(VanillaMemories.AttackTarget) as IEntity;
            row["attackTargetLineOfSight"] = target is null ? null : JsonValue.Create(mob.CanSee(target));
        }

        return row;
    }

    private static string PoseText(PiglinArmPose pose) => pose.ToString().ToSnakeCase().ToUpperInvariant();

    private static string SlotName(EquipmentSlot slot) => slot switch
    {
        EquipmentSlot.Helmet => "head",
        EquipmentSlot.Chestplate => "chest",
        EquipmentSlot.Leggings => "legs",
        EquipmentSlot.Boots => "feet",
        _ => slot.ToString().ToLowerInvariant()
    };

    private sealed partial class ScenarioRun
    {
        private JsonArray ObserveCombatMemories() => new([.. this.actors.Prepend(this.lead)
            .Where(actor => actor.Mob is Piglin or PiglinBrute)
            .Select(actor => ObserveCombatMemories(actor.Mob))]);

        private static JsonObject ObserveCombatMemories(Mob mob)
        {
            var row = new JsonObject { ["id"] = mob.EntityId };
            foreach (var key in CombatMemories)
            {
                var name = key.Identifier["minecraft:".Length..];
                row[name] = Memory(mob.MemoryStore, key);
            }

            // The snapshots between the mobs' ticks write a walk target short, as its place, speed and reach.
            if (mob.MemoryStore.TryGet(VanillaMemories.WalkTarget, out var walk))
            {
                var place = Vector(AnimalBehaviors.PositionOf(walk.Target));
                place.Add(walk.Speed);
                place.Add(walk.CloseEnoughDistance);
                row["walk_target"]!["value"] = place;
            }

            return row;
        }

        private JsonObject ObserveActor(SeededActor actor)
        {
            var row = ObserveState(actor.Mob);
            var motion = ObserveMob(actor.Mob, this.Player);
            row["control"] = new JsonObject(ControlFields.Select(name =>
                new KeyValuePair<string, JsonNode?>(name, motion[name]?.DeepClone())));
            row["brain"] = ObserveBrain(actor.Mob);
            this.AddHuntActorState(row, actor.Mob);
            AddRandom(row, actor.Random);
            row["gates"] = new JsonArray([.. actor.OwnGates.Select(ObserveGate)]);
            return row;
        }

        private JsonObject ObservePlayer(SeededPlayer participant)
        {
            var player = participant.Player;
            var row = ObserveLiving(player);
            // The replay registers players but advances only their declared cooldown step.
            row["tickCount"] = 0;
            row["absorption"] = player.Absorption;
            row["maxHealth"] = player.MaxHealth;
            row["alive"] = player.Alive;
            row["removed"] = !this.world.Players.ContainsKey(player.Uuid);
            row["hurtTime"] = (int)player.HurtTime;
            row["damageCooldown"] = player.DamageCooldown;

            row["mode"] = player.GameMode.ToString().ToLowerInvariant();
            row["equipment"] = PlayerEquipment(player);
            AddRandom(row, participant.Random);

            return row;
        }

        // The player's occupied slots: the armour slots of the inventory menu (5 to 8, from the head down) and hands.
        private static JsonObject PlayerEquipment(GamePlayer player)
        {
            var slots = new (string Name, ItemStack? Item)[]
            {
                ("mainhand", player.GetHeldItem()),
                ("offhand", player.GetOffHandItem()),
                ("head", player.Inventory.GetItem(5)),
                ("chest", player.Inventory.GetItem(6)),
                ("legs", player.Inventory.GetItem(7)),
                ("feet", player.Inventory.GetItem(8)),
            };

            var equipment = new JsonObject();
            foreach (var (name, item) in slots)
            {
                if (Stack(item) is JsonObject stack)
                    equipment[name] = new JsonObject { ["stack"] = WithoutArmorMarker(stack) };
            }

            return equipment;
        }

        // EquipPlayer takes the modifiers off what a player wears, which is the replay's doing and not a difference.
        private static JsonObject WithoutArmorMarker(JsonObject stack)
        {
            if (stack["components"] is JsonObject components && components.Remove("!minecraft:attribute_modifiers")
                && components.Count == 0)
            {
                stack.Remove("components");
            }

            return stack;
        }
    }

    private static void AddRandom(JsonObject row, TickRandom random)
    {
        row["actionDraws"] = random.ActionEnd;
        row["nextRandom"] = random.Peek();
        row["randomDraws"] = Draws(random);
    }
}
