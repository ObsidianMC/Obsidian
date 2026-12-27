using Obsidian.API.AI;
using Obsidian.WorldData.Features;
using Obsidian.WorldData.Fluids;

namespace Obsidian.Entities.AI.Brain;

/// <summary>
/// The brain behaviours only the axolotl has, each matching vanilla's of the same job: playing dead, counting that down
/// and looking for water from land. None of them draws.
/// </summary>
internal static class AxolotlBehaviors
{
    // Vanilla's TryFindWater: the ticks between searches, and what a try before the next one is due pushes it to.
    private const long SearchInterval = 40;
    private const long EarlyTryDelay = 22;

    // Vanilla's closerToCenterThan bound, under which water in a covered block is too near to walk to.
    private const double TooNear = 1.5;

    /// <summary>
    /// Vanilla's <c>ValidatePlayDead</c>: counts the play-dead ticks down, and on the tick after they reach zero
    /// forgets them and who hurt the mob, and goes back to the default activity.
    /// </summary>
    public static OneShotBehavior ValidatePlayDead() => new(
        "validate_play_dead",
        [
            (VanillaMemories.PlayDeadTicks, MemoryState.Present),
            (VanillaMemories.HurtByEntity, MemoryState.Registered),
        ],
        context =>
        {
            var memories = context.Memories;
            memories.TryGet(VanillaMemories.PlayDeadTicks, out var ticks);
            if (ticks > 0)
            {
                memories.Set(VanillaMemories.PlayDeadTicks, ticks - 1);
                return true;
            }

            memories.Erase(VanillaMemories.PlayDeadTicks);
            memories.Erase(VanillaMemories.HurtByEntity);
            context.Mob.Brain!.UseDefaultActivity();
            return true;
        });

    /// <summary>
    /// Vanilla's <c>TryFindWater</c>: out of water, with neither a target nor a walk target, looks at and walks to the
    /// nearest water within <paramref name="range"/> blocks, preferring water open to the air and never straight above
    /// or below. A try before the next search is due only puts it off, so while it's tried every tick it searches once.
    /// </summary>
    public static OneShotBehavior TryFindWater(int range, float speed)
    {
        var nextSearch = 0L;
        return new OneShotBehavior(
            "try_find_water",
            [
                (VanillaMemories.AttackTarget, MemoryState.Absent),
                (VanillaMemories.WalkTarget, MemoryState.Absent),
                (VanillaMemories.LookTarget, MemoryState.Registered),
            ],
            context =>
            {
                var mob = context.Mob;
                var feet = (Vector)mob.Position.Floor();
                if (IsWater(mob, feet))
                    return false;

                if (context.GameTime < nextSearch)
                {
                    nextSearch = context.GameTime + EarlyTryDelay;
                    return true;
                }

                if (FindWater(mob, feet, range) is Vector water)
                {
                    var target = new PositionTarget.Block(water);
                    context.Memories.Set(VanillaMemories.LookTarget, target);
                    context.Memories.Set(VanillaMemories.WalkTarget, new WalkTarget(target, speed, 0));
                }

                nextSearch = context.GameTime + SearchInterval;
                return true;
            });
    }

    /// <summary>Whether the block holds water, a waterlogged one's included.</summary>
    public static bool IsWater(Mob mob, Vector cell) =>
        mob.Terrain.GetBlock(cell) is IBlock block && FluidState.Of(block).IsWater;

    private static Vector? FindWater(Mob mob, Vector feet, int range)
    {
        Vector? covered = null;
        foreach (var cell in FeatureHelpers.WithinManhattan(feet, range, range, range))
        {
            if (cell.X == feet.X && cell.Z == feet.Z || mob.Terrain.GetBlock(cell)?.RegistryId != BlockIds.Water)
                continue;

            if (mob.Terrain.GetBlock(cell + Vector.Up) is { IsAir: true })
                return cell;

            var center = (VectorD)cell + new VectorD(0.5, 0.5, 0.5);
            if (covered is null && (center - mob.Position).MagnitudeSquared() >= TooNear * TooNear)
                covered = cell;
        }

        return covered;
    }
}

/// <summary>
/// Vanilla's <c>PlayDead</c>: hurt by an entity and in water, the mob stops where it is and regenerates for 200 ticks,
/// for as long as it stays in water and plays dead.
/// </summary>
internal sealed class PlayDeadBehavior() : TimedBehavior(
    "play_dead",
    [
        (VanillaMemories.PlayDeadTicks, MemoryState.Present),
        (VanillaMemories.HurtByEntity, MemoryState.Present),
    ],
    RegenerationTicks,
    RegenerationTicks)
{
    private const int RegenerationTicks = 200;

    protected override bool CanStart(in BrainContext context) => context.Mob.InWater;

    protected override void Start(in BrainContext context)
    {
        context.Memories.Erase(VanillaMemories.WalkTarget);
        context.Memories.Erase(VanillaMemories.LookTarget);
        context.Mob.AddPotionEffect(
            (int)PotionEffect.Regeneration - 1,
            RegenerationTicks,
            effect: EntityEffectFlags.ShowParticles | EntityEffectFlags.ShowIcon);
    }

    protected override bool CanContinue(in BrainContext context) =>
        context.Mob.InWater && context.Memories.Has(VanillaMemories.PlayDeadTicks);
}
