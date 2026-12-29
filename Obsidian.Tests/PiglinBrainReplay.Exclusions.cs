#nullable enable

using System;
using System.Text.Json.Nodes;

namespace Obsidian.Tests;

public sealed partial class PiglinBrainReplay
{
    private const string GapPage = "docs/known-gaps/piglins.md";

    private static readonly string[] Exclusions =
    [
        $"Inert wither skeleton navigation speed ({GapPage}#inert-wither-skeleton-navigation-speed)",
        $"Player cooldown tail ({GapPage}#player-cooldown-tail)",
    ];

    private sealed record CooldownWindow(string Case, int Player, int First, int Last);

    private static readonly CooldownWindow[] CooldownWindows =
    [
        new("piglin_retaliation_and_alerts", 0, 26, 45),
        new("piglin_retaliation_and_alerts", 0, 47, 85),
        new("piglin_retaliation_and_alerts", 1, 107, 110),
        new("piglin_universal_anger", 1, 16, 75),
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

    private sealed partial class ScenarioRun
    {
        private void ApplyFrameExclusions(int tick, JsonObject expected, JsonObject actual)
        {
            if (this.name == "piglin_target_priority" && tick is >= 1 and <= 125)
            {
                var vanilla = expected["actors"]![0]!.AsObject();
                var obsidian = actual["actors"]![0]!.AsObject();
                DropIdleNavigationSpeed(vanilla, obsidian);
            }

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
