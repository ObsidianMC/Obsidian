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
/// A key a plugin makes is the plugin's, and so is one whose values or codec are the plugin's code: when the plugin
/// unloads, it's no longer found and every mob drops it, with its value.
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

    private protected override bool CodecIsFrom(AssemblyLoadContext context) =>
        this.Codec is not null && (IsFrom(this.Codec.Encode, context) || IsFrom(this.Codec.Decode, context));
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
    /// Whether the key is the plugin's whose code is in <paramref name="context"/>: the plugin made it, its values are
    /// of the plugin's types (the value type or any of its generic arguments, at any depth), or its codec is the
    /// plugin's code.
    /// </summary>
    internal bool BelongsTo(AssemblyLoadContext context) =>
        this.Owner == context || IsFrom(this.ValueType, context) || this.CodecIsFrom(context);

    // Whether the codec's encode or decode delegate is the plugin's: any of its methods' declaring types or targets is.
    private protected abstract bool CodecIsFrom(AssemblyLoadContext context);

    private protected static bool IsFrom(Delegate? method, AssemblyLoadContext context)
    {
        if (method is null)
            return false;

        foreach (var single in method.GetInvocationList())
        {
            var declaring = single.Method.DeclaringType;
            if (declaring is not null && IsFrom(declaring, context))
                return true;

            if (single.Target is not null && IsFrom(single.Target.GetType(), context))
                return true;
        }

        return false;
    }

    // Whether the type, its element type or any of its generic arguments, at any depth, is in the context.
    private static bool IsFrom(Type type, AssemblyLoadContext context)
    {
        if (AssemblyLoadContext.GetLoadContext(type.Assembly) == context)
            return true;

        if (type.HasElementType && IsFrom(type.GetElementType()!, context))
            return true;

        if (!type.IsGenericType)
            return false;

        foreach (var argument in type.GetGenericArguments())
        {
            if (IsFrom(argument, context))
                return true;
        }

        return false;
    }

    // The load context, other than the default one, that a key of these values and codec belongs to as BelongsTo
    // infers it, for a key made outside any plugin's call; null when it's none.
    private static AssemblyLoadContext? InferOwner(Type valueType, params Delegate?[] codec)
    {
        var owner = ContextOf(valueType);
        foreach (var method in codec)
        {
            if (method is null)
                continue;

            foreach (var single in method.GetInvocationList())
            {
                var declaring = single.Method.DeclaringType;
                if (declaring is not null)
                    owner ??= ContextOf(declaring);

                if (single.Target is not null)
                    owner ??= ContextOf(single.Target.GetType());
            }
        }

        return owner;
    }

    // The first context other than the default one that holds the type, its element type or any of its generic
    // arguments, at any depth.
    private static AssemblyLoadContext? ContextOf(Type type)
    {
        var context = AssemblyLoadContext.GetLoadContext(type.Assembly);
        if (context is not null && context != AssemblyLoadContext.Default)
            return context;

        if (type.HasElementType)
            return ContextOf(type.GetElementType()!);

        if (!type.IsGenericType)
            return null;

        foreach (var argument in type.GetGenericArguments())
        {
            var found = ContextOf(argument);
            if (found is not null)
                return found;
        }

        return null;
    }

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
    /// Makes a memory key, or returns the one made before under the same identifier. A key made in a plugin's call, or
    /// outside any plugin's call with values or a codec of a plugin's, is the plugin's, and only that plugin gets it
    /// again: identifiers are each plugin's own.
    /// </summary>
    /// <param name="identifier">The key's identifier, in the plugin's namespace, like <c>myplugin:last_fed</c>.</param>
    /// <param name="codec">Saves the key's values with the mob, or <see langword="null"/> to not save them.</param>
    /// <exception cref="ArgumentException">
    /// The identifier is in vanilla's namespace, another plugin's key has it, or a key of another value type has it.
    /// </exception>
    /// <exception cref="InvalidOperationException">The call is work of a plugin that's unloading.</exception>
    public static MemoryKey<T> Create<T>(string identifier, ComponentCodec<T>? codec = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(identifier);
        if (identifier.StartsWith("minecraft:", StringComparison.Ordinal))
            throw new ArgumentException("Vanilla's memories are in VanillaMemories.", nameof(identifier));

        // A key made outside any plugin's call is still the plugin's whose types or codec it holds, so the identifier
        // is that plugin's too.
        var owner = ResolveOwner?.Invoke() ?? InferOwner(typeof(T), codec?.Encode, codec?.Decode);
        return GetOrAdd(identifier, codec, owner);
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
        if (key.Owner is not null && key.Owner != owner)
        {
            throw new ArgumentException(
                $"The memory {identifier} is another plugin's; use an identifier in your plugin's own namespace.",
                nameof(identifier));
        }

        if (key is MemoryKey<T> typed)
            return typed;

        throw new ArgumentException(
            $"The memory {identifier} holds {key.ValueType.Name}, not {typeof(T).Name}.",
            nameof(identifier));
    }

    /// <inheritdoc />
    public override string ToString() => this.Identifier;
}
