using Obsidian.API.AI;
using Obsidian.API.Inventory;

namespace Obsidian.Entities.AI.Brain;

/// <summary>
/// The piglin's crossbow in its fight, in the place of vanilla's <c>CrossbowAttack</c>: with the target seen within 8
/// blocks it stands, charges for 25 ticks, aims for 20 to 39 and shoots.
/// </summary>
/// <remarks>
/// It keeps the timings and the shot the piglin had before it had a brain. Vanilla's own states, item use, backing up
/// and offhand crossbow aren't built yet (docs/known-gaps/piglins.md).
/// </remarks>
internal sealed class PiglinCrossbowBehavior() : TimedBehavior(
    "crossbow_attack",
    [(VanillaMemories.LookTarget, MemoryState.Registered), (VanillaMemories.AttackTarget, MemoryState.Present)],
    1200,
    1200)
{
    private const float Range = 8;
    private const int ChargeTicks = 25;
    private const int MinAimTicks = 20;
    private const int MaxAimTicks = 40;

    private int chargedFor;
    private long shootAt;
    private bool loaded;

    /// <summary>Whether the piglin holds a crossbow in its main hand.</summary>
    public static bool HoldsCrossbow(Mob mob) =>
        mob.GetEquipment(EquipmentSlot.MainHand).Is(ItemsRegistry.Crossbow);

    /// <summary>Whether the piglin can shoot at its target from where it stands, so it needn't come closer.</summary>
    public static bool CanShoot(Mob mob) =>
        HoldsCrossbow(mob) && mob.Target is ILiving target && mob.IsInRange(target, Range) && mob.CanSee(target);

    protected override bool CanStart(in BrainContext context) => CanShoot(context.Mob);

    protected override bool CanContinue(in BrainContext context) => CanShoot(context.Mob);

    protected override void Start(in BrainContext context)
    {
        this.loaded = false;
        this.chargedFor = 0;
        SetCharging((Piglin)context.Mob, true);
    }

    protected override void Tick(in BrainContext context)
    {
        var piglin = (Piglin)context.Mob;
        var target = piglin.Target!;
        context.Memories.Erase(VanillaMemories.WalkTarget);
        context.Memories.Set(VanillaMemories.LookTarget, new PositionTarget.Entity(target, true));

        if (this.loaded)
        {
            if (context.GameTime < this.shootAt)
                return;

            piglin.Shoot(target);
            piglin.LoadCrossbow(false);
            this.loaded = false;
        }
        else if (!piglin.Charging)
        {
            this.chargedFor = 0;
            SetCharging(piglin, true);
        }
        else if (++this.chargedFor >= ChargeTicks)
        {
            SetCharging(piglin, false);
            piglin.LoadCrossbow(true);
            this.loaded = true;
            this.shootAt = context.GameTime + piglin.Random.Next(MinAimTicks, MaxAimTicks);
        }
    }

    protected override void Finish(in BrainContext context)
    {
        var piglin = (Piglin)context.Mob;
        SetCharging(piglin, false);
        piglin.LoadCrossbow(false);
        this.loaded = false;
    }

    private static void SetCharging(Piglin piglin, bool charging)
    {
        piglin.Charging = charging;
        piglin.SetHandActive(charging);
        piglin.SynchronizeMetadata();
    }
}