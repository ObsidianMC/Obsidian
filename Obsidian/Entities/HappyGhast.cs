using System.Threading;
using Obsidian.API.AI;
using Obsidian.API.Inventory;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.Entities.AI;
using Obsidian.Entities.AI.Brain;
using Obsidian.Nbt;
using Obsidian.Nbt.Interfaces;
using Obsidian.WorldData;

namespace Obsidian.Entities;

[MinecraftEntity("minecraft:happy_ghast")]
public sealed partial class HappyGhast : FarmAnimal, IRideable
{
    internal override float GetWalkTargetValue(Vector position)
    {
        if (Terrain.GetBlock(position)?.IsAir != true)
            return 0;
        var aboveGround = Terrain.GetBlock(position - Vector.Up)?.IsAir == true &&
            Terrain.GetBlock(position - Vector.Up * 2)?.IsAir == false;
        return aboveGround ? 10 : 5;
    }

    private int stillTimeout;
    private int passengerCount;

    /// <summary>
    /// Vanilla's <c>isOnStillTimeout</c>: a player stands on the ghast or just got off it, so it holds still.
    /// </summary>
    internal bool OnStillTimeout => stillTimeout > 0;

    /// <summary>Vanilla's <c>serverStillTimeout</c>: the ticks the ghast still holds still for.</summary>
    internal int StillTimeout => stillTimeout;
    protected override int MaximumPassengers => 4;

    private protected override VectorD PassengerAttachmentPoint(int index, Entity passenger, int passengerCount)
    {
        // Vanilla's four quarter-turn attachments are 1.7 blocks from the center before scaling.
        var scale = this.DimensionScale * (double)this.AttributeScale;
        return this.RotatePassengerAttachment(4 * scale, 1.7 * scale, Math.Min(index, 3) * 90);
    }

    public HappyGhast()
    {
        Type = EntityType.HappyGhast;

        // Vanilla's BabyFlyingPathNavigation: a flier that doesn't open doors but floats, searching up to 48 blocks,
        // whose straight-line check ignores fluids. An adult's vanilla navigation is a ground one its goals never use;
        // this one's goals navigate it at any age, so it keeps the baby's.
        var navigation = NavigationBackend;
        navigation.Kind = AI.NavigationKind.Flying;
        navigation.CanOpenDoors = false;
        navigation.CanFloat = true;
        navigation.RequiredPathLength = 48;
        navigation.FlightClipsFluids = false;
    }

    internal override bool FlyingNavigation => true;

    // A ghastling's plain LookControl keeps the pitch it turns to; an adult's look control turns it only as a rider
    // steers.
    internal override bool LevelsFlyingPitch => !IsBaby;
    protected override bool TakesFallDamage => false;
    protected override float DimensionScale => IsBaby ? BabyScale : 1;

    private const float BabyScale = 0.2375f;

    // Vanilla gives a ghastling's scaled-down size its own eye height rather than scaling the adult's.
    internal override float EyeHeight => IsBaby ? BabyEyeHeight * AttributeScale : base.EyeHeight;

    private const float BabyEyeHeight = 0.46875f;
    internal override bool CanBreed => false;
    protected override string? SoundName => IsBaby ? "ghastling" : "happy_ghast";

    // Vanilla's HappyGhast: an animal's interval, six times as long while it carries anyone, a loud adult voice and
    // a fixed pitch, which draws nothing.
    protected internal override int AmbientSoundInterval => Passengers.Count > 0 ? 120 * 6 : 120;

    protected internal override float SoundVolume => IsBaby ? 1 : 4;

    protected internal override float VoicePitch => 1;
    protected override bool CanEat(ItemStack? item) => item is { Count: > 0 } && TagsRegistry.Item.HappyGhastFood.Entries.Contains(item.Holder.Id);

    // The memories the vanilla brain's own sensors and behaviours use, which growing up erases.
    private IReadOnlyList<MemoryKey> brainMemories = [];

    // Vanilla's HappyGhast.isFood, which its temptation sensor reads.
    internal bool IsFood(ItemStack? item) => CanEat(item);
    protected override VectorD Travel() => VolumeMovement.Travel(this, true);

    // Vanilla builds the brain at any age (HappyGhastAi) and registers an adult's goals (HappyGhast.registerGoals); a
    // ghastling drops the goals and runs the brain, an adult runs the goals and keeps the brain without ticking it.
    protected override void ConfigureAi(IAiBuilder ai)
    {
        MoveControl = new HappyGhastMoveControl(this, new GhastlingMoveControl(this));
        var brain = HappyGhastAi.CreateBrain(this);
        brainMemories = HappyGhastAi.Memories(brain);
        Brain = brain;

        ai.Goals.Add(3, "minecraft:float", new HappyGhastGoal(() => !IsBaby && !OnStillTimeout, new FloatGoal(this)));
        ai.Goals.Add(4, "minecraft:tempt", new HappyGhastTemptGoal(this));
        ai.Goals.Add(5, "minecraft:random_float_around", new RandomFloatAroundGoal(this, 16));
    }

    // A summoned or naturally spawned happy ghast finalizes from its level's random, as vanilla's finalizeSpawn does:
    // Mob's spawn draws, and, as the first of its spawn group, nothing for AgeableMob's baby chance.
    protected override void FinalizeSpawn()
    {
        if (Level is AbstractLevel level)
            FinalizeMobSpawnFromLevel(level.GrowthRandom);
    }

    // A spawner's happy ghast from bare spawn data finalizes from the random the spawner draws from.
    internal override SpawnCompanions FinalizeBareSpawn(AbstractLevel level, IRandomSource random)
    {
        FinalizeMobSpawnFromLevel(random);
        return default;
    }

    // Vanilla's customServerAiStep ticks the brain, and then picks the activity, only for a ghastling.
    private protected override bool BrainRuns => IsBaby;

    private protected override void UpdateBrainActivity(MobBrain brain) => HappyGhastAi.UpdateActivity(brain);

    private const int NoGrowUp = 0;

    private const int GrowUpInPlace = 1;

    private const int GrowUpAndFit = 2;

    // A grow-up the age hook recorded, which the ghast runs on its own tick: none, one without the box fit (the age
    // crossed before its first tick) or one with it. A plugin may set the age from any thread.
    private int pendingGrowUp;

    // Vanilla's ageBoundaryReached: growing up, whether by aging or a set age, runs adultGhastSetup. The age may change
    // on a plugin's thread while the ghast ticks, so the hook only records it; the ghast's tick runs it right after its
    // own aging, or else at the start of its next AI step. A ghastling's controls, navigation and goals already follow
    // its age, so becoming a baby needs nothing more.
    private protected override void AgeBoundaryReached()
    {
        base.AgeBoundaryReached();
        if (IsBaby)
            return;

        // Vanilla's refreshDimensions skips the fit on the entity's first tick, so whether it fits is decided now.
        var growUp = AiTick > 0 ? GrowUpAndFit : GrowUpInPlace;
        Volatile.Write(ref pendingGrowUp, growUp);
    }

    // Natural growth: AgeableMob's aging, on the ghast's own tick.
    private protected override async ValueTask AfterTravelAsync()
    {
        await base.AfterTravelAsync();
        RunPendingGrowUp();
    }

    // The grow-up the age hook recorded, if the ghast is still grown. It runs only on the ghast's tick, after its AI
    // is set up. A ghast being spawned or loaded starts grown, so only becoming a baby crosses its age boundary then.
    private void RunPendingGrowUp()
    {
        var growUp = Interlocked.Exchange(ref pendingGrowUp, NoGrowUp);
        if (growUp == NoGrowUp || IsBaby || Level is not AbstractLevel level)
            return;

        GrowUp(level, growUp == GrowUpAndFit);
    }

    // Vanilla's adultGhastSetup: a new move control, look control and navigation, the adult's goals, and the brain
    // stopped and its memories emptied. Its goals never ran while it was a ghastling, so they start fresh as vanilla's
    // new ones do. Only a grow-up after the ghast's first tick fits its box to the blocks.
    private void GrowUp(AbstractLevel level, bool fit)
    {
        // Vanilla's refreshDimensions, as the age changes, moves the grown box to the nearest place it fits.
        var baby = new EntityDimension
        {
            Width = 4.0F * BabyScale * AttributeScale,
            Height = 4.0F * BabyScale * AttributeScale,
        };
        // The fitted spot may be in another region, which the entity's entry moves to first, as any move's does.
        if (fit
            && FreePositions.FitAfterGrowing(this, baby) is VectorD fitted
            && level.TryMoveEntity(this, Position, fitted))
        {
            Position = fitted;
        }
        BoundingBox = Dimension.CreateBBFromPosition(Position);

        NavigationBackend.Replace();
        LookControl.Replace();
        if (MoveControl is HappyGhastMoveControl control)
            control.Reset();
        if (Brain is not MobBrain brain)
            return;

        var context = new BrainContext(this, level, level.LevelData.GameTime);
        foreach (var behavior in brain.Running.ToList())
        {
            behavior.Stop(context);
        }

        // Vanilla's clearMemories empties the memories its brain has, which plugin keys aren't among.
        foreach (var key in brainMemories)
        {
            MemoryStore.Erase(key);
        }
    }

    // The items that tempt an adult without a harness, or one with a harness and a ghastling.
    internal bool Tempts(ItemStack? item)
    {
        if (item is not { Count: > 0 })
            return false;

        var tag = !IsBaby && GetEquipment(EquipmentSlot.Body).IsAir
            ? TagsRegistry.Item.HappyGhastTemptItems
            : TagsRegistry.Item.HappyGhastFood;
        return tag.Entries.Contains(item.Holder.Id);
    }

    protected override async ValueTask TickMobAsync()
    {
        // A grow-up from an age a plugin set since the last tick, on the tick thread.
        RunPendingGrowUp();
        await base.TickMobAsync();

        // Vanilla's addPassenger and removePassenger, seen once the passengers have changed: a rider who isn't
        // standing on top ends the still timeout, one who gets off starts it, and the last one off takes the home.
        var passengers = Passengers.Count;
        if (passengers > passengerCount)
        {
            if (!PlayerAbove())
                SetStillTimeout(0);
            else if (stillTimeout > 10)
                SetStillTimeout(10);
        }
        else if (passengers < passengerCount)
        {
            SetStillTimeout(10);
            if (passengers == 0)
                ClearHome();
        }
        passengerCount = passengers;

        var fast = Terrain.IsRainingAt((Vector)Position.Floor()) || Terrain.GetTemperature((Vector)Position.Floor()) < 0.15;
        if (AiTick % (fast ? 20 : 600) == 0)
            Health = Math.Min(GetAttributeValue("minecraft:generic.max_health"), Health + 1);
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

        var held = hand == InteractionHand.OffHand ? player.GetOffHandItem() : player.GetHeldItem();
        if (IsBaby && CanEat(held))
            return await base.FeedAsync(player, hand);
        if (IsBaby)
            return false;
        if (held is { Count: > 0 } && held.Holder.UnlocalizedName.EndsWith("_harness", StringComparison.Ordinal))
        {
            if (!GetEquipment(EquipmentSlot.Body).IsAir)
                DropItem(GetEquipment(EquipmentSlot.Body));
            SetEquipment(EquipmentSlot.Body, new ItemStack(held));
            await ConsumeInteractionItemAsync(player, hand);
            return true;
        }

        // Like vanilla's, an adult happy ghast gives the held item its use before the player mounts.
        if (await Obsidian.Plugins.ItemBehaviors.UseOnEntityAsync(player, hand, this))
            return true;

        // Like vanilla's, its goals keep running while it's ridden; a harnessed rider steering it replaces its travel.
        return !secondaryAction && !GetEquipment(EquipmentSlot.Body).IsAir && Mount(player);
    }

    private protected override VectorD ShearedEquipmentOffset => new(0, 4 * DimensionScale * AttributeScale, 0);

    // Like vanilla's HappyGhast.getControllingPassenger: a player on a harnessed ghast off its still timeout.
    private protected override IPlayer? SteeringPlayer =>
        !GetEquipment(EquipmentSlot.Body).IsAir && stillTimeout == 0 ? Rider : null;

    /// <summary>
    /// Vanilla's HappyGhastLookControl for an adult, which turns the ghast itself: squared to the nearest quarter on
    /// the still timeout, toward a look request's position, or else toward the way it drifts.
    /// </summary>
    private protected override void TickLook()
    {
        if (IsBaby)
        {
            base.TickLook();
            return;
        }

        TurnAdult();

        // Vanilla turns the input to the yaw as the ghast travels, after its look control has turned it.
        if (MoveControl is HappyGhastMoveControl control)
            control.Turned();
    }

    private void TurnAdult()
    {
        if (OnStillTimeout)
        {
            Yaw -= WrapDegrees90(Yaw);
            LookControl.HeadYaw = Yaw;
            return;
        }

        if (LookControl.TakeLookRequest(out var wanted))
        {
            Yaw = FacingYaw(wanted.X - Position.X, wanted.Z - Position.Z);
            LookControl.SnapHeadYaw(Yaw);
            return;
        }

        // Ghast.faceMovementDirection, for a ghast with no target: the body turns with it, the head does not.
        Yaw = FacingYaw(Motion.X, Motion.Z);
        LookControl.BodyYaw = Yaw;
    }

    // The ghasts' -atan2(x, z) in degrees, worked out in floats as vanilla's are.
    private static float FacingYaw(double x, double z) =>
        -(float)AI.JavaMath.Atan2(x, z) * (180.0F / MathF.PI);

    // Mth.wrapDegrees90: the angle's offset from the nearest multiple of 90 degrees.
    private static float WrapDegrees90(float degrees)
    {
        var wrapped = degrees % 90.0F;
        if (wrapped >= 45.0F)
            wrapped -= 90.0F;
        if (wrapped < -45.0F)
            wrapped += 90.0F;
        return wrapped;
    }

    // Runs after the mob's goals and controls, as vanilla's HappyGhast.tick runs its still timeout after its AI step,
    // and its customServerAiStep keeps its home after its goals.
    protected override void TickRidden()
    {
        base.TickRidden();
        if (!MobBitMask.HasFlag(MobBitmask.NoAi))
            CheckRestriction();

        if (stillTimeout > 0 && AiTick > 60)
            SetStillTimeout(stillTimeout - 1);
        if (PlayerAbove())
            SetStillTimeout(10);

        // Vanilla's getControllingPassenger, read after the timeout updates: only a harnessed rider off the still
        // timeout steers.
        if (SteeringPlayer is not IPlayer rider)
            return;
        if (MobBitMask.HasFlag(MobBitmask.NoAi))
            return;
        Yaw = rider.Yaw;
        LookControl.SnapHeadYaw(Yaw);
        Pitch = rider.Pitch;
        var forward = (rider.Input.HasFlag(PlayerInput.Forward) ? 1f : 0) - (rider.Input.HasFlag(PlayerInput.Backward) ? 0.5f : 0);
        var sideways = (rider.Input.HasFlag(PlayerInput.Left) ? 1f : 0) - (rider.Input.HasFlag(PlayerInput.Right) ? 1f : 0);
        var yaw = Yaw * MathF.PI / 180;
        var input = (VectorD)rider.GetLookDirection() * forward + new VectorD(MathF.Cos(yaw) * sideways,
            rider.Input.HasFlag(PlayerInput.Jump) ? 0.5f : 0, MathF.Sin(yaw) * sideways);
        if (input.MagnitudeSquared() > 1)
            input /= input.Magnitude;
        MoveControl.Acceleration = input * (GetAttributeValueDouble("minecraft:generic.flying_speed") * 0.78f);
        Motion *= 0.8;
    }

    // Vanilla's checkRestriction: an unleashed, unridden ghast keeps a home where it is, 64 blocks across for an adult
    // without a harness and 32 otherwise, moving it once the ghast strays 16 blocks past it.
    internal void CheckRestriction()
    {
        if (LeashHolder is not null || Passengers.Count > 0)
            return;

        var radius = !IsBaby && GetEquipment(EquipmentSlot.Body).IsAir ? 64 : 32;
        var block = (Vector)Position.Floor();
        var reach = radius + 16;
        var near = ((VectorD)(HomePosition - block)).MagnitudeSquared() < reach * reach;
        if (!HasHome || !near || radius != HomeRadius)
            SetHomeTo(block, radius);
    }

    // Vanilla's scanPlayerAboveGhast: a player, or what the player rides unless it's a happy ghast, inside the box
    // over the ghast's top that's a block wider on each side and half the ghast's height tall.
    private bool PlayerAbove()
    {
        var box = BoundingBox;
        var minimum = new VectorD(box.Min.X - 1, box.Max.Y - 1.0E-5f, box.Min.Z - 1);
        var maximum = new VectorD(box.Max.X + 1, box.Max.Y + (box.Max.Y - box.Min.Y) / 2, box.Max.Z + 1);
        foreach (var player in Level.Players.Values)
        {
            if (player.GameMode == GameMode.Spectator)
                continue;

            IEntity root = player;
            while (root.Vehicle is IEntity vehicle)
                root = vehicle;
            if (root is HappyGhast)
                continue;

            var position = root.Position;
            if (position.X >= minimum.X && position.X < maximum.X && position.Y >= minimum.Y && position.Y < maximum.Y
                && position.Z >= minimum.Z && position.Z < maximum.Z)
            {
                return true;
            }
        }
        return false;
    }

    internal void SetStillTimeout(int ticks)
    {
        var was = OnStillTimeout;
        stillTimeout = ticks;
        if (was != OnStillTimeout)
            SynchronizeMetadata();
    }

    protected override ValueTask OnDeathAsync(IEntity source)
    {
        if (!GetEquipment(EquipmentSlot.Body).IsAir)
            DropItem(GetEquipment(EquipmentSlot.Body));
        return default;
    }

    public override void Write(INetStreamWriter writer)
    {
        base.Write(writer);
        writer.WriteEntityMetadataType(AgeableMetadataCount, EntityMetadataType.Boolean);
        writer.WriteBoolean(false);
        writer.WriteEntityMetadataType(AgeableMetadataCount + 1, EntityMetadataType.Boolean);
        writer.WriteBoolean(stillTimeout > 0);
    }

    protected override void WriteAdditionalSave(INbtWriter writer)
    {
        writer.WriteInt("still_timeout", stillTimeout);
    }

    protected override void ReadAdditionalSave(NbtCompound tag)
    {
        stillTimeout = tag.TryGetNumber<int>("still_timeout", out var timeout) ? Math.Clamp(timeout, 0, 60) : 0;
    }
}

// A goal that only starts and continues while its condition holds, for the goals only an adult or a ghastling runs.
internal sealed class HappyGhastGoal(Func<bool> condition, Goal inner) : Goal
{
    public override GoalControls Controls => inner.Controls;
    public override bool Interruptible => inner.Interruptible;
    public override bool TickEveryTick => inner.TickEveryTick;
    public override bool CanStart() => condition() && inner.CanStart();
    public override bool CanContinue() => condition() && inner.CanContinue();
    public override ValueTask StartAsync() => inner.StartAsync();
    public override ValueTask TickAsync() => inner.TickAsync();
    public override void Stop() => inner.Stop();
    internal override bool ForgetEvictedEntities(HashSet<IEntity> removed) => inner.ForgetEvictedEntities(removed);
}

/// <summary>
/// Vanilla's GhastMoveControl, careful, for an adult: it holds a wanted position until it gets there or can't, and
/// every few ticks pushes the ghast toward it, unless the still timeout holds the ghast in place. A ghastling moves
/// with its own flying control, whose input an adult keeps.
/// </summary>
internal sealed class HappyGhastMoveControl(HappyGhast ghast, GhastlingMoveControl ghastling) : MoveControl(ghast)
{
    private int floatDuration;

    // Vanilla's MoveControl state, kept by the base: the wanted position while it moves, and its speed modifier.
    internal VectorD? Wanted => ghast.IsBaby ? null : WantedPosition;

    /// <summary>The control vanilla's ghast has at its age: the ghastling's flying control, or this one.</summary>
    internal MoveControl Active => ghast.IsBaby ? ghastling : this;

    /// <summary>
    /// Vanilla's new controls on an age boundary: no move request, and an adult's float timer starting over.
    /// </summary>
    internal void Reset()
    {
        Wait();
        floatDuration = 0;
        ghastling.Reset();
    }

    public override void MoveTo(VectorD position, double speed)
    {
        if (ghast.IsBaby)
        {
            ghastling.MoveTo(position, speed);
            return;
        }
        base.MoveTo(position, speed);
    }

    public override void Stop()
    {
        ghastling.Stop();
        base.Stop();
    }

    /// <summary>Vanilla's <c>setWait</c>: no move request, with the input left as it is.</summary>
    internal void SetWait() => Wait();

    /// <summary>An adult's kept input turned again to the yaw its look control left it at.</summary>
    internal void Turned()
    {
        ghastling.Turned();
        Acceleration = ghastling.Acceleration;
    }

    internal override void Tick()
    {
        if (ghast.IsBaby)
        {
            Wait();
            ghastling.Tick();
            Acceleration = ghastling.Acceleration;

            // The navigator's stuck check reads the speed of the ghast's control.
            Speed = ghastling.Speed;
            return;
        }

        // The input a ghastling left, which vanilla's adult travels on as it fades.
        ghastling.TickKeptInput();
        Acceleration = ghastling.Acceleration;

        // Mob.stopInPlace: no path, no input and no motion.
        if (ghast.OnStillTimeout)
        {
            Wait();
            ((Navigator?)ghast.Navigator)?.Stop();
            ghastling.StopInPlace();
            Acceleration = VectorD.Zero;
            ghast.Motion = VectorD.Zero;
        }

        if (WantedPosition is not VectorD target || floatDuration-- > 0)
            return;

        floatDuration += ghast.Random.Next(5) + 2;
        var travel = target - ghast.Position;
        if (!CanReach(travel))
        {
            Wait();
            return;
        }

        // A player steering moves the ghast on their own client in vanilla, where the server's push never applies.
        // The goals still choose, and the control still draws and checks, as the server's do.
        if (ghast.ControllingPassenger is IPlayer)
            return;

        // Vanilla's GhastMoveControl scales the push by the attribute's double, unlike the float travel speed.
        var speed = ghast.GetAttributeValueDouble("minecraft:generic.flying_speed") * 5.0 / 3.0;
        ghast.Motion += Normalize(travel) * speed;
    }

    // Vec3.normalize: a vector shorter than 1e-5 (as a float) has no direction, so it normalizes to zero.
    private static VectorD Normalize(VectorD vector)
    {
        var length = vector.Magnitude;
        return length < 1.0E-5F ? VectorD.Zero : vector / length;
    }

    // GhastMoveControl.canReach, careful: every block around the box at the destination, and every block the box
    // passes through on the way, is one the ghast may cross. The sweep is sampled every half block.
    private bool CanReach(VectorD travel)
    {
        var box = ghast.BoundingBox;
        var destination = new BoundingBox(box.Min + travel, box.Max + travel);
        var around = new BoundingBox(destination.Min - new VectorD(1, 1, 1), destination.Max + new VectorD(1, 1, 1));
        if (!Blocks(around).All(position => Crossable(position, water: false, lava: false)))
            return false;

        var water = ghast.InWater;
        var lava = ghast.InLava;
        var steps = Math.Max(1, (int)Math.Ceiling(travel.Magnitude * 2));
        for (var step = 1; step <= steps; step++)
        {
            var offset = travel * step / steps;
            var moved = new BoundingBox(box.Min + offset, box.Max + offset);
            foreach (var position in Blocks(moved))
            {
                if (!Inside(box, position) && !Crossable(position, water, lava))
                    return false;
            }
        }
        return true;
    }

    // BlockPos.betweenClosed over the blocks a box touches.
    private static IEnumerable<Vector> Blocks(BoundingBox box)
    {
        var minimum = (Vector)box.Min.Floor();
        var maximum = (Vector)box.Max.Floor();
        for (var x = minimum.X; x <= maximum.X; x++)
        {
            for (var y = minimum.Y; y <= maximum.Y; y++)
            {
                for (var z = minimum.Z; z <= maximum.Z; z++)
                    yield return new Vector(x, y, z);
            }
        }
    }

    private static bool Inside(BoundingBox box, Vector position) =>
        box.Min.X < position.X + 1 && box.Max.X > position.X
        && box.Min.Y < position.Y + 1 && box.Max.Y > position.Y
        && box.Min.Z < position.Z + 1 && box.Max.Z > position.Z;

    // blockTraversalPossible, careful: air, or a block without collision that the ghast doesn't avoid, through water
    // or lava only while it's already in that fluid.
    private bool Crossable(Vector position, bool water, bool lava)
    {
        var block = ghast.Terrain.GetBlock(position);
        if (block is null || block.IsAir)
            return true;
        if (TagsRegistry.Block.HappyGhastAvoids.Entries.Contains(block.RegistryId))
            return false;

        var fluid = WorldData.Fluids.FluidState.Of(block);
        if (fluid.IsWater)
            return water;
        if (fluid.IsLava)
            return lava;
        return BlockCollisionShapes.Get(ghast.Level, position, block).Count == 0;
    }
}

/// <summary>
/// Vanilla's TemptGoal.ForNonPathfinders for an adult: a player within its tempt range (16 blocks, less for a sneaking
/// or invisible player) holding an item that tempts it draws it through its move control, to a random point between it
/// and the player's eyes, until it's within 7 blocks. It calms down for 50 start attempts after.
/// </summary>
internal sealed class HappyGhastTemptGoal(HappyGhast ghast) : Goal
{
    private IPlayer? player;
    private int calmDown;

    public override GoalControls Controls => GoalControls.Move | GoalControls.Look;

    internal override bool ForgetEvictedEntities(HashSet<IEntity> removed)
    {
        if (player is null || !removed.Contains(player))
            return false;

        player = null;
        return true;
    }

    public override bool CanStart()
    {
        if (ghast.IsBaby)
            return false;
        if (calmDown > 0)
        {
            calmDown--;
            return false;
        }

        // TemptGoal's targeting: the tempt range attribute, scaled by how visible the player is, without sight. A
        // range of 0 or less sets no distance limit, as TargetingConditions tests distance only for a positive range.
        var range = ghast.GetAttributeValueDouble("minecraft:tempt_range");
        var candidates = range > 0
            ? ghast.Level.GetPlayersInRange(ghast.Position, (float)Math.Max(range, 2))
            : ghast.Level.Players.Values;
        player = candidates
            .Where(target => target.Health > 0 && target.GameMode != GameMode.Spectator
                && (range <= 0 || TargetVisibility.InRange(ghast, target, range))
                && (ghast.Tempts(target.GetHeldItem()) || ghast.Tempts(target.GetOffHandItem())))
            .MinBy(target => (target.Position - ghast.Position).MagnitudeSquared());
        return player is not null;
    }

    public override ValueTask TickAsync()
    {
        if (player is null)
            return default;

        // TemptGoal.ForNonPathfinders looks a little faster than the head's usual reach.
        ghast.LookControl.LookAt(player, ghast.MaxHeadYawOffset + 20, ghast.MaxHeadPitch);
        if ((player.Position - ghast.Position).MagnitudeSquared() < 49)
        {
            StopMoving();
            return default;
        }

        var eyes = player.Position + new VectorD(0, player.HeadY - player.Position.Y, 0);
        var target = (eyes - ghast.Position) * ghast.Random.NextDouble() + ghast.Position;
        ghast.MoveControl.MoveTo(target, 1);
        return default;
    }

    public override void Stop()
    {
        player = null;
        StopMoving();
        calmDown = 50;
    }

    // ForNonPathfinders' stopNavigation drops the move request and leaves the input it was moving on.
    private void StopMoving()
    {
        if (ghast.MoveControl is HappyGhastMoveControl control)
            control.SetWait();
    }
}

/// <summary>
/// Vanilla's Ghast.RandomFloatAroundGoal with a distance of 16, for an adult: while it has no wanted position, or one
/// under a block or over 60 blocks off, it picks one of 64 random points within 16 blocks on each axis that's inside
/// its home, in air, with a block within 15 blocks in some direction, and drops below the surface to it.
/// </summary>
internal sealed class RandomFloatAroundGoal(HappyGhast ghast, int distanceToBlocks) : Goal
{
    public override bool CanStart()
    {
        if (ghast.IsBaby || ghast.MoveControl is not HappyGhastMoveControl control)
            return false;
        if (control.Wanted is not VectorD wanted)
            return true;

        var distance = (wanted - ghast.Position).MagnitudeSquared();
        return distance < 1 || distance > 3600;
    }

    public override bool CanContinue() => false;

    public override ValueTask StartAsync()
    {
        ghast.MoveControl.MoveTo(SuitableFlyToPosition(), 1);
        return default;
    }

    // Kept public in this class so the replay can check the choice and its draws.
    internal VectorD SuitableFlyToPosition()
    {
        var center = ghast.Position;
        VectorD? result = null;
        for (var attempt = 0; attempt < 64; attempt++)
        {
            result = RandomPosition(center);
            if (ghast.HasHome && !ghast.IsWithinHome(result.Value))
                result = null;
            if (result is VectorD candidate && IsGoodTarget(candidate))
                return candidate;
        }

        var chosen = result ?? RandomPosition(center);
        var block = (Vector)chosen.Floor();
        if (ghast.Level is AbstractLevel level && level.GetLoadedChunk(block.X >> 4, block.Z >> 4) is IChunk chunk)
        {
            var height = chunk.GetHeight(HeightmapType.MotionBlocking, block.X, block.Z);
            if (height < block.Y && height > level.MinY)
                chosen = new VectorD(chosen.X, ghast.Position.Y - Math.Abs(ghast.Position.Y - chosen.Y), chosen.Z);
        }
        return chosen;
    }

    // Three floats, each offsetting the axis by up to 16 blocks either way.
    private VectorD RandomPosition(VectorD center)
    {
        var x = center.X + (ghast.Random.NextSingle() * 2.0f - 1.0f) * 16.0f;
        var y = center.Y + (ghast.Random.NextSingle() * 2.0f - 1.0f) * 16.0f;
        var z = center.Z + (ghast.Random.NextSingle() * 2.0f - 1.0f) * 16.0f;
        return new VectorD(x, y, z);
    }

    private bool IsGoodTarget(VectorD target)
    {
        if (distanceToBlocks <= 0)
            return true;

        var block = (Vector)target.Floor();
        if (!IsAir(block))
            return false;

        Vector[] directions = [Vector.Down, Vector.Up, new(0, 0, -1), new(0, 0, 1), new(-1, 0, 0), new(1, 0, 0)];
        foreach (var direction in directions)
        {
            for (var distance = 1; distance < distanceToBlocks; distance++)
            {
                if (!IsAir(block + direction * distance))
                    return true;
            }
        }
        return false;
    }

    private bool IsAir(Vector position) => ghast.Terrain.GetBlock(position) is not IBlock block || block.IsAir;
}
