namespace Obsidian.API.AI;

/// <summary>
/// A behaviour a brain mob's brain runs in one of its activities, as a goal selector runs goals: a plugin adds one with
/// <see cref="IMobBrain.AddBehavior"/>.
/// </summary>
/// <remarks>
/// <para>
/// On each brain tick, while the behaviour is stopped and its activity is active, the brain tries to start it: it
/// starts when its <see cref="Conditions"/> hold and <see cref="CanStart"/> returns <see langword="true"/>, which calls
/// <see cref="Start"/>. In that same tick and each one after while it runs, the brain asks <see cref="CanContinue"/>
/// and calls <see cref="Tick"/> or, on <see langword="false"/>, <see cref="Stop"/>. Its conditions aren't checked again
/// while it runs, and it keeps running after its activity ends until <see cref="CanContinue"/> returns false, as
/// vanilla's behaviours do.
/// </para>
/// <para>
/// A one-shot overrides <see cref="CanStart"/> and <see cref="Start"/> alone: <see cref="CanContinue"/> is false by
/// default, so the brain starts it and stops it in the same tick. A behaviour has no run time of its own and draws
/// nothing from the mob's or the level's random, so adding one doesn't change the draws of the brain's own behaviours.
/// </para>
/// <para>
/// The brain calls each method once per tick it needs the answer in, on the level's tick and under no lock of the
/// server's. The calls are synchronous: a behaviour can't await, so work that has to is a goal's.
/// </para>
/// </remarks>
public abstract class MobBehavior
{
    /// <summary>
    /// Makes a behaviour that starts only while each of <paramref name="conditions"/> holds.
    /// </summary>
    protected MobBehavior(params MemoryCondition[] conditions)
    {
        ArgumentNullException.ThrowIfNull(conditions);
        this.Conditions = [.. conditions];
    }

    /// <summary>
    /// Gets the memories the behaviour needs before it starts. Adding the behaviour registers their keys on the mob.
    /// </summary>
    public IReadOnlyList<MemoryCondition> Conditions { get; }

    /// <summary>
    /// Returns whether the behaviour starts, asked once its <see cref="Conditions"/> hold.
    /// </summary>
    public virtual bool CanStart() => true;

    /// <summary>
    /// Called as the behaviour starts, before the brain first asks <see cref="CanContinue"/> in the same tick.
    /// </summary>
    public virtual void Start()
    {
    }

    /// <summary>
    /// Returns whether the running behaviour keeps running this tick, which calls <see cref="Tick"/>; otherwise the
    /// brain stops it. By default it doesn't, so the behaviour runs as a one-shot.
    /// </summary>
    public virtual bool CanContinue() => false;

    /// <summary>
    /// Runs one tick of the running behaviour, after <see cref="CanContinue"/> returned <see langword="true"/>.
    /// </summary>
    public virtual void Tick()
    {
    }

    /// <summary>
    /// Called when the brain stops the behaviour. It isn't called when the server drops the behaviour without
    /// stopping it, such as when the plugin whose code it is unloads.
    /// </summary>
    public virtual void Stop()
    {
    }
}
