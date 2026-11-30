using Obsidian.API.AI;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.Entities.AI;
using Obsidian.WorldData;

namespace Obsidian.Entities;

[MinecraftEntity("minecraft:breeze")]
public sealed partial class Breeze : PathfinderMob
{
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

    public Breeze() => Type = EntityType.Breeze;
    protected override bool UsesAi => true;
    internal override bool Hostile => true;
    internal override bool PanicsWhenHurt => false;
    protected override string? SoundName => "breeze";
    protected override SoundCategory MobSoundCategory => SoundCategory.Hostile;
    protected override bool CanTakeDamage(IEntity? source) => source is not Breeze;
    protected override int GetExperienceReward() => 10;

    protected override void ConfigureAi(IAiBuilder ai)
    {
        ai.Goals.Add(0, "minecraft:float", new FloatGoal(this));
        ai.Goals.Add(1, "minecraft:breeze_attack", new BreezeAttackGoal(this));
        ai.Goals.Add(6, "minecraft:random_stroll", new RandomStrollGoal(this, 0.6));
        ai.Goals.Add(8, "minecraft:look_at_player", new LookAtPlayerGoal(this, 8));
        ai.Goals.Add(9, "minecraft:random_look_around", new RandomLookAroundGoal(this));
        // Vanilla's Breeze has no HurtByTargetGoal; Obsidian's stands in for its own targeting and
        // alerts its type, as it always has.
        ai.TargetGoals.Add(
            1,
            "minecraft:hurt_by_target",
            new HurtByTargetGoal(this) { AlertsOthers = true });
        ai.TargetGoals.Add(
            2,
            "minecraft:nearest_attackable_target",
            new NearestAttackableTargetGoal(this, entity => entity is IPlayer || entity.Type == EntityType.IronGolem));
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

    internal void SetAttackPose(Pose pose)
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
        breeze.SetAttackPose(Pose.Standing);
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
                breeze.SetAttackPose(Pose.Standing);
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
                breeze.SetAttackPose(Pose.LongJumper);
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
                breeze.SetAttackPose(Pose.Standing);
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
                    breeze.SetAttackPose(Pose.Inhaling);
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
            breeze.SetAttackPose(Pose.Shooting);
            phaseTicks = 0;
        }
        else if (distance > 16 || !breeze.CanSee(target))
        {
            breeze.SetAttackPose(Pose.Sliding);
            MoveTo(target);
        }
        return default;
    }
}
