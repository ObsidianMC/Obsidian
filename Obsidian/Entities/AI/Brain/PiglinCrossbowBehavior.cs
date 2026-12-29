using Obsidian.API.AI;

namespace Obsidian.Entities.AI.Brain;

/// <summary>
/// Vanilla's <c>CrossbowAttack</c>: with the target seen and in range, it draws its crossbow, aims for 20 to 39 ticks
/// once it's loaded, and shoots.
/// </summary>
/// <remarks>
/// The phase and the delay outlast a stop, as vanilla's do: a piglin that loses sight of its target goes on where it was.
/// They aren't saved, so after a load it draws again, even a crossbow that's still loaded.
/// </remarks>
internal sealed class PiglinCrossbowBehavior() : TimedBehavior(
    "crossbow_attack",
    [(VanillaMemories.LookTarget, MemoryState.Registered), (VanillaMemories.AttackTarget, MemoryState.Present)],
    1200,
    1200)
{
    private const int MinAimTicks = 20;
    private const int AimTickRange = 20;

    /// <summary>Vanilla's <c>CrossbowState</c>.</summary>
    internal enum CrossbowPhase
    {
        Uncharged,
        Charging,
        Charged,
        ReadyToAttack,
    }

    internal CrossbowPhase Phase { get; private set; }

    /// <summary>The ticks of aiming left, vanilla's <c>attackDelay</c>.</summary>
    internal int AttackDelay { get; private set; }

    protected override bool CanStart(in BrainContext context)
    {
        var mob = context.Mob;
        return context.Memories.TryGet(VanillaMemories.AttackTarget, out var target)
            && mob.IsHolding(ItemsRegistry.Crossbow)
            && context.Memories.TryGet(VanillaMemories.VisibleMobs, out var visible)
            && visible.Contains(target)
            && CombatBehaviors.IsWithinAttackRange(mob, target, 0);
    }

    protected override bool CanContinue(in BrainContext context) => this.CanStart(context);

    protected override void Tick(in BrainContext context)
    {
        var piglin = (Piglin)context.Mob;
        context.Memories.TryGet(VanillaMemories.AttackTarget, out var target);
        context.Memories.Set(VanillaMemories.LookTarget, new PositionTarget.Entity(target!, true));

        switch (this.Phase)
        {
            case CrossbowPhase.Uncharged:
                piglin.StartUsingItem(piglin.HandHolding(ItemsRegistry.Crossbow));
                this.Phase = CrossbowPhase.Charging;
                piglin.SetCharging(true);
                break;
            case CrossbowPhase.Charging:
                this.Draw(piglin);
                break;
            case CrossbowPhase.Charged:
                this.AttackDelay--;
                if (this.AttackDelay == 0)
                    this.Phase = CrossbowPhase.ReadyToAttack;

                break;
            case CrossbowPhase.ReadyToAttack:
                MobCrossbow.Shoot(piglin, target!);
                piglin.NoActionTime = 0;
                this.Phase = CrossbowPhase.Uncharged;
                break;
        }
    }

    protected override void Finish(in BrainContext context)
    {
        var piglin = (Piglin)context.Mob;
        if (piglin.IsUsingItem)
            piglin.StopUsingItem();

        // Vanilla means to unload the crossbow here too, but it has just stopped using it, so the load stays.
        if (piglin.IsHolding(ItemsRegistry.Crossbow))
            piglin.SetCharging(false);
    }

    private void Draw(Piglin piglin)
    {
        if (piglin.ActiveItemUse is not Mob.ItemUse use)
        {
            this.Phase = CrossbowPhase.Uncharged;
            return;
        }

        if (use.Ticks < MobCrossbow.ChargeTicks(use.Item))
            return;

        piglin.ReleaseUsingItem();
        this.Phase = CrossbowPhase.Charged;
        this.AttackDelay = MinAimTicks + piglin.Random.Next(AimTickRange);
        piglin.SetCharging(false);
    }
}
