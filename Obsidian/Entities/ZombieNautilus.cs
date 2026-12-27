using Obsidian.API.AI;
using Obsidian.API.Inventory;
using Obsidian.Entities.AI;
using Obsidian.Nbt;
using Obsidian.Nbt.Interfaces;
using Obsidian.WorldData;

namespace Obsidian.Entities;

[MinecraftEntity("minecraft:zombie_nautilus")]
public sealed partial class ZombieNautilus : Nautilus
{
    public int Variant { get; set; }
    public ZombieNautilus() => Type = EntityType.ZombieNautilus;
    public override bool IsBaby { get => false; set { } }
    internal override bool CanBreed => false;
    internal override bool Hostile => true;
    internal override bool PanicsWhenHurt => false;
    protected override string? SoundName => "zombie_nautilus";
    private protected override string SwimSound => "minecraft:entity.zombie_nautilus.swim";

    protected override void ConfigureAi(IAiBuilder ai)
    {
        ai.Goals.Add(1, "minecraft:melee_attack", new MeleeAttackGoal(this, 1.2));
        ai.Goals.Add(3, "minecraft:tempt", new TemptGoal(this, CanEat, 1.25));
        ai.Goals.Add(6, "minecraft:random_stroll", new RandomStrollGoal(this, 0.5));
        ai.Goals.Add(7, "minecraft:look_at_player", new LookAtPlayerGoal(this, 6));
        ai.Goals.Add(8, "minecraft:random_look_around", new RandomLookAroundGoal(this));
        // Vanilla's ZombieNautilus has no HurtByTargetGoal; Obsidian's stands in for its own targeting and
        // alerts its type, as it always has.
        ai.TargetGoals.Add(
            1,
            "minecraft:hurt_by_target",
            new HurtByTargetGoal(this) { AlertsOthers = true });
        ai.TargetGoals.Add(
            2,
            "minecraft:nearest_attackable_target",
            new NearestAttackableTargetGoal(
                this,
                entity => Owner == Guid.Empty && entity is IPlayer && IsInRange(entity, 16)));
    }

    protected override async ValueTask TickMobAsync()
    {
        await base.TickMobAsync();
        if (Owner != Guid.Empty)
            AttackTarget = null;
        if (Level.LevelData.Difficulty == Difficulty.Peaceful && Owner == Guid.Empty)
        {
            await RemoveAsync();
            return;
        }
        if (!InWater && Level.MonstersBurn((Vector)Position.Floor()) &&
            !Level.LevelData.Raining && Terrain.GetSkyLight((Vector)EyePosition.Floor()) == 15 && GetEquipment(EquipmentSlot.Body).IsAir)
        {
            Ignite(8);
        }
    }

    public override void Write(INetStreamWriter writer)
    {
        base.Write(writer);
        writer.WriteEntityMetadataType(NautilusMetadataCount, EntityMetadataType.ZombieNautilusVariant);
        writer.WriteVarInt(Variant);
    }

    protected override void WriteAdditionalSave(INbtWriter writer)
    {
        base.WriteAdditionalSave(writer);
        writer.WriteString("variant", Variant == 1 ? "minecraft:warm" : "minecraft:temperate");
    }

    protected override void ReadAdditionalSave(NbtCompound tag)
    {
        base.ReadAdditionalSave(tag);
        Variant = tag.TryGetTagValue<string>("variant", out var variant) && variant == "minecraft:warm" ? 1 : 0;
    }
}
