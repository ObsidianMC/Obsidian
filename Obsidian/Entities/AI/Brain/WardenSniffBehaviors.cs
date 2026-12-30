using Obsidian.API.AI;

namespace Obsidian.Entities.AI.Brain;

/// <summary>How the warden goes to look at what disturbed it.</summary>
internal static class WardenSniffBehaviors
{
    private const float InvestigateSpeed = 0.7f;

    // In blocks: how near a disturbance is near enough, both to stay where it is and to end its walk there.
    private const int CloseEnough = 2;

    /// <summary>
    /// Vanilla's <c>GoToTargetLocation</c> for the last disturbance: without a target or a walk, walks to a block up to
    /// one off it on either axis and looks there. The offsets draw from the level's random, X before Z. A warden that's
    /// near already stays and draws nothing, but the behaviour still counts as run.
    /// </summary>
    public static OneShotBehavior ApproachDisturbance() => new(
        "approach_disturbance",
        [
            (VanillaMemories.DisturbanceLocation, MemoryState.Present),
            (VanillaMemories.AttackTarget, MemoryState.Absent),
            (VanillaMemories.WalkTarget, MemoryState.Absent),
            (VanillaMemories.LookTarget, MemoryState.Registered),
        ],
        context =>
        {
            var memories = context.Memories;
            if (!memories.TryGet(VanillaMemories.DisturbanceLocation, out var disturbance))
                return false;

            var away = context.Mob.Position.Floor() - (VectorD)disturbance;
            if (away.MagnitudeSquared() < CloseEnough * CloseEnough)
                return true;

            var offsetX = context.NextLevelInt(3) - 1;
            var offsetZ = context.NextLevelInt(3) - 1;
            var destination = new PositionTarget.Block(disturbance + new Vector(offsetX, 0, offsetZ));

            memories.Set(VanillaMemories.LookTarget, destination);
            memories.Set(VanillaMemories.WalkTarget, new WalkTarget(destination, InvestigateSpeed, CloseEnough));
            return true;
        });
}

/// <summary>
/// Vanilla's <c>Sniffing</c>: the warden sniffs for 84 ticks, which nothing cuts short. However it ends, the warden
/// stands up and goes for the nearest entity it may attack, as its sensor last saw it: it's angrier at one that's near,
/// and at any distance remembers its block as a disturbance unless it has one already.
/// </summary>
internal sealed class WardenSniffingBehavior() : TimedBehavior(
    "sniffing",
    [
        (VanillaMemories.IsSniffing, MemoryState.Present),
        (VanillaMemories.AttackTarget, MemoryState.Absent),
        (VanillaMemories.WalkTarget, MemoryState.Absent),
        (VanillaMemories.LookTarget, MemoryState.Registered),
        (VanillaMemories.NearestAttackable, MemoryState.Registered),
        (VanillaMemories.DisturbanceLocation, MemoryState.Registered),
        (VanillaMemories.SniffCooldown, MemoryState.Registered),
    ],
    SniffTicks,
    SniffTicks)
{
    private const int SniffTicks = 84;

    // Loud enough to be heard past the usual 16 blocks.
    private const float SniffVolume = 5;

    // How near the entity has to be to anger the warden, in blocks. One exactly as far doesn't.
    private const double HorizontalRange = 6;
    private const double VerticalRange = 20;

    protected override bool CanContinue(in BrainContext context) => true;

    protected override void Start(in BrainContext context) =>
        context.Mob.PlaySound("minecraft:entity.warden.sniff", SniffVolume);

    protected override void Finish(in BrainContext context)
    {
        var warden = (Warden)context.Mob;
        if (warden.Pose == Pose.Sniffing)
            warden.SetPose(Pose.Standing);

        var memories = context.Memories;
        memories.Erase(VanillaMemories.IsSniffing);

        if (!memories.TryGet(VanillaMemories.NearestAttackable, out var found) || !warden.CanTarget(found))
            return;

        // The anger may change the target, which asks plugins first.
        var level = context.Level;
        warden.Brain!.Defer(async () =>
        {
            if (IsNear(warden, found))
                await warden.IncreaseAngerAsync(found);

            if (warden.CanGoOnIn(level) && !warden.MemoryStore.Has(VanillaMemories.DisturbanceLocation))
                warden.SetDisturbance((Vector)found.Position.Floor());
        });
    }

    private static bool IsNear(Warden warden, IEntity found)
    {
        var away = found.Position - warden.Position;
        return away.X * away.X + away.Z * away.Z < HorizontalRange * HorizontalRange
            && away.Y * away.Y < VerticalRange * VerticalRange;
    }
}
