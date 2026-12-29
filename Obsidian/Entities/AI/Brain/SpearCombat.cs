using Obsidian.API.AI;
using Obsidian.API.Inventory;
using System.Diagnostics.CodeAnalysis;

namespace Obsidian.Entities.AI.Brain;

/// <summary>What the three behaviours of a mob fighting with a spear share.</summary>
internal static class SpearCombat
{
    /// <summary>The mob's target, if it has one and holds a spear in its main hand to attack it with.</summary>
    public static bool TryGetTarget(in BrainContext context, [NotNullWhen(true)] out ILiving? target) =>
        context.Memories.TryGet(VanillaMemories.AttackTarget, out target)
        && target is not null
        && KineticSpear.Of(context.Mob.GetEquipment(EquipmentSlot.MainHand)) is not null;

    /// <summary>Whether the mob's attack is at <paramref name="status"/>.</summary>
    public static bool IsAt(in BrainContext context, SpearStatus status) =>
        context.Memories.TryGet(VanillaMemories.SpearStatus, out var current) && current == status;

    public static double DistanceSquared(Mob mob, ILiving target) =>
        (mob.Position - target.Position).MagnitudeSquared();

    /// <summary>How much further a rider keeps from its target, whose mount needs the room.</summary>
    public static int MountDistance(Mob mob) => mob.Vehicle is null ? 0 : 2;

    public static void LookAt(in BrainContext context, ILiving target) =>
        context.Memories.Set(VanillaMemories.LookTarget, new PositionTarget.Entity(target, true));

    /// <summary>
    /// Heads for <paramref name="target"/> at once, without a walk target. With no path there it goes on as it did.
    /// </summary>
    public static void MoveTo(Mob mob, ILiving target, double speed)
    {
        if (mob.NavigationBackend.MoveTo(target))
            mob.NavigationBackend.Speed = speed * ChargeSpeed(mob);
    }

    /// <summary>
    /// Heads for <paramref name="place"/> at once, without a walk target. With no path there it stops.
    /// </summary>
    public static void MoveTo(Mob mob, VectorD place, double speed)
    {
        if (mob.NavigationBackend.MoveTo(place))
            mob.NavigationBackend.Speed = speed * ChargeSpeed(mob);
    }

    private static double ChargeSpeed(Mob mob) => mob.RootVehicle is Mob mount ? mount.ChargeSpeedModifier : 1;
}
