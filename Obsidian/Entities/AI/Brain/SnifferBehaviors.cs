using Obsidian.API.AI;

namespace Obsidian.Entities.AI.Brain;

internal static class SnifferBehaviors
{
    /// <summary>
    /// Holds sniffing's place in the idle gate. It never starts: the sniffer doesn't sniff for soil yet. Its conditions
    /// register the memories sniffing works with.
    /// </summary>
    public static OneShotBehavior SniffingSlot() => new(
        "sniffing",
        [
            (VanillaMemories.WalkTarget, MemoryState.Absent),
            (VanillaMemories.SnifferSniffingTarget, MemoryState.Absent),
            (VanillaMemories.SniffCooldown, MemoryState.Absent),
        ],
        _ => false);
}

/// <summary>The shared panic at the sniffer's speed, which first drops its sniffing and digging work.</summary>
internal sealed class SnifferPanicBehavior() : AnimalPanicBehavior(2)
{
    protected override void Start(in BrainContext context)
    {
        SnifferAi.ResetSniffing(context.Mob);
        base.Start(context);
    }
}

/// <summary>
/// The sniffer smells the air for 40 to 80 ticks, a time drawn from the level's random, even while it walks. Nothing
/// interrupts it once it starts.
/// </summary>
internal sealed class SnifferScentingBehavior() : TimedBehavior(
    "scenting",
    [
        (VanillaMemories.IsPanicking, MemoryState.Absent),
        (VanillaMemories.SnifferDigging, MemoryState.Absent),
        (VanillaMemories.SnifferSniffingTarget, MemoryState.Absent),
        (VanillaMemories.SnifferHappy, MemoryState.Absent),
        (VanillaMemories.BreedTarget, MemoryState.Absent),
    ],
    40,
    80)
{
    protected override bool CanStart(in BrainContext context) => !context.Memories.Has(VanillaMemories.TemptingPlayer);

    protected override bool CanContinue(in BrainContext context) => true;

    protected override void Start(in BrainContext context) =>
        ((Sniffer)context.Mob).TransitionTo(SnifferState.Scenting);

    protected override void Finish(in BrainContext context) =>
        ((Sniffer)context.Mob).TransitionTo(SnifferState.Idling);
}

/// <summary>The sniffer is happy for 40 to 100 ticks after a dig leaves it so, then forgets it.</summary>
internal sealed class SnifferHappyBehavior() : TimedBehavior(
    "feeling_happy",
    [(VanillaMemories.SnifferHappy, MemoryState.Present)],
    40,
    100)
{
    protected override bool CanContinue(in BrainContext context) => true;

    protected override void Start(in BrainContext context) =>
        ((Sniffer)context.Mob).TransitionTo(SnifferState.FeelingHappy);

    protected override void Finish(in BrainContext context)
    {
        ((Sniffer)context.Mob).TransitionTo(SnifferState.Idling);
        context.Memories.Erase(VanillaMemories.SnifferHappy);
    }
}
