namespace Obsidian.API.AI;

/// <summary>
/// The old goal API: a goal that only runs. <see cref="IGoalController.AddGoal"/> runs it every tick at the last
/// priority, holding the Move, Look and Jump controls, so any running goal holding one of those keeps it from running.
/// </summary>
[Obsolete("Derive from MobGoal and add it to IMob.Goals with IGoalSet.Add.")]
public interface IGoal
{
    /// <summary>
    /// Runs one update of this goal, on each tick it runs.
    /// </summary>
    public void Run();
}
