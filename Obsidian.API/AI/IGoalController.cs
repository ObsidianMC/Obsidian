namespace Obsidian.API.AI;

/// <summary>
/// The old goal API over a mob's <see cref="IMob.Goals"/>: the goals selected for its AI updates.
/// </summary>
[Obsolete("Use IMob.Goals, an IGoalSet.")]
public interface IGoalController
{
    /// <summary>
    /// Gets whether goal selection and execution are paused.
    /// </summary>
    public bool IsPaused { get; }
    /// <summary>
    /// Gets whether any registered goal is running.
    /// </summary>
    public bool IsExecuting { get; }

    /// <summary>
    /// Registers a goal for selection at the last priority, under an identifier the server makes up
    /// (<c>obsidian:legacy_goal_</c> and a number); adding a goal already registered does nothing.
    /// </summary>
    public void AddGoal(IGoal goal);
    /// <summary>
    /// Stops and removes the matching goal instance.
    /// </summary>
    public void RemoveGoal(IGoal goal);

    /// <summary>
    /// Stops all running goals and removes every registration.
    /// </summary>
    public void Clear();
    /// <summary>
    /// Stops running goals while retaining their registrations for later selection.
    /// </summary>
    public void Cancel();
    /// <summary>
    /// Stops running goals and pauses further goal updates.
    /// </summary>
    public void Pause();

    /// <summary>
    /// Resumes goal updates after <see cref="Pause"/>.
    /// </summary>
    public void Resume() { }
}
