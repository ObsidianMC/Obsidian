using Obsidian.Net.Packets.Play.Clientbound;
using System.Threading;

namespace Obsidian;

/// <remarks>
/// A team of a retired <see cref="Scoreboard"/> is deleted with it, and changing it throws
/// <see cref="InvalidOperationException"/>.
/// </remarks>
public sealed class Team(IScoreboard scoreboard, IPacketBroadcaster packetBroadcaster) : ITeam
{
    private readonly IScoreboard scoreboard = scoreboard;
    private readonly IPacketBroadcaster packetBroadcaster = packetBroadcaster;

    // The scoreboard's lock, so the team changes in step with the scoreboard's retirement, or its own otherwise.
    private readonly Lock gate = (scoreboard as Scoreboard)?.Gate ?? new();

    private HashSet<string> entities = new(StringComparer.Ordinal);

    public string Name { get; set; }

    public ChatMessage DisplayName { get; set; }
    public NameTagVisibility NameTagVisibility { get; set; }
    public CollisionRule CollisionRule { get; set; }
    public TeamColor Color { get; set; }
    public ChatMessage Prefix { get; set; }
    public ChatMessage Suffix { get; set; }

    /// <remarks>
    /// Setting it doesn't tell clients. The team keeps a copy of the given names in its own set, which compares them
    /// by exact string equality as vanilla compares score holders' names. So the given set's comparer, which may be a
    /// plugin's, never runs when the server looks up an entity's team under the scoreboard's lock.
    /// </remarks>
    public HashSet<string> Entities
    {
        get => this.entities;
        set
        {
            ArgumentNullException.ThrowIfNull(value);

            var copy = new HashSet<string>(value, StringComparer.Ordinal);
            lock (this.gate)
                this.entities = copy;
        }
    }

    public void Create()
    {
        lock (this.gate)
        {
            this.ThrowIfRetired();

            this.packetBroadcaster.Broadcast(this.CreationPacket());
        }
    }

    /// <remarks>
    /// Tells clients only the names that weren't on the team yet, and sends nothing when there are none.
    /// </remarks>
    public int AddEntities(params string[] entities)
    {
        lock (this.gate)
        {
            this.ThrowIfRetired();

            var added = new HashSet<string>();
            foreach (var entity in entities)
            {
                if (this.entities.Add(entity))
                    added.Add(entity);
            }

            this.BroadcastMembers(TeamModeOption.AddEntities, added);

            return added.Count;
        }
    }

    /// <remarks>
    /// Tells clients only the names that were on the team, and sends nothing when there are none. Does nothing once
    /// the scoreboard is retired.
    /// </remarks>
    public int RemoveEntities(params string[] entities)
    {
        lock (this.gate)
        {
            if (this.IsRetired)
                return 0;

            var removed = new HashSet<string>();
            foreach (var entity in entities)
            {
                if (this.entities.Remove(entity))
                    removed.Add(entity);
            }

            this.BroadcastMembers(TeamModeOption.RemoveEntities, removed);

            return removed.Count;
        }
    }

    /// <remarks>
    /// Does nothing once the scoreboard is retired, which deleted the team.
    /// </remarks>
    public void Delete()
    {
        lock (this.gate)
        {
            if (this.IsRetired)
                return;

            this.packetBroadcaster.Broadcast(new SetPlayerTeamPacket
            {
                TeamName = this.Name,
                Mode = TeamModeOption.RemoveTeam
            });

            this.scoreboard.Teams.Remove(this);
        }
    }

    public void Update()
    {
        lock (this.gate)
        {
            this.ThrowIfRetired();

            // Vanilla's change packet carries the team's settings but not its members.
            this.packetBroadcaster.Broadcast(this.SettingsPacket(TeamModeOption.UpdateTeam, []));
        }
    }

    private bool IsRetired => this.scoreboard is Scoreboard { IsRetired: true };

    private void ThrowIfRetired()
    {
        if (this.IsRetired)
            throw new InvalidOperationException("The team's scoreboard's plugin unloaded.");
    }

    // A packet of its own for each change: the broadcaster may hold on to it after returning, so it's never changed
    // after it's sent.
    private void BroadcastMembers(TeamModeOption mode, HashSet<string> members)
    {
        if (members.Count == 0)
            return;

        this.packetBroadcaster.Broadcast(new SetPlayerTeamPacket
        {
            TeamName = this.Name,
            Mode = mode,
            Entities = members
        });
    }

    private SetPlayerTeamPacket SettingsPacket(TeamModeOption mode, HashSet<string> members) => new()
    {
        TeamName = this.Name,
        Mode = mode,
        TeamDisplayName = this.DisplayName,
        NameTagVisibility = this.NameTagVisibility,
        CollisionRule = this.CollisionRule,
        TeamColor = this.Color,
        TeamPrefix = this.Prefix,
        TeamSuffix = this.Suffix,
        Entities = members
    };

    /// <summary>A packet creating the team as it is now, for players who join after it was created.</summary>
    internal SetPlayerTeamPacket CreationPacket()
    {
        lock (this.gate)
            return this.SettingsPacket(TeamModeOption.CreateTeam, [.. this.entities]);
    }
}
