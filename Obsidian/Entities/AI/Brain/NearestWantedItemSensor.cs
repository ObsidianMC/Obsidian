using Obsidian.API.AI;
using Obsidian.API.Inventory;

namespace Obsidian.Entities.AI.Brain;

/// <summary>Remembers the closest visible item that the mob would accept.</summary>
internal sealed class NearestWantedItemSensor(Func<ItemStack, bool>? wants = null) : VanillaSensor("minecraft:nearest_items")
{
    protected override void Scan(in BrainContext context)
    {
        const int range = 32;
        var mob = context.Mob;
        var bounds = mob.BoundingBox;
        var margin = new VectorD(range, 16, range);
        var area = new BoundingBox(bounds.Min - margin, bounds.Max + margin);
        var nearby = context.Level.GetEntitiesInRange(mob.Position, range)
            .OfType<ItemEntity>()
            .Where(item => item.IsActive && MobTerrain.Overlaps(area, item.BoundingBox))
            .OrderBy(item => DistanceSquared(mob, item));
        var nearest = nearby.FirstOrDefault(item => (wants?.Invoke(item.Item) ?? true)
            && DistanceSquared(mob, item) < range * range
            && mob.CanSee(item));
        context.Memories.Set(VanillaMemories.NearestVisibleWantedItem, nearest);
    }
}
