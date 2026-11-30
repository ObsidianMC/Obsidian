using Obsidian.API.AI;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.Entities.AI;
using Obsidian.WorldData;
using Obsidian.WorldData.Structures;

namespace Obsidian.Entities;

[MinecraftEntity("minecraft:silverfish")]
public sealed partial class Silverfish : PathfinderMob
{
    internal override float GetWalkTargetValue(Vector position)
    {
        var host = Terrain.GetBlock(position - Vector.Up)?.RegistryId;
        var infestable = host is BlockIds.Stone or BlockIds.Cobblestone or BlockIds.StoneBricks
            or BlockIds.MossyStoneBricks or BlockIds.CrackedStoneBricks or BlockIds.ChiseledStoneBricks
            or BlockIds.Deepslate;
        return infestable ? 10 : -WalkLightValue(position);
    }

    // Vanilla's silverfish sets itself up only as every mob does: Mob.finalizeSpawn, from the level's random.
    internal override SpawnCompanions FinalizeBareSpawn(AbstractLevel level, IRandomSource random)
    {
        FinalizeMobSpawnFromLevel(random);
        return default;
    }

    private int wakeTicks;
    private static readonly Vector[] directions = [new(1, 0, 0), new(-1, 0, 0), new(0, 1, 0), new(0, -1, 0), new(0, 0, 1), new(0, 0, -1)];
    public Silverfish() => Type = EntityType.Silverfish;
    protected override bool UsesAi => true;
    internal override bool Hostile => true;
    protected override string? SoundName => "silverfish";
    protected override SoundCategory MobSoundCategory => SoundCategory.Hostile;
    protected override int GetExperienceReward() => 5;
    protected override void ConfigureAi(IAiBuilder ai)
    {
        ai.Goals.Add(1, "minecraft:float", new FloatGoal(this));
        ai.Goals.Add(4, "minecraft:melee_attack", new MeleeAttackGoal(this));
        ai.Goals.Add(5, "minecraft:random_stroll", new RandomStrollGoal(this, 1));
        // Vanilla's Silverfish.registerGoals: HurtByTargetGoal with setAlertOthers().
        ai.TargetGoals.Add(
            1,
            "minecraft:hurt_by_target",
            new HurtByTargetGoal(this) { AlertsOthers = true });
        ai.TargetGoals.Add(
            2,
            "minecraft:nearest_attackable_target",
            new NearestAttackableTargetGoal(this, entity => entity is IPlayer));
    }
    protected override ValueTask OnHurtAsync(IEntity source)
    {
        if (wakeTicks == 0 && !ReferenceEquals(source, this))
            wakeTicks = 20;
        return default;
    }
    protected override async ValueTask TickMobAsync()
    {
        if (MobBitMask.HasFlag(MobBitmask.NoAi))
            return;
        var origin = (Vector)Position.Floor();
        if (wakeTicks > 0 && --wakeTicks == 0)
        {
            for (var y = 0; y <= 5; y++)
            {
                for (var x = -10; x <= 10; x++)
                {
                    for (var z = -10; z <= 10; z++)
                    {
                        for (var sign = -1; sign <= 1; sign += 2)
                        {
                            if (y == 0 && sign == 1) continue;
                            var point = new Vector(origin.X + x, origin.Y + y * sign, origin.Z + z);
                            if (Terrain.GetBlock(point) is not { } block || !block.UnlocalizedName.StartsWith("minecraft:infested_", StringComparison.Ordinal))
                                continue;
                            if (Level.LevelData.GetBooleanRule("mob_griefing"))
                            {
                                // Vanilla destroyBlock(pos, true, this): infested blocks drop only with Silk Touch.
                                Level.DestroyBlock(point, dropItems: true, this);
                                SpawnFromBlock(Level, point);
                            }
                            else if (BlockStateParser.TryParse("minecraft:" + block.UnlocalizedName[19..]) is { } host)
                            {
                                foreach (var property in BlockStateProperties.GetProperties(block)) host = host.WithProperty(property.Key, property.Value);
                                await Level.SetBlockAsync(point, host, true);
                            }
                            if (Random.Next(2) == 0) return;
                        }
                    }
                }
            }
        }
        if (AttackTarget == null && AiTick - LastHurtTick > 100 && Level.LevelData.GetBooleanRule("mob_griefing") && Random.Next(10) == 0)
        {
            var offset = directions[Random.Next(directions.Length)];
            var point = new Vector(origin.X + offset.X, origin.Y + offset.Y, origin.Z + offset.Z);
            var block = Terrain.GetBlock(point);
            if (block != null && BlockStateParser.TryParse("minecraft:infested_" + block.UnlocalizedName[10..]) is { } infested)
            {
                foreach (var property in BlockStateProperties.GetProperties(block))
                    infested = infested.WithProperty(property.Key, property.Value);
                await Level.SetBlockAsync(point, infested, true);
                await RemoveAsync();
            }
        }
    }
    internal static void SpawnFromBlock(ILevel level, Vector point)
    {
        if (level.LevelData.Difficulty != Difficulty.Peaceful)
            level.SpawnEntity(new Silverfish { Level = level, EntityId = Server.GetNextEntityId(), Position = (VectorD)point + 0.5f });
    }
}
