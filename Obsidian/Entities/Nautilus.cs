using Obsidian.API.AI;
using Obsidian.API.Inventory;
using Obsidian.Entities.AI;
using Obsidian.Nbt;
using Obsidian.Nbt.Interfaces;
using Obsidian.WorldData;
using Obsidian.WorldData.Fluids;
using System.Threading;

namespace Obsidian.Entities;

[MinecraftEntity("minecraft:nautilus")]
public partial class Nautilus : FarmAnimal, IRideableJumping
{
    internal override float GetWalkTargetValue(Vector position) =>
        0;

    protected const byte NautilusMetadataCount = AgeableMetadataCount + 3;

    public Guid Owner { get; private set; }
    private int dashCooldown;
    private int dashTicks;
    private int pendingDashCharge = -1;
    private bool eyesInWater;
    private bool underwaterForEquipment;
    public Nautilus()
    {
        Type = EntityType.Nautilus;
        SetPathfindingMalus(AI.PathType.WATER, 0);
    }
    internal override bool SwimmingNavigation => true;
    protected override bool UsesFloatGoal => false;
    protected override string? SoundName => "nautilus";
    protected override bool CanEat(ItemStack? item) => item is { Count: > 0 } && TagsRegistry.Item.NautilusFood.Entries.Contains(item.Holder.Id);
    protected override VectorD Travel() => VolumeMovement.Travel(this, InWater);

    protected override string? GetEquipSound(EquipmentSlot slot, ItemStack item)
    {
        if (slot != EquipmentSlot.Saddle)
            return base.GetEquipSound(slot, item);

        return underwaterForEquipment
            ? "minecraft:item.nautilus_saddle_underwater_equip"
            : "minecraft:item.nautilus_saddle_equip";
    }

    private bool EyesInWater()
    {
        var eye = EyePosition;
        var position = (Vector)eye.Floor();
        if (Terrain.GetBlock(position) is not IBlock block)
            return false;

        var water = FluidState.Of(block);
        if (!water.IsWater)
            return false;

        var above = position + Vector.Up;
        var waterAbove = Terrain.GetBlock(above) is IBlock upper && FluidState.Of(upper).IsWater;
        var ceiling = water.IsSource && Level is AbstractLevel level && level.IsFaceSturdy(above, BlockFace.Down);
        var height = waterAbove || ceiling ? 1 : water.OwnHeight;
        return eye.Y <= position.Y + height;
    }

    // Both nautilus types share the adult attachment. Vanilla specifies the baby's after shrinking its dimensions.
    private protected override VectorD PassengerAttachmentPoint(int index, Entity passenger, int passengerCount) =>
        new(0, (this.IsBaby ? 0.5f : 1.1375f) * (double)this.AttributeScale, 0);

    protected override ValueTask TickAirSupplyAsync()
    {
        Air = 300;
        return default;
    }

    protected override void ConfigureAi(IAiBuilder ai)
    {
        base.ConfigureAi(ai);
        ai.Goals.Add(5, "minecraft:nautilus_follow_owner", new NautilusFollowOwnerGoal(this));
    }

    protected override async ValueTask TickMobAsync()
    {
        // Vanilla's Entity.isUnderWater uses last tick's eyes and this tick's body water contact.
        var inWater = InWater;
        underwaterForEquipment = eyesInWater && inWater;
        eyesInWater = inWater && EyesInWater();

        await base.TickMobAsync();
        if (dashCooldown > 0 && --dashCooldown == 0)
            PlayMobSound("dash_ready");
        if (dashTicks > 0 && --dashTicks == 0)
            SynchronizeMetadata();
        if (!InWater && AiTick % 20 == 0)
            await DamageEnvironmentAsync(1);
        if (Rider != null && InWater && AiTick % 20 == 0)
            Rider.AddPotionEffect((int)PotionEffect.BreathOfTheNautilus - 1, 200, 0, EntityEffectFlags.ShowIcon);
    }

    internal override void BeginPlayerInteraction(IPlayer player)
    {
        if (player.GameMode != GameMode.Spectator)
            PersistenceRequired = true;
    }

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

        if (Owner != Guid.Empty && !IsBaby && secondaryAction)
            return true;

        var held = hand == InteractionHand.OffHand ? player.GetOffHandItem() : player.GetHeldItem();
        if (CanEat(held))
        {
            if (Owner == Guid.Empty && !IsBaby)
            {
                await ConsumeInteractionItemAsync(player, hand);
                if (Random.Next(3) == 0)
                {
                    Owner = player.Uuid;
                    PersistenceRequired = true;
                    SendEntityEvent(7);
                    SynchronizeMetadata();
                }
                else
                {
                    SendEntityEvent(6);
                }
            }
            else if (Health < GetAttributeValue("minecraft:generic.max_health"))
            {
                Health = Math.Min(GetAttributeValue("minecraft:generic.max_health"), Health + 2);
                await ConsumeInteractionItemAsync(player, hand);
            }
            else if (Type == EntityType.Nautilus)
            {
                return await base.FeedAsync(player, hand);
            }
            else
            {
                return false;
            }

            return true;
        }

        // Like vanilla's, an adult nautilus gives the held item its use before the player equips or mounts it.
        if (!IsBaby && await Obsidian.Plugins.ItemBehaviors.UseOnEntityAsync(player, hand, this))
            return true;

        if (Owner == Guid.Empty || IsBaby)
            return false;
        if (held is { Count: > 0, Holder.Id: ItemIds.Saddle } && GetEquipment(EquipmentSlot.Saddle).IsAir)
        {
            SetEquipment(EquipmentSlot.Saddle, new ItemStack(held));
            await ConsumeInteractionItemAsync(player, hand);
        }
        else if (held is { Count: > 0 } && held.Holder.UnlocalizedName.EndsWith("_nautilus_armor", StringComparison.Ordinal))
        {
            if (!GetEquipment(EquipmentSlot.Body).IsAir)
                DropItem(GetEquipment(EquipmentSlot.Body));
            SetEquipment(EquipmentSlot.Body, new ItemStack(held));
            await ConsumeInteractionItemAsync(player, hand);
        }
        else if (!secondaryAction
            && !GetEquipment(EquipmentSlot.Saddle).IsAir
            && Mount(player))
        {
            // Like vanilla's, its AI keeps running while it's ridden; a saddled rider steering it replaces its travel.
        }
        else
        {
            return false;
        }

        return true;
    }

    // Like vanilla's AbstractNautilus.getControllingPassenger: a player on a saddled nautilus.
    private protected override IPlayer? SteeringPlayer => !GetEquipment(EquipmentSlot.Saddle).IsAir ? Rider : null;

    protected override void TickRidden()
    {
        base.TickRidden();
        var charge = Interlocked.Exchange(ref pendingDashCharge, -1);
        if (Rider == null)
            return;
        if (MobBitMask.HasFlag(MobBitmask.NoAi))
            return;
        Yaw = Rider.Yaw;
        LookControl.SnapHeadYaw(Yaw);
        Pitch = Rider.Pitch;
        var forward = (Rider.Input.HasFlag(PlayerInput.Forward) ? 1 : 0) - (Rider.Input.HasFlag(PlayerInput.Backward) ? 1 : 0);
        if (InWater)
            MoveControl.Acceleration = (VectorD)Rider.GetLookDirection() * (forward * 0.025);
        else
            MoveControl.Ride(MovementSpeed, forward);
        if (charge >= 0 && dashCooldown == 0)
        {
            var strength = charge >= 90 ? 1 : 0.4f + 0.4f * charge / 90;
            Motion += (VectorD)Rider.GetLookDirection() * ((InWater ? 1.2 : 0.5) * strength);
            dashCooldown = 40;
            dashTicks = 10;
            SynchronizeMetadata();
            PlayMobSound("dash");
        }
    }

    public bool RequestJump(IPlayer player, int charge) => ReferenceEquals(Rider, player) && !IsBaby &&
        !GetEquipment(EquipmentSlot.Saddle).IsAir && dashCooldown == 0 && !MobBitMask.HasFlag(MobBitmask.NoAi) &&
        Interlocked.CompareExchange(ref pendingDashCharge, Math.Clamp(charge, 0, 100), -1) == -1;

    protected override ValueTask OnDeathAsync(IEntity source)
    {
        foreach (var slot in new[] { EquipmentSlot.Body, EquipmentSlot.Saddle })
        {
            if (!GetEquipment(slot).IsAir)
                DropItem(GetEquipment(slot));
        }

        return default;
    }

    public override void Write(INetStreamWriter writer)
    {
        base.Write(writer);
        writer.WriteEntityMetadataType(AgeableMetadataCount, EntityMetadataType.Byte);
        writer.WriteByte((byte)(Owner != Guid.Empty ? 4 : 0));
        writer.WriteEntityMetadataType(AgeableMetadataCount + 1, EntityMetadataType.OptionalLivingEntityReference);
        writer.WriteOptional(Owner != Guid.Empty ? (Guid?)Owner : null);
        writer.WriteEntityMetadataType(AgeableMetadataCount + 2, EntityMetadataType.Boolean);
        writer.WriteBoolean(dashTicks > 0);
    }

    protected override void WriteAdditionalSave(INbtWriter writer)
    {
        if (Owner != Guid.Empty)
            writer.WriteArray("Owner", EntityNbt.UuidToInts(Owner));
        writer.WriteInt("ObsidianDashCooldown", dashCooldown);
    }

    protected override void ReadAdditionalSave(NbtCompound tag)
    {
        if (tag.TryGetTag<NbtArray<int>>("Owner", out var owner) && owner.Count == 4)
            Owner = EntityNbt.UuidFromInts(owner.GetArray());
        dashCooldown = Math.Clamp(tag.TryGetNumber<int>("ObsidianDashCooldown", out var cooldown) ? cooldown : 0, 0, 40);
    }
}

internal sealed class NautilusFollowOwnerGoal(Nautilus nautilus) : NavigationGoal(nautilus, 1)
{
    private IPlayer? owner;

    public override bool CanStart()
    {
        owner = nautilus.Owner == Guid.Empty ? null : nautilus.Level.GetPlayersInRange(nautilus.Position, 32).FirstOrDefault(player => player.Uuid == nautilus.Owner);
        return owner != null && !nautilus.IsInRange(owner, 8);
    }

    public override bool CanContinue() => owner != null && owner.Level == nautilus.Level && !nautilus.IsInRange(owner, 3);

    public override ValueTask TickAsync()
    {
        if (owner != null)
            MoveTo(owner);
        return default;
}

    public override void Stop()
    {
        base.Stop();
        owner = null;
    }
}
