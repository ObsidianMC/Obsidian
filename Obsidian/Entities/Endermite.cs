using Obsidian.API.AI;
using Obsidian.Entities.AI;
using Obsidian.Nbt;
using Obsidian.Nbt.Interfaces;

namespace Obsidian.Entities;

[MinecraftEntity("minecraft:endermite")]
public sealed partial class Endermite : PathfinderMob
{
    internal override float GetWalkTargetValue(Vector position) =>
        -WalkLightValue(position);

    private const int MaximumLifetime = 2400;
    public int Lifetime { get; internal set; }
    public Endermite() => Type = EntityType.Endermite;
    protected override bool UsesAi => true;
    internal override bool Hostile => true;
    protected override string? SoundName => "endermite";
    protected override SoundCategory MobSoundCategory => SoundCategory.Hostile;
    protected override int GetExperienceReward() => 3;

    protected override void ConfigureAi(IAiBuilder ai)
    {
        ai.Goals.Add(1, "minecraft:float", new FloatGoal(this));
        ai.Goals.Add(2, "minecraft:melee_attack", new MeleeAttackGoal(this));
        ai.Goals.Add(3, "minecraft:water_avoiding_random_stroll", new WaterAvoidingRandomStrollGoal(this, 1));
        ai.Goals.Add(7, "minecraft:look_at_player", new LookAtPlayerGoal(this, 8));
        ai.Goals.Add(8, "minecraft:random_look_around", new RandomLookAroundGoal(this));
        // Vanilla's Endermite.registerGoals: HurtByTargetGoal with setAlertOthers().
        ai.TargetGoals.Add(
            1,
            "minecraft:hurt_by_target",
            new HurtByTargetGoal(this) { AlertsOthers = true });
        ai.TargetGoals.Add(
            2,
            "minecraft:nearest_attackable_target",
            new NearestAttackableTargetGoal(this, target => target is IPlayer));
    }

    protected override ValueTask TickMobAsync() => !PersistenceRequired && ++Lifetime >= MaximumLifetime ? RemoveAsync() : default;
    protected override void WriteAdditionalSave(INbtWriter writer) => writer.WriteInt("Lifetime", Lifetime);
    protected override void ReadAdditionalSave(NbtCompound tag) =>
        Lifetime = Math.Max(0, tag.TryGetNumber<int>("Lifetime", out var lifetime) ? lifetime : 0);
}
