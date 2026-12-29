using Obsidian.API.AI;
using Obsidian.API.Inventory;
using System.Text.Json;

namespace Obsidian.Entities.AI.Brain;

/// <summary>
/// Vanilla's <c>SpearAttack</c>: lowers the spear and runs at the target for as long as the spear can do damage. Once
/// it's within <paramref name="nearDistance"/> blocks, or has no way on, it goes to a place away from the target and
/// charges again from there. The hits are the lowered spear's own (<see cref="Mob.TickSpearAsync"/>).
/// </summary>
internal sealed class SpearAttackBehavior(double chargeSpeed, double repositionSpeed, float nearDistance)
    : TimedBehavior("spear_attack", [(VanillaMemories.SpearStatus, MemoryState.Present)], 60, 60)
{
    // Vanilla's MIN_REPOSITION_DISTANCE and MAX_REPOSITION_DISTANCE.
    private const int MinRepositionDistance = 6;
    private const int MaxRepositionDistance = 7;
    private const int RepositionHeight = 7;

    protected override bool TimesOut => false;

    protected override bool CanStart(in BrainContext context) =>
        SpearCombat.IsAt(context, SpearStatus.Charging)
        && SpearCombat.TryGetTarget(context, out _)
        && !context.Mob.IsUsingItem;

    protected override void Start(in BrainContext context)
    {
        var mob = context.Mob;
        var spear = KineticSpear.Of(mob.GetEquipment(EquipmentSlot.MainHand));
        var engageTicks = spear is JsonElement kinetic ? KineticSpear.DamageUseTicks(kinetic) : 0;

        mob.SetAggressive(true);
        context.Memories.Set(VanillaMemories.SpearEngageTime, engageTicks);
        context.Memories.Erase(VanillaMemories.SpearChargePosition);
        mob.StartUsingItem(InteractionHand.MainHand);
    }

    protected override bool CanContinue(in BrainContext context) =>
        context.Memories.TryGet(VanillaMemories.SpearEngageTime, out var ticks)
        && ticks > 0
        && SpearCombat.TryGetTarget(context, out _);

    protected override void Tick(in BrainContext context)
    {
        if (!SpearCombat.TryGetTarget(context, out var target))
            return;

        var mob = context.Mob;
        var memories = context.Memories;

        // Measured before it moves on, as the draws for a place away from the target depend on it.
        var distanceSquared = SpearCombat.DistanceSquared(mob, target);
        SpearCombat.LookAt(context, target);
        memories.TryGet(VanillaMemories.SpearEngageTime, out var ticks);
        memories.Set(VanillaMemories.SpearEngageTime, ticks - 1);

        if (memories.TryGet(VanillaMemories.SpearChargePosition, out var place))
        {
            SpearCombat.MoveTo(mob, place, repositionSpeed);
            if (!mob.NavigationBackend.IsNavigating)
                memories.Erase(VanillaMemories.SpearChargePosition);

            return;
        }

        SpearCombat.MoveTo(mob, target, chargeSpeed);
        if (distanceSquared < nearDistance * nearDistance || !mob.NavigationBackend.IsNavigating)
            this.Reposition(context, target, Math.Sqrt(distanceSquared));
    }

    protected override void Finish(in BrainContext context)
    {
        context.Mob.NavigationBackend.Stop();
        context.Mob.StopUsingItem();
        context.Memories.Erase(VanillaMemories.SpearChargePosition);
        context.Memories.Erase(VanillaMemories.SpearEngageTime);
        context.Memories.Set(VanillaMemories.SpearStatus, SpearStatus.Retreat);
    }

    private void Reposition(in BrainContext context, ILiving target, double distance)
    {
        var mountDistance = SpearCombat.MountDistance(context.Mob);
        var place = RandomPosition.FindAwayOnLand(
            (PathfinderMob)context.Mob,
            MinRepositionDistance + mountDistance - distance,
            MaxRepositionDistance + mountDistance - distance,
            RepositionHeight,
            target.Position);

        if (place is VectorD found)
            context.Memories.Set(VanillaMemories.SpearChargePosition, found);
        else
            context.Memories.Erase(VanillaMemories.SpearChargePosition);
    }
}
