using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Obsidian.API;
using Obsidian.Entities;

namespace Obsidian.Tests;

public sealed partial class PiglinBruteBrainReplay
{
    // How far a mob can be, as its tick ends, from where vanilla places a sound it made in that tick.
    private const double SoundOriginMargin = 1;

    // Vanilla's entity event for a death.
    private const int DeathEvent = 3;

    // Vanilla plays a mob's voice at its position (a sound packet with coordinates); Obsidian sends a sound that
    // follows the mob. The replay checks that the mob Obsidian names is where vanilla places the sound.
    private static readonly Exclusion SoundAddress = new("mob sounds sent by entity instead of position", GapPage);

    // Vanilla's navigation has no speed until its first path, as the brute's; Obsidian's other mobs start at 1.
    private static readonly Exclusion UnusedNavigationSpeed =
        new("the navigation speed of other mobs that never had a path", GapPage);

    // Vanilla counts a player's damage cooldown from 20 and lets a hit through at 10; Obsidian counts those 10 only.
    private static readonly Exclusion CooldownTail =
        new("the last 10 ticks of a player's damage cooldown, which protect nothing", GapPage);

    // Vanilla's server moves a player a mob touches, too; Obsidian leaves the push to the player's client.
    private static readonly Exclusion PlayerPush = new("the motion of a player a mob has touched", GapPage);

    // Vanilla plays a mob's death sound before it sends the death event; Obsidian sends them the other way around.
    private static readonly Exclusion DeathOrder = new("whether a mob's death sound or event goes first", GapPage);

    private static void DropUnusedNavigationSpeed(JsonNode expected, JsonNode actual, Mob mob)
    {
        var isUnused = mob is not PiglinBrute
            && mob.NavigationBackend.CurrentPath is null
            && expected["navigationSpeed"]!.GetValue<double>() == 0
            && mob.NavigationBackend.Speed == 1;
        if (!isUnused)
            return;

        expected.AsObject().Remove("navigationSpeed");
        actual.AsObject().Remove("navigationSpeed");
    }

    // Vanilla's origins are in the same order as Obsidian's when the sounds match, which their own field compares.
    private static void MatchSoundAddresses(JsonObject expected, JsonObject actual, IReadOnlyList<Mob> mobs)
    {
        var origins = expected["soundOrigins"]!.AsArray();
        var sent = actual["soundOrigins"]!.AsArray();
        for (var index = 0; index < Math.Min(origins.Count, sent.Count); index++)
        {
            if (origins[index]!["position"] is not JsonArray position || sent[index]!["entity"] is not JsonNode id)
                continue;

            var mob = mobs.FirstOrDefault(mob => mob.EntityId == id.GetValue<int>());
            var at = new VectorD(
                position[0]!.GetValue<double>(),
                position[1]!.GetValue<double>(),
                position[2]!.GetValue<double>());
            if (mob is null || (mob.Position - at).Magnitude > SoundOriginMargin)
                continue;

            origins[index]!.AsObject().Remove("position");
            sent[index]!.AsObject().Remove("entity");
        }
    }

    // Puts Obsidian's death event after the death sound that directly follows it.
    private static void MatchDeathOrder(JsonObject actual)
    {
        var order = actual["broadcastOrder"]!.AsArray();
        for (var index = 0; index < order.Count - 1; index++)
        {
            var next = order[index + 1]!.GetValue<string>();
            if (order[index]!.GetValue<string>() != $"event:{DeathEvent}" || !next.EndsWith(".death"))
                continue;

            order.RemoveAt(index);
            order.Insert(index + 1, $"event:{DeathEvent}");
        }
    }

    private static void DropCooldownTail(JsonObject expected)
    {
        foreach (var row in expected["players"]!.AsArray())
        {
            row!["damageCooldown"] = Math.Max(0, row["damageCooldown"]!.GetValue<int>() - 10);
        }
    }

    private sealed partial class ScenarioRun
    {
        private readonly HashSet<int> touchedPlayers = [];

        private void ApplyExclusions(JsonObject expected, JsonObject actual)
        {
            DropPlayerTickCount(expected);
            DropCooldownTail(expected);
            MatchSoundAddresses(expected, actual, this.order);
            MatchDeathOrder(actual);
            this.DropPushedMotion(expected, actual);
            var recordedActors = expected["actors"]!.AsArray();
            var count = Math.Min(recordedActors.Count, this.actors.Count);
            for (var index = 0; index < count; index++)
            {
                var recorded = recordedActors[index]!;
                DropUnusedNavigationSpeed(recorded, actual["actors"]![index]!, this.actors[index].Mob);
            }
        }

        // A push stays in the unticked player's motion, so the exclusion lasts from the first touch.
        private void DropPushedMotion(JsonObject expected, JsonObject actual)
        {
            for (var index = 0; index < this.players.Count; index++)
            {
                var player = this.players[index].Player;
                var isTouched = player.GameMode != GameMode.Spectator
                    && this.order.Any(mob => mob.BoundingBox.Intersects(player.BoundingBox));
                if (isTouched)
                    this.touchedPlayers.Add(index);

                if (!this.touchedPlayers.Contains(index))
                    continue;

                expected["players"]![index]!.AsObject().Remove("motion");
                actual["players"]![index]!.AsObject().Remove("motion");
            }
        }
    }
}
