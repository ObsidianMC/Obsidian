using Obsidian.Nbt;

namespace Obsidian.Entities;

// What the villager has heard about others, and the clocks that go with it.
public sealed partial class Villager
{
    // When the villager's gossip last faded, which it does once in this many ticks, counted from its first one.
    private const int GossipDecayInterval = 24000;

    // How long after a talk the villager neither hears nor tells anything.
    private const int GossipInterval = 1200;

    /// <summary>What the villager has heard about others.</summary>
    internal VillagerGossips Gossips { get; } = new();

    /// <summary>The game time the villager's gossip last faded, or 0 before its first tick.</summary>
    internal long LastGossipDecay { get; set; }

    /// <summary>
    /// The game time the villager last gossiped with another, or 0 before the first. It isn't saved.
    /// </summary>
    internal long LastGossip { get; private set; }

    /// <summary>
    /// Vanilla's <c>Villager.gossip</c>: hears what another villager has to tell, unless either of them talked within
    /// the last minute. It goes one way: the other then hears nothing back for as long.
    /// </summary>
    /// <returns>Whether it heard something, which can change its prices.</returns>
    internal bool HearGossipOf(Villager teller)
    {
        var now = Level.LevelData.GameTime;
        if (!MayGossip(now) || !teller.MayGossip(now))
            return false;

        var isAnyHeard = Gossips.HearFrom(teller.Gossips, Random);
        LastGossip = now;
        teller.LastGossip = now;
        return isAnyHeard;
    }

    /// <summary>
    /// Reads the gossip from what the villager was loaded or cured with, which no longer keeps it: the next save has
    /// what the villager remembers by then.
    /// </summary>
    internal void ReadGossips(NbtCompound tag)
    {
        Gossips.Read(tag);
        UnmodeledData.Remove("Gossips");
    }

    // A clock set back to before the last talk doesn't keep the villager from the next.
    private bool MayGossip(long now) => now < LastGossip || now >= LastGossip + GossipInterval;

    // Vanilla's Villager.maybeDecayGossip, which runs last in every tick, with or without gossip. However many days
    // have passed since the last time, gossip fades once.
    private void TickGossipClock()
    {
        var now = Level.LevelData.GameTime;
        if (LastGossipDecay == 0)
        {
            LastGossipDecay = now;
            return;
        }

        if (now < LastGossipDecay + GossipDecayInterval)
            return;

        Gossips.Fade();
        LastGossipDecay = now;
    }
}