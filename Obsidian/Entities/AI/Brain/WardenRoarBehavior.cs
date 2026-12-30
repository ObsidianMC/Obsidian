using Obsidian.API.AI;

namespace Obsidian.Entities.AI.Brain;

/// <summary>
/// Vanilla's <c>Roar</c>: the warden stops and roars at the entity it chose for 84 ticks, which nothing cuts short, and
/// is angrier at it. Then it attacks that entity, if it still remembers it, whatever became of it meanwhile.
/// </summary>
internal sealed class WardenRoarBehavior() : TimedBehavior(
    "roar",
    [
        (VanillaMemories.RoarTarget, MemoryState.Present),
        (VanillaMemories.AttackTarget, MemoryState.Absent),
        (VanillaMemories.RoarSoundCooldown, MemoryState.Registered),
        (VanillaMemories.RoarSoundDelay, MemoryState.Registered),
    ],
    RoarTicks,
    RoarTicks)
{
    private const int RoarTicks = 84;

    // How long into the roar it's first heard.
    private const int SoundDelayTicks = 25;

    private const int AngerIncrease = 20;

    // Loud enough to be heard past the usual 16 blocks.
    private const float RoarVolume = 3;

    protected override bool CanContinue(in BrainContext context) => true;

    protected override void Start(in BrainContext context)
    {
        var warden = (Warden)context.Mob;
        var memories = context.Memories;
        memories.Set(VanillaMemories.RoarSoundDelay, MemoryFlag.Value, SoundDelayTicks);
        memories.Erase(VanillaMemories.WalkTarget);
        if (!memories.TryGet(VanillaMemories.RoarTarget, out var target))
            return;

        memories.Set(VanillaMemories.LookTarget, new PositionTarget.Entity(target, true));
        warden.SetPose(Pose.Roaring);
        warden.Brain!.Defer(() => warden.IncreaseAngerAsync(target, AngerIncrease, playSound: false));
    }

    protected override void Tick(in BrainContext context)
    {
        var memories = context.Memories;
        if (memories.Has(VanillaMemories.RoarSoundDelay) || memories.Has(VanillaMemories.RoarSoundCooldown))
            return;

        memories.Set(VanillaMemories.RoarSoundCooldown, MemoryFlag.Value, RoarTicks - SoundDelayTicks);
        context.Mob.PlaySound("minecraft:entity.warden.roar", RoarVolume);
    }

    protected override void Finish(in BrainContext context)
    {
        var warden = (Warden)context.Mob;
        if (warden.Pose == Pose.Roaring)
            warden.SetPose(Pose.Standing);

        if (!context.Memories.TryGet(VanillaMemories.RoarTarget, out var target))
            return;

        context.Memories.Erase(VanillaMemories.RoarTarget);
        warden.Brain!.Defer(() => warden.StartAttackingAsync(target, TargetReason.Provoked));
    }
}
