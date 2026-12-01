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
/// Server teams' membership and its packets: each change reaches players in a packet of its own, which later changes
/// leave alone; joining a team takes an entity off the one it was on; reading the members gives a copy; and a plugin's
/// set comparer never runs under the scoreboard's lock.
/// </summary>
public sealed class ScoreboardTeams
{
    [Fact]
    public async Task EachChangeSendsItsOwnPacketAndMovesMembersBetweenTeams()
    {
        await using var context = TestServerFactory.CreateServer("team-member-packets");
        var player = TestServerFactory.CreateConnectedPlayer(context.Server, context.World, "TeamWatcher");
        await TestServerFactory.JoinConnectedPlayerAsync(context.Server, player);
        var client = (TestClient)player.Client;
        client.ClearPackets();
        var board = context.Server.ScoreboardManager.DefaultScoreboard;

        // "b" joins herd, then rivals is made with "b" and "a" joins it: both move off herd.
        var herd = CreateTeam(board, "herd", "a");
        var added = herd.AddEntities("b", "a");
        var rivals = CreateTeam(board, "rivals", "b");
        var moved = rivals.AddEntities("a");
        var removed = rivals.RemoveEntities("b", "c");

        // A plugin changing the members it read changes only its copy.
        rivals.Entities.Add("c");

        // The fake client keeps the packets it was given, so a packet changed after it was sent shows here.
        var sent = client.SentPackets.OfType<SetPlayerTeamPacket>()
            .Select(packet => (packet.TeamName, packet.Mode, string.Join(",", packet.Entities)));
        (string, TeamModeOption, string)[] expected =
        [
            ("herd", TeamModeOption.CreateTeam, "a"),
            ("herd", TeamModeOption.AddEntities, "b"),
            ("herd", TeamModeOption.RemoveEntities, "b"),
            ("rivals", TeamModeOption.CreateTeam, "b"),
            ("herd", TeamModeOption.RemoveEntities, "a"),
            ("rivals", TeamModeOption.AddEntities, "a"),
            ("rivals", TeamModeOption.RemoveEntities, "b")
        ];

        Assert.Equal(1, added);
        Assert.Equal(1, moved);
        Assert.Equal(1, removed);
        Assert.Empty(herd.Entities);
        Assert.Equal("a", Assert.Single(rivals.Entities));
        Assert.Equal(expected, sent);
    }

    [Fact]
    public async Task PluginSetComparerDoesNotRunUnderTheScoreboardLock()
    {
        await using var context = TestServerFactory.CreateServer("team-plugin-comparer");
        var board = (Scoreboard)context.Server.ScoreboardManager.DefaultScoreboard;
        var team = (Team)CreateTeam(board, "herd");
        var comparer = new LockProbeComparer(board.Gate);

        team.Entities = new HashSet<string>(["Steve"], comparer);
        var callsBeforeLookup = comparer.Calls;
        var found = board.TeamOf("Steve");

        // The probe sees calls (the plugin's own set used it), and the lookup finds the member without it.
        Assert.True(callsBeforeLookup > 0);
        Assert.Same(team, found);
        Assert.Equal(0, comparer.CallsUnderLock);
    }

    private static ITeam CreateTeam(IScoreboard board, string name, params string[] members) => board.CreateTeam(
        name,
        ChatMessage.Simple(name),
        NameTagVisibility.Always,
        CollisionRule.Always,
        TeamColor.White,
        members);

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
