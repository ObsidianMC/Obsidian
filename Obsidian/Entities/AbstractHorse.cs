using Obsidian.API.AI;
using Obsidian.Net;

using Obsidian.API.Inventory;
using Obsidian.Entities.AI;
using Obsidian.Net.Packets.Play.Clientbound;

namespace Obsidian.Entities;

public class AbstractHorse : Animal, IRideable
{
    protected const byte HorseMetadataCount = AgeableMetadataCount + 1;

    public HorseMask HorseMask { get; set; }

    public Guid Owner { get; set; }
    internal int Temper { get; set; }
    internal bool HasRider => Rider != null;
    protected virtual bool CanBreedHorse => false;
    protected virtual int MaximumTemper => 100;
    protected virtual bool SupportsSaddle => true;

    protected virtual bool IsBreedingFood(Item food) =>
        food.Id is ItemIds.GoldenCarrot or ItemIds.GoldenApple;

    internal override bool CanMateWith(Animal mate) => HorseMask.HasFlag(HorseMask.Tamed) &&
        Health >= GetAttributeValue("minecraft:generic.max_health") && mate is AbstractHorse other &&
        other.HorseMask.HasFlag(HorseMask.Tamed) && other.Health >= other.GetAttributeValue("minecraft:generic.max_health") &&
        (base.CanMateWith(mate) || !ReferenceEquals(this, mate) && mate.CanBreed &&
            (Type == EntityType.Horse && mate.Type == EntityType.Donkey || Type == EntityType.Donkey && mate.Type == EntityType.Horse));

    protected override IEntity CreateOffspring(Animal mate)
    {
        var type = Type != mate.Type && (Type is EntityType.Horse or EntityType.Donkey) ? EntityType.Mule : Type!.Value;
        var child = (AbstractHorse)Level.GetNewEntitySpawner().WithEntityType(type).AtPosition(Position).AsBaby().Spawn();
        HorseMask |= HorseMask.HasBred;
        ((AbstractHorse)mate).HorseMask |= HorseMask.HasBred;
        SynchronizeMetadata();
        ((AbstractHorse)mate).SynchronizeMetadata();
        return child;
    }

    protected override string? SoundName => Type == EntityType.ZombieHorse ? "zombie_horse" : "horse";

    // Vanilla's AbstractHorse.getAmbientSoundInterval and getSoundVolume.
    protected internal override int AmbientSoundInterval => 400;

    protected internal override float SoundVolume => 0.8f;
    internal override float JumpPower => GetAttributeValue("minecraft:horse.jump_strength");

    protected override void ConfigureAi(IAiBuilder ai)
    {
        ai.Goals.Add(0, "minecraft:float", new FloatGoal(this));
        ai.Goals.Add(1, "minecraft:panic", new PanicGoal(this, 1.2f));
        if (CanBreedHorse)
        {
            ai.Goals.Add(2, "minecraft:breed", new BreedGoal(this));
            ai.Goals.Add(3, "minecraft:follow_parent", new FollowParentGoal(this));
            ai.Goals.Add(5, "minecraft:horse_graze", new HorseGrazeGoal(this));
        }
        ai.Goals.Add(6, "minecraft:water_avoiding_random_stroll", new WaterAvoidingRandomStrollGoal(this, 0.7f));
        ai.Goals.Add(7, "minecraft:look_at_player", new LookAtPlayerGoal(this, 6));
        ai.Goals.Add(8, "minecraft:random_look_around", new RandomLookAroundGoal(this));
    }

    protected override bool CanEat(ItemStack? item) => CanBreedHorse && item is { Count: > 0 } &&
        item.Holder.Id is ItemIds.Wheat
            or ItemIds.Sugar
            or ItemIds.Apple
            or ItemIds.HayBlock
            or ItemIds.GoldenCarrot
            or ItemIds.GoldenApple;

    internal override async ValueTask<bool> FeedAsync(IPlayer player, InteractionHand hand)
    {
        if (!HasAi || !Alive || IsRemoved || player.Health <= 0 || player.Level != Level ||
            player.GameMode == GameMode.Spectator || !IsInRange(player, 4) || !CanSee(player))
        {
            return false;
        }

        var slot = hand == InteractionHand.OffHand ? 45 : player.CurrentHeldItemSlot;
        var item = player.Inventory.GetItem(slot);
        var tamed = HorseMask.HasFlag(HorseMask.Tamed);
        if (CanEat(item))
        {
            var food = item!.Holder;
            var heal = food.Id switch
            {
                ItemIds.HayBlock => 20,
                ItemIds.Apple => 3,
                ItemIds.GoldenCarrot => 4,
                ItemIds.GoldenApple => 10,
                _ => 2
            };
            var breedingFood = IsBreedingFood(food);
            if (Health >= GetAttributeValue("minecraft:generic.max_health") && !IsBaby &&
                (tamed || Temper >= MaximumTemper) && !(tamed && breedingFood && Age == 0 && LoveTicks == 0))
            {
                return false;
            }

            Health = Math.Min(GetAttributeValue("minecraft:generic.max_health"), Health + heal);
            Temper = Math.Min(MaximumTemper, Temper + (breedingFood ? 5 : 3));
            // Vanilla's AbstractHorse.handleEating: a locked baby eats without growing.
            if (IsBaby && !AgeLocked)
            {
                Grow(food == ItemsRegistry.HayBlock ? 3600 : 1200);
            }
            else if (tamed && breedingFood && Age == 0)
            {
                LoveTicks = 600;
                SendEntityEvent(18);
            }
            await ConsumeItemAsync(player, slot);
            SynchronizeMetadata();
            return true;
        }
        if (IsBaby)
            return false;
        if (SupportsSaddle && tamed && !HasSaddle && item is { Count: > 0, Holder.Id: ItemIds.Saddle })
        {
            HasSaddle = true;
            await ConsumeItemAsync(player, slot);
            return true;
        }

        // Like vanilla's horses, a tamed one gives the held item its use before the player mounts.
        if (tamed && await Obsidian.Plugins.ItemBehaviors.UseOnEntityAsync(player, hand, this))
            return true;

        // Like vanilla's, the horse's goals keep running while it's ridden; a rider steering it replaces its travel.
        return !player.Sneaking && Mount(player);
    }

    private static async ValueTask ConsumeItemAsync(IPlayer player, int slot)
    {
        if (player.GameMode == GameMode.Creative)
            return;
        player.Inventory.RemoveItem(slot, 1);
        await player.SendInventorySlotAsync(slot);
    }

    public bool HasSaddle
    {
        get => !GetEquipment(EquipmentSlot.Saddle).IsAir;
        set => SetEquipment(
            EquipmentSlot.Saddle,
            value ? ItemsRegistry.GetSingleItem(ItemsRegistry.Saddle) : ItemStack.Air);
    }

    protected override ValueTask OnDeathAsync(IEntity source)
    {
        if (HasSaddle)
            DropItem(ItemsRegistry.Saddle);
        return default;
    }

    // Like vanilla's AbstractHorse.getControllingPassenger: a player on a saddled horse.
    private protected override IPlayer? SteeringPlayer => SupportsSaddle && HasSaddle ? Rider : null;

    protected override void TickRidden()
    {
        base.TickRidden();
        if (Rider == null)
            return;
        if (!HorseMask.HasFlag(HorseMask.Tamed))
        {
            if (Random.Next(50) != 0)
                return;
            if (Random.Next(MaximumTemper) < Temper)
            {
                HorseMask |= HorseMask.Tamed;
                Owner = Rider.Uuid;
                PersistenceRequired = true;
                SendEntityEvent(7);
                SynchronizeMetadata();
            }
            else
            {
                Temper = Math.Min(MaximumTemper, Temper + 5);
                EjectPassengers();
                SendEntityEvent(6);
            }
            return;
        }
        if (!SupportsSaddle || !HasSaddle)
            return;
        Yaw = Rider.Yaw;
        LookControl.SnapHeadYaw(Yaw);
        Pitch = Rider.Pitch * 0.5f;
        var input = Rider.Input;
        var forward = (input.HasFlag(PlayerInput.Forward) ? 1f : 0) - (input.HasFlag(PlayerInput.Backward) ? 1f : 0);
        var sideways = (input.HasFlag(PlayerInput.Left) ? 0.5f : 0) - (input.HasFlag(PlayerInput.Right) ? 0.5f : 0);
        MoveControl.Ride(MovementSpeed, forward < 0 ? forward * 0.25f : forward, sideways);
        if (input.HasFlag(PlayerInput.Jump))
            JumpControl.Jump();
    }

    public override void Write(INetStreamWriter writer)
    {
        base.Write(writer);

        writer.WriteEntityMetadataType(AgeableMetadataCount, EntityMetadataType.Byte);
        writer.WriteByte((byte)HorseMask);
    }
}

internal sealed class HorseGrazeGoal(AbstractHorse horse) : Goal
{
    private int ticks;
    public override GoalControls Controls => GoalControls.Move | GoalControls.Look;
    public override bool TickEveryTick => true;

    public override bool CanStart() => !horse.HasRider && !horse.IsBaby && horse.Random.Next(300) == 0 &&
        horse.Terrain.GetBlock((Vector)(horse.Position - new VectorD(0, 0.01f, 0)).Floor())?.RegistryId
            == BlockIds.GrassBlock;

    public override bool CanContinue() => ticks > 0 && !horse.HasRider;

    public override ValueTask StartAsync()
    {
        ticks = 50;
        (horse.Navigator as Navigator)?.Stop();
        horse.HorseMask |= HorseMask.Eating;
        horse.SynchronizeMetadata();
        return default;
    }

    public override ValueTask TickAsync()
    {
        ticks--;
        return default;
    }

    public override void Stop()
    {
        horse.HorseMask &= ~HorseMask.Eating;
        horse.SynchronizeMetadata();
    }
}

public enum HorseMask
{
    None,

    Tamed = 0x02,
    Saddled = 0x04,
    HasBred = 0x08,
    Eating = 0x10,
    Rearing = 0x20,
    MouthOpen = 0x40
}
