using Obsidian.API.AI;
using Obsidian.Entities.AI;
using Obsidian.WorldData;

namespace Obsidian.Entities;

[MinecraftEntity("minecraft:snow_golem")]
public sealed partial class SnowGolem : PathfinderMob, IShearable
{
    public bool Pumpkin { get; set; } = true;

    public SnowGolem()
    {
        Type = EntityType.SnowGolem;
        PersistenceRequired = true;
    }

    protected override bool UsesAi => true;
    protected override bool WaterSensitive => true;
    protected override bool TakesFallDamage => false;
    protected override string? SoundName => "snow_golem";

    /// <inheritdoc/>
    public bool ReadyForShearing => Alive && Pumpkin;

    /// <summary>Vanilla's <c>SnowGolem.shear</c>: its shearing sound, then its pumpkin.</summary>
    public ValueTask ShearAsync(SoundCategory category)
    {
        Shearing.PlaySound(this, "minecraft:entity.snow_golem.shear", category);
        Pumpkin = false;
        DropItem(ItemsRegistry.CarvedPumpkin, 1);
        SynchronizeMetadata();
        return default;
    }

    protected override void ConfigureAi(IAiBuilder ai)
    {
        ai.Goals.Add(1, "minecraft:snow_golem_attack", new SnowGolemAttackGoal(this));
        ai.Goals.Add(2, "minecraft:water_avoiding_random_stroll",
            new WaterAvoidingRandomStrollGoal(this, 1, 1.0000001E-5f));
        ai.Goals.Add(3, "minecraft:look_at_player", new LookAtPlayerGoal(this, 6));
        ai.Goals.Add(4, "minecraft:random_look_around", new RandomLookAroundGoal(this));
        ai.TargetGoals.Add(
            1,
            "minecraft:nearest_attackable_target",
            new NearestAttackableTargetGoal(this, entity => entity is Mob mob &&
                (mob.Hostile || entity.Type is EntityType.Zombie or EntityType.Husk or EntityType.Skeleton or EntityType.Stray or
                    EntityType.Bogged or EntityType.Parched or EntityType.Creeper or EntityType.Slime), false));
    }

    protected override async ValueTask TickMobAsync()
    {
        var point = (Vector)Position.Floor();
        var temperature = Terrain.GetTemperature(point);
        // Vanilla's snow_golem_melts, which its hot biomes and the nether set.
        if (Level.Gameplay(LevelEnvironment.SnowGolemMelts, point))
            await DamageEnvironmentAsync(1);
        if (!Alive || temperature >= 0.8f || MobBitMask.HasFlag(MobBitmask.NoAi) || !Level.LevelData.GetBooleanRule("mob_griefing"))
            return;
        for (var index = 0; index < 4; index++)
        {
            var snow = (Vector)(Position + new VectorD((index % 2 * 2 - 1) * 0.25f, 0, (index / 2 * 2 - 1) * 0.25f)).Floor();
            if (Terrain.GetBlock(snow)?.IsAir == true && Terrain.GetBlock(new Vector(snow.X, snow.Y - 1, snow.Z)) is { } floor &&
                floor.IsCollisionShapeFullBlock() && !floor.IsLiquid)
            {
                await Level.SetBlockAsync(snow, BlocksRegistry.Snow, true);
            }
        }
    }

    internal override async ValueTask<bool> InteractAsync(IPlayer player, InteractionHand hand)
    {
        if (!Alive || player.Level != Level || player.GameMode == GameMode.Spectator || !IsInRange(player, 3) || !CanSee(player))
            return false;
        var item = hand == InteractionHand.OffHand ? player.GetOffHandItem() : player.GetHeldItem();
        if (Pumpkin && item?.Is(ItemsRegistry.Shears) == true)
        {
            Pumpkin = false;
            DropItem(ItemsRegistry.CarvedPumpkin, 1);
            PlayMobSound("shear");
            await DamageInteractionToolAsync(player, hand);
            SynchronizeMetadata();
            return true;
        }

        return false;
    }

    protected override ValueTask OnDeathAsync(IEntity source)
    {
        DropItem(ItemsRegistry.Snowball, Random.Next(16));
        return default;
    }

    public override void Write(INetStreamWriter writer)
    {
        base.Write(writer);
        writer.WriteEntityMetadataType(16, EntityMetadataType.Byte);
        writer.WriteByte((byte)(Pumpkin ? 16 : 0));
    }
}

internal sealed class SnowGolemAttackGoal(SnowGolem golem) : NavigationGoal(golem, 1.25)
{
    private int cooldown;
    private int seenTicks;
    public override GoalControls Controls => GoalControls.Move | GoalControls.Look;
    public override bool TickEveryTick => true;
    public override bool CanStart() => golem.AttackTarget is { } target && golem.IsValidTarget(target);

    public override ValueTask TickAsync()
    {
        var target = golem.AttackTarget!;
        var visible = golem.CanSee(target);
        seenTicks = visible ? seenTicks + 1 : 0;
        if ((target.Position - golem.Position).MagnitudeSquared() < 100 && seenTicks >= 20)
            Navigation.Stop();
        else
            MoveTo(target);
        golem.LookControl.LookAt(target);
        if (--cooldown <= 0 && visible)
        {
            cooldown = 40;
            var direction = target.Position + new VectorD(0, target.Dimension.Height * 0.85f, 0) - golem.EyePosition;
            direction.Y += Math.Sqrt(direction.X * direction.X + direction.Z * direction.Z) * 0.2f;
            var snowball = new MobProjectile(
                golem, EntityType.Snowball, golem.EyePosition, direction, uncertainty: 12);
            golem.Level.SpawnEntity(snowball);
            golem.PlayMobSound("shoot");
        }
        return default;
    }

    public override ValueTask StartAsync()
    {
        cooldown = 40;
        seenTicks = 0;
        return default;
}
}
