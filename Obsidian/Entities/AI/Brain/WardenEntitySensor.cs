using Obsidian.API.AI;

namespace Obsidian.Entities.AI.Brain;

/// <summary>
/// Vanilla's <c>warden_entity_sensor</c>: the nearest-living scan, then the nearest entity of it the warden may target,
/// or none. A player comes before anything else, however far, and neither has to be in sight.
/// </summary>
internal sealed class WardenEntitySensor() : NearestLivingEntitiesSensor("minecraft:warden_entity_sensor")
{
    protected override void Scan(in BrainContext context)
    {
        base.Scan(context);

        var memories = context.Memories;
        var warden = (Warden)context.Mob;
        ILiving? nearest = null;
        if (memories.TryGet(VanillaMemories.Mobs, out var nearby))
        {
            var targets = nearby.Where(warden.CanTarget).ToList();
            nearest = targets.FirstOrDefault(entity => entity is IPlayer) ?? targets.FirstOrDefault();
        }

        memories.Set(VanillaMemories.NearestAttackable, nearest);
    }
}
