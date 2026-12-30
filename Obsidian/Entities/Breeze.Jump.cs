using Obsidian.API.AI;
using Obsidian.Entities.AI.Brain;

namespace Obsidian.Entities;

public sealed partial class Breeze
{
    /// <summary>
    /// Vanilla's <c>LivingEntity.discardFriction</c>: neither the air nor the ground slows the breeze, from the launch
    /// of its long jump until that jump lands. A jump that ends any other way (it ran out of time in the air) leaves
    /// this set until a later jump lands, as vanilla's does. It isn't saved.
    /// </summary>
    internal bool DiscardFriction { get; set; }

    /// <summary>
    /// Whether the water is deeper than vanilla's <c>getFluidJumpThreshold</c>, a breeze's eye height: it swims there,
    /// and doesn't long jump.
    /// </summary>
    internal bool InDeepWater => WaterHeight > EyeHeight;

    // Vanilla's LivingEntity.aiStep and Mob.jumpInLiquid. The breeze's navigation can't float, so its jump in a fluid is
    // stronger than a floating mob's. Standing in a fluid no deeper than its eyes it jumps off the ground instead.
    internal override double? FluidJump(bool grounded)
    {
        const double Lift = 0.3;

        if (InWater && WaterHeight > 0 && (!grounded || InDeepWater))
            return Lift;

        return InLava && (!grounded || IsInDeepLava()) ? Lift : null;
    }

    private bool IsInDeepLava()
    {
        var bounds = Dimension.CreateBBFromPosition(Position);
        return Terrain.FluidHeight(bounds, water: false) > EyeHeight;
    }

    // Fluids slow it all the same.
    protected override VectorD Travel() => DiscardFriction && !InWater && !InLava
        ? LongJumpFlight.Travel(this)
        : base.Travel();

    // Vanilla's LivingEntity.remove empties the brain's memories. A plugin's own keys aren't the brain's, and the mob's
    // removal drops the attack target itself.
    public override async ValueTask RemoveAsync()
    {
        await base.RemoveAsync();

        var memories = MemoryStore.Keys
            .Where(key => key.Owner is null && !ReferenceEquals(key, VanillaMemories.AttackTarget))
            .ToList();
        foreach (var key in memories)
        {
            MemoryStore.Erase(key);
        }
    }
}
