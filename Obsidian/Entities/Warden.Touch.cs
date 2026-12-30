using Obsidian.API.AI;
using Obsidian.Entities.AI;
using Obsidian.Registries;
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

    // How far past its own box the warden looks for others, whose boxes may reach it from a distance.
    private const float TouchSearchMargin = 4;

    // The first by entity id of the players and the pushable others that the warden's box meets and the teams'
    // collision rules let it push.
    private Entity? FindTouching(AbstractLevel level)
    {
        var candidates = new List<Entity>();
        AddTouchingPlayers(level, BoundingBox, candidates);
        level.EntityGrid.PushablesTouching(BoundingBox, this, candidates);
        AddTouchingLiving(level, BoundingBox, candidates);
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

    // The living entities that vanilla counts as pushable but the shared push step doesn't yet (see
    // docs/known-gaps/camels.md).
    private void AddTouchingLiving(AbstractLevel level, BoundingBox bounds, List<Entity> found)
    {
        var reach = (float)(bounds.Max - bounds.Min).Magnitude + TouchSearchMargin;
        var nearby = level.EntityGrid.NonPlayersInRange(
            Position,
            reach,
            static entity => entity is Living and not Mob { MayBePushed: true });
        foreach (var other in nearby)
        {
            if (!ReferenceEquals(other, this)
                && MobTerrain.Overlaps(other.CurrentBox, bounds)
                && IsPushedByTouch(level, (Living)other))
            {
                found.Add(other);
            }
        }
    }

    // Vanilla's LivingEntity.isPushable and what species make of it: whoever lives where the level ticks mobs, unless
    // it climbs. Armour stands and bats never are, nor is a creaking that's looked at or a warden in the ground.
    private bool IsPushedByTouch(AbstractLevel level, Living other)
    {
        var refuses = other is ArmorStand or Bat
            or Mob { IsRemoved: true }
            or Creaking { CanMove: false }
            or Warden { Pose: Pose.Digging or Pose.Emerging };
        if (refuses || !other.Alive || !level.IsMobTicking(other.Position))
            return false;

        var feet = Terrain.GetBlock((Vector)other.Position.Floor());
        return feet is null || !TagsRegistry.Block.Climbable.Entries.Contains(feet.RegistryId);
    }
}
