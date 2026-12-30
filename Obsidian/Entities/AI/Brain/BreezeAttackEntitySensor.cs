using Obsidian.API.AI;

namespace Obsidian.Entities.AI.Brain;

/// <summary>
/// Vanilla's <c>breeze_attack_entity_sensor</c>: repeats the whole nearest-living scan, then remembers the nearest
/// entity of it that the breeze could attack, or forgets it when there's none.
/// </summary>
internal sealed class BreezeAttackEntitySensor()
    : NearestLivingEntitiesSensor("minecraft:breeze_attack_entity_sensor")
{
    protected override void Scan(in BrainContext context)
    {
        base.Scan(context);

        var memories = context.Memories;
        var mob = context.Mob;
        ILiving? nearest = null;
        if (memories.TryGet(VanillaMemories.Mobs, out var nearby))
            nearest = nearby.FirstOrDefault(entity => !IsCreativeOrSpectator(entity) && IsAttackable(mob, entity));

        if (nearest is null)
            memories.Erase(VanillaMemories.NearestAttackable);
        else
            memories.Set(VanillaMemories.NearestAttackable, nearest);
    }

    private static bool IsCreativeOrSpectator(ILiving entity) =>
        entity is IPlayer { GameMode: GameMode.Creative or GameMode.Spectator };
}
