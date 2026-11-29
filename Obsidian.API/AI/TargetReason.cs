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
    Custom,

    /// <summary>
    /// The mob turns on an entity that angered it without hurting it, or that it's still angry at: an enderman a
    /// player who stared at it, a creaking a player who looked at it, a warden the entity it's angriest at, the ender
    /// dragon a player who destroyed an end crystal.
    /// </summary>
    Provoked,

    /// <summary>
    /// The mob takes the target of the mob that summoned it, like a vex its evoker's.
    /// </summary>
    OwnerTarget,

    /// <summary>
    /// The mob gives up its target, which is cleared (<see cref="Events.MobTargetEventArgs.Target"/> is
    /// <see langword="null"/>): its anger ran out, it let go after an attack, like a bee after stinging, or it stopped
    /// hunting, like a creaking going dormant or a hoglin fleeing warped fungus.
    /// </summary>
    Forgotten
}
