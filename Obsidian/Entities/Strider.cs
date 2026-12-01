using Obsidian.API.Inventory;
using Obsidian.Entities.AI;
using Obsidian.Nbt;
using Obsidian.Nbt.Interfaces;
using Obsidian.WorldData;

namespace Obsidian.Entities;

[MinecraftEntity("minecraft:strider")]
public sealed partial class Strider : FarmAnimal, IItemSteerable
{
    private static readonly EntityAttributeModifier ColdSpeed = new("minecraft:suffocating", -0.34f, AttributeOperation.MulBase);

    // Vanilla's Strider.getAmbientSound: none while it panics or is tempted.
    protected internal override string? AmbientSound =>
        ActionGoals.Entries.Any(entry => entry.Running && entry.Goal is PanicGoal or TemptGoal) ? null : base.AmbientSound;

    internal override float GetWalkTargetValue(Vector position)
    {
        if (Terrain.GetBlock(position) is IBlock block && WorldData.Fluids.FluidState.Of(block).IsLava)
            return 10;
        return InLava ? float.NegativeInfinity : 0;
    }

    private bool cold;
    private int boostTicks;
    private int boostDuration;
    // Vanilla Strider's constructor: it walks lava and fire freely and never enters water.
    public Strider()
    {
        Type = EntityType.Strider;
        SetPathfindingMalus(PathType.WATER, -1f);
        SetPathfindingMalus(PathType.LAVA, 0f);
        SetPathfindingMalus(PathType.FIRE_IN_NEIGHBOR, 0f);
        SetPathfindingMalus(PathType.FIRE, 0f);
    }

    // Vanilla's Strider.shouldPassengersInheritMalus: a mob riding and steering a strider paths with its malus.
    private protected override bool PassengersInheritMalus => true;

    // On the server an adult's seat is at the top. Vanilla gives babies a separate attachment.
    private protected override VectorD PassengerAttachmentPoint(int index, Entity passenger, int passengerCount) =>
        new(0, this.IsBaby ? 0.65625 * this.AttributeScale : this.Dimension.Height, 0);

    // Vanilla's Strider.canStandOnFluid: lava.
    internal override bool CanStandOnLava => true;
    protected override bool UsesFloatGoal => false;
    protected override bool WaterSensitive => true;
    protected override string? SoundName => "strider";
    protected override bool CanEat(ItemStack? item) => item is { Count: > 0, Holder.Id: ItemIds.WarpedFungus };

    protected override VectorD Travel()
    {
        var gravity = NoGravity;
        if (InLava)
        {
            NoGravity = true;
            var above = Terrain.GetBlock((Vector)(Position + new VectorD(0, 0.6, 0)).Floor())?.RegistryId
                == BlockIds.Lava;
            if (above)
            {
                Motion = new VectorD(Motion.X, Math.Max(Motion.Y, 0.1), Motion.Z);
            }
            else
            {
                Motion = new VectorD(Motion.X, Math.Max(0, Motion.Y), Motion.Z);
                MovementFlags |= MovementFlags.OnGround;
        }
    }
        var position = base.Travel();
        NoGravity = gravity;
        return position;
    }

    protected override async ValueTask TickMobAsync()
    {
        if (AiEnabled)
        {
            RefreshColdSpeed();
        }

        await base.TickMobAsync();

        if (boostDuration > 0 && ++boostTicks > boostDuration)
        {
            boostTicks = boostDuration = 0;
            SynchronizeMetadata();
        }
        if (InLava && Rider == null && !MobBitMask.HasFlag(MobBitmask.NoAi))
        {
            var player = Level.GetPlayersInRange(Position, 10).FirstOrDefault(player => CanEat(player.GetHeldItem()) || CanEat(player.GetOffHandItem()));
            if (player != null)
                MoveControl.MoveTo(player.Position, 1.4);
        }
    }

    private void RefreshColdSpeed()
    {
        var feet = Terrain.GetBlock((Vector)Position.Floor());
        var below = MovementFlags.HasFlag(MovementFlags.OnGround) && Level is IContactLevel level
            ? EntityContactPass.SupportAt(level, this, Position)?.Item2
            : Terrain.GetBlock((Vector)(Position - new VectorD(0, 0.2f, 0)).Floor());
        var nowCold = !InLava && !IsWarmBlock(feet) && !IsWarmBlock(below) && Vehicle is not Strider { cold: false };
        var changed = cold != nowCold;
        cold = nowCold;
        UpdateColdSpeed(cold);
        if (changed)
        {
            SynchronizeMetadata();
        }
    }

    private static bool IsWarmBlock(IBlock? block) =>
        block is not null && TagsRegistry.Block.StriderWarmBlocks.Entries.Contains(block.RegistryId);

    private void UpdateColdSpeed(bool isCold)
    {
        if (isCold)
        {
            SetModifier(MovementSpeedAttributeKey, ColdSpeed);
        }
        else
        {
            RemoveModifier(MovementSpeedAttributeKey, ColdSpeed.Id);
        }
    }

    protected override string? GetEquipSound(EquipmentSlot slot, ItemStack item) =>
        slot == EquipmentSlot.Saddle ? "minecraft:entity.strider.saddle" : base.GetEquipSound(slot, item);

    internal override ValueTask<bool> InteractWithSecondaryUseAsync(
        IPlayer player, InteractionHand hand, bool secondaryAction) =>
        FeedInteractionAsync(player, hand, secondaryAction);

    internal override ValueTask<bool> FeedAsync(IPlayer player, InteractionHand hand) =>
        FeedAsync(player, hand, player.Sneaking);

    internal override async ValueTask<bool> FeedAsync(IPlayer player, InteractionHand hand, bool secondaryAction)
    {
        if (!Alive
            || IsRemoved
            || player.Level != Level
            || player.GameMode == GameMode.Spectator
            || !IsInRange(player, 4)
            || !CanSee(player))
        {
            return false;
        }

        var item = hand == InteractionHand.OffHand ? player.GetOffHandItem() : player.GetHeldItem();
        if (CanEat(item))
            return await base.FeedAsync(player, hand);
        if (IsBaby)
            return false;
        if (item is { Count: > 0, Holder.Id: ItemIds.Saddle } && GetEquipment(EquipmentSlot.Saddle).IsAir)
        {
            SetEquipment(EquipmentSlot.Saddle, new ItemStack(item));
            await ConsumeInteractionItemAsync(player, hand);
        }
        else if (!secondaryAction
            && !GetEquipment(EquipmentSlot.Saddle).IsAir
            && Mount(player))
        {
            // Like vanilla's, its goals keep running while it's ridden; a rider steering it with a warped fungus on a
            // stick replaces its travel.
        }
        else
        {
            return false;
        }

        return true;
    }

    public Item SteeringItem => ItemsRegistry.WarpedFungusOnAStick;

    // Vanilla's wear for a boost with the item, which decides how many boosts it lasts.
    public int BoostItemDamage => 1;

    public bool Boost(IPlayer player)
    {
        if (!ReferenceEquals(Rider, player) || boostDuration > 0)
            return false;
        boostDuration = Random.Next(140, 981);
        boostTicks = 0;
        SynchronizeMetadata();
        return true;
    }

    // Like vanilla's Strider.getControllingPassenger: a player holding a warped fungus on a stick, saddled.
    private protected override IPlayer? SteeringPlayer =>
        !GetEquipment(EquipmentSlot.Saddle).IsAir
        && Rider is { } rider
        && (rider.GetHeldItem()?.Is(ItemsRegistry.WarpedFungusOnAStick) == true
            || rider.GetOffHandItem()?.Is(ItemsRegistry.WarpedFungusOnAStick) == true)
            ? rider
            : null;

    protected override void TickRidden()
    {
        base.TickRidden();
        if (Rider == null)
            return;
        if (Rider.GetHeldItem()?.Is(ItemsRegistry.WarpedFungusOnAStick) != true
            && Rider.GetOffHandItem()?.Is(ItemsRegistry.WarpedFungusOnAStick) != true)
        {
            return;
        }

        Yaw = Rider.Yaw;
        LookControl.SnapHeadYaw(Yaw);
        var boost = boostDuration > 0 ? 1 + 1.15f * MathF.Sin((float)boostTicks / boostDuration * MathF.PI) : 1;
        var riddenFactor = cold ? 0.35f : 0.55f;
        MoveControl.Ride((float)(ControlSpeed * riddenFactor * boost));
    }

    protected override ValueTask OnDeathAsync(IEntity source)
    {
        if (!IsBaby)
            DropItem(ItemsRegistry.String, Random.Next(2, 6));

        if (!GetEquipment(EquipmentSlot.Saddle).IsAir)
            DropItem(GetEquipment(EquipmentSlot.Saddle));

        return default;
    }

    public override void Write(INetStreamWriter writer)
    {
        base.Write(writer);
        writer.WriteEntityMetadataType(AgeableMetadataCount, EntityMetadataType.VarInt);
        writer.WriteVarInt(boostDuration);
        writer.WriteEntityMetadataType(AgeableMetadataCount + 1, EntityMetadataType.Boolean);
        writer.WriteBoolean(cold);
    }

    protected override void WriteAdditionalSave(INbtWriter writer)
    {
        writer.WriteBool("Suffocating", cold);
        writer.WriteInt("ObsidianBoostTicks", boostTicks);
        writer.WriteInt("ObsidianBoostDuration", boostDuration);
    }

    protected override void ReadAdditionalSave(NbtCompound tag)
    {
        cold = tag.TryGetBool("Suffocating", out var saved) && saved;
        if (cold)
        {
            SetModifier(MovementSpeedAttributeKey, ColdSpeed);
        }

        boostDuration = tag.TryGetNumber<int>("ObsidianBoostDuration", out var duration) ? Math.Clamp(duration, 0, 980) : 0;
        boostTicks = tag.TryGetNumber<int>("ObsidianBoostTicks", out var ticks) ? Math.Clamp(ticks, 0, boostDuration) : 0;
    }
}
