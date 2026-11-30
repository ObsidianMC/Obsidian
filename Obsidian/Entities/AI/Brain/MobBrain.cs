using Obsidian.API.AI;
using Obsidian.WorldData;

namespace Obsidian.Entities.AI.Brain;

/// <summary>
/// A mob's brain, vanilla's alternative to goals: sensors fill memories, and the behaviours of its core activity and
/// one other run on them. It keeps its memories in the mob's <see cref="Mob.MemoryStore"/>.
/// </summary>
/// <remarks>
/// Building one draws each sensor's first delay from the mob's random, in the order the sensors are given, as
/// vanilla's constructor does; a mob builds its brain again, and draws again, when it loads.
/// </remarks>
internal sealed class MobBrain
{
    private readonly List<BrainSensor> sensors;

    // Vanilla's TreeMap of priorities, each a HashMap of activities to their behaviours in insertion order.
    private readonly SortedDictionary<int, List<(BrainActivity Activity, List<BrainBehavior> Behaviors)>> byPriority =
        [];

    private readonly Dictionary<BrainActivity, IReadOnlyList<(MemoryKey Key, MemoryState State)>> requirements = [];
    private readonly Dictionary<BrainActivity, IReadOnlyList<MemoryKey>> exitErased = [];
    private readonly HashSet<BrainActivity> active = [];

    private BrainActivity defaultActivity = BrainActivity.Idle;

    public MobBrain(Mob mob, IEnumerable<BrainSensor> sensors, IEnumerable<ActivityGraph> activities)
    {
        this.Mob = mob;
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
            foreach (var (activity, behaviors) in activities)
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
    /// Runs one brain tick, like vanilla's Brain.tick: memories expire, sensors tick in order, every stopped
    /// behaviour of the active activities tries to start, then every running behaviour ticks, those that started
    /// this tick included, whichever activity they belong to.
    /// </summary>
    public void Tick(long gameTime)
    {
        var context = new BrainContext(this.Mob, (AbstractLevel)this.Mob.Level, gameTime);
        this.Mob.MemoryStore.Tick();
        foreach (var sensor in this.sensors)
        {
            sensor.Tick(context);
        }

        this.StartStopped(context);

        // Vanilla collects the running behaviours before ticking any of them.
        foreach (var behavior in this.Running.ToList())
        {
            behavior.TickOrStop(context);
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

    public void UseDefaultActivity() => this.SetActivity(this.defaultActivity);

    // Vanilla's startEachNonRunningBehavior checks whether an activity is active once for each priority it has
    // behaviours at, then tries every stopped one of them, so a behaviour that switches activity as it starts doesn't
    // stop the rest of its priority's behaviours from trying.
    private void StartStopped(in BrainContext context)
    {
        foreach (var activities in this.byPriority.Values)
        {
            foreach (var (activity, behaviors) in activities)
            {
                if (!this.active.Contains(activity))
                    continue;

                foreach (var behavior in behaviors)
                {
                    if (!behavior.IsRunning)
                        behavior.TryStart(context);
                }
            }
        }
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
            foreach (var key in behavior.Memories)
            {
                this.Mob.MemoryStore.Register(key);
            }

            if (!this.byPriority.TryGetValue(priority, out var activities))
            {
                activities = [];
                this.byPriority.Add(priority, activities);
            }

            var index = activities.FindIndex(entry => entry.Activity == graph.Activity);
            if (index < 0)
            {
                activities.Add((graph.Activity, []));
                SortLikeJavaHashMap(activities);
                index = activities.FindIndex(entry => entry.Activity == graph.Activity);
            }
            activities[index].Behaviors.Add(behavior);
        }
    }

    private IEnumerable<(BrainActivity Activity, BrainBehavior Behavior)> Entries()
    {
        foreach (var activities in this.byPriority.Values)
        {
            foreach (var (activity, behaviors) in activities)
            {
                foreach (var behavior in behaviors)
                {
                    yield return (activity, behavior);
                }
            }
        }
    }

    private IEnumerable<BrainBehavior> Behaviors() => this.Entries().Select(entry => entry.Behavior);

    // Orders a priority's activities as Java's HashMap iterates them: by bucket ((h ^ h >>> 16) & (capacity - 1)),
    // then by insertion within a bucket. The table starts at 16 buckets and doubles past three quarters full; a resize
    // keeps each bucket's insertion order. A brain never holds enough activities at one priority to treeify a bucket.
    private static void SortLikeJavaHashMap(List<(BrainActivity Activity, List<BrainBehavior> Behaviors)> activities)
    {
        var capacity = 16;
        while (activities.Count > capacity * 3 / 4)
        {
            capacity *= 2;
        }

        var ordered = activities
            .Select((entry, insertion) => (entry, insertion, bucket: Bucket(entry.Activity.JavaHash, capacity)))
            .OrderBy(item => item.bucket)
            .ThenBy(item => item.insertion)
            .Select(item => item.entry)
            .ToList();
        activities.Clear();
        activities.AddRange(ordered);
    }

    private static int Bucket(int hash, int capacity) => (hash ^ (int)((uint)hash >> 16)) & (capacity - 1);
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
