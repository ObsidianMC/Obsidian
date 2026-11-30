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
    /// Vanilla's <c>PanicGoal</c> with its own damage-type tag, for <see cref="IAiBuilder.Goals"/>: the mob panics only
    /// after a hit whose damage type is in <paramref name="damageTypeTag"/>, such as
    /// <c>minecraft:panic_environmental_causes</c>. Plugin tags under <c>data/&lt;namespace&gt;/tags/damage_type</c> work
    /// too.
    /// </summary>
    /// <param name="speed">How fast it runs, as a multiple of its movement speed.</param>
    /// <param name="damageTypeTag">The damage-type tag's identifier, like <c>minecraft:panic_causes</c>.</param>
    /// <exception cref="InvalidOperationException">The mob doesn't pathfind.</exception>
    /// <exception cref="ArgumentException">
    /// The server's implementation throws this when <paramref name="damageTypeTag"/> is null, empty or white space.
    /// </exception>
    /// <remarks>
    /// Implementations predating this overload fall back to <see cref="Panic(float)"/> and ignore the tag, so they
    /// neither validate nor use it. The server's implementation uses it.
    /// </remarks>
    public MobGoal Panic(float speed, string damageTypeTag) => Panic(speed);

    /// <summary>
    /// Vanilla's <c>HurtByTargetGoal</c> with <c>setAlertOthers</c>, for <see cref="IAiBuilder.TargetGoals"/>: the mob
    /// targets what hurt it, and alerts the mobs of its type nearby, which target it too. The same as
    /// <see cref="HurtByTarget(bool, IEnumerable{EntityType}?, IEnumerable{EntityType}?)"/> with alerts on.
    /// </summary>
    /// <exception cref="InvalidOperationException">The mob doesn't pathfind.</exception>
    public MobGoal HurtByTarget();

    /// <summary>
    /// Vanilla's <c>HurtByTargetGoal</c>, for <see cref="IAiBuilder.TargetGoals"/>: the mob targets what hurt it,
    /// unless it's of a type in <paramref name="ignoreDamageFrom"/>, and, with <paramref name="alertOthers"/>, alerts
    /// the mobs nearby of the <paramref name="alerted"/> types that have no target, which target it too. Mobs are
    /// alerted within the mob's follow range across and 10 blocks up and down, as vanilla's are.
    /// </summary>
    /// <param name="alertOthers">
    /// Whether the mob alerts others when it's hurt, as vanilla's <c>setAlertOthers</c> does.
    /// </param>
    /// <param name="ignoreDamageFrom">
    /// Attackers the mob doesn't turn on, vanilla's <c>ignoreDamageFromTheseTypes</c>, like an illager ignoring other
    /// raiders. Null or empty ignores none.
    /// </param>
    /// <param name="alerted">
    /// The types it alerts. Null alerts the mob's own type. Vanilla's <c>setAlertOthers</c> alerts the mob's class and
    /// its subclasses except the types it names, so a zombie alerts husks, zombie villagers and drowned but not
    /// zombified piglins: list the types to alert instead.
    /// </param>
    /// <exception cref="InvalidOperationException">The mob doesn't pathfind.</exception>
    /// <remarks>
    /// Implementations predating this overload fall back to <see cref="HurtByTarget()"/> and ignore these options.
    /// The server's implementation supports all options.
    /// </remarks>
    public MobGoal HurtByTarget(
        bool alertOthers,
        IEnumerable<EntityType>? ignoreDamageFrom = null,
        IEnumerable<EntityType>? alerted = null) => HurtByTarget();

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
