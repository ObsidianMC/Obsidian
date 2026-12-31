using Obsidian.API.AI;
using Obsidian.Entities.AI.Brain;
using System.Threading;

namespace Obsidian.Entities;

/// <summary>What someone did that a villager remembers of them, vanilla's <c>ReputationEventType</c>.</summary>
internal enum ReputationEvent
{
    /// <summary>They traded with it.</summary>
    Traded,

    /// <summary>They hurt it.</summary>
    Hurt,

    /// <summary>It saw them kill a villager.</summary>
    Killed,

    /// <summary>They cured it from being a zombie villager.</summary>
    Cured,
}

// What a villager makes of what's done to it and before its eyes.
public sealed partial class Villager
{
    // Vanilla's entity events for the clouds over an angry villager and the sparkles around a content one.
    private const byte AngryEvent = 13;
    private const byte ContentEvent = 14;

    // The customer of a trade the villager hasn't remembered yet, vanilla's lastTradedPlayer. A click sets it on the
    // customer's thread, and the level's thread takes it out, both as one step.
    private IPlayer? unremembered;

    /// <summary>
    /// Vanilla's <c>Villager.onReputationEventFrom</c>: remembers what someone did, and shows its new prices if it's
    /// trading with them. Only the level's thread may call it.
    /// </summary>
    internal async ValueTask RememberAsync(ReputationEvent what, IEntity who)
    {
        switch (what)
        {
            case ReputationEvent.Traded:
                Gossips.Add(who.Uuid, GossipType.Trading, 2);
                break;
            case ReputationEvent.Hurt:
                Gossips.Add(who.Uuid, GossipType.MinorNegative, 25);
                break;
            case ReputationEvent.Killed:
                Gossips.Add(who.Uuid, GossipType.MajorNegative, 25);
                break;

            case ReputationEvent.Cured:
                Gossips.Add(who.Uuid, GossipType.MajorPositive, 20);
                Gossips.Add(who.Uuid, GossipType.MinorPositive, 25);
                break;
        }

        if (TradingPlayer?.Uuid == who.Uuid)
            await RefreshCustomerPricesAsync();
    }

    // Vanilla remembers a trade right after the brain's tick, once however many were made since the last. The brain
    // runs what's deferred here before anything else of the villager's tick.
    private protected override void UpdateBrainActivity(MobBrain brain)
    {
        if (Interlocked.Exchange(ref unremembered, null) is not IPlayer customer)
            return;

        brain.Defer(async () =>
        {
            await RememberAsync(ReputationEvent.Traded, customer);
            SendEntityEvent(ContentEvent);
        });
    }

    private protected override bool DiesAfterVoice => true;

    // Vanilla's Villager.setLastHurtByMob, which only something living can be.
    private protected override async ValueTask OnAttackedByAsync(IEntity attacker)
    {
        await base.OnAttackedByAsync(attacker);
        if (attacker is not Living)
            return;

        await RememberAsync(ReputationEvent.Hurt, attacker);
        if (Alive && attacker is IPlayer)
            SendEntityEvent(AngryEvent);
    }

    // Vanilla's tellWitnessesThatIWasMurdered: every villager the dying one last saw remembers who killed it.
    private async ValueTask TellWitnessesAsync(IEntity source)
    {
        var killer = Incoming is IncomingHit hit ? hit.Attacker : source;
        if (killer is null
            || ReferenceEquals(killer, this)
            || !MemoryStore.TryGet(VanillaMemories.VisibleMobs, out var visible))
        {
            return;
        }

        foreach (var witness in visible.Nearby.OfType<Villager>().Where(visible.Contains).ToList())
        {
            await witness.RememberAsync(ReputationEvent.Killed, killer);
        }
    }
}
