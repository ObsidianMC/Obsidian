using Obsidian.API.AI;
using Obsidian.API.Inventory;

namespace Obsidian.Entities.AI.Brain;

/// <summary>What makes a piglin start and stop admiring an item.</summary>
internal static class PiglinItemBehaviors
{
    /// <summary>
    /// Vanilla's <c>StopHoldingItemIfNoLongerAdmiring</c>: once it's done admiring, it barters, equips or stores what its
    /// off hand holds.
    /// </summary>
    public static OneShotBehavior StopHoldingItem() => new(
        "stop_holding_item_if_no_longer_admiring",
        [(VanillaMemories.AdmiringItem, MemoryState.Absent)],
        context =>
        {
            if (context.Mob is not Piglin piglin || !piglin.HoldsSomethingToFinish())
                return false;

            piglin.StopHoldingOffHand(barters: true);
            return true;
        });

    /// <summary>Vanilla's <c>StartAdmiringItemIfSeen</c>: admires an item it loves from as far as it sees one.</summary>
    public static OneShotBehavior StartAdmiring() => new(
        "start_admiring_item_if_seen",
        [
            (VanillaMemories.NearestVisibleWantedItem, MemoryState.Present),
            (VanillaMemories.AdmiringItem, MemoryState.Absent),
            (VanillaMemories.AdmiringDisabled, MemoryState.Absent),
            (VanillaMemories.DisableWalkToAdmireItem, MemoryState.Absent),
        ],
        context =>
        {
            if (!context.Memories.TryGet(VanillaMemories.NearestVisibleWantedItem, out var seen)
                || seen is not ItemEntity item
                || !PiglinSensor.IsLoved(item.Item))
            {
                return false;
            }

            context.Memories.Set(VanillaMemories.AdmiringItem, true, Piglin.AdmireTicks);
            return true;
        });

    /// <summary>
    /// Vanilla's <c>StopAdmiringIfItemTooFarAway</c>: with an empty off hand, stops admiring an item that's gone or
    /// <paramref name="maxDistance"/> or more away.
    /// </summary>
    public static OneShotBehavior ForgetFarItem(double maxDistance) => new(
        "stop_admiring_if_item_too_far_away",
        [(VanillaMemories.AdmiringItem, MemoryState.Present)],
        context =>
        {
            var mob = context.Mob;
            if (HoldsItem(mob))
                return false;

            if (context.Memories.TryGet(VanillaMemories.NearestVisibleWantedItem, out var item)
                && (item.Position - mob.Position).MagnitudeSquared() < maxDistance * maxDistance)
            {
                return false;
            }

            context.Memories.Erase(VanillaMemories.AdmiringItem);
            return true;
        });

    /// <summary>
    /// Vanilla's <c>StopAdmiringIfTiredOfTryingToReachItem</c>: counts the ticks it tries to reach an item, and past
    /// <paramref name="patience"/> gives up and leaves items alone for <paramref name="restTicks"/>.
    /// </summary>
    public static OneShotBehavior TireOfReaching(int patience, int restTicks) => new(
        "stop_admiring_if_tired_of_trying_to_reach_item",
        [
            (VanillaMemories.AdmiringItem, MemoryState.Present),
            (VanillaMemories.NearestVisibleWantedItem, MemoryState.Present),
        ],
        context =>
        {
            if (HoldsItem(context.Mob))
                return false;

            var memories = context.Memories;
            if (!memories.TryGet(VanillaMemories.TimeTryingToReachAdmireItem, out var tried))
            {
                memories.Set(VanillaMemories.TimeTryingToReachAdmireItem, 0);
            }
            else if (tried <= patience)
            {
                memories.Set(VanillaMemories.TimeTryingToReachAdmireItem, tried + 1);
            }
            else
            {
                memories.Erase(VanillaMemories.AdmiringItem);
                memories.Erase(VanillaMemories.TimeTryingToReachAdmireItem);
                memories.Set(VanillaMemories.DisableWalkToAdmireItem, true, restTicks);
            }

            return true;
        });

    private static bool HoldsItem(Mob mob)
    {
        var held = mob.GetEquipment(EquipmentSlot.OffHand);
        return !held.IsAir && held.Count > 0;
    }
}