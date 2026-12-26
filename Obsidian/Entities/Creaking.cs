using Obsidian.API.AI;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.Entities.AI.Brain;
using Obsidian.Nbt;
using Obsidian.Nbt.Interfaces;
using Obsidian.WorldData;

namespace Obsidian.Entities;

/// <summary>
/// A creaking, run by vanilla's creaking brain (<see cref="CreakingAi"/>) rather than goals; plugin goals still run on
/// it. A player's look wakes it, and while it's awake it stands frozen as long as a player looks at it.
/// </summary>
[MinecraftEntity("minecraft:creaking")]
public sealed partial class Creaking : PathfinderMob
{
    // How near a player's look wakes it.
    private const double WakeDistance = 12;

    // The least cosine between a player's look and the creaking that counts as looking at it, and how far a look
    // reaches.
    private const double GazeCone = 0.5;
    private const double SightDistance = 128;

    // Vanilla's Creaking.getAmbientSound: none while active.
    protected internal override string? AmbientSound => Active ? null : base.AmbientSound;

    internal override float GetWalkTargetValue(Vector position) =>
        0;

    /// <summary>Whether it may move: false while it's active and a player looks at it.</summary>
    public bool CanMove { get; private set; } = true;

    /// <summary>Whether a player's look woke it; it goes dormant once no player it may attack is near.</summary>
    public bool Active { get; private set; }

    public bool TearingDown { get; private set; }

    /// <summary>The creaking heart it's bound to, if any.</summary>
    public new Vector? HomePosition { get; set; }

    private int teardownTicks;

    /// <summary>
    /// Vanilla's <c>isInWater</c>, which a tick updates as it starts and, for a creaking then out of the water, again
    /// after its move, so it stays true on the tick the creaking rises out.
    /// </summary>
    internal bool TouchingWater { get; private set; }

    private bool checkedWater;

    public Creaking()
    {
        Type = EntityType.Creaking;
        IsFireImmune = true;
    }

    protected override bool UsesAi => true;
    protected override bool CanDespawn => HomePosition == null;

    // Like vanilla, a creaking bound to its heart stays out of portals.
    internal override bool CanUsePortals => HomePosition == null;
    internal override bool Hostile => true;
    internal override bool PanicsWhenHurt => false;
    protected override string? SoundName => "creaking";
    protected override SoundCategory MobSoundCategory => SoundCategory.Hostile;

    // Vanilla's Creaking.getHurtSound: a monster's, or its sway while it's bound to a heart.
    private protected override string HurtSound =>
        HomePosition is null ? "minecraft:entity.hostile.hurt" : "minecraft:entity.creaking.sway";

    // Vanilla's creaking has no goals: its brain runs it, and its navigation floats.
    protected override void ConfigureAi(IAiBuilder ai)
    {
        NavigationBackend.CanFloat = true;
        Brain = CreakingAi.CreateBrain(this);
    }

    private protected override bool BrainRuns => !TearingDown;

    private protected override void UpdateBrainActivity(MobBrain brain) => CreakingAi.UpdateActivity(this, brain);

    // Vanilla's creaking controls tick only while it can move, and it refuses knockback while it can't.
    private protected override bool ControlsRun => CanMove && !TearingDown;

    internal override bool RefusesKnockback => !CanMove;

    private protected override bool TurnsBody => CanMove;

    // Vanilla's CreakingJumpControl: a creaking that can't move stops jumping.
    private protected override void TickSpeciesAi()
    {
        if (!CanMove)
            JumpControl.Cancel();
    }

    // Vanilla's Mob.finalizeSpawn, from the level's random.
    protected override void FinalizeSpawn()
    {
        if (Level is AbstractLevel level)
            FinalizeMobSpawnFromLevel(level.GrowthRandom);
    }

    // A spawner's creaking from bare spawn data finalizes from the random the spawner draws from.
    internal override SpawnCompanions FinalizeBareSpawn(AbstractLevel level, IRandomSource random)
    {
        FinalizeMobSpawnFromLevel(random);
        return default;
    }

    protected override bool CanTakeDamage(IEntity? source)
    {
        if (HomePosition == null)
            return true;
        if (source is IPlayer { GameMode: GameMode.Creative })
            return true;
        if (!TearingDown && !ReferenceEquals(source, this))
        {
            SendEntityEvent(66);
            PlayMobSound("sway");
        }
        return false;
    }

    protected override async ValueTask TickMobAsync()
    {
        if (Level.LevelData.Difficulty == Difficulty.Peaceful)
        {
            await RemoveAsync();
            return;
        }
        UpdateWaterContact();
        if (HomePosition is { } home && Terrain.GetBlock(home)?.RegistryId != BlockIds.CreakingHeart)
            TearingDown = true;

        if (TearingDown)
        {
            if (teardownTicks++ == 0)
            {
                SendEntityEvent(61);
                SynchronizeMetadata();
            }
            if (teardownTicks >= 45)
                await RemoveAsync();
            return;
        }
        if (MobBitMask.HasFlag(MobBitmask.NoAi))
            return;

        await UpdateWatchedAsync();
        if (HomePosition is { } position && (Position - (VectorD)position).MagnitudeSquared() > 1024)
            MoveControl.MoveTo((VectorD)position, 1);
    }

    // The head of vanilla's Creaking.aiStep: whether the players its last scan found let it move, and the sound of
    // each change. Freezing stops it in place, falling included.
    private async ValueTask UpdateWatchedAsync()
    {
        var wasActive = Active;
        var canMove = await CheckCanMoveAsync();
        if (canMove != CanMove)
        {
            if (!canMove)
                StopInPlace();

            PlayMobSound(canMove ? "unfreeze" : "freeze");
            CanMove = canMove;
            SynchronizeMetadata();
        }
        else if (Active != wasActive)
        {
            SynchronizeMetadata();
        }
    }

    // Vanilla's Creaking.checkCanMove, over the players of the last scan (up to 20 ticks old) in their order, nearest
    // first: a player it may attack who looks at it freezes it while it's active, and wakes it within 12 blocks. It
    // goes dormant once none of them is a player it may attack.
    private async ValueTask<bool> CheckCanMoveAsync()
    {
        if (!MemoryStore.TryGet(VanillaMemories.NearestPlayers, out var players))
            players = [];

        var hasPotentialTarget = false;
        foreach (var player in players)
        {
            if (!CombatBehaviors.CanAttack(this, player))
                continue;

            hasPotentialTarget = true;
            if (!IsWatchedBy(player))
                continue;

            if (Active)
                return false;

            // A handler cancelling the target leaves the creaking dormant this tick; a player still looking at it
            // wakes it next tick.
            if ((player.Position - Position).MagnitudeSquared() < WakeDistance * WakeDistance)
                return !await TryActivateAsync(player);
        }

        if (!hasPotentialTarget && Active)
            await DeactivateAsync();

        return true;
    }

    private async ValueTask<bool> TryActivateAsync(IPlayer player)
    {
        if (!await ChangeTargetAsync(player, TargetReason.Provoked))
            return false;

        PlayMobSound("activate");
        Active = true;
        return true;
    }

    private async ValueTask DeactivateAsync()
    {
        await ChangeTargetAsync(null, TargetReason.Forgotten);
        PlayMobSound("deactivate");
        Active = false;
    }

    // Vanilla's isLookingAtMe as the creaking asks it: the player's look is within 60 degrees of the creaking's eyes,
    // its feet or the point between them, at any distance, and nothing with a visual shape is in the way within 128
    // blocks.
    private bool IsWatchedBy(IPlayer player)
    {
        var eyes = PlayerBase.EyePosition(player);
        var look = (VectorD)player.GetLookDirection();
        var lookLength = look.Magnitude;
        double[] heights =
        [
            EyePosition.Y,
            Position.Y + 0.5 * AttributeScale,
            (EyePosition.Y + Position.Y) / 2,
        ];

        foreach (var height in heights)
        {
            var gazed = new VectorD(Position.X, height, Position.Z);
            var direction = gazed - eyes;
            var along = look.X * direction.X + look.Y * direction.Y + look.Z * direction.Z;
            if (along / (lookLength * direction.Magnitude) > GazeCone && IsInPlainSight(eyes, gazed))
                return true;
        }

        return false;
    }

    private bool IsInPlainSight(VectorD eyes, VectorD gazed) =>
        (gazed - eyes).MagnitudeSquared() <= SightDistance * SightDistance
        && Terrain.RaycastVisual(eyes, gazed, out var unloaded) is null
        && !unloaded;

    // Vanilla's Mob.stopInPlace.
    private void StopInPlace()
    {
        NavigationBackend.Stop();
        MoveControl.ClearInput();
        MoveControl.Speed = 0;
        Motion = VectorD.Zero;
    }

    // Vanilla's Entity.move checks for water again after moving a mob that was out of it.
    private protected override ValueTask AfterTravelAsync()
    {
        if (Alive && !TouchingWater)
            UpdateWaterContact();

        return default;
    }

    // A creaking coming into water splashes, but not on its first tick.
    private void UpdateWaterContact()
    {
        var inWater = InWater;
        if (inWater && !TouchingWater && checkedWater)
            Splash();

        TouchingWater = inWater;
        checkedWater = true;
    }

    // Vanilla's Entity.doWaterSplashEffect: a splash as loud as the creaking moved (sideways counting a fifth), a
    // generic one from a quarter on, then the bubbles and drops around it, which clients draw themselves. The draws
    // are vanilla's from the mob's random, whose later draws depend on them: two floats for the pitch, three doubles a
    // bubble and two a drop.
    private void Splash()
    {
        var moved = Position - LastPosition;
        var speed = Math.Sqrt(moved.X * moved.X * 0.2f + moved.Y * moved.Y + moved.Z * moved.Z * 0.2f);
        var volume = Math.Min(1, (float)speed * 0.2f);
        var pitch = 1 + (Random.NextSingle() - Random.NextSingle()) * 0.4f;
        var sound = volume < 0.25f ? "minecraft:entity.hostile.splash" : "minecraft:entity.generic.splash";
        PlaySound(sound, volume, pitch);

        var particles = (int)Math.Ceiling(1 + Dimension.Width * 20);
        for (var draw = 0; draw < particles * 5; draw++)
        {
            Random.NextDouble();
        }

        if (Level is AbstractLevel level)
            level.EmitGameEvent(MobGameEvent.Splash, Position, this);
    }

    protected override VectorD Travel()
    {
        if (TearingDown)
        {
            MoveControl.Stop();
            Motion = new VectorD(0, Motion.Y, 0);
        }
        return base.Travel();
    }

    /// <summary>
    /// Vanilla's <c>Creaking.doHurtTarget</c>: the attack event, the hit, and the attack sound when the hit landed.
    /// The brain's melee behaviour swings the arm.
    /// </summary>
    protected internal override async ValueTask PerformMeleeAttackAsync(IEntity target)
    {
        if (!CanMove || TearingDown || target is not ILiving)
            return;

        SendEntityEvent(4);
        if (await HurtTargetAsync(target))
            PlayMobSound("attack");
    }

    public override void Write(INetStreamWriter writer)
    {
        base.Write(writer);
        writer.WriteEntityMetadataType(16, EntityMetadataType.Boolean);
        writer.WriteBoolean(CanMove);
        writer.WriteEntityMetadataType(17, EntityMetadataType.Boolean);
        writer.WriteBoolean(Active);
        writer.WriteEntityMetadataType(18, EntityMetadataType.Boolean);
        writer.WriteBoolean(TearingDown);
        writer.WriteEntityMetadataType(19, EntityMetadataType.OptionalBlockPos);
        writer.WriteOptional(HomePosition);
    }

    protected override void WriteAdditionalSave(INbtWriter writer)
    {
        if (HomePosition is { } home)
            writer.WriteArray("home_pos", new[] { home.X, home.Y, home.Z });
    }

    protected override void ReadAdditionalSave(NbtCompound tag)
    {
        if (tag.TryGetTag<NbtArray<int>>("home_pos", out var home) && home.Count == 3)
        {
            var values = home.GetArray();
            HomePosition = new Vector(values[0], values[1], values[2]);
    }
}
}
