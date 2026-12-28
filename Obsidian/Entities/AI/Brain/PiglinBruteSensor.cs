using Obsidian.API.AI;

namespace Obsidian.Entities.AI.Brain;

/// <summary>
/// Vanilla's <c>piglin_brute_specific_sensor</c>: the nearest wither or wither skeleton the brute sees, and the adult
/// piglins and brutes near it, seen or not, nearest first.
/// </summary>
internal sealed class PiglinBruteSensor() : VanillaSensor("minecraft:piglin_brute_specific_sensor")
{
    protected override void Scan(in BrainContext context)
    {
        var memories = context.Memories;
        memories.TryGet(VanillaMemories.VisibleMobs, out var visible);
        memories.TryGet(VanillaMemories.Mobs, out var nearby);

        var nemesis = visible?.FindClosest(entity =>
            entity.Type is EntityType.WitherSkeleton or EntityType.Wither) as IMob;
        var adults = (nearby ?? [])
            .Where(entity => entity is PiglinBrute or Piglin { IsBaby: false })
            .Cast<IMob>()
            .ToList();

        memories.Set(VanillaMemories.NearestVisibleNemesis, nemesis);
        memories.Set(VanillaMemories.NearbyAdultPiglins, adults);
    }
}
