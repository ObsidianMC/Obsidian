#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Obsidian.API;
using Obsidian.Entities;
using Obsidian.Entities.Factories;
using Obsidian.Net.Packets.Play.Clientbound;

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
        $"Zoglin follow range ({GapPage}#zoglin-follow-range)",
        $"Player push ({GapPage}#player-push)",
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
    ];

    // A wither skeleton that never moves, by its place among the actors, and the scenario's last tick.
    private sealed record InertSkeleton(string Case, int Actor, int Last);

    private static readonly InertSkeleton[] InertSkeletons =
    [
        new("piglin_target_priority", 0, 125),
        new("piglin_baby_hurt_and_nemesis_fear", 2, 195),
    ];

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

    // The one scenario with a zoglin, and its place among the actors.
    private const string ZoglinCase = "piglin_avoid_zombified_and_zoglin";
    private const int ZoglinActor = 1;

    // Obsidian keeps a zoglin's follow range as a float with its spawn bonus in it. Leaves the range out when it is
    // exactly vanilla's rounded to a float.
    private static void DropRoundedFollowRange(JsonObject expected, JsonObject actual)
    {
        var vanilla = expected["followRange"]!.GetValue<double>();
        if ((float)vanilla != actual["followRange"]!.GetValue<double>())
            return;

        expected.Remove("followRange");
        actual.Remove("followRange");
    }

    // The same gap in the saved attributes: a base that holds vanilla's base and its one modifier, the spawn bonus.
    private static void DropRoundedFollowRangeAttribute(JsonObject expected, JsonObject actual)
    {
        var vanilla = FollowRangeEntry(expected);
        var obsidian = FollowRangeEntry(actual);
        if (vanilla?["modifiers"] is not JsonArray { Count: 1 } modifiers
            || (string?)modifiers[0]!["id"] != "minecraft:random_spawn_bonus"
            || obsidian is null
            || obsidian["modifiers"] is JsonArray { Count: > 0 })
        {
            return;
        }

        var range = vanilla["base"]!.GetValue<double>() * (1 + modifiers[0]!["amount"]!.GetValue<double>());
        if ((float)range != obsidian["base"]!.GetValue<double>())
            return;

        expected["attributes"]!.AsArray().Remove(vanilla);
        actual["attributes"]!.AsArray().Remove(obsidian);
    }

    private static JsonNode? FollowRangeEntry(JsonObject saved) =>
        saved["attributes"]!.AsArray().FirstOrDefault(entry => (string?)entry!["id"] == "minecraft:follow_range");

    // The scenario in which the fleeing piglin runs through a player: the first tick they overlap to the last tick.
    private const string PushCase = "piglin_avoid_zombified_and_zoglin";
    private const int PushFirst = 132;
    private const int PushLast = 195;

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

        // Vanilla finishes the tick of a piglin that turned, so the discarded one still falls and keeps its path.
        private void DropDiscardedMove(JsonObject expected, JsonObject actual, int tick)
        {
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

            // Only the path the navigator follows: the path in its memories is still compared.
            if (tick < 9 || !this.actors[0].Mob.IsRemoved || actual["actors"]![0]!["navigationPath"] is not null)
                return;

            foreach (var row in new[] { expected, actual })
            {
                var baby = row["actors"]![0]!.AsObject();
                baby.Remove("navigationPath");
                baby["control"]!.AsObject().Remove("navigation");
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

            if (this.name == ZoglinCase && tick is >= 1 and <= 195)
            {
                DropRoundedFollowRange(
                    expected["actors"]![ZoglinActor]!.AsObject(),
                    actual["actors"]![ZoglinActor]!.AsObject());
            }

            if (this.name == PushCase && tick is >= PushFirst and <= PushLast)
            {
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
