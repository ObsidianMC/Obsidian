namespace Obsidian.API.AI;

/// <summary>
/// A memory a <see cref="MobBehavior"/> needs before it starts, like vanilla's behaviours' entry conditions.
/// </summary>
/// <param name="Key">The memory.</param>
/// <param name="Requirement">What it must hold.</param>
public readonly record struct MemoryCondition(MemoryKey Key, MemoryRequirement Requirement)
{
    /// <summary>
    /// Needs <paramref name="key"/> to hold a value.
    /// </summary>
    public static MemoryCondition Present(MemoryKey key) => new(key, MemoryRequirement.Present);

    /// <summary>
    /// Needs <paramref name="key"/> to be registered and hold no value.
    /// </summary>
    public static MemoryCondition Absent(MemoryKey key) => new(key, MemoryRequirement.Absent);

    /// <summary>
    /// Needs <paramref name="key"/> to be registered, holding a value or not.
    /// </summary>
    public static MemoryCondition Registered(MemoryKey key) => new(key, MemoryRequirement.Registered);
}

/// <summary>
/// What a <see cref="MemoryCondition"/> needs of its memory.
/// </summary>
public enum MemoryRequirement
{
    /// <summary>The memory holds a value.</summary>
    Present,

    /// <summary>The memory is registered and holds no value.</summary>
    Absent,

    /// <summary>The memory is registered, holding a value or not.</summary>
    Registered,
}
