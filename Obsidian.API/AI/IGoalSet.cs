namespace Obsidian.API.AI;

/// <summary>
/// One of a mob's goal selectors (see <see cref="IMob.Goals"/> and <see cref="IMob.TargetGoals"/>): the goals it may
/// run, each under an identifier and a priority, and the controls it keeps its goals from holding.
/// </summary>
/// <remarks>
/// Use it on the tick of the mob's level, as goals and event handlers run. Changes made while the selector ticks or
/// stops goals, from a goal or from a handler of an event a goal raises, are queued and applied in order once it's
/// done, a goal stopped meanwhile queuing its own after them; until then <see cref="Entries"/> shows the goals as they
/// were, and the queued changes count for <see cref="Add"/>'s duplicate check. A goal a plugin adds is removed when
/// that plugin unloads.
/// </remarks>
public interface IGoalSet
{
    /// <summary>
    /// Adds a goal under an identifier, such as <c>ruby:guard_ore</c>. Lower priorities win: a goal starts only if
    /// every running goal sharing one of its controls has a later priority and is interruptible (see
    /// <see cref="MobGoal.Controls"/>).
    /// </summary>
    /// <param name="priority">The goal's priority; lower runs first and interrupts later ones.</param>
    /// <param name="id">
    /// The goal's identifier in this set. The server's own goals use <c>minecraft:</c> and vanilla's goal class name in
    /// snake case, such as <c>minecraft:random_stroll</c>.
    /// </param>
    /// <param name="goal">The goal.</param>
    /// <exception cref="ArgumentException">The set already has, or will have once queued changes apply, a goal with
    /// <paramref name="id"/>, or <paramref name="id"/> is empty.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="id"/> or <paramref name="goal"/> is null.</exception>
    public void Add(int priority, string id, MobGoal goal);

    /// <summary>
    /// Removes the goal with an identifier, stopping it first if it runs.
    /// </summary>
    /// <param name="id">The goal's identifier.</param>
    /// <returns>Whether the set had, or would have once queued changes apply, a goal with that identifier.</returns>
    public bool Remove(string id);

    /// <summary>
    /// Replaces the goal with an identifier by another, which keeps its priority and identifier. The old goal is
    /// stopped first if it runs; the new one starts when the selector next starts goals.
    /// </summary>
    /// <param name="id">The goal's identifier.</param>
    /// <param name="with">The goal that takes its place.</param>
    /// <returns>Whether the set had, or would have once queued changes apply, a goal with that identifier.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="with"/> is null.</exception>
    public bool Replace(string id, MobGoal with);

    /// <summary>
    /// Gets the goals in the set, in the order they were added, with whether each runs.
    /// </summary>
    public IReadOnlyList<GoalEntry> Entries { get; }

    /// <summary>
    /// Disables controls, like vanilla's disabled control flags: when the selector next updates which goals run, the
    /// running goals holding one of them stop, and from then on goals holding one don't start, until
    /// <see cref="Enable"/>.
    /// </summary>
    /// <remarks>
    /// Riding disables controls of a mob's <see cref="IMob.Goals"/> separately, as vanilla's does (a mob steering the
    /// mob disables Move, Look and Jump; riding a boat disables Jump). <see cref="Enable"/> doesn't undo those.
    /// </remarks>
    /// <param name="controls">The controls to disable.</param>
    public void Disable(GoalControls controls);

    /// <summary>
    /// Enables controls <see cref="Disable"/> disabled, so that goals holding them may start again.
    /// </summary>
    /// <param name="controls">The controls to enable.</param>
    public void Enable(GoalControls controls);
}

/// <summary>
/// A goal in an <see cref="IGoalSet"/>.
/// </summary>
/// <param name="Priority">The goal's priority; lower runs first.</param>
/// <param name="Id">The goal's identifier in the set.</param>
/// <param name="Goal">The goal, as it was added.</param>
/// <param name="Running">Whether the goal ran when the entries were read.</param>
public sealed record GoalEntry(int Priority, string Id, MobGoal Goal, bool Running);
