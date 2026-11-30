using Obsidian.API.AI;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.Entities.AI;
using Obsidian.WorldData;

namespace Obsidian.Entities;

[MinecraftEntity("minecraft:spider")]
public partial class Spider : PathfinderMob
{
    internal override float GetWalkTargetValue(Vector position) =>
        -WalkLightValue(position);

    private bool climbing;
    public Spider() => Type = EntityType.Spider;
    protected override bool UsesAi => true;
    internal override bool Hostile => true;
    protected override string? SoundName => "spider";
    protected override SoundCategory MobSoundCategory => SoundCategory.Hostile;
    protected override int GetExperienceReward() => 5;

    private protected override VectorD PassengerAttachmentPoint(int index, Entity passenger, int passengerCount) =>
        Type == EntityType.Spider ? new(0, 0.765f * AttributeScale, 0)
            : base.PassengerAttachmentPoint(index, passenger, passengerCount);

    private bool Dark => Math.Max(Terrain.GetBlockLight((Vector)Position.Floor()),
        Math.Max(0, Terrain.GetSkyLight((Vector)Position.Floor()) - (Level.DayTime is >= 12000 and < 23000 ? 11 : 0))) < 8;

    /// <summary>
    /// Vanilla's <c>Spider.finalizeSpawn</c> with the level's random, in vanilla's order: <c>Mob</c>'s spawn draws,
    /// one time in 100 a skeleton riding it (set up as a spawned skeleton is, from the same random), then on hard,
    /// by the special multiplier, one time in ten an effect it keeps for good: speed (two times in five), strength,
    /// regeneration or invisibility.
    /// </summary>
    internal override SpawnCompanions FinalizeBareSpawn(AbstractLevel level, IRandomSource random)
    {
        FinalizeMobSpawnFromLevel(random);
        Skeleton? rider = null;
        if (random.NextInt(100) == 0)
            rider = NewSkeletonJockey(level, random);

        if (level.LevelData.Difficulty == Difficulty.Hard && random.NextFloat() < 0.1f * SpecialDifficulty)
        {
            var effect = random.NextInt(5) switch
            {
                <= 1 => PotionEffect.Speed,
                2 => PotionEffect.Strength,
                3 => PotionEffect.Regeneration,
                _ => PotionEffect.Invisibility
            };
            AddPotionEffect((int)effect - 1, -1, 0, EntityEffectFlags.ShowParticles | EntityEffectFlags.ShowIcon);
        }

        return new(Vehicle: null, Passenger: rider);
    }

    // Vanilla's spider jockey: a skeleton where the spider stands, turned its way, finalized from the level's random,
    // which rides the spider once both are added.
    private Skeleton NewSkeletonJockey(AbstractLevel level, IRandomSource random)
    {
        var skeleton = (Skeleton)Factories.EntitySpawner.CreateMob(level, EntityType.Skeleton)!;
        skeleton.EntityId = Server.GetNextEntityId();
        skeleton.Position = Position;
        skeleton.Yaw = Yaw;
        skeleton.Pitch = 0;
        skeleton.InitializeAi(finalizeSpawn: false);
        skeleton.FinalizeBareSpawn(level, random);
        return skeleton;
    }

    protected override void ConfigureAi(IAiBuilder ai)
    {
        ai.Goals.Add(1, "minecraft:float", new FloatGoal(this));
        ai.Goals.Add(2, "minecraft:spider_leap", new SpiderLeapGoal(this));
        ai.Goals.Add(3, "minecraft:spider_attack", new SpiderAttackGoal(this));
        ai.Goals.Add(5, "minecraft:water_avoiding_random_stroll", new WaterAvoidingRandomStrollGoal(this, 0.8));
        ai.Goals.Add(6, "minecraft:look_at_player", new LookAtPlayerGoal(this, 8));
        ai.Goals.Add(7, "minecraft:random_look_around", new RandomLookAroundGoal(this));
        // Vanilla's Spider.registerGoals: HurtByTargetGoal, alerting no one.
        ai.TargetGoals.Add(1, "minecraft:hurt_by_target", new HurtByTargetGoal(this));
        ai.TargetGoals.Add(
            2,
            "minecraft:nearest_attackable_target",
            new NearestAttackableTargetGoal(
                this,
                entity => Dark && (entity is IPlayer || entity.Type == EntityType.IronGolem)));
    }
    protected override async ValueTask TickMobAsync()
    {
        var value = MovementFlags.HasFlag(MovementFlags.HorizontalCollision);
        if (climbing != value)
        {
            climbing = value;
            SynchronizeMetadata();
        }
        if (!Dark && AttackTarget != null && AiTick - LastHurtTick > 100 && Random.Next(100) == 0)
        {
            // Vanilla's SpiderAttackGoal gives up its target in daylight. The target goals stop, and the target goes
            // through one Forgotten event in place of the clears their stops ask for; cancelled, the spider keeps it.
            TargetGoals.Cancel();
            await ForgetTargetAsync();
        }
    }
    protected override VectorD Travel()
    {
        if (climbing && !MobBitMask.HasFlag(MobBitmask.NoAi))
            Motion = new VectorD(Motion.X, 0.2f, Motion.Z);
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
        writer.WriteByte((byte)(climbing ? 1 : 0));
    }
}

internal sealed class SpiderLeapGoal(Spider spider) : Goal
{
    private int ticks;
    public override GoalControls Controls => GoalControls.Move | GoalControls.Jump;
    public override bool CanStart() => spider.AttackTarget is { } target && spider.IsValidTarget(target) &&
        spider.MovementFlags.HasFlag(MovementFlags.OnGround) &&
        (target.Position - spider.Position).MagnitudeSquared() is >= 4 and <= 16 && spider.Random.Next(5) == 0;
    public override bool CanContinue() => --ticks > 0 && !spider.MovementFlags.HasFlag(MovementFlags.OnGround);
    public override ValueTask StartAsync()
    {
        ticks = 20;
        var direction = spider.AttackTarget!.Position - spider.Position;
        direction.Y = 0;
        if (direction.Magnitude > 0.001f)
            direction /= direction.Magnitude;
        spider.Motion = direction * 0.4f + new VectorD(spider.Motion.X * 0.2f, 0.4f, spider.Motion.Z * 0.2f);
        ((Navigator)spider.Navigator!).Stop();
        return default;
    }
}

internal sealed class SpiderAttackGoal(Spider spider) : MeleeAttackGoal(spider)
{
    public override bool CanStart() => spider.AttackTarget is { } target && spider.IsValidTarget(target);
    public override bool CanContinue() => CanStart();
    public override async ValueTask TickAsync()
    {
        await base.TickAsync();
        if (spider.AttackTarget is { } target && !((Navigator)spider.Navigator!).IsNavigating && !spider.IsWithinMeleeRange(target))
            spider.MoveControl.MoveTo(target.Position, 1);
    }
}
