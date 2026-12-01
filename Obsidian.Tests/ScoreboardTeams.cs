#nullable enable

using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Obsidian.API;
using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.Tests.Fakes;
using Xunit;

namespace Obsidian.Tests;

/// <summary>
/// A server team's membership and its packets: each change reaches players in a packet of its own, which later
/// changes leave alone, and a plugin's set comparer never runs under the scoreboard's lock.
/// </summary>
public sealed class ScoreboardTeams
{
    [Fact]
    public async Task EachChangeSendsItsOwnPacketAndKeepsTheMembers()
    {
        await using var context = TestServerFactory.CreateServer("team-member-packets");
        var player = TestServerFactory.CreateConnectedPlayer(context.Server, context.World, "TeamWatcher");
        await TestServerFactory.JoinConnectedPlayerAsync(context.Server, player);
        var client = (TestClient)player.Client;
        client.ClearPackets();

        var team = context.Server.ScoreboardManager.DefaultScoreboard.CreateTeam(
            "herd",
            ChatMessage.Simple("herd"),
            NameTagVisibility.Always,
            CollisionRule.Always,
            TeamColor.White,
            "a");
        var added = team.AddEntities("b", "a");
        var removed = team.RemoveEntities("a");

        // The fake client keeps the packets it was given, so a packet changed after it was sent shows here.
        var sent = client.SentPackets.OfType<SetPlayerTeamPacket>()
            .Select(packet => (packet.Mode, string.Join(",", packet.Entities)));
        (TeamModeOption, string)[] expected =
        [
            (TeamModeOption.CreateTeam, "a"),
            (TeamModeOption.AddEntities, "b"),
            (TeamModeOption.RemoveEntities, "a")
        ];

        Assert.Equal(1, added);
        Assert.Equal(1, removed);
        Assert.Equal("b", Assert.Single(team.Entities));
        Assert.Equal(expected, sent);
    }

    [Fact]
    public async Task PluginSetComparerDoesNotRunUnderTheScoreboardLock()
    {
        await using var context = TestServerFactory.CreateServer("team-plugin-comparer");
        var board = (Scoreboard)context.Server.ScoreboardManager.DefaultScoreboard;
        var team = (Team)board.CreateTeam(
            "herd",
            ChatMessage.Simple("herd"),
            NameTagVisibility.Always,
            CollisionRule.Always,
            TeamColor.White);
        var comparer = new LockProbeComparer(board.Gate);

        team.Entities = new HashSet<string>(["Steve"], comparer);
        var callsBeforeLookup = comparer.Calls;
        var found = board.TeamOf("Steve");

        // The probe sees calls (the plugin's own set used it), and the lookup finds the member without it.
        Assert.True(callsBeforeLookup > 0);
        Assert.Same(team, found);
        Assert.Equal(0, comparer.CallsUnderLock);
    }

    // A plugin's comparer that counts its calls, and those made while the scoreboard's lock is held.
    private sealed class LockProbeComparer(Lock gate) : IEqualityComparer<string>
    {
        public int Calls { get; private set; }

        public int CallsUnderLock { get; private set; }

        public bool Equals(string? x, string? y)
        {
            this.Record();
            return string.Equals(x, y);
        }

        public int GetHashCode(string value)
        {
            this.Record();
            return value.GetHashCode();
        }

        private void Record()
        {
            this.Calls++;
            if (gate.IsHeldByCurrentThread)
                this.CallsUnderLock++;
        }
    }
}
