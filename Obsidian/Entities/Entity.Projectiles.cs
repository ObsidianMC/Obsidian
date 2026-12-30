using Obsidian.API.World.Generator.RandomSources;
using Obsidian.Nbt;
using Obsidian.WorldData;
using Obsidian.WorldData.Generators.Density;
using JavaMath = Obsidian.Entities.AI.JavaMath;

namespace Obsidian.Entities;

public partial class Entity
{
    // Whether this projectile has emitted projectile_shoot (vanilla's Projectile.hasBeenShot).
    private bool hasBeenShot;

    // Vanilla's conversion is this float, which decides how a projectile's angles round.
    private protected const float DegreesPerRadian = 180 / MathF.PI;

    /// <summary>
    /// Vanilla's <c>Projectile.tick</c>: the first time a projectile ticks, it emits <c>projectile_shoot</c> where it
    /// is then, with <paramref name="owner"/> as the source. Each projectile calls it where its tick calls the base
    /// tick: arrows after they've moved and hit, other projectiles before they hit.
    /// </summary>
    internal void EmitShotOnce(IEntity? owner)
    {
        if (this.hasBeenShot)
            return;

        this.hasBeenShot = true;
        if (this.Level is AbstractLevel level)
            level.EmitGameEvent(MobGameEvent.ProjectileShoot, this.Position, owner);
    }

    /// <summary>
    /// Whether this projectile has been clear of its owner once (vanilla's <c>leftOwner</c>), after which it can hit
    /// the owner too.
    /// </summary>
    internal bool LeftOwner { get; private set; }

    /// <summary>
    /// Saves whether this projectile has left its owner and has been shot, under vanilla's names, so that a reload
    /// neither shields the owner again nor emits a second <c>projectile_shoot</c>.
    /// </summary>
    private protected void WriteProjectileState(NbtCompound tag)
    {
        tag.SetOrRemove("LeftOwner", this.LeftOwner ? new NbtTag<bool>("LeftOwner", true) : null);
        tag.Set(new NbtTag<bool>("HasBeenShot", this.hasBeenShot));
    }

    /// <summary>Loads what <see cref="WriteProjectileState"/> saved; either is false when absent.</summary>
    private protected void ReadProjectileState(NbtCompound tag)
    {
        this.LeftOwner = tag.TryGetBool("LeftOwner", out var leftOwner) && leftOwner;
        this.hasBeenShot = tag.TryGetBool("HasBeenShot", out var beenShot) && beenShot;
    }

    /// <summary>The entity that last turned this projectile back, which it can't hit or be turned by again.</summary>
    internal IEntity? LastDeflectedBy { get; set; }

    /// <summary>
    /// Sends this projectile along <paramref name="direction"/>, facing the way it goes. As vanilla's
    /// <c>Projectile.shoot</c> it takes two doubles for each axis's error, even without
    /// <paramref name="uncertainty"/>: the draws after them depend on it.
    /// </summary>
    internal void Shoot(IRandomSource random, VectorD direction, float speed, float uncertainty)
    {
        var length = direction.Magnitude;
        var aim = length < 1e-5f ? VectorD.Zero : direction / length;
        var deviation = 0.0172275 * uncertainty;
        var errorX = random.Triangle(0, deviation);
        var errorY = random.Triangle(0, deviation);
        var errorZ = random.Triangle(0, deviation);

        this.Motion = (aim + new VectorD(errorX, errorY, errorZ)) * (double)speed;
        (this.Yaw, this.Pitch) = FlightRotation(this.Motion);
    }

    /// <summary>The yaw and pitch of a projectile moving by <paramref name="motion"/>, as vanilla rounds them.</summary>
    internal static (float Yaw, float Pitch) FlightRotation(VectorD motion)
    {
        var horizontal = Math.Sqrt(motion.X * motion.X + motion.Z * motion.Z);
        var yaw = (float)(JavaMath.Atan2(motion.X, motion.Z) * DegreesPerRadian);
        var pitch = (float)(JavaMath.Atan2(motion.Y, horizontal) * DegreesPerRadian);
        return (yaw, pitch);
    }

    /// <summary>A fifth of the way from one angle to another, the short way round: how fast projectiles turn.</summary>
    internal static float TurnAngle(float from, float to)
    {
        // Past this a float holds no fraction of a degree and, further on, a whole turn no longer changes it: the
        // loops below would spin on a saved or plugin-set rotation that large. Such an angle faces the new way at once.
        const float WholeDegreesOnly = 1 << 24;
        if (!(MathF.Abs(to - from) < WholeDegreesOnly))
            return to;

        while (to - from < -180)
            from -= 360;

        while (to - from >= 180)
            from += 360;

        return FloatMath.Lerp(0.2f, from, to);
    }

    /// <summary>
    /// Sets <see cref="LeftOwner"/> once neither <paramref name="owner"/> nor anyone it rides with is within a block of
    /// the projectile's next move.
    /// </summary>
    internal void CheckLeftOwner(IEntity? owner)
    {
        if (this.LeftOwner)
            return;

        var box = this.CurrentBox;
        var ahead = box.OffsetBy(this.Motion);
        var reach = new BoundingBox(
            VectorD.Min(box.Min, ahead.Min) - new VectorD(1),
            VectorD.Max(box.Max, ahead.Max) + new VectorD(1));
        this.LeftOwner = owner is not Entity shooter || !IsNear(shooter.RootVehicle);

        bool IsNear(Entity member)
        {
            // Vanilla counts only who can be picked, which a mob still can as it dies.
            var pickable = member is Living { Alive: false } || VehicleItems.IsPickable(member);
            return pickable && member.CurrentBox.Intersects(reach) || member.Passengers.Any(IsNear);
        }
    }

    /// <summary>
    /// Whether <paramref name="candidate"/> is <paramref name="owner"/> or rides with it, and the projectile hasn't
    /// left them yet, so that it can't hit them.
    /// </summary>
    internal bool IsStillWithOwner(IEntity? owner, IEntity candidate) =>
        !this.LeftOwner
        && owner is Entity shooter
        && candidate is Entity entity
        && ReferenceEquals(shooter.RootVehicle, entity.RootVehicle);
}
