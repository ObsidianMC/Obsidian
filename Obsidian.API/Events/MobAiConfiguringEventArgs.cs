using Obsidian.API.AI;

namespace Obsidian.API.Events;

/// <summary>
/// A mob's AI being configured: raised once for every mob, vanilla and plugin ones, spawned or loaded from a save,
/// after its own goals are added (and, for a plugin mob, after its behaviour's
/// <see cref="Entities.IEntityBehavior.ConfigureAi"/>) and before its first AI tick. Handlers may add, remove or
/// replace goals, such as <c>minecraft:random_stroll</c>; goals a plugin adds are removed when it unloads.
/// </summary>
public sealed class MobAiConfiguringEventArgs : BaseMinecraftEventArgs
{
    /// <summary>
    /// Gets the mob whose AI is configured.
    /// </summary>
    public IMob Mob { get; }

    /// <summary>
    /// Gets the mob's goal sets and the built-in goal factories.
    /// </summary>
    public IAiBuilder Ai { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="MobAiConfiguringEventArgs"/> class.
    /// </summary>
    /// <param name="mob">The mob whose AI is configured.</param>
    /// <param name="ai">The mob's goal sets and goal factories.</param>
    /// <param name="server">The server the event takes place in.</param>
    public MobAiConfiguringEventArgs(IMob mob, IAiBuilder ai, IServer server) : base(server)
    {
        this.Mob = mob;
        this.Ai = ai;
    }
}
