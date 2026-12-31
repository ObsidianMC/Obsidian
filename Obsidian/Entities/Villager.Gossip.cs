using Obsidian.Nbt;

namespace Obsidian.Entities;

// What the villager has heard about others, and the clocks that go with it.
public sealed partial class Villager
{
    // When the villager's gossip last faded, which it does once in this many ticks, counted from its first one.
    private const int GossipDecayInterval = 24000;

    /// <summary>What the villager has heard about others.</summary>
    internal VillagerGossips Gossips { get; } = new();

    /// <summary>The game time the villager's gossip last faded, or 0 before its first tick.</summary>
    internal long LastGossipDecay { get; set; }

    /// <summary>
    /// The game time the villager last gossiped with another, or 0 before the first. It isn't saved.
    /// </summary>
    /// <remarks>Villagers don't gossip yet, so it stays 0.</remarks>
    internal long LastGossip { get; set; }

    /// <summary>
    /// Reads the gossip from what the villager was loaded or cured with, which no longer keeps it: the next save has
    /// what the villager remembers by then.
    /// </summary>
    internal void ReadGossips(NbtCompound tag)
    {
        Gossips.Read(tag);
        UnmodeledData.Remove("Gossips");
    }

    // Vanilla's Villager.maybeDecayGossip, which runs last in every tick, with or without gossip. The gossip itself
    // doesn't fade yet, so only its clock goes on, which is saved.
    private void TickGossipClock()
    {
        var now = Level.LevelData.GameTime;
        if (LastGossipDecay == 0 || now >= LastGossipDecay + GossipDecayInterval)
            LastGossipDecay = now;
    }
}