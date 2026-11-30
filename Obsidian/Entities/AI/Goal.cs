using Obsidian.API.AI;
using Obsidian.Plugins;
using Obsidian.Plugins.PluginProviders;
using System.Runtime.Loader;

namespace Obsidian.Entities.AI;

public abstract class Goal : MobGoal
{
    // Host goals can drop cached targets without Stop callbacks; external plugin goals cannot override this.
    internal virtual bool ForgetEvictedEntities(HashSet<IEntity> removed) => false;

    /// <summary>
    /// Vanilla's <c>Goal.reducedTickDelay</c>: a delay of <paramref name="ticks"/> counted in selection checks, which
    /// come every other tick, rounded up.
    /// </summary>
    private protected static int ReducedTickDelay(int ticks) => (ticks + 1) / 2;
}

#pragma warning disable CS0618 // The obsolete IGoalController and IGoal stay as adapters over IGoalSet.
public sealed class GoalSelector : IGoalSet, IGoalController
#pragma warning restore CS0618
{
    private readonly List<WrappedGoal> goals = [];
    private readonly List<WrappedGoal> conflicts = [];

    // Vanilla's GoalSelector.lockedFlags: the goal that last took each control. A goal stopped during selection keeps
    // its controls until the next selection clears them, so a lower goal can't start in its place in the same tick.
    private readonly Dictionary<GoalControls, WrappedGoal> locks = [];

    private static readonly GoalControls[] LockableControls =
        [GoalControls.Move, GoalControls.Look, GoalControls.Jump, GoalControls.Target];

    // Every change to the goals, applied in order once no goal code runs: the selector's tick and the goals' Stop
    // callbacks iterate the goals, and a callback may change them. Visible to the duplicate checks until applied.
    private readonly List<Change> pending = [];

    // Controls the API disabled (Disable) and controls riding disabled (SetRidingControls), kept apart so that each
    // re-enables only its own.
    private GoalControls disabled;
    private GoalControls ridingDisabled;

    // How many of the selector's runs of goal code are in progress: its tick, stopping goals, applying changes.
    private int busy;
    private int legacyGoals;

    public bool IsPaused { get; private set; }

    /// <summary>
    /// Opens a scope its owner keeps around each goal's start: stopping the goals it interrupts, then its StartAsync.
    /// The selector disposes it however the start ends.
    /// </summary>
    internal Func<IDisposable>? StartScope { get; init; }

    public bool IsExecuting => goals.Any(goal => goal.Running);

    public IReadOnlyList<GoalEntry> Entries =>
        [.. goals.Select(entry => new GoalEntry(entry.Priority, entry.Id, GivenOf(entry.Goal), entry.Running))];

    private GoalControls Disabled => disabled | ridingDisabled;

    public void Add(int priority, string id, MobGoal goal)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(goal);

        // Wrapping reads a plugin goal's properties, plugin code that may change the set: checked after it.
        var owner = OwnerOf(goal);
        var wrapped = Wrap(goal);
        if (WillContain(id))
            throw new ArgumentException($"The goal set already has a goal {id}.", nameof(id));

        Enqueue(new Change(ChangeKind.Add, priority, id, wrapped, owner));
    }

    public bool Remove(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        if (!WillContain(id))
            return false;

        Enqueue(new Change(ChangeKind.Remove, 0, id, null, null));
        return true;
    }

    public bool Replace(string id, MobGoal with)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(with);

        // As in Add, the goal's properties are read before the identifier is looked up.
        var owner = OwnerOf(with);
        var wrapped = Wrap(with);
        if (!WillContain(id))
            return false;

        Enqueue(new Change(ChangeKind.Replace, 0, id, wrapped, owner));
        return true;
    }

    /// <summary>
    /// Adds one of the server's own goals unless the identifier is taken, as by a plugin's goal in its place.
    /// </summary>
    /// <returns>Whether the goal was added.</returns>
    internal bool TryAdd(int priority, string id, Goal goal)
    {
        if (WillContain(id))
            return false;

        Add(priority, id, goal);
        return true;
    }

    /// <summary>
    /// Removes this very goal, wherever it is in the set once the queued changes apply, like vanilla's
    /// <c>GoalSelector.removeGoal</c>: a goal put under the same identifier in its place stays.
    /// </summary>
    internal void RemoveInstance(Goal goal)
    {
        var ids = goals.Where(entry => ReferenceEquals(entry.Goal, goal)).Select(entry => entry.Id).ToList();
        foreach (var change in pending)
        {
            if (change.Kind is ChangeKind.Add or ChangeKind.Replace && ReferenceEquals(change.Goal, goal))
            {
                if (!ids.Contains(change.Id))
                    ids.Add(change.Id);
            }
            else if (change.Kind is ChangeKind.Remove or ChangeKind.Replace
                || change.Kind == ChangeKind.RemoveInstance && ReferenceEquals(change.Goal, goal))
            {
                ids.Remove(change.Id);
            }
        }

        foreach (var id in ids)
            pending.Add(new Change(ChangeKind.RemoveInstance, 0, id, goal, null));
        DrainIfIdle();
    }

    public void Disable(GoalControls controls) => disabled |= controls;

    public void Enable(GoalControls controls) => disabled &= ~controls;

    /// <summary>
    /// Sets the controls riding disables, like vanilla's <c>Mob.updateControlFlags</c>; separate from
    /// <see cref="Disable"/>'s.
    /// </summary>
    internal void SetRidingControls(GoalControls controls) => ridingDisabled = controls;

    /// <summary>
    /// Adds one of the server's goals at the last priority. Kept for the obsolete <see cref="IGoalController"/>.
    /// </summary>
#pragma warning disable CS0618
    public void AddGoal(IGoal goal)
    {
        ArgumentNullException.ThrowIfNull(goal);
        if (goals.Any(entry => ReferenceEquals(CodeOf(entry.Goal), goal))
            || pending.Any(change => change.Goal is not null && ReferenceEquals(CodeOf(change.Goal), goal)))
        {
            return;
        }

        string id;
        do
            id = $"obsidian:legacy_goal_{++legacyGoals}";
        while (WillContain(id));

        Add(int.MaxValue, id, new LegacyGoal(goal));
    }

    public void RemoveGoal(IGoal goal)
    {
        var ids = goals.Where(entry => ReferenceEquals(CodeOf(entry.Goal), goal)).Select(entry => entry.Id).ToArray();
        foreach (var id in ids)
            Remove(id);
    }
#pragma warning restore CS0618

    /// <summary>
    /// Removes the goals whose code is in <paramref name="context"/>, an unloading plugin's, and the goals that plugin
    /// added (built-in ones too): they'd keep it loaded or outlive it. Its plugin is closed by then, so removing them
    /// doesn't call into it.
    /// </summary>
    internal void RemoveGoalsFrom(AssemblyLoadContext context)
    {
        bool FromContext(Goal goal, AssemblyLoadContext? owner) =>
            owner == context || AssemblyLoadContext.GetLoadContext(CodeOf(goal).GetType().Assembly) == context;

        foreach (var entry in goals.ToArray())
        {
            if (!FromContext(entry.Goal, entry.Owner))
                continue;

            entry.Running = false;
            goals.Remove(entry);
            ReleaseLocks(entry);
        }

        pending.RemoveAll(change => change.Goal is not null && FromContext(change.Goal, change.Owner));
        conflicts.Clear();
    }

    // The goal as it was given: a plugin's goal or API goal is wrapped.
    private static object CodeOf(Goal goal)
    {
        var unwrapped = goal is ApiGoal api ? api.Inner : goal;
        return unwrapped is LegacyGoal legacy ? legacy.Inner : unwrapped;
    }

    private static MobGoal GivenOf(Goal goal) => goal is ApiGoal api ? api.Inner : goal;

    // The plugin a goal belongs to: the one whose code it is, or else the one adding it, as through a plugin mob's
    // behaviour or an event handler. The server's own configuration runs as the host (see Mob.InitializeAi).
    private static AssemblyLoadContext? OwnerOf(MobGoal goal)
    {
        object code = goal is LegacyGoal legacy ? legacy.Inner : goal;
        if (AssemblyLoadContext.GetLoadContext(code.GetType().Assembly) is PluginLoadContext context)
            return context;

        return PluginCall.CurrentPlugin?.LoadContext;
    }

    // A goal the selector can run: the server's own goals as they are, others behind an adapter, which guards calls
    // into a plugin's code.
    private static Goal Wrap(MobGoal goal)
    {
        object code = goal is LegacyGoal legacy ? legacy.Inner : goal;
        var context = AssemblyLoadContext.GetLoadContext(code.GetType().Assembly);
        var plugin = context is PluginLoadContext { Container: PluginContainer owner } ? owner : null;

        if (plugin is null && goal is Goal server)
            return server;

        return new ApiGoal(goal, plugin);
    }

    // Whether the set has a goal with this identifier once the queued changes apply.
    private bool WillContain(string id)
    {
        var contains = goals.Any(entry => entry.Id == id);
        foreach (var change in pending)
        {
            if (change.Id != id)
                continue;

            contains = change.Kind switch
            {
                ChangeKind.Add => true,
                ChangeKind.Remove or ChangeKind.RemoveInstance => false,
                _ => contains
            };
        }

        return contains;
    }

    private void RemoveNow(string id)
    {
        var index = goals.FindIndex(entry => entry.Id == id);
        if (index < 0)
            return;

        var entry = goals[index];
        goals.RemoveAt(index);
        Stop(entry);
        ReleaseLocks(entry);
    }

    private void ReplaceNow(string id, Goal goal, AssemblyLoadContext? owner)
    {
        var index = goals.FindIndex(entry => entry.Id == id);
        if (index < 0)
            return;

        var old = goals[index];
        goals[index] = new WrappedGoal(old.Priority, id, goal, owner);
        Stop(old);
        ReleaseLocks(old);
    }

    // Drops the controls a removed goal still holds. The next selection would clear them anyway, as it does for any
    // stopped goal, but until then they'd keep the goal, and with it an unloading plugin's code, reachable.
    private void ReleaseLocks(WrappedGoal entry)
    {
        foreach (var control in LockableControls)
        {
            if (locks.TryGetValue(control, out var holder) && ReferenceEquals(holder, entry))
                locks.Remove(control);
        }
    }

    private void Enqueue(Change change)
    {
        pending.Add(change);
        DrainIfIdle();
    }

    // Applies the queued changes once no goal code runs, one at a time and in order: a goal stopped meanwhile queues
    // its own changes after them, and the ones still queued count for its duplicate checks.
    private void DrainIfIdle()
    {
        if (busy > 0)
            return;

        busy++;
        try
        {
            while (pending.Count > 0)
            {
                var change = pending[0];
                pending.RemoveAt(0);
                Apply(change);
            }
        }
        finally
        {
            busy--;
        }
    }

    private void Apply(Change change)
    {
        switch (change.Kind)
        {
            case ChangeKind.Add:
                goals.Add(new WrappedGoal(change.Priority, change.Id, change.Goal!, change.Owner));
                break;

            case ChangeKind.Remove:
                RemoveNow(change.Id);
                break;

            case ChangeKind.Replace:
                ReplaceNow(change.Id, change.Goal!, change.Owner);
                break;

            case ChangeKind.RemoveInstance:
                if (goals.Any(entry => entry.Id == change.Id && ReferenceEquals(entry.Goal, change.Goal)))
                    RemoveNow(change.Id);
                break;
        }
    }

    public void Clear()
    {
        Cancel();
        foreach (var id in goals.Select(entry => entry.Id).ToArray())
            Remove(id);
    }

    internal void Discard()
    {
        goals.Clear();
        pending.Clear();
        conflicts.Clear();
        locks.Clear();
    }

    internal void ForgetEvictedEntities(HashSet<IEntity> removed)
    {
        foreach (var entry in goals)
        {
            if (entry.Goal.ForgetEvictedEntities(removed))
                entry.Running = false;
        }

        conflicts.Clear();
    }

    public void Cancel()
    {
        busy++;
        try
        {
            foreach (var goal in goals)
                Stop(goal);
        }
        finally
        {
            busy--;
        }

        DrainIfIdle();
    }

    public void Pause()
    {
        Cancel();
        IsPaused = true;
    }

    public void Resume() => IsPaused = false;

    public async ValueTask TickAsync(bool updateSelection = true)
    {
        if (IsPaused)
            return;

        busy++;
        try
        {
            await TickGoalsAsync(updateSelection);
        }
        finally
        {
            busy--;
            conflicts.Clear();
        }

        DrainIfIdle();
    }

    private async ValueTask TickGoalsAsync(bool updateSelection)
    {
        if (!updateSelection)
        {
            foreach (var entry in goals)
            {
                if (entry.Running && entry.Goal.TickEveryTick)
                    await entry.Goal.TickAsync();
            }

            return;
        }

        // Like vanilla's GoalSelector, a running goal holding a disabled control stops, and one doesn't start.
        var disabledControls = Disabled;
        foreach (var entry in goals)
        {
            if (entry.Running && ((entry.Goal.Controls & disabledControls) != 0 || !entry.Goal.CanContinue()))
                Stop(entry);
        }

        foreach (var control in LockableControls)
        {
            if (locks.TryGetValue(control, out var holder) && (!holder.Running || !goals.Contains(holder)))
                locks.Remove(control);
        }

        foreach (var entry in goals)
        {
            if (entry.Running || (entry.Goal.Controls & disabledControls) != 0)
                continue;

            conflicts.Clear();
            var blocked = false;
            foreach (var control in LockableControls)
            {
                if ((entry.Goal.Controls & control) == 0 || !locks.TryGetValue(control, out var holder))
                    continue;

                conflicts.Add(holder);
                if (holder.Priority <= entry.Priority || !holder.Goal.Interruptible)
                    blocked = true;
            }

            if (blocked || !entry.Goal.CanStart())
                continue;

            using (StartScope?.Invoke())
            {
                foreach (var conflict in conflicts)
                    Stop(conflict);

                foreach (var control in LockableControls)
                {
                    if ((entry.Goal.Controls & control) != 0)
                        locks[control] = entry;
                }

                entry.Running = true;
                await entry.Goal.StartAsync();
            }
        }

        conflicts.Clear();

        foreach (var entry in goals)
        {
            if (entry.Running)
                await entry.Goal.TickAsync();
        }
    }

    private static void Stop(WrappedGoal entry)
    {
        if (!entry.Running)
            return;

        entry.Running = false;
        entry.Goal.Stop();
    }

    private enum ChangeKind
    {
        Add,
        Remove,
        Replace,

        // Removes the goal under the identifier only if it's still the change's goal.
        RemoveInstance
    }

    private readonly record struct Change(
        ChangeKind Kind,
        int Priority,
        string Id,
        Goal? Goal,
        AssemblyLoadContext? Owner);

    private sealed class WrappedGoal(int priority, string id, Goal goal, AssemblyLoadContext? owner)
    {
        public int Priority { get; } = priority;

        public string Id { get; } = id;

        public Goal Goal { get; } = goal;

        // The plugin the goal belongs to, whose unloading removes it; null for the server's.
        public AssemblyLoadContext? Owner { get; } = owner;

        public bool Running { get; set; }
    }

#pragma warning disable CS0618
    // A goal given through the old API as just an IGoal, which runs every tick.
    private sealed class LegacyGoal(IGoal inner) : Goal
    {
        public IGoal Inner { get; } = inner;

        public override bool TickEveryTick => true;

        public override GoalControls Controls => GoalControls.Move | GoalControls.Look | GoalControls.Jump;

        public override bool CanStart() => true;

        public override ValueTask TickAsync()
        {
            this.Inner.Run();
            return default;
        }
    }
#pragma warning restore CS0618

    // A goal given through the API that isn't one of the server's. When its code is a plugin's, every call into it is a
    // call into the plugin, refused once the plugin started unloading, so none of it runs while the plugin is
    // released; its mobs then drop it (Mob.ReleasePluginObjects).
    private sealed class ApiGoal : Goal
    {
        private readonly PluginContainer? owner;
        private readonly GoalControls controls;
        private readonly bool interruptible;
        private readonly bool tickEveryTick;

        // Its controls, interruptibility and per-tick ticking are read once, here, as a call into its plugin: the
        // selector reads them on every update, which would otherwise call into a plugin that may be closing. A goal
        // whose plugin is already unloading holds no controls and never starts.
        public ApiGoal(MobGoal inner, PluginContainer? owner)
        {
            this.Inner = inner;
            this.owner = owner;

            using var call = owner?.TryEnter();
            if (owner is not null && call is null)
                return;

            this.controls = inner.Controls;
            this.interruptible = inner.Interruptible;
            this.tickEveryTick = inner.TickEveryTick;
        }

        public MobGoal Inner { get; }

        public override GoalControls Controls => this.controls;

        public override bool Interruptible => this.interruptible;

        public override bool TickEveryTick => this.tickEveryTick;

        public override bool CanStart()
        {
            using var call = owner?.TryEnter();
            return (owner is null || call is not null) && this.Inner.CanStart();
        }

        public override bool CanContinue()
        {
            using var call = owner?.TryEnter();
            return (owner is null || call is not null) && this.Inner.CanContinue();
        }

        public override async ValueTask StartAsync()
        {
            using var call = owner?.TryEnter();
            if (owner is null || call is not null)
                await this.Inner.StartAsync();
        }

        public override void Stop()
        {
            using var call = owner?.TryEnter();
            if (owner is null || call is not null)
                this.Inner.Stop();
        }

        public override async ValueTask TickAsync()
        {
            using var call = owner?.TryEnter();
            if (owner is null || call is not null)
                await this.Inner.TickAsync();
        }
    }
}
