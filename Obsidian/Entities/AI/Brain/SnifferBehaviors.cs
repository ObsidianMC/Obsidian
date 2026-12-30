using Obsidian.API.AI;

namespace Obsidian.Entities.AI.Brain;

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

/// <summary>
/// An adult sniffs the ground for 40 to 80 ticks. Sniffing for the whole time picks the soil it walks to next, if it
/// finds any; an interruption doesn't look for soil, whose search draws from the mob's random.
/// </summary>
internal sealed class SnifferSniffingBehavior() : TimedBehavior(
    "sniffing",
    [
        (VanillaMemories.WalkTarget, MemoryState.Absent),
        (VanillaMemories.SnifferSniffingTarget, MemoryState.Absent),
        (VanillaMemories.SniffCooldown, MemoryState.Absent),
    ],
    40,
    80)
{
    private const float WalkSpeed = 1.25f;

    protected override bool CanStart(in BrainContext context) =>
        context.Mob is Sniffer { IsBaby: false, CanSniff: true };

    protected override bool CanContinue(in BrainContext context) => ((Sniffer)context.Mob).CanSniff;

    protected override void Start(in BrainContext context) =>
        ((Sniffer)context.Mob).TransitionTo(SnifferState.Sniffing);

    protected override void Finish(in BrainContext context)
    {
        var sniffer = (Sniffer)context.Mob;
        sniffer.TransitionTo(SnifferState.Idling);

        if (context.GameTime <= this.EndTime || sniffer.FindSoil() is not Vector soil)
            return;

        context.Memories.Set(VanillaMemories.SnifferSniffingTarget, soil);
        context.Memories.Set(
            VanillaMemories.WalkTarget,
            new WalkTarget(new PositionTarget.Block(soil), WalkSpeed, 0));
    }
}

/// <summary>
/// The sniffer walks to the soil it sniffed out, for up to 600 ticks. However the walk ends, it digs where its head is
/// if it can, which needn't be the soil it set out for.
/// </summary>
internal sealed class SnifferSearchingBehavior() : TimedBehavior(
    "searching",
    [
        (VanillaMemories.WalkTarget, MemoryState.Present),
        (VanillaMemories.IsPanicking, MemoryState.Absent),
        (VanillaMemories.SnifferSniffingTarget, MemoryState.Present),
    ],
    600,
    600)
{
    protected override bool CanStart(in BrainContext context) => ((Sniffer)context.Mob).CanSniff;

    protected override bool CanContinue(in BrainContext context)
    {
        var sniffer = (Sniffer)context.Mob;
        if (!sniffer.CanSniff)
        {
            sniffer.TransitionTo(SnifferState.Idling);
            return false;
        }

        return context.Memories.TryGet(VanillaMemories.WalkTarget, out var walk)
            && context.Memories.TryGet(VanillaMemories.SnifferSniffingTarget, out var soil)
            && AnimalBehaviors.CellOf(walk.Target) == soil;
    }

    protected override void Start(in BrainContext context) =>
        ((Sniffer)context.Mob).TransitionTo(SnifferState.Searching);

    protected override void Finish(in BrainContext context)
    {
        // Vanilla asks whether it can dig first. That probes a path, which moves the navigation's destination.
        var sniffer = (Sniffer)context.Mob;
        if (sniffer.CanDig() && sniffer.CanSniff)
            context.Memories.Set(VanillaMemories.SnifferDigging, true);

        context.Memories.Erase(VanillaMemories.WalkTarget);
        context.Memories.Erase(VanillaMemories.SnifferSniffingTarget);
    }
}

/// <summary>
/// The sniffer digs for 160 to 180 ticks. A whole dig starts the cooldown before it sniffs again and leaves it to
/// rise; an interrupted one is dropped.
/// </summary>
internal sealed class SnifferDiggingBehavior() : TimedBehavior(
    "digging",
    [
        (VanillaMemories.IsPanicking, MemoryState.Absent),
        (VanillaMemories.WalkTarget, MemoryState.Absent),
        (VanillaMemories.SnifferDigging, MemoryState.Present),
        (VanillaMemories.SniffCooldown, MemoryState.Absent),
    ],
    160,
    180)
{
    private const long SniffCooldown = 9600;

    protected override bool CanStart(in BrainContext context) => ((Sniffer)context.Mob).CanSniff;

    // Vanilla asks whether it can dig before it checks for love, so a fed sniffer still probes a path, which can move
    // the navigation's destination.
    protected override bool CanContinue(in BrainContext context) =>
        context.Memories.Has(VanillaMemories.SnifferDigging)
        && context.Mob is Sniffer sniffer
        && sniffer.CanDig()
        && sniffer.LoveTicks <= 0;

    protected override void Start(in BrainContext context) =>
        ((Sniffer)context.Mob).TransitionTo(SnifferState.Digging);

    protected override void Finish(in BrainContext context)
    {
        if (context.GameTime > this.EndTime)
            context.Memories.Set(VanillaMemories.SniffCooldown, MemoryFlag.Value, SniffCooldown);
        else
            SnifferAi.ResetSniffing(context.Mob);
    }
}

/// <summary>
/// The sniffer gets up from a dig over 40 ticks and is happy after it, even if the rise was cut short. Only a whole
/// rise remembers the place as explored.
/// </summary>
internal sealed class SnifferRisingBehavior() : TimedBehavior(
    "finished_digging",
    [
        (VanillaMemories.IsPanicking, MemoryState.Absent),
        (VanillaMemories.WalkTarget, MemoryState.Absent),
        (VanillaMemories.SnifferDigging, MemoryState.Present),
        (VanillaMemories.SniffCooldown, MemoryState.Present),
    ],
    40,
    40)
{
    protected override bool CanContinue(in BrainContext context) =>
        context.Memories.Has(VanillaMemories.SnifferDigging);

    protected override void Start(in BrainContext context) =>
        ((Sniffer)context.Mob).TransitionTo(SnifferState.Rising);

    protected override void Finish(in BrainContext context)
    {
        var sniffer = (Sniffer)context.Mob;
        sniffer.TransitionTo(SnifferState.Idling);
        if (context.GameTime > this.EndTime)
            sniffer.RememberExplored();

        context.Memories.Erase(VanillaMemories.SnifferDigging);
        context.Memories.Set(VanillaMemories.SnifferHappy, true);
    }
}
