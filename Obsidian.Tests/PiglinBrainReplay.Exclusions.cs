#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Obsidian.API;
using Obsidian.API.Inventory;
using Obsidian.Entities;
using Obsidian.Entities.Factories;
using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.Tests.Fakes;
using Xunit;

namespace Obsidian.Tests;

public sealed partial class PiglinBrainReplay
{
    private const string GapPage = "docs/known-gaps/piglins.md";

    private static readonly string[] Exclusions =
    [
        $"Inert wither skeleton navigation speed ({GapPage}#inert-wither-skeleton-navigation-speed)",
        $"Discarded piglin's last move ({GapPage}#discarded-piglins-last-move)",
        $"Player cooldown tail ({GapPage}#player-cooldown-tail)",
        $"Step sounds ({GapPage}#step-sounds)",
        $"Sound address ({GapPage}#sound-address)",
        $"Sound range ({GapPage}#sound-range)",
        $"Saved default attributes ({GapPage}#saved-default-attributes)",
        $"Player push ({GapPage}#player-push)",
        $"Worn armor marker ({GapPage}#worn-armor-marker)",
        $"Gear at a reload ({GapPage}#gear-at-a-reload)",
        $"Early swings ({GapPage}#early-swings)",
        $"Loose item packets ({GapPage}#loose-item-packets)",
        $"Item removal reason ({GapPage}#item-removal-reason)",
        $"Entity tick order ({GapPage}#entity-tick-order)",
        $"Passenger packets, one tick early ({GapPage}#passenger-packets)",
        $"Unseen hoglin ({GapPage}#unseen-hoglin)",
    ];

    private sealed record CooldownWindow(string Case, int Player, int First, int Last);

    private static readonly CooldownWindow[] CooldownWindows =
    [
        new("piglin_retaliation_and_alerts", 0, 26, 45),
        new("piglin_retaliation_and_alerts", 0, 47, 85),
        new("piglin_retaliation_and_alerts", 1, 107, 110),
        new("piglin_universal_anger", 1, 16, 75),
        new("piglin_sword_chase_and_melee", 0, 57, 105),
        new("piglin_target_loss_and_death", 0, 14, 115),
        new("piglin_target_loss_and_death", 1, 32, 115),
        new("piglin_avoid_zombified_and_zoglin", 0, 50, 69),
        new("piglin_avoid_zombified_and_zoglin", 0, 109, 128),
        new("piglin_hoglin_outnumbered_retreat", 0, 34, 115),
        new("piglin_crossbow_interruption_and_recovery", 0, 120, 139),
        new("piglin_golden_spear", 0, 60, 79),
        new("piglin_golden_spear", 0, 126, 145),
        new("piglin_golden_spear", 0, 185, 204),
        new("piglin_golden_spear", 0, 251, 270),
        new("piglin_golden_spear", 0, 310, 329),
        new("piglin_golden_spear", 0, 356, 375),
        new("piglin_golden_spear", 0, 406, 425),
        new("piglin_guarded_block_break", 0, 52, 70),
        new("piglin_guarded_container_kinds", 0, 86, 105),
        new("piglin_guarded_container_kinds", 0, 110, 121),
    ];

    // A wither skeleton that never moves, by its place among the actors, and the scenario's last tick.
    private sealed record InertSkeleton(string Case, int Actor, int Last);

    private static readonly InertSkeleton[] InertSkeletons =
    [
        new("piglin_target_priority", 0, 125),
        new("piglin_baby_hurt_and_nemesis_fear", 2, 195),
        new("piglin_kill_wither_skeleton", 0, 105),
    ];

    // A hoglin the hunt killed, by its place among the actors, and the tick it's removed in.
    private sealed record RemovedHoglin(string Case, int Actor, int First);

    private static readonly RemovedHoglin[] RemovedHoglins =
    [
        new("piglin_hunt_celebrate", 0, 66),
        new("piglin_hunt_dance", 0, 94),
    ];

    // A hoglin that starts out of the capture's player's sight and is then put next to them. The capture sends what
    // changes about its mobs but doesn't run vanilla's check of who sees them, so the player never hears of this one.
    // The packets are those Obsidian sends about it, each with its tick.
    private static class UnseenHoglin
    {
        public const string Case = "piglin_baby_ride_lost_mount";
        public const int Actor = 1;
        public static readonly string[] Packets =
        [
            "115 passengers [2000]",
            "155 event 3",
            "155 passengers []",
        ];
    }

    // The one tick that has two passenger packets for one vehicle: the baby on the hoglin gets off and the one that rode it
    // takes the seat. Vanilla's tracker sends only the last.
    private static class ReseatedStack
    {
        public const string Case = "piglin_baby_stack";
        public const string Packets = "282 2011 [] [2013]";
    }

    private static void DropIdleNavigationSpeed(JsonObject expected, JsonObject actual)
    {
        if (expected["navigationPath"] is not null || actual["navigationPath"] is not null
            || expected["navigationSpeed"]!.GetValue<double>() != 0
            || actual["navigationSpeed"]!.GetValue<double>() != 1)
        {
            return;
        }

        expected.Remove("navigationSpeed");
        actual.Remove("navigationSpeed");
    }

    // A scenario in which a piglin runs into the first player: the first tick they overlap to the last tick.
    private sealed record PushWindow(string Case, int First, int Last);

    private static readonly PushWindow[] PushWindows =
    [
        new("piglin_avoid_zombified_and_zoglin", 132, 195),
        new("piglin_guarded_container_kinds", 80, 121),
    ];

    // Leaves out the pushed player's sideways motion, which keeps the push after the piglin has passed.
    private static void DropPlayerPush(JsonObject row)
    {
        var motion = row["players"]![0]!["motion"]!.AsArray();
        motion[0] = null;
        motion[2] = null;
    }

    // How far a mob may be from where vanilla placed its sound: what it moves in the rest of the tick.
    private const double SoundOriginMargin = 1;

    private static HashSet<int> StepDraws(JsonObject expected) =>
        [.. expected["soundStepDraws"]!.AsArray().Select(index => index!.GetValue<int>())];

    // Where vanilla's sound stream was before the frame's first mob and after each of them.
    private static int[] StepSoundCursors(JsonObject expected) =>
        [.. expected["actorSteps"]!.AsArray().Select(step => (int?)step!["soundDrawsEnd"] ?? 0)];

    private static bool IsStepSound(string id) => id.EndsWith(".step", StringComparison.Ordinal);

    // Leaves out the step sounds the player heard, and their places in each mob's broadcasts.
    private static void DropStepSounds(JsonObject expected)
    {
        var sounds = expected["sounds"]!.AsArray();
        var origins = expected["soundOrigins"]!.AsArray();
        for (var index = sounds.Count - 1; index >= 0; index--)
        {
            if (!IsStepSound((string)sounds[index]!["id"]!))
                continue;

            sounds.RemoveAt(index);
            origins.RemoveAt(index);
        }

        var broadcasts = expected["broadcastOrder"]!.AsArray();
        for (var index = broadcasts.Count - 1; index >= 0; index--)
        {
            if (!IsStepSound((string)broadcasts[index]!))
                continue;

            broadcasts.RemoveAt(index);
            foreach (var step in expected["actorSteps"]!.AsArray())
            {
                if ((int?)step!["broadcastEnd"] is int end && end > index)
                    step["broadcastEnd"] = end - 1;
            }
        }

        expected.Remove("soundStepDraws");
    }

    private sealed partial class ScenarioRun
    {
        // A reloaded piglin, all it wears and the first packet its spawn can send, until the packet that tells the player
        // of its gear as they start to see it.
        private (int EntityId, JsonObject Gear, int FirstPacket)? pairing;

        private void AwaitPairing(Piglin piglin)
        {
            var gear = new JsonObject();
            foreach (var slot in Enum.GetValues<EquipmentSlot>())
            {
                if (Stack(piglin.GetEquipment(slot)) is JsonObject stack)
                    gear[SlotName(slot)] = stack;
            }

            if (this.ItemTrace && gear.Count > 0)
                this.pairing = (piglin.EntityId, gear, this.seenPackets);
        }

        // Leaves out the one packet that lists exactly that gear, each slot once, after the client was told of the piglin.
        // Any other equipment packet is compared. Called for the packet that's being read.
        private bool TakePairing(int entityId, JsonObject slots)
        {
            if (this.pairing is not var (awaited, gear, first)
                || awaited != entityId
                || !JsonNode.DeepEquals(gear, slots))
            {
                return false;
            }

            var packets = Assert.IsType<TestClient>(this.Player.Client).SentPackets;
            var listed = Assert.IsType<SetEquipmentPacket>(packets[this.seenPackets]).Equipment.Count;
            var isAdded = packets
                .Take(this.seenPackets)
                .Skip(first)
                .Any(packet => Adds(packet, entityId));
            if (listed != gear.Count || !isAdded)
                return false;

            this.pairing = null;
            return true;
        }

        private static bool Adds(IClientboundPacket packet, int entityId) => packet switch
        {
            AddEntityPacket added => added.EntityId == entityId,
            BundledPacket bundle => bundle.Packets.Any(inner => Adds(inner, entityId)),
            _ => false,
        };

        // The passenger packets of the tick that's running, one per vehicle, and the riders each vehicle's last one named.
        private readonly List<(int Vehicle, int[] Riders)> heldRiders = [];
        private readonly Dictionary<int, int[]> sentRiders = [];
        private readonly List<string> extraRiders = [];

        // Obsidian tells clients of riders at once. Vanilla's tracker does at the start of the next level tick, once per
        // vehicle, with the riders it has by then. Each packet is compared in that next tick instead of its own. A second
        // one for a vehicle in one tick, or one that names the riders the last one did, fails the scenario, except
        // ReseatedStack's.
        private void HoldRiders(SetPassengersPacket packet)
        {
            if (this.TakeUnseen(packet.EntityId, $"passengers [{string.Join(',', packet.Passengers)}]"))
                return;

            var earlier = this.heldRiders.FindIndex(held => held.Vehicle == packet.EntityId);
            var isRepeat = packet.Passengers.SequenceEqual(this.sentRiders.GetValueOrDefault(packet.EntityId, []));
            if (earlier >= 0 || isRepeat)
            {
                var tick = this.world.LevelData.GameTime - this.start;
                var first = earlier >= 0 ? $" [{string.Join(',', this.heldRiders[earlier].Riders)}]" : "";
                this.extraRiders.Add($"{tick} {packet.EntityId}{first} [{string.Join(',', packet.Passengers)}]");
            }

            if (earlier >= 0)
                this.heldRiders.RemoveAt(earlier);

            this.heldRiders.Add((packet.EntityId, packet.Passengers));
        }

        private void SendRidersOfLastTick()
        {
            foreach (var (vehicle, riders) in this.heldRiders)
            {
                this.sentRiders[vehicle] = riders;
                this.huntPackets.Add(new JsonObject
                {
                    ["kind"] = "passengers",
                    ["vehicle"] = vehicle,
                    ["passengers"] = new JsonArray([.. riders.Select(id => (JsonNode)id)]),
                });
                this.broadcasts.Add("passengers");
            }

            this.heldRiders.Clear();
        }

        private void FinishRiders()
        {
            string[] extra = this.name == ReseatedStack.Case ? [ReseatedStack.Packets] : [];
            Assert.Equal(extra, this.extraRiders);
            Assert.True(
                this.heldRiders.Count == 0,
                $"{this.name}: riders changed in the last tick, which nothing compares");

            var unseen = this.name == UnseenHoglin.Case ? UnseenHoglin.Packets : [];
            Assert.Equal(unseen, this.unseenPackets);
        }

        // What Obsidian told the player of the hoglin that the capture's player was never told of.
        private readonly List<string> unseenPackets = [];

        private bool TakeUnseen(int entityId, string packet)
        {
            if (this.name != UnseenHoglin.Case || entityId != this.actors[UnseenHoglin.Actor].Mob.EntityId)
                return false;

            this.unseenPackets.Add($"{this.world.LevelData.GameTime - this.start} {packet}");
            return true;
        }

        private void FinishPairing() =>
            Assert.True(this.pairing is null, $"{this.name}: the player wasn't told what the reloaded piglin wears");

        // Vanilla sends a sound to players within 16 blocks, more for a louder one; Obsidian to all who see the mob.
        private bool IsHeardInVanilla(SoundEntityPacket sound)
        {
            var source = this.order.Select(actor => actor.Mob).FirstOrDefault(mob => mob.EntityId == sound.EntityId);
            return source is null || this.IsInHearingRange(source.Position, sound.Volume);
        }

        private bool IsInHearingRange(VectorD from, float volume) =>
            (from - this.Player.Position).Magnitude < 16 * Math.Max(1, volume);

        // Vanilla sends a mob's voice from a place, Obsidian from the mob, so the mob has to be at that place.
        private void MatchSoundAddresses(JsonObject expected, JsonObject actual)
        {
            var origins = expected["soundOrigins"]!.AsArray();
            var sent = actual["soundOrigins"]!.AsArray();
            for (var index = 0; index < Math.Min(origins.Count, sent.Count); index++)
            {
                if (origins[index]!["position"] is not JsonArray at || (int?)sent[index]!["entity"] is not int id)
                    continue;

                var place = new VectorD((double)at[0]!, (double)at[1]!, (double)at[2]!);
                var source = this.order.Select(actor => actor.Mob).FirstOrDefault(mob => mob.EntityId == id);
                if (source is null || (source.Position - place).Magnitude > SoundOriginMargin)
                    continue;

                origins[index]!.AsObject().Remove("position");
                sent[index]!.AsObject().Remove("entity");
            }
        }

        // Obsidian saves every attribute a mob has, vanilla only those something asked for. One vanilla leaves out is
        // dropped here when it is exactly what a new mob of the type saves, so a changed base or a modifier still shows.
        private void DropDefaultAttributes(JsonObject expected, JsonObject actual, Mob mob)
        {
            var defaults = ObserveSpawnNbt(Save(EntitySpawner.CreateMob(this.world, mob.Type)!));
            var untouched = defaults["attributes"]!.AsArray();
            var vanilla = expected["attributes"]!.AsArray();
            var extra = actual["attributes"]!.AsArray()
                .Where(entry => !vanilla.Any(kept => (string?)kept!["id"] == (string?)entry!["id"]))
                .Where(entry => untouched.Any(value => JsonNode.DeepEquals(value, entry)))
                .ToArray();
            foreach (var entry in extra)
                actual["attributes"]!.AsArray().Remove(entry);
        }

        // Vanilla finishes the tick of a piglin that turned, so the discarded one still falls and keeps its path. A
        // killed hoglin keeps its path as it's removed too.
        private void DropDiscardedMove(JsonObject expected, JsonObject actual, int tick)
        {
            foreach (var hoglin in RemovedHoglins)
            {
                if (this.name == hoglin.Case && tick >= hoglin.First)
                    this.DropRemovedPath(expected, actual, hoglin.Actor);
            }

            if (this.name != "piglin_zombification")
                return;

            foreach (var row in new[] { expected, actual })
            {
                if (tick >= 5 && this.lead.Mob.IsRemoved)
                {
                    row.Remove("motion");
                    row["piglin"]!.AsObject().Remove("motion");
                }

                if (tick >= 9 && this.actors[0].Mob.IsRemoved)
                    row["actors"]![0]!.AsObject().Remove("motion");
            }

            if (tick >= 9)
                this.DropRemovedPath(expected, actual, 0);
        }

        // The navigator's path and controls are cleared together. The path in the brain's memories is still compared.
        private void DropRemovedPath(JsonObject expected, JsonObject actual, int actor)
        {
            if (!this.actors[actor].Mob.IsRemoved || actual["actors"]![actor]!["navigationPath"] is not null)
                return;

            foreach (var row in new[] { expected, actual })
            {
                var removed = row["actors"]![actor]!.AsObject();
                removed.Remove("navigationPath");
                removed["control"]!.AsObject().Remove("navigation");
            }
        }

        private void ApplyFrameExclusions(int tick, JsonObject expected, JsonObject actual)
        {
            DropStepSounds(expected);
            this.MatchSoundAddresses(expected, actual);
            foreach (var skeleton in InertSkeletons)
            {
                if (this.name != skeleton.Case || tick < 1 || tick > skeleton.Last)
                    continue;

                var vanilla = expected["actors"]![skeleton.Actor]!.AsObject();
                var obsidian = actual["actors"]![skeleton.Actor]!.AsObject();
                DropIdleNavigationSpeed(vanilla, obsidian);
            }

            foreach (var window in PushWindows)
            {
                if (this.name != window.Case || tick < window.First || tick > window.Last)
                    continue;

                DropPlayerPush(expected);
                DropPlayerPush(actual);
            }

            this.DropDiscardedMove(expected, actual, tick);

            foreach (var window in CooldownWindows)
            {
                if (this.name != window.Case || tick < window.First || tick > window.Last)
                    continue;

                var player = expected["players"]![window.Player]!;
                player["damageCooldown"] = Math.Max(0, player["damageCooldown"]!.GetValue<int>() - 10);
            }
        }
    }
}
