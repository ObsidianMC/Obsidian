using Obsidian.API.AI;
using Obsidian.Nbt;
using System.Collections;
using System.Diagnostics.CodeAnalysis;

namespace Obsidian.Entities.AI.Brain;

/// <summary>
/// A mob's memories: each registered key's value and time to live, and the saved entries of keys it hasn't
/// registered, kept as they were loaded. It reads and writes vanilla's <c>Brain</c> compound.
/// </summary>
internal sealed class MobMemories : IMobMemories
{
    // Vanilla's MemorySlot keeps Long.MAX_VALUE for a value that never expires.
    private const long Permanent = long.MaxValue;

    private readonly Dictionary<MemoryKey, Slot> slots = [];

    // Saved entries ({ value, ttl }) of keys not registered here, by identifier, written back as they were.
    private readonly Dictionary<string, NbtCompound> unknown = new(StringComparer.Ordinal);

    /// <summary>
    /// Whether any key is registered.
    /// </summary>
    public bool IsEmpty => this.slots.Count == 0;

    /// <summary>
    /// The registered keys.
    /// </summary>
    public IEnumerable<MemoryKey> Keys => this.slots.Keys;

    public void Register(MemoryKey key)
    {
        if (this.slots.ContainsKey(key))
            return;

        var slot = new Slot();
        this.slots.Add(key, slot);
        if (!this.unknown.Remove(key.Identifier, out var saved) || !key.IsSaved)
            return;

        // A value saved before the key was registered loads now.
        this.Load(key, slot, saved);
    }

    public bool IsRegistered(MemoryKey key) => this.slots.ContainsKey(key);

    public bool Has(MemoryKey key) => this.slots.TryGetValue(key, out var slot) && slot.Value is not null;

    public bool TryGet<T>(MemoryKey<T> key, [MaybeNullWhen(false)] out T value)
    {
        var slot = this.GetSlot(key);
        if (slot.Value is T typed)
        {
            value = typed;
            return true;
        }

        value = default;
        return false;
    }

    /// <summary>
    /// Gets the value of <paramref name="key"/>, or null when it holds none or isn't registered.
    /// </summary>
    public object? Peek(MemoryKey key) => this.slots.TryGetValue(key, out var slot) ? slot.Value : null;

    public long? GetTimeToLive(MemoryKey key)
    {
        var slot = this.GetSlot(key);
        return slot.Value is null || slot.TimeToLive == Permanent ? null : slot.TimeToLive;
    }

    public void Set<T>(MemoryKey<T> key, T? value) => this.SetValue(key, value, Permanent);

    public void Set<T>(MemoryKey<T> key, T? value, long timeToLive) => this.SetValue(key, value, timeToLive);

    public void Erase(MemoryKey key)
    {
        if (this.slots.TryGetValue(key, out var slot))
            slot.Clear();
    }

    /// <summary>
    /// Sets a value of any registered key, or erases it with null or an empty collection, like vanilla's
    /// Brain.setMemoryInternal. Does nothing when the key isn't registered.
    /// </summary>
    public void SetValue(MemoryKey key, object? value, long timeToLive)
    {
        if (!this.slots.TryGetValue(key, out var slot))
            return;

        if (value is null || IsEmptyCollection(value))
        {
            slot.Clear();
            return;
        }

        slot.Value = value;
        slot.TimeToLive = timeToLive;
    }

    /// <summary>
    /// Expires values whose time ran out and counts the others down, like vanilla's MemorySlot.tick: a value is
    /// checked before it's counted, so one with a tick left stays this tick and goes on the next.
    /// </summary>
    public void Tick()
    {
        foreach (var slot in this.slots.Values)
        {
            if (slot.Value is null || slot.TimeToLive == Permanent)
                continue;

            if (slot.TimeToLive <= 0)
                slot.Clear();
            else
                slot.TimeToLive--;
        }
    }

    /// <summary>
    /// Writes vanilla's <c>Brain</c> compound: <c>memories</c> holds each saved key's present value, with its time
    /// to live when it expires, and the entries of unregistered keys as they were loaded.
    /// </summary>
    public NbtCompound Save()
    {
        var memories = new NbtCompound("memories");
        foreach (var (key, slot) in this.slots)
        {
            if (slot.Value is null || !key.IsSaved)
                continue;

            var entry = new NbtCompound(key.Identifier);
            var value = key.Encode(slot.Value);
            value.Name = "value";
            entry.Add("value", value);
            if (slot.TimeToLive != Permanent)
                entry.Add("ttl", new NbtTag<long>("ttl", slot.TimeToLive));

            memories.Add(key.Identifier, entry);
        }

        foreach (var (identifier, entry) in this.unknown)
        {
            memories.Add(identifier, entry);
        }

        var brain = new NbtCompound("Brain");
        brain.Add("memories", memories);
        return brain;
    }

    /// <summary>
    /// Loads a saved <c>Brain</c> compound into the registered keys, replacing their values, and keeps the entries
    /// of the others for when they're registered. Like vanilla's, a missing <c>ttl</c> never expires.
    /// </summary>
    public void Load(NbtCompound brain)
    {
        this.unknown.Clear();
        if (!brain.TryGetTag<NbtCompound>("memories", out var memories))
            return;

        foreach (var (identifier, tag) in memories)
        {
            if (tag is not NbtCompound entry)
                continue;

            if (MemoryKey.TryGet(identifier, out var key) && this.slots.TryGetValue(key, out var slot) && key.IsSaved)
                this.Load(key, slot, entry);
            else
                this.unknown[identifier] = entry;
        }
    }

    private void Load(MemoryKey key, Slot slot, NbtCompound entry)
    {
        var value = key.Decode(entry["value"]);
        var timeToLive = entry.TryGetTag<NbtTag<long>>("ttl", out var ttl) ? ttl.Value : Permanent;
        this.SetValue(key, value, timeToLive);
    }

    private Slot GetSlot(MemoryKey key) =>
        this.slots.TryGetValue(key, out var slot)
            ? slot
            : throw new InvalidOperationException($"The memory {key} isn't registered.");

    // Brain.isEmptyCollection: vanilla erases a memory set to an empty collection.
    private static bool IsEmptyCollection(object value)
    {
        if (value is ICollection collection)
            return collection.Count == 0;

        if (value is string || value is not IEnumerable enumerable)
            return false;

        var enumerator = enumerable.GetEnumerator();
        try
        {
            return !enumerator.MoveNext();
        }
        finally
        {
            (enumerator as IDisposable)?.Dispose();
        }
    }

    private sealed class Slot
    {
        public object? Value { get; set; }

        public long TimeToLive { get; set; } = Permanent;

        public void Clear()
        {
            this.Value = null;
            this.TimeToLive = Permanent;
        }
    }
}
