namespace Obsidian.API.AI;

/// <summary>
/// Why a mob's attack target changes (see <see cref="IMob.SetTargetAsync"/>).
/// </summary>
public enum TargetReason
{
    /// <summary>
    /// The mob picked the nearest entity its nearest-target goal accepts, like a zombie targeting a player.
    /// </summary>
    NearestTarget,

    /// <summary>
    /// The mob targets the entity that hurt it, like any mob with a hurt-by-target goal, or a wolf retaliating.
    /// </summary>
    HurtBy,

    /// <summary>
    /// A mob of its kind that was hurt alerted the mob to its attacker, like zombies helping each other or wolves of a
    /// pack.
    /// </summary>
    AlertedByAlly,

    /// <summary>
    /// The mob defends others: an iron golem attacks what hurt a villager, a trader llama what hurt its trader.
    /// </summary>
    Defend,

    /// <summary>
    /// A plugin set the target for a reason of its own.
    /// </summary>
    Custom
}
