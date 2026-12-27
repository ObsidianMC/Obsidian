using Obsidian.WorldData;

namespace Obsidian.Entities.AI;

/// <summary>
/// A swimming mob's contact with water as vanilla's <c>Entity</c> keeps it, and the sounds it makes there: a splash as
/// it comes in, and a swim sound for each block or so it swims. Their draws are the mob's, whose later draws depend on
/// them. A mob that walks out of the water keeps its distance, so its steps count toward its next swim sound.
/// </summary>
/// <param name="mob">The mob.</param>
/// <param name="swim">The species' swim sound.</param>
/// <param name="splash">The species' splash sound, for a slow entry; a fast one makes the generic splash.</param>
internal sealed class WaterMovementSounds(Mob mob, string swim, string splash)
{
    // Vanilla's getSwimHighSpeedSplashSound, and the volume from which it replaces the species' splash.
    private const string FastSplash = "minecraft:entity.generic.splash";
    private const float FastSplashVolume = 0.25F;

    // Vanilla's moveDist and nextStep.
    private float distance;
    private float nextSound = 1;

    private bool checkedContact;

    /// <summary>Whether the mob was in water when that was last checked.</summary>
    public bool TouchingWater { get; private set; }

    /// <summary>
    /// Checks for water; a mob coming into it splashes, but not on its first tick, as loud as <paramref name="motion"/>
    /// is fast.
    /// </summary>
    public void UpdateContact(VectorD motion)
    {
        var inWater = mob.InWater;
        if (inWater && !TouchingWater && checkedContact)
            Splash(motion);

        TouchingWater = inWater;
        checkedContact = true;
    }

    /// <summary>
    /// Vanilla's <c>Entity.applyMovementEmissionAndPlaySound</c>: three fifths of each move's horizontal distance add
    /// up, and each time they pass the next whole block over anything but air, a mob on the ground steps and one in
    /// water plays its swim sound, as loud as it moves fast. Obsidian's mobs step silently
    /// (docs/known-gaps/mob-step-sounds.md).
    /// </summary>
    public void AddMove(VectorD moved, VectorD next, VectorD motion)
    {
        distance += (float)(Math.Sqrt(moved.X * moved.X + moved.Z * moved.Z) * 0.6F);
        if (distance <= nextSound)
            return;

        var below = mob.Terrain.GetBlock((Vector)new VectorD(next.X, next.Y - 1.0E-5F, next.Z).Floor());
        if (below is null || below.IsAir)
            return;

        var steps = mob.MovementFlags.HasFlag(MovementFlags.OnGround);
        if (!steps && !TouchingWater)
            return;

        nextSound = (int)distance + 1;
        if (!steps)
            Play(swim, WeightedSpeed(motion) * 0.35F);
    }

    // Vanilla's Entity.doWaterSplashEffect: the sound, then the bubbles and drops around the mob, which clients draw
    // themselves: three doubles a bubble and two a drop.
    private void Splash(VectorD motion)
    {
        var volume = WeightedSpeed(motion) * 0.2F;
        Play(volume < FastSplashVolume ? splash : FastSplash, volume);

        var particles = (int)Math.Ceiling(1 + mob.Dimension.Width * 20);
        for (var draw = 0; draw < particles * 5; draw++)
        {
            mob.Random.NextDouble();
        }

        if (mob.Level is AbstractLevel level)
            level.EmitGameEvent(MobGameEvent.Splash, mob.Position, mob);
    }

    private void Play(string sound, float volume)
    {
        var pitch = 1 + (mob.Random.NextSingle() - mob.Random.NextSingle()) * 0.4F;
        mob.PlaySound(sound, Math.Min(1, volume), pitch);
    }

    // A speed, sideways counting a fifth as much as up and down.
    private static float WeightedSpeed(VectorD motion) =>
        (float)Math.Sqrt(motion.X * motion.X * 0.2F + motion.Y * motion.Y + motion.Z * motion.Z * 0.2F);
}
