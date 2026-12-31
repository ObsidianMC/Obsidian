using Obsidian.API.AI;

namespace Obsidian.Entities.AI.Brain;

/// <summary>
/// Vanilla's <c>JumpOnBed</c>: a baby villager walks to the bed it remembers and jumps on it 3 to 6 times. It gives up
/// after 100 ticks spent off any bed. Its fixed run time and its number of jumps draw from the level's random.
/// </summary>
internal sealed class JumpOnBedBehavior(float speed) : TimedBehavior(
    "jump_on_bed",
    [
        (VanillaMemories.NearestBed, MemoryState.Present),
        (VanillaMemories.WalkTarget, MemoryState.Absent),
    ],
    1,
    1)
{
    private const string JumpableBeds = "minecraft:villager_babies_can_jump_on_bed";

    private const int MaxReachTicks = 100;
    private const int MinJumps = 3;
    private const int JumpsSpread = 4;
    private const int TicksBetweenJumps = 5;

    /// <summary>The bed it's after, or null while it isn't running.</summary>
    internal Vector? Bed { get; private set; }

    /// <summary>How many more ticks it may spend off a bed.</summary>
    internal int ReachTicks { get; private set; }

    /// <summary>How many more times it jumps.</summary>
    internal int Jumps { get; private set; }

    /// <summary>How many ticks on or over a bed it waits before its next jump.</summary>
    internal int Cooldown { get; private set; }

    protected override bool TimesOut => false;

    protected override bool CanStart(in BrainContext context) => IsBaby(context.Mob);

    protected override void Start(in BrainContext context)
    {
        context.Memories.TryGet(VanillaMemories.NearestBed, out var bed);
        this.Bed = bed;
        this.ReachTicks = MaxReachTicks;
        this.Jumps = MinJumps + context.NextLevelInt(JumpsSpread);
        this.Cooldown = 0;

        var target = new PositionTarget.Block(bed);
        context.Memories.Set(VanillaMemories.WalkTarget, new WalkTarget(target, speed, 0));
    }

    protected override bool CanContinue(in BrainContext context)
    {
        if (!IsBaby(context.Mob) || this.Bed is not Vector bed || !IsJumpable(context.Mob, bed))
            return false;

        return IsOnOrOverBed(context.Mob) ? this.Jumps > 0 : this.ReachTicks > 0;
    }

    protected override void Tick(in BrainContext context)
    {
        var mob = context.Mob;
        if (!IsOnOrOverBed(mob))
        {
            this.ReachTicks--;
            return;
        }

        if (this.Cooldown > 0)
        {
            this.Cooldown--;
            return;
        }

        if (!IsJumpable(mob, FeetOf(mob)))
            return;

        mob.JumpControl.Jump();
        this.Jumps--;
        this.Cooldown = TicksBetweenJumps;
    }

    protected override void Finish(in BrainContext context)
    {
        this.Bed = null;
        this.ReachTicks = 0;
        this.Jumps = 0;
        this.Cooldown = 0;
    }

    private static bool IsBaby(Mob mob) => mob is IAgeable { IsBaby: true };

    private static Vector FeetOf(Mob mob) => (Vector)mob.Position.Floor();

    private static bool IsOnOrOverBed(Mob mob)
    {
        var feet = FeetOf(mob);
        return IsJumpable(mob, feet) || IsJumpable(mob, feet + Vector.Down);
    }

    private static bool IsJumpable(Mob mob, Vector position) =>
        mob.Terrain.GetBlock(position) is IBlock block
        && TagsRegistry.Contains("block", JumpableBeds, block.RegistryId);
}
