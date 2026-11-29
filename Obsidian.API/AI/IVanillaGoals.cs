namespace Obsidian.API.AI;

/// <summary>
/// Factories for the server's built-in goals, Obsidian's versions of vanilla's, built for one mob (see
/// <see cref="IAiBuilder.Vanilla"/>). Each call makes a new goal, to add to that mob's goal sets.
/// </summary>
/// <remarks>
/// The goals that move the mob need a mob that pathfinds, as every plugin mob does; on one that doesn't, such as a
/// ghast or a slime, they throw <see cref="InvalidOperationException"/>.
/// </remarks>
public interface IVanillaGoals
{
    /// <summary>
    /// Vanilla's <c>FloatGoal</c>, for <see cref="IAiBuilder.Goals"/>: the mob swims up while in water or lava.
    /// Building it also lets the mob's paths start in water, as vanilla's does.
    /// </summary>
    /// <exception cref="InvalidOperationException">The mob doesn't pathfind.</exception>
    public MobGoal Float();

    /// <summary>
    /// Vanilla's <c>MeleeAttackGoal</c>, for <see cref="IAiBuilder.Goals"/>: the mob chases its target and attacks it
    /// in reach.
    /// </summary>
    /// <param name="speed">How fast it chases, as a multiple of its movement speed.</param>
    /// <exception cref="InvalidOperationException">The mob doesn't pathfind.</exception>
    public MobGoal MeleeAttack(float speed = 1);

    /// <summary>
    /// Vanilla's <c>RandomStrollGoal</c>, for <see cref="IAiBuilder.Goals"/>: now and then the mob walks to a random
    /// position nearby.
    /// </summary>
    /// <param name="speed">How fast it walks, as a multiple of its movement speed.</param>
    /// <exception cref="InvalidOperationException">The mob doesn't pathfind.</exception>
    public MobGoal RandomStroll(float speed = 1);

    /// <summary>
    /// Vanilla's <c>LookAtPlayerGoal</c>, for <see cref="IAiBuilder.Goals"/>: now and then the mob looks at a player
    /// within range for a while.
    /// </summary>
    /// <param name="range">How far away, in blocks, a player may be.</param>
    public MobGoal LookAtPlayer(float range = 8);

    /// <summary>
    /// Vanilla's <c>RandomLookAroundGoal</c>, for <see cref="IAiBuilder.Goals"/>: now and then the mob looks in a
    /// random direction for a while.
    /// </summary>
    public MobGoal RandomLookAround();

    /// <summary>
    /// Vanilla's <c>PanicGoal</c>, for <see cref="IAiBuilder.Goals"/>: the mob runs from danger, like being hurt.
    /// </summary>
    /// <param name="speed">How fast it runs, as a multiple of its movement speed.</param>
    /// <exception cref="InvalidOperationException">The mob doesn't pathfind.</exception>
    public MobGoal Panic(float speed = 1.25f);

    /// <summary>
    /// Vanilla's <c>HurtByTargetGoal</c>, for <see cref="IAiBuilder.TargetGoals"/>: the mob targets what hurt it, and
    /// alerts the mobs of its type nearby, which target it too.
    /// </summary>
    /// <exception cref="InvalidOperationException">The mob doesn't pathfind.</exception>
    public MobGoal HurtByTarget();

    /// <summary>
    /// Vanilla's <c>NearestAttackableTargetGoal</c>, for <see cref="IAiBuilder.TargetGoals"/>: now and then the mob
    /// targets the nearest valid <typeparamref name="T"/> within its follow range. Players in creative or spectator
    /// mode aren't valid targets.
    /// </summary>
    /// <typeparam name="T">The kind of entity it targets, like <see cref="IPlayer"/>.</typeparam>
    /// <param name="mustSee">Whether the mob must see the entity to target it, and keep seeing it.</param>
    /// <exception cref="InvalidOperationException">The mob doesn't pathfind.</exception>
    public MobGoal NearestTarget<T>(bool mustSee = true) where T : class, ILiving;
}
