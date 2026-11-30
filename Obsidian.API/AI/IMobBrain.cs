namespace Obsidian.API.AI;

/// <summary>
/// A brain mob's brain, vanilla's alternative to goals: sensors fill the mob's <see cref="IMob.Memories"/>, and the
/// behaviours of its core activity and one other act on them. A plugin adds behaviours and sensors to it through
/// <see cref="IAiBuilder.Brain"/>.
/// </summary>
/// <remarks>
/// <para>
/// Use it on the tick of the mob's level. What a plugin adds is removed from every mob, with the memory keys the plugin
/// made (<see cref="MemoryKey.Create{T}"/>) and their values, when the plugin unloads, as its goals are. Something added
/// while the brain ticks, from a behaviour or a sensor, joins the brain once that tick is done.
/// </para>
/// <para>
/// A brain mob's goals still run. Its goal selectors tick before its navigation, and the brain ticks after the
/// navigation, before the move and look controls. A plugin goal that moves the mob can be overridden when the brain's
/// movement behaviour starts or changes a path. Writing <see cref="VanillaMemories.WalkTarget"/> alone doesn't move the
/// mob: that behaviour takes it up only when its own checks pass.
/// </para>
/// </remarks>
public interface IMobBrain
{
    /// <summary>
    /// Gets the brain's activities, by vanilla's identifiers, such as <c>minecraft:core</c> and <c>minecraft:idle</c>.
    /// </summary>
    public IReadOnlyList<string> Activities { get; }

    /// <summary>
    /// Adds <paramref name="behavior"/> to <paramref name="activity"/> at <paramref name="priority"/>, and registers the
    /// memories its conditions name. The brain tries lower priorities first, and a priority's behaviours in the order
    /// they were added, the mob's own first.
    /// </summary>
    /// <param name="activity">One of <see cref="Activities"/>, like <c>minecraft:idle</c>.</param>
    /// <param name="priority">Where the behaviour runs among the brain's; the mob's own start at 0.</param>
    /// <param name="behavior">The behaviour, which runs in this mob's brain only.</param>
    /// <exception cref="ArgumentException">The brain has no such activity.</exception>
    public void AddBehavior(string activity, int priority, MobBehavior behavior);

    /// <summary>
    /// Adds <paramref name="sensor"/>, after the brain's other sensors, and registers the memories it fills.
    /// </summary>
    /// <param name="sensor">The sensor, which scans for this mob's brain only.</param>
    public void AddSensor(MobSensor sensor);
}
