using Obsidian.API.AI;

namespace Obsidian.API.Events;

/// <summary>
/// A mob's attack target about to change through <see cref="IMob.SetTargetAsync"/>, which the server's target goals
/// use. Cancelling it keeps the target the mob had.
/// </summary>
public sealed class MobTargetEventArgs : EntityEventArgs
{
    /// <summary>
    /// Gets the mob whose target changes.
    /// </summary>
    public IMob Mob { get; }

    /// <summary>
    /// Gets the new target, or <see langword="null"/> when the target is cleared.
    /// </summary>
    public ILiving? Target { get; }

    /// <summary>
    /// Gets the mob's current target, or <see langword="null"/> if it has none.
    /// </summary>
    public ILiving? PreviousTarget { get; }

    /// <summary>
    /// Gets why the target changes.
    /// </summary>
    public TargetReason Reason { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="MobTargetEventArgs"/> class.
    /// </summary>
    /// <param name="mob">The mob whose target changes.</param>
    /// <param name="target">The new target, or <see langword="null"/>.</param>
    /// <param name="previousTarget">The mob's current target, or <see langword="null"/>.</param>
    /// <param name="reason">Why the target changes.</param>
    /// <param name="server">The server the event takes place in.</param>
    public MobTargetEventArgs(IMob mob, ILiving? target, ILiving? previousTarget, TargetReason reason, IServer server)
        : base(mob, server)
    {
        this.Mob = mob;
        this.Target = target;
        this.PreviousTarget = previousTarget;
        this.Reason = reason;
    }
}
