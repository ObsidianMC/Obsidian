using Obsidian.API.AI;

namespace Obsidian.Entities.AI.Brain;

/// <summary>
/// Vanilla's <c>hoglin_specific_sensor</c>: the nearest block that repels hoglins, and the adult piglins and hoglins
/// the hoglin sees, with how many of each there are.
/// </summary>
internal sealed class HoglinSensor() : VanillaSensor("minecraft:hoglin_specific_sensor")
{
    // Vanilla's HoglinAi.REPELLENT_DETECTION_RANGE_HORIZONTAL and _VERTICAL.
    private const int RepellentReach = 8;
    private const int RepellentHeight = 4;

    protected override void Scan(in BrainContext context)
    {
        var memories = context.Memories;
        if (FindRepellent(context.Mob) is Vector repellent)
            memories.Set(VanillaMemories.NearestRepellent, repellent);
        else
            memories.Erase(VanillaMemories.NearestRepellent);

        var piglins = new List<IMob>();
        var hoglins = new List<IMob>();
        if (memories.TryGet(VanillaMemories.VisibleMobs, out var visible))
        {
            // The type comes first: asking whether an entity is visible is a line-of-sight check.
            foreach (var entity in visible.Nearby)
            {
                if (entity is Piglin { IsBaby: false } piglin && visible.Contains(entity))
                    piglins.Add(piglin);
                else if (entity is Hoglin { IsBaby: false } hoglin && visible.Contains(entity))
                    hoglins.Add(hoglin);
            }
        }

        memories.Set(VanillaMemories.NearestVisibleAdultPiglin, piglins.FirstOrDefault());
        memories.Set(VanillaMemories.NearestVisibleAdultHoglins, hoglins);
        memories.Set(VanillaMemories.VisibleAdultPiglinCount, piglins.Count);
        memories.Set(VanillaMemories.VisibleAdultHoglinCount, hoglins.Count);
    }

    // The nearest repellent by Manhattan distance. Which of several equally near ones wins decides where the hoglin
    // walks, so the search keeps vanilla's order: X upwards, then Y upwards, then the positive Z before the negative.
    private static Vector? FindRepellent(Mob mob)
    {
        var origin = (Vector)mob.Position.Floor();
        for (var distance = 0; distance <= 2 * RepellentReach + RepellentHeight; distance++)
        {
            var reachX = Math.Min(RepellentReach, distance);
            for (var x = -reachX; x <= reachX; x++)
            {
                var reachY = Math.Min(RepellentHeight, distance - Math.Abs(x));
                for (var y = -reachY; y <= reachY; y++)
                {
                    var z = distance - Math.Abs(x) - Math.Abs(y);
                    if (z > RepellentReach)
                        continue;

                    var ahead = origin + new Vector(x, y, z);
                    if (IsRepellent(mob, ahead))
                        return ahead;

                    var behind = origin + new Vector(x, y, -z);
                    if (z != 0 && IsRepellent(mob, behind))
                        return behind;
                }
            }
        }

        return null;
    }

    private static bool IsRepellent(Mob mob, Vector position) =>
        mob.Terrain.GetBlock(position) is IBlock block
        && TagsRegistry.Block.HoglinRepellents.Entries.Contains(block.RegistryId);
}
