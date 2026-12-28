using Obsidian.API.AI;
using Obsidian.API.Inventory;
using Obsidian.API.Inventory.DataComponents;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.Entities.AI;
using Obsidian.Entities.AI.Brain;
using Obsidian.Entities.Factories;
using Obsidian.Nbt;
using Obsidian.Nbt.Interfaces;
using Obsidian.WorldData;
using System.Buffers.Binary;

namespace Obsidian.Entities;

[MinecraftEntity("minecraft:goat")]
public sealed partial class Goat : FarmAnimal, ILongJumpMob
{
    private const float JumpPoseScale = 0.7f;
    private const string AttackDamageAttribute = "minecraft:attack_damage";

    public Goat()
    {
        Type = EntityType.Goat;
        SetPathfindingMalus(PathType.POWDER_SNOW, -1);
        SetPathfindingMalus(PathType.ON_TOP_OF_POWDER_SNOW, -1);
    }

    public bool Screaming { get; internal set; }

    public bool HasLeftHorn { get; internal set; } = true;

    public bool HasRightHorn { get; internal set; } = true;

    internal bool DiscardJumpFriction { get; private set; }

    protected override string? SoundName => Screaming ? "goat.screaming" : "goat";

    protected override float SafeFallDistance => 10;

    internal override int MaxHeadYawOffset => 15;

    internal override float EyeHeight
    {
        get
        {
            // The long-jump pose scales the standing dimensions' eye height independently of the hitbox height.
            var eyeHeight = IsBaby ? 0.59375f : 1.3f * 0.85f;
            if (Pose == Pose.LongJumper)
                eyeHeight *= JumpPoseScale;

            return eyeHeight * AttributeScale;
        }
    }

    public override EntityDimension Dimension
    {
        get => Pose == Pose.LongJumper ? this.JumpDimensions : ScaleDimensions(0.9f, 1.3f);
        protected set => base.Dimension = value;
    }

    private EntityDimension JumpDimensions => ScaleDimensions(0.9f * JumpPoseScale, 1.3f * JumpPoseScale);

    EntityDimension ILongJumpMob.JumpDimensions => this.JumpDimensions;

    void ILongJumpMob.SetJumpFriction(bool discard) => this.DiscardJumpFriction = discard;

    void ILongJumpMob.SetJumpPose(bool jumping)
    {
        this.Pose = jumping ? Pose.LongJumper : Pose.Standing;
        this.BoundingBox = this.Dimension.CreateBBFromPosition(this.Position);
        this.SynchronizeMetadata();
    }

    protected override VectorD Travel() => this.DiscardJumpFriction && !this.InWater && !this.InLava
        ? LongJumpFlight.Travel(this)
        : base.Travel();

    protected override void ConfigureAi(IAiBuilder ai)
    {
        NavigationBackend.CanFloat = true;
        Brain = GoatAi.CreateBrain(this);
    }

    private protected override void UpdateBrainActivity(MobBrain brain) => GoatAi.UpdateActivity(brain);

    internal bool IsFood(ItemStack? stack) => CanEat(stack);

    internal string GoatSound(string kind) => $"minecraft:entity.{SoundName}.{kind}";

    internal bool TryDropHorn()
    {
        if (IsBaby || (!HasLeftHorn && !HasRightHorn) || Level is not AbstractLevel level)
            return false;

        var random = (MobRandom)this.Random;
        var left = HasLeftHorn && (!HasRightHorn || random.NextBoolean());
        var stack = ItemsRegistry.GetSingleItem(ItemsRegistry.GoatHorn);
        var tag = Screaming ? "minecraft:screaming_goat_horns" : "minecraft:regular_goat_horns";
        if (TagsRegistry.TryGet("instrument", tag, out var instruments) && instruments.Count != 0)
        {
            var hornRandom = new LegacyRandomSource(this.HornInstrumentSeed());
            var id = instruments.Entries[hornRandom.NextInt(instruments.Count)];
            var instrument = InstrumentsRegistry.All.FirstOrDefault(definition => definition.Id == id);
            if (instrument is not null)
            {
                stack[DataComponentType.Instrument] = ComponentBuilder.Instrument with
                {
                    Value = instrument.ToInstrumentData(),
                };
            }
        }

        var velocity = new Velocity(
            -0.2f + random.NextSingle() * 0.4f,
            0.3f + random.NextSingle() * (0.7f - 0.3f),
            -0.2f + random.NextSingle() * 0.4f);
        var item = new ItemEntity
        {
            EntityId = Server.GetNextEntityId(),
            Level = level,
            Position = this.Position,
            Item = stack,
            CanPickup = true,
            Motion = new VectorD(velocity.X, velocity.Y, velocity.Z)
        };
        if (!level.TryAddEntity(item))
            return false;

        if (left)
            HasLeftHorn = false;
        else
            HasRightHorn = false;
        item.SpawnEntity(velocity);
        SynchronizeMetadata();
        return true;
    }

    private int HornInstrumentSeed()
    {
        // Java UUID.hashCode folds the four words in network order, then promotes the signed int to a seed.
        Span<byte> bytes = stackalloc byte[16];
        this.Uuid.TryWriteBytes(bytes, bigEndian: true, out _);
        return BinaryPrimitives.ReadInt32BigEndian(bytes)
            ^ BinaryPrimitives.ReadInt32BigEndian(bytes[4..])
            ^ BinaryPrimitives.ReadInt32BigEndian(bytes[8..])
            ^ BinaryPrimitives.ReadInt32BigEndian(bytes[12..]);
    }

    private protected override void AgeBoundaryReached()
    {
        base.AgeBoundaryReached();
        this.RefreshAttackDamage();
        this.BoundingBox = this.Dimension.CreateBBFromPosition(this.Position);
    }

    private void RefreshAttackDamage() => TryUpdateAttribute(AttackDamageAttribute, IsBaby ? 1 : 2);

    protected override void FinalizeSpawn()
    {
        if (Level is not AbstractLevel level)
            return;

        var random = level.GrowthRandom;
        (double FollowBonus, bool LeftHanded) draws;
        lock (random)
        {
            GoatAi.InitializeCooldowns(this, random);
            Screaming = random.NextDouble() < 0.02;
            if (!IsBaby && random.NextFloat() < 0.1f)
            {
                var removeLeft = random.NextBoolean();
                HasLeftHorn = !removeLeft;
                HasRightHorn = removeLeft;
            }

            draws = DrawMobSpawn(random);
        }

        this.RefreshAttackDamage();
        ApplyMobSpawnDraws(draws);
    }

    protected override IEntity CreateOffspring(Animal mate)
    {
        var child = (Goat)EntitySpawner.Create(EntityType.Goat, Level);
        child.EntityId = Server.GetNextEntityId();
        child.Position = Position;
        child.IsBaby = true;
        child.InitializeAi(false);

        if (Level is AbstractLevel level)
        {
            var random = level.GrowthRandom;
            lock (random)
            {
                GoatAi.InitializeCooldowns(child, random);
                var parent = random.NextBoolean() ? this : (Goat)mate;
                child.Screaming = parent.Screaming || random.NextDouble() < 0.02;
            }
        }

        child.PersistenceRequired = true;
        return Level.SpawnEntity(child);
    }

    internal override async ValueTask<bool> InteractAsync(IPlayer player, InteractionHand hand)
    {
        if (!Alive
            || player.Health <= 0
            || player.Level != Level
            || player.GameMode == GameMode.Spectator
            || !IsInRange(player, 4))
        {
            return false;
        }

        var item = hand == InteractionHand.OffHand ? player.GetOffHandItem() : player.GetHeldItem();
        if (!IsBaby && item is { Count: > 0, Holder.Id: ItemIds.Bucket })
        {
            await GiveInteractionItemAsync(player, hand, ItemsRegistry.MilkBucket);
            return true;
        }

        return await base.InteractAsync(player, hand);
    }


    public override void Write(INetStreamWriter writer)
    {
        base.Write(writer);
        writer.WriteEntityMetadataType(AgeableMetadataCount, EntityMetadataType.Boolean);
        writer.WriteBoolean(Screaming);
        writer.WriteEntityMetadataType(AgeableMetadataCount + 1, EntityMetadataType.Boolean);
        writer.WriteBoolean(HasLeftHorn);
        writer.WriteEntityMetadataType(AgeableMetadataCount + 2, EntityMetadataType.Boolean);
        writer.WriteBoolean(HasRightHorn);
    }

    protected override void WriteAdditionalSave(INbtWriter writer)
    {
        writer.WriteBool("IsScreamingGoat", Screaming);
        writer.WriteBool("HasLeftHorn", HasLeftHorn);
        writer.WriteBool("HasRightHorn", HasRightHorn);
    }

    internal override void ReadNbt(NbtCompound tag)
    {
        // Entity.load sets the head before the body. Goat.setYHeadRot clamps against the previous body yaw.
        var previousBodyYaw = LookControl.BodyYaw;
        base.ReadNbt(tag);
        var headOffset = LookControl.WrapDegrees(LookControl.BodyYaw - previousBodyYaw);
        LookControl.HeadYaw = previousBodyYaw + Math.Clamp(headOffset, -MaxHeadYawOffset, MaxHeadYawOffset);
    }

    protected override void ReadAdditionalSave(NbtCompound tag)
    {
        Screaming = tag.TryGetBool("IsScreamingGoat", out var screaming) && screaming;
        HasLeftHorn = !tag.TryGetBool("HasLeftHorn", out var left) || left;
        HasRightHorn = !tag.TryGetBool("HasRightHorn", out var right) || right;

        if (!MemoryStore.Has(VanillaMemories.RamCooldownTicks)
            && tag.TryGetNumber<int>("ObsidianRamCooldown", out var ram))
        {
            MemoryStore.Set(VanillaMemories.RamCooldownTicks, Math.Clamp(ram, 0, 6000));
        }

        if (!MemoryStore.Has(VanillaMemories.LongJumpCoolingDown)
            && tag.TryGetNumber<int>("ObsidianLongJumpCooldown", out var jump))
        {
            MemoryStore.Set(VanillaMemories.LongJumpCoolingDown, Math.Clamp(jump, 0, 1200));
        }
    }
}
