using Obsidian.API.AI;
using Obsidian.API.World.Generator.RandomSources;

namespace Obsidian.Entities.AI;

internal sealed class MobControls(Mob mob) : IMobControls
{
    public void LookAt(VectorD position, float maxYawChange = 10, float maxPitchChange = 40)
    {
        if (!double.IsFinite(position.X) || !double.IsFinite(position.Y) || !double.IsFinite(position.Z))
            throw new ArgumentOutOfRangeException(nameof(position));
        if (!float.IsFinite(maxYawChange) || maxYawChange < 0)
            throw new ArgumentOutOfRangeException(nameof(maxYawChange));
        if (!float.IsFinite(maxPitchChange) || maxPitchChange < 0)
            throw new ArgumentOutOfRangeException(nameof(maxPitchChange));

        mob.LookControl.LookAt(position, maxYawChange, maxPitchChange);
    }

    public void LookAt(IEntity entity) => mob.LookControl.LookAt(entity);

    public void Jump() => mob.JumpControl.Jump();

    public void MoveTo(VectorD position, float speed = 1)
    {
        if (!double.IsFinite(position.X) || !double.IsFinite(position.Y) || !double.IsFinite(position.Z))
            throw new ArgumentOutOfRangeException(nameof(position));
        if (!float.IsFinite(speed) || speed < 0)
            throw new ArgumentOutOfRangeException(nameof(speed));

        mob.MoveControl.MoveTo(position, speed);
    }

    public void Strafe(float forward, float sideways)
    {
        if (!float.IsFinite(forward))
            throw new ArgumentOutOfRangeException(nameof(forward));
        if (!float.IsFinite(sideways))
            throw new ArgumentOutOfRangeException(nameof(sideways));

        mob.MoveControl.Strafe(forward, sideways);
    }
}

public class MoveControl(Mob mob)
{
    /// <summary>
    /// What the control does on its next tick, as vanilla's <c>MoveControl.Operation</c>. A move request is consumed by
    /// the next tick; a jump it starts holds the speed until the mob lands.
    /// </summary>
    internal enum Operation
    {
        Wait,
        MoveTo,
        Strafe,
        Jumping
    }

    private Operation operation;
    private VectorD wantedPosition;
    private double speedModifier;
    private float strafeForwards;
    private float strafeRight;

    // The mob's movement input, vanilla's zza, xxa and yya: kept between ticks, as vanilla's are. Only a swimming
    // control sets the vertical input.
    private protected float forward;
    private protected float sideways;
    private protected float vertical;

    /// <summary>The movement input as it stands: sideways, up and forward, vanilla's xxa, yya and zza.</summary>
    internal VectorD Input => new(sideways, vertical, forward);

    internal float StrafeForwards => strafeForwards;

    internal float StrafeRight => strafeRight;

    /// <summary>What the control was last asked to do.</summary>
    internal Operation CurrentOperation => operation;

    internal VectorD Acceleration { get; set; }
    internal bool IsStrafing => operation == Operation.Strafe;

    /// <summary>The position a move request waits to walk toward, as vanilla's <c>hasWanted</c> and wanted position.</summary>
    internal VectorD? WantedPosition => operation == Operation.MoveTo ? wantedPosition : null;

    /// <summary>The speed modifier of the last move or strafe request, as vanilla's <c>getSpeedModifier</c>.</summary>
    internal double SpeedModifier => speedModifier;

    /// <summary>
    /// The speed the mob last moved at under this control, as vanilla's <c>LivingEntity.getSpeed()</c>: set whenever
    /// it walks toward a position, strafes or is ridden, and kept while it waits. Navigation's stuck detection reads
    /// it.
    /// </summary>
    internal float Speed { get; set; }

    public virtual void MoveTo(VectorD position, double speed)
    {
        wantedPosition = position;
        speedModifier = speed;
        if (operation != Operation.Jumping)
            operation = Operation.MoveTo;
    }

    /// <summary>A move request at a float speed modifier, widened to the double the control keeps.</summary>
    public void MoveTo(VectorD position, float speed) => MoveTo(position, (double)speed);

    public virtual void Stop() => this.ClearForUnload();

    /// <summary>
    /// Drops the move request without touching the input, as vanilla's controls set the WAIT operation.
    /// </summary>
    protected void Wait() => operation = Operation.Wait;

    /// <summary>Stops the mob's movement input, as vanilla zeroes an immobile mob's.</summary>
    internal void ClearInput()
    {
        forward = 0;
        sideways = 0;
        Acceleration = VectorD.Zero;
    }

    internal void ClearForUnload()
    {
        operation = Operation.Wait;
        forward = 0;
        sideways = 0;
        vertical = 0;
        Acceleration = VectorD.Zero;
    }

    internal void Strafe(float forwards, float right)
    {
        operation = Operation.Strafe;
        strafeForwards = forwards;
        strafeRight = right;
        speedModifier = 0.25;
    }

    internal void Ride(float speed, float forward = 1, float sideways = 0)
    {
        operation = Operation.Wait;
        var yaw = mob.Yaw * MathF.PI / 180;
        var input = new VectorD(sideways * MathF.Cos(yaw) - forward * MathF.Sin(yaw), 0,
            forward * MathF.Cos(yaw) + sideways * MathF.Sin(yaw));
        if (input.MagnitudeSquared() > 1)
            input /= input.Magnitude;
        var acceleration = mob.InWater ? 0.02f : mob.MovementFlags.HasFlag(MovementFlags.OnGround) ? speed : 0.02f;
        Acceleration = input * (acceleration * 0.98f);
        Speed = speed;
    }

    internal virtual void Tick()
    {
        FadeInput();
        switch (operation)
        {
            case Operation.Strafe:
                TickStrafe();
                break;
            case Operation.MoveTo:
                TickMoveTo();
                break;
            case Operation.Jumping:
                SetSpeed((float)(speedModifier * mob.ControlSpeed));
                var landed = mob.MovementFlags.HasFlag(MovementFlags.OnGround) || mob.InWater || mob.InLava;
                if (landed)
                    operation = Operation.Wait;
                break;
            default:
                forward = 0;
                break;
        }

        Acceleration = InputAcceleration();
    }

    /// <summary>
    /// LivingEntity.applyInput, before the mob's AI: the kept inputs fade, so a strafe's sideways input outlasts it.
    /// </summary>
    private protected void FadeInput()
    {
        forward *= 0.98F;
        sideways *= 0.98F;
    }

    private void TickStrafe()
    {
        var speed = (float)speedModifier * mob.MovementSpeed;
        var length = MathF.Max(1, MathF.Sqrt(strafeForwards * strafeForwards + strafeRight * strafeRight));
        var scale = speed / length;
        var ahead = strafeForwards * scale;
        var right = strafeRight * scale;
        var sin = Mth.Sin(mob.Yaw * (MathF.PI / 180));
        var cos = Mth.Cos(mob.Yaw * (MathF.PI / 180));
        var step = new VectorD(ahead * cos - right * sin, 0, right * cos + ahead * sin);

        // Vanilla's isWalkable: the strafe goes on only toward a block the navigation calls walkable, at the mob's
        // feet height, so a mob doesn't back off a ledge or into a wall; otherwise it walks straight ahead.
        var target = new Vector(
            (int)Math.Floor(mob.Position.X + step.X),
            (int)Math.Floor(mob.Position.Y),
            (int)Math.Floor(mob.Position.Z + step.Z));
        if (mob.Navigator is Navigator navigator && !navigator.IsWalkable(target))
        {
            strafeForwards = 1;
            strafeRight = 0;
        }

        SetSpeed(speed);
        forward = strafeForwards;
        sideways = strafeRight;
        operation = Operation.Wait;
    }

    private void TickMoveTo()
    {
        operation = Operation.Wait;
        var delta = wantedPosition - mob.Position;
        var distanceSquared = delta.X * delta.X + delta.Y * delta.Y + delta.Z * delta.Z;
        if (distanceSquared < 2.5000003E-7F)
        {
            forward = 0;
            return;
        }

        // Vanilla's MoveControl turns with Mth.atan2 and keeps the yaw within [0, 360].
        var wantedYaw = (float)(JavaMath.Atan2(delta.Z, delta.X) * LookControl.DegreesPerRadian) - 90.0F;
        mob.Yaw = TurnTowards(mob.Yaw, wantedYaw, 90);
        SetSpeed((float)(speedModifier * mob.ControlSpeed));

        var horizontalSquared = delta.X * delta.X + delta.Z * delta.Z;
        var stepUp = delta.Y > mob.GetAttributeValue("minecraft:generic.step_height")
            && horizontalSquared < MathF.Max(1, mob.Dimension.Width);
        if (stepUp || InsideBlockCollision())
        {
            mob.JumpControl.Jump();
            operation = Operation.Jumping;
        }
    }

    // A mob standing inside a block's collision shape, other than a door's or a fence's, jumps out of it.
    private bool InsideBlockCollision()
    {
        var position = (Vector)mob.Position.Floor();
        if (mob.Terrain.GetBlock(position) is not IBlock block)
            return false;

        var shapes = BlockCollisionShapes.Get(mob.Level, position, block);
        if (shapes.Count == 0)
            return false;

        var top = shapes.Max(shape => shape.Max.Y) + position.Y;
        return mob.Position.Y < top
            && !TagsRegistry.Block.Doors.Entries.Contains(block.RegistryId)
            && !TagsRegistry.Block.Fences.Entries.Contains(block.RegistryId);
    }

    // Vanilla's Mob.setSpeed sets the forward input to the speed too.
    private protected void SetSpeed(float speed)
    {
        Speed = speed;
        forward = speed;
    }

    // LivingEntity.moveRelative with getFrictionInfluencedSpeed: the input scaled by the speed the ground allows.
    private protected VectorD InputAcceleration()
    {
        var grounded = mob.MovementFlags.HasFlag(MovementFlags.OnGround);
        var friction = mob.Terrain.GetFriction(mob.Position);
        var speed = mob.InWater || mob.InLava || !grounded
            ? 0.02f
            : Speed * (0.21600002F / (friction * friction * friction));
        return RelativeInput(speed);
    }

    /// <summary>
    /// Vanilla's <c>Entity.getInputVector</c>: the mob's input, at most one long, scaled by
    /// <paramref name="speed"/> and turned to the mob's yaw with vanilla's sine table.
    /// </summary>
    internal VectorD RelativeInput(float speed)
    {
        var input = new VectorD(sideways, vertical, forward);
        var lengthSquared = input.MagnitudeSquared();
        if (lengthSquared < 1.0E-7)
            return VectorD.Zero;

        var scaled = (lengthSquared > 1 ? input / Math.Sqrt(lengthSquared) : input) * speed;
        var sin = Mth.Sin(mob.Yaw * (MathF.PI / 180));
        var cos = Mth.Cos(mob.Yaw * (MathF.PI / 180));
        return new VectorD(scaled.X * cos - scaled.Z * sin, scaled.Y, scaled.Z * cos + scaled.X * sin);
    }

    // Vanilla's MoveControl.rotlerp: at most maximumChange toward the target, wrapped into [0, 360].
    private protected static float TurnTowards(float current, float target, float maximumChange)
    {
        var change = Math.Clamp(LookControl.WrapDegrees(target - current), -maximumChange, maximumChange);
        var result = current + change;
        if (result < 0)
            result += 360;
        else if (result > 360)
            result -= 360;
        return result;
    }
}

public sealed class JumpControl
{
    private bool requested;
    public void Jump() => requested = true;

    /// <summary>Whether a jump request waits for the mob's next move.</summary>
    internal bool Requested => requested;

    /// <summary>
    /// Vanilla's <c>LivingEntity.jumping</c>: whether the mob's last move took a jump request, kept until its next
    /// move takes or drops one.
    /// </summary>
    internal bool Jumping { get; private set; }

    /// <summary>Whether the mob doesn't jump now and keeps a jump request for when it may again.</summary>
    internal bool Held { get; set; }

    internal bool Consume()
    {
        if (Held)
        {
            Jumping = false;
            return false;
        }

        Jumping = requested;
        requested = false;
        return Jumping;
    }

    /// <summary>Drops the jump request and stops jumping, as vanilla does for an immobile mob.</summary>
    internal void Cancel()
    {
        requested = false;
        Jumping = false;
    }
}

/// <summary>
/// Vanilla's LookControl: a look request turns the head toward its position for the next two ticks, at the speeds it
/// asked for; otherwise the head returns toward the body. Pitch starts from level each tick, unless the mob keeps it
/// (see <see cref="Mob.ResetsPitchOnTick"/>). It also keeps the body's yaw, as vanilla's BodyRotationControl does,
/// which only the head follows: the mob's <see cref="Entity.Yaw"/> is what it walks and is seen facing.
/// </summary>
public sealed partial class LookControl(Mob mob)
{
    // The mob, for the control's other parts (see SmoothSwimmingLook.cs).
    private Mob Owner => mob;

    private VectorD wantedPosition;
    private int lookAtCooldown;
    private float yawSpeed;
    private float pitchSpeed;
    private int headStableTime;
    private float lastStableHeadYaw;

    /// <summary>The most the head turns a tick, in degrees, as the last look request asked.</summary>
    internal float YawSpeed => yawSpeed;

    /// <summary>The most the pitch turns a tick, in degrees, as the last look request asked.</summary>
    internal float PitchSpeed => pitchSpeed;

    internal float HeadYaw { get; set; }

    /// <summary>The body's yaw, vanilla's <c>yBodyRot</c>: the head turns back to it and stays within reach of it.</summary>
    internal float BodyYaw { get; set; }

    /// <summary>The position the head is turning toward, as vanilla's <c>isLookingAtTarget</c> and wanted position.</summary>
    internal VectorD? WantedPosition => lookAtCooldown > 0 ? wantedPosition : null;

    /// <summary>
    /// Turns the head and body to <paramref name="yaw"/> at once, as vanilla does for a mob it creates and one a
    /// player steers.
    /// </summary>
    internal void SnapHeadYaw(float yaw)
    {
        HeadYaw = yaw;
        BodyYaw = yaw;
    }

    /// <summary>
    /// Counts down a look request and gives its position, for a mob that turns itself toward it in place of this
    /// control's turning, as vanilla's happy ghast does.
    /// </summary>
    internal bool TakeLookRequest(out VectorD position)
    {
        position = wantedPosition;
        if (lookAtCooldown <= 0)
            return false;

        lookAtCooldown--;
        return true;
    }

    /// <summary>
    /// Drops the look request and its speeds, keeping the head and body where they are, as vanilla's mob does when it
    /// swaps in a new look control (a happy ghast growing up).
    /// </summary>
    internal void Replace()
    {
        wantedPosition = default;
        lookAtCooldown = 0;
        yawSpeed = 0;
        pitchSpeed = 0;
    }

    /// <summary>Looks toward a position at the mob's own head speeds, as vanilla's <c>setLookAt(x, y, z)</c>.</summary>
    public void LookAt(VectorD position) => LookAt(position, mob.HeadRotationSpeed, mob.MaxHeadPitch);

    public void LookAt(VectorD position, float maxYawChange, float maxPitchChange)
    {
        wantedPosition = position;
        yawSpeed = maxYawChange;
        pitchSpeed = maxPitchChange;
        lookAtCooldown = 2;
    }

    /// <summary>Looks toward an entity's eyes, as vanilla's <c>setLookAt(Entity)</c>.</summary>
    public void LookAt(IEntity entity) => LookAt(EyePosition(entity));

    public void LookAt(IEntity entity, float maxYawChange, float maxPitchChange) =>
        LookAt(EyePosition(entity), maxYawChange, maxPitchChange);

    internal static VectorD EyePosition(IEntity entity) => entity switch
    {
        Mob other => other.EyePosition,
        IPlayer player => PlayerBase.EyePosition(player),
        _ => entity.Position + new VectorD(0, entity.Dimension.Height * 0.85f, 0)
    };

    internal void Tick()
    {
        if (mob.ResetsPitchOnTick)
            mob.Pitch = 0;

        if (lookAtCooldown > 0)
        {
            lookAtCooldown--;
            if (WantedYaw() is float yaw)
                HeadYaw = RotateTowards(HeadYaw, yaw, yawSpeed);
            if (WantedPitch() is float pitch)
                mob.Pitch = RotateTowards(mob.Pitch, pitch, pitchSpeed);
        }
        else
        {
            HeadYaw = RotateTowards(HeadYaw, BodyYaw, 10);
        }

        if (mob.SteeredMob.Navigator is Navigator { IsNavigating: true })
            HeadYaw = RotateIfNecessary(HeadYaw, BodyYaw, mob.MaxHeadYawOffset);
        if (mob.LevelsFlyingPitch)
            mob.Pitch = 0;
    }

    /// <summary>
    /// Turns the body after the mob's move, as vanilla's BodyRotationControl does: a mob that moved faces its yaw,
    /// with the head kept within reach; a still one turns its body after its head once the head has turned far, or
    /// has held still for ten ticks.
    /// </summary>
    /// <param name="moved">Whether the mob moved across this tick, by more than vanilla's minimum.</param>
    internal void TickBody(bool moved)
    {
        var maximum = mob.MaxHeadYawOffset;
        if (moved)
        {
            BodyYaw = mob.Yaw;
            HeadYaw = RotateIfNecessary(HeadYaw, BodyYaw, maximum);
            lastStableHeadYaw = HeadYaw;
            headStableTime = 0;
            return;
        }

        if (mob.Passengers.FirstOrDefault() is Mob)
            return;

        if (MathF.Abs(HeadYaw - lastStableHeadYaw) > 15)
        {
            headStableTime = 0;
            lastStableHeadYaw = HeadYaw;
            BodyYaw = RotateIfNecessary(BodyYaw, HeadYaw, maximum);
            return;
        }

        headStableTime++;
        if (headStableTime <= 10)
            return;

        // Over the next ten ticks, the body comes round to face where the head does.
        var facing = Math.Clamp((headStableTime - 10) / 10.0F, 0, 1);
        BodyYaw = RotateIfNecessary(BodyYaw, HeadYaw, maximum * (1 - facing));
    }

    // Vanilla's LookControl angles, from Mth.atan2, and only for a position not straight above or below the eyes.
    private float? WantedYaw()
    {
        var x = wantedPosition.X - mob.Position.X;
        var z = wantedPosition.Z - mob.Position.Z;
        if (Math.Abs(z) <= 1.0E-5F && Math.Abs(x) <= 1.0E-5F)
            return null;

        return (float)(JavaMath.Atan2(z, x) * DegreesPerRadian) - 90.0F;
    }

    private float? WantedPitch()
    {
        var x = wantedPosition.X - mob.Position.X;
        var y = wantedPosition.Y - mob.EyePosition.Y;
        var z = wantedPosition.Z - mob.Position.Z;
        var horizontal = Math.Sqrt(x * x + z * z);
        if (Math.Abs(y) <= 1.0E-5F && Math.Abs(horizontal) <= 1.0E-5F)
            return null;

        return (float)-(JavaMath.Atan2(y, horizontal) * DegreesPerRadian);
    }

    /// <summary>Vanilla's degrees per radian, 180 / pi worked out as floats, which its controls turn by.</summary>
    internal const double DegreesPerRadian = 57.2957763671875;

    internal static float RotateTowards(float current, float target, float maximumChange) =>
        current + Math.Clamp(WrapDegrees(target - current), -maximumChange, maximumChange);

    // Mth.rotateIfNecessary: the angle moved just far enough to be within maximumOffset of the base.
    internal static float RotateIfNecessary(float angle, float baseAngle, float maximumOffset) =>
        baseAngle - Math.Clamp(WrapDegrees(baseAngle - angle), -maximumOffset, maximumOffset);

    // Mth.wrapDegrees, in vanilla's float steps.
    internal static float WrapDegrees(float degrees)
    {
        var wrapped = degrees % 360;
        if (wrapped >= 180)
            wrapped -= 360;
        if (wrapped < -180)
            wrapped += 360;
        return wrapped;
    }
}
