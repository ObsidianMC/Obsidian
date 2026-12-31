using Obsidian.Nbt;
using Obsidian.Nbt.Interfaces;

namespace Obsidian.Entities;

/// <summary>A kind of thing villagers say of someone, as vanilla's <c>GossipType</c>.</summary>
/// <param name="Name">The name it's saved under.</param>
/// <param name="Weight">What each point of it counts for in a reputation.</param>
/// <param name="Cap">The most a villager remembers of it about one target.</param>
/// <param name="FadesBy">How much of it is forgotten each time gossip fades.</param>
/// <param name="LostInTelling">How much less of it another villager hears than its teller remembers.</param>
internal sealed record GossipType(string Name, int Weight, int Cap, int FadesBy, int LostInTelling)
{
    public static readonly GossipType MajorNegative = new("major_negative", -5, 100, 10, 10);
    public static readonly GossipType MinorNegative = new("minor_negative", -1, 200, 20, 20);
    public static readonly GossipType MinorPositive = new("minor_positive", 1, 25, 1, 5);
    public static readonly GossipType MajorPositive = new("major_positive", 5, 20, 0, 20);
    public static readonly GossipType Trading = new("trading", 1, 25, 2, 20);

    private static readonly GossipType[] all =
        [MajorNegative, MinorNegative, MinorPositive, MajorPositive, Trading];

    /// <summary>The type saved as <paramref name="name"/>, or null.</summary>
    public static GossipType? Named(string name) => Array.Find(all, type => type.Name == name);
}

/// <summary>What a villager remembers of one kind about one target.</summary>
internal readonly record struct Gossip(Guid Target, GossipType Type, int Value);

/// <summary>What a villager has heard about others, as vanilla's <c>GossipContainer</c>.</summary>
/// <remarks>
/// Only the level's thread changes it. Each change puts a new array in place of the old one, so a save on another
/// thread reads a whole one.
/// </remarks>
internal sealed class VillagerGossips
{
    private const string SaveName = "Gossips";

    // An entry that falls below this is forgotten.
    private const int LeastValue = 2;

    // How often a villager picks an entry of another's to hear, each time they talk.
    private const int DrawsPerTalk = 10;

    /// <summary>Every entry, at most one of each type about a target.</summary>
    public ImmutableArray<Gossip> Entries { get; private set; } = [];

    /// <summary>What the target is worth to the villager: every point about it by its type's weight.</summary>
    public int ReputationOf(Guid target)
    {
        var reputation = 0;
        foreach (var gossip in this.Entries)
        {
            if (gossip.Target == target)
                reputation += gossip.Value * gossip.Type.Weight;
        }

        return reputation;
    }

    /// <summary>
    /// Adds to what's remembered about the target, up to the type's cap. What comes to too little is forgotten.
    /// </summary>
    public void Add(Guid target, GossipType type, int amount)
    {
        var value = Math.Min(this.ValueOf(target, type) + amount, type.Cap);
        this.Set(target, type, value >= LeastValue ? value : 0);
    }

    /// <summary>
    /// Vanilla's <c>transferFrom</c>: hears some of what another villager remembers, each entry worth a little less
    /// than to its teller, and keeps it where that's more than it knew. It draws which entries, the likelier the more
    /// they count for in a reputation; one drawn again adds nothing. Nothing to tell takes no draws.
    /// </summary>
    /// <param name="random">The listener's own random. The seed decides which entries pass, as in vanilla.</param>
    /// <returns>Whether any entry was picked, also if it was worth too little to pass.</returns>
    public bool HearFrom(VillagerGossips teller, Random random)
    {
        var told = teller.Entries;
        if (told.IsEmpty)
            return false;

        var total = told.Sum(Importance);
        var picked = new HashSet<Gossip>();
        for (var draw = 0; draw < DrawsPerTalk; draw++)
        {
            picked.Add(PickByImportance(told, random.Next(total)));
        }

        foreach (var (target, type, value) in picked)
        {
            var heard = value - type.LostInTelling;
            if (heard >= LeastValue && heard > this.ValueOf(target, type))
                this.Set(target, type, heard);
        }

        return true;
    }

    /// <summary>Lets every entry fade once. What comes to too little is forgotten.</summary>
    public void Fade()
    {
        this.Entries =
        [
            .. this.Entries
                .Select(gossip => gossip with { Value = gossip.Value - gossip.Type.FadesBy })
                .Where(gossip => gossip.Value >= LeastValue)
        ];
    }

    /// <summary>Reads the villager's save, in place of everything remembered so far.</summary>
    /// <remarks>Like vanilla's, it takes any positive value, also one over the type's cap.</remarks>
    public void Read(NbtCompound tag)
    {
        this.Entries = [];
        if (!tag.TryGetTag<NbtList>(SaveName, out var saved))
            return;

        foreach (var entry in saved.OfType<NbtCompound>())
        {
            if (!entry.TryGetTag<NbtArray<int>>("Target", out var target)
                || target.Count != 4
                || !entry.TryGetTagValue<string>("Type", out var name)
                || GossipType.Named(name) is not GossipType type
                || !entry.TryGetNumber<int>("Value", out var value)
                || value <= 0)
            {
                continue;
            }

            this.Set(EntityNbt.UuidFromInts(target.GetArray()), type, value);
        }
    }

    /// <summary>Writes the entries as vanilla does.</summary>
    public void Write(INbtWriter writer)
    {
        var entries = this.Entries;
        if (entries.IsEmpty)
        {
            writer.WriteListStart(SaveName, NbtTagType.End, 0);
            writer.EndList();
            return;
        }

        var saved = new NbtList(NbtTagType.Compound, SaveName);
        foreach (var (target, type, value) in entries)
        {
            saved.Add(new NbtCompound
            {
                new NbtArray<int>("Target", EntityNbt.UuidToInts(target)),
                new NbtTag<string>("Type", type.Name),
                new NbtTag<int>("Value", value)
            });
        }

        writer.WriteTag(saved);
    }

    // Puts the value in the entry's place, at the end if there's none yet, or takes the entry out for zero.
    private void Set(Guid target, GossipType type, int value)
    {
        var entries = this.Entries;
        var gossip = new Gossip(target, type, value);
        var index = 0;
        while (index < entries.Length && !IsAbout(entries[index], target, type))
        {
            index++;
        }

        if (index == entries.Length)
            this.Entries = value > 0 ? entries.Add(gossip) : entries;
        else
            this.Entries = value > 0 ? entries.SetItem(index, gossip) : entries.RemoveAt(index);
    }

    private int ValueOf(Guid target, GossipType type) =>
        this.Entries.FirstOrDefault(gossip => IsAbout(gossip, target, type)).Value;

    private static int Importance(Gossip gossip) => Math.Abs(gossip.Value * gossip.Type.Weight);

    // The entry a roll below the sum of them all falls on, each being as wide as it's important.
    private static Gossip PickByImportance(ImmutableArray<Gossip> entries, int roll)
    {
        var index = 0;
        while (roll >= Importance(entries[index]))
        {
            roll -= Importance(entries[index]);
            index++;
        }

        return entries[index];
    }

    private static bool IsAbout(Gossip gossip, Guid target, GossipType type) =>
        gossip.Target == target && gossip.Type == type;
}