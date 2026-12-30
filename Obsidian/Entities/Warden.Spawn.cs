using Obsidian.API.AI;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.Entities.AI.Brain;
using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.WorldData;

namespace Obsidian.Entities;

// How the warden is set up as it spawns, and its size in each pose.
public sealed partial class Warden
{
    private const float Width = 0.9f;
    private const float StandingHeight = 2.9f;

    // Where its rider sits while it stands, a little above it.
    private const float SeatHeight = 3.15f;

    // How long a summoned warden takes to come out of the ground, in ticks.
    internal const long EmergingTicks = 134;

    // How loud it is on its way into or out of the ground, enough to be heard past the usual 16 blocks.
    internal const float BurrowVolume = 5;

    /// <summary>The size of a warden above the ground, which a summoned one needs room for.</summary>
    internal static EntityDimension StandingSize => new()
    {
        Width = Width,
        Height = StandingHeight
    };

    // Vanilla's Warden.getDefaultDimensions: a block high on its way into or out of the ground, whatever its scale.
    public override EntityDimension Dimension
    {
        get => Pose is Pose.Digging or Pose.Emerging
            ? new EntityDimension { Width = Width, Height = 1 }
            : ScaleDimensions(Width, StandingHeight);
        protected set => base.Dimension = value;
    }

    // On its way into or out of the ground its rider sits right on top of it.
    private protected override VectorD PassengerAttachmentPoint(int index, Entity passenger, int passengerCount) =>
        Pose is Pose.Digging or Pose.Emerging
            ? base.PassengerAttachmentPoint(index, passenger, passengerCount)
            : new VectorD(0, SeatHeight * AttributeScale, 0);

    private protected override bool KeepsExactFollowRange => true;

    protected override void FinalizeSpawn()
    {
        if (Level is AbstractLevel level)
            FinalizeBareSpawn(level, level.GrowthRandom);
    }

    internal override SpawnCompanions FinalizeBareSpawn(AbstractLevel level, IRandomSource random)
    {
        MemoryStore.Set(VanillaMemories.DigCooldown, MemoryFlag.Value, DigCooldownTicks);
        DrawSpawnBonus(random);
        return default;
    }

    /// <summary>
    /// Sets up a warden a shrieker summons, before it's in the level: as any other, but it comes out of the ground, and
    /// is heard to.
    /// </summary>
    internal void FinalizeSummon(AbstractLevel level)
    {
        MemoryStore.Set(VanillaMemories.DigCooldown, MemoryFlag.Value, DigCooldownTicks);
        TakePose(Pose.Emerging);
        MemoryStore.Set(VanillaMemories.IsEmerging, MemoryFlag.Value, EmergingTicks);
        PlaySummonedSound(level);
        DrawSpawnBonus(level.GrowthRandom);
    }

    // Vanilla tells clients with the spawn packet's data that the warden emerges, so they play it from the start.
    internal override IClientboundPacket CreateSpawnPacket(Velocity? velocity = null, int additionalData = 0) =>
        base.CreateSpawnPacket(velocity, Pose == Pose.Emerging ? 1 : 0);

    /// <summary>Takes a pose and shows it to the players nearby, unless it's in it already.</summary>
    internal void SetPose(Pose pose)
    {
        if (Pose == pose)
            return;

        TakePose(pose);
        SynchronizeMetadata();
    }

    // Vanilla's Warden.canRide: only a forced ride, such as a command's, seats it on anything.
    private protected override bool CanRide(Entity vehicle) => false;

    // Vanilla's Entity.startRiding: it stands up to ride, even out of the ground.
    private protected override void OnBoarded() => SetPose(Pose.Standing);

    private void TakePose(Pose pose)
    {
        Pose = pose;
        BoundingBox = Dimension.CreateBBFromPosition(Position);
    }

    // The draws' order is the level's random sequence. The lock is let go before the attribute changes.
    private void DrawSpawnBonus(IRandomSource random)
    {
        (double FollowBonus, bool LeftHanded) draws;
        lock (random)
        {
            draws = DrawMobSpawn(random);
        }

        ApplyMobSpawnDraws(draws);
    }

    // From its place rather than from the warden, which clients don't know until it's in the level.
    private void PlaySummonedSound(AbstractLevel level)
    {
        var packet = new SoundPacket
        {
            SoundLocation = "minecraft:entity.warden.agitated",
            SoundPosition = new SoundPosition(Position.X, Position.Y, Position.Z),
            Category = MobSoundCategory,
            Volume = BurrowVolume,
            Pitch = 1,
            Seed = level.NextSoundSeed()
        };

        PacketBroadcaster.QueuePacketToLevelInRange(level, Position, packet);
    }
}
