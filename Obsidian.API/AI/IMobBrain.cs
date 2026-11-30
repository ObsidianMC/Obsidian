namespace Obsidian.API.AI;

/// <summary>
/// A brain mob's brain, vanilla's alternative to goals: sensors fill the mob's <see cref="IMob.Memories"/>, and the
/// behaviours of its core activity and one other act on them. A plugin adds behaviours and sensors to it through
/// <see cref="IAiBuilder.Brain"/>.
/// </summary>
/// <remarks>
/// <para>
/// Additions can come from any thread. Each is queued, and joins the brain, its memories registered on the mob, at the
/// start of the brain's next tick on the mob's level's thread; one added while the brain ticks, from a behaviour or a
/// sensor, joins at the start of the tick after. What a plugin adds is removed from every mob, with the memory keys the
/// plugin made (<see cref="MemoryKey.Create{T}"/>) and their values, when the plugin unloads, as its goals are; its
/// additions still queued then never join.
/// </para>
/// <para>
/// A behaviour's or sensor's method that throws is logged and doesn't stop the level's tick: the behaviour doesn't
/// start, or stops, as <see cref="MobBehavior"/> describes.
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
    /// Queues <paramref name="behavior"/> to join <paramref name="activity"/> at <paramref name="priority"/>, registering
    /// the memories its conditions name, at the start of the brain's next tick. The brain tries and ticks its behaviours
    /// by priority, lowest first; within a priority, by activity, in an order of vanilla's that doesn't follow when
    /// they were added; within an activity, in the order they joined, the mob's own first.
    /// </summary>
    /// <param name="activity">One of <see cref="Activities"/>, like <c>minecraft:idle</c>.</param>
    /// <param name="priority">Where the behaviour runs among the brain's; the mob's own start at 0.</param>
    /// <param name="behavior">The behaviour, which runs in this mob's brain only.</param>
    /// <exception cref="ArgumentException">The brain has no such activity.</exception>
    public void AddBehavior(string activity, int priority, MobBehavior behavior);

    /// <summary>
    /// Queues <paramref name="sensor"/> to join after the brain's other sensors, registering the memories it fills, at
    /// the start of the brain's next tick.
    /// </summary>
    /// <param name="sensor">The sensor, which scans for this mob's brain only.</param>
    public void AddSensor(MobSensor sensor);
}
