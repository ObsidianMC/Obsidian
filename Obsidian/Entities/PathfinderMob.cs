using Obsidian.Entities.AI;
using Obsidian.WorldData;

namespace Obsidian.Entities;

public class PathfinderMob : Mob
{
    internal virtual float GetWalkTargetValue(Vector position) => 0;

    // LevelReader.getPathfindingCostFromLightLevels: shaped local brightness, including dimension ambient light.
    internal float WalkLightValue(Vector position)
    {
        if (Level is not Obsidian.WorldData.AbstractLevel level)
            return -0.5f;
        var light = Obsidian.WorldData.Growth.RawBrightness(level, position, level.SkyDarken()) / 15.0f;
        var curved = light / (4.0f - 3.0f * light);
        var ambient = level.DimensionType?.Element.AmbientLight ?? 0;
        return curved + ambient * (1 - curved) - 0.5f;
    }

    // Vanilla Mob's per-type malus, starting from the generated PathType defaults; species constructors override entries.
    private readonly float[] pathfindingMalus = CreateDefaultMalus();

    /// <summary>
    /// Vanilla <c>Mob.getPathfindingMalus</c>: the mob's own malus, or that of the vehicle it controls when that
    /// vehicle passes its malus on to its passengers.
    /// </summary>
    internal float GetPathfindingMalus(PathType type)
    {
        var source = Vehicle is PathfinderMob vehicle
            && vehicle.PassengersInheritMalus
            && ReferenceEquals(vehicle.ControllingPassenger, this)
                ? vehicle
                : this;
        return source.pathfindingMalus[(int)type];
    }

    /// <summary>
    /// Vanilla <c>shouldPassengersInheritMalus</c>: whether a mob steering this one paths with its malus.
    /// </summary>
    private protected virtual bool PassengersInheritMalus => false;

    /// <summary>Vanilla <c>canStandOnFluid</c> for lava: a path starting in lava starts on its surface.</summary>
    internal virtual bool CanStandOnLava => false;

    internal void SetPathfindingMalus(PathType type, float malus) => this.pathfindingMalus[(int)type] = malus;

    private static float[] CreateDefaultMalus()
    {
        var types = Enum.GetValues<PathType>();
        var malus = new float[types.Length];
        foreach (var type in types)
            malus[(int)type] = PathTypeMalus.Get(type);
        return malus;
    }

    // The search's view of this mob, created once: a path cost reads it for every cell it checks.
    private MobPathBody? pathBody;
    internal MobPathBody PathBody => pathBody ??= new MobPathBody(this);

    /// <summary>
    /// The cost of a node in the cell at <paramref name="feetPosition"/>: as vanilla's <c>WalkNodeEvaluator</c>
    /// reads it, the malus of the path type the mob's bounding box has there. Negative costs reject a node; positive
    /// costs make the search prefer safer terrain. Species override it for cells they treat specially.
    /// </summary>
    protected internal virtual float GetPathCost(Vector feetPosition, IBlock feet, IBlock floor) =>
        GetPathfindingMalus(PathTypeClassifier.ForNode(PathBody, feetPosition));
}
