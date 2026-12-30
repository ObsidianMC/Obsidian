using Obsidian.API.AI;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.WorldData.Features;

namespace Obsidian.Entities.AI.Brain;

/// <summary>
/// Vanilla's breeze <c>LongJump</c>: picks a place behind the target, inhales for ten ticks, and then leaps there.
/// As it lands it gets ready to shoot and rests from jumping. A breeze that finds no way to leap stands up again,
/// with neither.
/// </summary>
internal sealed class BreezeLongJumpBehavior() : TimedBehavior(
    "breeze_long_jump",
    [
        (VanillaMemories.AttackTarget, MemoryState.Present),
        (VanillaMemories.BreezeJumpCooldown, MemoryState.Absent),
        (VanillaMemories.BreezeJumpInhaling, MemoryState.Registered),
        (VanillaMemories.BreezeJumpTarget, MemoryState.Registered),
        (VanillaMemories.BreezeShoot, MemoryState.Absent),
        (VanillaMemories.WalkTarget, MemoryState.Absent),
        (VanillaMemories.BreezeLeavingWater, MemoryState.Registered),
    ],
    200,
    200)
{
    private const long InhaleTicks = 10;
    private const long CooldownTicks = 10;
    private const long HurtCooldownTicks = 2;
    private const long ShootTicks = 100;

    // How near a target is too near to jump, and how many blocks above the breeze have to be open.
    private const float LeastTargetDistance = 4;
    private const int OpenBlocksAbove = 4;

    // How far below, and then above, the place behind the target its ground may be.
    private const double SurfaceReach = 10;

    private const double LeastSightRange = 50;
    private const float SpeedPerFollowRange = 0.058333334f;
    private const float RadiansPerDegree = (float)(Math.PI / 180.0);

    protected override bool CanStart(in BrainContext context)
    {
        var breeze = (Breeze)context.Mob;
        if (!IsOnGround(breeze) && !breeze.InWater)
            return false;

        if (breeze.InDeepWater || breeze.InLava)
            return false;

        // A jump a reload or a lost target cut short goes where it was going.
        if (context.Memories.Has(VanillaMemories.BreezeJumpTarget))
            return true;

        if (!context.Memories.TryGet(VanillaMemories.AttackTarget, out var target))
            return false;

        var followRange = FollowRange(breeze);
        if ((target.Position - breeze.Position).MagnitudeSquared() >= followRange * followRange)
        {
            breeze.Brain!.ChangeTarget(null, TargetReason.Forgotten);
            return false;
        }

        if (Distance(target, breeze) <= LeastTargetDistance || !HasRoomToJump(breeze))
            return false;

        if (FindSurface(breeze, PointBehind(target, breeze)) is not Vector landing)
            return false;

        if (IsDangerous(breeze, landing + Vector.Down) || !CanReach(breeze, landing))
            return false;

        context.Memories.Set(VanillaMemories.BreezeJumpTarget, landing);
        return true;
    }

    protected override void Start(in BrainContext context)
    {
        var breeze = (Breeze)context.Mob;
        if (!context.Memories.Has(VanillaMemories.BreezeJumpInhaling))
            context.Memories.Set(VanillaMemories.BreezeJumpInhaling, MemoryFlag.Value, InhaleTicks);

        breeze.ChangePose(Pose.Inhaling);
        breeze.PlaySound("minecraft:entity.breeze.charge");
        if (context.Memories.TryGet(VanillaMemories.BreezeJumpTarget, out var landing))
            Face(breeze, Center(landing));
    }

    protected override bool CanContinue(in BrainContext context) =>
        ((Breeze)context.Mob).Pose != Pose.Standing && !context.Memories.Has(VanillaMemories.BreezeJumpCooldown);

    protected override void Tick(in BrainContext context)
    {
        var breeze = (Breeze)context.Mob;
        if (!breeze.InWater && context.Memories.Has(VanillaMemories.BreezeLeavingWater))
            context.Memories.Erase(VanillaMemories.BreezeLeavingWater);

        if (breeze.Pose == Pose.Inhaling && !context.Memories.Has(VanillaMemories.BreezeJumpInhaling))
            Launch(context, breeze);
        else if (breeze.Pose == Pose.LongJumper && HasLanded(context, breeze))
            Land(context, breeze);
    }

    protected override void Finish(in BrainContext context)
    {
        var breeze = (Breeze)context.Mob;
        if (breeze.Pose is Pose.LongJumper or Pose.Inhaling)
            breeze.ChangePose(Pose.Standing);

        context.Memories.Erase(VanillaMemories.BreezeJumpTarget);
        context.Memories.Erase(VanillaMemories.BreezeJumpInhaling);
        context.Memories.Erase(VanillaMemories.BreezeLeavingWater);
    }

    private static void Launch(in BrainContext context, Breeze breeze)
    {
        var velocity = context.Memories.TryGet(VanillaMemories.BreezeJumpTarget, out var landing)
            ? FindVelocity(breeze, (VectorD)landing + new VectorD(0.5, 0, 0.5))
            : null;
        if (velocity is not VectorD launch)
        {
            breeze.ChangePose(Pose.Standing);
            return;
        }

        if (breeze.InWater)
            context.Memories.Set(VanillaMemories.BreezeLeavingWater, MemoryFlag.Value);

        breeze.PlaySound("minecraft:entity.breeze.jump");
        breeze.ChangePose(Pose.LongJumper);
        breeze.Yaw = breeze.LookControl.BodyYaw;
        breeze.DiscardFriction = true;
        breeze.Motion = launch;
    }

    // The water it jumped out of doesn't end the jump, but the ground under that water does.
    private static bool HasLanded(in BrainContext context, Breeze breeze) =>
        IsOnGround(breeze)
        || (breeze.InWater && !context.Memories.Has(VanillaMemories.BreezeLeavingWater));

    private static void Land(in BrainContext context, Breeze breeze)
    {
        breeze.PlaySound("minecraft:entity.breeze.land");
        breeze.ChangePose(Pose.Standing);
        breeze.DiscardFriction = false;

        var cooldown = context.Memories.Has(VanillaMemories.HurtBy) ? HurtCooldownTicks : CooldownTicks;
        context.Memories.Set(VanillaMemories.BreezeJumpCooldown, MemoryFlag.Value, cooldown);
        context.Memories.Set(VanillaMemories.BreezeShoot, MemoryFlag.Value, ShootTicks);
    }

    // The first angle, in an order shuffled with the breeze's random, that takes it there fast enough.
    private static VectorD? FindVelocity(Breeze breeze, VectorD destination)
    {
        Span<int> angles = [40, 55, 60, 75, 80];
        for (var left = angles.Length; left > 1; left--)
        {
            var swap = breeze.Random.Next(left);
            (angles[left - 1], angles[swap]) = (angles[swap], angles[left - 1]);
        }

        var speedLimit = SpeedPerFollowRange * (float)FollowRange(breeze);
        foreach (var degrees in angles)
        {
            var velocity = LongJumpFlight.TryLaunchVector(
                breeze,
                destination,
                degrees,
                speedLimit,
                checkArc: false,
                atan2: Atan2);
            if (velocity is VectorD launch)
                return Boost(breeze, launch);
        }

        return null;
    }

    // Java's Math.atan2 takes the arctangent of the rounded quotient, so its last bit often isn't Math.Atan2's, and the
    // launch velocity shows it.
    private static double Atan2(double y, double x)
    {
        const double PiRemainder = 1.2246467991473532e-16;

        var angle = Math.Atan(Math.Abs(y / x));
        if (x < 0)
            angle = Math.PI - (angle - PiRemainder);

        return Math.CopySign(angle, y);
    }

    private static VectorD Boost(Breeze breeze, VectorD launch)
    {
        if (!breeze.ActivePotionEffects.TryGetValue((int)PotionEffect.JumpBoost - 1, out var effect))
            return launch;

        var power = 0.1f * (effect.EffectData.Amplifier + 1f);
        return launch + new VectorD(0, launch.Normalize().Y * power, 0);
    }

    private static bool HasRoomToJump(Breeze breeze)
    {
        var feet = (Vector)breeze.Position;
        if (breeze.Terrain.GetBlock(feet)?.RegistryId == BlockIds.HoneyBlock)
            return false;

        for (var height = 1; height <= OpenBlocksAbove; height++)
        {
            var above = breeze.Terrain.GetBlock(feet + new Vector(0, height, 0));
            if (above is not null && !above.IsAir && !FeatureHelpers.IsWaterFluid(above))
                return false;
        }

        return true;
    }

    // Vanilla's BreezeUtil.randomPointBehindTarget, with its draws in their order, its float steps and its table sine:
    // the block the point is in decides where the breeze lands.
    internal static VectorD PointBehind(ILiving target, Breeze breeze)
    {
        var headYaw = target is Mob mob ? mob.LookControl.HeadYaw : target.Yaw;
        var random = (MobRandom)breeze.Random;
        var spread = (float)random.NextGaussian() * 90 / 2;
        var yaw = headYaw + 180 + spread;
        var distance = 4 + random.NextSingle() * 4;

        var angle = -yaw * RadiansPerDegree - MathF.PI;
        var direction = new VectorD(-Mth.Sin(angle), 0, -Mth.Cos(angle));
        return target.Position + direction * distance;
    }

    // The block over the first surface below the point, or else over the one above it.
    private static Vector? FindSurface(Breeze breeze, VectorD point)
    {
        var reach = new VectorD(0, SurfaceReach, 0);
        var hit = breeze.Terrain.RaycastCollisions(point, point - reach)
            ?? breeze.Terrain.RaycastCollisions(point, point + reach);
        if (hit is not { } surface)
            return null;

        var location = (VectorD)surface.Position + surface.ClickedAt;
        return (Vector)location + Vector.Up;
    }

    // Vanilla's EntityType.isBlockDangerous: burning blocks, and those that hurt or trap on contact.
    private static bool IsDangerous(Breeze breeze, Vector position)
    {
        if (breeze.Terrain.GetBlock(position) is not IBlock block)
            return false;

        var hurtsOrTraps = block.RegistryId is BlockIds.WitherRose or BlockIds.SweetBerryBush or BlockIds.Cactus
            or BlockIds.PowderSnow;
        if (hurtsOrTraps)
            return true;

        if (breeze.IsFireImmune)
            return false;

        var isLitCampfire = TagsRegistry.Block.Campfires.Entries.Contains(block.RegistryId)
            && block.GetProperty("lit") == "true";
        return isLitCampfire
            || TagsRegistry.Block.Fire.Entries.Contains(block.RegistryId)
            || block.RegistryId is BlockIds.Lava or BlockIds.MagmaBlock or BlockIds.LavaCauldron;
    }

    // Nothing between its feet and the middle of the landing block, or of the block four above that.
    private static bool CanReach(Breeze breeze, Vector landing)
    {
        var center = Center(landing);
        return HasClearLine(breeze, center) || HasClearLine(breeze, center + new VectorD(0, 4, 0));
    }

    private static bool HasClearLine(Breeze breeze, VectorD point)
    {
        var range = Math.Max(LeastSightRange, FollowRange(breeze));
        return (point - breeze.Position).Magnitude <= range
            && breeze.Terrain.RaycastCollisions(breeze.Position, point) is null;
    }

    // Vanilla's LivingEntity.lookAt from the eyes: the whole breeze turns at once.
    private static void Face(Breeze breeze, VectorD point)
    {
        var offset = point - breeze.EyePosition;
        var horizontal = Math.Sqrt(offset.X * offset.X + offset.Z * offset.Z);
        var pitch = (float)-(AI.JavaMath.Atan2(offset.Y, horizontal) * LookControl.DegreesPerRadian);
        var yaw = (float)(AI.JavaMath.Atan2(offset.Z, offset.X) * LookControl.DegreesPerRadian) - 90.0f;

        breeze.Pitch = Mth.WrapDegrees(pitch);
        breeze.Yaw = Mth.WrapDegrees(yaw);
        breeze.LookControl.SnapHeadYaw(breeze.Yaw);
    }

    // Vanilla's Entity.distanceTo, which measures in floats.
    private static float Distance(ILiving target, Breeze breeze)
    {
        var x = (float)(target.Position.X - breeze.Position.X);
        var y = (float)(target.Position.Y - breeze.Position.Y);
        var z = (float)(target.Position.Z - breeze.Position.Z);
        return MathF.Sqrt(x * x + y * y + z * z);
    }

    private static bool IsOnGround(Breeze breeze) => breeze.MovementFlags.HasFlag(MovementFlags.OnGround);

    private static double FollowRange(Breeze breeze) =>
        breeze.GetAttributeValueDouble("minecraft:generic.follow_range");

    private static VectorD Center(Vector position) => (VectorD)position + new VectorD(0.5, 0.5, 0.5);
}
