using Obsidian.API.AI;
using Obsidian.Entities;
using Obsidian.WorldData;

namespace Obsidian.Entities.AI.Brain;

/// <summary>The behaviours of a mob that fetches items and carries them to a target.</summary>
internal static class ItemCarrierBehaviors
{
    private static readonly (MemoryKey Key, MemoryState State)[] wantedItem =
        [(VanillaMemories.NearestVisibleWantedItem, MemoryState.Present)];

    private static readonly (MemoryKey Key, MemoryState State)[] wantedItemWithoutWalk =
    [
        (VanillaMemories.WalkTarget, MemoryState.Absent),
        (VanillaMemories.LookTarget, MemoryState.Registered),
        (VanillaMemories.NearestVisibleWantedItem, MemoryState.Present),
        (VanillaMemories.ItemPickupCooldownTicks, MemoryState.Registered),
    ];

    /// <summary>
    /// Walks to the nearest wanted item and looks at it, unless it threw one lately or the item lies outside the world
    /// border.
    /// </summary>
    /// <param name="fetches">Whether the mob would pick an item up now; an allay's own rule if null.</param>
    /// <param name="overridesWalk">Whether it goes even with a walk under way.</param>
    public static OneShotBehavior GoToWantedItem(
        float speed,
        double maxDistance,
        Func<Mob, bool>? fetches = null,
        bool overridesWalk = true) => new(
        "go_to_wanted_item",
        overridesWalk ? wantedItem : wantedItemWithoutWalk,
        context =>
        {
            var mob = context.Mob;
            if (context.Memories.Has(VanillaMemories.ItemPickupCooldownTicks)
                || !context.Memories.TryGet(VanillaMemories.NearestVisibleWantedItem, out var item)
                || (item.Position - mob.Position).MagnitudeSquared() >= maxDistance * maxDistance
                || !DragonEggs.InsideBorder(context.Level, (Vector)item.Position.Floor())
                || !(fetches?.Invoke(mob) ?? mob is Allay { CarrierPicksUp: true }))
            {
                return false;
            }

            context.Memories.Set(VanillaMemories.LookTarget, new PositionTarget.Entity(item, true));
            context.Memories.Set(
                VanillaMemories.WalkTarget,
                new WalkTarget(new PositionTarget.Entity(item, false), speed, 0));
            return true;
        });

    /// <summary>Goes back to the target once it's too far, unless it has seen an item it wants.</summary>
    public static OneShotBehavior StayCloseTo(
        Func<Mob, PositionTarget?> targetOf,
        int closeEnough,
        double tooFar,
        float speed) => new(
        "stay_close_to_target",
        [],
        context =>
        {
            var mob = context.Mob;
            if (targetOf(mob) is not PositionTarget target
                || context.Memories.Has(VanillaMemories.NearestVisibleWantedItem)
                || (AnimalBehaviors.PositionOf(target) - mob.Position).MagnitudeSquared() < tooFar * tooFar)
            {
                return false;
            }

            context.Memories.Set(VanillaMemories.LookTarget, target);
            context.Memories.Set(VanillaMemories.WalkTarget, new WalkTarget(target, speed, closeEnough));
            return true;
        });
}

/// <summary>
/// Carries items to the target for up to a second at a time, throwing one each tick it's within three blocks of the
/// mob's eyes and starting its pickup cooldown over.
/// </summary>
internal sealed class DeliverItemsBehavior(
    Func<Mob, PositionTarget?> targetOf,
    Func<Mob, bool> hasItems,
    Action<BrainContext, VectorD> throwItem,
    float speed) : TimedBehavior("deliver_items", [], 20, 20)
{
    private const double ThrowRange = 3;

    public override IEnumerable<MemoryKey> Memories =>
        [VanillaMemories.LookTarget, VanillaMemories.WalkTarget, VanillaMemories.ItemPickupCooldownTicks];

    protected override bool CanStart(in BrainContext context) => this.CanDeliver(context.Mob);

    protected override bool CanContinue(in BrainContext context) => this.CanDeliver(context.Mob);

    protected override void Start(in BrainContext context)
    {
        if (targetOf(context.Mob) is not PositionTarget target)
            return;

        context.Memories.Set(VanillaMemories.LookTarget, target);
        context.Memories.Set(VanillaMemories.WalkTarget, new WalkTarget(target, speed, 3));
    }

    protected override void Tick(in BrainContext context)
    {
        if (targetOf(context.Mob) is not PositionTarget target)
            return;

        var position = AnimalBehaviors.PositionOf(target);
        if ((position - context.Mob.EyePosition).MagnitudeSquared() >= ThrowRange * ThrowRange)
            return;

        throwItem(context, position);
    }

    private bool CanDeliver(Mob mob) => hasItems(mob) && targetOf(mob) is not null;
}
