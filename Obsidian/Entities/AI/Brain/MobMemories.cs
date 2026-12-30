using Obsidian.API.AI;
using Obsidian.API.Data;
using Obsidian.Nbt;
using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.Loader;

namespace Obsidian.Entities.AI.Brain;

/// <summary>
/// A mob's memories: each registered key's value and time to live, and the saved entries of keys it can't load,
/// kept as they were loaded. It reads and writes vanilla's <c>Brain</c> compound.
/// </summary>
/// <remarks>
/// <para>
/// A saved key's value is encoded when it's set, and the compound <see cref="Save"/> returns is rebuilt whenever a
/// saved value, its time to live or a kept entry changes. Saving only reads that compound, so a save never runs a
/// codec (a plugin's among them) and never walks the store, whatever locks the saving thread holds.
/// </para>
/// <para>
/// <see cref="VanillaMemories.AttackTarget"/> is the owning mob's <see cref="IMob.Target"/>: reading it reads the
/// target and its time to live, and writing it throws, since a target changes only through the mob's cancellable
/// target path; the brain writes it through <see cref="MobBrain.ChangeTarget"/>.
/// </para>
/// </remarks>
internal sealed class MobMemories(Mob? owner = null) : IMobMemories
{
    // Vanilla's MemorySlot keeps Long.MAX_VALUE for a value that never expires.
    private const long Permanent = long.MaxValue;

    private readonly Dictionary<MemoryKey, Slot> slots = [];

    // Keep unknown keys as raw tags. Also keep compound entries when no slot or codec can load them.
    private readonly Dictionary<string, INbtTag> kept = new(StringComparer.Ordinal);

    // The Brain compound Save returns, replaced whole on each change and never changed after it's published.
    private volatile NbtCompound saved = Empty();

    /// <summary>
    /// Whether any key is registered.
    /// </summary>
    public bool IsEmpty => this.slots.Count == 0;

    /// <summary>
    /// The registered keys.
    /// </summary>
    public IEnumerable<MemoryKey> Keys => this.slots.Keys;

    /// <summary>
    /// Registers <paramref name="key"/>. A kept compound loads now if the key has a codec, or stays kept if it
    /// has none. Once the key is known, its entry must be a compound.
    /// </summary>
    /// <exception cref="Exception">The key's codec failed to decode its kept entry, which stays kept.</exception>
    public void Register(MemoryKey key)
    {
        if (this.slots.ContainsKey(key))
            return;

        var slot = new Slot();
        this.slots.Add(key, slot);
        if (!this.kept.TryGetValue(key.Identifier, out var tag))
            return;

        if (tag is NbtCompound entry)
        {
            if (!key.IsSaved)
                return;

            // A codec that throws leaves the entry kept.
            this.LoadEntry(key, slot, entry);
        }

        this.kept.Remove(key.Identifier);
        this.Publish();
    }

    public bool IsRegistered(MemoryKey key) => this.slots.ContainsKey(key);

    /// <summary>
    /// Drops the keys of the plugin whose code is in <paramref name="context"/>, which is unloading, with their values.
    /// A saved value is kept as it was encoded and written back, as a key nothing registered is, so it loads again
    /// when the plugin registers its key again; nothing kept holds the plugin's code. A value isn't kept once the
    /// identifier's live key has been set, erased or loaded here, so it can't come back after that key's value is
    /// erased or expires; a live key that's only registered leaves it kept until the live key is written.
    /// </summary>
    public void Forget(AssemblyLoadContext context)
    {
        var forgotten = this.slots.Keys.Where(key => key.BelongsTo(context)).ToList();
        if (forgotten.Count == 0)
            return;

        this.Unregister(forgotten);
    }

    /// <summary>
    /// Drops <paramref name="keys"/> with their values, keeping each saved value as <see cref="Forget"/> does.
    /// </summary>
    public void Unregister(IReadOnlyCollection<MemoryKey> keys)
    {
        if (keys.Count == 0)
            return;

        foreach (var key in keys)
        {
            if (!this.slots.Remove(key, out var slot) || slot.Value is null || slot.Encoded is null)
                continue;

            // Once the identifier's live key has been set, erased or loaded, its state replaces this value; a live key
            // only registered doesn't, so the saved value stays until the live key is written (which drops it).
            if (!IsLive(key) && MemoryKey.TryGet(key.Identifier, out var live)
                && this.slots.TryGetValue(live, out var liveSlot) && liveSlot.Written)
            {
                continue;
            }

            var entry = new NbtCompound(key.Identifier);
            entry.Add("value", slot.Encoded);
            if (slot.TimeToLive != Permanent)
                entry.Add("ttl", new NbtTag<long>("ttl", slot.TimeToLive));

            // An entry already kept for the identifier came after this key's value (a load the live key couldn't
            // decode), so it stays.
            this.kept.TryAdd(key.Identifier, entry);
        }

        this.Publish();
    }

    public bool Has(MemoryKey key) => this.Peek(key) is not null;

    public bool TryGet<T>(MemoryKey<T> key, [MaybeNullWhen(false)] out T value)
    {
        var slot = this.GetSlot(key);
        var current = IsAttackTarget(key) ? owner?.Target : slot.Value;
        if (current is T typed)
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
    public object? Peek(MemoryKey key)
    {
        if (!this.slots.TryGetValue(key, out var slot))
            return null;

        return IsAttackTarget(key) ? owner?.Target : slot.Value;
    }

    public long? GetTimeToLive(MemoryKey key)
    {
        var slot = this.GetSlot(key);
        if (IsAttackTarget(key))
            return owner?.AttackTargetTimeToLive;

        return slot.Value is null || slot.TimeToLive == Permanent ? null : slot.TimeToLive;
    }

    public void Set<T>(MemoryKey<T> key, T? value) => this.SetValue(key, value, Permanent);

    public void Set<T>(MemoryKey<T> key, T? value, long timeToLive) => this.SetValue(key, value, timeToLive);

    public void Erase(MemoryKey key) => this.SetValue(key, null, Permanent);

    /// <summary>
    /// Sets a value of any registered key, or erases it with null or an empty collection, like vanilla's
    /// Brain.setMemoryInternal. Does nothing when the key isn't registered. A saved key's value is encoded here, and
    /// a codec that throws leaves the old value.
    /// </summary>
    /// <exception cref="InvalidOperationException">The key is the attack target.</exception>
    public void SetValue(MemoryKey key, object? value, long timeToLive)
    {
        if (IsAttackTarget(key))
        {
            throw new InvalidOperationException(
                "The attack target memory is the mob's target: set it with IMob.SetTargetAsync.");
        }

        if (!this.slots.TryGetValue(key, out var slot))
            return;

        // A plugin's key can share its identifier with an older key of the plugin's that's still registered here. Its
        // first write, saved or not, hides that key's value, so it publishes.
        var first = !slot.Written && key.Owner is not null;

        if (value is null || IsEmptyCollection(value))
        {
            // Erasing also drops an entry kept for the key (one its codec couldn't decode), so a reload can't bring
            // the erased value back.
            var had = slot.Value is not null && key.IsSaved;
            slot.Clear();
            slot.Written = true;
            var dropped = this.kept.Remove(key.Identifier);
            if (had || first || dropped)
                this.Publish();
            return;
        }

        INbtTag? encoded = null;
        if (key.IsSaved)
        {
            // A detached copy, so neither the codec nor the caller can change the saved value afterwards, and a save
            // writes only built-in tags. A value whose tags can't be copied fails here and leaves the old value.
            encoded = AttachmentStorage.CopyValue(key.Identifier, key.Encode(value));
            encoded.Name = "value";
        }

        slot.Value = value;
        slot.TimeToLive = timeToLive;
        slot.Encoded = encoded;
        slot.Written = true;
        if (!key.IsSaved)
        {
            // An unsaved value has nothing to write, so an entry kept for the identifier stays to be written back.
            if (first)
                this.Publish();
            return;
        }

        // The value replaces any entry kept for the key.
        this.kept.Remove(key.Identifier);
        this.Publish();
    }

    /// <summary>
    /// Expires values whose time ran out and counts the others down, like vanilla's MemorySlot.tick: a value is
    /// checked before it's counted, so one with a tick left stays this tick and goes on the next. The attack target,
    /// the mob's own, is counted down too; it isn't erased here.
    /// </summary>
    /// <returns>Whether a registered attack target's time ran out, for the brain to erase it.</returns>
    public bool Tick()
    {
        var targetExpired = owner is not null
            && this.slots.ContainsKey(VanillaMemories.AttackTarget)
            && owner.CountDownAttackTarget();
        var savedChanged = false;
        foreach (var (key, slot) in this.slots)
        {
            if (slot.Value is null || slot.TimeToLive == Permanent)
                continue;

            if (slot.TimeToLive <= 0)
                slot.Clear();
            else
                slot.TimeToLive--;

            savedChanged |= key.IsSaved;
        }

        if (savedChanged)
            this.Publish();

        return targetExpired;
    }

    /// <summary>
    /// Gets vanilla's <c>Brain</c> compound: <c>memories</c> holds each saved key's present value, with its time to
    /// live when it expires, and the kept entries. It's shared until the memories next change; don't modify it.
    /// </summary>
    public NbtCompound Save() => this.saved;

    /// <summary>
    /// Loads a saved <c>Brain</c> compound into the registered keys with codecs, replacing their values, and keeps
    /// unknown keys as raw tags. A known key must have a compound entry. Compounds that cannot be loaded are kept.
    /// Like vanilla's, a missing <c>ttl</c> never expires.
    /// </summary>
    public void Load(NbtCompound brain)
    {
        this.kept.Clear();
        if (brain.TryGetTag<NbtCompound>("memories", out var memories))
        {
            foreach (var (identifier, tag) in memories)
            {
                if (!MemoryKey.TryGet(identifier, out var key))
                    this.kept[identifier] = tag;
                else if (tag is NbtCompound entry && !this.TryLoad(key, entry))
                    this.kept[identifier] = entry;
            }
        }
        this.Publish();
    }

    private bool TryLoad(MemoryKey key, NbtCompound entry)
    {
        if (!key.IsSaved || !this.slots.TryGetValue(key, out var slot))
            return false;

        try
        {
            this.LoadEntry(key, slot, entry);
            return true;
        }
        catch (Exception)
        {
            // Vanilla logs and drops a value its codec can't read; this keeps it as saved instead.
            return false;
        }
    }

    private void LoadEntry(MemoryKey key, Slot slot, NbtCompound entry)
    {
        // The codec decodes a copy, so it can't change the saved entry, which stays kept if decoding fails.
        var value = key.Decode(AttachmentStorage.CopyValue(key.Identifier, entry["value"]));
        var timeToLive = entry.TryGetNumber<long>("ttl", out var ttl) ? ttl : Permanent;
        slot.Written = true;
        if (value is null || IsEmptyCollection(value))
        {
            slot.Clear();
            return;
        }

        // The decoded entry's value is what a save writes back, so the codec doesn't run again.
        var encoded = entry["value"];
        slot.Value = value;
        slot.TimeToLive = timeToLive;
        slot.Encoded = encoded;
    }

    // Builds the compound Save returns from the encoded values and the kept entries, then publishes it. Its entries are
    // keyed by identifier: an unloaded plugin's key can still be registered here, until the level drops it, while a
    // new key holds its identifier. The key MemoryKey finds wins, then any other slot, then a kept entry. Once the
    // key MemoryKey finds has been written, no other slot speaks for its identifier, even while it holds no value.
    private void Publish()
    {
        HashSet<string>? decided = null;
        foreach (var (key, slot) in this.slots)
        {
            if (slot.Written && IsLive(key))
                (decided ??= new(StringComparer.Ordinal)).Add(key.Identifier);
        }

        var entries = new Dictionary<string, INbtTag>(StringComparer.Ordinal);
        foreach (var (key, slot) in this.slots)
        {
            if (slot.Value is null || slot.Encoded is null)
                continue;

            if (!IsLive(key) && (entries.ContainsKey(key.Identifier) || decided?.Contains(key.Identifier) == true))
                continue;

            var entry = new NbtCompound(key.Identifier);
            entry.Add("value", slot.Encoded);
            if (slot.TimeToLive != Permanent)
                entry.Add("ttl", new NbtTag<long>("ttl", slot.TimeToLive));

            entries[key.Identifier] = entry;
        }

        foreach (var (identifier, entry) in this.kept)
        {
            entries.TryAdd(identifier, entry);
        }

        var memories = new NbtCompound("memories");
        foreach (var (identifier, entry) in entries)
        {
            // Raw NBT can contain an empty key, which ordinary compound construction rejects.
            memories.SetReadTag(identifier, entry);
        }

        var brain = new NbtCompound("Brain");
        brain.Add("memories", memories);
        this.saved = brain;
    }

    private static bool IsLive(MemoryKey key) =>
        MemoryKey.TryGet(key.Identifier, out var live) && ReferenceEquals(live, key);

    private static NbtCompound Empty()
    {
        var brain = new NbtCompound("Brain");
        brain.Add("memories", new NbtCompound("memories"));
        return brain;
    }

    private static bool IsAttackTarget(MemoryKey key) => ReferenceEquals(key, VanillaMemories.AttackTarget);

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

        // The value as its key's codec encoded it, or null for a key without one.
        public INbtTag? Encoded { get; set; }

        // Whether the key has been set, erased or loaded here. Clearing leaves it set: once the identifier's live key
        // has been written, it alone decides what's saved for the identifier, so an older key's value can't come back.
        public bool Written { get; set; }

        public void Clear()
        {
            this.Value = null;
            this.TimeToLive = Permanent;
            this.Encoded = null;
        }
    }
}
