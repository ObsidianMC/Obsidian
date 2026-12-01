using Obsidian.API.AI;

namespace Obsidian.Entities.AI;

/// <summary>
/// A mob's goal sets, its brain and the built-in goal factories, as its own configuration, its plugin behaviour and
/// <see cref="API.Events.MobAiConfiguringEventArgs"/> get them.
/// </summary>
internal sealed class AiBuilder(Mob mob) : IAiBuilder
{
    public PathRules Navigation => mob.Navigation.Rules;

    public IGoalSet Goals => mob.ActionGoals;

    public IGoalSet TargetGoals => mob.TargetGoals;

    public IVanillaGoals Vanilla { get; } = new VanillaGoals(mob);

    public IMobBrain? Brain => mob.Brain;
}

/// <summary>
/// The server's built-in goals for plugins, built for one mob.
/// </summary>
internal sealed class VanillaGoals(Mob mob) : IVanillaGoals
{
    public MobGoal Float() => new FloatGoal(Pathfinder());

    public MobGoal MeleeAttack(float speed = 1) => new MeleeAttackGoal(Pathfinder(), speed);

    public MobGoal RandomStroll(float speed = 1) => new RandomStrollGoal(Pathfinder(), speed);

    public MobGoal LookAtPlayer(float range = 8) => new LookAtPlayerGoal(mob, range);

    public MobGoal RandomLookAround() => new RandomLookAroundGoal(mob);

    public MobGoal Panic(float speed = 1.25f) => new PanicGoal(Pathfinder(), speed);

    public MobGoal Panic(float speed, string damageTypeTag)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(damageTypeTag);
        return new PanicGoal(Pathfinder(), speed, damageTypeTag);
    }

    public MobGoal HurtByTarget() => HurtByTarget(alertOthers: true);

    public MobGoal HurtByTarget(
        bool alertOthers,
        IEnumerable<EntityType>? ignoreDamageFrom = null,
        IEnumerable<EntityType>? alerted = null)
    {
        // Copied, so that changing the caller's collections later changes nothing.
        return new HurtByTargetGoal(Pathfinder())
        {
            AlertsOthers = alertOthers,
            IgnoresDamageFrom = new HashSet<EntityType>(ignoreDamageFrom ?? []),
            AlertedTypes = alerted is null ? null : new HashSet<EntityType>(alerted)
        };
    }

    public MobGoal NearestTarget<T>(bool mustSee = true) where T : class, ILiving =>
        new NearestAttackableTargetGoal(Pathfinder(), entity => entity is T, mustSee);

    private PathfinderMob Pathfinder() => mob as PathfinderMob
        ?? throw new InvalidOperationException($"A {mob.Type} doesn't pathfind, which this goal needs.");
}
