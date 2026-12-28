using Obsidian.API.AI;

namespace Obsidian.Entities.AI.Brain;

internal static class CopperPlayerGaze
{
    internal static BrainBehavior Create()
    {
        var untilLook = 0;
        return new OneShotBehavior(
            "look_at_player_sometimes",
            [(VanillaMemories.LookTarget, MemoryState.Absent), (VanillaMemories.VisibleMobs, MemoryState.Present)],
            context =>
            {
                var mob = context.Mob;
                if (!context.Memories.TryGet(VanillaMemories.VisibleMobs, out var visible))
                    return false;

                var player = visible.FindClosest(entity =>
                    entity is IPlayer && (entity.Position - mob.Position).MagnitudeSquared() <= 36);
                if (player is null)
                    return false;

                if (untilLook == 0)
                {
                    untilLook = 39 + context.NextLevelInt(41);
                    return false;
                }

                if (--untilLook != 0)
                    return false;

                context.Memories.Set(VanillaMemories.LookTarget, new PositionTarget.Entity(player, true));
                return true;
            });
    }
}
