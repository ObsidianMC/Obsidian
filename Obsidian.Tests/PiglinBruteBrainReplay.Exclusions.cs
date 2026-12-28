using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Obsidian.API;
using Obsidian.API.Inventory;
using Obsidian.Entities;
using Obsidian.Nbt;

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

    // Obsidian saves a mob's equipment under a key and in a form of its own; the replay compares the stacks it holds.
    private static readonly Exclusion EquipmentSaveFormat =
        new("the key and form equipment is saved in, not its stacks and drop chances", GapPage);

    // Vanilla moves a converted mob once more after it's discarded; Obsidian ends its tick there.
    private static readonly Exclusion DiscardedLastMove =
        new("the move a converted brute makes after it's discarded", GapPage);

    // A slot's drop chance, which vanilla saves only when it isn't this.
    private const float DefaultDropChance = 0.085f;

    // Rewrites Obsidian's saved equipment list as vanilla's: the stacks by slot, and the drop chances that aren't the
    // default. A stack's components, which Obsidian saves as bytes, aren't read.
    private static void MatchEquipmentFormat(JsonNode state)
    {
        var tags = state["value"]!.AsObject();
        if (tags["ObsidianEquipment"] is not JsonNode saved)
            return;

        var stacks = new JsonObject();
        var dropChances = new JsonObject();
        foreach (var entry in saved["value"]!.AsArray())
        {
            var item = entry!["value"]!;
            var slot = (EquipmentSlot)item["slot"]!["value"]!.GetValue<int>();
            var name = slot.ToString().ToLowerInvariant();
            var stack = new JsonObject
            {
                ["id"] = item["id"]!.DeepClone(),
                ["count"] = item["count"]!.DeepClone()
            };
            stacks[name] = Compound(stack);

            var dropChance = item["drop_chance"]!;
            if (dropChance["value"]!.GetValue<float>() != DefaultDropChance)
                dropChances[name] = dropChance.DeepClone();
        }

        tags.Remove("ObsidianEquipment");
        tags["equipment"] = Compound(stacks);
        if (dropChances.Count > 0)
            tags["drop_chances"] = Compound(dropChances);
    }

    private static JsonObject Compound(JsonObject tags) => new()
    {
        ["type"] = nameof(NbtTagType.Compound),
        ["value"] = tags
    };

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

        // The capture's rows of the successor as it's born and of the discarded brute after its last move.
        private JsonNode? birth;
        private JsonNode? lastMove;

        private void ApplyExclusions(JsonObject expected, JsonObject actual)
        {
            DropPlayerTickCount(expected);
            DropCooldownTail(expected);
            MatchSoundAddresses(expected, actual, this.order);
            MatchDeathOrder(actual);
            this.DropPushedMotion(expected, actual);
            this.DropDiscardedLastMove(expected, actual);
            if (this.successor is not null
                && expected["conversion"]?["state"] is JsonNode born
                && actual["conversion"]?["state"] is JsonNode bornHere)
            {
                DropUnusedNavigationSpeed(born, bornHere, this.successor);
            }

            var recordedActors = expected["actors"]!.AsArray();
            var count = Math.Min(recordedActors.Count, this.actors.Count);
            for (var index = 0; index < count; index++)
            {
                var recorded = recordedActors[index]!;
                DropUnusedNavigationSpeed(recorded, actual["actors"]![index]!, this.actors[index].Mob);
            }
        }

        // Leaves out the discarded brute's position and motion while vanilla's stays where one more move took it and
        // Obsidian's where its successor was born.
        private void DropDiscardedLastMove(JsonObject expected, JsonObject actual)
        {
            if (!this.brute.IsRemoved || this.successor is null)
                return;

            if (expected["conversion"]?["state"] is JsonNode born)
            {
                this.birth = born.DeepClone();
                this.lastMove = expected["brute"]!.DeepClone();
            }

            var isLastMove = this.birth is not null
                && this.lastMove is not null
                && MovesAlike(expected, this.lastMove)
                && MovesAlike(expected["brute"]!, this.lastMove)
                && MovesAlike(actual, this.birth)
                && MovesAlike(actual["brute"]!, this.birth);
            if (!isLastMove)
                return;

            foreach (var row in new[] { expected, expected["brute"], actual, actual["brute"] })
            {
                row!.AsObject().Remove("position");
                row.AsObject().Remove("motion");
            }
        }

        private static bool MovesAlike(JsonNode row, JsonNode other) =>
            Numbers(row["position"]!).SequenceEqual(Numbers(other["position"]!))
            && Numbers(row["motion"]!).SequenceEqual(Numbers(other["motion"]!));

        private static IEnumerable<double> Numbers(JsonNode vector) =>
            vector.AsArray().Select(value => value!.GetValue<double>());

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
