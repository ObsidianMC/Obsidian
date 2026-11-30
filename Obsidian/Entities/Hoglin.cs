using Obsidian.API.AI;
using Obsidian.API.Inventory;
using Obsidian.Entities.AI;
using Obsidian.Nbt;
using Obsidian.Nbt.Interfaces;
using Obsidian.WorldData;

namespace Obsidian.Entities;

[MinecraftEntity("minecraft:hoglin")]
public sealed partial class Hoglin : FarmAnimal
{
    private long wanderRepellentTick = long.MinValue;
    private Vector? wanderRepellent;

    internal override float GetWalkTargetValue(Vector position)
    {
        if (wanderRepellentTick != AiTick)
        {
            wanderRepellentTick = AiTick;
            wanderRepellent = FindWanderRepellent();
        }
        if (wanderRepellent is Vector repellent &&
            ((VectorD)position - (VectorD)repellent).MagnitudeSquared() < 64)
            return -1;
        return Terrain.GetBlock(position - Vector.Up)?.RegistryId == BlockIds.CrimsonNylium ? 10 : 0;
    }

    private Vector? FindWanderRepellent()
    {
        var origin = (Vector)Position.Floor();
        // The sensor's search bounds and Manhattan tie order. Brain sensor timing remains separate work.
        for (var distance = 0; distance <= 20; distance++)
        {
            for (var x = -Math.Min(8, distance); x <= Math.Min(8, distance); x++)
            {
                var reachY = Math.Min(4, distance - Math.Abs(x));
                for (var y = -reachY; y <= reachY; y++)
                {
                    var z = distance - Math.Abs(x) - Math.Abs(y);
                    if (z > 8)
                        continue;
                    var point = origin + new Vector(x, y, z);
                    if (IsWanderRepellent(point))
                        return point;
                    if (z != 0)
                    {
                        point.Z = origin.Z - z;
                        if (IsWanderRepellent(point))
                            return point;
                    }
                }
            }
        }
        return null;
    }

    private bool IsWanderRepellent(Vector point) => Terrain.GetBlock(point) is IBlock block &&
        TagsRegistry.Block.HoglinRepellents.Entries.Contains(block.RegistryId);

    public bool IsImmuneToZombification { get; set; }
    public bool CannotBeHunted { get; set; }
    internal int TimeInOverworld { get; set; }
    public Hoglin() => Type = EntityType.Hoglin;
    internal override bool PanicsWhenHurt => false;
    protected override bool CanDespawn => true;
    protected override string? SoundName => "hoglin";
    protected override SoundCategory MobSoundCategory => SoundCategory.Hostile;
    protected override int GetExperienceReward() => IsBaby ? 0 : 5;
    protected override bool CanEat(ItemStack? item) => item is { Count: > 0, Holder.Id: ItemIds.CrimsonFungus };

    private bool IsConverting => !IsImmuneToZombification &&
        !Level.PiglinsSafe((Vector)Position.Floor());

    protected override void ConfigureAi(IAiBuilder ai)
    {
        base.ConfigureAi(ai);
        ai.Goals.Add(1, "minecraft:hoglin_avoid_fungus", new HoglinAvoidFungusGoal(this));
        ai.Goals.Add(
            1,
            "minecraft:avoid_entity",
            new AvoidEntityGoal(
                this,
                target => IsBaby && ReferenceEquals(target, LastAttacker) && AiTick - LastHurtTick < 100, 8, 1.3f));
        ai.Goals.Add(3, "minecraft:hoglin_melee", new HoglinMeleeGoal(this));
        // Vanilla's hoglins and zoglins have no HurtByTargetGoal; Obsidian's stands in for their own targeting and
        // alerts their type, as it always has.
        ai.TargetGoals.Add(1, "minecraft:hurt_by_target", new HurtByTargetGoal(this) { AlertsOthers = true });
        ai.TargetGoals.Add(
            2,
            "minecraft:nearest_attackable_target",
            new NearestAttackableTargetGoal(this, target => !IsBaby && LoveTicks == 0 &&
                Level.LevelData.Difficulty != Difficulty.Peaceful && target is IPlayer));
    }

    protected override async ValueTask TickMobAsync()
    {
        await base.TickMobAsync();
        if (MobBitMask.HasFlag(MobBitmask.NoAi))
            return;
        if (!IsConverting)
        {
            TimeInOverworld = 0;
            return;
        }
        if (++TimeInOverworld > 300)
        {
            PlayMobSound("converted_to_zombified");
            if (await ConvertToAsync(EntityType.Zoglin) is not Zoglin zoglin)
                return;
            zoglin.AddPotionEffect((int)PotionEffect.Nausea - 1, 200);
        }
    }

    protected internal override ValueTask PerformMeleeAttackAsync(IEntity target) => HoglinAttack.PerformAsync(this, target, IsBaby);

    protected override ValueTask OnDeathAsync(IEntity source)
    {
        this.DropVanillaLoot(source);
        return default;
    }

    public override void Write(INetStreamWriter writer)
    {
        base.Write(writer);
        writer.WriteEntityMetadataType(AgeableMetadataCount, EntityMetadataType.Boolean);
        writer.WriteBoolean(IsImmuneToZombification);
    }

    protected override void WriteAdditionalSave(INbtWriter writer)
    {
        writer.WriteBool("IsImmuneToZombification", IsImmuneToZombification);
        writer.WriteBool("CannotBeHunted", CannotBeHunted);
        writer.WriteInt("TimeInOverworld", TimeInOverworld);
    }

    protected override void ReadAdditionalSave(NbtCompound tag)
    {
        IsImmuneToZombification = tag.TryGetBool("IsImmuneToZombification", out var immune) && immune;
        CannotBeHunted = tag.TryGetBool("CannotBeHunted", out var hunted) && hunted;
        TimeInOverworld = Math.Max(0, tag.TryGetNumber<int>("TimeInOverworld", out var ticks) ? ticks : 0);
    }
}

internal sealed class HoglinMeleeGoal(Hoglin hoglin) : MeleeAttackGoal(hoglin)
{
    private bool CanAttack => hoglin.Level.LevelData.Difficulty != Difficulty.Peaceful || hoglin.AttackTarget is not IPlayer;
    public override bool CanStart() => CanAttack && base.CanStart();
    public override bool CanContinue() => CanAttack && base.CanContinue();
}

internal sealed class HoglinAvoidFungusGoal(Hoglin hoglin) : NavigationGoal(hoglin, 1.3f)
{
    private VectorD destination;

    public override bool CanStart()
    {
        if (hoglin.Random.Next(20) != 0)
            return false;
        var origin = (Vector)hoglin.Position.Floor();
        for (var x = -8; x <= 8; x++)
        {
            for (var y = -4; y <= 4; y++)
            {
                for (var z = -8; z <= 8; z++)
                {
                    var point = origin + new Vector(x, y, z);
                    if (hoglin.Terrain.GetBlock(point)?.RegistryId != BlockIds.WarpedFungus ||
                        RandomPosition.Find(hoglin, 8, (VectorD)point) is not VectorD away ||
                                (away - (VectorD)point).MagnitudeSquared() <= (hoglin.Position - (VectorD)point).MagnitudeSquared())
                    {
                        continue;
                    }

                    destination = away;
                    return true;
                }
            }
        }
        return false;
    }

    public override async ValueTask StartAsync()
    {
        await hoglin.ChangeTargetAsync(null, TargetReason.Forgotten);
        MoveTo(destination);
    }

    public override bool CanContinue() => Navigation.IsNavigating;
}

[MinecraftEntity("minecraft:zoglin")]
public sealed partial class Zoglin : PathfinderMob, IAgeable
{
    internal override float GetWalkTargetValue(Vector position) => -WalkLightValue(position);

    public Zoglin() => Type = EntityType.Zoglin;
    public bool IsBaby { get; set; }
    protected override float DimensionScale => IsBaby ? 0.5f : 1;
    protected override bool UsesAi => true;
    internal override bool Hostile => true;
    protected override string? SoundName => "zoglin";
    protected override SoundCategory MobSoundCategory => SoundCategory.Hostile;
    protected override int GetExperienceReward() => 5;

    protected override void ConfigureAi(IAiBuilder ai)
    {
        ai.Goals.Add(1, "minecraft:float", new FloatGoal(this));
        ai.Goals.Add(2, "minecraft:melee_attack", new MeleeAttackGoal(this));
        ai.Goals.Add(7, "minecraft:random_stroll", new RandomStrollGoal(this, 1));
        ai.Goals.Add(8, "minecraft:look_at_player", new LookAtPlayerGoal(this, 8));
        ai.Goals.Add(9, "minecraft:random_look_around", new RandomLookAroundGoal(this));
        // Vanilla's hoglins and zoglins have no HurtByTargetGoal; Obsidian's stands in for their own targeting and
        // alerts their type, as it always has.
        ai.TargetGoals.Add(1, "minecraft:hurt_by_target", new HurtByTargetGoal(this) { AlertsOthers = true });
        ai.TargetGoals.Add(
            2,
            "minecraft:nearest_attackable_target",
            new NearestAttackableTargetGoal(
                this,
                target => target is Living && target.Type is not (EntityType.Zoglin or EntityType.Creeper)));
    }

    protected internal override ValueTask PerformMeleeAttackAsync(IEntity target) => HoglinAttack.PerformAsync(this, target, IsBaby);

    protected override ValueTask OnDeathAsync(IEntity source)
    {
        this.DropVanillaLoot(source);
        return default;
    }

    public override void Write(INetStreamWriter writer)
    {
        base.Write(writer);
        writer.WriteEntityMetadataType(16, EntityMetadataType.Boolean);
        writer.WriteBoolean(IsBaby);
    }

    protected override void WriteAdditionalSave(INbtWriter writer) => writer.WriteBool("IsBaby", IsBaby);
    protected override void ReadAdditionalSave(NbtCompound tag) => IsBaby = tag.TryGetBool("IsBaby", out var baby) && baby;
}

internal static class HoglinAttack
{
    internal static async ValueTask PerformAsync(Mob mob, IEntity target, bool baby)
    {
        mob.SendEntityEvent(4);
        mob.PlayMobSound("attack");
        var strength = mob.AttackDamage;
        var damage = baby ? 0.5f : strength / 2 + mob.Random.Next(Math.Max(1, (int)strength));
        if (target is IPlayer)
        {
            damage = mob.Level.LevelData.Difficulty switch
            {
                Difficulty.Peaceful => 0,
                Difficulty.Easy => MathF.Min(damage / 2 + 1, damage),
                Difficulty.Hard => damage * 1.5f,
                _ => damage
            };
        }

        var health = target.Health;
        await target.DamageAsync(mob, damage);
        if (baby || target.Health >= health || target is not Entity entity)
            return;
        var resistance = entity.GetAttributeValueDouble("minecraft:generic.knockback_resistance");
        var knockback = mob.GetAttributeValueDouble("minecraft:generic.attack_knockback") - resistance;
        var delta = target.Position - mob.Position;
        var distance = Math.Sqrt(delta.X * delta.X + delta.Z * delta.Z);
        if (knockback <= 0 || distance < 0.0001f)
            return;
        var angle = mob.Random.Next(-10, 11) * Math.PI / 180;
        var force = knockback * (mob.Random.NextSingle() * 0.5f + 0.2f);
        entity.Motion += new VectorD((delta.X * Math.Cos(angle) - delta.Z * Math.Sin(angle)) / distance * force,
            knockback * mob.Random.NextSingle() * 0.5f, (delta.X * Math.Sin(angle) + delta.Z * Math.Cos(angle)) / distance * force);
    }
}
