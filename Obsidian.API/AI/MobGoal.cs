namespace Obsidian.API.AI;

/// <summary>
/// A goal a mob's goal selector runs: it starts the goal when it can start and no goal it can't interrupt holds the
/// same controls, ticks it while it runs, and stops it when it can't continue or another goal takes its controls.
/// </summary>
/// <remarks>
/// A goal may await work that finishes within the tick, such as damage, events or packets, but never I/O or delays:
/// the selector awaits each goal in turn, so a goal awaiting a delay stalls the tick of the level the mob is in.
/// <para>
/// For a goal that isn't one of the server's own, such as a plugin's, the selector reads <see cref="Controls"/>,
/// <see cref="Interruptible"/> and <see cref="TickEveryTick"/> once, when the goal is added to a goal set; changing
/// them afterwards has no effect.
/// </para>
/// </remarks>
public abstract class MobGoal
{
    /// <summary>
    /// Gets the controls this goal holds while it runs. Goals sharing a control don't run together: a goal starts only
    /// if every running goal sharing one of its controls has a later priority and is <see cref="Interruptible"/>, and
    /// starting it stops those goals. A goal holding <see cref="GoalControls.None"/> never conflicts.
    /// </summary>
    public virtual GoalControls Controls => GoalControls.Move;

    /// <summary>
    /// Gets whether an earlier-priority goal sharing one of this goal's controls may stop it and start in its place.
    /// While a goal that isn't interruptible runs, no goal sharing its controls starts.
    /// </summary>
    public virtual bool Interruptible => true;

    /// <summary>
    /// Gets whether <see cref="TickAsync"/> runs on every tick while the goal runs. Otherwise it runs only on the
    /// ticks the selector updates which goals run.
    /// </summary>
    public virtual bool TickEveryTick => false;

    /// <summary>
    /// Returns whether the goal can start. The selector asks on the ticks it updates which goals run, for a goal that
    /// isn't running and that no running goal blocks; returning <see langword="true"/> starts it.
    /// </summary>
    public abstract bool CanStart();

    /// <summary>
    /// Returns whether the running goal can keep running. The selector asks on the ticks it updates which goals run,
    /// and stops the goal on <see langword="false"/>. By default this is <see cref="CanStart"/>.
    /// </summary>
    public virtual bool CanContinue() => CanStart();

    /// <summary>
    /// Called when the selector starts the goal, after it stopped the goals this one interrupts and before this goal's
    /// first <see cref="TickAsync"/>, which runs on the same tick.
    /// </summary>
    public virtual ValueTask StartAsync() => default;

    /// <summary>
    /// Runs one update of the goal while it runs: on the ticks the selector updates which goals run, and on every
    /// other tick too when <see cref="TickEveryTick"/> is set.
    /// </summary>
    public virtual ValueTask TickAsync() => default;

    /// <summary>
    /// Called when the selector stops the running goal: it can't continue, a goal interrupts it, or it is removed,
    /// cancelled or paused. It isn't called when the server drops a goal without stopping it, such as when the
    /// plugin whose code it is unloads.
    /// </summary>
    public virtual void Stop() { }
}
