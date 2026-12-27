using Obsidian.API.AI;
using Obsidian.API.Inventory;
using Obsidian.Entities.AI;
using Obsidian.Entities.AI.Brain;
using Obsidian.Entities.Factories;
using Obsidian.Nbt;
using Obsidian.Nbt.Interfaces;
using Obsidian.WorldData;

namespace Obsidian.Entities;

/// <summary>
/// An axolotl, run by vanilla's axolotl brain (<see cref="AxolotlAi"/>) rather than goals; plugin goals still run on it.
/// It hunts what swims, plays dead when it's hurt in water and thanks a player who kills what it fights.
/// </summary>
[MinecraftEntity("minecraft:axolotl")]
public sealed partial class Axolotl : FarmAnimal
{
    // Vanilla's Axolotl.getMaxHeadXRot and getMaxHeadYRot.
    internal override int MaxHeadPitch => 1;

    internal override int MaxHeadYawOffset => 1;

    // Vanilla's Axolotl.BABY_DIMENSIONS sets a baby's eyes lower than half an adult's.
    internal override float EyeHeight => IsBaby ? BabyEyeHeight * AttributeScale : base.EyeHeight;

    internal override float GetWalkTargetValue(Vector position) =>
        0;

    // Vanilla's Axolotl.getMaxAirSupply, which it breathes down out of water, and where drying out begins to hurt.
    private const short MaxAir = 6000;
    private const short DryAir = -20;

    private const float BabyEyeHeight = 0.09375f;

    private const int PlayDeadDuration = 200;

    // How near a player who killed its target must be for it to thank them, and what the thanks last.
    private const float ThanksRange = 20;
    private const int ThanksTicks = 100;
    private const int MaxThanksTicks = 2400;

    private const int RareVariant = 4;

    private readonly WaterMovementSounds waterSounds;

    // This tick's move from out of the water, whose sound waits until the water it may have ended in was checked.
    private (VectorD Moved, VectorD Velocity)? landMove;

    public Axolotl()
    {
        Type = EntityType.Axolotl;
        Air = MaxAir;
        SetPathfindingMalus(AI.PathType.WATER, 0);
        NavigationBackend.Kind = AI.NavigationKind.Amphibious;
        waterSounds = new WaterMovementSounds(
            this,
            "minecraft:entity.axolotl.swim",
            "minecraft:entity.axolotl.splash");
    }

    public int Variant { get; internal set; }

    public bool FromBucket { get; internal set; }

    /// <summary>The ticks it still plays dead for, which its brain counts down.</summary>
    public int PlayingDeadTicks =>
        MemoryStore.TryGet(VanillaMemories.PlayDeadTicks, out var ticks) ? ticks : 0;

    /// <summary>Whether it plays dead, which clients show and which hides it from attackers.</summary>
    internal bool PlayingDead { get; private set; }

    /// <summary>
    /// Vanilla's <c>isInWater</c>, which a tick updates as it starts and, for an axolotl then out of the water, again
    /// after its move, so it stays true on the tick the axolotl leaves the water.
    /// </summary>
    internal bool TouchingWater => waterSounds.TouchingWater;

    internal override bool SwimmingNavigation => true;
    protected override bool UsesFloatGoal => false;
    protected override bool CanDespawn => !FromBucket;
    internal override bool PanicsWhenHurt => false;

    // Vanilla's Axolotl.canBeSeenAsEnemy.
    internal override bool CanBeSeenAsEnemy => !PlayingDead;

    // Vanilla's Axolotl.playAmbientSound and getAmbientSound: none while it plays dead.
    protected internal override string? AmbientSound
    {
        get
        {
            if (PlayingDead)
                return null;

            return TouchingWater ? "minecraft:entity.axolotl.idle_water" : "minecraft:entity.axolotl.idle_air";
        }
    }

    protected override string? SoundName => "axolotl";
    protected override bool CanEat(ItemStack? item) => item is { Count: > 0, Holder.Id: ItemIds.TropicalFishBucket };

    /// <summary>Whether the axolotl eats and is tempted by the item, vanilla's <c>axolotl_food</c>.</summary>
    internal bool IsFood(ItemStack? item) => CanEat(item);

    // Vanilla's Axolotl.finalizeSpawn, all from the level's random: two common variants, one of which it takes, then
    // Mob.finalizeSpawn's draws.
    protected override void FinalizeSpawn()
    {
        if (Level is not AbstractLevel level)
        {
            Variant = Random.Next(RareVariant);
            return;
        }

        var random = level.GrowthRandom;
        int[] variants = [random.NextInt(RareVariant), random.NextInt(RareVariant)];
        Variant = variants[random.NextInt(variants.Length)];
        FinalizeMobSpawnFromLevel(random);
    }

    // Vanilla's axolotl has no goals: its brain runs it, and its controls stop while it plays dead.
    protected override void ConfigureAi(IAiBuilder ai)
    {
        MoveControl = new SmoothSwimmingMoveControl(this, 85, 10, 0.1f, 0.5f, buoyant: false, held: () => PlayingDead);
        Brain = AxolotlAi.CreateBrain(this);
    }

    private protected override void UpdateBrainActivity(MobBrain brain)
    {
        AxolotlAi.UpdateActivity(brain);

        var playingDead = PlayingDeadTicks > 0;
        if (playingDead == PlayingDead)
            return;

        PlayingDead = playingDead;
        SynchronizeMetadata();
    }

    // Vanilla's SmoothSwimmingLookControl, which turns the head at most 20 degrees from the body.
    private protected override void TickLook()
    {
        if (!PlayingDead)
            LookControl.TickSmoothSwimming(20);
    }

    private protected override void OnTickStarted() => waterSounds.UpdateContact(Motion);

    protected override VectorD Travel()
    {
        if (InWater)
            return SwimInWater();

        // The velocity it moves with, before gravity and friction, less what it bumps into.
        var velocity = Motion + MoveControl.Acceleration;
        var next = VolumeMovement.Travel(this, weightless: false);
        velocity = new VectorD(
            Motion.X == 0 ? 0 : velocity.X,
            MovementFlags.HasFlag(MovementFlags.OnGround) ? 0 : velocity.Y,
            Motion.Z == 0 ? 0 : velocity.Z);

        // Vanilla's Entity.move leaves a mob whose fall the ground stopped where it is when it moved less than this.
        if (MovementFlags.HasFlag(MovementFlags.OnGround) && (next - Position).MagnitudeSquared() <= 1.0E-7)
            next = Position;

        landMove = (next - Position, velocity);
        return next;
    }

    // Vanilla's Axolotl.travelInWater: its input pushes it at its speed, it moves, and its velocity slows to nine
    // tenths. It neither sinks nor floats.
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

    // Vanilla's Axolotl.handleAirSupply: out of water and rain it loses a tick of air each tick, and dries out from -20
    // on, by 2 damage no entity caused each time it gets there.
    protected override async ValueTask TickAirSupplyAsync()
    {
        if (MobBitMask.HasFlag(MobBitmask.NoAi))
            return;

        if (InWater || Terrain.IsRainingAt((Vector)Position.Floor()))
        {
            Air = MaxAir;
            return;
        }

        Air--;
        if (Air > DryAir)
            return;

        Air = 0;
        await DamageCombatAsync(this, 2, CombatDamageKind.DryOut);
    }

    internal override async ValueTask<bool> InteractAsync(IPlayer player, InteractionHand hand)
    {
        if (await TryCaptureInBucketAsync(player, hand, ItemsRegistry.AxolotlBucket))
            return true;

        return await base.InteractAsync(player, hand);
    }

    protected override IEntity CreateOffspring(Animal mate)
    {
        var child = (Axolotl)EntitySpawner.Create(EntityType.Axolotl, Level);
        child.EntityId = Server.GetNextEntityId();
        child.Position = Position;
        child.IsBaby = true;
        child.InitializeAi(false);
        child.Variant = DrawChildVariant((Axolotl)mate);
        child.PersistenceRequired = true;
        return Level.SpawnEntity(child);
    }

    // Vanilla's Axolotl.getBreedOffspring, from this axolotl's random: one child in 1200 is the rare blue one, whose
    // pick among the one rare variant draws too; any other takes after either parent.
    private int DrawChildVariant(Axolotl mate)
    {
        if (Random.Next(1200) == 0)
        {
            Random.Next();
            return RareVariant;
        }

        return ((MobRandom)Random).NextBoolean() ? Variant : mate.Variant;
    }

    internal override async ValueTask<bool> FeedAsync(IPlayer player, InteractionHand hand)
    {
        var slot = hand == InteractionHand.OffHand ? 45 : player.CurrentHeldItemSlot;
        var item = player.Inventory.GetItem(slot);
        var previousCount = item?.Count ?? 0;
        var food = CanEat(item);
        var used = await base.FeedAsync(player, hand);
        if (food && player.GameMode != GameMode.Creative && (player.Inventory.GetItem(slot)?.Count ?? 0) < previousCount)
        {
            player.Inventory.SetItem(slot, ItemsRegistry.GetSingleItem(ItemsRegistry.WaterBucket));
            await player.SendInventorySlotAsync(slot);
        }

        return used;
    }

    // The head of vanilla's Axolotl.hurtServer, which every hit reaches, whether or not it then hurts: one hit in three,
    // if it's hard or the axolotl is under half its health, makes it play dead, when an entity dealt it in water and it
    // doesn't kill it. The draws are the mob's, taken before the other conditions, but not without AI.
    private protected override void OnHurtAttempted(IEntity? attacker, float amount)
    {
        if (!AiEnabled)
            return;

        var maxHealth = GetAttributeValue("minecraft:generic.max_health");
        var plays = Random.Next(3) == 0 && (Random.Next(3) < amount || Health / maxHealth < 0.5f);
        if (plays && amount < Health && TouchingWater && attacker is not null && !PlayingDead)
            MemoryStore.Set(VanillaMemories.PlayDeadTicks, PlayDeadDuration);
    }

    /// <summary>
    /// Vanilla's <c>Mob.doHurtTarget</c>: the hit, and the attack sound when it landed; the brain swings.
    /// </summary>
    internal override async ValueTask PerformBrainMeleeAttackAsync(IEntity target)
    {
        if (target is ILiving && await HurtTargetAsync(target))
            PlaySound("minecraft:entity.axolotl.attack");
    }

    /// <summary>
    /// Vanilla's <c>Axolotl.onStopAttacking</c>: once its target died, a player who struck the last blow and is near
    /// gets Regeneration, added to what they have left up to two minutes, and loses Mining Fatigue. Spectators don't
    /// count as near.
    /// </summary>
    internal void ThankHelper(ILiving target)
    {
        if (target is not Mob { Health: <= 0, RecentDamageSource.Attacker: PlayerBase player } || player.Level != Level)
            return;

        if (player.GameMode == GameMode.Spectator)
            return;

        // Vanilla's AABB.intersects: boxes that only touch don't count, as they do for BoundingBox.Intersects.
        var range = BoundingBox + ThanksRange;
        var helper = player.Dimension.CreateBBFromPosition(player.Position);
        var near = range.Min.X < helper.Max.X && range.Max.X > helper.Min.X
            && range.Min.Y < helper.Max.Y && range.Max.Y > helper.Min.Y
            && range.Min.Z < helper.Max.Z && range.Max.Z > helper.Min.Z;
        if (!near)
            return;

        const int regeneration = (int)PotionEffect.Regeneration - 1;
        var left = player.ActivePotionEffects.TryGetValue(regeneration, out var active) ? active.CurrentDuration : 0;
        if (left is >= 0 and < MaxThanksTicks)
        {
            player.AddPotionEffect(
                regeneration,
                Math.Min(MaxThanksTicks, ThanksTicks + left),
                effect: EntityEffectFlags.ShowParticles | EntityEffectFlags.ShowIcon);
        }

        player.RemovePotionEffect((int)PotionEffect.MiningFatigue - 1);
    }

    public override void Write(INetStreamWriter writer)
    {
        base.Write(writer);
        writer.WriteEntityMetadataType(AgeableMetadataCount, EntityMetadataType.VarInt);
        writer.WriteVarInt(Variant);
        writer.WriteEntityMetadataType(AgeableMetadataCount + 1, EntityMetadataType.Boolean);
        writer.WriteBoolean(PlayingDead);
        writer.WriteEntityMetadataType(AgeableMetadataCount + 2, EntityMetadataType.Boolean);
        writer.WriteBoolean(FromBucket);
    }

    protected override void WriteAdditionalSave(INbtWriter writer)
    {
        writer.WriteInt("Variant", Variant);
        writer.WriteBool("FromBucket", FromBucket);
    }

    protected override void ReadAdditionalSave(NbtCompound tag)
    {
        Variant = Math.Clamp((tag.TryGetNumber<int>("Variant", out var savedVariant) ? savedVariant : 0), 0, 4);
        FromBucket = tag.TryGetBool("FromBucket", out var bucket) && bucket;
        PersistenceRequired |= FromBucket;
    }
}
