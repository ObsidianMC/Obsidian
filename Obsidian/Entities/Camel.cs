using Obsidian.API.AI;
using Obsidian.API.Inventory;
using Obsidian.Entities.AI;
using System.Threading;

namespace Obsidian.Entities;

[MinecraftEntity("minecraft:camel")]
public partial class Camel : AbstractHorse, IRideableJumping
{
    // Vanilla's Camel.getMaxHeadYRot, the camel husk's too.
    internal override int MaxHeadYawOffset => 30;

    internal const int DashCooldownTicks = 55;
    private int pendingDashCharge = -1;
    private int dashTicks;
    internal int DashCooldown { get; set; }
    internal long LastPoseChangeTick { get; set; }
    public bool IsSitting => LastPoseChangeTick < 0;
    public bool Dashing { get; private set; }

    public Camel()
    {
        Type = EntityType.Camel;
        HorseMask = HorseMask.Tamed;
    }

    protected override bool UsesAi => true;
    protected override int MaximumPassengers => 2;
    private protected override VectorD PassengerAttachmentPoint(int index)
    {
        var yaw = Yaw * MathF.PI / 180;
        var offset = (index == 0 ? 0.5f : -0.7f) * this.AttributeScale;
        return new VectorD(
            -MathF.Sin(yaw) * offset,
            Dimension.Height - (IsSitting ? 1.43f * this.AttributeScale : 0),
            MathF.Cos(yaw) * offset);
    }
    protected virtual float DashSpeed => 22.2222f;
    protected override string? SoundName => "camel";
    protected override bool CanEat(ItemStack? item) => item is { Count: > 0, Holder.Id: ItemIds.Cactus };
    protected override int GetExperienceReward() => IsBaby ? 0 : Random.Next(1, 4);

    protected override void ConfigureAi(IAiBuilder ai)
    {
        ai.Goals.Add(0, "minecraft:float", new FloatGoal(this));
        ai.Goals.Add(1, "minecraft:panic", new PanicGoal(this, 1.2));
        ai.Goals.Add(2, "minecraft:breed", new BreedGoal(this));
        ai.Goals.Add(3, "minecraft:tempt", new TemptGoal(this, CanEat, 1.25));
        ai.Goals.Add(4, "minecraft:follow_parent", new FollowParentGoal(this));
        ai.Goals.Add(5, "minecraft:camel_sit", new CamelSitGoal(this));
        ai.Goals.Add(6, "minecraft:random_stroll", new RandomStrollGoal(this, 1));
        ai.Goals.Add(7, "minecraft:look_at_player", new LookAtPlayerGoal(this, 6));
        ai.Goals.Add(8, "minecraft:random_look_around", new RandomLookAroundGoal(this));
    }

    internal void SetSitting(bool sitting)
    {
        if (IsSitting == sitting || sitting && (HasRider || IsBaby || InWater || InLava))
            return;
        var time = Math.Max(1, Level.LevelData.GameTime);
        LastPoseChangeTick = sitting ? -time : time;
        Pose = sitting ? Pose.Sitting : Pose.Standing;
        if (sitting)
            (Navigator as Navigator)?.Stop();
        SynchronizeMetadata();
    }

    internal override async ValueTask<bool> FeedAsync(IPlayer player, InteractionHand hand)
    {
        if (!Alive || IsRemoved || player.Health <= 0 || player.Level != Level || player.GameMode == GameMode.Spectator ||
            !IsInRange(player, 4) || !CanSee(player))
        {
            return false;
        }

        var item = hand == InteractionHand.OffHand ? player.GetOffHandItem() : player.GetHeldItem();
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

        // An adult camel takes a sneaking player's interaction, as vanilla's does to open its inventory.
        if (player.Sneaking)
        {
            if (item == null || item.IsAir)
                SetSitting(!IsSitting);
            return true;
        }

        // Like vanilla's, the camel gives the held item its use before the player mounts.
        if (await Obsidian.Plugins.ItemBehaviors.UseOnEntityAsync(player, hand, this))
            return true;

        if (Mount(player))
        {
            GoalController?.Pause();
            SetSitting(false);
            return true;
        }

        return false;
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

    protected override ValueTask OnHurtAsync(IEntity source)
    {
        SetSitting(false);
        return default;
    }

    protected override void TickRidden()
    {
        // Camel controls replace the horse's taming and vertical jump behavior.
        DropInvalidPassengers();
        var charge = Interlocked.Exchange(ref pendingDashCharge, -1);
        if (Rider == null)
        {
            if (GoalController is GoalSelector { IsPaused: true } goals)
                goals.Resume();
            if (IsSitting)
            {
                MoveControl.Stop();
                Motion = new VectorD(0, Motion.Y, 0);
            }
            return;
        }
        if (!HasSaddle || MobBitMask.HasFlag(MobBitmask.NoAi))
            return;
        SetSitting(false);
        Yaw = Rider.Yaw;
        Pitch = Rider.Pitch * 0.5f;
        var input = Rider.Input;
        var forward = (input.HasFlag(PlayerInput.Forward) ? 1f : 0) - (input.HasFlag(PlayerInput.Backward) ? 1f : 0);
        var sideways = (input.HasFlag(PlayerInput.Left) ? 0.5f : 0) - (input.HasFlag(PlayerInput.Right) ? 0.5f : 0);
        MoveControl.Ride(MovementSpeed + (input.HasFlag(PlayerInput.Sprint) ? 0.1f : 0),
            forward < 0 ? forward * 0.25f : forward, sideways);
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

internal sealed class CamelSitGoal(Camel camel) : Goal
{
    private long endTick;
    public override GoalControls Controls => GoalControls.Move | GoalControls.Look | GoalControls.Jump;
    public override bool CanStart() => !camel.HasRider && !camel.IsBaby && !camel.InWater && !camel.InLava &&
        camel.MovementFlags.HasFlag(MovementFlags.OnGround) && camel.AiTick - camel.LastHurtTick > 100 &&
        (camel.IsSitting || camel.Random.Next(500) == 0);
    public override bool CanContinue() => camel.IsSitting && !camel.HasRider && !camel.InWater && !camel.InLava && camel.AiTick < endTick;
    public override ValueTask StartAsync()
    {
        endTick = camel.AiTick + camel.Random.Next(200, 601);
        camel.SetSitting(true);
        return default;
    }
    public override void Stop() => camel.SetSitting(false);
}
