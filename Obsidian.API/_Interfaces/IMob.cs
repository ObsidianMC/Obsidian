using Obsidian.API.AI;

namespace Obsidian.API;

/// <summary>
/// A mob: a living entity with AI, which runs its goals each tick unless its AI is off.
/// </summary>
/// <remarks>
/// Use its goals and target on the tick of its level, as goals, behaviours and event handlers run.
/// </remarks>
public interface IMob : ILiving
{
    /// <summary>Gets the built-in navigator. Plugins cannot replace it through this API.</summary>
    public IMobNavigation Navigation { get; }

    /// <summary>Gets the raw movement, look and jump controls.</summary>
    public IMobControls Controls { get; }

    /// <summary>
    /// Gets the entity the mob attacks, or <see langword="null"/> if it has none.
    /// </summary>
    public ILiving? Target { get; }

    /// <summary>
    /// Sets the entity the mob attacks, or clears it with <see langword="null"/>, raising a cancellable
    /// <see cref="Events.MobTargetEventArgs"/> first. Nothing is raised when the target wouldn't change.
    /// </summary>
    /// <remarks>
    /// The server's target goals set their targets through this, so the event fires for them too. Some species set
    /// targets of their own outside goals, and the server forgets a target that died, left or that a goal stopped
    /// chasing, without raising it.
    /// </remarks>
    /// <param name="target">The new target, or <see langword="null"/> for none.</param>
    /// <param name="reason">Why the target changes.</param>
    /// <returns>Whether the target was set: <see langword="false"/> if a handler cancelled the event.</returns>
    public ValueTask<bool> SetTargetAsync(ILiving? target, TargetReason reason);

    /// <summary>
    /// Gets the goals that move and act for the mob: vanilla's goal selector.
    /// </summary>
    public IGoalSet Goals { get; }

    /// <summary>
    /// Gets the goals that choose the mob's target: vanilla's target selector.
    /// </summary>
    public IGoalSet TargetGoals { get; }

    /// <summary>
    /// Gets or sets whether the mob's AI runs: off is vanilla's <c>NoAI</c>, the same flag its save holds. With it off
    /// the mob runs no goals, navigation or move, look and jump controls, and, unless a player steers it, doesn't
    /// travel, so it stays where it is; goals running when it was turned off are stopped on its next tick.
    /// </summary>
    public bool AiEnabled { get; set; }

    /// <summary>
    /// Gets what the mob remembers, like vanilla's brain memories. A brain mob's sensors and behaviours read and
    /// write the same memories; other mobs hold only the keys registered on them.
    /// </summary>
    public IMobMemories Memories { get; }
}
