using Obsidian.API.AI;
using Obsidian.API.World.Generator.RandomSources;

namespace Obsidian.Entities.AI.Brain;

/// <summary>What a <see cref="BrainBehavior.Watcher"/> is told of.</summary>
internal enum BehaviorStep
{
    /// <summary>An attempt to start begins, before its checks and draws.</summary>
    Trying,

    /// <summary>The attempt succeeded, and everything the start does is done.</summary>
    Started,

    /// <summary>It stops, before anything the stop does.</summary>
    Stopping,
}

/// <summary>
/// A brain behaviour, stopped or running, with vanilla's lifecycle: a brain tries to start it while it's stopped and
/// ticks it (or stops it) while it runs, including on the tick it started.
/// </summary>
internal abstract class BrainBehavior(string name)
{
    public string Name { get; } = name;

    public bool IsRunning { get; protected set; }

    /// <summary>
    /// Observes a timed or one-shot behaviour's starts and stops as they happen: for parity replays, which record them
    /// between the draws they cause.
    /// </summary>
    internal Action<BrainBehavior, BehaviorStep>? Watcher { get; set; }

    /// <summary>
    /// The memories a brain registers for the behaviour: those its start conditions name.
    /// </summary>
    public abstract IEnumerable<MemoryKey> Memories { get; }

    public abstract bool TryStart(in BrainContext context);

    public abstract void TickOrStop(in BrainContext context);

    public abstract void Stop(in BrainContext context);

    public override string ToString() => this.Name;

    protected static bool Satisfies(MobMemories memories, IReadOnlyList<(MemoryKey Key, MemoryState State)> conditions)
    {
        foreach (var (key, state) in conditions)
        {
            var met = state switch
            {
                MemoryState.Present => memories.Has(key),
                MemoryState.Absent => memories.IsRegistered(key) && !memories.Has(key),
                _ => memories.IsRegistered(key),
            };
            if (!met)
                return false;
        }
        return true;
    }
}

/// <summary>
/// A behaviour that runs for a duration, like vanilla's Behavior: it starts when its memories and own checks allow,
/// drawing its run time from the level's random even when the time is fixed (Behavior.java:47), and stops when that
/// time is over or it can't go on.
/// </summary>
internal abstract class TimedBehavior(
    string name,
    IReadOnlyList<(MemoryKey Key, MemoryState State)> conditions,
    int minDuration,
    int maxDuration) : BrainBehavior(name)
{
    /// <summary>The last game time it may run at, set when it starts.</summary>
    internal long EndTime { get; private set; }

    public override IEnumerable<MemoryKey> Memories => conditions.Select(condition => condition.Key);

    public sealed override bool TryStart(in BrainContext context)
    {
        this.Watcher?.Invoke(this, BehaviorStep.Trying);
        if (!Satisfies(context.Memories, conditions) || !this.CanStart(context))
            return false;

        this.IsRunning = true;
        var duration = minDuration + context.NextLevelInt(maxDuration + 1 - minDuration);
        this.EndTime = context.GameTime + duration;
        this.Start(context);
        this.Watcher?.Invoke(this, BehaviorStep.Started);
        return true;
    }

    public sealed override void TickOrStop(in BrainContext context)
    {
        var timedOut = this.TimesOut && context.GameTime > this.EndTime;
        if (!timedOut && this.CanContinue(context))
            this.Tick(context);
        else
            this.Stop(context);
    }

    public sealed override void Stop(in BrainContext context)
    {
        this.Watcher?.Invoke(this, BehaviorStep.Stopping);
        this.IsRunning = false;
        this.Finish(context);
    }

    /// <summary>
    /// Whether the behaviour stops once its run time is over. A behaviour that runs for as long as its own checks
    /// allow, such as vanilla's cooldown counter and temptation, says no; it still draws a run time when it starts.
    /// </summary>
    protected virtual bool TimesOut => true;

    /// <summary>The behaviour's own start checks, after its memory conditions; they may draw.</summary>
    protected virtual bool CanStart(in BrainContext context) => true;

    protected virtual void Start(in BrainContext context) { }

    /// <summary>Whether it keeps running; vanilla's default stops it on its first tick.</summary>
    protected virtual bool CanContinue(in BrainContext context) => false;

    protected virtual void Tick(in BrainContext context) { }

    protected virtual void Finish(in BrainContext context) { }
}

/// <summary>
/// A behaviour that acts once when it triggers, like vanilla's OneShot: it runs from its start to the end of the
/// brain's tick and makes no run-time draw. Its memory conditions are checked in order and the first that fails ends
/// the check, as vanilla's BehaviorBuilder does; a condition on an unregistered memory fails.
/// </summary>
internal sealed class OneShotBehavior(
    string name,
    IReadOnlyList<(MemoryKey Key, MemoryState State)> conditions,
    Func<BrainContext, bool> trigger) : BrainBehavior(name)
{
    public override IEnumerable<MemoryKey> Memories => conditions.Select(condition => condition.Key);

    public override bool TryStart(in BrainContext context)
    {
        this.Watcher?.Invoke(this, BehaviorStep.Trying);
        if (!Satisfies(context.Memories, conditions) || !trigger(context))
            return false;

        this.IsRunning = true;
        this.Watcher?.Invoke(this, BehaviorStep.Started);
        return true;
    }

    public override void TickOrStop(in BrainContext context) => this.Stop(context);

    public override void Stop(in BrainContext context)
    {
        this.Watcher?.Invoke(this, BehaviorStep.Stopping);
        this.IsRunning = false;
    }
}

/// <summary>
/// Runs child behaviours, like vanilla's GateBehavior: ordered or shuffled by weight with its own random, and either
/// the first that starts or every one that can. It runs while any child runs; it starts whenever its own conditions
/// hold, so with no child starting it stops on the same tick, erasing its exit memories.
/// </summary>
internal sealed class GateBehavior : BrainBehavior
{
    private readonly IReadOnlyList<(MemoryKey Key, MemoryState State)> conditions;
    private readonly IReadOnlyList<MemoryKey> exitErased;
    private readonly bool shuffled;
    private readonly bool runOne;
    private readonly Func<Mob, bool>? condition;
    private readonly List<Child> children;

    /// <param name="condition">
    /// What must hold of the mob for the gate to start, checked before its children are shuffled, or null for nothing:
    /// vanilla puts the gate a riding piglin looks around with behind a trigger that only fires for a passenger.
    /// </param>
    public GateBehavior(
        string name,
        IReadOnlyList<(MemoryKey Key, MemoryState State)> conditions,
        IReadOnlyList<MemoryKey> exitErased,
        bool shuffled,
        bool runOne,
        IEnumerable<(BrainBehavior Behavior, int Weight)> children,
        Func<Mob, bool>? condition = null) : base(name)
    {
        this.condition = condition;
        this.conditions = conditions;
        this.exitErased = exitErased;
        this.shuffled = shuffled;
        this.runOne = runOne;
        this.children = [.. children.Select(child => new Child(child.Behavior, child.Weight))];
    }

    /// <summary>
    /// The gate's own random, vanilla's ShufflingList random, which a shuffle draws one float per child from.
    /// </summary>
    public IRandomSource Random { get; set; } = new LegacyRandomSource(System.Random.Shared.NextInt64());

    public IEnumerable<BrainBehavior> Children => this.children.Select(child => child.Behavior);

    public override IEnumerable<MemoryKey> Memories =>
        this.conditions
            .Select(condition => condition.Key)
            .Concat(this.children.SelectMany(child => child.Behavior.Memories));

    public override bool TryStart(in BrainContext context)
    {
        if (!Satisfies(context.Memories, this.conditions))
            return false;

        if (this.condition is not null && !this.condition(context.Mob))
            return false;

        this.IsRunning = true;
        if (this.shuffled)
            this.Shuffle();

        foreach (var child in this.children)
        {
            if (child.Behavior.IsRunning)
                continue;

            if (child.Behavior.TryStart(context) && this.runOne)
                break;
        }
        return true;
    }

    public override void TickOrStop(in BrainContext context)
    {
        foreach (var child in this.children)
        {
            if (child.Behavior.IsRunning)
                child.Behavior.TickOrStop(context);
        }

        if (!this.children.Any(child => child.Behavior.IsRunning))
            this.Stop(context);
    }

    public override void Stop(in BrainContext context)
    {
        this.IsRunning = false;
        foreach (var child in this.children)
        {
            if (child.Behavior.IsRunning)
                child.Behavior.Stop(context);
        }

        foreach (var key in this.exitErased)
        {
            context.Memories.Erase(key);
        }
    }

    // ShufflingList.shuffle: each child draws a float and sorts by -pow(float, 1 / weight), a stable sort.
    private void Shuffle()
    {
        foreach (var child in this.children)
        {
            var draw = this.Random.NextFloat();
            var exponent = 1.0f / child.Weight;
            child.Order = -Math.Pow(draw, exponent);
        }

        var sorted = this.children.OrderBy(child => child.Order).ToList();
        this.children.Clear();
        this.children.AddRange(sorted);
    }

    private sealed class Child(BrainBehavior behavior, int weight)
    {
        public BrainBehavior Behavior { get; } = behavior;

        public int Weight { get; } = weight;

        public double Order { get; set; }
    }
}
