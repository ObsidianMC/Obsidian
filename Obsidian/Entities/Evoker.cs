using Obsidian.API.AI;
using Obsidian.Entities.AI;
using Obsidian.Nbt;
using Obsidian.Nbt.Interfaces;

namespace Obsidian.Entities;

[MinecraftEntity("minecraft:evoker")]
public sealed partial class Evoker : PathfinderMob
{
    internal override float GetWalkTargetValue(Vector position) =>
        -WalkLightValue(position);

    private int spellTicks;
    private byte spell;
    private int warmup;
    private long nextFangs;
    private long nextSummon;
    private long nextWololo;
    private Sheep? sheep;
    public Evoker() => Type = EntityType.Evoker;
    protected override bool UsesAi => true;
    internal override bool Hostile => true;
    protected override string? SoundName => "evoker";
    protected override SoundCategory MobSoundCategory => SoundCategory.Hostile;
    protected override int GetExperienceReward() => 10;

    protected override void ConfigureAi(IAiBuilder ai)
    {
        ai.Goals.Add(0, "minecraft:float", new FloatGoal(this));
        ai.Goals.Add(1, "minecraft:evoker_casting", new EvokerCastingGoal(this));
        ai.Goals.Add(2, "minecraft:avoid_entity", new AvoidEntityGoal(this, target => target is IPlayer, 8, 1));
        ai.Goals.Add(8, "minecraft:random_stroll", new RandomStrollGoal(this, 0.6f));
        ai.Goals.Add(9, "minecraft:look_at_player", new LookAtPlayerGoal(this, 3));
        ai.Goals.Add(10, "minecraft:random_look_around", new RandomLookAroundGoal(this));
        // Vanilla's Evoker.registerGoals: HurtByTargetGoal(Raider.class) with setAlertOthers().
        ai.TargetGoals.Add(
            1,
            "minecraft:hurt_by_target",
            new HurtByTargetGoal(this) { AlertsOthers = true, IgnoresDamageFrom = HurtByTargetGoal.Raiders });
        ai.TargetGoals.Add(
            2,
            "minecraft:nearest_attackable_target",
            new NearestAttackableTargetGoal(this, target => target is IPlayer));
        ai.TargetGoals.Add(
            3,
            "minecraft:nearest_attackable_target_villager",
            new NearestAttackableTargetGoal(
                this,
                target => target.Type is EntityType.Villager or EntityType.IronGolem or EntityType.WanderingTrader));
    }

    internal bool Casting => spellTicks > 0;

    protected override async ValueTask TickMobAsync()
    {
        if (MobBitMask.HasFlag(MobBitmask.NoAi))
            return;
        if (spellTicks > 0)
        {
            if (warmup > 0 && --warmup == 0)
            {
                if (spell == 1 && AttackTarget is { } target && IsValidTarget(target))
                {
                    CastFangs(target);
                }
                else if (spell == 2)
                {
                    await SummonVexesAsync();
                }
                else if (spell == 3 && sheep is { Alive: true, IsRemoved: false, Color: 11 } && sheep.Level == Level)
                {
                    sheep.Color = 14;
                    sheep.SynchronizeMetadata();
                }
                PlayMobSound("cast_spell");
            }
            if (--spellTicks == 0)
            {
                spell = 0;
                sheep = null;
                SynchronizeMetadata();
            }
            return;
        }
        if (AttackTarget is { } enemy && IsValidTarget(enemy))
        {
            if (AiTick >= nextSummon && Random.Next(1, 9) > GetEntitiesNear(16).OfType<Vex>().Count())
            {
                nextSummon = AiTick + 340;
                BeginSpell(2, 100, 20, "prepare_summon");
            }
            else if (AiTick >= nextFangs)
            {
                nextFangs = AiTick + 100;
                BeginSpell(1, 40, 20, "prepare_attack");
            }
        }
        else if (AiTick >= nextWololo)
        {
            nextWololo = AiTick + 140;
            var candidates = GetEntitiesNear(16).OfType<Sheep>().Where(candidate => candidate.Color == 11 && Math.Abs(candidate.Position.Y - Position.Y) <= 4).ToArray();
            if (candidates.Length > 0)
            {
                sheep = candidates[Random.Next(candidates.Length)];
                BeginSpell(3, 60, 40, "prepare_wololo");
            }
        }
    }

    private void BeginSpell(byte kind, int duration, int delay, string sound)
    {
        spell = kind;
        spellTicks = duration;
        warmup = delay;
        SynchronizeMetadata();
        PlayMobSound(sound);
    }

    private async ValueTask SummonVexesAsync()
    {
        var level = Level;
        for (var i = 0; i < 3; i++)
        {
            // A handler of a vex's target event may have killed the evoker or moved it; then it summons no more.
            if (!Alive || IsRemoved || !ReferenceEquals(Level, level))
                return;

            var point = (Vector)Position.Floor() + new Vector(Random.Next(-2, 3), 1, Random.Next(-2, 3));
            var vex = (Vex)Level.GetNewEntitySpawner().WithEntityType(EntityType.Vex).AtPosition(new VectorD(point.X + 0.5, point.Y, point.Z + 0.5)).Spawn();
            vex.OwnerUuid = Uuid;
            vex.BoundPosition = point;
            vex.LifeTicks = 20 * Random.Next(30, 120);
            await vex.ChangeTargetAsync(AttackTarget, TargetReason.OwnerTarget);
        }
    }

    private void CastFangs(IEntity target)
    {
        var angle = Math.Atan2(target.Position.Z - Position.Z, target.Position.X - Position.X);
        var minY = Math.Min(Position.Y, target.Position.Y);
        var maxY = Math.Max(Position.Y, target.Position.Y) + 1;
        if ((target.Position - Position).MagnitudeSquared() < 9)
        {
            for (var i = 0; i < 5; i++)
                SpawnFang(Position.X + Math.Cos(angle + i * Math.PI * 0.4) * 1.5, Position.Z + Math.Sin(angle + i * Math.PI * 0.4) * 1.5, minY, maxY, angle + i * Math.PI * 0.4, 0);
            for (var i = 0; i < 8; i++)
                SpawnFang(Position.X + Math.Cos(angle + i * Math.PI * 0.25 + 1.256637) * 2.5, Position.Z + Math.Sin(angle + i * Math.PI * 0.25 + 1.256637) * 2.5, minY, maxY, angle + i * Math.PI * 0.25 + 1.256637, 3);
        }
        else
        {
            for (var i = 0; i < 16; i++)
                SpawnFang(Position.X + Math.Cos(angle) * 1.25 * (i + 1), Position.Z + Math.Sin(angle) * 1.25 * (i + 1), minY, maxY, angle, i);
        }
    }

    private void SpawnFang(double x, double z, double minY, double maxY, double angle, int delay)
    {
        for (var y = (int)Math.Floor(maxY); y >= (int)Math.Floor(minY) - 1; y--)
        {
            var ground = Terrain.GetBlock(new Vector((int)Math.Floor(x), y - 1, (int)Math.Floor(z)));
            if (ground == null || ground.IsLiquid || !BlockCollisionShapes.Get(ground).Any(box => box.Max.Y >= 1))
                continue;
            var block = Terrain.GetBlock(new Vector((int)Math.Floor(x), y, (int)Math.Floor(z)));
            if (block == null)
                return;
            var shapes = BlockCollisionShapes.Get(block);
            var height = shapes.Count == 0 ? 0 : shapes.Max(box => box.Max.Y);
            Level.SpawnEntity(new EvokerFangs
            {
                Level = Level,
                EntityId = Server.GetNextEntityId(),
                Position = new VectorD(x, y + height, z),
                Yaw = (float)(angle * 180 / Math.PI),
                Warmup = delay,
                OwnerUuid = Uuid
            });
            return;
        }
    }

    protected override ValueTask OnDeathAsync(IEntity source)
    {
        DropItem(ItemsRegistry.TotemOfUndying);
        if (source is IPlayer)
            DropItem(ItemsRegistry.Emerald, Random.Next(2));
        return default;
    }

    public override void Write(INetStreamWriter writer)
    {
        base.Write(writer);
        writer.WriteEntityMetadataType(16, EntityMetadataType.Boolean);
        writer.WriteBoolean(false);
        writer.WriteEntityMetadataType(17, EntityMetadataType.Byte);
        writer.WriteByte(spell);
    }

    protected override void WriteAdditionalSave(INbtWriter writer) => writer.WriteInt("SpellTicks", spellTicks);
    protected override void ReadAdditionalSave(NbtCompound tag) => spellTicks = Math.Clamp(tag.TryGetNumber<int>("SpellTicks", out var ticks) ? ticks : 0, 0, 100);
}

internal sealed class EvokerCastingGoal(Evoker evoker) : Goal
{
    public override GoalControls Controls => GoalControls.Move | GoalControls.Look;
    public override bool TickEveryTick => true;
    public override bool CanStart() => evoker.Casting;

    public override ValueTask StartAsync()
    {
        ((Navigator)evoker.Navigator!).Stop();
        evoker.MoveControl.Stop();
        return default;
}

    public override ValueTask TickAsync()
    {
        if (evoker.AttackTarget is { } target)
            evoker.LookControl.LookAt(target);
        return default;
    }
}
