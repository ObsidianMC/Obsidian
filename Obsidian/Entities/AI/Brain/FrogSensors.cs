using Obsidian.API.AI;

namespace Obsidian.Entities.AI.Brain;

/// <summary>
/// Vanilla's <c>frog_attackables</c> sensor: the nearest visible prey within 10 blocks whose path the frog hasn't
/// just failed to find.
/// </summary>
internal sealed class FrogAttackablesSensor() : VanillaSensor("minecraft:frog_attackables")
{
    private const double Reach = 10;

    protected override void Scan(in BrainContext context)
    {
        var mob = context.Mob;
        context.Memories.TryGet(VanillaMemories.VisibleMobs, out var visible);
        context.Memories.TryGet(VanillaMemories.UnreachableTongueTargets, out var unreachable);

        var target = visible?.FindClosest(entity =>
            Frog.IsPrey(entity)
            && DistanceSquared(mob, entity) < Reach * Reach
            && unreachable?.Contains(entity.Uuid) != true
            && IsAttackable(mob, entity));
        context.Memories.Set(VanillaMemories.NearestAttackable, target);
    }
}

/// <summary>Vanilla's <c>is_in_water</c> sensor: remembers whether the mob was in water at its last scan.</summary>
internal sealed class InWaterSensor() : VanillaSensor("minecraft:is_in_water")
{
    protected override void Scan(in BrainContext context)
    {
        if (context.Mob.InWater)
            context.Memories.Set(VanillaMemories.IsInWater, new MemoryFlag());
        else
            context.Memories.Erase(VanillaMemories.IsInWater);
    }
}
