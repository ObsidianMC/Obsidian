using Obsidian.API.AI;

namespace Obsidian.Entities.AI.Brain;

/// <summary>
/// Vanilla's breeze <c>Shoot</c>: a breeze that is ready to shoot draws breath for 15 ticks, facing its target, and
/// then shoots one wind charge at it. It stands up again a few ticks later and rests from shooting. A target too far
/// away as it would start costs it its readiness.
/// </summary>
internal sealed class BreezeShootBehavior() : TimedBehavior(
    "breeze_shoot",
    [
        (VanillaMemories.AttackTarget, MemoryState.Present),
        (VanillaMemories.BreezeShootCooldown, MemoryState.Absent),
        (VanillaMemories.BreezeShootCharging, MemoryState.Absent),
        (VanillaMemories.BreezeShootRecover, MemoryState.Absent),
        (VanillaMemories.BreezeShoot, MemoryState.Present),
        (VanillaMemories.WalkTarget, MemoryState.Absent),
        (VanillaMemories.BreezeJumpTarget, MemoryState.Absent),
    ],
    20,
    20)
{
    private const long ChargeTicks = 15;
    private const long RecoverTicks = 4;
    private const long CooldownTicks = 10;

    private const double Range = 16;
    private const float ShotSpeed = 0.7f;

    // How far up the target the shot is aimed, as a part of its height.
    private const double AimHeight = 0.3;
    private const double RidingAimHeight = 0.8;

    protected override bool CanStart(in BrainContext context)
    {
        var breeze = (Breeze)context.Mob;
        if (breeze.Pose != Pose.Standing)
            return false;

        if (!context.Memories.TryGet(VanillaMemories.AttackTarget, out var target))
            return false;

        if ((target.Position - breeze.Position).MagnitudeSquared() < Range * Range)
            return true;

        context.Memories.Erase(VanillaMemories.BreezeShoot);
        return false;
    }

    protected override void Start(in BrainContext context)
    {
        var breeze = (Breeze)context.Mob;
        if (context.Memories.Has(VanillaMemories.AttackTarget))
            breeze.ChangePose(Pose.Shooting);

        context.Memories.Set(VanillaMemories.BreezeShootCharging, MemoryFlag.Value, ChargeTicks);
        breeze.PlaySound("minecraft:entity.breeze.inhale");
    }

    protected override bool CanContinue(in BrainContext context) =>
        context.Memories.Has(VanillaMemories.AttackTarget) && context.Memories.Has(VanillaMemories.BreezeShoot);

    protected override void Tick(in BrainContext context)
    {
        if (!context.Memories.TryGet(VanillaMemories.AttackTarget, out var target))
            return;

        var breeze = (Breeze)context.Mob;
        breeze.Face(target.Position);

        if (context.Memories.Has(VanillaMemories.BreezeShootCharging)
            || context.Memories.Has(VanillaMemories.BreezeShootRecover))
        {
            return;
        }

        context.Memories.Set(VanillaMemories.BreezeShootRecover, MemoryFlag.Value, RecoverTicks);
        ShootAt(breeze, target);
    }

    protected override void Finish(in BrainContext context)
    {
        var breeze = (Breeze)context.Mob;
        if (breeze.Pose == Pose.Shooting)
            breeze.ChangePose(Pose.Standing);

        context.Memories.Set(VanillaMemories.BreezeShootCooldown, MemoryFlag.Value, CooldownTicks);
        context.Memories.Erase(VanillaMemories.BreezeShoot);
    }

    private static void ShootAt(Breeze breeze, ILiving target)
    {
        var aimHeight = target.Vehicle is null ? AimHeight : RidingAimHeight;
        var aimedAt = target.Position + new VectorD(0, target.Dimension.Height * aimHeight, 0);
        var origin = new VectorD(breeze.Position.X, breeze.FiringY, breeze.Position.Z);

        // Vanilla's uncertainty: 5 in peaceful, 1 in easy, and below 0, which spreads the shot just as far, above that.
        var uncertainty = 5 - (int)breeze.Level.LevelData.Difficulty * 4;

        breeze.Level.SpawnEntity(new BreezeWindCharge(breeze, origin, aimedAt - origin, ShotSpeed, uncertainty));
        breeze.PlaySound("minecraft:entity.breeze.shoot", 1.5f);
    }
}
