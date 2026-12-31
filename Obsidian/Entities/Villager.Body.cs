using Obsidian.API.AI;
using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.WorldData;

namespace Obsidian.Entities;

// The villager's size, its sleep and the sound of its steps.
public sealed partial class Villager
{
    private const float AdultWidth = 0.6f;
    private const float AdultHeight = 1.95f;
    private const float AdultEyeHeight = 1.62f;
    private const float BabyWidth = 0.49f;
    private const float BabyHeight = 0.98f;
    private const float BabyEyeHeight = 0.63f;

    // Vanilla's LivingEntity.SLEEPING_DIMENSIONS: how wide, high and high-eyed anyone asleep is, whatever their scale.
    private const float SleepingSize = 0.2f;

    // Of a step as loud as this, players within the distance hear it.
    private const float StepVolume = 0.15f;
    private const float StepHearingDistance = 16;

    // Vanilla's Villager.getDefaultDimensions: a baby has its own size, which the scale attribute scales.
    public override EntityDimension Dimension
    {
        get
        {
            if (Pose == Pose.Sleeping)
                return new EntityDimension { Width = SleepingSize, Height = SleepingSize };

            return IsBaby ? ScaleDimensions(BabyWidth, BabyHeight) : ScaleDimensions(AdultWidth, AdultHeight);
        }
        protected set { }
    }

    private protected override EntityDimension StandUpDimension { get; } =
        new() { Width = AdultWidth, Height = AdultHeight };

    // The sizes above are the baby's own already.
    protected override float DimensionScale => 1;

    internal override float EyeHeight => Pose == Pose.Sleeping
        ? SleepingSize
        : (IsBaby ? BabyEyeHeight : AdultEyeHeight) * AttributeScale;

    // Vanilla's Villager.stopSleeping remembers when, which keeps the villager from its bed for a while.
    internal override void StopSleeping()
    {
        base.StopSleeping();
        MemoryStore.Set(VanillaMemories.LastWoken, Level.LevelData.GameTime);
    }

    /// <summary>Vanilla's <c>Villager.playWorkSound</c>: the sound of its profession's work.</summary>
    internal void PlayWorkSound()
    {
        if (VillagerProfession is not (0 or Nitwit))
            PlayMobSound($"work_{Professions[VillagerProfession]}");
    }

    // Vanilla's playStepSound: the step of the block below. Its seed comes from the level's sound random, whether or
    // not anyone is near enough to hear it.
    internal override void OnStep()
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
