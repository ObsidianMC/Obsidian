using Obsidian.API.AI;

namespace Obsidian.Entities.AI.Brain;

/// <summary>
/// Vanilla's <c>SlideToTargetSink</c>: walks the breeze to its walk target for 20 to 40 ticks, in its sliding pose. Each
/// path it starts, a new one for a target that moved included, plays the slide sound. As it ends the breeze stands up,
/// and one that has a target gets ready to shoot for 60 ticks.
/// </summary>
internal sealed class BreezeSlideBehavior() : MoveToTargetBehavior(minDuration: 20, maxDuration: 40)
{
    private const long ShootTicks = 60;

    protected override void Start(in BrainContext context)
    {
        base.Start(context);
        if (context.Mob is not Breeze breeze)
            return;

        breeze.PlaySound("minecraft:entity.breeze.slide");
        breeze.ChangePose(Pose.Sliding);
    }

    protected override void Finish(in BrainContext context)
    {
        base.Finish(context);
        if (context.Mob is Breeze breeze)
            breeze.ChangePose(Pose.Standing);

        if (context.Memories.Has(VanillaMemories.AttackTarget))
            context.Memories.Set(VanillaMemories.BreezeShoot, MemoryFlag.Value, ShootTicks);
    }
}
