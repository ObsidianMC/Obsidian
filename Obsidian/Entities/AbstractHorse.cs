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

    // Vanilla's AbstractHorse.addPassenger: the rider turns to the view the horse had as its last tick began
    // (getViewYRot(0) and getViewXRot(0)), as absSnapRotationTo sets it.
    private protected override void OnPassengerAdded(Entity passenger)
    {
        passenger.Yaw = PreviousHeadYaw % 360;
        passenger.Pitch = Math.Clamp(PreviousPitch, -90, 90) % 360;
    }

    // Vanilla's horse seat moves up and back with the previous tick's rearing progress, scaled with the horse.
    protected override VectorD PassengerOffset(int index, Entity passenger, int passengerCount)
    {
        var seat = base.PassengerOffset(index, passenger, passengerCount);
        var scale = this.AttributeScale;
        return seat + RotatePassengerAttachment(
            0.15 * seatRearingProgress * scale,
            -0.7 * seatRearingProgress * scale);
    }

    // Vanilla's AbstractHorse.getEquipSound: every horse-like mob saddles with the horse's sound.
    protected override string? GetEquipSound(EquipmentSlot slot, ItemStack item) =>
        slot == EquipmentSlot.Saddle ? "minecraft:entity.horse.saddle" : base.GetEquipSound(slot, item);

    // Vanilla's AbstractHorse.getAmbientSoundInterval and getSoundVolume.
    protected internal override int AmbientSoundInterval => 400;

    protected internal override float SoundVolume => 0.8f;
    internal override float JumpPower => GetAttributeValue("minecraft:horse.jump_strength");

    // Vanilla's eatingCounter and standCounter: how long the horse has grazed, and how long it has left to rear.
    private int eatingCounter;
    private int standCounter;
    private float rearingProgress;
    private float seatRearingProgress;

    internal bool IsEating => HorseMask.HasFlag(HorseMask.Eating);

    internal bool IsStanding => HorseMask.HasFlag(HorseMask.Rearing);

    /// <summary>Vanilla's <c>canEatGrass</c>: whether the horse stops now and then to graze.</summary>
    protected virtual bool CanEatGrass => true;

    /// <summary>Vanilla's <c>canPerformRearing</c>: whether the horse rears up.</summary>
    protected internal virtual bool CanPerformRearing => true;

    // Vanilla's AbstractHorse.isPushable: a horse no one rides, whatever else LivingEntity's would ask.
    internal override bool IsPushable => Passengers.Count == 0;

    internal override bool MayBePushed => true;

    // Vanilla's AbstractHorse.isImmobile: a grazing or rearing horse skips its AI step.
    private protected override bool Immobile => IsEating || IsStanding;

    /// <summary>
    /// Vanilla's AbstractHorse.registerGoals, in its order. Its RunAroundLikeCrazyGoal, which bucks an untamed rider,
    /// is the riding step in <see cref="TickRidden"/>.
    /// </summary>
    protected override void ConfigureAi(IAiBuilder ai)
    {
        ai.Goals.Add(2, "minecraft:breed", new BreedGoal(this));
        ai.Goals.Add(4, "minecraft:follow_parent", new FollowParentGoal(this));
        ai.Goals.Add(6, "minecraft:water_avoiding_random_stroll", new WaterAvoidingRandomStrollGoal(this, 0.7));
        ai.Goals.Add(7, "minecraft:look_at_player", new LookAtPlayerGoal(this, 6));
        ai.Goals.Add(8, "minecraft:random_look_around", new RandomLookAroundGoal(this));
        if (CanPerformRearing)
            ai.Goals.Add(9, "minecraft:random_stand", new RandomStandGoal(this));
        AddBehaviourGoals(ai);
    }

    /// <summary>
    /// Vanilla's <c>addBehaviourGoals</c>, added after the others: floating, panicking and being tempted.
    /// </summary>
    protected virtual void AddBehaviourGoals(IAiBuilder ai)
    {
        ai.Goals.Add(0, "minecraft:float", new FloatGoal(this));
        ai.Goals.Add(1, "minecraft:panic", new PanicGoal(this, 1.2));
        ai.Goals.Add(3, "minecraft:tempt", new TemptGoal(this, IsTemptItem, 1.25));
    }

    private static bool IsTemptItem(ItemStack? item) =>
        item is { Count: > 0 } && TagsRegistry.Item.HorseTemptItems.Entries.Contains(item.Holder.Id);

    // Vanilla's AbstractHorse.hurtServer: after one hit in three, drawn from the mob's random, a horse that can rear
    // stands up for 20 ticks (standIfPossible).
    private protected override void OnHurtFinished(Obsidian.API.Entities.DamageSource source)
    {
        if (Random.Next(3) == 0 && CanPerformRearing)
            Stand(20);
    }

    /// <summary>Vanilla's <c>setStanding</c>: the horse stops grazing and rears for the given ticks.</summary>
    internal void Stand(int ticks)
    {
        HorseMask = (HorseMask & ~HorseMask.Eating) | HorseMask.Rearing;
        standCounter = ticks;
        SynchronizeMetadata();
    }

    /// <summary>Vanilla's <c>getAmbientStandSound</c>, the ambient sound, played at full volume and pitch.</summary>
    internal void PlayAmbientStandSound()
    {
        if (SoundName is string name)
            PlaySound($"minecraft:entity.{name}.ambient");
    }

    private void SetEating(bool eating)
    {
        HorseMask = eating ? HorseMask | HorseMask.Eating : HorseMask & ~HorseMask.Eating;
        SynchronizeMetadata();
    }

    // AbstractHorse.aiStep, before the rest of the mob's: one tick in 200 the horse swishes its tail, which only
    // clients animate.
    protected override ValueTask TickMobAsync()
    {
        _ = Random.Next(200);
        return base.TickMobAsync();
    }

    protected override bool CanEat(ItemStack? item) => CanBreedHorse && item is { Count: > 0 } &&
        item.Holder.Id is ItemIds.Wheat
            or ItemIds.Sugar
            or ItemIds.Apple
            or ItemIds.HayBlock
            or ItemIds.GoldenCarrot
            or ItemIds.GoldenApple;

    internal override ValueTask<bool> InteractWithSecondaryUseAsync(
        IPlayer player, InteractionHand hand, bool secondaryAction) =>
        FeedInteractionAsync(player, hand, secondaryAction);

    internal override ValueTask<bool> FeedAsync(IPlayer player, InteractionHand hand) =>
        FeedAsync(player, hand, player.Sneaking);

    internal override async ValueTask<bool> FeedAsync(IPlayer player, InteractionHand hand, bool secondaryAction)
    {
        if (!HasAi || !Alive || IsRemoved || player.Health <= 0 || player.Level != Level ||
            player.GameMode == GameMode.Spectator || !IsInRange(player, 4) || !CanSee(player))
        {
            return false;
        }

        var slot = hand == InteractionHand.OffHand ? 45 : player.CurrentHeldItemSlot;
        var item = player.Inventory.GetItem(slot);
        var tamed = HorseMask.HasFlag(HorseMask.Tamed);
        if (tamed && !IsBaby && Passengers.Count == 0 && secondaryAction)
            return true;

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
        return !secondaryAction && Mount(player);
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

    // Runs after the mob's goals and controls, before it moves, as vanilla's travelRidden does: the rider.
    protected override void TickRidden()
    {
        base.TickRidden();
        TickRider();
    }

    // The rest of vanilla's AbstractHorse.aiStep, after Animal's (the move, the push, aging and love), and of its tick
    // after the AI step: healing, grazing and rearing.
    private protected override async ValueTask AfterTravelAsync()
    {
        await base.AfterTravelAsync();
        if (!Alive)
            return;

        // Vanilla heals a horse one point in 900 ticks.
        if (Random.Next(900) == 0)
            Health = Math.Min(GetAttributeValue("minecraft:generic.max_health"), Health + 1);
        TickGrazing();
        if (standCounter > 0 && --standCounter <= 0)
        {
            HorseMask &= ~HorseMask.Rearing;
            SynchronizeMetadata();
        }

        seatRearingProgress = rearingProgress;
        var change = IsStanding
            ? (1 - rearingProgress) * 0.4f + 0.05f
            : (0.8f * rearingProgress * rearingProgress * rearingProgress - rearingProgress) * 0.6f - 0.05f;
        rearingProgress = Math.Clamp(rearingProgress + change, 0, 1);
    }

    // Vanilla grazes one tick in 300 on a grass block, unridden, for 50 ticks, if the species grazes at all. Vanilla
    // also ends grazing only for a species that grazes, as no other ever starts; Obsidian's older llamas did and saved
    // it, so any horse's grazing ends here, or one loaded grazing would stay immobile.
    private void TickGrazing()
    {
        if (CanEatGrass && !IsEating && Passengers.Count == 0 && Random.Next(300) == 0 && StandsOnGrass())
            SetEating(true);
        if (IsEating && ++eatingCounter > 50)
        {
            eatingCounter = 0;
            SetEating(false);
        }
    }

    private bool StandsOnGrass()
    {
        var below = (Vector)Position.Floor() - new Vector(0, 1, 0);
        return Terrain.GetBlock(below)?.RegistryId == BlockIds.GrassBlock;
    }

    /// <summary>
    /// The riding step of the horse's tick: taming an untamed horse's rider, or a saddled horse's steering.
    /// </summary>
    private protected virtual void TickRider()
    {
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

/// <summary>
/// Vanilla's RandomStandGoal: the horse waits out its ambient sound interval, then grows likelier to rear each tick.
/// </summary>
internal sealed class RandomStandGoal : Goal
{
    private readonly AbstractHorse horse;
    private int nextStand;

    public RandomStandGoal(AbstractHorse horse)
    {
        this.horse = horse;
        ResetStandInterval();
    }

    public override bool TickEveryTick => true;

    public override bool CanStart()
    {
        nextStand++;
        if (nextStand <= 0 || horse.Random.Next(1000) >= nextStand)
            return false;

        ResetStandInterval();
        return !horse.IsEating && !horse.IsStanding && horse.Random.Next(10) == 0;
    }

    public override bool CanContinue() => false;

    // Vanilla's standIfPossible, then the stand sound, which is the horse's ambient sound.
    public override ValueTask StartAsync()
    {
        horse.Stand(20);
        horse.PlayAmbientStandSound();
        return default;
    }

    // Vanilla's getAmbientStandInterval is the ambient sound interval.
    private void ResetStandInterval() => nextStand = -horse.AmbientSoundInterval;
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
