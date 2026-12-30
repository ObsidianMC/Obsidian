using Obsidian.API.AI;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.Entities.AI;
using Obsidian.Entities.AI.Brain;
using Obsidian.WorldData;

namespace Obsidian.Entities;

/// <summary>
/// A breeze, run by vanilla's breeze brain (<see cref="BreezeAi"/>) rather than goals; plugin goals still run on it.
/// </summary>
[MinecraftEntity("minecraft:breeze")]
public sealed partial class Breeze : PathfinderMob
{
    // The most ticks between two whirl sounds.
    private const int WhirlInterval = 80;

    // How far, in blocks, a fall must go to be heard.
    private const double LandSoundDistance = 3;

    // Vanilla's Breeze.getMaxHeadYRot and getHeadRotSpeed.
    internal override int MaxHeadYawOffset => 30;

    internal override int HeadRotationSpeed => 25;

    internal override float GetWalkTargetValue(Vector position) =>
        -WalkLightValue(position);

    // Vanilla's breeze sets itself up only as every mob does: Mob.finalizeSpawn, from the level's random.
    internal override SpawnCompanions FinalizeBareSpawn(AbstractLevel level, IRandomSource random)
    {
        FinalizeMobSpawnFromLevel(random);
        return default;
    }

    // Only the splash is used: the breeze's swim sound isn't played.
    private readonly WaterMovementSounds waterSounds;

    public Breeze()
    {
        Type = EntityType.Breeze;
        SetPathfindingMalus(PathType.ON_TOP_OF_TRAPDOOR, -1);
        SetPathfindingMalus(PathType.FIRE, -1);
        waterSounds = new WaterMovementSounds(
            this,
            "minecraft:entity.hostile.swim",
            "minecraft:entity.hostile.splash");
    }

    protected override bool UsesAi => true;
    internal override bool Hostile => true;
    internal override bool PanicsWhenHurt => false;
    protected override string? SoundName => "breeze";
    protected override SoundCategory MobSoundCategory => SoundCategory.Hostile;
    protected override bool CanTakeDamage(IEntity? source) => source is not Breeze;
    protected override int GetExperienceReward() => 10;

    // Vanilla's spawn bonus is a modifier on the follow range, which keeps its exact double.
    private protected override bool KeepsExactFollowRange => true;

    // Vanilla plays a breeze's idle sounds only on its clients (Breeze.playAmbientSound), so the server sends none.
    protected internal override string? AmbientSound => null;

    /// <summary>
    /// Vanilla's <c>Breeze.soundTick</c>: the ticks left until the breeze's next whirl sound, 0 on the tick it whirls.
    /// </summary>
    internal int WhirlTimer { get; private set; }

    /// <summary>
    /// Vanilla's <c>Breeze.jumpTrailStartedTick</c>: how many ticks its long jump has trailed particles. Standing,
    /// inhaling and shooting reset it.
    /// </summary>
    internal int TrailTicks { get; private set; }

    /// <summary>
    /// Vanilla's <c>Breeze.getFiringYPosition</c>: the height its wind charges leave from, a little above its middle.
    /// </summary>
    internal double FiringY => Position.Y + Dimension.Height / 2 + 0.3f;

    // Vanilla's Breeze.canAttack: players and iron golems only.
    internal override bool IsValidTarget(IEntity entity) =>
        (entity is IPlayer || entity.Type == EntityType.IronGolem) && base.IsValidTarget(entity);

    // Vanilla's breeze has no goals: its brain runs it.
    protected override void ConfigureAi(IAiBuilder ai)
    {
        // Vanilla's PathNavigation has no speed until its first path.
        NavigationBackend.Speed = 0;
        Brain = BreezeAi.CreateBrain(this);
    }

    private protected override void UpdateBrainActivity(MobBrain brain) => BreezeAi.UpdateActivity(brain);

    public override ValueTask TickAsync()
    {
        // Vanilla's Breeze.tick counts these before the rest of its tick, and while the breeze is dying too.
        if (!IsRemoved)
        {
            TickTrail();
            TickWhirl();
        }

        return base.TickAsync();
    }

    // The water a breeze's tick began in still breaks its fall as it moves out of it.
    internal override bool TouchesWaterForFalls => waterSounds.TouchingWater;

    private protected override void OnTickStarted() => waterSounds.UpdateContact(Motion);

    // Vanilla's LivingEntity.checkFallDamage: a mob that moved while out of the water checks for it again, at the speed
    // it moved with, before gravity.
    private protected override async ValueTask AfterTravelAsync()
    {
        if (Alive && !waterSounds.TouchingWater)
            waterSounds.UpdateContact(Position - LastPosition);

        await base.AfterTravelAsync();
    }

    // The particles are the clients' own. The server only counts the trail, and draws how many particles rise off the
    // ground, one of one, as vanilla's does.
    private void TickTrail()
    {
        switch (Pose)
        {
            case Pose.Standing or Pose.Shooting or Pose.Inhaling:
                TrailTicks = 0;
                Random.Next(1);
                break;
            case Pose.LongJumper:
                TrailTicks++;
                break;
        }
    }

    // The whirl is the clients' own sound too, but its pitch and volume draw from the breeze's random.
    private void TickWhirl()
    {
        if (WhirlTimer == 0)
        {
            WhirlTimer = Random.Next(WhirlInterval) + 1;
            return;
        }

        WhirlTimer--;
        if (WhirlTimer > 0)
            return;

        Random.NextSingle();
        Random.NextSingle();
    }

    // Vanilla's Breeze.causeFallDamage: a fall of over three blocks is heard, though it never hurts.
    internal override ValueTask CauseContactFallAsync(
        double distance,
        float multiplier = 1,
        VectorD? impact = null)
    {
        if (distance > LandSoundDistance)
            PlaySound("minecraft:entity.breeze.land");

        return base.CauseContactFallAsync(distance, multiplier, impact);
    }

    protected override async ValueTask TickMobAsync()
    {
        if (Level.LevelData.Difficulty == Difficulty.Peaceful)
            await RemoveAsync();
    }

    protected override ValueTask OnDeathAsync(IEntity source)
    {
        this.DropVanillaLoot(source);
        return default;
    }

    /// <summary>
    /// Vanilla's <c>LivingEntity.lookAt</c> from the eyes: turns the breeze, its head and its body to a point at once.
    /// </summary>
    internal void Face(VectorD point)
    {
        var offset = point - EyePosition;
        var horizontal = Math.Sqrt(offset.X * offset.X + offset.Z * offset.Z);
        var pitch = (float)-(AI.JavaMath.Atan2(offset.Y, horizontal) * LookControl.DegreesPerRadian);
        var yaw = (float)(AI.JavaMath.Atan2(offset.Z, offset.X) * LookControl.DegreesPerRadian) - 90.0f;

        Pitch = Mth.WrapDegrees(pitch);
        Yaw = Mth.WrapDegrees(yaw);
        LookControl.SnapHeadYaw(Yaw);
    }

    /// <summary>Takes a pose and shows it to the players nearby, unless it's in it already.</summary>
    internal void ChangePose(Pose pose)
    {
        if (Pose == pose)
            return;
        Pose = pose;
        SynchronizeMetadata();
    }
}

internal sealed class BreezeAttackGoal(Breeze breeze) : NavigationGoal(breeze, 1)
{
    private int phaseTicks;
    private int shootCooldown;
    private int jumpCooldown;
    private VectorD jumpVelocity;
    public override GoalControls Controls => GoalControls.Move | GoalControls.Look | GoalControls.Jump;
    public override bool TickEveryTick => true;
    public override bool CanStart() => breeze.AttackTarget is { } target && breeze.IsValidTarget(target);

    public override ValueTask StartAsync()
    {
        phaseTicks = 0;
        shootCooldown = 0;
        jumpCooldown = 10;
        return default;
    }

    public override void Stop()
    {
        base.Stop();
        breeze.ChangePose(Pose.Standing);
    }

    public override ValueTask TickAsync()
    {
        if (breeze.AttackTarget is not { } target)
            return default;
        breeze.LookControl.LookAt(target);
        shootCooldown--;
        jumpCooldown--;
        if (breeze.Pose == Pose.LongJumper)
        {
            if (++phaseTicks > 2 && breeze.MovementFlags.HasFlag(MovementFlags.OnGround))
            {
                breeze.ChangePose(Pose.Standing);
                jumpCooldown = 10;
                shootCooldown = 0;
                phaseTicks = 0;
            }
            return default;
    }
        if (breeze.Pose == Pose.Inhaling)
        {
            if (++phaseTicks >= 10)
            {
                breeze.Motion = jumpVelocity;
                breeze.ChangePose(Pose.LongJumper);
                phaseTicks = 0;
                breeze.PlayMobSound("jump");
            }
            return default;
    }
        if (breeze.Pose == Pose.Shooting)
        {
            if (++phaseTicks == 15 && breeze.CanSee(target))
            {
                var origin = breeze.Position + new VectorD(0, breeze.Dimension.Height * 0.5f + 0.3f, 0);
                var direction = target.Position + new VectorD(0, target.Dimension.Height * 0.5f, 0) - origin;
                var spread = (5 - (int)breeze.Level.LevelData.Difficulty * 4) * 0.0075f;
                if (direction.Magnitude > 0.001f)
                    direction /= direction.Magnitude;
                direction += new VectorD((breeze.Random.NextSingle() - breeze.Random.NextSingle()) * spread,
                    (breeze.Random.NextSingle() - breeze.Random.NextSingle()) * spread,
                    (breeze.Random.NextSingle() - breeze.Random.NextSingle()) * spread);
                breeze.Level.SpawnEntity(new BreezeWindCharge(breeze, origin, direction));
                breeze.PlayMobSound("shoot");
            }
            if (phaseTicks >= 19)
            {
                breeze.ChangePose(Pose.Standing);
                phaseTicks = 0;
                shootCooldown = 10;
            }
            return default;
    }
        var distance = (target.Position - breeze.Position).Magnitude;
        if (jumpCooldown <= 0 && breeze.MovementFlags.HasFlag(MovementFlags.OnGround) && !breeze.InWater && !breeze.InLava && distance > 4)
        {
            var angle = breeze.Random.NextSingle() * MathF.Tau;
            var desired = target.Position + new VectorD(MathF.Cos(angle) * 6, 0, MathF.Sin(angle) * 6);
            var evaluator = new WalkNodeEvaluator(breeze.PathBody);
            if (evaluator.FindGround((int)Math.Floor(desired.X), (int)Math.Floor(desired.Z), desired.Y + 3) is VectorD destination &&
                breeze.Terrain.IsFree(breeze.Dimension.CreateBBFromPosition(destination)) &&
                breeze.Terrain.HasLineOfSight(breeze.EyePosition, destination + new VectorD(0, breeze.EyeHeight, 0)))
            {
                var delta = destination - breeze.Position;
                var horizontal = Math.Sqrt(delta.X * delta.X + delta.Z * delta.Z);
                if (horizontal is > 1 and <= 16)
                {
                    var flightTicks = Math.Clamp(horizontal / 0.7, 8, 20);
                    jumpVelocity = new VectorD(delta.X / flightTicks, delta.Y / flightTicks + 0.04 * flightTicks, delta.Z / flightTicks);
                    Navigation.Stop();
                    breeze.ChangePose(Pose.Inhaling);
                    phaseTicks = 0;
                    breeze.PlayMobSound("inhale");
                    return default;
                }
            }
            jumpCooldown = 20;
        }
        if (distance <= 16 && breeze.CanSee(target) && shootCooldown <= 0)
        {
            Navigation.Stop();
            breeze.ChangePose(Pose.Shooting);
            phaseTicks = 0;
        }
        else if (distance > 16 || !breeze.CanSee(target))
        {
            breeze.ChangePose(Pose.Sliding);
            MoveTo(target);
        }
        return default;
    }
}
