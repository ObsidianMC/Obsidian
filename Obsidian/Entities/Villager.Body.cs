using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.WorldData;

namespace Obsidian.Entities;

// The villager's size, and the sound of its steps.
public sealed partial class Villager
{
    private const float AdultWidth = 0.6f;
    private const float AdultHeight = 1.95f;
    private const float AdultEyeHeight = 1.62f;
    private const float BabyWidth = 0.49f;
    private const float BabyHeight = 0.98f;
    private const float BabyEyeHeight = 0.63f;

    // Of a step as loud as this, players within the distance hear it.
    private const float StepVolume = 0.15f;
    private const float StepHearingDistance = 16;

    // Vanilla's Villager.getDefaultDimensions: a baby has its own size, which the scale attribute scales.
    public override EntityDimension Dimension
    {
        get => IsBaby ? ScaleDimensions(BabyWidth, BabyHeight) : ScaleDimensions(AdultWidth, AdultHeight);
        protected set { }
    }

    // The sizes above are the baby's own already.
    protected override float DimensionScale => 1;

    internal override float EyeHeight => (IsBaby ? BabyEyeHeight : AdultEyeHeight) * AttributeScale;

    // A step sounds just before its game event goes out, which the level emits right after this.
    private protected override async ValueTask AfterPushAsync()
    {
        await base.AfterPushAsync();
        if (!IsRemoved && Vehicle is null && StepsNow())
            PlayStepSound();
    }

    // Whether this tick's move takes the villager past its next step on the ground, counted as
    // AbstractLevel.EmitMovementGameEventsAsync counts it.
    private bool StepsNow()
    {
        if (!MovementFlags.HasFlag(MovementFlags.OnGround) || Swimming)
            return false;

        var move = Position - LastPosition;
        var distance = Math.Sqrt(move.X * move.X + move.Z * move.Z);
        return GameEventStepDistance + (float)(distance * 0.6f) > NextGameEventStep;
    }

    // Vanilla's playStepSound: the step of the block below. Its seed comes from the level's sound random, whether or
    // not anyone is near enough to hear it.
    private void PlayStepSound()
    {
        if (Silent || Level is not AbstractLevel level)
            return;

        var below = (Vector)(Position - new VectorD(0, 1.0E-5F, 0)).Floor();
        if (Terrain.GetBlock(below) is not { IsAir: false } block)
            return;

        var sounds = BlockSoundsRegistry.Get(block.GetHashCode());
        var packet = new SoundPacket
        {
            SoundLocation = sounds.Step.ResourceLocation,
            FixedRange = sounds.Step.FixedRange,
            SoundPosition = new SoundPosition(Position.X, Position.Y, Position.Z),
            Category = MobSoundCategory,
            Volume = sounds.Volume * StepVolume,
            Pitch = sounds.Pitch,
            Seed = level.NextSoundSeed()
        };
        level.PacketBroadcaster.BroadcastTo(packet, level.GetPlayersInRange(Position, StepHearingDistance));
    }
}
