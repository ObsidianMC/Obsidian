using Obsidian.API.AI;
using Obsidian.Net.Packets.Play.Clientbound;

namespace Obsidian.Entities.AI.Brain;

/// <summary>Applies the airborne pose and starts the next cooldown once the long jump ends.</summary>
internal sealed class LongJumpFlightBehavior(int minCooldown, int maxCooldown, string landingSound) : TimedBehavior(
    "long_jump_flight",
    [
        (VanillaMemories.LookTarget, MemoryState.Registered),
        (VanillaMemories.LongJumpMidJump, MemoryState.Present),
    ],
    100,
    100)
{
    protected override void Start(in BrainContext context)
    {
        var jumper = (ILongJumpMob)context.Mob;
        jumper.SetJumpFriction(true);
        jumper.SetJumpPose(true);
    }

    protected override bool CanContinue(in BrainContext context) =>
        !context.Mob.MovementFlags.HasFlag(MovementFlags.OnGround);

    protected override void Finish(in BrainContext context)
    {
        var mob = context.Mob;
        if (mob.MovementFlags.HasFlag(MovementFlags.OnGround))
        {
            var velocity = mob.Motion;
            mob.Motion = new VectorD(velocity.X * 0.1f, velocity.Y, velocity.Z * 0.1f);
            LongJumpFlight.PlaySound(context, landingSound, 2);
        }

        var jumper = (ILongJumpMob)mob;
        jumper.SetJumpFriction(false);
        jumper.SetJumpPose(false);
        context.Memories.Erase(VanillaMemories.LongJumpMidJump);
        var cooldown = LongJumpSearchBehavior.SampleCooldown(context, minCooldown, maxCooldown);
        context.Memories.Set(VanillaMemories.LongJumpCoolingDown, cooldown);
    }
}

internal static class LongJumpFlight
{
    internal static VectorD Travel(Mob mob)
    {
        var gravity = Gravity(mob);
        var next = EntityMovement.Displace(mob, mob.Terrain, mob.Motion + mob.MoveControl.Acceleration, gravity);
        var velocity = mob.Motion;

        // Vanilla's travelInAir: levitation takes gravity's place after the move, whether or not friction follows.
        if (mob.ActivePotionEffects.TryGetValue((int)PotionEffect.Levitation - 1, out var levitation))
        {
            var rise = 0.05 * (levitation.EffectData.Amplifier + 1);
            mob.Motion = new VectorD(velocity.X, velocity.Y + (rise - velocity.Y) * 0.2, velocity.Z);
            return next;
        }

        if (velocity.Y <= 0 && mob.HasPotionEffect((int)PotionEffect.SlowFalling - 1))
            gravity = Math.Min(gravity, 0.01);

        mob.Motion = new VectorD(velocity.X, velocity.Y - gravity, velocity.Z);
        return next;
    }

    /// <summary>
    /// The velocity that throws the mob to <paramref name="destination"/> at an angle, or null when that takes more
    /// than <paramref name="speedLimit"/> or, with <paramref name="checkArc"/>, when a block is in the way.
    /// </summary>
    internal static VectorD? TryLaunchVector(
        PathfinderMob mob,
        VectorD destination,
        int degrees,
        float speedLimit,
        bool checkArc = true)
    {
        var horizontal = new VectorD(destination.X - mob.Position.X, 0, destination.Z - mob.Position.Z);
        var target = destination - Direction(horizontal) * 0.5;
        var delta = target - mob.Position;
        var distanceSquared = delta.X * delta.X + delta.Z * delta.Z;
        var distance = Math.Sqrt(distanceSquared);
        var heading = JavaMath.MathAtan2(delta.Z, delta.X);
        // The native solver converts integer angles using float radians before evaluating the parabola in double.
        var angle = degrees * MathF.PI / 180f;
        var cosine = Math.Cos(angle);
        var gravity = Gravity(mob);
        var cosineSquared = cosine * cosine;
        var speedSquared = distanceSquared * gravity / (distance * Math.Sin(2 * angle) - 2 * delta.Y * cosineSquared);
        if (speedSquared < 0)
            return null;

        var speed = Math.Sqrt(speedSquared);
        if (!double.IsFinite(speed) || speed > speedLimit)
            return null;

        var horizontalSpeed = speed * cosine;
        if (checkArc && !ClearArc(mob, distance, heading, angle, horizontalSpeed, gravity))
            return null;

        var velocity = new VectorD(horizontalSpeed * Math.Cos(heading), speed * Math.Sin(angle),
            horizontalSpeed * Math.Sin(heading));
        return velocity * 0.95f;
    }

    /// <summary>
    /// The unit vector along <paramref name="vector"/>, or zero for one too short to have a direction, as vanilla's
    /// <c>Vec3.normalize</c>: a jump straight up or down then has no heading instead of an undefined one.
    /// </summary>
    internal static VectorD Direction(VectorD vector) =>
        vector.Magnitude < 1e-5f ? VectorD.Zero : vector.Normalize();

    private static bool ClearArc(
        PathfinderMob mob, double distance, double heading, double angle, double horizontalSpeed, double gravity)
    {
        var dimensions = ((ILongJumpMob)mob).JumpDimensions;
        var samples = 2 * (int)Math.Ceiling(distance / horizontalSpeed);
        var interval = distance / samples;
        var headingX = Math.Cos(heading);
        var headingZ = Math.Sin(heading);
        var rise = Math.Tan(angle);
        var fall = gravity / (2 * horizontalSpeed * horizontalSpeed);
        var previous = mob.Position;
        var offset = interval;
        for (var index = 1; index < samples; index++)
        {
            var height = offset * rise - offset * offset * fall;
            var next = mob.Position + new VectorD(offset * headingX, height, offset * headingZ);
            if (index > 1 && !ClearTransition(mob, dimensions, previous, next))
                return false;

            previous = next;
            offset += interval;
        }
        return true;
    }

    private static bool ClearTransition(Mob mob, EntityDimension dimensions, VectorD from, VectorD to)
    {
        var segment = to - from;
        var size = (double)Math.Min(dimensions.Width, dimensions.Height);
        var steps = (int)Math.Ceiling(segment.Magnitude / size);
        var stride = segment.Normalize() * (0.9f * size);
        var point = from;
        for (var step = 1; step <= steps; step++)
        {
            point = step == steps ? to : point + stride;
            if (!mob.Terrain.IsFreeFor(dimensions.CreateBBFromPosition(point), mob))
                return false;
        }
        return true;
    }

    private static double Gravity(Mob mob) => mob.NoGravity ? 0 : mob.GetAttributeValueDouble("minecraft:gravity");

    internal static void PlaySound(in BrainContext context, string sound, float volume = 1, float pitch = 1)
    {
        var mob = context.Mob;
        var packet = new SoundEntityPacket
        {
            SoundLocation = sound,
            EntityId = mob.EntityId,
            Category = SoundCategory.Neutral,
            Volume = volume,
            Pitch = pitch,
            Seed = context.Level.NextSoundSeed()
        };
        context.Level.PacketBroadcaster.BroadcastToLevelInRange(context.Level, mob.Position, packet);
    }
}
