using Obsidian.API.AI;
using Obsidian.WorldData;

namespace Obsidian.Entities.AI.Brain;

/// <summary>
/// Vanilla's <c>nearest_bed</c> sensor: remembers a bed a baby can walk to, claimed or not, for it to jump on, as
/// <see cref="ReachableBeds"/> finds it.
/// </summary>
internal sealed class NearestBedSensor() : VanillaSensor("minecraft:nearest_bed")
{
    private const int SearchJitter = 20;

    private readonly ReachableBeds beds = new();

    protected override void Scan(in BrainContext context)
    {
        if (context.Mob is not Villager { IsBaby: true } baby)
            return;

        var time = context.GameTime + context.NextLevelInt(SearchJitter);
        if (this.beds.Find(baby, context.Level.Pois, time) is Vector bed)
            context.Memories.Set(VanillaMemories.NearestBed, bed);
    }
}

/// <summary>
/// Vanilla's <c>villager_hostiles</c> sensor: from the mob's last scan of visible living entities, the nearest that
/// scares a villager and is near enough for its type.
/// </summary>
internal sealed class VillagerHostilesSensor() : VanillaSensor("minecraft:villager_hostiles")
{
    // How near each type has to be, in blocks.
    private static readonly Dictionary<EntityType, float> scaresWithin = new()
    {
        [EntityType.Drowned] = 8,
        [EntityType.Evoker] = 12,
        [EntityType.Husk] = 8,
        [EntityType.Illusioner] = 12,
        [EntityType.Pillager] = 15,
        [EntityType.Ravager] = 12,
        [EntityType.Vex] = 8,
        [EntityType.Vindicator] = 10,
        [EntityType.Zoglin] = 10,
        [EntityType.Zombie] = 8,
        [EntityType.ZombieVillager] = 8,
    };

    protected override void Scan(in BrainContext context)
    {
        var mob = context.Mob;
        context.Memories.TryGet(VanillaMemories.VisibleMobs, out var visible);
        var hostile = visible?.FindClosest(entity =>
            entity.Type is EntityType type
            && scaresWithin.TryGetValue(type, out var range)
            && DistanceSquared(mob, entity) <= range * range);
        context.Memories.Set(VanillaMemories.NearestHostile, hostile);
    }
}

/// <summary>
/// Vanilla's <c>villager_babies</c> sensor: every visible baby villager of the mob's last scan, nearest first.
/// </summary>
internal sealed class VillagerBabiesSensor() : VanillaSensor("minecraft:villager_babies")
{
    protected override void Scan(in BrainContext context)
    {
        IReadOnlyList<ILiving> babies = [];
        if (context.Memories.TryGet(VanillaMemories.VisibleMobs, out var visible))
        {
            babies = visible.Nearby
                .Where(entity => entity is Villager { IsBaby: true } && visible.Contains(entity))
                .ToList();
        }

        context.Memories.Set(VanillaMemories.VisibleVillagerBabies, babies);
    }
}

/// <summary>
/// Vanilla's <c>secondary_pois</c> sensor: the blocks a villager's profession also works on, a farmer's farmland,
/// within 4 blocks across and 2 up or down.
/// </summary>
internal sealed class SecondaryPoisSensor() : VanillaSensor("minecraft:secondary_pois")
{
    private const int Across = 4;
    private const int UpOrDown = 2;

    private static readonly int farmer = Array.IndexOf(Villager.Professions, "farmer");

    protected override void Scan(in BrainContext context)
    {
        IReadOnlyList<GlobalPos> sites = [];
        if (context.Mob is Villager villager && villager.VillagerProfession == farmer)
            sites = FindFarmland(villager, context.Level.DimensionName);

        context.Memories.Set(VanillaMemories.SecondaryJobSite, sites);
    }

    // By x, then y, then z, the order the memory keeps.
    private static List<GlobalPos> FindFarmland(Villager villager, string dimension)
    {
        var origin = (Vector)villager.Position.Floor();
        var found = new List<GlobalPos>();
        for (var x = -Across; x <= Across; x++)
        {
            for (var y = -UpOrDown; y <= UpOrDown; y++)
            {
                for (var z = -Across; z <= Across; z++)
                {
                    var position = origin + new Vector(x, y, z);
                    if (villager.Terrain.GetBlock(position)?.RegistryId == BlockIds.Farmland)
                        found.Add(new GlobalPos { Dimension = dimension, Pos = position });
                }
            }
        }

        return found;
    }
}

/// <summary>
/// Vanilla's <c>golem_detected</c> sensor: remembers for 599 ticks that an iron golem was among the living entities
/// the mob's last scan found nearby, seen or not.
/// </summary>
internal sealed class GolemDetectedSensor() : VanillaSensor("minecraft:golem_detected")
{
    private const long RememberedFor = 599;

    protected override void Scan(in BrainContext context)
    {
        if (context.Memories.TryGet(VanillaMemories.Mobs, out var nearby)
            && nearby.Any(entity => entity.Type == EntityType.IronGolem))
        {
            context.Memories.Set(VanillaMemories.GolemDetectedRecently, true, RememberedFor);
        }
    }
}
