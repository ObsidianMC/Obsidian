using Obsidian.API.AI;

namespace Obsidian.Entities.AI.Brain;

/// <summary>
/// Vanilla's <c>SonicBoom</c>: with its target near enough the warden charges, and tries once to fire a sonic boom at
/// it. It runs for 60 ticks, which only a change of level cuts short, and the warden swings at nobody meanwhile. The
/// try comes 35 ticks after the start, the first tick without the 34-tick delay memory. It comes later if a sound
/// cooldown is left over from before, and not at all if that outlasts the 60 ticks. A target it may no longer attack,
/// or that got out of reach, by then is spared, and the warden recovers all the same.
/// </summary>
internal sealed class WardenSonicBoomBehavior() : TimedBehavior(
    "sonic_boom",
    [
        (VanillaMemories.AttackTarget, MemoryState.Present),
        (VanillaMemories.SonicBoomCooldown, MemoryState.Absent),
        (VanillaMemories.SonicBoomSoundCooldown, MemoryState.Registered),
        (VanillaMemories.SonicBoomSoundDelay, MemoryState.Registered),
    ],
    SonicBoomTicks,
    SonicBoomTicks)
{
    private const int SonicBoomTicks = 60;

    // How long the memory that holds back the shot lasts.
    private const int ChargeTicks = 34;

    // How near the target has to be, in blocks.
    private const double HorizontalRange = 15;
    private const double VerticalRange = 20;

    // The level the running charge began in. The brain keeps running when the warden changes level, where vanilla's
    // warden is a new entity with no charge. The new level's clock needn't be the old one's either, so the charge
    // ends there.
    private ILevel? chargeLevel;

    protected override bool CanStart(in BrainContext context) =>
        context.Memories.TryGet(VanillaMemories.AttackTarget, out var target) && IsInRange(context.Mob, target);

    protected override bool CanContinue(in BrainContext context) => ReferenceEquals(this.chargeLevel, context.Level);

    protected override void Start(in BrainContext context)
    {
        this.chargeLevel = context.Level;
        context.Memories.Set(VanillaMemories.AttackCoolingDown, true, SonicBoomTicks);
        context.Memories.Set(VanillaMemories.SonicBoomSoundDelay, MemoryFlag.Value, ChargeTicks);
        context.Mob.SendEntityEvent(62);
        context.Mob.PlaySound("minecraft:entity.warden.sonic_charge", Warden.SonicVolume);
    }

    protected override void Tick(in BrainContext context)
    {
        var warden = (Warden)context.Mob;
        var memories = context.Memories;
        var hasTarget = memories.TryGet(VanillaMemories.AttackTarget, out var target);
        if (hasTarget)
            warden.LookControl.LookAt(target!.Position);

        if (memories.Has(VanillaMemories.SonicBoomSoundDelay) || memories.Has(VanillaMemories.SonicBoomSoundCooldown))
            return;

        // The one attempt is spent whether or not it fires.
        memories.Set(VanillaMemories.SonicBoomSoundCooldown, MemoryFlag.Value, SonicBoomTicks - ChargeTicks);
        if (hasTarget && warden.CanTarget(target) && IsInRange(warden, target!))
            warden.Brain!.Defer(() => warden.FireSonicBoomAsync(target!));
    }

    protected override void Finish(in BrainContext context)
    {
        this.chargeLevel = null;
        ((Warden)context.Mob).RecoverFromSonicBoom();
    }

    private static bool IsInRange(Mob warden, ILiving target)
    {
        var apart = target.Position - warden.Position;
        return apart.X * apart.X + apart.Z * apart.Z < HorizontalRange * HorizontalRange
            && Math.Abs(apart.Y) < VerticalRange;
    }
}
