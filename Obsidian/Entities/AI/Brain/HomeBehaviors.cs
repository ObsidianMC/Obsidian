using Obsidian.API.AI;

namespace Obsidian.Entities.AI.Brain;

/// <summary>
/// The strolls of a brain mob with a home memory. Each may replace a walk under way, and between its walks it still
/// succeeds without choosing one, which in a gate takes the turn from the other choices.
/// </summary>
internal static class HomeBehaviors
{
    // Vanilla's StrollToPoi writes at most one walk in 80 ticks, and StrollAroundPoi in MIN_TIME_BETWEEN_STROLLS.
    private const long TicksBetweenReturns = 80;
    private const long TicksBetweenStrolls = 180;

    // Vanilla's StrollAroundPoi: STROLL_MAX_XZ_DIST, STROLL_MAX_Y_DIST and its walk target's distance.
    private const int StrollHorizontal = 8;
    private const int StrollVertical = 6;
    private const int StrollCloseEnough = 1;

    /// <summary>
    /// Vanilla's <c>StrollToPoi</c> for the home: walks back to it from less than <paramref name="maxDistance"/>
    /// blocks away.
    /// </summary>
    public static OneShotBehavior StrollToHome(float speed, int closeEnough, int maxDistance) => NearHome(
        "stroll_to_home",
        maxDistance,
        TicksBetweenReturns,
        (_, home) => new WalkTarget(new PositionTarget.Block(home), speed, closeEnough));

    /// <summary>
    /// Vanilla's <c>StrollAroundPoi</c> for the home: less than <paramref name="maxDistance"/> blocks from it, walks to
    /// a random land position near the mob, or drops its walk when there's none. Its search draws from the mob's
    /// random.
    /// </summary>
    public static OneShotBehavior StrollAroundHome(float speed, int maxDistance) => NearHome(
        "stroll_around_home",
        maxDistance,
        TicksBetweenStrolls,
        (mob, _) => RandomPosition.Find(mob, StrollHorizontal, StrollVertical, land: true) is VectorD point
            ? AnimalBehaviors.WalkToBlock(point, speed, StrollCloseEnough)
            : null);

    private static OneShotBehavior NearHome(
        string name,
        int maxDistance,
        long interval,
        Func<PathfinderMob, Vector, WalkTarget?> choose)
    {
        var waitsUntil = 0L;
        return new OneShotBehavior(
            name,
            [(VanillaMemories.WalkTarget, MemoryState.Registered), (VanillaMemories.Home, MemoryState.Present)],
            context =>
            {
                if (context.Mob is not PathfinderMob mob
                    || !context.Memories.TryGet(VanillaMemories.Home, out var home))
                {
                    return false;
                }

                var center = (VectorD)home.Pos + 0.5;
                var isNear = (center - mob.Position).MagnitudeSquared() < (double)maxDistance * maxDistance;
                if (home.Dimension != context.Level.DimensionName || !isNear)
                    return false;

                if (context.GameTime <= waitsUntil)
                    return true;

                context.Memories.Set(VanillaMemories.WalkTarget, choose(mob, home.Pos));
                waitsUntil = context.GameTime + interval;
                return true;
            });
    }
}
