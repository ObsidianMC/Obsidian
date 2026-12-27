using Obsidian.API.AI;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.Entities.AI;
using Obsidian.Entities.AI.Brain;
using Obsidian.Nbt;
using Obsidian.Nbt.Interfaces;
using Obsidian.WorldData;

namespace Obsidian.Entities;

/// <summary>
/// A creaking, run by vanilla's creaking brain (<see cref="CreakingAi"/>) rather than goals; plugin goals still run on
/// it. A player's look wakes it, and while it's awake it stands frozen as long as a player without a gaze disguise looks
/// at it. Its teammates' looks do neither.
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

    // The player inventory's slot for what's on the head.
    private const int HelmetSlot = 5;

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

    // Whether a target event's handler took the creaking out of the level this tick began in, killed it or disabled its
    // AI, as its look check changed its target: the rest of the tick then leaves it alone.
    private bool takenAway;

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

    private protected override bool TickEndedEarly => takenAway;

    // Vanilla's CreakingJumpControl: a creaking that can't move doesn't jump, and jumps once it can if it was asked to.
    private protected override void TickSpeciesAi() =>
        JumpControl.Held = !CanMove;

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
        takenAway = false;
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
        if (takenAway)
            return;

        if (HomePosition is { } position && (Position - (VectorD)position).MagnitudeSquared() > 1024)
            MoveControl.MoveTo((VectorD)position, 1);
    }

    // The head of vanilla's Creaking.aiStep: whether the players its last scan found let it move, and the sound of
    // each change. Freezing stops it in place, falling included.
    private async ValueTask UpdateWatchedAsync()
    {
        var wasActive = Active;
        var canMove = await CheckCanMoveAsync();
        if (takenAway)
            return;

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

        PauseGoalsWhileFrozen();
    }

    // The creaking has no goals of its own, so this stops the ones plugins gave it, as its brain's controls stop.
    private void PauseGoalsWhileFrozen()
    {
        if (!CanMove)
            GoalController?.Pause();
        else if (GoalController is GoalSelector { IsPaused: true } goals)
            goals.Resume();
    }

    // Vanilla's Creaking.checkCanMove, over the players of the last scan (up to 20 ticks old) in their order, nearest
    // first: a player it may attack, not on its team, who looks at it wakes it within 12 blocks, and freezes it while
    // it's active unless they wear a gaze disguise. It goes dormant once none of them is such a player, looking or not.
    // A player who left the level since the scan is skipped.
    private async ValueTask<bool> CheckCanMoveAsync()
    {
        if (!MemoryStore.TryGet(VanillaMemories.NearestPlayers, out var players))
            players = [];

        var hasPotentialTarget = false;
        foreach (var player in players)
        {
            if (!IsStillInLevel(player)
                || !CombatBehaviors.CanAttack(this, player)
                || VanillaSensor.IsTeammate(this, player))
            {
                continue;
            }

            hasPotentialTarget = true;
            var lookCounts = !Active || !WearsGazeDisguise(player);
            if (!lookCounts || !IsWatchedBy(player))
                continue;

            if (Active)
                return false;

            // A handler that cancels the target or sets another leaves the creaking dormant this tick; a player still
            // looking at it asks again next tick.
            if ((player.Position - Position).MagnitudeSquared() < WakeDistance * WakeDistance)
                return !await TryActivateAsync(player);
        }

        if (!hasPotentialTarget && Active)
            await DeactivateAsync();

        return true;
    }

    private bool IsStillInLevel(IPlayer player) =>
        Level is AbstractLevel level && ReferenceEquals(level.FindEntity(player.Uuid), player);

    // Whether the item on the player's head hides their look from an active creaking, as a carved pumpkin does.
    private static bool WearsGazeDisguise(IPlayer player) =>
        player.Inventory.GetItem(HelmetSlot) is { Count: > 0 } helmet
        && TagsRegistry.Item.GazeDisguiseEquipment.Entries.Contains(helmet.Holder.Id);

    // Wakes for a player once they're its target.
    private async ValueTask<bool> TryActivateAsync(IPlayer player)
    {
        if (!await TryChangeWatchedTargetAsync(player, TargetReason.Provoked))
            return false;

        PlayMobSound("activate");
        Active = true;
        return true;
    }

    // Goes dormant once its target is gone; a handler that keeps the target, or sets another, keeps it awake.
    private async ValueTask DeactivateAsync()
    {
        if (!await TryChangeWatchedTargetAsync(null, TargetReason.Forgotten))
            return;

        PlayMobSound("deactivate");
        Active = false;
    }

    // Changes the target unless a handler cancels it or sets another one, and notes whether a handler took the
    // creaking away meanwhile.
    private async ValueTask<bool> TryChangeWatchedTargetAsync(IPlayer? target, TargetReason reason)
    {
        var level = Level;
        if (await TryChangeTargetAsync(target, reason, TargetRevision))
            return true;

        takenAway = !CanGoOnIn(level);
        return false;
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

            // It doesn't jump as it tears down, whether the request was held while it was frozen or made this tick.
            JumpControl.Held = false;
            JumpControl.Cancel();
        }
        return base.Travel();
    }

    // A plugin's melee goal attacks through this: the swing, then the hit.
    protected internal override async ValueTask PerformMeleeAttackAsync(IEntity target)
    {
        if (!CanAttackNow(target))
            return;

        SwingForAttack(InteractionHand.MainHand);
        await PerformBrainMeleeAttackAsync(target);
    }

    private bool CanAttackNow(IEntity target) => CanMove && !TearingDown && target is ILiving;

    /// <summary>
    /// Vanilla's <c>Creaking.doHurtTarget</c>: the attack event, the hit, and the attack sound when the hit landed.
    /// </summary>
    internal override async ValueTask PerformBrainMeleeAttackAsync(IEntity target)
    {
        if (!CanAttackNow(target))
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
