using Obsidian.API.AI;

namespace Obsidian.Entities.AI;

/// <summary>
/// A mob's goal sets and the built-in goal factories, as its own configuration, its plugin behaviour and
/// <see cref="API.Events.MobAiConfiguringEventArgs"/> get them.
/// </summary>
internal sealed class AiBuilder(Mob mob) : IAiBuilder
{
    public PathRules Navigation => mob.Navigation.Rules;

    public IGoalSet Goals => mob.ActionGoals;

    public IGoalSet TargetGoals => mob.TargetGoals;

    public IVanillaGoals Vanilla { get; } = new VanillaGoals(mob);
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

    public MobGoal HurtByTarget() => new HurtByTargetGoal(Pathfinder());

    public MobGoal NearestTarget<T>(bool mustSee = true) where T : class, ILiving =>
        new NearestAttackableTargetGoal(Pathfinder(), entity => entity is T, mustSee);

    private PathfinderMob Pathfinder() => mob as PathfinderMob
        ?? throw new InvalidOperationException($"A {mob.Type} doesn't pathfind, which this goal needs.");
}
