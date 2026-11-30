using Obsidian.API.AI;
namespace Obsidian.Entities.AI;

internal sealed class VolumeMoveControl(Mob mob) : MoveControl(mob)
{
    private VectorD? destination;
    private float speed;

    public override void MoveTo(VectorD position, float modifier)
    {
        destination = position;
        speed = modifier;
        base.MoveTo(position, modifier);
    }

    public override void Stop()
    {
        destination = null;
        base.Stop();
    }

    internal override void Tick()
    {
        if (!mob.FlyingNavigation && !mob.InWater)
        {
            destination = null;
            base.Tick();
            return;
        }
        Acceleration = VectorD.Zero;
        base.Stop();
        if (destination is not VectorD target)
        {
            // Swimming controls clear their stored speed while waiting; flying controls retain it.
            if (!mob.FlyingNavigation)
                Speed = 0;
            return;
        }
        destination = null;
        var delta = target - mob.Position;
        if (delta.Magnitude < 0.05f)
            return;

        // FlyingMoveControl stores flying speed off the ground; swimming controls store their movement speed.
        // Navigation reads this stored value even when collisions or plugins prevent displacement.
        var controlSpeed = mob.FlyingNavigation && !mob.MovementFlags.HasFlag(MovementFlags.OnGround)
            ? mob.GetAttributeValue("minecraft:flying_speed")
            : mob.MovementSpeed;
        Speed = controlSpeed * speed;
        mob.Yaw = LookControl.RotateTowards(mob.Yaw, (float)(Math.Atan2(-delta.X, delta.Z) * 180 / Math.PI), 30);
        Acceleration = delta / delta.Magnitude * (mob.MovementSpeed * speed * (mob.InWater ? 0.02f : 0.05f));
        if (mob.InWater && mob is Fish)
            Acceleration = new VectorD(Acceleration.X, delta.Y / delta.Magnitude * mob.MovementSpeed * speed * 0.1f, Acceleration.Z);
    }
}

internal static class VolumeMovement
{
    private static readonly VectorD[] directions = [new(1, 0, 0), new(-1, 0, 0), new(0, 1, 0), new(0, -1, 0), new(0, 0, 1), new(0, 0, -1)];
    internal static bool UsesVolume(Mob mob) => mob.FlyingNavigation || mob.SwimmingNavigation && mob.InWater;

#pragma warning disable CS0618 // Supports the legacy path-search contract.
    internal static bool UsesVolume(IPathBody body) => body.FlyingNavigation || body.SwimmingNavigation && body.InWater;
#pragma warning restore CS0618

#pragma warning disable CS0618 // Supports the legacy path-search contract.
    internal static bool CanOccupy(IPathBody body, VectorD point) =>
        body.Terrain.IsFree(body.Dimension.CreateBBFromPosition(point)) &&
        (body.FlyingNavigation ? body.Terrain.GetBlock((Vector)point.Floor()) is { IsLiquid: false } :
            body.Terrain.IsInFluid(point, water: true));
#pragma warning restore CS0618

#pragma warning disable CS0618 // Supports the legacy path-search contract.
    internal static IEnumerable<VectorD> Neighbors(IPathBody body, VectorD point)
#pragma warning restore CS0618
    {
        var bounds = body.Dimension.CreateBBFromPosition(point);
        foreach (var offset in directions)
        {
            var next = point + offset;
            var nextBounds = body.Dimension.CreateBBFromPosition(next);
            if (CanOccupy(body, next) && body.Terrain.IsFree(new BoundingBox(VectorD.Min(bounds.Min, nextBounds.Min), VectorD.Max(bounds.Max, nextBounds.Max))))
                yield return next;
        }
    }

    internal static VectorD Travel(Mob mob, bool weightless)
    {
        var gravity = mob.NoGravity;
        mob.NoGravity |= weightless;
        if (weightless && !mob.InWater && !mob.InLava)
            mob.Motion = new VectorD(mob.Motion.X, mob.Motion.Y * (0.91f / 0.98f), mob.Motion.Z);
        var next = EntityMovement.Move(mob);
        mob.NoGravity = gravity;
        return next;
    }
}
