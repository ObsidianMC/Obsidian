using Obsidian.Nbt;
using Obsidian.WorldData;
using System.Collections.Immutable;
using System.Threading;

namespace Obsidian.Entities;

/// <summary>
/// Whom a warden is angry at, and how much. Entities it knows are suspects, sorted by who it would turn on first.
/// Those from a save, or that were unloaded, are kept by UUID until the level has them again.
/// </summary>
/// <remarks>
/// The warden's tick and its hits change it. Each change replaces the whole state, so a save on another thread always
/// reads a consistent one.
/// </remarks>
/// <param name="isTargetable">Whether the warden may target an entity now.</param>
internal sealed class WardenAnger(Func<IEntity, bool> isTargetable)
{
    /// <summary>The anger from which the warden is agitated.</summary>
    internal const int AgitatedThreshold = 40;

    /// <summary>The anger from which the warden is angry, and roars and fights.</summary>
    internal const int AngryThreshold = 80;

    // What an increase stops at. Anger added from a save can still go over it, until the next increase.
    private const int Limit = 150;

    // A lookup of the saved UUIDs is this many decays after the last.
    private const int LookupInterval = 2;

    internal readonly record struct Suspect(IEntity Entity, int Amount);

    private sealed record State(
        ImmutableArray<Suspect> Suspects,
        ImmutableDictionary<Guid, int> Unresolved,
        int LookupDelay);

    private readonly Lock stateLock = new();
    private volatile State state = new(
        [],
        ImmutableDictionary<Guid, int>.Empty,
        Random.Shared.Next(LookupInterval + 1));

    /// <summary>
    /// The decays left until saved UUIDs are looked up in the level. A new warden's is drawn, as vanilla's is, from a
    /// random of its own.
    /// </summary>
    internal int LookupDelay
    {
        get => this.state.LookupDelay;
        set
        {
            lock (this.stateLock)
                this.state = this.state with { LookupDelay = value };
        }
    }

    /// <summary>The suspects the warden knows, the one it would turn on first at the front.</summary>
    internal ImmutableArray<Suspect> Suspects => this.state.Suspects;

    /// <summary>The anger at entities the level hasn't been found to have, by UUID.</summary>
    internal ImmutableDictionary<Guid, int> Unresolved => this.state.Unresolved;

    /// <summary>The most anger at any suspect, whether or not it can be targeted.</summary>
    internal int Highest => this.Suspects.Select(suspect => suspect.Amount).DefaultIfEmpty(0).Max();

    /// <summary>The first suspect the warden may target now.</summary>
    internal ILiving? ActiveSuspect =>
        this.Suspects.Select(suspect => suspect.Entity).FirstOrDefault(isTargetable) as ILiving;

    /// <summary>The anger at <paramref name="entity"/>, 0 when it's no suspect.</summary>
    internal int AmountOf(IEntity entity) =>
        this.Suspects.FirstOrDefault(suspect => ReferenceEquals(suspect.Entity, entity)).Amount;

    /// <summary>
    /// Adds to the anger at <paramref name="entity"/>, up to the limit. A new suspect also takes back what was saved for
    /// its UUID, on top of that limit.
    /// </summary>
    /// <returns>The anger at it now.</returns>
    internal int Increase(IEntity entity, int increment)
    {
        var uuid = entity.Uuid;
        lock (this.stateLock)
        {
            var (suspects, unresolved, lookupDelay) = this.state;
            var index = IndexOf(suspects, entity);
            var previous = index >= 0 ? suspects[index].Amount : 0;
            var amount = Math.Min(Limit, previous + increment);
            if (index >= 0)
            {
                suspects = suspects.SetItem(index, new Suspect(entity, amount));
            }
            else
            {
                amount += unresolved.GetValueOrDefault(uuid);
                unresolved = unresolved.Remove(uuid);
                suspects = suspects.Add(new Suspect(entity, amount));
            }

            this.state = new State(Sorted(suspects), unresolved, lookupDelay);
            return amount;
        }
    }

    /// <summary>Drops the anger at an entity the warden knows. What's saved for its UUID stays.</summary>
    internal void Clear(IEntity entity)
    {
        lock (this.stateLock)
        {
            var suspects = this.state.Suspects.RemoveAll(suspect => ReferenceEquals(suspect.Entity, entity));
            this.state = this.state with { Suspects = suspects };
        }
    }

    /// <summary>
    /// Fades every anger by one, which vanilla does each second, and drops what reaches zero. Every other time it first
    /// looks up the saved UUIDs in <paramref name="level"/>. A suspect that can't be targeted any more is dropped, and
    /// one that was unloaded, or went to another dimension, is kept by UUID.
    /// </summary>
    internal void Decay(AbstractLevel level)
    {
        while (true)
        {
            // Targetability and level lookups run outside the lock. Publish only if that snapshot is still current.
            var snapshot = this.state;
            var decayed = this.Decayed(snapshot, level);
            lock (this.stateLock)
            {
                if (!ReferenceEquals(this.state, snapshot))
                    continue;

                this.state = decayed;
                return;
            }
        }
    }

    private State Decayed(State snapshot, AbstractLevel level)
    {
        var (suspects, saved, lookupDelay) = snapshot;
        var known = suspects.ToList();

        if (--lookupDelay <= 0)
        {
            lookupDelay = LookupInterval;
            foreach (var (uuid, amount) in saved)
            {
                if (level.FindEntity(uuid) is not IEntity entity)
                    continue;

                // Like vanilla's, a saved amount replaces what the warden already holds against the entity.
                var index = known.FindIndex(suspect => ReferenceEquals(suspect.Entity, entity));
                if (index >= 0)
                {
                    known[index] = new Suspect(entity, amount);
                }
                else
                {
                    known.Add(new Suspect(entity, amount));
                }

                saved = saved.Remove(uuid);
            }
        }

        var unresolved = saved
            .Where(entry => entry.Value > 1)
            .ToImmutableDictionary(entry => entry.Key, entry => entry.Value - 1);

        var kept = new List<Suspect>();
        foreach (var (entity, amount) in known)
        {
            if (amount <= 1)
                continue;

            if (!ReferenceEquals(level.FindEntity(entity.Uuid), entity))
            {
                if (entity is ILiving { Health: > 0 })
                {
                    unresolved = unresolved.SetItem(entity.Uuid, amount - 1);
                }
            }
            else if (isTargetable(entity))
            {
                kept.Add(new Suspect(entity, amount - 1));
            }
        }

        return new State(Sorted(kept), unresolved, lookupDelay);
    }

    /// <summary>Gets vanilla's <c>anger</c> compound: the suspects in order, then the unresolved.</summary>
    internal NbtCompound Save()
    {
        var (suspects, unresolved, _) = this.state;
        var entries = new NbtList(NbtTagType.Compound, "suspects");
        foreach (var (entity, amount) in suspects)
        {
            entries.Add(SaveEntry(entity.Uuid, amount));
        }

        foreach (var (uuid, amount) in unresolved)
        {
            entries.Add(SaveEntry(uuid, amount));
        }

        var anger = new NbtCompound("anger");
        if (entries.Count > 0)
            anger.Add(entries);

        return anger;
    }

    /// <summary>
    /// Replaces everything with what a save's <c>anger</c> compound holds, all of it unresolved. Of two entries for one
    /// UUID the last counts. As in vanilla, one unreadable entry discards the whole list.
    /// </summary>
    internal void Load(NbtCompound? anger)
    {
        var unresolved = ImmutableDictionary<Guid, int>.Empty;
        if (anger is not null && anger.TryGetTag<NbtList>("suspects", out var entries))
        {
            foreach (var tag in entries)
            {
                if (tag is not NbtCompound entry
                    || !entry.TryGetTag<NbtArray<int>>("uuid", out var uuid)
                    || uuid.Count != 4
                    || !entry.TryGetNumber<int>("anger", out var amount)
                    || amount < 0)
                {
                    unresolved = ImmutableDictionary<Guid, int>.Empty;
                    break;
                }

                unresolved = unresolved.SetItem(EntityNbt.UuidFromInts(uuid.GetArray()), amount);
            }
        }

        this.ReplaceFromSave(unresolved);
    }

    /// <summary>
    /// Loads the list of anger Obsidian saved before it used vanilla's format, whose UUIDs are strings.
    /// </summary>
    internal void LoadLegacy(NbtList entries)
    {
        var unresolved = ImmutableDictionary<Guid, int>.Empty;
        foreach (var entry in entries.OfType<NbtCompound>())
        {
            if (entry.TryGetTagValue<string>("uuid", out var text)
                && Guid.TryParse(text, out var uuid)
                && entry.TryGetNumber<int>("anger", out var amount)
                && amount > 0)
            {
                unresolved = unresolved.SetItem(uuid, Math.Min(Limit, amount));
            }
        }

        this.ReplaceFromSave(unresolved);
    }

    private void ReplaceFromSave(ImmutableDictionary<Guid, int> unresolved)
    {
        lock (this.stateLock)
            this.state = new State([], unresolved, Random.Shared.Next(LookupInterval + 1));
    }

    private static NbtCompound SaveEntry(Guid uuid, int amount) => new()
    {
        new NbtArray<int>("uuid", EntityNbt.UuidToInts(uuid)),
        new NbtTag<int>("anger", amount),
    };

    private static int IndexOf(ImmutableArray<Suspect> suspects, IEntity entity)
    {
        for (var index = 0; index < suspects.Length; index++)
        {
            if (ReferenceEquals(suspects[index].Entity, entity))
                return index;
        }

        return -1;
    }

    // Those it's angry at first, players before others within each half, then by anger. Equals keep their order: it
    // decides whom vanilla's warden turns on.
    private static ImmutableArray<Suspect> Sorted(IEnumerable<Suspect> suspects) =>
    [
        .. suspects
            .OrderByDescending(suspect => suspect.Amount >= AngryThreshold)
            .ThenByDescending(suspect => suspect.Entity is IPlayer)
            .ThenByDescending(suspect => suspect.Amount)
    ];
}
