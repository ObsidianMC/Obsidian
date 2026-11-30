using Obsidian.API.AI;
using Obsidian.Entities.AI;

namespace Obsidian.Entities;

[MinecraftEntity("minecraft:blaze")]
public sealed partial class Blaze : PathfinderMob
{
    internal override float GetWalkTargetValue(Vector position) =>
        -WalkLightValue(position);

    internal bool Charged { get; set; }
    private int heightOffsetTicks;
    private float heightOffset;
    public Blaze()
    {
        Type = EntityType.Blaze;
        SetPathfindingMalus(AI.PathType.WATER, -1);
        SetPathfindingMalus(AI.PathType.LAVA, 8);
        SetPathfindingMalus(AI.PathType.FIRE_IN_NEIGHBOR, 0);
        SetPathfindingMalus(AI.PathType.FIRE, 0);
    }

    protected override bool UsesAi => true;
    internal override bool Hostile => true;
    protected override bool TakesFallDamage => false;
    protected override bool WaterSensitive => true;
    protected override string? SoundName => "blaze";
    protected override SoundCategory MobSoundCategory => SoundCategory.Hostile;
    protected override int GetExperienceReward() => 10;

    protected override void ConfigureAi(IAiBuilder ai)
    {
        ai.Goals.Add(4, "minecraft:blaze_attack", new BlazeAttackGoal(this));
        ai.Goals.Add(5, "minecraft:water_avoiding_random_stroll", new WaterAvoidingRandomStrollGoal(this, 1, 0));
        ai.Goals.Add(6, "minecraft:look_at_player", new LookAtPlayerGoal(this, 8));
        ai.Goals.Add(7, "minecraft:random_look_around", new RandomLookAroundGoal(this));
        // Vanilla's Blaze.registerGoals: HurtByTargetGoal with setAlertOthers().
        ai.TargetGoals.Add(
            1,
            "minecraft:hurt_by_target",
            new HurtByTargetGoal(this) { AlertsOthers = true });
        ai.TargetGoals.Add(
            2,
            "minecraft:nearest_attackable_target",
            new NearestAttackableTargetGoal(this, target => target is IPlayer));
    }

    protected override ValueTask TickMobAsync()
    {
        if (!MobBitMask.HasFlag(MobBitmask.NoAi))
        {
            if (--heightOffsetTicks <= 0)
            {
                heightOffsetTicks = 100;
                heightOffset = 0.5f + Random.NextSingle() * 4;
            }
            if (AttackTarget is { } target && target.Position.Y + target.Dimension.Height * 0.85f > EyePosition.Y + heightOffset)
                Motion = new VectorD(Motion.X, Motion.Y + (0.3f - Motion.Y) * 0.3f, Motion.Z);
        }
        return default;
    }

    protected override VectorD Travel()
    {
        if (Motion.Y < 0)
            Motion = new VectorD(Motion.X, Motion.Y * 0.6f, Motion.Z);
        return base.Travel();
    }

    protected override ValueTask OnDeathAsync(IEntity source)
    {
        this.DropVanillaLoot(source);
        return default;
    }

    public override void Write(INetStreamWriter writer)
    {
        base.Write(writer);
        writer.WriteEntityMetadataType(16, EntityMetadataType.Byte);
        writer.WriteByte((byte)(Charged ? 1 : 0));
    }
}

internal sealed class BlazeAttackGoal(Blaze blaze) : NavigationGoal(blaze, 1)
{
    private int cooldown;
    private int step;
    private int unseenTicks;
    public override GoalControls Controls => GoalControls.Move | GoalControls.Look;
    public override bool TickEveryTick => true;
    public override bool CanStart() => blaze.AttackTarget is { } target && blaze.IsValidTarget(target);

    public override ValueTask StartAsync()
    {
        step = 0;
        cooldown = 0;
        unseenTicks = 0;
        return default;
    }

    public override void Stop()
    {
        base.Stop();
        blaze.Charged = false;
        blaze.SynchronizeMetadata();
    }

    public override async ValueTask TickAsync()
    {
        cooldown--;
        var target = blaze.AttackTarget!;
        blaze.LookControl.LookAt(target);
        var visible = blaze.CanSee(target);
        unseenTicks = visible ? 0 : unseenTicks + 1;
        var distance = (target.Position - blaze.Position).MagnitudeSquared();
        if (distance < 4)
        {
            if (visible && cooldown <= 0)
            {
                cooldown = 20;
                await blaze.PerformMeleeAttackAsync(target);
            }
            MoveTo(target);
            return;
        }
        if (distance < blaze.FollowDistance * blaze.FollowDistance && visible)
        {
            Navigation.Stop();
            if (cooldown > 0)
                return;
            step++;
            if (step == 1)
            {
                cooldown = 60;
                blaze.Charged = true;
                blaze.SynchronizeMetadata();
            }
            else if (step <= 4)
            {
                cooldown = 6;
                var spread = Math.Sqrt(Math.Sqrt(distance)) * 0.5f;
                var direction = target.Position + new VectorD(0, target.Dimension.Height * 0.5f, 0) - blaze.EyePosition;
                direction += new VectorD((blaze.Random.NextSingle() - blaze.Random.NextSingle()) * spread, 0,
                    (blaze.Random.NextSingle() - blaze.Random.NextSingle()) * spread);
                blaze.PlayMobSound("shoot");
                blaze.Level.SpawnEntity(new MobProjectile(blaze, EntityType.SmallFireball, blaze.EyePosition, direction));
            }
            else
            {
                cooldown = 100;
                step = 0;
                blaze.Charged = false;
                blaze.SynchronizeMetadata();
            }
        }
        else if (unseenTicks < 5)
        {
            MoveTo(target);
        }
    }
}
