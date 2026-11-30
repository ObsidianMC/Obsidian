using Obsidian.API.AI;
using Obsidian.API.World;

namespace Obsidian.Entities.AI;

/// <summary>The path body of a mob: forwards each member to the mob and its navigator.</summary>
#pragma warning disable CS0618 // Supplies the body for legacy path searches and the built-in navigator.
internal sealed class MobPathBody(PathfinderMob mob) : IPathBody
#pragma warning restore CS0618
{
    public VectorD Position => mob.Position;

    public EntityDimension Dimension => mob.Dimension;

    public ILevel Level => mob.Level;

    public IPathTerrain Terrain => mob.Terrain;

    public float StepHeight => mob.GetAttributeValue("minecraft:generic.step_height");

    // Vanilla's cW(): without an attack target, 3; with one, the health-based limit from Mob.cW().
    public int MaxFall
    {
        get
        {
            if (mob.NavigationBackend.MaximumFallOverride is int maximum)
                return maximum;

            if (mob.AttackTarget == null)
                return 3;
            var value = (int)(mob.Health - mob.GetAttributeValue("minecraft:generic.max_health") * 0.33f);
            value -= (3 - (int)mob.Level.LevelData.Difficulty) * 4;
            return (int)Math.Ceiling(Math.Max(0, value) + 3f);
        }
    }

    public float FollowRange => mob.FollowRange;

    public bool CanOpenDoors => mob.NavigationBackend.CanOpenDoors;

    public bool CanFloat => mob.NavigationBackend.CanFloat;

    public bool SwimmingNavigation => mob.SwimmingNavigation;

    public bool FlyingNavigation => mob.FlyingNavigation;

    public bool InWater => mob.InWater;

    /// <summary>Whether the mob is on the ground, which decides where a ground search starts.</summary>
    internal bool OnGround => mob.MovementFlags.HasFlag(MovementFlags.OnGround);

    /// <summary>Whether the mob stands on lava, so a search in lava starts at its surface.</summary>
    internal bool StandsOnLava => mob.CanStandOnLava;

    /// <summary>The navigation vanilla gives the mob, which decides the evaluator its searches use.</summary>
    internal NavigationKind NavigationKind => mob.NavigationBackend.Kind;

    /// <summary>Whether a swimming search may take nodes at the surface with air above, as a dolphin's does.</summary>
    internal bool Breaches => mob.Type == EntityType.Dolphin;

    /// <summary>The mob's own random, which a flying search draws its start candidates from.</summary>
    internal Random Random => mob.Random;

    /// <summary>Sets one of the mob's malus values, as vanilla's amphibious search does for water.</summary>
    internal void SetMalus(PathType type, float malus) => mob.SetPathfindingMalus(type, malus);

    public float Malus(PathNodeType type) => mob.GetPathfindingMalus(PathNodeMapping.ToInternal(type));

    public float NodeCost(Vector feetPosition, IBlock feet, IBlock floor) => mob.GetPathCost(feetPosition, feet, floor);
}
