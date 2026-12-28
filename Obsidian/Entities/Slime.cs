using Obsidian.API.AI;
using Obsidian.Entities.AI;
using Obsidian.WorldData;

namespace Obsidian.Entities;

[MinecraftEntity("minecraft:slime")]
public partial class Slime : CubeMob
{
    // Vanilla's slimes and magma cubes make no ambient sound.
    protected internal override string? AmbientSound => null;

    private int size = 1;
    private long nextAttack;

    // Whether the slime stood on the ground when its last tick ended: it squishes on the tick this turns true.
    private bool wasOnGround;

    public Slime()
    {
        Type = EntityType.Slime;
        MoveControl = new SlimeMoveControl(this);
    }
    public override int Size
    {
        get => size;
        set
        {
            size = Math.Clamp(value, 1, 127);
            TryUpdateAttribute("minecraft:generic.max_health", size * size);
            TryUpdateAttribute("minecraft:generic.movement_speed", 0.2f + 0.1f * size);
            TryUpdateAttribute("minecraft:generic.attack_damage", size);
        }
    }
    protected override bool UsesAi => true;
    internal override bool Hostile => true;
    protected virtual bool CanDamageOnContact => Size > 1;
    internal virtual int JumpDelayMultiplier => 1;
    protected override float DimensionScale => Size;
    protected override string? SoundName => "slime";
    protected override SoundCategory MobSoundCategory => SoundCategory.Hostile;
    protected override int GetExperienceReward() => Size;

    protected override void FinalizeSpawn()
    {
        if (Level is not AbstractLevel level)
            return;

        var growthChance = 0.5f * SpecialDifficulty;
        var random = level.GrowthRandom;
        (double FollowBonus, bool LeftHanded) draws;
        int exponent;
        lock (random)
        {
            // Vanilla's order: the base mob's draws, then the size's, all from the level's random.
            draws = DrawMobSpawn(random);
            exponent = random.NextInt(3);
            if (exponent < 2 && random.NextFloat() < growthChance)
                exponent++;
        }

        Size = 1 << exponent;
        Health = Size * Size;
        ApplyMobSpawnDraws(draws);
    }

    private protected override async ValueTask AfterTravelAsync()
    {
        await base.AfterTravelAsync();

        var onGround = MovementFlags.HasFlag(MovementFlags.OnGround);
        if (onGround && !wasOnGround)
            Squish();

        wasOnGround = onGround;
    }

    private void Squish()
    {
        // Vanilla draws an angle and a distance for each landing particle on the server too, where none is shown.
        // The draws are kept so the slime's later decisions stay on vanilla's sequence.
        var particles = Dimension.Width * 2 * 16;
        for (var index = 0; index < particles; index++)
        {
            Random.NextSingle();
            Random.NextSingle();
        }

        var small = Size == 1 ? "_small" : "";
        var pitch = ((Random.NextSingle() - Random.NextSingle()) * 0.2f + 1) / 0.8f;
        PlaySound($"minecraft:entity.{SoundName}.squish{small}", SoundVolume, pitch);
    }

    protected override void ConfigureAi(IAiBuilder ai)
    {
        ai.Goals.Add(1, "minecraft:float", new FloatGoal(this));
        ai.TargetGoals.Add(
            1,
            "minecraft:nearest_attackable_target",
            new NearestAttackableTargetGoal(
                this,
                entity => entity is IPlayer && Math.Abs(entity.Position.Y - Position.Y) <= 4));
        ai.TargetGoals.Add(
            3,
            "minecraft:nearest_attackable_target_iron_golem",
            new NearestAttackableTargetGoal(this, entity => entity.Type == EntityType.IronGolem));
    }
    protected override async ValueTask TickMobAsync()
    {
        if (Level.LevelData.Difficulty == Difficulty.Peaceful)
        {
            await RemoveAsync();
            return;
        }
        if (CanDamageOnContact && AiTick >= nextAttack && AttackTarget is { } target && IsValidTarget(target) && CanSee(target) &&
            (target.Position - Position).MagnitudeSquared() < MathF.Pow(0.6f * Size, 2) &&
            MobTerrain.Overlaps(Dimension.CreateBBFromPosition(Position), target.Dimension.CreateBBFromPosition(target.Position)))
        {
            nextAttack = AiTick + 10;
            await PerformMeleeAttackAsync(target);
        }
    }
    protected override ValueTask OnDeathAsync(IEntity source)
    {
        DropVanillaLoot(source);
        if (Size == 1)
        {
#pragma warning disable CS0618 // Plugins' slimes may still override it.
            DropSmallLoot();
#pragma warning restore CS0618
        }
        else if (Size > 1)
        {
            var count = Random.Next(2, 5);
            for (var index = 0; index < count; index++)
            {
                var position = Position + new VectorD((index % 2 - 0.5f) * Size / 4, 0.5f, (index / 2 - 0.5f) * Size / 4);
                var child = CreateSplitChild();
                child.Level = Level;
                child.EntityId = Server.GetNextEntityId();
                child.Position = position;
                child.InitializeAi(false);
                child.Size = Size / 2;
                child.Health = child.Size * child.Size;
                child.CustomName = CustomName;
                child.CustomNameVisible = CustomNameVisible;
                child.PersistenceRequired = PersistenceRequired;
                child.MobBitMask = MobBitMask;
                Level.SpawnEntity(child);
            }
        }
        return default;
    }
    protected virtual Slime CreateSplitChild() => new Slime { Level = Level };

    /// <summary>
    /// Called once when a slime of size one dies, after its loot table's drops. What an override drops is added to
    /// those.
    /// </summary>
    [Obsolete("The slime's loot table gives its drops. An override adds to them.")]
    protected virtual void DropSmallLoot()
    {
    }
}

internal sealed class SlimeMoveControl(Slime slime) : MoveControl(slime)
{
    private int jumpDelay;
    private int turnDelay;
    internal override void Tick()
    {
        Stop();
        if (slime.AttackTarget is { } target)
        {
            slime.Yaw = LookControl.RotateTowards(slime.Yaw,
                (float)(Math.Atan2(target.Position.Z - slime.Position.Z, target.Position.X - slime.Position.X) * 180 / Math.PI - 90), 10);
        }
        else if (--turnDelay <= 0)
        {
            turnDelay = slime.Random.Next(40, 100);
            slime.Yaw = slime.Random.Next(360);
        }
        if (slime.MovementFlags.HasFlag(MovementFlags.OnGround))
        {
            if (--jumpDelay > 0)
                return;
            jumpDelay = slime.Random.Next(10, 30) * slime.JumpDelayMultiplier;
            if (slime.AttackTarget != null)
                jumpDelay /= 3;
            slime.JumpControl.Jump();
            slime.PlayMobSound("jump");
        }
        Ride(slime.MovementSpeed);
    }
}
