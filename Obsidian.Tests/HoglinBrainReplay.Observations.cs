#nullable enable

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Obsidian.API;
using Obsidian.API.AI;
using Obsidian.API.Inventory;
using Obsidian.API.Utilities;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.Entities;
using Obsidian.Entities.AI;
using Obsidian.Entities.AI.Brain;
using Obsidian.Nbt;
using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.Registries;
using Obsidian.WorldData;
using Xunit;

namespace Obsidian.Tests;

public sealed partial class HoglinBrainReplay
{
    private static readonly MemoryKey[] ZoglinObserved =
    [
        VanillaMemories.WalkTarget,
        VanillaMemories.LookTarget,
        VanillaMemories.Path,
        VanillaMemories.CantReachWalkTargetSince,
        VanillaMemories.IsPanicking,
        VanillaMemories.HurtBy,
        VanillaMemories.HurtByEntity,
        VanillaMemories.TemptingPlayer,
        VanillaMemories.TemptationCooldownTicks,
        VanillaMemories.GazeCooldownTicks,
        VanillaMemories.BreedTarget,
        VanillaMemories.NearestVisibleAdult,
        VanillaMemories.Mobs,
        VanillaMemories.AttackTarget,
        VanillaMemories.AttackCoolingDown,
    ];

    private static JsonObject ObserveMob(Mob mob, Obsidian.Entities.Player player)
    {
        var navigator = mob.NavigationBackend;
        var path = navigator.CurrentPath;
        return new JsonObject
        {
            ["goals"] = Goals(mob.ActionGoals),
            ["targetGoals"] = Goals(mob.TargetGoals),
            ["target"] = mob.Target?.EntityId,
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
            ["stillTimeout"] = StillTimeout(mob)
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

    // The capture writes null for a mob without a melee goal. The goal keeps its delay private here, so a mob that has
    // one gets a text no capture holds.
    private static JsonNode? MeleePathDelay(Mob mob)
    {
        var hasMeleeGoal = mob.ActionGoals.Entries.Any(entry => entry.Goal is MeleeAttackGoal);
        return hasMeleeGoal ? JsonValue.Create("has a melee goal") : null;
    }

    // The capture writes null for every mob but a happy ghast.
    private static int? StillTimeout(Mob mob) => mob is HappyGhast ghast ? ghast.StillTimeout : null;

    // The state the capture records of every living entity. A player's row then replaces what only a mob holds.
    private static JsonObject ObserveLiving(Living entity)
    {
        var (swinging, swingAnimation) = Swing(entity);
        var row = new JsonObject
        {
            ["id"] = entity.EntityId,
            ["uuid"] = entity.Uuid.ToString(),
            ["type"] = $"minecraft:{entity.Type.ToString().ToSnakeCase()}",
            ["health"] = entity.Health,
            ["swinging"] = swinging,
            ["swingAnimation"] = swingAnimation,
            ["pose"] = PoseName(entity.Pose),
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

    private static JsonObject ObserveActorState(Mob mob)
    {
        if (mob is Hoglin hoglin)
            return ObserveHoglin(hoglin);

        var row = ObserveBody(mob);
        if (mob is Zoglin zoglin)
            row["attackAnimation"] = zoglin.AttackAnimationTicks;

        return row;
    }

    private static JsonObject ObserveBody(Mob mob)
    {
        var row = ObserveLiving(mob);
        row["baby"] = mob is IAgeable { IsBaby: true };
        row["width"] = mob.Dimension.Width;
        row["height"] = mob.Dimension.Height;
        row["eyeHeight"] = mob.EyeHeight;
        row["attackKnockback"] = mob.GetAttributeValueDouble("minecraft:generic.attack_knockback");
        row["knockbackResistance"] = mob.GetAttributeValueDouble("minecraft:generic.knockback_resistance");
        row["lastHurt"] = mob.LastHurtAmount;
        row["syncVelocity"] = mob.VelocityMarked;
        return row;
    }

    private static JsonObject ObserveHoglin(Hoglin hoglin)
    {
        var row = ObserveBody(hoglin);
        row["age"] = hoglin.Age;
        row["forcedAge"] = hoglin.ForcedAge;
        row["ageLocked"] = hoglin.AgeLocked;
        row["love"] = hoglin.LoveTicks;
        row["loveCause"] = LoveCause(hoglin);
        row["attackAnimation"] = hoglin.AttackAnimationTicks;
        row["immune"] = hoglin.IsImmuneToZombification;
        row["exposure"] = hoglin.TimeInOverworld;
        row["cannotBeHunted"] = hoglin.CannotBeHunted;
        row["canBeHunted"] = hoglin.CanBeHunted;
        return row;
    }

    private static JsonObject ObserveActor(SeededActor actor, int actionDraws)
    {
        var row = ObserveActorState(actor.Mob);
        if (actor.Identity is string identity)
            row["uuid"] = identity;

        row["randomDraws"] = Draws(actor.Random);
        row["actionDraws"] = actionDraws;
        row["nextRandom"] = actor.Random.Peek();
        if (actor.Mob is Hoglin hoglin)
        {
            row["brain"] = ObserveBrain(hoglin);
            row["gates"] = new JsonArray([.. actor.Gates
                .Select(gate => (JsonNode)ObserveGate(hoglin.Brain!, gate))]);
        }
        else if (actor.Mob is Zoglin zoglin)
        {
            row["brain"] = ObserveBrain(zoglin);
            row["gates"] = new JsonArray([.. actor.Gates.Select(gate => (JsonNode)new JsonObject
            {
                ["draws"] = Draws(gate.Random),
                ["next"] = gate.Random.Peek()
            })]);
        }

        return row;
    }

    private static JsonObject HerdState(Mob mob)
    {
        var row = new JsonObject
        {
            ["id"] = mob.EntityId,
            ["health"] = mob.Health,
            ["motion"] = Vector(mob.Motion),
            ["syncVelocity"] = mob.VelocityMarked
        };
        if (mob is Hoglin hoglin)
        {
            row["attack"] = Memory(hoglin.MemoryStore, VanillaMemories.AttackTarget);
            row["avoid"] = Memory(hoglin.MemoryStore, VanillaMemories.AvoidTarget);
            row["pacified"] = Memory(hoglin.MemoryStore, VanillaMemories.Pacified);
            row["breed"] = Memory(hoglin.MemoryStore, VanillaMemories.BreedTarget);
        }

        return row;
    }

    private sealed partial class ScenarioRun
    {
        private bool playerTouched;

        // The capture's rows of the zoglin as it's born and of the discarded hoglin after its last move.
        private JsonNode? birth;
        private JsonNode? lastMove;

        // The player tick count exclusion: leaves out vanilla's 0, and nothing else.
        private static void DropPlayerTickCount(JsonObject expected)
        {
            foreach (var row in expected["players"]!.AsArray())
            {
                if (row!["tickCount"]!.GetValue<int>() == 0)
                    row.AsObject().Remove("tickCount");
            }
        }

        private static void DropCooldownTail(JsonObject expected)
        {
            foreach (var row in expected["players"]!.AsArray())
            {
                row!["damageCooldown"] = Math.Max(0, row["damageCooldown"]!.GetValue<int>() - 10);
            }
        }

        // The fields an ordinary piglin's spawn and its goals decide, which the hoglin neither reads nor changes.
        private static readonly string[] PiglinSpawnState =
            ["equipment", "canPickUpLoot", "followRange", "attackDamage", "navigationSpeed"];

        // At the spawn, the age too: the replay then gives the piglin its captured one.
        private static readonly string[] PiglinSpawnAge = ["baby", "width", "height", "eyeHeight"];

        private static readonly string[] PiglinSpawnDraws =
            ["constructionDraws", "nextSpawnRandom", "spawnLevelDrawsEnd", "nextSpawnLevel"];

        private static void DropPiglinSpawn(JsonObject expected, JsonObject actual)
        {
            foreach (var row in (JsonObject[])[expected, actual])
            {
                Remove(row, PiglinSpawnDraws);
                Remove(row["spawnState"]!, [.. PiglinSpawnState, .. PiglinSpawnAge]);
            }
        }

        private void DropPiglinSpawnState(JsonObject expected, JsonObject actual)
        {
            for (var index = 0; index < this.actors.Count; index++)
            {
                if (this.actors[index].Mob is not Piglin)
                    continue;

                Remove(expected["actors"]![index]!, PiglinSpawnState);
                Remove(actual["actors"]![index]!, PiglinSpawnState);
            }
        }

        private void DropUnusedNavigationSpeeds(JsonObject expected, JsonObject actual)
        {
            var recorded = expected["actors"]!.AsArray();
            var count = Math.Min(recorded.Count, this.actors.Count);
            for (var index = 0; index < count; index++)
            {
                DropUnusedNavigationSpeed(recorded[index]!, actual["actors"]![index]!, this.actors[index].Mob);
            }
        }

        private static void DropUnusedNavigationSpeed(JsonNode expected, JsonNode actual, Mob mob)
        {
            var isUnused = mob is Zombie
                && mob.NavigationBackend.CurrentPath is null
                && expected["navigationSpeed"]!.GetValue<double>() == 0
                && mob.NavigationBackend.Speed == 1;
            if (!isUnused)
                return;

            Remove(expected, ["navigationSpeed"]);
            Remove(actual, ["navigationSpeed"]);
        }

        // Leaves out the discarded hoglin's position and motion while vanilla's stays where one more move took it and
        // Obsidian's where its zoglin was born.
        private void DropDiscardedLastMove(JsonObject expected, JsonObject actual)
        {
            if (expected["conversion"]?["state"] is JsonNode born)
            {
                this.birth = born.DeepClone();
                this.lastMove = expected["hoglin"]!.DeepClone();
            }

            if (!this.hoglin.IsRemoved || this.birth is null || this.lastMove is null)
                return;

            var isLastMove = MovesAlike(expected, this.lastMove)
                && MovesAlike(expected["hoglin"]!, this.lastMove)
                && MovesAlike(actual, this.birth)
                && MovesAlike(actual["hoglin"]!, this.birth);
            if (!isLastMove)
                return;

            foreach (var row in (JsonNode[])[expected, expected["hoglin"]!, actual, actual["hoglin"]!])
            {
                Remove(row, ["position", "motion"]);
            }
        }

        private static bool MovesAlike(JsonNode row, JsonNode other) =>
            Numbers(row["position"]!).SequenceEqual(Numbers(other["position"]!))
            && Numbers(row["motion"]!).SequenceEqual(Numbers(other["motion"]!));

        private static IEnumerable<double> Numbers(JsonNode vector) =>
            vector.AsArray().Select(value => value!.GetValue<double>());

        private static void Remove(JsonNode row, string[] fields)
        {
            foreach (var field in fields)
            {
                row.AsObject().Remove(field);
            }
        }

        // A push stays in the unticked player's motion, so the exclusion lasts from the first touch.
        private void DropPushedMotion(JsonObject expected, JsonObject actual)
        {
            this.playerTouched |= this.player.GameMode != GameMode.Spectator
                && this.order.Any(mob => mob.BoundingBox.Intersects(this.player.BoundingBox));
            if (!this.playerTouched)
                return;

            expected["players"]![0]!.AsObject().Remove("motion");
            actual["players"]![0]!.AsObject().Remove("motion");
        }

        private JsonObject ObservePlayer(int actionDraws)
        {
            var row = ObserveLiving(this.player);
            row["absorption"] = this.player.Absorption;
            row["maxHealth"] = this.player.MaxHealth;
            row["alive"] = this.player.Alive;
            row["removed"] = !this.world.Players.ContainsKey(this.player.Uuid);
            row["hurtTime"] = (int)this.player.HurtTime;
            row["damageCooldown"] = this.player.DamageCooldown;
            row["mode"] = this.player.GameMode.ToString().ToLowerInvariant();
            row["equipment"] = this.PlayerEquipment();
            row["randomDraws"] = Draws(this.playerRandom);
            row["actionDraws"] = actionDraws;
            row["nextRandom"] = this.playerRandom.Peek();
            return row;
        }

        // The player's occupied slots: the armour slots of the inventory menu (5 to 8, from the head down) and hands.
        private JsonObject PlayerEquipment()
        {
            var slots = new (string Name, ItemStack? Item)[]
            {
                ("mainhand", this.player.GetHeldItem()),
                ("offhand", this.player.GetOffHandItem()),
                ("head", this.player.Inventory.GetItem(5)),
                ("chest", this.player.Inventory.GetItem(6)),
                ("legs", this.player.Inventory.GetItem(7)),
                ("feet", this.player.Inventory.GetItem(8)),
            };

            var equipment = new JsonObject();
            foreach (var (name, item) in slots)
            {
                if (Stack(item) is JsonObject stack)
                    equipment[name] = new JsonObject { ["stack"] = stack };
            }
            return equipment;
        }

    }

    // The capture's love cause is the player's entity ID, null once the player is gone.
    private static int? LoveCause(Animal animal) =>
        animal.LoveCause is Guid uuid ? animal.Level.FindEntity(uuid)?.EntityId : null;

    // Whether a swing is under way at the end of the tick, and how far it is from 0 to 1. The capture's swings show 0
    // in the tick they start and the next, a step of 1/length per tick after that, and 1 for one tick past the end.
    private static (bool Swinging, float Animation) Swing(Living entity)
    {
        if (entity.SwingStart < 0)
            return (false, 0);

        var length = entity.SwingDurationTicks;
        var elapsed = entity.Level.LevelData.GameTime - entity.SwingStart;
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

            equipment[EquipmentSlotName(slot)] = new JsonObject
            {
                ["stack"] = stack,
                ["dropChance"] = mob.GetEquipmentDropChance(slot)
            };
        }
        return equipment;
    }

    private static string EquipmentSlotName(EquipmentSlot slot) => slot switch
    {
        EquipmentSlot.Helmet => "head",
        EquipmentSlot.Chestplate => "chest",
        EquipmentSlot.Leggings => "legs",
        EquipmentSlot.Boots => "feet",
        _ => slot.ToString().ToLowerInvariant()
    };

    private static JsonObject? Stack(ItemStack? stack)
    {
        if (stack is null or { IsAir: true } or { Count: <= 0 })
            return null;

        return new JsonObject
        {
            ["id"] = stack.Holder.UnlocalizedName,
            ["count"] = stack.Count
        };
    }

    private static string PoseName(Pose pose) => pose.ToString().ToSnakeCase().ToUpperInvariant();

    private static JsonArray Nodes(MobPath path) => new([.. path.Nodes.Select(node => (JsonNode)Vector(node.Floor()))]);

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
    private static JsonObject ObserveGate(MobBrain brain, Gate gate)
    {
        var order = gate.Behavior.Children.Select(child => Array.IndexOf(gate.Declared, child)).ToArray();
        var running = order.Where(child => gate.Declared[child].IsRunning);
        return new JsonObject
        {
            ["draws"] = Draws(gate.Random),
            ["next"] = gate.Random.Peek(),
            ["activity"] = $"{brain.ActivityOf(gate.Behavior)?.Name}:{gate.Behavior.Name}",
            ["order"] = new JsonArray([.. order.Select(child => (JsonNode)child)]),
            ["running"] = new JsonArray([.. running.Select(child => (JsonNode)child)])
        };
    }

    // Reads the memories from the mob, so a mob without a brain differs in each field rather than as a whole.
    private static JsonObject ObserveBrain(Mob mob)
    {
        var memories = new JsonObject();
        var keys = mob is Zoglin ? ZoglinObserved : Observed;
        foreach (var key in keys)
        {
            memories[key.Identifier] = Memory(mob.MemoryStore, key);
        }

        var running = mob.Brain?.RunningSlots().Select(slot => $"{slot.Priority}:{slot.Activity.Name}:{slot.Index}");
        var sensors = new JsonObject();
        foreach (var sensor in mob.Brain?.Sensors ?? [])
        {
            sensors[SensorName(sensor)] = sensor.TicksUntilScan;
        }

        return new JsonObject
        {
            ["activity"] = mob.Brain?.Activity?.Name,
            ["activities"] = Texts(ActiveActivities(mob.Brain)),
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
            .Select(activity => activity.Name)
            .Order(StringComparer.Ordinal);
    }

    // A sensor type not named here shows under its C# name, which no capture holds.
    private static string SensorName(BrainSensor sensor) => sensor switch
    {
        NearestLivingEntitiesSensor => "minecraft:nearest_living_entities",
        NearestPlayersSensor => "minecraft:nearest_players",
        AdultSensor => "minecraft:nearest_adult",
        HoglinSensor => "minecraft:hoglin_specific_sensor",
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
        int number => JsonValue.Create(number),
        long number => JsonValue.Create(number),
        MemoryFlag => JsonValue.Create(true),
        IEntity entity => JsonValue.Create(entity.EntityId),
        VisibleLivingEntities visible => MemoryValue(visible.Nearby),
        MemoryPath path => PathMemory(path),
        WalkTarget walk => WalkMemory(walk),
        PositionTarget target => Tracker(target),
        Vector cell => Vector((VectorD)cell),
        Obsidian.API.Entities.DamageSource source => JsonValue.Create(source.Type),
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
            _ => new JsonObject
            {
                ["kind"] = target.GetType().Name,
                ["position"] = position
            }
        };
    }

    // Vanilla's MoveControl.Operation names for Obsidian's move control operations.
    private static string OperationName(MoveControl.Operation operation) =>
        operation.ToString().ToSnakeCase().ToUpperInvariant();

    private static JsonArray Goals(GoalSelector selector) => Texts(selector.Entries
        .Where(entry => entry.Running)
        .Select(entry => $"{entry.Priority}:{entry.Goal.GetType().Name}"));

    // SoundEvent.getRange: 16 blocks, or 16 times a volume above 1; a player strictly within it hears the sound.
    private static bool IsHeard(SoundEntityPacket sound, Dictionary<int, VectorD> heardFrom, VectorD listener)
    {
        if (!heardFrom.TryGetValue(sound.EntityId, out var from))
            return true;

        var range = sound.Volume > 1 ? 16.0 * sound.Volume : 16.0;
        return (listener - from).MagnitudeSquared() < range * range;
    }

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

    private static JsonArray Draws(TickRandom random, int start = 0) =>
        new([.. random.Draws.Skip(start).Select(draw => (JsonNode)new JsonArray(draw.Bits, draw.Value))]);

    // A block state as vanilla's BlockState.toString writes it. Of the watched blocks only the anchor has a property.
    private static string BlockStateText(IBlock block)
    {
        var name = $"Block{{{block.UnlocalizedName}}}";
        return block.GetProperty("charges") is string charges ? $"{name}[charges={charges}]" : name;
    }

    private static Vector ReadBlock(JsonElement values) =>
        new(values[0].GetInt32(), values[1].GetInt32(), values[2].GetInt32());

    private static VectorD ReadVector(JsonElement values) =>
        new(values[0].GetDouble(), values[1].GetDouble(), values[2].GetDouble());

    // The step sounds exclusion: removes the step sounds the player heard from vanilla's row, and the sound seed draws
    // the capture names as a step sound's, and returns where those draws were in the tick's sound stream, in order.
    private static List<int> DropStepSounds(JsonObject expected)
    {
        var sounds = expected["sounds"]!.AsArray();
        var origins = expected["soundOrigins"]!.AsArray();
        for (var index = sounds.Count - 1; index >= 0; index--)
        {
            if (!IsStepSound(sounds[index]!["id"]!.GetValue<string>()))
                continue;

            sounds.RemoveAt(index);
            origins.RemoveAt(index);
        }

        var broadcast = expected["broadcastOrder"]!.AsArray();
        for (var index = broadcast.Count - 1; index >= 0; index--)
        {
            if (IsStepSound(broadcast[index]!.GetValue<string>()))
                broadcast.RemoveAt(index);
        }

        var draws = expected["soundRandomDraws"]!.AsArray();
        var steps = expected["soundStepDraws"]!.AsArray().Select(index => index!.GetValue<int>()).Order().ToList();
        expected.Remove("soundStepDraws");
        for (var index = steps.Count - 1; index >= 0; index--)
        {
            draws.RemoveAt(steps[index]);
        }
        return steps;
    }

    private static bool IsStepSound(string id) =>
        id.EndsWith(".step", StringComparison.Ordinal)
        || id.EndsWith(".step_sand", StringComparison.Ordinal);

    // The capture's NBT: base64 of the unnamed root compound in binary form.
    private static NbtCompound ParseSaved(string base64) =>
        Assert.IsType<NbtCompound>(NbtReader.ReadTag(Convert.FromBase64String(base64), true, out _));

    // A tag as JSON with each tag's type, so two compare as NBT: compounds by key in any order, lists in order.
    private static JsonNode? TypedNbt(INbtTag? tag)
    {
        if (tag is null)
            return null;

        return new JsonObject
        {
            ["type"] = tag.Type.ToString(),
            ["value"] = NbtValue(tag, TypedNbt)
        };
    }

    // A tag as plain JSON, as the capture parses a saved Brain.
    private static JsonNode? PlainNbt(INbtTag? tag) => tag is null ? null : NbtValue(tag, PlainNbt);

    private static JsonNode? NbtValue(INbtTag tag, Func<INbtTag, JsonNode?> child)
    {
        if (tag is NbtCompound compound)
        {
            var row = new JsonObject();
            foreach (var (name, value) in compound)
            {
                row[name] = child(value);
            }
            return row;
        }

        return tag switch
        {
            NbtList list => new JsonArray([.. list.Select(child)]),
            NbtArray<byte> array => new JsonArray([.. array.GetArray().Select(value => (JsonNode)value)]),
            NbtArray<int> array => new JsonArray([.. array.GetArray().Select(value => (JsonNode)value)]),
            NbtArray<long> array => new JsonArray([.. array.GetArray().Select(value => (JsonNode)value)]),
            NbtTag<bool> value => JsonValue.Create(value.Value ? 1 : 0),
            NbtTag<byte> value => JsonValue.Create(value.Value),
            NbtTag<int> value => JsonValue.Create(value.Value),
            NbtTag<long> value => JsonValue.Create(value.Value),
            NbtTag<string> value => JsonValue.Create(value.Value),
            _ => throw new InvalidDataException($"The replay can't write the tag {tag}")
        };
    }

    private static JsonDocument ReadFixture([CallerFilePath] string source = "")
    {
        var path = Path.Join(Path.GetDirectoryName(source), "Assets", "hoglin_ticks.json");
        return JsonDocument.Parse(File.ReadAllText(path));
    }

    /// <summary>A Java-compatible random that records each draw's bits and value.</summary>
    private sealed class TickRandom(long seed) : LegacyRandomSource(seed)
    {
        public List<(int Bits, int Value)> Draws { get; } = [];

        /// <summary>Runs before each draw, to take draws that come before it.</summary>
        public Action? BeforeDraw { get; set; }

        public override int Next(int bits)
        {
            this.BeforeDraw?.Invoke();
            var value = base.Next(bits);
            this.Draws.Add((bits, value));
            return value;
        }

        public int Peek() => new LegacyRandomSource(this.State ^ 0x5DEECE66DL).NextInt();
    }

    /// <summary>
    /// The level's sound seed random: records each draw, and skips the draws vanilla's step sounds took, at the points
    /// in the tick's stream where vanilla took them.
    /// </summary>
    private sealed class SoundRandom(long seed) : LegacyRandomSource(seed)
    {
        // Where in vanilla's draws of the tick the draws to skip are, and how many draws this tick has taken, skipped
        // ones included.
        private readonly Queue<int> skips = new();
        private int position;

        public List<(int Bits, int Value)> Draws { get; } = [];

        // Starts a tick: clears its draws and sets the draws to skip, by where they were in vanilla's.
        public void StartTick(IEnumerable<int> skipAt)
        {
            this.Draws.Clear();
            this.skips.Clear();
            this.position = 0;
            foreach (var at in skipAt)
            {
                this.skips.Enqueue(at);
            }
        }

        // Skips the draws left at the tick's end, those vanilla drew after Obsidian's last draw.
        public void FinishTick()
        {
            while (this.skips.Count > 0)
            {
                this.Skip();
            }
        }

        public override int Next(int bits)
        {
            while (this.skips.Count > 0 && this.skips.Peek() <= this.position)
            {
                this.Skip();
            }

            var value = base.Next(bits);
            this.position++;
            this.Draws.Add((bits, value));
            return value;
        }

        private void Skip()
        {
            this.skips.Dequeue();
            base.Next(32);
            this.position++;
        }
    }
}
