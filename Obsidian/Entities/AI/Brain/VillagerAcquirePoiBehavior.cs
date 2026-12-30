using Obsidian.API.AI;
using Obsidian.WorldData;

namespace Obsidian.Entities.AI.Brain;

/// <summary>
/// Vanilla's <c>AcquirePoi</c>: every 20 to 39 ticks, looks for a free point of interest within 48 blocks that the mob
/// can walk to, takes a ticket of it and remembers it. Each search tries the five closest at once. One that can't be
/// reached is left alone for a while, longer each time.
/// </summary>
/// <remarks>
/// Every draw comes from the level's random: one for the first search's time and one for the next search's as each
/// begins, then one for each place whose wait is set or extended, in the orders of <see cref="VisitOrder"/>.
/// </remarks>
/// <param name="name">Vanilla's name of the control, and its subject.</param>
/// <param name="conditions">The memories that must be absent, the claim's own among them.</param>
/// <param name="claim">The memory a found place is kept in.</param>
/// <param name="types">The types to look for.</param>
/// <param name="adultsOnly">Whether a baby doesn't look.</param>
/// <param name="acquiredEvent">The entity event to send once a place is taken, or null for none.</param>
/// <param name="accepts">
/// What else must hold of a place. It's asked of the five closest only, so one it refuses isn't replaced.
/// </param>
internal sealed class AcquirePoiBehavior(
    string name,
    IReadOnlyList<(MemoryKey Key, MemoryState State)> conditions,
    MemoryKey<GlobalPos> claim,
    Func<PoiType, bool> types,
    bool adultsOnly,
    byte? acquiredEvent = null,
    Func<AbstractLevel, Vector, bool>? accepts = null) : BrainBehavior(name)
{
    private const int Range = 48;
    private const int BatchSize = 5;
    private const int ScanInterval = 20;

    private readonly Dictionary<Vector, RetryMarker> markers = [];

    public override IEnumerable<MemoryKey> Memories => conditions.Select(condition => condition.Key);

    /// <summary>The game time of the next search, or 0 before the first is set.</summary>
    internal long NextScan { get; private set; }

    /// <summary>The places that couldn't be reached, with when each may be tried again.</summary>
    internal IReadOnlyDictionary<Vector, RetryMarker> Markers => this.markers;

    /// <summary>The orders places are visited in, which a replay sets to the recorded ones.</summary>
    internal PoiVisitOrder VisitOrder { get; set; } = new();

    public override bool TryStart(in BrainContext context)
    {
        if (!Satisfies(context.Memories, conditions) || !this.IsDue(context))
            return false;

        this.Search(context);
        this.IsRunning = true;
        return true;
    }

    public override void TickOrStop(in BrainContext context) => this.Stop(context);

    public override void Stop(in BrainContext context) => this.IsRunning = false;

    private bool IsDue(in BrainContext context)
    {
        if (adultsOnly && context.Mob is IAgeable { IsBaby: true })
            return false;

        if (this.NextScan == 0)
        {
            this.NextScan = context.GameTime + context.NextLevelInt(ScanInterval);
            return false;
        }

        if (context.GameTime < this.NextScan)
            return false;

        this.NextScan = context.GameTime + ScanInterval + context.NextLevelInt(ScanInterval);
        return true;
    }

    private void Search(in BrainContext context)
    {
        var batch = this.FindBatch(context);
        var path = PoiPaths.Find(context.Mob, batch);
        if (path is { ReachedTarget: true, Target: Vector target })
        {
            this.Take(context, target);
            return;
        }

        foreach (var poi in this.VisitOrder.Failed(batch))
        {
            if (!this.markers.ContainsKey(poi.Position))
                this.markers.Add(poi.Position, RetryMarker.After(default, context));
        }
    }

    // The five closest free places whose wait is over, without those that aren't fit. A place's wait is extended as
    // it's looked at, before it's known whether it's among the five.
    private List<Poi> FindBatch(BrainContext context)
    {
        foreach (var (position, marker) in this.markers)
        {
            if (!marker.IsKept(context.GameTime))
                this.markers.Remove(position);
        }

        var feet = (Vector)context.Mob.Position.Floor();
        var found = context.Level.Pois.InRange(feet, Range, types, PoiOccupancy.HasSpace);
        var closest = this.VisitOrder.Checked(found)
            .Where(poi => this.MayTry(poi.Position, context))
            .OrderBy(poi => (poi.Position - feet).MagnitudeSquared())
            .Take(BatchSize)
            .ToList();

        this.VisitOrder.OnBatch(closest);
        return [.. closest.Where(poi => accepts is null || accepts(context.Level, poi.Position))];
    }

    private bool MayTry(Vector position, in BrainContext context)
    {
        if (!this.markers.TryGetValue(position, out var marker))
            return true;

        if (context.GameTime < marker.Next)
            return false;

        this.markers[position] = RetryMarker.After(marker, context);
        return true;
    }

    // The claim is remembered even if the ticket went to another in the meantime, as vanilla's is.
    private void Take(in BrainContext context, Vector target)
    {
        var pois = context.Level.Pois;
        if (pois.Find(target) is null)
            return;

        pois.Take(target, radius: 1, types, (_, position) => position == target);
        context.Memories.Set(claim, new GlobalPos { Dimension = context.Level.DimensionName, Pos = target });
        if (acquiredEvent is byte sent)
            context.Mob.SendEntityEvent(sent);

        this.markers.Clear();
    }

    /// <summary>
    /// When a place was last tried, the game time it may be tried again from, and the wait between them.
    /// </summary>
    internal readonly record struct RetryMarker(long Previous, long Next, int Delay)
    {
        private const int MinIncrease = 40;
        private const int IncreaseSpread = 40;
        private const int MaxDelay = 400;

        /// <summary>
        /// The marker of a place tried now, given its last one or the default for none: each try waits 40 to 79 ticks
        /// longer than the one before, up to 400.
        /// </summary>
        public static RetryMarker After(RetryMarker last, in BrainContext context)
        {
            var increase = MinIncrease + context.NextLevelInt(IncreaseSpread);
            var delay = Math.Min(last.Delay + increase, MaxDelay);
            return new RetryMarker(context.GameTime, context.GameTime + delay, delay);
        }

        /// <summary>Whether the place was tried too lately to be forgotten.</summary>
        public bool IsKept(long gameTime) => gameTime - this.Previous < MaxDelay;
    }
}

/// <summary>
/// The orders an <see cref="AcquirePoiBehavior"/> visits places in where vanilla takes them from hash tables of objects
/// without a fixed hash, so that they differ from run to run. They decide which place gets which random draw. This
/// uses the order the places were found in. A replay overrides it to give the recorded run's.
/// </summary>
internal class PoiVisitOrder
{
    /// <summary>The order the places found are asked whether they may be tried yet in.</summary>
    public virtual IEnumerable<Poi> Checked(IEnumerable<Poi> found) => found;

    /// <summary>Tells which places were chosen, the closest first, before the unfit ones are left out.</summary>
    public virtual void OnBatch(IReadOnlyList<Poi> closest)
    {
    }

    /// <summary>The order the places of a batch that couldn't be reached get their waits in.</summary>
    public virtual IEnumerable<Poi> Failed(IReadOnlyList<Poi> batch) => batch;
}

/// <summary>Paths to whichever of several points of interest is reached first.</summary>
internal static class PoiPaths
{
    /// <summary>
    /// Vanilla's <c>findPathToPois</c>: one search for all of them, which ends as near as the widest valid range among
    /// their types. Null without any, or when the mob can't path.
    /// </summary>
    public static MobPath? Find(Mob mob, IReadOnlyCollection<Poi> pois)
    {
        if (pois.Count == 0)
            return null;

        var reach = Math.Max(1, pois.Max(poi => poi.Type.ValidRange));
        Vector[] targets = [.. pois.Select(poi => poi.Position)];
        return mob.NavigationBackend.ProbePaths(targets, reach);
    }
}
