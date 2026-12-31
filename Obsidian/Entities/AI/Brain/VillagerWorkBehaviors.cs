using Obsidian.API.AI;

namespace Obsidian.Entities.AI.Brain;

/// <summary>How a villager moves about its workstation between the times it works there.</summary>
internal static class VillagerWorkBehaviors
{
    private const float StrollSpeed = 0.4f;

    // Vanilla's StrollToPoi and StrollAroundPoi: how near the workstation the villager has to be, and how long after a
    // stroll the next one may start.
    private const double StrollToDistance = 10;
    private const int StrollToInterval = 80;
    private const double StrollAroundDistance = 4;
    private const int StrollAroundInterval = 180;

    // The same of vanilla's StrollToPoiList.
    private const double SecondaryStrollDistance = 6;
    private const int SecondaryStrollInterval = 100;

    // How far a stroll around the workstation looks for a place.
    private const int StrollHorizontal = 8;
    private const int StrollVertical = 6;

    private static readonly (MemoryKey Key, MemoryState State)[] secondaryConditions =
    [
        (VanillaMemories.WalkTarget, MemoryState.Registered),
        (VanillaMemories.SecondaryJobSite, MemoryState.Present),
        (VanillaMemories.JobSite, MemoryState.Present),
    ];

    private static readonly (MemoryKey Key, MemoryState State)[] conditions =
    [
        (VanillaMemories.WalkTarget, MemoryState.Registered),
        (VanillaMemories.JobSite, MemoryState.Present),
    ];

    /// <summary>
    /// Vanilla's <c>StrollToPoi</c>: walks up to the workstation from nearby. Between two walks it only takes the
    /// turn.
    /// </summary>
    public static OneShotBehavior StrollToJobSite()
    {
        var waitsUntil = 0L;
        return new OneShotBehavior(
            "stroll_to_poi:job_site",
            conditions,
            context =>
            {
                if (!IsNearJobSite(context, StrollToDistance, out var site))
                    return false;

                if (context.GameTime <= waitsUntil)
                    return true;

                var target = new WalkTarget(new PositionTarget.Block(site), StrollSpeed, 1);
                context.Memories.Set(VanillaMemories.WalkTarget, target);
                waitsUntil = context.GameTime + StrollToInterval;
                return true;
            });
    }

    /// <summary>
    /// Vanilla's <c>StrollAroundPoi</c>: beside the workstation, walks to a random place on land around the villager,
    /// or stops its walk if there's none. Between two strolls it only takes the turn. The search draws from the
    /// mob's random.
    /// </summary>
    public static OneShotBehavior StrollAroundJobSite() =>
        StrollAround("job_site", VanillaMemories.JobSite, StrollAroundDistance);

    /// <summary>
    /// <see cref="StrollAroundJobSite"/> for another place, within <paramref name="distance"/> of it.
    /// </summary>
    public static OneShotBehavior StrollAround(string name, MemoryKey<GlobalPos> place, double distance)
    {
        var waitsUntil = 0L;
        return new OneShotBehavior(
            $"stroll_around_poi:{name}",
            [(VanillaMemories.WalkTarget, MemoryState.Registered), (place, MemoryState.Present)],
            context =>
            {
                if (context.Mob is not PathfinderMob mob || !IsNearPlace(context, place, distance, out _))
                    return false;

                if (context.GameTime <= waitsUntil)
                    return true;

                var destination = RandomPosition.Find(mob, StrollHorizontal, StrollVertical, land: true);
                context.Memories.Set(
                    VanillaMemories.WalkTarget,
                    destination is VectorD found ? AnimalBehaviors.WalkToBlock(found, StrollSpeed, 1) : null);
                waitsUntil = context.GameTime + StrollAroundInterval;
                return true;
            });
    }

    /// <summary>
    /// Vanilla's <c>StrollToPoiList</c>: near the workstation, walks to one of the other blocks its profession works
    /// on. The level's random picks it on every try, before anything else is asked. Between two walks it only takes the
    /// turn.
    /// </summary>
    public static OneShotBehavior StrollToSecondaryJobSite(float speed)
    {
        var waitsUntil = 0L;
        return new OneShotBehavior(
            "stroll_to_poi_list:secondary_job_site",
            secondaryConditions,
            context =>
            {
                if (!context.Memories.TryGet(VanillaMemories.SecondaryJobSite, out var sites)
                    || !context.Memories.TryGet(VanillaMemories.JobSite, out var workstation)
                    || sites.Count == 0)
                {
                    return false;
                }

                // As in vanilla, only the picked block's dimension counts, not the workstation's.
                var site = sites[context.NextLevelInt(sites.Count)];
                if (site.Dimension != context.Level.DimensionName
                    || !VillagerPoiBehaviors.IsNear(context.Mob, workstation.Pos, SecondaryStrollDistance))
                {
                    return false;
                }

                if (context.GameTime <= waitsUntil)
                    return true;

                var target = new WalkTarget(new PositionTarget.Block(site.Pos), speed, 1);
                context.Memories.Set(VanillaMemories.WalkTarget, target);
                waitsUntil = context.GameTime + SecondaryStrollInterval;
                return true;
            });
    }

    /// <summary>
    /// Whether the mob is within the distance of the middle of its workstation, in the same dimension.
    /// </summary>
    internal static bool IsNearJobSite(in BrainContext context, double distance, out Vector position) =>
        IsNearPlace(context, VanillaMemories.JobSite, distance, out position);

    /// <summary><see cref="IsNearJobSite"/> for the place another memory holds.</summary>
    internal static bool IsNearPlace(
        in BrainContext context,
        MemoryKey<GlobalPos> place,
        double distance,
        out Vector position)
    {
        position = default;
        if (!context.Memories.TryGet(place, out var site)
            || site.Dimension != context.Level.DimensionName)
        {
            return false;
        }

        position = site.Pos;
        return VillagerPoiBehaviors.IsNear(context.Mob, position, distance);
    }
}

/// <summary>
/// Vanilla's <c>WorkAtPoi</c>, and for a farmer its <c>WorkAtComposter</c>: every 300 ticks or later, at an even
/// chance each try, a villager at its workstation works there for 60 ticks, which restocks its offers if that's due.
/// The chance and its fixed run time draw from the level's random. A farmer first bakes and composts (see
/// <see cref="VillagerComposting"/>).
/// </summary>
/// <remarks>
/// Vanilla also writes the time to a memory its villager's brain doesn't have, which leaves nothing.
/// </remarks>
internal sealed class WorkAtJobSiteBehavior(bool isFarmer) : TimedBehavior(
    isFarmer ? "work_at_composter" : "work_at_poi",
    [
        (VanillaMemories.JobSite, MemoryState.Present),
        (VanillaMemories.LookTarget, MemoryState.Registered),
    ],
    Duration,
    Duration)
{
    private const int Duration = 60;
    private const int CheckInterval = 300;
    private const double WorkDistance = 1.73;

    /// <summary>
    /// The game time of the last try that won its roll, wherever the villager was, or 0 before the first.
    /// </summary>
    internal long LastCheck { get; private set; }

    protected override bool CanStart(in BrainContext context)
    {
        if (context.GameTime - this.LastCheck < CheckInterval || context.NextLevelInt(2) != 0)
            return false;

        this.LastCheck = context.GameTime;
        return VillagerWorkBehaviors.IsNearJobSite(context, WorkDistance, out _);
    }

    protected override void Start(in BrainContext context)
    {
        if (context.Mob is not Villager villager
            || !context.Memories.TryGet(VanillaMemories.JobSite, out var site))
        {
            return;
        }

        context.Memories.Set(VanillaMemories.LookTarget, new PositionTarget.Block(site.Pos));
        villager.PlayWorkSound();
        if (isFarmer)
            VillagerComposting.WorkAt(context.Level, villager, site.Pos);

        // A customer's clicks change the same offers from another thread, so with a menu open they take turns.
        if (villager.TradeMenu is MerchantContainer menu)
        {
            villager.Brain!.Defer(() => menu.ChangeOffersAsync(villager.RestockForCustomer));
            return;
        }

        if (villager.ShouldRestock())
            villager.Restock();
    }

    protected override bool CanContinue(in BrainContext context) =>
        VillagerWorkBehaviors.IsNearJobSite(context, WorkDistance, out _);
}
