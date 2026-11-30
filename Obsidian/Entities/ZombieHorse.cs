using Obsidian.API.AI;
using Obsidian.API.Inventory;
using Obsidian.Entities.AI;
using Obsidian.WorldData;

namespace Obsidian.Entities;

[MinecraftEntity("minecraft:zombie_horse")]
public sealed partial class ZombieHorse : AbstractHorse
{
    public ZombieHorse() => Type = EntityType.ZombieHorse;
    protected override bool UsesAi => true;

    private protected override VectorD PassengerAttachmentPoint(int index, Entity passenger, int passengerCount)
    {
        var height = this.IsBaby ? (1.6f - 0.25f) * (double)0.7f : 1.31875f;
        return new VectorD(0, height * this.AttributeScale, 0);
    }

    // Vanilla's ZombieHorse.chargeSpeedModifier: a spear-wielding rider charges at 1.4 times its pace.
    internal override float ChargeSpeedModifier => 1.4f;

    // Vanilla's ZombieHorse.addBehaviourGoals: it floats and follows its food, and never panics.
    protected override void AddBehaviourGoals(IAiBuilder ai)
    {
        ai.Goals.Add(0, "minecraft:float", new FloatGoal(this));
        ai.Goals.Add(3, "minecraft:tempt", new TemptGoal(this, IsFood, 1.25));
    }

    private static bool IsFood(ItemStack? item) =>
        item is { Count: > 0 } && TagsRegistry.Item.ZombieHorseFood.Entries.Contains(item.Holder.Id);

    protected override async ValueTask TickMobAsync()
    {
        await base.TickMobAsync();
        if (Level.MonstersBurn((Vector)Position.Floor()) &&
            !Level.LevelData.Raining && !Level.LevelData.Thundering && !InWater &&
            Random.NextSingle() * 30 < 1.2f && Terrain.GetSkyLight((Vector)EyePosition.Floor()) == 15 &&
            GetEquipment(Obsidian.API.Inventory.EquipmentSlot.Body).IsAir)
        {
            Ignite(8);
        }
    }
}
