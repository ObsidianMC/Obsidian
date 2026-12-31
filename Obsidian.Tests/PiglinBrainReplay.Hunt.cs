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
using Obsidian.API.Inventory;
using Obsidian.Entities;
using Obsidian.Entities.AI.Brain;
using Obsidian.Net;
using Obsidian.Net.Packets;
using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.Net.Packets.Play.Serverbound;
using Obsidian.WorldData;
using Obsidian.Utilities;
using Xunit;
using Xunit.Sdk;
using GamePlayer = Obsidian.Entities.Player;

namespace Obsidian.Tests;

public sealed partial class PiglinBrainReplay
{
    private static readonly Fixture HuntFixture = new("piglin_hunt_ticks.json",
    [
        "piglin_hunt_start",
        "piglin_hunt_blocked",
        "piglin_hunt_celebrate",
        "piglin_hunt_dance",
        "piglin_kill_wither_skeleton",
        "piglin_baby_ride_and_hurt",
        "piglin_baby_ride_lost_mount",
        "piglin_baby_stack",
        "piglin_guarded_block_break",
        "piglin_guarded_block_universal_anger",
        "piglin_guarded_container_sight",
        "piglin_guarded_container_kinds",
    ]);

    // The gate a riding piglin looks around with. The capture shows it under huntMobs, not among a mob's gates.
    private const string RideGateLabel = "ride:12";

    // The synced data index of a piglin's dancing flag.
    private const int DancingIndex = 19;

    // A hoglin's memories, in the list hoglin_ticks.json has.
    private static readonly MemoryKey[] HoglinMemories =
    [
        VanillaMemories.Mobs,
        VanillaMemories.VisibleMobs,
        VanillaMemories.NearestPlayers,
        VanillaMemories.NearestVisiblePlayer,
        VanillaMemories.NearestVisibleTargetablePlayer,
        VanillaMemories.NearestVisibleTargetablePlayers,
        VanillaMemories.NearestVisibleAdult,
        VanillaMemories.NearestVisibleAdultPiglin,
        VanillaMemories.NearestVisibleAdultHoglins,
        VanillaMemories.VisibleAdultPiglinCount,
        VanillaMemories.VisibleAdultHoglinCount,
        VanillaMemories.AttackTarget,
        VanillaMemories.AttackCoolingDown,
        VanillaMemories.CantReachWalkTargetSince,
        VanillaMemories.Pacified,
        VanillaMemories.AvoidTarget,
        VanillaMemories.BreedTarget,
        VanillaMemories.IsPanicking,
        VanillaMemories.HuntedRecently,
        VanillaMemories.HurtBy,
        VanillaMemories.HurtByEntity,
        VanillaMemories.NearestRepellent,
        VanillaMemories.LookTarget,
        VanillaMemories.WalkTarget,
        VanillaMemories.Path,
    ];

    private static readonly MemoryKey[] PiglinHuntMemories =
        [VanillaMemories.CelebrateLocation, VanillaMemories.Dancing, VanillaMemories.RideTarget];

    private static readonly MemoryKey[] HoglinHuntMemories =
        [VanillaMemories.AttackTarget, VanillaMemories.AvoidTarget];

    /// <summary>
    /// The parts of a hunt Obsidian has nothing to read for. Whoever adds one makes its member here read (or set) the
    /// real state, and its marker below goes away by itself.
    /// </summary>
    private static class HuntSeams
    {
        /// <summary>The ticks left before the entity may board again after getting off, or null without such a wait.</summary>
        public static int? BoardingCooldown(Entity entity) => entity.BoardingCooldown;

        /// <summary>The ticks left until the baby looks for a hoglin to ride, or null without such a ticker.</summary>
        public static int? RideTicker(Piglin piglin) => piglin.RideTicker;

        public static void SetRideTicker(Piglin piglin, int ticks) => piglin.RideTicker = ticks;
    }

    /// <summary>
    /// A field Obsidian has no state for. It shows as <paramref name="Marker"/>, which no capture holds. Until vanilla's
    /// own value first leaves its resting state there is nothing Obsidian could have done differently, so the field is
    /// left out up to there, and the replay prints that it was.
    /// </summary>
    private sealed record UnreadField(string Name, string Marker, Func<JsonNode, bool> AtRest);

    private static readonly UnreadField[] UnreadFields =
    [
        new("boardingCooldown", "no boarding cooldown", IsZero),
        new("rideTicker", "no ride ticker", IsZero),
        new("rideGate", "no ride gate", IsUnusedGate),
    ];

    private static bool IsZero(JsonNode value) => value.GetValue<int>() == 0;

    private static bool IsUnusedGate(JsonNode gate)
    {
        var order = gate["order"]!.AsArray().Select(child => child!.GetValue<int>()).ToArray();
        return gate["draws"]!.AsArray().Count == 0
            && gate["running"]!.AsArray().Count == 0
            && order.SequenceEqual(Enumerable.Range(0, order.Length));
    }

    // In a hunt a step's memories are null when they are the same as after the step before it.
    private static void ExpandRepeatedSteps(JsonObject frame)
    {
        var steps = frame["actorSteps"]!.AsArray();
        for (var index = 1; index < steps.Count; index++)
        {
            foreach (var field in new[] { "combatMemories", "hunt" })
                steps[index]![field] ??= steps[index - 1]![field]!.DeepClone();
        }
    }

    // The dancing flag as a client reads it. A piglin's own flags end its metadata, each an index, a type and a value,
    // before the closing byte.
    private static bool SyncedDancing(Piglin piglin)
    {
        using var buffer = new NetworkBuffer();
        new SetEntityDataPacket { EntityId = piglin.EntityId, Entity = piglin }.Serialize(buffer);
        var data = buffer.AsSpan(0, buffer.Size);
        Assert.Equal(DancingIndex, data[^4]);
        return data[^2] != 0;
    }

    private static JsonObject ObserveHoglin(Hoglin hoglin) => new()
    {
        ["attackKnockback"] = hoglin.GetAttributeValueDouble("minecraft:generic.attack_knockback"),
        ["knockbackResistance"] = hoglin.GetAttributeValueDouble("minecraft:generic.knockback_resistance"),
        ["lastHurt"] = hoglin.LastHurtAmount,
        ["deathTime"] = hoglin.DeathTicks,
        ["age"] = hoglin.Age,
        ["forcedAge"] = hoglin.ForcedAge,
        ["ageLocked"] = hoglin.AgeLocked,
        ["love"] = hoglin.LoveTicks,
        ["loveCause"] = hoglin.LoveCause is Guid cause ? hoglin.Level.FindEntity(cause)?.EntityId : null,
        ["attackAnimation"] = hoglin.AttackAnimationTicks,
        ["immune"] = hoglin.IsImmuneToZombification,
        ["exposure"] = hoglin.TimeInOverworld,
        ["cannotBeHunted"] = hoglin.CannotBeHunted,
        ["canBeHunted"] = hoglin.CanBeHunted,
    };

    private static T FromBytes<T>(T packet, Action<NetworkBuffer> write) where T : IServerboundPacket
    {
        using var writer = new NetworkBuffer();
        write(writer);

        using var reader = new NetworkBuffer(writer.AsSpan(0, writer.Size).ToArray());
        packet.Populate(reader);
        return packet;
    }

    private sealed partial class ScenarioRun
    {
        private readonly List<BarterStream> lootTables = [];
        private readonly Dictionary<int, bool> sentDancing = [];
        private readonly SortedSet<string> unreadMarkers = new(StringComparer.Ordinal);
        private readonly List<(JsonObject Row, TickRandom Random)> danceRandoms = [];
        private JsonArray danceRolls = [];
        private bool ranEntityActions;
        private JsonArray huntPackets = [];
        private JsonArray tickedRiders = [];
        private JsonArray? huntAfterActions;

        private bool HuntTrace { get; } = input.TryGetProperty("huntTrace", out var trace) && trace.GetBoolean();

        /// <summary>What the scenario's result says nothing about, for printing next to it.</summary>
        public IEnumerable<string> Notes => this.unreadMarkers.Select(marker =>
            $"{marker} in Obsidian: left out while vanilla's is at rest");

        // The tables share the barter table's random sequences, so they have to come from the same world seed.
        private void PrepareHuntReplay()
        {
            if (!this.HuntTrace)
                return;

            var seed = input.GetProperty("lootSeed").GetInt64();
            Assert.Equal(input.GetProperty("barterSeed").GetInt64(), seed);

            var states = new JsonObject();
            foreach (var table in input.GetProperty("lootTables").EnumerateArray())
            {
                var stream = new BarterStream(this.world, table.GetString()!, seed);
                this.lootTables.Add(stream);
                states[stream.Sequence] = stream.State;
            }

            foreach (var piglin in this.order.Select(actor => actor.Mob).OfType<Piglin>())
                piglin.CreateDanceRandom = gameTime => this.DanceRandom(piglin, gameTime);

            this.barter!.SharesLevelWith = this.lootTables;
            this.Report.Compare(0, "lootSequences", ReadNode(input, "lootSequences"), states);
        }

        private void StartHuntFrame()
        {
            this.danceRandoms.Clear();
            this.danceRolls = [];
            this.ranEntityActions = false;
            this.huntPackets = [];
            this.tickedRiders = [];
            this.huntAfterActions = null;
        }

        /// <summary>
        /// The random a piglin's roll to dance draws from. Vanilla makes a new one from the level's game time for each
        /// roll. <see cref="PrepareHuntReplay"/> sets each piglin's hook to this, and every roll shows up in the frame.
        /// </summary>
        private TickRandom DanceRandom(Mob piglin, long gameTime)
        {
            var random = new TickRandom(gameTime);
            var row = new JsonObject
            {
                ["piglin"] = piglin.EntityId,
                ["gameTime"] = gameTime,
            };

            this.danceRandoms.Add((row, random));
            this.danceRolls.Add(row);
            return random;
        }

        private async Task ApplyHuntActionAsync(int tick, string? kind, JsonElement action, JsonArray results)
        {
            switch (kind)
            {
                case "piglin_hunt_cooldown":
                    this.SetHuntCooldown(action);
                    break;
                case "piglin_ride_ticker":
                    HuntSeams.SetRideTicker(this.ActionPiglin(action), action.GetProperty("value").GetInt32());
                    break;
                case "hoglin_cannot_be_hunted":
                    var hoglin = Assert.IsType<Hoglin>(this.Recipient(action));
                    hoglin.CannotBeHunted = action.GetProperty("value").GetBoolean();
                    break;

                case "block_break":
                    results.Add(await this.BreakBlockAsync(action));
                    break;
                case "block_use":
                    results.Add(await this.UseBlockAsync(action));
                    break;

                case "container_close":
                    await this.CloseContainerAsync(this.RecipientPlayer(action));
                    break;
                default:
                    throw new InvalidDataException($"Unknown piglin replay action '{kind}' at tick {tick}");
            }
        }

        private void SetHuntCooldown(JsonElement action)
        {
            var memories = this.Recipient(action).MemoryStore;
            var ticks = action.GetProperty("ticks").GetInt32();
            if (ticks == 0)
                memories.Erase(VanillaMemories.HuntedRecently);
            else
                memories.Set(VanillaMemories.HuntedRecently, true, ticks);
        }

        // A survival player's client reports the end of its digging, a creative one's only the start.
        // Vanilla's piglins mind a broken or opened block at once. Obsidian's do when the level next runs its queued
        // entity actions, which comes in the same tick and before the entities.
        private async Task<JsonObject> BreakBlockAsync(JsonElement action)
        {
            var player = this.RecipientPlayer(action);
            var position = ReadBlock(action.GetProperty("position"));
            var result = this.BlockResult("blockBreak", player, position);

            var status = player.GameMode == GameMode.Creative
                ? PlayerActionStatus.StartedDigging
                : PlayerActionStatus.FinishedDigging;

            var packet = FromBytes(new PlayerActionPacket(), writer =>
            {
                writer.WriteVarInt((int)status);
                writer.WritePosition(position);
                writer.WriteByte((byte)BlockFace.Up);
                writer.WriteVarInt(1);
            });

            // The replay's client has no chunks. It's told of the drop only with the block's own.
            var (chunkX, chunkZ) = ((VectorD)position).ToChunkCoord();
            var chunk = NumericsHelper.IntsToLong(chunkX, chunkZ);
            this.Player.LoadedChunks.Add(chunk);

            await packet.HandleAsync(context.Server, player);
            await this.world.RunQueuedEntityActionsAsync();
            this.Player.LoadedChunks.TryRemove(chunk);

            result["broken"] = this.BlockState(position) != (string)result["stateBefore"]!;
            this.FinishBlockResult(result, position);
            return result;
        }

        private async Task<JsonObject> UseBlockAsync(JsonElement action)
        {
            var player = this.RecipientPlayer(action);
            var position = ReadBlock(action.GetProperty("position"));
            var result = this.BlockResult("blockUse", player, position);

            var packet = FromBytes(new UseItemOnPacket(), writer =>
            {
                writer.WriteVarInt((int)InteractionHand.MainHand);
                writer.WritePosition(position);
                writer.WriteVarInt((int)BlockFace.Up);
                writer.WriteAbsoluteFloatPositionF(new VectorF(0.5f, 0.5f, 0.5f));
                writer.WriteBoolean(false);
                writer.WriteBoolean(false);
                writer.WriteVarInt(1);
            });

            // The capture uses the block below vanilla's packet listener, which is what shows the arm swinging.
            var swing = player.SwingStart;
            var used = await packet.UseAsync(context.Server, player);
            if (player.SwingStart != swing)
                MarkUseSwing(player);

            await this.world.RunQueuedEntityActionsAsync();
            await this.MoveContainerLidsAsync();

            result["consumed"] = used?.ConsumesAction() ?? false;
            result["menuOpen"] = player.OpenedContainer is not null;
            this.FinishBlockResult(result, position);
            return result;
        }

        private JsonObject BlockResult(string kind, GamePlayer player, Vector position) => new()
        {
            ["kind"] = kind,
            ["player"] = player.EntityId,
            ["position"] = Vector((VectorD)position),
            ["stateBefore"] = this.BlockState(position),
        };

        private void FinishBlockResult(JsonObject result, Vector position)
        {
            this.ObservePackets();
            result["stateAfter"] = this.BlockState(position);
            result["combatMemories"] = this.ObserveCombatMemories();
        }

        private async Task CloseContainerAsync(GamePlayer player)
        {
            var id = player.OpenedContainer is null ? 0 : player.CurrentContainerId;
            var packet = FromBytes(new Net.Packets.Play.Serverbound.ContainerClosePacket(), writer =>
                writer.WriteVarInt(id));
            await packet.HandleAsync(context.Server, player);
            Assert.Null(player.OpenedContainer);
            await this.MoveContainerLidsAsync();
        }

        // Vanilla opens and closes a container's lid with its menu. Obsidian's level does it in its next block event
        // phase, which comes in the same tick and before the entities.
        private ValueTask MoveContainerLidsAsync() => this.world.ProcessBlockEventsAsync();

        private bool TicksWithVehicle(Entity entity) => this.HuntTrace && this.world.TicksWithVehicle(entity);

        // The level ticks riders right after what they ride. The tick order names those that rode before the tick began.
        private async Task TickWithRidersAsync(Entity entity)
        {
            // The level runs what the last tick queued before any entity ticks.
            if (!this.ranEntityActions)
            {
                this.ranEntityActions = true;
                this.SendRidersOfLastTick();
                await this.world.RunQueuedEntityActionsAsync();
            }

            var riders = Riders(entity)
                .OfType<Mob>()
                .Select(rider => (Mob: rider, Ticks: rider.AiTick))
                .ToArray();
            try
            {
                await this.world.TickWithRidersAsync(entity);
            }
            catch (Exception error) when (error is not (InvalidDataException or XunitException))
            {
                this.tickFailure ??= $"{entity.EntityId} {error.GetType().Name}: {error.Message}";
            }

            this.tickedRiders = [];
            foreach (var (rider, _) in riders.Where(rider => rider.Mob.AiTick != rider.Ticks))
            {
                this.nativeTickOrder.Add(rider.EntityId);
                this.tickedRiders.Add(rider.EntityId);
            }
        }

        private static IEnumerable<Entity> Riders(Entity vehicle) =>
            vehicle.Passengers.SelectMany(passenger => Riders(passenger).Prepend(passenger));

        private void ObserveHuntPacket(object packet)
        {
            JsonObject row;
            switch (packet)
            {
                case SetPassengersPacket riding:
                    this.HoldRiders(riding);
                    return;

                // Vanilla sends the flag when it changes. Obsidian sends all of a mob's data each time any of it
                // changes, so only a packet that gives the client a new value counts.
                case SetEntityDataPacket { Entity: Piglin piglin }:
                    var dancing = SyncedDancing(piglin);
                    if (dancing == this.sentDancing.GetValueOrDefault(piglin.EntityId))
                        return;

                    this.sentDancing[piglin.EntityId] = dancing;
                    row = new JsonObject
                    {
                        ["kind"] = "dancing",
                        ["entity"] = piglin.EntityId,
                        ["index"] = DancingIndex,
                        ["value"] = dancing,
                    };

                    break;
                default:
                    return;
            }

            this.huntPackets.Add(row);
            this.broadcasts.Add((string)row["kind"]!);
        }

        private void AddHuntStep(JsonObject step, bool first = false)
        {
            if (!this.HuntTrace)
                return;

            step["hunt"] = this.ObserveHuntMemories();
            if (first)
                return;

            // The frame has the gates, so a hunt's steps leave them out.
            step["riders"] = this.tickedRiders;
            step["leadStream"]!.AsObject().Remove("gates");
            foreach (var stream in step["actorStreams"]!.AsArray())
                stream!.AsObject().Remove("gates");
        }

        private JsonArray ObserveHuntMemories() => new([.. this.actors.Prepend(this.lead)
            .Select(actor => ObserveHuntMemories(actor.Mob))]);

        private static JsonObject ObserveHuntMemories(Mob mob)
        {
            var row = new JsonObject
            {
                ["id"] = mob.EntityId,
                ["vehicle"] = mob.Vehicle?.EntityId,
            };

            MemoryKey[] keys = mob switch
            {
                Piglin => PiglinHuntMemories,
                Hoglin => HoglinHuntMemories,
                _ => [],
            };

            foreach (var key in keys)
                row[key.Identifier] = Memory(mob.MemoryStore, key);

            return row;
        }

        private JsonArray ObserveHuntMobs() => new([.. this.actors.Prepend(this.lead).Select(ObserveHuntMob)]);

        private static JsonObject ObserveHuntMob(SeededActor actor)
        {
            var mob = actor.Mob;
            var row = new JsonObject
            {
                ["id"] = mob.EntityId,
                ["vehicle"] = mob.Vehicle?.EntityId,
                ["passengers"] = new JsonArray([.. mob.Passengers.Select(rider => (JsonNode)rider.EntityId)]),
                ["boardingCooldown"] = HuntSeams.BoardingCooldown(mob),
            };

            if (mob is Piglin piglin)
            {
                row["dancing"] = piglin.Dancing;
                row["rideTicker"] = HuntSeams.RideTicker(piglin);
                row["rideGate"] = actor.RideGate is Gate gate ? ObserveGate(gate) : null;
            }

            foreach (var field in UnreadFields)
            {
                if (row.ContainsKey(field.Name))
                    row[field.Name] ??= field.Marker;
            }

            return row;
        }

        private void AddHuntActorState(JsonObject row, Mob mob)
        {
            if (!this.HuntTrace)
                return;

            this.ReadSteeredMount(row["control"]!.AsObject(), row, mob);
            if (mob is not Hoglin hoglin)
                return;

            var memories = new JsonObject();
            foreach (var key in HoglinMemories)
                memories[key.Identifier] = Memory(hoglin.MemoryStore, key);

            row["brain"]!["memories"] = memories;
            row["hoglin"] = ObserveHoglin(hoglin);
        }

        // Vanilla's Mob.getNavigation and getMoveControl, which the capture reads, are the mount's for a mob that steers
        // one. Obsidian's mob has only its own.
        private void ReadSteeredMount(JsonObject controls, JsonObject state, Mob mob)
        {
            var steered = mob.SteeredMob;
            if (ReferenceEquals(steered, mob))
                return;

            var mountControls = ObserveMob(steered, this.Player);
            foreach (var name in new[] { "navigation", "move" })
                controls[name] = mountControls[name]!.DeepClone();

            var navigator = steered.NavigationBackend;
            state["navigationPath"] = NavigationPath(navigator);
            state["navigationSpeed"] = navigator.Speed;
        }

        private void AddHuntObservations(JsonObject row)
        {
            if (!this.HuntTrace)
                return;

            this.ReadSteeredMount(row, row["piglin"]!.AsObject(), this.lead.Mob);

            foreach (var (roll, random) in this.danceRandoms)
                roll["draws"] = Draws(random);

            row["danceRolls"] = this.danceRolls;
            row["huntPackets"] = this.huntPackets;
            row["huntMobs"] = this.ObserveHuntMobs();
            this.ListFrameDraws(row["huntMobs"]!.AsArray());
            row["huntAfterActions"] = this.huntAfterActions;
            row["lootDraws"] = new JsonObject(this.lootTables.Select(table =>
                new KeyValuePair<string, JsonNode?>(table.Sequence, table.FrameDraws)));
            row["lootStates"] = new JsonObject(this.lootTables.Select(table =>
                new KeyValuePair<string, JsonNode?>(table.Sequence, table.State)));
        }

        // The capture's rows after the actions share each gate's list of draws with the frame, so they end up with all of
        // the frame's. The gate's order, next draw and running behaviours are from after the actions.
        private void ListFrameDraws(JsonArray frameMobs)
        {
            if (this.huntAfterActions is null)
                return;

            foreach (var (acted, final) in this.huntAfterActions.Zip(frameMobs))
            {
                if (acted!["rideGate"] is JsonObject gate && final!["rideGate"] is JsonObject frameGate)
                    gate["draws"] = frameGate["draws"]!.DeepClone();
            }
        }

        // Leaves out what Obsidian has no state for, as long as vanilla's own is at rest.
        private void DropUnreadAtRest(JsonObject expected, JsonObject actual)
        {
            if (!this.HuntTrace)
                return;

            foreach (var name in new[] { "huntAfterActions", "huntMobs" })
            {
                if (expected[name] is not JsonArray vanilla || actual[name] is not JsonArray obsidian)
                    continue;

                foreach (var (left, right) in vanilla.Zip(obsidian))
                    this.DropUnreadAtRest(left!.AsObject(), right!.AsObject(), UnreadFields);
            }
        }

        private void DropUnreadAtRest(JsonObject vanilla, JsonObject obsidian, UnreadField[] fields)
        {
            foreach (var field in fields)
            {
                if (obsidian[field.Name] is not JsonValue value
                    || !value.TryGetValue<string>(out var marker)
                    || marker != field.Marker
                    || !field.AtRest(vanilla[field.Name]!))
                {
                    continue;
                }

                vanilla.Remove(field.Name);
                obsidian.Remove(field.Name);
                this.unreadMarkers.Add(field.Marker);
            }
        }
    }
}
