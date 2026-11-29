namespace Obsidian.API.AI;

/// <summary>
/// The controls of a mob that a <see cref="MobGoal"/> holds while it runs; goals sharing a control don't run together.
/// </summary>
[Flags]
public enum GoalControls
{
    /// <summary>
    /// No controls: the goal runs alongside any other goal.
    /// </summary>
    None = 0,

    /// <summary>
    /// The mob's movement.
    /// </summary>
    Move = 1,

    /// <summary>
    /// Where the mob looks.
    /// </summary>
    Look = 2,

    /// <summary>
    /// The mob's jumping.
    /// </summary>
    Jump = 4,

    /// <summary>
    /// The mob's attack target.
    /// </summary>
    Target = 8
}
