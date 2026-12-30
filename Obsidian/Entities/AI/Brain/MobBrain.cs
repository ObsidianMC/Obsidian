using Microsoft.Extensions.Logging;
using Obsidian.API.AI;
using Obsidian.WorldData;
using System.Collections.Concurrent;
using System.Runtime.Loader;

namespace Obsidian.Entities.AI.Brain;

/// <summary>
/// A mob's brain, vanilla's alternative to goals: sensors fill memories, and the behaviours of its core activity and
/// one other run on them. It keeps its memories in the mob's <see cref="Mob.MemoryStore"/>.
/// </summary>
/// <remarks>
/// Building one draws each sensor's first delay from the mob's random, in the order the sensors are given, as
/// vanilla's constructor does; a mob builds its brain again, and draws again, when it loads. Plugins add behaviours
/// and sensors through <see cref="IMobBrain"/>, after the brain's own, from any thread: each addition is queued and
/// joins the brain, its memories registered, at the start of the brain's next tick on the level's thread. An addition
/// whose plugin is unloading is refused, and one whose registration throws is logged and dropped.
/// </remarks>
internal sealed partial class MobBrain : IMobBrain
{
    private readonly List<BrainSensor> sensors;

    // What plugins added, from any thread, which joins the brain at the start of its next tick (ApplyPendingAdds).
    private readonly ConcurrentQueue<PendingAdd> pendingAdds = new();

    // The running behaviours a tick collects before ticking them, reused across ticks.
    private readonly List<BrainBehavior> running = [];

    // The work a behaviour deferred (a change of target, an attack), which runs before the next behaviour does.
    private readonly Queue<Func<ValueTask>> deferred = new();

    // Vanilla's TreeMap of priorities, each a HashMap of activities to their behaviours in insertion order.
    private readonly SortedDictionary<int, PriorityActivities> byPriority = [];
    private long nextActivityInsertion;

    // The order a species' own table gives a priority's activities, or null to order them as Java's HashMap does.
    private readonly IReadOnlyDictionary<int, BrainActivity[]>? activityOrder;

    private readonly Dictionary<BrainActivity, IReadOnlyList<(MemoryKey Key, MemoryState State)>> requirements = [];
    private readonly Dictionary<BrainActivity, IReadOnlyList<MemoryKey>> exitErased = [];
    private readonly HashSet<BrainActivity> active = [];

    private BrainActivity defaultActivity = BrainActivity.Idle;

    /// <param name="activityOrder">
    /// The order the activities run in at each priority, pinned as data, or null to work it out from their hashes. An
    /// activity the table doesn't list at a priority goes after those it does.
    /// </param>
    public MobBrain(
        Mob mob,
        IEnumerable<BrainSensor> sensors,
        IEnumerable<ActivityGraph> activities,
        IReadOnlyDictionary<int, BrainActivity[]>? activityOrder = null)
    {
        this.Mob = mob;
        this.activityOrder = activityOrder;
        this.sensors = [.. sensors];
        foreach (var sensor in this.sensors)
        {
            sensor.DelayStart(mob.Random);
            foreach (var key in sensor.Memories)
            {
                mob.MemoryStore.Register(key);
            }
        }

        foreach (var activity in activities)
        {
            this.Add(activity);
        }
        this.UseDefaultActivity();
    }

    public Mob Mob { get; }

    /// <summary>
    /// The activity the brain runs besides core, or null when it runs core alone.
    /// </summary>
    public BrainActivity? Activity => this.active.FirstOrDefault(activity => activity != BrainActivity.Core);

    /// <summary>
    /// The activity the brain falls back to.
    /// </summary>
    public BrainActivity DefaultActivity
    {
        get => this.defaultActivity;
        set => this.defaultActivity = value;
    }

    /// <summary>
    /// The running behaviours, in the order the brain ticks them: by priority, then activity, then insertion.
    /// </summary>
    public IEnumerable<BrainBehavior> Running => this.Behaviors().Where(behavior => behavior.IsRunning);

    /// <summary>
    /// Where each running behaviour sits, in the order <see cref="Running"/> gives them: its priority, its activity,
    /// and its index among that activity's behaviours at that priority.
    /// </summary>
    public IEnumerable<(int Priority, BrainActivity Activity, int Index)> RunningSlots()
    {
        foreach (var (priority, activities) in this.byPriority)
        {
            foreach (var (activity, behaviors, _) in activities.Entries)
            {
                for (var index = 0; index < behaviors.Count; index++)
                {
                    if (behaviors[index].IsRunning)
                        yield return (priority, activity, index);
                }
            }
        }
    }

    /// <summary>
    /// Whether plugins' additions are queued, to join the brain at the start of its next tick.
    /// </summary>
    public bool HasPendingAdds => !this.pendingAdds.IsEmpty;

    /// <summary>
    /// Runs one brain tick, like vanilla's Brain.tick, after the queued additions join: memories expire, sensors tick
    /// in order, every stopped behaviour of the active activities tries to start, then every running behaviour ticks,
    /// those that started this tick included, whichever activity they belong to. An attack target whose time ran out
    /// is erased, and the work a behaviour deferred runs, before anything after it, so the rest of the tick sees it
    /// as vanilla's sees its memory write. Without such work it completes synchronously.
    /// </summary>
    /// <returns>
    /// Whether the tick ran to its end. A plugin's code in a behaviour's deferred work may kill the mob, remove it,
    /// move it to another level or disable its AI: nothing after that work runs, and the caller must end the mob's AI
    /// tick too.
    /// </returns>
    public async ValueTask<bool> TickAsync(long gameTime)
    {
        this.ApplyPendingAdds();

        var context = new BrainContext(this.Mob, (AbstractLevel)this.Mob.Level, gameTime);
        try
        {
            if (this.Mob.MemoryStore.Tick())
                this.ChangeTarget(null, TargetReason.Forgotten);

            if (!await this.RunDeferredAsync(context.Level))
                return false;

            foreach (var sensor in this.sensors)
            {
                sensor.Tick(context);
            }

            if (!await this.StartStoppedAsync(context))
                return false;

            // Vanilla collects the running behaviours before ticking any of them.
            this.CollectRunning();
            foreach (var behavior in this.running)
            {
                behavior.TickOrStop(context);
                if (!await this.RunDeferredAsync(context.Level))
                    return false;
            }

            return true;
        }
        finally
        {
            this.running.Clear();
            this.deferred.Clear();
        }
    }

    /// <summary>
    /// Runs one brain tick, as <see cref="TickAsync"/> does, for a brain whose behaviours defer nothing that awaits.
    /// </summary>
    /// <exception cref="InvalidOperationException">The tick didn't complete synchronously.</exception>
    public void Tick(long gameTime)
    {
        var tick = this.TickAsync(gameTime);
        if (!tick.IsCompleted)
            throw new InvalidOperationException("The brain's tick awaited work; run it with TickAsync.");

        tick.GetAwaiter().GetResult();
    }

    /// <summary>
    /// Changes the mob's target from a behaviour, as vanilla's behaviours write the attack-target memory: through the
    /// mob's cancellable target path, right after the behaviour, before the brain goes on. It's dropped when anything
    /// else changed the target since this call, such as the event's handler setting another one. If a handler cancels
    /// a <see cref="TargetReason.Forgotten"/> clear, the mob keeps the target and isn't asked again until its next tick.
    /// </summary>
    /// <param name="erasedOnChange">A memory to erase once the change went through; a dropped change leaves it.</param>
    public void ChangeTarget(ILiving? target, TargetReason reason, MemoryKey? erasedOnChange = null)
    {
        var mob = this.Mob;
        var revision = mob.TargetRevision;
        this.Defer(async () =>
        {
            var changed = await mob.TryChangeTargetAsync(target, reason, revision);
            if (changed && erasedOnChange is not null)
                mob.MemoryStore.Erase(erasedOnChange);
        });
    }

    /// <summary>
    /// Runs <paramref name="work"/>, which may await a plugin's event, once the behaviour that asks for it returns and
    /// before the brain goes on, as vanilla's behaviours act within their own call.
    /// </summary>
    public void Defer(Func<ValueTask> work) => this.deferred.Enqueue(work);

    // Runs the deferred work, and returns whether the mob may go on with the tick it began in level. Only deferred work
    // can await a plugin, so without any the mob is as the tick last saw it. The mob runs what its activity choice
    // deferred, too.
    internal async ValueTask<bool> RunDeferredAsync(AbstractLevel level)
    {
        while (this.deferred.TryDequeue(out var work))
        {
            await work();
            if (!this.Mob.CanGoOnIn(level))
                return false;
        }

        return true;
    }

    // Fills the reused list with the running behaviours in Running's order, without an iterator.
    private void CollectRunning()
    {
        this.running.Clear();
        foreach (var activities in this.byPriority.Values)
        {
            foreach (var (_, behaviors, _) in activities.Entries)
            {
                foreach (var behavior in behaviors)
                {
                    if (behavior.IsRunning)
                        this.running.Add(behavior);
                }
            }
        }
    }

    public IReadOnlyList<string> Activities =>
        [.. this.requirements.Keys.Select(activity => $"minecraft:{activity.Name}")];

    public void AddBehavior(string activity, int priority, MobBehavior behavior)
    {
        ArgumentNullException.ThrowIfNull(activity);
        ArgumentNullException.ThrowIfNull(behavior);

        var target = this.requirements.Keys.FirstOrDefault(known => $"minecraft:{known.Name}" == activity)
            ?? throw new ArgumentException(
                $"The brain has no activity {activity}; it has {string.Join(", ", this.Activities)}.",
                nameof(activity));

        // The owner is found here, on the caller's flow; the rest waits for the level's thread.
        var added = new PluginBehavior(behavior);
        if (added.Owner.IsClosing)
            return;

        this.pendingAdds.Enqueue(new PendingAdd(added.Owner, added, target, priority, null));
    }

    public void AddSensor(MobSensor sensor)
    {
        ArgumentNullException.ThrowIfNull(sensor);

        var added = new PluginSensor(sensor);
        if (added.Owner.IsClosing)
            return;

        this.pendingAdds.Enqueue(new PendingAdd(added.Owner, null, null, 0, added));
    }

    /// <summary>
    /// Drops the behaviours and sensors whose code is in <paramref name="context"/>, an unloading plugin's, and those
    /// that plugin added, queued ones included, without calling them: its running behaviours stop without their Stop.
    /// Run on the level's thread, between brain ticks.
    /// </summary>
    public void ReleasePluginParts(AssemblyLoadContext context)
    {
        // The unloading plugin's queued additions go now, unapplied; the others stay queued.
        var queued = this.pendingAdds.Count;
        while (queued-- > 0 && this.pendingAdds.TryDequeue(out var add))
        {
            if (add.Owner.Context != context)
                this.pendingAdds.Enqueue(add);
        }

        this.sensors.RemoveAll(sensor => sensor is PluginSensor plugin && plugin.Owner.Context == context);

        foreach (var activities in this.byPriority.Values)
        {
            foreach (var (_, behaviors, _) in activities.Entries)
            {
                behaviors.RemoveAll(behavior => behavior is PluginBehavior plugin && plugin.Owner.Context == context);
            }

            activities.Entries.RemoveAll(entry => entry.Behaviors.Count == 0);
        }

        var emptyPriorities = this.byPriority
            .Where(entry => entry.Value.Entries.Count == 0)
            .Select(entry => entry.Key)
            .ToList();
        foreach (var priority in emptyPriorities)
        {
            this.byPriority.Remove(priority);
        }
    }

    /// <summary>
    /// Switches to the first activity whose memory conditions hold, like vanilla's setActiveActivityToFirstValid.
    /// </summary>
    public void SetFirstValidActivity(IEnumerable<BrainActivity> activities)
    {
        foreach (var activity in activities)
        {
            if (this.RequirementsMet(activity))
            {
                this.SetActivity(activity);
                return;
            }
        }
    }

    /// <summary>
    /// Switches to <paramref name="activity"/> when its memory conditions hold, or to the default activity when they
    /// don't, like vanilla's setActiveActivityIfPossible. A behaviour may call it while the brain starts behaviours.
    /// </summary>
    public void SetActivityIfPossible(BrainActivity activity)
    {
        if (this.RequirementsMet(activity))
            this.SetActivity(activity);
        else
            this.UseDefaultActivity();
    }

    /// <summary>
    /// Whether the brain is running <paramref name="activity"/>, like vanilla's isActive.
    /// </summary>
    public bool IsActive(BrainActivity activity) => this.active.Contains(activity);

    /// <summary>
    /// Every activity the brain is running, core included, in no particular order. Parity replays compare it with
    /// vanilla's active set.
    /// </summary>
    internal IReadOnlyCollection<BrainActivity> ActiveActivities => this.active;

    public void UseDefaultActivity() => this.SetActivity(this.defaultActivity);

    // Vanilla's startEachNonRunningBehavior checks whether an activity is active once for each priority it has
    // behaviours at, then tries every stopped one of them, so a behaviour that switches activity as it starts doesn't
    // stop the rest of its priority's behaviours from trying. Returns whether the mob may go on with the tick.
    private async ValueTask<bool> StartStoppedAsync(BrainContext context)
    {
        foreach (var activities in this.byPriority.Values)
        {
            foreach (var (activity, behaviors, _) in activities.Entries)
            {
                if (!this.active.Contains(activity))
                    continue;

                foreach (var behavior in behaviors)
                {
                    if (behavior.IsRunning)
                        continue;

                    behavior.TryStart(context);
                    if (!await this.RunDeferredAsync(context.Level))
                        return false;
                }
            }
        }

        return true;
    }

    // Leaving an activity erases its exit memories; its running behaviours stop through their own checks.
    private void SetActivity(BrainActivity activity)
    {
        if (this.active.Contains(activity))
            return;

        foreach (var previous in this.active)
        {
            if (previous == activity || !this.exitErased.TryGetValue(previous, out var erased))
                continue;

            foreach (var key in erased)
            {
                this.Mob.MemoryStore.Erase(key);
            }
        }

        this.active.Clear();
        this.active.Add(BrainActivity.Core);
        this.active.Add(activity);
    }

    private bool RequirementsMet(BrainActivity activity)
    {
        if (!this.requirements.TryGetValue(activity, out var conditions))
            return false;

        var memories = this.Mob.MemoryStore;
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

    private void Add(ActivityGraph graph)
    {
        this.requirements[graph.Activity] = graph.Conditions;
        if (graph.ExitErased.Count > 0)
            this.exitErased[graph.Activity] = graph.ExitErased;

        foreach (var (priority, behavior) in graph.Behaviors)
        {
            this.RegisterMemories(behavior.Memories);
            this.AddBehavior(graph.Activity, priority, behavior);
        }
    }

    private void AddBehavior(BrainActivity activity, int priority, BrainBehavior behavior)
    {
        if (!this.byPriority.TryGetValue(priority, out var activities))
        {
            activities = new();
            this.byPriority.Add(priority, activities);
        }

        var entries = activities.Entries;
        var needsSort = entries.Count > activities.Capacity * 3 / 4;
        if (needsSort)
            activities.Capacity *= 2;

        var index = entries.FindIndex(entry => entry.Activity == activity);
        if (index < 0)
        {
            index = entries.Count;
            entries.Add((activity, [], this.nextActivityInsertion++));
            needsSort = true;
        }
        entries[index].Behaviors.Add(behavior);
        if (!needsSort)
            return;

        if (this.activityOrder is null)
            SortLikeJavaHashMap(activities);
        else
            SortAsPinned(activities, this.activityOrder.GetValueOrDefault(priority) ?? []);
    }

    private void RegisterMemories(IEnumerable<MemoryKey> keys)
    {
        foreach (var key in keys)
        {
            this.Mob.MemoryStore.Register(key);
        }
    }

    // Adds the additions queued when it starts, on the level's thread between ticks; those queued meanwhile wait for
    // the next tick.
    private void ApplyPendingAdds()
    {
        var queued = this.pendingAdds.Count;
        while (queued-- > 0 && this.pendingAdds.TryDequeue(out var add))
        {
            this.TryApply(add);
        }
    }

    // Adds one queued addition in a call into its plugin, registering its memories. One whose plugin is unloading is
    // dropped, so that none joins after its mobs dropped its parts or keeps it loaded. Registering can run a plugin
    // codec's decoder: if anything throws, it's logged and the addition is dropped with the memories it registered.
    private void TryApply(PendingAdd add)
    {
        if (add.Owner.IsClosing)
            return;

        using var call = add.Owner.Enter(out var allowed);
        if (!allowed)
            return;

        var memories = this.Mob.MemoryStore;
        var registered = new List<MemoryKey>();
        try
        {
            var keys = add.Behavior is not null ? add.Behavior.Memories : add.Sensor!.Memories;
            foreach (var key in keys)
            {
                if (memories.IsRegistered(key))
                    continue;

                registered.Add(key);
                memories.Register(key);
            }

            if (add.Behavior is not null)
                this.AddBehavior(add.Activity!, add.Priority, add.Behavior);
            else
                this.sensors.Add(add.Sensor!);
        }
        catch (Exception exception)
        {
            memories.Unregister(registered);
            var kind = add.Behavior is not null ? "behaviour" : "sensor";
            AddFailed(((AbstractLevel)this.Mob.Level).Logger, exception, kind);
        }
    }

    private IEnumerable<(BrainActivity Activity, BrainBehavior Behavior)> Entries()
    {
        foreach (var activities in this.byPriority.Values)
        {
            foreach (var (activity, behaviors, _) in activities.Entries)
            {
                foreach (var behavior in behaviors)
                {
                    yield return (activity, behavior);
                }
            }
        }
    }

    /// <summary>
    /// Every behaviour the brain holds, running or not, in the order <see cref="Running"/> gives them.
    /// </summary>
    internal IEnumerable<BrainBehavior> Behaviors() => this.Entries().Select(entry => entry.Behavior);

    /// <summary>
    /// Every behaviour the brain holds with where it sits, as <see cref="RunningSlots"/> gives the running ones.
    /// </summary>
    internal IEnumerable<(int Priority, BrainActivity Activity, int Index, BrainBehavior Behavior)> Slots()
    {
        foreach (var (priority, activities) in this.byPriority)
        {
            foreach (var (activity, behaviors, _) in activities.Entries)
            {
                for (var index = 0; index < behaviors.Count; index++)
                {
                    yield return (priority, activity, index, behaviors[index]);
                }
            }
        }
    }

    /// <summary>
    /// The activity the brain holds <paramref name="behavior"/> under, or null for one that isn't the brain's own.
    /// </summary>
    internal BrainActivity? ActivityOf(BrainBehavior behavior) =>
        this.Entries().FirstOrDefault(entry => entry.Behavior == behavior).Activity;

    /// <summary>
    /// The brain's sensors, in the order they tick.
    /// </summary>
    internal IReadOnlyList<BrainSensor> Sensors => this.sensors;

    internal IEnumerable<(int Priority, IEnumerable<BrainActivity> Activities)> ActivityOrder() =>
        this.byPriority.Select(entry => (entry.Key, entry.Value.Entries.Select(slot => slot.Activity)));

    // A behaviour or a sensor a plugin added, waiting for the brain's next tick.
    private readonly record struct PendingAdd(
        PluginPartOwner Owner,
        PluginBehavior? Behavior,
        BrainActivity? Activity,
        int Priority,
        PluginSensor? Sensor);

    // Orders a priority's activities as Java's HashMap iterates them: by bucket ((h ^ h >>> 16) & (capacity - 1)),
    // then newest to oldest within a bucket. Brain.addActivity calls computeIfAbsent, which doubles the table
    // before looking up the key if it is already over three quarters full, then inserts new keys at the bucket head.
    // Resizing splits buckets without reordering their entries. Stock graphs are too small to treeify a bucket.
    private static void SortLikeJavaHashMap(PriorityActivities activities)
    {
        var capacity = activities.Capacity;
        activities.Entries.Sort((left, right) =>
        {
            var leftBucket = Bucket(left.Activity.JavaHash, capacity);
            var rightBucket = Bucket(right.Activity.JavaHash, capacity);
            var order = leftBucket.CompareTo(rightBucket);
            return order != 0 ? order : right.Insertion.CompareTo(left.Insertion);
        });
    }

    private static void SortAsPinned(PriorityActivities activities, BrainActivity[] pinned)
    {
        int Place(BrainActivity activity)
        {
            var place = Array.IndexOf(pinned, activity);
            return place < 0 ? int.MaxValue : place;
        }

        activities.Entries.Sort((left, right) =>
        {
            var order = Place(left.Activity).CompareTo(Place(right.Activity));
            return order != 0 ? order : left.Insertion.CompareTo(right.Insertion);
        });
    }

    private sealed class PriorityActivities
    {
        public int Capacity { get; set; } = 16;
        public List<(BrainActivity Activity, List<BrainBehavior> Behaviors, long Insertion)> Entries { get; } = [];
    }

    private static int Bucket(int hash, int capacity) => (hash ^ (int)((uint)hash >> 16)) & (capacity - 1);

    [LoggerMessage(Level = LogLevel.Error, Message = "Adding a plugin's brain {Kind} failed; it was dropped")]
    private static partial void AddFailed(ILogger logger, Exception exception, string kind);
}

/// <summary>
/// An activity's behaviours with their priorities, the memory conditions that let a brain switch to it, and the
/// memories erased when it leaves it, like vanilla's ActivityData.
/// </summary>
internal sealed record ActivityGraph(
    BrainActivity Activity,
    IReadOnlyList<(int Priority, BrainBehavior Behavior)> Behaviors,
    IReadOnlyList<(MemoryKey Key, MemoryState State)> Conditions,
    IReadOnlyList<MemoryKey> ExitErased);
