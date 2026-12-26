using Obsidian.API.World.Generator.RandomSources;

namespace Obsidian.Entities.AI;

/// <summary>
/// Vanilla's <c>SmoothSwimmingMoveControl</c>, which the tadpole and the axolotl swim with. In water it lifts the mob a little every
/// tick, then, while navigation goes on toward the wanted position, turns the mob toward it a few degrees a tick and
/// swims forward and up or down along its pitch. Out of water it only turns and creeps forward, slower the further
/// it still has to turn. Unlike the walking control, a move request stays until navigation ends.
/// </summary>
/// <param name="mob">The swimming mob.</param>
/// <param name="maxPitch">The steepest pitch, in degrees, the mob swims at.</param>
/// <param name="maxYawTurn">The most the mob turns its yaw in one tick, in degrees.</param>
/// <param name="inWaterSpeed">The share of its speed the mob stores in water, which navigation reads.</param>
/// <param name="outOfWaterSpeed">The share of its speed the mob creeps at out of water.</param>
/// <param name="buoyant">Whether water lifts the mob a little every tick.</param>
/// <param name="held">
/// Whether the control does nothing this tick, as a playing-dead axolotl's: the kept input still fades, and drives it.
/// </param>
internal sealed class SmoothSwimmingMoveControl(
    Mob mob,
    int maxPitch,
    int maxYawTurn,
    float inWaterSpeed,
    float outOfWaterSpeed,
    bool buoyant,
    Func<bool>? held = null) : MoveControl(mob)
{
    // Vanilla's control slows a mob out of water from 10 degrees left to turn, and stops it at 60.
    private const float FullSpeedTurn = 10;

    private const float StoppingTurn = 60;

    internal override void Tick()
    {
        FadeInput();
        if (held is null || !held())
        {
            if (buoyant && mob.InWater)
                mob.Motion += new VectorD(0, 0.005, 0);

            Steer();
        }

        Acceleration = InputAcceleration();
    }

    private void Steer()
    {
        if (WantedPosition is not VectorD wanted || !mob.NavigationBackend.IsNavigating)
        {
            SetSpeed(0);
            sideways = 0;
            vertical = 0;
            forward = 0;
            return;
        }

        var delta = wanted - mob.Position;
        if (delta.MagnitudeSquared() < 2.5000003E-7F)
        {
            forward = 0;
            return;
        }

        // Vanilla's angles, in its float degrees per radian, which the client sees.
        var wantedYaw = (float)(JavaMath.Atan2(delta.Z, delta.X) * LookControl.DegreesPerRadian) - 90.0F;
        mob.Yaw = TurnTowards(mob.Yaw, wantedYaw, maxYawTurn);
        mob.LookControl.BodyYaw = mob.Yaw;
        mob.LookControl.HeadYaw = mob.Yaw;

        var speed = (float)(SpeedModifier * mob.ControlSpeed);
        if (mob.InWater)
        {
            SwimToward(delta, speed);
            return;
        }

        var leftToTurn = MathF.Abs(LookControl.WrapDegrees(mob.Yaw - wantedYaw));
        var turning = 1 - Math.Clamp((leftToTurn - FullSpeedTurn) / (StoppingTurn - FullSpeedTurn), 0, 1);
        SetSpeed(speed * outOfWaterSpeed * turning);
    }

    // The stored speed is a share of the mob's, but the input it swims with is its whole speed along its pitch.
    private void SwimToward(VectorD delta, float speed)
    {
        SetSpeed(speed * inWaterSpeed);

        var horizontal = Math.Sqrt(delta.X * delta.X + delta.Z * delta.Z);
        if (Math.Abs(delta.Y) > 1.0E-5F || Math.Abs(horizontal) > 1.0E-5F)
        {
            var wantedPitch = -(float)(JavaMath.Atan2(delta.Y, horizontal) * LookControl.DegreesPerRadian);
            wantedPitch = Math.Clamp(LookControl.WrapDegrees(wantedPitch), -maxPitch, maxPitch);
            mob.Pitch = LookControl.RotateTowards(mob.Pitch, wantedPitch, 5);
        }

        var pitch = mob.Pitch * (float)(Math.PI / 180.0);
        forward = Mth.Cos(pitch) * speed;
        vertical = -Mth.Sin(pitch) * speed;
    }
}
