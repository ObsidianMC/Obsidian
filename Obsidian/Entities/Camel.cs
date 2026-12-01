using Obsidian.API.AI;
using Obsidian.API.Inventory;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.Entities.AI;
using Obsidian.Entities.AI.Brain;
using Obsidian.Entities.Factories;
using Obsidian.WorldData;
using System.Threading;

namespace Obsidian.Entities;

[MinecraftEntity("minecraft:camel")]
public partial class Camel : AbstractHorse, IRideableJumping
{
    // Vanilla's Camel.getMaxHeadYRot, the camel husk's too.
    internal override int MaxHeadYawOffset => 30;

    internal const int DashCooldownTicks = 55;

    // Vanilla's sitting down takes 40 ticks and standing up 52; a camel in either refuses to move.
    private const int SitDownTicks = 40;
    private const int StandUpTicks = 52;

    private int pendingDashCharge = -1;
    private int dashTicks;
    internal int DashCooldown { get; set; }

    /// <summary>
    /// Vanilla's <c>LAST_POSE_CHANGE_TICK</c>: the game time of the camel's last pose change, negated while it sits.
    /// </summary>
    internal long LastPoseChangeTick { get; set; }
    public bool IsSitting => LastPoseChangeTick < 0;
    public bool Dashing { get; private set; }

    public Camel()
    {
        Type = EntityType.Camel;
        HorseMask = HorseMask.Tamed;
    }

    // Vanilla's Camel.getDefaultDimensions: a sitting camel and a baby have their own sizes, which the scale attribute
    // scales and age doesn't.
    public sealed override EntityDimension Dimension
    {
        get
        {
            var (width, height, _) = PoseSize(IsBaby, IsSitting);
            var scale = AttributeScale;
            return new() { Width = width * scale, Height = height * scale };
        }
        protected set { }
    }

    internal override float EyeHeight => PoseSize(IsBaby, IsSitting).EyeHeight * AttributeScale;

    private static (float Width, float Height, float EyeHeight) PoseSize(bool baby, bool sitting) => (baby, sitting) switch
    {
        (true, true) => (0.95f, 0.425f, 0.41f),
        (true, false) => (0.95f, 1.4f, 1.38f),
        (false, true) => (1.7f, 2.375f - 1.43f, 0.845f),
        (false, false) => (1.7f, 2.375f, 2.275f)
    };

    /// <summary>Vanilla's <c>getPoseTime</c>: the ticks since the camel last sat down or stood up.</summary>
    internal long PoseTime => Level.LevelData.GameTime - Math.Abs(LastPoseChangeTick);

    /// <summary>Vanilla's <c>isInPoseTransition</c>: whether it's still sitting down or standing up.</summary>
    internal bool InPoseTransition => PoseTime < (IsSitting ? SitDownTicks : StandUpTicks);

    /// <summary>Vanilla's <c>refuseToMove</c>: a camel that sits or is changing its pose won't walk.</summary>
    internal bool RefusesToMove => IsSitting || InPoseTransition;

    /// <summary>Vanilla's <c>isMobControlled</c>: whether a mob riding the camel steers it.</summary>
    internal virtual bool IsMobControlled => false;

    /// <summary>
    /// Vanilla's <c>canCamelChangePose</c>: whether the camel has room for the other pose where it stands.
    /// </summary>
    internal bool CanChangePose
    {
        get
        {
            var (width, height, _) = PoseSize(IsBaby, !IsSitting);
            var scale = AttributeScale;
            var bounds = new EntityDimension { Width = width * scale, Height = height * scale }.CreateBBFromPosition(Position);
            var shrink = new VectorD(1.0E-7, 1.0E-7, 1.0E-7);
            return Terrain.IsFreeFor(new BoundingBox(bounds.Min + shrink, bounds.Max - shrink), this);
        }
    }

    /// <summary>Vanilla's <c>isFood</c>: what tempts the camel and what it eats.</summary>
    internal bool IsFood(ItemStack? item) => CanEat(item);

    /// <summary>Vanilla's <c>sitDown</c>: a standing camel sits, with its sit sound.</summary>
    internal void SitDown()
    {
        if (IsSitting)
            return;

        PlayPoseSound("sit");
        Pose = Pose.Sitting;
        LastPoseChangeTick = -Level.LevelData.GameTime;
        SynchronizeMetadata();
    }

    /// <summary>Vanilla's <c>standUp</c>: a sitting camel starts to stand, with its stand sound.</summary>
    internal void StandUp()
    {
        if (!IsSitting)
            return;

        PlayPoseSound("stand");
        Pose = Pose.Standing;
        LastPoseChangeTick = Level.LevelData.GameTime;
        SynchronizeMetadata();
    }

    /// <summary>Vanilla's <c>standUpInstantly</c>: the camel stands, as if it had stood up long ago.</summary>
    internal void StandUpInstantly()
    {
        Pose = Pose.Standing;
        ResetPoseToFullStand();
        SynchronizeMetadata();
    }

    private void ResetPoseToFullStand() => LastPoseChangeTick = Math.Max(0, Level.LevelData.GameTime - StandUpTicks - 1);

    // Vanilla's makeSound: the voice pitch is drawn from the mob's random even when the camel is silent.
    private void PlayPoseSound(string kind)
    {
        var pitch = VoicePitch;
        PlaySound($"minecraft:entity.{SoundName}.{kind}", SoundVolume, pitch);
    }

    protected override bool UsesAi => true;

    // Vanilla's Camel.canPerformRearing: a camel never rears.
    protected internal override bool CanPerformRearing => false;
    protected override int MaximumPassengers => 2;

    private protected override VectorD PassengerAttachmentPoint(int index, Entity passenger, int passengerCount)
    {
        var front = index == 0;
        var forward = front ? 0.5f : -0.7f;
        if (passengerCount > 1 && passenger is Animal)
        {
            forward += 0.2f;
        }

        var baby = this.IsBaby;
        var attributeScale = this.AttributeScale;
        var scale = (baby ? 0.6f : 1f) * attributeScale;
        var height = this.IsRemoved ? 0.01f : this.PassengerSeatHeight(front, baby, attributeScale, scale);

        // Vec3.yRot by the camel's yaw, through vanilla's sine table at float precision.
        var angle = -this.Yaw * 0.017453292f;
        double seat = forward * scale;
        return new VectorD(seat * Mth.Sin(angle), height, seat * Mth.Cos(angle));
    }

    // Vanilla's camel seats follow the body as it sits or rises. Each seat reaches its bend at a different height.
    private float PassengerSeatHeight(bool front, bool baby, float attributeScale, float scale)
    {
        var poseChangeTick = this.LastPoseChangeTick;
        var sitting = poseChangeTick < 0;
        var poseHeight = PoseHeight(baby, sitting);
        var baseline = poseHeight * attributeScale - (baby ? 0.09375 : 0.375);
        var elapsed = Math.Max(0, this.Level.LevelData.GameTime + (sitting ? poseChangeTick : -poseChangeTick));
        var duration = sitting ? 40 : 52;
        var drop = 1.43f * scale;
        var bendRange = drop - 0.2f * scale;
        var bottom = drop - bendRange;
        var end = sitting ? bottom : 0;
        if (elapsed >= duration)
            return (float)(baseline + end);

        var (bendTick, bendFraction) = (sitting, front) switch
        {
            (true, true) => (28, 0.5f),
            (true, false) => (28, 0.1f),
            (false, true) => (24, 0.6f),
            (false, false) => (32, 0.35f)
        };
        var start = sitting ? drop : bottom - drop;
        var bend = drop - bendRange * bendFraction;
        if (!sitting)
        {
            bend = bottom - bend;
        }

        var height = elapsed < bendTick
            ? start + (float)elapsed / bendTick * (bend - start)
            : bend + (float)(elapsed - bendTick) / (duration - bendTick) * (end - bend);
        return (float)(baseline + height);
    }

    protected override string? GetEquipSound(EquipmentSlot slot, ItemStack item) =>
        slot == EquipmentSlot.Saddle ? "minecraft:entity.camel.saddle" : base.GetEquipSound(slot, item);

    // Both vanilla camel types use this impulse. The spear rider's charge speed is separate.
    protected virtual float DashSpeed => 22.2222f;
    protected override string? SoundName => "camel";
    protected override bool CanEat(ItemStack? item) => item is { Count: > 0, Holder.Id: ItemIds.Cactus };
    protected override int GetExperienceReward() => IsBaby ? 0 : Random.Next(1, 4);

    // Vanilla's camel has no goals: its brain (CamelAi) runs it, with its own move control, and its navigation floats.
    protected override void ConfigureAi(IAiBuilder ai)
    {
        MoveControl = new CamelMoveControl(this);
        NavigationBackend.CanFloat = true;
        Brain = CamelAi.CreateBrain(this);
    }

    private protected override void UpdateBrainActivity(MobBrain brain) => CamelAi.UpdateActivity(brain);

    // A summoned or naturally spawned camel finalizes from its level's random, as vanilla's finalizeSpawn does.
    protected override void FinalizeSpawn()
    {
        if (Level is AbstractLevel level)
            FinalizeCamelSpawnFromLevel(level.GrowthRandom);
        else
            ResetPoseToFullStand();
    }

    // A spawner's camel from bare spawn data finalizes from the random the spawner draws from.
    internal override SpawnCompanions FinalizeBareSpawn(AbstractLevel level, IRandomSource random)
    {
        FinalizeCamelSpawnFromLevel(random);
        return default;
    }

    /// <summary>
    /// Vanilla's <c>Camel.finalizeSpawn</c>, drawing from the level's random (<paramref name="random"/>): the camel has
    /// stood long enough to sit down, then <c>Mob</c>'s spawn draws. The first of a spawn group, which every camel
    /// Obsidian spawns is, draws nothing for <c>AgeableMob</c>'s baby chance.
    /// </summary>
    internal void FinalizeCamelSpawnFromLevel(IRandomSource random)
    {
        ResetPoseToFullStand();
        FinalizeMobSpawnFromLevel(random);
    }

    // Vanilla's CamelLookControl doesn't turn the head while someone steers the camel.
    private protected override void TickLook()
    {
        if (ControllingPassenger is null)
            base.TickLook();
    }

    // Vanilla's CamelBodyRotationControl: the body stays still while the camel sits or changes its pose.
    private protected override bool TurnsBody => !RefusesToMove;

    // Vanilla's Camel.travel: on the ground, a camel that refuses to move keeps only its vertical motion and input.
    protected override VectorD Travel()
    {
        if (!RefusesToMove || !MovementFlags.HasFlag(MovementFlags.OnGround))
            return base.Travel();

        Motion = new VectorD(0, Motion.Y, 0);
        var input = MoveControl.Acceleration;
        MoveControl.Acceleration = new VectorD(0, input.Y, 0);
        try
        {
            return base.Travel();
        }
        finally
        {
            MoveControl.Acceleration = input;
        }
    }

    // Vanilla's Camel.tick, after the rest of the mob's: a camel that refuses to move keeps its head within reach of
    // its body, and a sitting one in water stands up.
    public override async ValueTask TickAsync()
    {
        await base.TickAsync();
        if (IsRemoved || !Alive || !UsesAi)
            return;

        if (RefusesToMove)
            ClampHeadToBody();
        if (IsSitting && InWater)
            StandUpInstantly();
    }

    // Mob.clampHeadRotationToBody.
    private void ClampHeadToBody()
    {
        var maximum = (float)MaxHeadYawOffset;
        var head = LookControl.HeadYaw;
        var offset = LookControl.WrapDegrees(LookControl.BodyYaw - head);
        var clamped = Math.Clamp(LookControl.WrapDegrees(LookControl.BodyYaw - head), -maximum, maximum);
        LookControl.HeadYaw = head + offset - clamped;
    }

    // Vanilla's Camel.canMate: two camels that can both parent, neither riding nor ridden, tamed, adult, at full
    // health and in love.
    internal override bool CanMateWith(Animal mate) =>
        !ReferenceEquals(this, mate) && mate is Camel camel && CanParent && camel.CanParent;

    private bool CanParent => Passengers.Count == 0 && Vehicle is null && HorseMask.HasFlag(HorseMask.Tamed) && !IsBaby
        && Health >= GetAttributeValue("minecraft:generic.max_health") && LoveTicks > 0;

    // Vanilla's Camel.getBreedOffspring and Animal.spawnChildFromBreeding: a new baby camel at its parent, facing
    // yaw and pitch zero, without a spawn finalization (so it keeps its first pose change tick, 0) or a bred flag.
    protected override IEntity CreateOffspring(Animal mate)
    {
        var child = (Camel)EntitySpawner.Create(EntityType.Camel, Level);
        child.EntityId = Server.GetNextEntityId();
        child.Position = Position;
        child.IsBaby = true;
        child.InitializeAi(false);
        return Level.SpawnEntity(child);
    }

    // The raw attachment stays at the top of the posed dimensions. Riding applies its own seat animation.
    private protected override VectorD ShearedEquipmentOffset =>
        new(0, PoseHeight(IsBaby, IsSitting) * AttributeScale, 0);

    private static float PoseHeight(bool baby, bool sitting) => (baby, sitting) switch
    {
        (true, true) => 0.425f,
        (true, false) => 1.4f,
        (false, true) => 2.375f - 1.43f,
        (false, false) => 2.375f
    };

    internal override async ValueTask<bool> FeedAsync(IPlayer player, InteractionHand hand, bool secondaryAction)
    {
        if (!Alive || IsRemoved || player.Health <= 0 || player.Level != Level || player.GameMode == GameMode.Spectator ||
            !IsInRange(player, 4) || !CanSee(player))
        {
            return false;
        }

        var item = hand == InteractionHand.OffHand ? player.GetOffHandItem() : player.GetHeldItem();
        // An adult's secondary click takes the inventory branch before its held item is used.
        if (secondaryAction && !IsBaby)
            return true;

        if (CanEat(item))
        {
            if (Health >= GetAttributeValue("minecraft:generic.max_health") && !IsBaby && (Age != 0 || LoveTicks > 0))
                return false;
            Health = Math.Min(GetAttributeValue("minecraft:generic.max_health"), Health + 2);
            if (CanAgeUp)
            {
                Grow(200);
            }
            else if (Age == 0 && LoveTicks == 0)
            {
                LoveTicks = 600;
                SendEntityEvent(18);
            }
            await ConsumeInteractionItemAsync(player, hand);
            SynchronizeMetadata();
            return true;
        }
        if (IsBaby)
            return false;
        if (!HasSaddle && item is { Count: > 0, Holder.Id: ItemIds.Saddle })
        {
            HasSaddle = true;
            await ConsumeInteractionItemAsync(player, hand);
            return true;
        }

        // Like vanilla's, the camel gives the held item its use before the player mounts.
        if (await Obsidian.Plugins.ItemBehaviors.UseOnEntityAsync(player, hand, this))
            return true;

        // A camel ridden while it sits stays sitting until its rider walks it on.
        return Mount(player);
    }

    public bool RequestJump(IPlayer player, int charge)
    {
        if (!ReferenceEquals(Rider, player) || !HasSaddle || IsSitting || DashCooldown > 0 ||
            !MovementFlags.HasFlag(MovementFlags.OnGround) || InWater || InLava || MobBitMask.HasFlag(MobBitmask.NoAi))
        {
            return false;
        }

        return Interlocked.CompareExchange(ref pendingDashCharge, Math.Clamp(charge, 0, 100), -1) == -1;
    }

    protected override async ValueTask TickMobAsync()
    {
        await base.TickMobAsync();
        if (DashCooldown > 0 && --DashCooldown == 0)
            PlayMobSound("dash_ready");
        if (Dashing && ++dashTicks >= 5 && (MovementFlags.HasFlag(MovementFlags.OnGround) || InWater || InLava || dashTicks >= 12))
        {
            Dashing = false;
            SynchronizeMetadata();
        }
    }

    // Vanilla's Camel.actuallyHurt: a hurt camel stands up at once.
    protected override ValueTask OnHurtAsync(IEntity source)
    {
        StandUpInstantly();
        return default;
    }

    // Camel controls replace the horse's taming and vertical jump behavior. AbstractHorse.tickRidden with the camel's
    // getRiddenRotation, getRiddenInput and canJump: the camel faces where its rider looks, head and body too, walks by
    // the rider's keys and dashes, unless it refuses to move, when it keeps its rotation (head and body set to it),
    // takes no input and can't dash. Then Camel.tickRidden: a rider walking a camel that has sat down stands it up.
    private protected override void TickRider()
    {
        var charge = Interlocked.Exchange(ref pendingDashCharge, -1);
        if (Rider == null || !HasSaddle || MobBitMask.HasFlag(MobBitmask.NoAi))
            return;

        var refusing = RefusesToMove;
        if (!refusing)
        {
            Yaw = Rider.Yaw;
            Pitch = Rider.Pitch * 0.5f;
        }

        LookControl.SnapHeadYaw(Yaw);
        var input = Rider.Input;
        var forward = (input.HasFlag(PlayerInput.Forward) ? 1f : 0) - (input.HasFlag(PlayerInput.Backward) ? 1f : 0);
        var sideways = (input.HasFlag(PlayerInput.Left) ? 0.5f : 0) - (input.HasFlag(PlayerInput.Right) ? 0.5f : 0);
        var speed = MovementSpeed + (input.HasFlag(PlayerInput.Sprint) ? 0.1f : 0);
        if (refusing)
            MoveControl.Ride(speed, 0, 0);
        else
            MoveControl.Ride(speed, forward < 0 ? forward * 0.25f : forward, sideways);

        if (!refusing)
            Dash(charge);

        if (forward > 0 && IsSitting && !InPoseTransition)
            StandUp();
    }

    // The rider's charged jump, as a dash along the camel's facing.
    private void Dash(int charge)
    {
        if (charge < 0 || DashCooldown > 0 || !MovementFlags.HasFlag(MovementFlags.OnGround) || InWater || InLava)
            return;

        var strength = charge >= 90 ? 1 : 0.4f + 0.4f * charge / 90;
        var yaw = Yaw * MathF.PI / 180;
        Motion += new VectorD(-MathF.Sin(yaw) * DashSpeed * MovementSpeed * strength,
            1.4285f * JumpPower * strength, MathF.Cos(yaw) * DashSpeed * MovementSpeed * strength);
        DashCooldown = DashCooldownTicks;
        dashTicks = 0;
        Dashing = true;
        PlayMobSound("dash");
        SynchronizeMetadata();
    }

    public override void Write(INetStreamWriter writer)
    {
        base.Write(writer);
        writer.WriteEntityMetadataType(HorseMetadataCount, EntityMetadataType.Boolean);
        writer.WriteBoolean(Dashing);
        writer.WriteEntityMetadataType(HorseMetadataCount + 1, EntityMetadataType.VarLong);
        writer.WriteVarLong(LastPoseChangeTick);
    }
}
