namespace Obsidian.WorldData;

/// <summary>
/// The particle of a vibration on its way to an entity, which it reaches after <see cref="ArrivalTicks"/> ticks.
/// </summary>
/// <param name="target">The entity that hears the vibration.</param>
/// <param name="targetOffset">How far above the entity's feet it hears, in blocks.</param>
/// <param name="arrivalTicks">The ticks the particle travels.</param>
internal sealed class VibrationParticle(IEntity target, float targetOffset, int arrivalTicks) : ParticleData
{
    // minecraft:entity in the registry of position sources.
    private const int EntitySource = 1;

    /// <summary>Where the particle is heading: it follows its target.</summary>
    internal VectorD Destination => target.Position + new VectorD(0, targetOffset, 0);

    internal int ArrivalTicks { get; } = arrivalTicks;

    public override ParticleType ParticleType => ParticleType.Vibration;

    public override void Write(INetStreamWriter writer)
    {
        writer.WriteVarInt(EntitySource);
        writer.WriteVarInt(target.EntityId);
        writer.WriteSingle(targetOffset);
        writer.WriteVarInt(this.ArrivalTicks);
    }
}