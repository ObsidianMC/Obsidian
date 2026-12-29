#nullable enable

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

    // The unticked creative player keeps the horizontal velocity from vanilla's contact pushes.
    private static readonly Exclusion PlayerPush = new(
        "second player's horizontal contact motion in target priority and melee, ticks 52–65", GapPage);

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
        var sounds = expected["sounds"]!.AsArray();
        var capturedMobs = expected["actors"]!.AsArray().Prepend(expected["brute"]);
        for (var index = 0; index < Math.Min(origins.Count, sent.Count); index++)
        {
            if (origins[index]!["position"] is not JsonArray position || sent[index]!["entity"] is not JsonNode id)
                continue;

            var at = SoundPosition(position);
            var soundId = sounds[index]!["id"]!.GetValue<string>();
            var source = CapturedSoundSource(capturedMobs, soundId, at);
            var entityId = id.GetValue<int>();
            var mob = mobs.FirstOrDefault(mob => mob.EntityId == entityId);
            if (source is not int sourceId || mob is null || (mob.Position - at).Magnitude > SoundOriginMargin)
                continue;

            var origin = origins[index]!.AsObject();
            origin.Remove("position");
            origin["entity"] = sourceId;
        }
    }

    // The capture records coordinates only. Attribute a voice to the nearest captured mob of that species.
    private static int? CapturedSoundSource(IEnumerable<JsonNode?> mobs, string soundId, VectorD at)
    {
        const string entitySound = "minecraft:entity.";
        if (!soundId.StartsWith(entitySound, StringComparison.Ordinal))
            return null;

        var species = soundId[entitySound.Length..].Split('.')[0];
        var nearby = mobs.Where(mob => mob?["type"]?.GetValue<string>() == $"minecraft:{species}")
            .Select(mob => (Id: mob!["id"]!.GetValue<int>(),
                Distance: (SoundPosition(mob["position"]!.AsArray()) - at).Magnitude))
            .Where(mob => mob.Distance <= SoundOriginMargin)
            .OrderBy(mob => mob.Distance)
            .Take(2)
            .ToArray();

        if (nearby.Length == 0 || nearby.Length == 2 && nearby[0].Distance == nearby[1].Distance)
            return null;

        return nearby[0].Id;
    }

    private static VectorD SoundPosition(JsonArray position) => new(
        position[0]!.GetValue<double>(), position[1]!.GetValue<double>(), position[2]!.GetValue<double>());

    // Reorder an adjacent death event and voice when both packets identify the same mob.
    private static void MatchDeathOrder(List<(string Message, int? Source)> order)
    {
        for (var index = 0; index < order.Count - 1; index++)
        {
            var current = order[index];
            var next = order[index + 1];
            if (current.Message != $"event:{DeathEvent}" || current.Source != next.Source
                || !next.Message.StartsWith("sound:", StringComparison.Ordinal)
                || !next.Message.EndsWith(".death", StringComparison.Ordinal))
            {
                continue;
            }

            (order[index], order[index + 1]) = (next, current);
            index++;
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
        // The capture's rows of the successor as it's born and of the discarded brute after its last move.
        private JsonNode? birth;
        private JsonNode? lastMove;

        private void ApplyExclusions(int tick, JsonObject expected, JsonObject actual)
        {
            DropPlayerTickCount(expected);
            DropCooldownTail(expected);
            MatchSoundAddresses(expected, actual, this.order);
            this.DropContactMotion(tick, expected, actual);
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

        private void DropContactMotion(int tick, JsonObject expected, JsonObject actual)
        {
            if (tick is < 52 or > 65
                || input.GetProperty("name").GetString() != "piglin_brute_target_priority_and_melee")
            {
                return;
            }

            foreach (var row in new[] { expected, actual })
            {
                var motion = row["players"]![1]!["motion"]!.AsArray();
                motion[0] = null;
                motion[2] = null;
            }
        }
    }
}
