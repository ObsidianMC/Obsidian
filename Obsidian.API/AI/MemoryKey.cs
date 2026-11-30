using System.Diagnostics.CodeAnalysis;
using Obsidian.API.Inventory.DataComponents;
using Obsidian.Nbt;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;

namespace Obsidian.API.AI;

/// <summary>
/// A kind of value a mob remembers, like vanilla's <c>MemoryModuleType</c>: an identifier, a value type and,
/// optionally, a codec that saves it the way a data component's codec does. Vanilla's are in
/// <see cref="VanillaMemories"/>; a plugin makes its own with <see cref="MemoryKey.Create{T}"/>.
/// </summary>
/// <remarks>
/// Keys are compared by reference; there is one per identifier. A memory without a codec isn't saved, like vanilla's.
/// A key a plugin makes is the plugin's: when the plugin unloads, it's no longer found and every mob drops it, with
/// its value.
/// </remarks>
public sealed class MemoryKey<T> : MemoryKey
{
    internal MemoryKey(string identifier, ComponentCodec<T>? codec) : base(identifier, typeof(T))
    {
        this.Codec = codec;
    }

    /// <summary>
    /// Saves and loads the memory's values in the mob's <c>Brain</c> compound, or <see langword="null"/> when the
    /// memory isn't saved.
    /// </summary>
    public ComponentCodec<T>? Codec { get; }

    /// <inheritdoc />
    public override bool IsSaved => this.Codec is not null;

    internal override INbtTag Encode(object value) => this.Codec!.Encode((T)value);

    internal override object Decode(INbtTag tag) => this.Codec!.Decode(tag)!;
}

/// <summary>
/// The untyped part of a <see cref="MemoryKey{T}"/>, and where keys are made.
/// </summary>
public abstract class MemoryKey
{
    private static readonly ConcurrentDictionary<string, MemoryKey> keys = new(StringComparer.Ordinal);

    private protected MemoryKey(string identifier, Type valueType)
    {
        this.Identifier = identifier;
        this.ValueType = valueType;
    }

    /// <summary>
    /// The key's identifier, like <c>minecraft:home</c>, which its saved values are written under.
    /// </summary>
    public string Identifier { get; }

    /// <summary>
    /// The type of the values the key holds.
    /// </summary>
    public Type ValueType { get; }

    /// <summary>
    /// Whether the key has a codec, so the mob saves its value.
    /// </summary>
    public abstract bool IsSaved { get; }

    /// <summary>
    /// Finds the load context of the plugin whose call is running, if any; the server sets it.
    /// </summary>
    internal static Func<AssemblyLoadContext?>? ResolveOwner { get; set; }

    // The load context of the plugin that made the key, or null for vanilla's and the server's.
    internal AssemblyLoadContext? Owner { get; init; }

    /// <summary>
    /// Whether the key is the plugin's whose code is in <paramref name="context"/>: the plugin made it, or its values
    /// are of the plugin's types.
    /// </summary>
    internal bool BelongsTo(AssemblyLoadContext context) =>
        this.Owner == context || AssemblyLoadContext.GetLoadContext(this.ValueType.Assembly) == context;

    /// <summary>
    /// Forgets the keys of the plugin whose code is in <paramref name="context"/>, which is unloading, so that they're
    /// no longer found; another key can then be made under their identifiers.
    /// </summary>
    internal static void Forget(AssemblyLoadContext context)
    {
        foreach (var entry in keys)
        {
            if (entry.Value.BelongsTo(context))
                keys.TryRemove(entry);
        }
    }

    // Encode and decode with the key's codec; only for saved keys.
    internal abstract INbtTag Encode(object value);

    internal abstract object Decode(INbtTag tag);

    /// <summary>
    /// Makes a memory key, or returns the one made before under the same identifier. A key made in a plugin's call is
    /// the plugin's.
    /// </summary>
    /// <param name="identifier">The key's identifier, in the plugin's namespace, like <c>myplugin:last_fed</c>.</param>
    /// <param name="codec">Saves the key's values with the mob, or <see langword="null"/> to not save them.</param>
    /// <exception cref="ArgumentException">
    /// The identifier is in vanilla's namespace, or a key of another value type has it.
    /// </exception>
    public static MemoryKey<T> Create<T>(string identifier, ComponentCodec<T>? codec = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(identifier);
        if (identifier.StartsWith("minecraft:", StringComparison.Ordinal))
            throw new ArgumentException("Vanilla's memories are in VanillaMemories.", nameof(identifier));

        return GetOrAdd(identifier, codec, ResolveOwner?.Invoke());
    }

    /// <summary>
    /// Finds the key made with <paramref name="identifier"/>, vanilla's or a plugin's.
    /// </summary>
    public static bool TryGet(string identifier, [NotNullWhen(true)] out MemoryKey? key)
    {
        // Vanilla's keys are made when VanillaMemories is first used.
        RuntimeHelpers.RunClassConstructor(typeof(VanillaMemories).TypeHandle);
        return keys.TryGetValue(identifier, out key);
    }

    internal static MemoryKey<T> Vanilla<T>(string identifier, ComponentCodec<T>? codec) =>
        GetOrAdd(identifier, codec, owner: null);

    private static MemoryKey<T> GetOrAdd<T>(string identifier, ComponentCodec<T>? codec, AssemblyLoadContext? owner)
    {
        var key = keys.GetOrAdd(
            identifier,
            static (id, made) => new MemoryKey<T>(id, made.codec) { Owner = made.owner },
            (codec, owner));
        if (key is MemoryKey<T> typed)
            return typed;

        throw new ArgumentException(
            $"The memory {identifier} holds {key.ValueType.Name}, not {typeof(T).Name}.",
            nameof(identifier));
    }

    /// <inheritdoc />
    public override string ToString() => this.Identifier;
}
