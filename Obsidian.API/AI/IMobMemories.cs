using System.Diagnostics.CodeAnalysis;

namespace Obsidian.API.AI;

/// <summary>
/// What a mob remembers, like vanilla's brain memories. A mob knows each <see cref="MemoryKey{T}"/> as unregistered,
/// registered but empty, or holding a value. A brain mob registers the keys its sensors and behaviours use; any mob
/// can register more with <see cref="Register"/>.
/// </summary>
/// <remarks>
/// <para>
/// Use it on the tick of the mob's level. A value can have a time to live in ticks: it's still there on the tick its
/// time runs out and gone on the next, as vanilla's are. Values with a codec are saved with the mob. A key's codec
/// encodes a value when it's set, not when the mob saves, so set a value again after changing it. On loading, a saved
/// value the mob can't load (its key isn't registered, has no codec, or its codec can't decode it) is kept as it was
/// saved and written back; it loads when its key is registered, if the key's codec decodes it.
/// </para>
/// <para>
/// <see cref="VanillaMemories.AttackTarget"/> is the mob's <see cref="IMob.Target"/>: once registered, it reads the
/// target, and writing or erasing it throws. Change the target with <see cref="IMob.SetTargetAsync"/>.
/// </para>
/// <para>
/// Writing the walk-target memory doesn't move a brain mob by itself: its movement behaviour takes it up when its own
/// checks pass. A plugin goal that moves the mob can be overridden when that behaviour starts or changes a path.
/// </para>
/// </remarks>
public interface IMobMemories
{
    /// <summary>
    /// Registers <paramref name="key"/>, so the mob can hold a value of it. Registering it again does nothing.
    /// </summary>
    /// <exception cref="Exception">
    /// The key's codec threw decoding a value saved before it was registered; the key is registered and the saved
    /// value is kept as it was.
    /// </exception>
    public void Register(MemoryKey key);

    /// <summary>
    /// Whether <paramref name="key"/> is registered, holding a value or not.
    /// </summary>
    public bool IsRegistered(MemoryKey key);

    /// <summary>
    /// Whether <paramref name="key"/> is registered and holds a value.
    /// </summary>
    public bool Has(MemoryKey key);

    /// <summary>
    /// Gets the value of <paramref name="key"/>.
    /// </summary>
    /// <returns>Whether the key holds a value.</returns>
    /// <exception cref="InvalidOperationException">The key isn't registered, as vanilla's brain throws.</exception>
    public bool TryGet<T>(MemoryKey<T> key, [MaybeNullWhen(false)] out T value);

    /// <summary>
    /// Gets how many ticks the value of <paramref name="key"/> has left, or <see langword="null"/> when it never
    /// expires or the key holds nothing.
    /// </summary>
    /// <exception cref="InvalidOperationException">The key isn't registered.</exception>
    public long? GetTimeToLive(MemoryKey key);

    /// <summary>
    /// Sets the value of <paramref name="key"/>, which never expires. Does nothing when the key isn't registered.
    /// Setting <see langword="null"/> or an empty collection erases the value, as vanilla's brain does.
    /// </summary>
    /// <exception cref="InvalidOperationException">The key is <see cref="VanillaMemories.AttackTarget"/>.</exception>
    public void Set<T>(MemoryKey<T> key, T? value);

    /// <summary>
    /// Sets the value of <paramref name="key"/> for <paramref name="timeToLive"/> ticks. Does nothing when the key
    /// isn't registered. Setting <see langword="null"/> or an empty collection erases the value.
    /// </summary>
    /// <exception cref="InvalidOperationException">The key is <see cref="VanillaMemories.AttackTarget"/>.</exception>
    public void Set<T>(MemoryKey<T> key, T? value, long timeToLive);

    /// <summary>
    /// Erases the value of <paramref name="key"/>, keeping it registered.
    /// </summary>
    /// <exception cref="InvalidOperationException">The key is <see cref="VanillaMemories.AttackTarget"/>.</exception>
    public void Erase(MemoryKey key);
}
