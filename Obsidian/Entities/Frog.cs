using Obsidian.API.AI;
using Obsidian.API.Inventory;
using Obsidian.Entities.AI;
using Obsidian.Entities.AI.Brain;
using Obsidian.Nbt;
using Obsidian.Nbt.Interfaces;
using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.WorldData;

namespace Obsidian.Entities;

[MinecraftEntity("minecraft:frog")]
public sealed partial class Frog : FarmAnimal, ILongJumpMob
{
    // Vanilla's Frog.getHeadRotSpeed and getMaxHeadYRot.
    internal override int HeadRotationSpeed => 35;

    internal override int MaxHeadYawOffset => 5;

    // Vanilla's FrogLookControl.resetXRotOnTick: a frog using its tongue keeps its pitch.
    internal override bool ResetsPitchOnTick => Pose != Pose.UsingTongue;

    private readonly WaterMovementSounds waterSounds;

    // This tick's move from out of the water, whose sound waits until the water it may have ended in was checked.
    private (VectorD Moved, VectorD Velocity)? landMove;

    public Frog()
    {
        Type = EntityType.Frog;
        SetPathfindingMalus(AI.PathType.WATER, 4);
        SetPathfindingMalus(AI.PathType.TRAPDOOR, -1);

        // Vanilla's FrogPathNavigation: amphibious navigation preferring shallow water.
        NavigationBackend.Kind = AI.NavigationKind.Frog;

        // Vanilla's frog keeps every entity's swim and splash sounds.
        waterSounds = new WaterMovementSounds(
            this,
            "minecraft:entity.generic.swim",
            "minecraft:entity.generic.splash");
    }

    public int Variant { get; internal set; } = 1;

    /// <summary>
    /// Whether the frog carries spawn it has yet to lay, which its brain remembers.
    /// </summary>
    public bool Pregnant => MemoryStore.Has(VanillaMemories.IsPregnant);

    // The player who last fed it into love, saved as vanilla's LoveCause.
    private Guid loveCause;

    internal int? TongueTargetId { get; private set; }

    internal bool DiscardJumpFriction { get; private set; }

    /// <summary>
    /// Vanilla's <c>isInWater</c>, false until the frog's first tick. A tick updates it as it starts and, for a frog
    /// then out of the water, again after its move, so it stays true on the tick the frog leaves the water.
    /// </summary>
    internal bool TouchingWater => waterSounds.TouchingWater;

    EntityDimension ILongJumpMob.JumpDimensions => this.Dimension;
    internal override bool SwimmingNavigation => true;
    protected override bool UsesFloatGoal => false;
    protected override float SafeFallDistance => 8;
    protected override float DimensionScale => 1;
    internal override bool CanBeBaby => false;
    protected override string? SoundName => "frog";

    protected override bool CanEat(ItemStack? item) =>
        item is { Count: > 0 } && TagsRegistry.Contains("item", "minecraft:frog_food", item.Holder.Id);

    protected override void FinalizeSpawn()
    {
        if (Level is not AbstractLevel level)
            return;

        var biomeVariants = this.BiomeVariants(level);
        var random = level.GrowthRandom;
        int cooldown;
        (double FollowBonus, bool LeftHanded) draws;
        lock (random)
        {
            // Vanilla draws among the matching variants even when only one matches.
            Variant = biomeVariants[random.NextInt(biomeVariants.Length)];
            cooldown = FrogAi.DrawJumpCooldown(random);
            draws = DrawMobSpawn(random);
        }

        MemoryStore.Set(VanillaMemories.LongJumpCoolingDown, cooldown);
        ApplyMobSpawnDraws(draws);
    }

    /// <summary>
    /// Sets up a frog a tadpole turned into as vanilla does: the spawn setup of a new frog, which also draws anew
    /// whether it is left-handed; it never despawns, and its box moves to the nearest place it fits.
    /// </summary>
    /// <param name="tadpole">The size of the tadpole, where the frog stands.</param>
    internal void FinalizeConversion(EntityDimension tadpole)
    {
        MobBitMask &= ~MobBitmask.LeftHanded;
        this.FinalizeSpawn();
        PersistenceRequired = true;
        this.FitAfterConversion(tadpole);
    }

    // Clients were already told of the frog where the tadpole was, and its later moves are sent relative to where it
    // is now, so they need its new position.
    private void FitAfterConversion(EntityDimension tadpole)
    {
        if (Level is not AbstractLevel level)
            return;

        if (FreePositions.FitAfterGrowing(this, tadpole) is not VectorD fitted
            || !level.TryMoveEntity(this, Position, fitted))
        {
            return;
        }

        Position = fitted;
        BoundingBox = Dimension.CreateBBFromPosition(fitted);
        PacketBroadcaster.BroadcastToLevelInRange(level, fitted, new EntityPositionSyncPacket
        {
            EntityId = EntityId,
            Position = fitted,
            Yaw = Yaw,
            Pitch = Pitch,
            OnGround = MovementFlags.HasFlag(MovementFlags.OnGround)
        }, EntityId);
    }

    private int[] BiomeVariants(AbstractLevel level)
    {
        var (x, z) = Position.ToChunkCoord();
        if (level.GetLoadedChunk(x, z) is not { } chunk)
            return [Variant];

        var cell = (Vector)Position.Floor();
        var biome = chunk.GetBiome(cell.X, cell.Y, cell.Z);
        if (TagsRegistry.Worldgen.Biome.SpawnsColdVariantFrogs.Entries.Contains(biome.Id))
            return [0];

        return TagsRegistry.Worldgen.Biome.SpawnsWarmVariantFrogs.Entries.Contains(biome.Id) ? [2] : [1];
    }

    /// <summary>Whether a frog eats the entity: the smallest of the slimes tagged as its food.</summary>
    internal static bool IsPrey(ILiving entity) =>
        entity is not Slime { Size: not 1 }
        && entity is Entity prey
        && TagsRegistry.Contains("entity_type", "minecraft:frog_food", prey.TypeId);

    internal static bool PrefersLandingOn(Mob mob, Vector cell) =>
        mob.Terrain.GetBlock(cell - new Vector(0, 1, 0)) is IBlock support
        && TagsRegistry.Block.FrogPreferJumpTo.Entries.Contains(support.RegistryId);

    // Vanilla's FrogAi.isAcceptableLandingSpot.
    internal static bool CanLandOn(PathfinderMob mob, Vector cell)
    {
        var below = cell - new Vector(0, 1, 0);
        var cells = new[] { cell, below, cell + new Vector(0, 1, 0) };
        if (cells.Any(each => mob.Terrain.GetBlock(each)?.HasFluid() == true))
            return false;

        var block = mob.Terrain.GetBlock(cell);
        if (PrefersLandingOn(mob, cell)
            || block is not null && TagsRegistry.Block.FrogPreferJumpTo.Entries.Contains(block.RegistryId))
        {
            return true;
        }

        // Vanilla lets a frog land in or on a trapdoor, though it is no full block and the frog doesn't path through
        // it.
        var minimumY = mob.Level.DimensionType.Element.MinY;
        if (PathTypeClassifier.Static(mob.Terrain, cell.X, cell.Y, cell.Z, minimumY) == PathType.TRAPDOOR)
            return true;

        var isAir = block is null || block.IsAir;
        if (isAir && PathTypeClassifier.Static(mob.Terrain, below.X, below.Y, below.Z, minimumY) == PathType.TRAPDOOR)
            return true;

        return LongJumpSearchBehavior.DefaultLanding(mob, cell);
    }

    void ILongJumpMob.SetJumpFriction(bool discard) => this.DiscardJumpFriction = discard;

    void ILongJumpMob.SetJumpPose(bool jumping) => this.ShowPose(jumping ? Pose.LongJumper : Pose.Standing);

    internal void ShowPose(Pose pose)
    {
        if (this.Pose == pose)
            return;

        this.Pose = pose;
        this.SynchronizeMetadata();
    }

    internal void ShowTongueTarget(int? entityId)
    {
        if (this.TongueTargetId == entityId)
            return;

        this.TongueTargetId = entityId;
        this.SynchronizeMetadata();
    }

    protected override void ConfigureAi(IAiBuilder ai)
    {
        MoveControl = new SmoothSwimmingMoveControl(this, 85, 10, 0.02f, 0.1f, buoyant: true);
        Brain = FrogAi.CreateBrain(this);
    }

    private protected override void UpdateBrainActivity(MobBrain brain) => FrogAi.UpdateActivity(brain);

    internal override async ValueTask<bool> FeedAsync(IPlayer player, InteractionHand hand)
    {
        if (!await base.FeedAsync(player, hand))
            return false;

        this.loveCause = player.Uuid;
        return true;
    }

    // Mating leaves the frog that started it pregnant; its young come from the spawn it lays.
    internal override void SpawnChildFromBreeding(Animal mate)
    {
        FinishBreeding(mate);
        MemoryStore.Set(VanillaMemories.IsPregnant, new MemoryFlag());
    }

    // Vanilla drops breeding experience as one orb of the whole value, without splitting it.
    private protected override void DropBreedingExperience(int value)
    {
        if (Level is not AbstractLevel level)
            return;

        var orb = new ExperienceOrb
        {
            Level = level,
            EntityId = Server.GetNextEntityId(),
            Position = Position,
            Value = value
        };
        level.TrySpawnEntity(orb);
    }

    private protected override void PlayEatingSound() =>
        PlayLevelSound("minecraft:entity.frog.eat", SoundCategory.Neutral, volume: 2);

    /// <summary>
    /// Plays a sound that follows the frog through its level, as vanilla's tongue, eating and laying sounds do: in the
    /// given category, and even from a silent frog.
    /// </summary>
    internal void PlayLevelSound(string sound, SoundCategory category, float volume = 1)
    {
        if (Level is not AbstractLevel level)
            return;

        var packet = new SoundEntityPacket
        {
            EntityId = EntityId,
            SoundLocation = sound,
            Category = category,
            Volume = volume,
            Pitch = 1,
            Seed = level.NextSoundSeed()
        };
        level.PacketBroadcaster.QueuePacketToLevelInRange(level, Position, packet);
    }

    private protected override void OnTickStarted() => waterSounds.UpdateContact(Motion);

    protected override VectorD Travel()
    {
        if (InWater)
            return SwimInWater();

        // The velocity it moves with, before gravity and friction, less what it bumps into.
        var velocity = Motion + MoveControl.Acceleration;
        var next = this.DiscardJumpFriction && !InLava ? LongJumpFlight.Travel(this) : base.Travel();
        var grounded = MovementFlags.HasFlag(MovementFlags.OnGround);
        velocity = new VectorD(
            Motion.X == 0 ? 0 : velocity.X,
            grounded ? 0 : velocity.Y,
            Motion.Z == 0 ? 0 : velocity.Z);

        // Vanilla's Entity.move leaves a mob whose fall the ground stopped where it is when it moved less than this.
        if (grounded && (next - Position).MagnitudeSquared() <= 1.0E-7)
            next = Position;

        landMove = (next - Position, velocity);
        return next;
    }

    // Vanilla's Frog.travelInWater: its input pushes it at its speed, it moves, and its velocity slows to nine tenths.
    // Only its move control lifts it.
    private VectorD SwimInWater()
    {
        // LivingEntity.aiStep's jump in water, before the travel: a lift of 0.04.
        if (JumpControl.Consume())
            Motion += new VectorD(0, 0.04f, 0);

        Motion += MoveControl.RelativeInput(MoveControl.Speed);
        var next = EntityMovement.Displace(this, Terrain, Motion);
        waterSounds.AddMove(next - Position, next, Motion);
        Motion *= 0.9;
        return next;
    }

    // Vanilla's Entity.move checks for water again after moving a mob that was out of it.
    private protected override async ValueTask AfterTravelAsync()
    {
        if (Alive && !TouchingWater)
            waterSounds.UpdateContact(landMove?.Velocity ?? Motion);

        if (landMove is var (moved, velocity))
        {
            waterSounds.AddMove(moved, Position, velocity);
            landMove = null;
        }

        await base.AfterTravelAsync();
    }

    public override void Write(INetStreamWriter writer)
    {
        base.Write(writer);
        writer.WriteEntityMetadataType(AgeableMetadataCount, EntityMetadataType.FrogVariant);
        writer.WriteVarInt(Variant);
        writer.WriteEntityMetadataType(AgeableMetadataCount + 1, EntityMetadataType.OptionalUnsignedVarInt);
        writer.WriteVarInt(this.TongueTargetId is int target ? target + 1 : 0);
    }

    protected override void WriteAdditionalSave(INbtWriter writer)
    {
        writer.WriteString("variant", Variant switch { 0 => "minecraft:cold", 2 => "minecraft:warm", _ => "minecraft:temperate" });
        WriteReference(writer, "LoveCause", this.loveCause);
    }

    protected override void ReadAdditionalSave(NbtCompound tag)
    {
        Variant = (tag.TryGetTagValue<string>("variant", out var savedvariant) ? savedvariant : null) switch { "minecraft:cold" => 0, "minecraft:warm" => 2, _ => 1 };
        this.loveCause = ReadReference(tag, "LoveCause");

        // Saves from before the frog's brain kept its pregnancy under their own key. It becomes the brain's memory
        // once: it's dropped from the tags the entity save carries over, so a frog that laid isn't pregnant again after
        // a reload. Mob.Persistence's saveFields knows it too, so its unknown-tag copy skips it.
        UnmodeledData.Remove("ObsidianPregnant");
        if (tag.TryGetBool("ObsidianPregnant", out var pregnant)
            && pregnant
            && !MemoryStore.Has(VanillaMemories.IsPregnant))
        {
            MemoryStore.Set(VanillaMemories.IsPregnant, new MemoryFlag());
        }
    }
}
