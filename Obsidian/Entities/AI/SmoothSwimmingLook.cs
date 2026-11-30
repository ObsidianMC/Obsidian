namespace Obsidian.Entities.AI;

public sealed partial class LookControl
{
    /// <summary>
    /// Vanilla's <c>SmoothSwimmingLookControl</c> step, in place of <see cref="Tick"/>: a look request tilts the head
    /// 20 degrees past its yaw and 10 past its pitch; otherwise the pitch levels out while the mob isn't navigating and
    /// the head returns toward the body at the last requested speed. Then a head more than
    /// <paramref name="maxYawFromBody"/> degrees off the body turns the body 4 degrees toward it.
    /// </summary>
    internal void TickSmoothSwimming(int maxYawFromBody)
    {
        var mob = this.Owner;
        if (this.lookAtCooldown > 0)
        {
            this.lookAtCooldown--;
            if (this.WantedYaw() is float yaw)
                this.HeadYaw = RotateTowards(this.HeadYaw, yaw + 20, this.yawSpeed);
            if (this.WantedPitch() is float pitch)
                mob.Pitch = RotateTowards(mob.Pitch, pitch + 10, this.pitchSpeed);
        }
        else
        {
            if (!mob.NavigationBackend.IsNavigating)
                mob.Pitch = RotateTowards(mob.Pitch, 0, 5);
            this.HeadYaw = RotateTowards(this.HeadYaw, this.BodyYaw, this.yawSpeed);
        }

        var headFromBody = WrapDegrees(this.HeadYaw - this.BodyYaw);
        if (headFromBody < -maxYawFromBody)
            this.BodyYaw -= 4;
        else if (headFromBody > maxYawFromBody)
            this.BodyYaw += 4;
    }
}
