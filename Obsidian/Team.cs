using Obsidian.Net.Packets.Play.Clientbound;
using System.Threading;

namespace Obsidian;

/// <remarks>
/// A team of a retired <see cref="Scoreboard"/> is deleted with it, and changing it throws
/// <see cref="InvalidOperationException"/>.
/// <para>
/// An entity is on one team of a <see cref="Scoreboard"/> at a time, as in vanilla: joining a team takes it off the
/// team it was on, and clients are told it left that team before they're told it joined. The teams of a scoreboard
/// share its lock, so the move is one step that a join on another thread can't interleave with.
/// </para>
/// </remarks>
public sealed class Team(IScoreboard scoreboard, IPacketBroadcaster packetBroadcaster) : ITeam
{
    private readonly IScoreboard scoreboard = scoreboard;
    private readonly IPacketBroadcaster packetBroadcaster = packetBroadcaster;

    // The scoreboard's lock, so the team changes in step with the scoreboard's retirement, or its own otherwise.
    private readonly Lock gate = (scoreboard as Scoreboard)?.Gate ?? new();

    // Compared by exact string equality, as vanilla compares score holders' names. Read and changed under gate only.
    private HashSet<string> members = new(StringComparer.Ordinal);

    // Whether clients have been sent the team and not its deletion. Read and changed under gate only.
    private bool created;

    public string Name { get; set; }

    public ChatMessage DisplayName { get; set; }
    public NameTagVisibility NameTagVisibility { get; set; }
    public CollisionRule CollisionRule { get; set; }
    public TeamColor Color { get; set; }
    public ChatMessage Prefix { get; set; }
    public ChatMessage Suffix { get; set; }

    /// <summary>
    /// A copy of the team's members, taken as it's read: changing the copy doesn't change the team.
    /// </summary>
    /// <remarks>
    /// Setting it makes the given names the team's members, as <see cref="RemoveEntities"/> and
    /// <see cref="AddEntities"/> would, telling clients and taking each name off any other team. Before the team is
    /// created on its scoreboard, it only sets the names <see cref="Create"/> sends. The team copies the names into its
    /// own set, so the given set's comparer, which may be a plugin's, never runs under the scoreboard's lock.
    /// </remarks>
    public HashSet<string> Entities
    {
        get
        {
            lock (this.gate)
                return new HashSet<string>(this.members, StringComparer.Ordinal);
        }
        set
        {
            ArgumentNullException.ThrowIfNull(value);

            var wanted = new HashSet<string>(value, StringComparer.Ordinal);
            lock (this.gate)
            {
                // Before creation, or once the scoreboard retired, only the names change: clients aren't told.
                if (!this.created || this.IsRetired)
                {
                    this.members = wanted;
                    return;
                }

                this.LeaveLocked(this.members.Where(name => !wanted.Contains(name)).ToArray());
                this.JoinLocked(wanted);
            }
        }
    }

    /// <summary>Sends the team to clients with its members, taking them off any other team first.</summary>
    public void Create()
    {
        lock (this.gate)
            this.CreateLocked(this.members.ToArray());
    }

    /// <remarks>
    /// Takes each name off any other team it's on first. Tells clients only the names that weren't on this team yet,
    /// and sends nothing when there are none.
    /// </remarks>
    public int AddEntities(params string[] entities)
    {
        lock (this.gate)
        {
            this.ThrowIfRetired();

            return this.JoinLocked(entities).Count;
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

            return this.LeaveLocked(entities).Count;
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
            this.created = false;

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

    /// <summary>
    /// Sends the team to clients with <paramref name="names"/> as its members, taking them off any other team first.
    /// The scoreboard calls it under its lock before it lists the team.
    /// </summary>
    internal void CreateLocked(IEnumerable<string> names)
    {
        this.ThrowIfRetired();

        var joining = new HashSet<string>(names, StringComparer.Ordinal);
        this.TakeFromOtherTeams(joining);
        this.members = joining;

        // Created before the broadcast, so a broadcaster that changes the team as it sends tells clients; undone if it
        // throws, since clients may never have been sent the team.
        var wasCreated = this.created;
        this.created = true;
        try
        {
            this.packetBroadcaster.Broadcast(this.CreationPacket());
        }
        catch
        {
            this.created = wasCreated;
            throw;
        }
    }

    /// <summary>Whether the team changes under <paramref name="lockObject"/>, its scoreboard's lock.</summary>
    internal bool IsGuardedBy(Lock lockObject) => this.gate == lockObject;

    /// <summary>Whether <paramref name="holder"/>, a score holder's name, is on the team.</summary>
    internal bool HasMember(string holder)
    {
        lock (this.gate)
            return this.members.Contains(holder);
    }

    /// <summary>A packet creating the team as it is now, for players who join after it was created.</summary>
    internal SetPlayerTeamPacket CreationPacket()
    {
        lock (this.gate)
            return this.SettingsPacket(TeamModeOption.CreateTeam, [.. this.members]);
    }

    private bool IsRetired => this.scoreboard is Scoreboard { IsRetired: true };

    private void ThrowIfRetired()
    {
        if (this.IsRetired)
            throw new InvalidOperationException("The team's scoreboard's plugin unloaded.");
    }

    // Adds the names not on the team yet, after taking them off any other team, and tells clients. Under gate.
    private HashSet<string> JoinLocked(IEnumerable<string> names)
    {
        var joining = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in names)
        {
            if (!this.members.Contains(name))
                joining.Add(name);
        }

        if (joining.Count == 0)
            return joining;

        this.TakeFromOtherTeams(joining);
        this.members.UnionWith(joining);
        this.BroadcastMembers(TeamModeOption.AddEntities, joining);

        return joining;
    }

    // Removes the names on the team and tells clients. Under gate.
    private HashSet<string> LeaveLocked(IEnumerable<string> names)
    {
        var leaving = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in names)
        {
            if (this.members.Remove(name))
                leaving.Add(name);
        }

        this.BroadcastMembers(TeamModeOption.RemoveEntities, leaving);

        return leaving;
    }

    // Vanilla's Scoreboard.addPlayerToTeam: an entity joining a team first leaves the one it's on, which clients are
    // told. Only the other teams of its Scoreboard that share this team's lock are changed, read from the
    // Scoreboard's own list; a team on no Scoreboard moves no one. Under gate.
    private void TakeFromOtherTeams(HashSet<string> names)
    {
        if (this.scoreboard is not Scoreboard board)
            return;

        var others = board.Teams
            .OfType<Team>()
            .Where(team => team != this && team.gate == this.gate)
            .ToArray();

        foreach (var other in others)
            other.LeaveLocked(names);
    }

    // A packet of its own for each change: the broadcaster may hold on to it after returning, so it's never changed
    // after it's sent.
    private void BroadcastMembers(TeamModeOption mode, HashSet<string> names)
    {
        if (names.Count == 0)
            return;

        this.packetBroadcaster.Broadcast(new SetPlayerTeamPacket
        {
            TeamName = this.Name,
            Mode = mode,
            Entities = names
        });
    }

    private SetPlayerTeamPacket SettingsPacket(TeamModeOption mode, HashSet<string> names) => new()
    {
        TeamName = this.Name,
        Mode = mode,
        TeamDisplayName = this.DisplayName,
        NameTagVisibility = this.NameTagVisibility,
        CollisionRule = this.CollisionRule,
        TeamColor = this.Color,
        TeamPrefix = this.Prefix,
        TeamSuffix = this.Suffix,
        Entities = names
    };
}
