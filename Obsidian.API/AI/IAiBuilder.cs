namespace Obsidian.API.AI;

/// <summary>
/// What configures a mob's AI: its goal sets, and factories for the server's built-in goals.
/// </summary>
/// <remarks>
/// Given to <see cref="Entities.IEntityBehavior.ConfigureAi"/> and <see cref="Events.MobAiConfiguringEventArgs"/>
/// once per mob, before its first AI tick; the goal sets are the mob's own (see <see cref="IMob.Goals"/>), so goals
/// can be added, removed or replaced later too.
/// </remarks>
public interface IAiBuilder
{
    /// <summary>Gets the mob's path rules, also available through IMob.Navigation.Rules.</summary>
    public PathRules Navigation { get; }

    /// <summary>
    /// Gets the goals that move and act for the mob (see <see cref="IMob.Goals"/>).
    /// </summary>
    public IGoalSet Goals { get; }

    /// <summary>
    /// Gets the goals that choose the mob's target (see <see cref="IMob.TargetGoals"/>).
    /// </summary>
    public IGoalSet TargetGoals { get; }

    /// <summary>
    /// Gets factories for the server's built-in goals, built for this mob.
    /// </summary>
    public IVanillaGoals Vanilla { get; }

    /// <summary>
    /// Gets the mob's brain, to add behaviours and sensors to, or <see langword="null"/> for a mob that runs on goals
    /// alone. It's the mob's own, so they can be added later too.
    /// </summary>
    public IMobBrain? Brain { get; }
}
