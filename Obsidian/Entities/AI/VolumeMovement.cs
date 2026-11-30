using Obsidian.API.AI;
namespace Obsidian.Entities.AI;

internal sealed class VolumeMoveControl(Mob mob) : MoveControl(mob)
{
    private VectorD? destination;
    private double speed;

    public override void MoveTo(VectorD position, double modifier)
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
        var wanted = destination;
        var modifier = speed;
        var yaw = mob.Yaw;
        var stored = Speed;
        Move();
        StoreSwimmingSpeed(wanted, modifier, yaw, stored);
    }

    private void Move()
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
            ? mob.GetAttributeValueDouble("minecraft:flying_speed")
            : mob.ControlSpeed;
        Speed = (float)(speed * controlSpeed);
        mob.Yaw = LookControl.RotateTowards(mob.Yaw, (float)(Math.Atan2(-delta.X, delta.Z) * 180 / Math.PI), 30);
        Acceleration = delta / delta.Magnitude * (mob.MovementSpeed * (float)speed * (mob.InWater ? 0.02f : 0.05f));
        if (mob.InWater && UsesFishControl)
            Acceleration = new VectorD(Acceleration.X, delta.Y / delta.Magnitude * mob.MovementSpeed * (float)speed * 0.1f, Acceleration.Z);
    }

    // Vanilla's FishMoveControl, which fish use; the tadpole is a fish with a smooth swimming control instead.
    private bool UsesFishControl => mob is Fish && SmoothSwimming is null;

    // Vanilla SmoothSwimmingMoveControl's speed factors in and out of water: the dolphin's, the tadpole's and the
    // frog's, the axolotl's, and the nautiluses', which stop out of water. Other swimmers this control moves keep the
    // speed it stores above.
    private (float InWater, float OutOfWater)? SmoothSwimming => mob.Type switch
    {
        EntityType.Dolphin or EntityType.Tadpole or EntityType.Frog => (0.02f, 0.1f),
        EntityType.Axolotl => (0.1f, 0.5f),
        EntityType.Nautilus or EntityType.ZombieNautilus => (0.011f, 0f),
        _ => null,
    };

    /// <summary>
    /// The speed vanilla's swimming controls store, which navigation's stuck detection reads, and the turn they
    /// make toward the position navigation wants. Both clear the speed unless the mob is following a path. A fish
    /// eases its speed an eighth of the way to its target each tick. A smooth swimmer turns at most 10 degrees a tick
    /// and swims at a fraction of its speed, out of water a smaller one that falls off while it still has to turn.
    /// </summary>
    private void StoreSwimmingSpeed(VectorD? wanted, double modifier, float yaw, float stored)
    {
        var fish = UsesFishControl;
        var smooth = SmoothSwimming;
        if (!fish && smooth is null)
            return;
        if (mob is Axolotl { PlayingDeadTicks: > 0 })
        {
            Speed = stored;
            return;
        }
        if (wanted is not VectorD target || !mob.NavigationBackend.IsNavigating)
        {
            Speed = 0;
            return;
        }

        var targetSpeed = (float)(modifier * mob.ControlSpeed);
        var delta = target - mob.Position;
        var targetYaw = (float)(Math.Atan2(delta.Z, delta.X) * 180 / MathF.PI) - 90;
        if (fish)
        {
            Speed = stored + 0.125f * (targetSpeed - stored);
            if (delta.X != 0 || delta.Z != 0)
                mob.Yaw = Rotlerp(yaw, targetYaw, 90);
            return;
        }

        if (delta.MagnitudeSquared() < 2.5000003E-7f)
        {
            Speed = stored;
            return;
        }

        var (inWater, outOfWater) = smooth!.Value;
        var turned = Rotlerp(yaw, targetYaw, 10);
        mob.Yaw = turned;
        if (mob.InWater)
        {
            Speed = targetSpeed * inWater;
            return;
        }

        var leftToTurn = MathF.Abs(WrapDegrees(turned - targetYaw));
        var turning = 1 - Math.Clamp((leftToTurn - 10) / 50, 0, 1);
        Speed = targetSpeed * outOfWater * turning;
    }

    // Vanilla MoveControl.rotlerp: a turn of at most max degrees, kept within 0 to 360.
    private static float Rotlerp(float from, float to, float max)
    {
        var difference = Math.Clamp(WrapDegrees(to - from), -max, max);
        var result = from + difference;
        if (result < 0)
            return result + 360;

        return result > 360 ? result - 360 : result;
    }

    private static float WrapDegrees(float degrees)
    {
        var wrapped = degrees % 360;
        if (wrapped >= 180)
            wrapped -= 360;
        if (wrapped < -180)
            wrapped += 360;

        return wrapped;
    }
}

internal static class VolumeMovement
{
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

    /// <summary>
    /// Moves <paramref name="mob"/> for this tick. A weightless mob out of fluids flies (see <see cref="Fly"/>); any
    /// other moves as <see cref="EntityMovement.Move(Mob)"/> does, without gravity while it's weightless.
    /// </summary>
    internal static VectorD Travel(Mob mob, bool weightless)
    {
        var gravity = mob.NoGravity;
        mob.NoGravity |= weightless;
        var next = weightless && !mob.InWater && !mob.InLava ? Fly(mob) : EntityMovement.Move(mob);
        mob.NoGravity = gravity;
        return next;
    }

    /// <summary>
    /// A flying mob's move in the air, by the travel vanilla gives it. The allay, happy ghast, phantom and a plugin's
    /// flier use <c>travelFlying</c>: the move takes the whole velocity, and only then does it slow by 0.91 on every
    /// axis, whatever the mob stands on. The bee, parrot and bat fly through <c>travelInAir</c> instead (see
    /// <see cref="TravelsInAir"/>). Seeds and client positions follow the exact values, so the order has to match.
    /// </summary>
    private static VectorD Fly(Mob mob)
    {
        const float airFriction = 0.91f;

        var inAir = TravelsInAir(mob);
        var velocity = mob.Motion + mob.MoveControl.Acceleration;
        if (inAir && mob.ActivePotionEffects.TryGetValue((int)PotionEffect.Levitation - 1, out var levitation))
        {
            velocity.Y += (0.05f * (levitation.EffectData.Amplifier + 1) - velocity.Y) * 0.2f;
        }

        var grounded = mob.MovementFlags.HasFlag(MovementFlags.OnGround);
        if (mob.JumpControl.Consume() && grounded && mob.TryJump())
        {
            velocity.Y = Math.Max(EntityMovement.JumpPower(mob, mob.Terrain), velocity.Y);
        }

        var next = EntityMovement.Displace(mob, mob.Terrain, velocity, 0);

        var friction = inAir && grounded ? mob.Terrain.GetFriction(mob.Position) * airFriction : airFriction;
        var moved = mob.Motion;
        mob.Motion = new VectorD(moved.X * friction, moved.Y * airFriction, moved.Z * friction);
        return next;
    }

    // The fliers vanilla moves with the ordinary travelInAir while their flying control turns gravity off: levitation
    // lifts them, and the block they stand on adds its friction to the air's. The bee and parrot are omnidirectional
    // air movers, slowing by the air's 0.91 vertically too; the bat keeps that here as well, as its flight is
    // Obsidian's own.
    private static bool TravelsInAir(Mob mob) => mob is Bee or Parrot or Bat;
}
