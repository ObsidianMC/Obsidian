using Obsidian.API.AI;

namespace Obsidian.Entities.AI.Brain;

/// <summary>
/// Vanilla's <c>ShootWhenStuck</c>: gets a breeze that can neither jump nor slide, as it rides, is in water or
/// levitates, ready to shoot for 60 ticks. It doesn't wait for the breeze's rest from shooting to end.
/// </summary>
internal sealed class BreezeShootWhenStuckBehavior() : TimedBehavior(
    "breeze_shoot_when_stuck",
    [
        (VanillaMemories.AttackTarget, MemoryState.Present),
        (VanillaMemories.BreezeJumpInhaling, MemoryState.Absent),
        (VanillaMemories.BreezeJumpTarget, MemoryState.Absent),
        (VanillaMemories.WalkTarget, MemoryState.Absent),
        (VanillaMemories.BreezeShoot, MemoryState.Absent),
    ],
    60,
    60)
{
    private const long ShootTicks = 60;

    protected override bool CanStart(in BrainContext context)
    {
        var breeze = (Breeze)context.Mob;
        return breeze.Vehicle is not null
            || breeze.InWater
            || breeze.HasPotionEffect((int)PotionEffect.Levitation - 1);
    }

    protected override void Start(in BrainContext context) =>
        context.Memories.Set(VanillaMemories.BreezeShoot, MemoryFlag.Value, ShootTicks);
}
