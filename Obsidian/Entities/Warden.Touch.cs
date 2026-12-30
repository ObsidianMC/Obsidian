using Obsidian.API.AI;
using Obsidian.WorldData;

namespace Obsidian.Entities;

// How the warden takes being touched.
public sealed partial class Warden
{
    private const long TouchCooldownTicks = 20;

    /// <summary>
    /// Vanilla's <c>Warden.doPush</c>: an entity the warden pushes, its own riders included, makes it angrier, and it
    /// remembers the entity's block as a disturbance even if it may not be angry at it. Then it takes no notice of
    /// touches until the memory of this one runs out.
    /// </summary>
    private protected override async ValueTask AfterPushAsync()
    {
        if (!AiEnabled || Level is not AbstractLevel level || MemoryStore.Has(VanillaMemories.TouchCooldown))
            return;

        if (FindTouching(level) is not Entity touching)
            return;

        MemoryStore.Set(VanillaMemories.TouchCooldown, MemoryFlag.Value, TouchCooldownTicks);
        await IncreaseAngerAsync(touching);
        if (IsStillIn(level))
            SetDisturbance((Vector)touching.Position.Floor());
    }

    // The first by entity id of those the shared push step counts as pushable, players included, that the warden's box
    // meets and the teams' collision rules let it push.
    private Entity? FindTouching(AbstractLevel level)
    {
        var candidates = new List<Entity>();
        AddTouchingPlayers(level, BoundingBox, candidates);
        level.EntityGrid.PushablesTouching(BoundingBox, this, candidates);
        if (candidates.Count == 0)
            return null;

        var first = candidates.OrderBy(candidate => candidate.EntityId);
        if (level.OwningServer?.ScoreboardManager.DefaultScoreboard is not Scoreboard { HasTeams: true } teams)
            return first.First();

        var team = teams.TeamOf(ScoreHolderArgument.NameOf(this));
        var rule = team?.CollisionRule ?? CollisionRule.Always;
        return rule == CollisionRule.Never
            ? null
            : first.FirstOrDefault(candidate => TeamsAllowPush(teams, team, rule, candidate));
    }
}
