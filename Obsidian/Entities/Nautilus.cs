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
using Obsidian.WorldData.Fluids;
using System.Threading;

namespace Obsidian.Entities;

/// <summary>
/// A nautilus, run by vanilla's nautilus brain (<see cref="NautilusAi"/>) rather than goals, as the zombie nautilus is by
/// its own version of that brain; plugin goals still run on both.
/// </summary>
[MinecraftEntity("minecraft:nautilus")]
public partial class Nautilus : FarmAnimal, IRideableJumping
{
    internal override float GetWalkTargetValue(Vector position) =>
        0;

    protected const byte NautilusMetadataCount = AgeableMetadataCount + 3;

    // The air it breathes down out of water, and where drying out begins to hurt.
    private const short MaxAir = 300;
    private const short DryAir = -20;

    public Guid Owner { get; private set; }
    private int dashCooldown;
    private int dashTicks;
    private int pendingDashCharge = -1;
    private bool eyesInWater;
    private bool underWater;
    private readonly WaterMovementSounds waterSounds;

    // This tick's move from out of the water, whose sound waits until the water it may have ended in was checked.
    private (VectorD Moved, VectorD Velocity)? landMove;

    public Nautilus()
    {
        Type = EntityType.Nautilus;
        SetPathfindingMalus(AI.PathType.WATER, 0);
        waterSounds = new WaterMovementSounds(this, SwimSound, "minecraft:entity.generic.splash");
    }

    private protected virtual string SwimSound => "minecraft:entity.nautilus.swim";

    /// <summary>
    /// Vanilla's <c>isInWater</c>, which a tick updates as it starts and, for a nautilus then out of the water, again
    /// after its move, so it stays true on the tick the nautilus leaves the water.
    /// </summary>
    internal bool TouchingWater => waterSounds.TouchingWater;

    internal int DashCooldown => dashCooldown;

    internal bool Dashing => dashTicks > 0;

    internal override bool SwimmingNavigation => true;
    protected override bool UsesFloatGoal => false;
    protected override string? SoundName => "nautilus";

    // Vanilla's AbstractNautilus.isFood: an untamed adult takes only what tames it.
    protected override bool CanEat(ItemStack? item)
    {
        if (item is not { Count: > 0 })
            return false;

        return Owner == Guid.Empty && !IsBaby
            ? TagsRegistry.Item.NautilusTamingItems.Entries.Contains(item.Holder.Id)
            : IsFood(item);
    }

    /// <summary>Whether the nautilus is tempted by the item, vanilla's <c>nautilus_food</c>.</summary>
    internal static bool IsFood(ItemStack item) =>
        item is { Count: > 0 } && TagsRegistry.Item.NautilusFood.Entries.Contains(item.Holder.Id);

    // Vanilla draws the zombie variant first, then the attack cooldown, then the shared mob spawn values.
    protected override void FinalizeSpawn()
    {
        if (Level is not AbstractLevel level)
            return;

        var random = level.GrowthRandom;
        (double FollowBonus, bool LeftHanded) draws;
        lock (random)
        {
            DrawSpawnVariant(random);
            NautilusAi.InitMemories(this, random);
            draws = DrawMobSpawn(random);
        }

        ApplyMobSpawnDraws(draws);
    }

    private protected virtual void DrawSpawnVariant(IRandomSource random) { }

    // Vanilla's Nautilus.getBreedOffspring: a tame parent's child has its owner. It isn't finalized as a spawn is, so it
    // takes no draws.
    protected override IEntity CreateOffspring(Animal mate)
    {
        var child = (Nautilus)EntitySpawner.Create(EntityType.Nautilus, Level);
        child.EntityId = Server.GetNextEntityId();
        child.Position = Position;
        child.IsBaby = true;
        child.InitializeAi(false);
        child.Owner = Owner;
        return Level.SpawnEntity(child);
    }

    // Vanilla's nautilus has no goals: its brain runs it.
    protected override void ConfigureAi(IAiBuilder ai)
    {
        MoveControl = new SmoothSwimmingMoveControl(this, 85, 10, 0.011f, 0, buoyant: true);
        Brain = NautilusAi.CreateBrain(this);
    }

    private protected override void UpdateBrainActivity(MobBrain brain)
    {
        NautilusAi.UpdateActivity(brain);
        UpdateHome();
    }

    // Vanilla's AbstractNautilus.checkRestriction: a tamed nautilus, unleashed and unridden, makes its home where it is
    // when it has none, is 8 blocks or more outside it, or its radius changed, as it does with a saddle.
    private void UpdateHome()
    {
        if (Owner == Guid.Empty || LeashHolder is not null || Passengers.Count > 0)
            return;

        var radius = !IsBaby && GetEquipment(EquipmentSlot.Saddle).IsAir ? 32 : 16;
        var block = (Vector)Position.Floor();
        var reach = radius + 8;
        VectorD fromHome = HomePosition - block;
        if (HomeRadius != radius || fromHome.MagnitudeSquared() >= reach * reach)
            SetHomeTo(block, radius);
    }

    // Vanilla's SmoothSwimmingLookControl, which turns the head at most 10 degrees from the body.
    private protected override void TickLook()
    {
        if (Brain is null)
            base.TickLook();
        else
            LookControl.TickSmoothSwimming(10);
    }

    /// <summary>
    /// The hit of a charge: vanilla's <c>ChargeAttack</c> swings no arm.
    /// </summary>
    internal override async ValueTask PerformBrainMeleeAttackAsync(IEntity target) => await HurtTargetAsync(target);

    // Vanilla's AbstractNautilus.hurtServer: a hit that landed angers it at whoever dealt it.
    protected override async ValueTask OnHurtAsync(IEntity source)
    {
        await base.OnHurtAsync(source);
        if (source is ILiving attacker)
            NautilusAi.SetAngerTarget(this, attacker);
    }

    // Vanilla's getAmbientSound for both nautiluses: another sound while not under water.
    protected internal override string? AmbientSound => underWater ? base.AmbientSound : $"{base.AmbientSound}_land";

    private protected override void OnTickStarted()
    {
        waterSounds.UpdateContact(Motion);

        // Vanilla's Entity.isUnderWater uses last tick's eyes and this tick's body water contact. The ambient sound,
        // which comes next in the tick, already goes by it.
        var inWater = InWater;
        underWater = eyesInWater && inWater;
        eyesInWater = inWater && EyesInWater();
    }

    // A ridden nautilus and one without a brain take their controls' acceleration.
    protected override VectorD Travel()
    {
        if (Brain is null || SteeringPlayer is not null)
            return VolumeMovement.Travel(this, InWater);

        if (InWater)
            return SwimInWater();

        // The velocity it moves with, before gravity and friction, less what it bumps into.
        var velocity = Motion + MoveControl.Acceleration;
        var next = VolumeMovement.Travel(this, weightless: false);
        velocity = new VectorD(
            Motion.X == 0 ? 0 : velocity.X,
            MovementFlags.HasFlag(MovementFlags.OnGround) ? 0 : velocity.Y,
            Motion.Z == 0 ? 0 : velocity.Z);
        landMove = (next - Position, velocity);
        return next;
    }

    // Vanilla's AbstractNautilus.travelInWater: its input pushes it at its speed, it moves, and its velocity slows to
    // nine tenths.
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
        DrawBubbles();
    }

    // Vanilla's AbstractNautilus.tick: in water, more often the faster it moves, a bubble at its mouth. Vanilla's
    // server shows it to nobody, but its draws are part of the mob's random sequence.
    private void DrawBubbles()
    {
        if (!TouchingWater || Random.NextSingle() >= Math.Clamp(Motion.Magnitude * 2, 0.15f, 1))
            return;

        Random.NextDouble();
        for (var draw = 0; draw < 3; draw++)
        {
            Random.NextSingle();
        }
    }

    protected override string? GetEquipSound(EquipmentSlot slot, ItemStack item)
    {
        if (slot != EquipmentSlot.Saddle)
            return base.GetEquipSound(slot, item);

        return underWater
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

    /// <summary>Whether it loses air out of water, as vanilla's zombie nautilus doesn't.</summary>
    private protected virtual bool DriesOut => true;

    // Vanilla's Nautilus.baseTick: the air any living entity gets, then, unless its AI is off, its own from what it had
    // before. While alive out of water it loses a tick of air each tick, and dries out from -20 on, by 2 damage no
    // entity caused each time it gets there.
    protected override async ValueTask TickAirSupplyAsync()
    {
        var airBefore = Air;
        await base.TickAirSupplyAsync();
        if (!DriesOut || MobBitMask.HasFlag(MobBitmask.NoAi))
            return;

        if (InWater || !Alive)
        {
            Air = MaxAir;
            return;
        }

        Air = (short)(airBefore - 1);
        if (Air > DryAir)
            return;

        Air = 0;
        await DamageCombatAsync(this, 2, CombatDamageKind.DryOut);
    }

    protected override async ValueTask TickMobAsync()
    {
        await base.TickMobAsync();
        if (dashCooldown > 0 && --dashCooldown == 0)
            PlayMobSound("dash_ready");
        if (dashTicks > 0 && --dashTicks == 0)
            SynchronizeMetadata();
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
            || player.GameMode == GameMode.Spectator)
        {
            return false;
        }

        // Vanilla's AbstractNautilus.mobInteract: a baby eats to grow, even when it's hurt, and takes nothing else.
        if (IsBaby)
            return await base.FeedAsync(player, hand);

        if (Owner != Guid.Empty && secondaryAction)
            return true;

        var held = hand == InteractionHand.OffHand ? player.GetOffHandItem() : player.GetHeldItem();
        if (CanEat(held))
        {
            if (Owner == Guid.Empty)
            {
                await ConsumeInteractionItemAsync(player, hand);
                if (Random.Next(3) == 0)
                {
                    Owner = player.Uuid;
                    PersistenceRequired = true;
                    Navigation.Stop();
                    SendEntityEvent(7);
                    SynchronizeMetadata();
                }
                else
                {
                    SendEntityEvent(6);
                }

                PlayMobSound("eat");
            }
            else if (Health < GetAttributeValue("minecraft:generic.max_health"))
            {
                // Vanilla's TamableAnimal.feed: twice the food's nutrition, or 1 for an item that isn't food.
                var healed = NutritionOf(held!) is { } nutrition ? 2 * nutrition : 1;
                await ConsumeInteractionItemAsync(player, hand);
                Health = Math.Min(GetAttributeValue("minecraft:generic.max_health"), Health + healed);
                PlayMobSound("eat");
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
        if (await Obsidian.Plugins.ItemBehaviors.UseOnEntityAsync(player, hand, this))
            return true;

        if (Owner == Guid.Empty)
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

    // The nutrition of the stack's food component, its own or its item's. A stack that lost only its consumable component
    // still has it, but a player can't eat it, so GetFood is asked about the plain item.
    private static int? NutritionOf(ItemStack item)
    {
        if (item.RemoveComponents.Contains(DataComponentType.Food))
            return null;

        return item.GetComponent<FoodDataComponent>(DataComponentType.Food)?.Nutrition
            ?? PlayerBase.GetFood(new ItemStack(item.Holder))?.Nutrition;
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
