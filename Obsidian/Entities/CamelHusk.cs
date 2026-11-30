using Obsidian.API.AI;
using Obsidian.API.Inventory;
using Obsidian.Entities.AI;

namespace Obsidian.Entities;

[MinecraftEntity("minecraft:camel_husk")]
public sealed partial class CamelHusk : Camel
{
    public CamelHusk() => Type = EntityType.CamelHusk;
    protected override string? SoundName => "camel_husk";
    protected override bool CanDespawn => true;
    internal override float ChargeSpeedModifier => 4;

    protected override string? GetEquipSound(EquipmentSlot slot, ItemStack item) =>
        slot == EquipmentSlot.Saddle ? "minecraft:entity.camel_husk.saddle" : base.GetEquipSound(slot, item);

    internal override bool CanBreed => false;
    internal override bool CanMateWith(Animal mate) => false;
    protected override bool CanEat(ItemStack? item) => item is { Count: > 0 } && TagsRegistry.Item.CamelHuskFood.Entries.Contains(item.Holder.Id);
    protected override void ConfigureAi(IAiBuilder ai)
    {
        ai.Goals.Add(0, "minecraft:float", new FloatGoal(this));
        ai.Goals.Add(1, "minecraft:panic", new PanicGoal(this, 1.2));
        ai.Goals.Add(3, "minecraft:tempt", new TemptGoal(this, CanEat, 1.25));
        ai.Goals.Add(5, "minecraft:camel_sit", new CamelSitGoal(this));
        ai.Goals.Add(6, "minecraft:random_stroll", new RandomStrollGoal(this, 1));
        ai.Goals.Add(7, "minecraft:look_at_player", new LookAtPlayerGoal(this, 6));
        ai.Goals.Add(8, "minecraft:random_look_around", new RandomLookAroundGoal(this));
    }
    internal override void BeginPlayerInteraction(IPlayer player)
    {
        if (player.GameMode != GameMode.Spectator)
            PersistenceRequired = true;
    }

    internal override async ValueTask<bool> FeedAsync(IPlayer player, InteractionHand hand, bool secondaryAction)
    {
        if (!Alive || IsRemoved || player.Health <= 0 || player.Level != Level || player.GameMode == GameMode.Spectator ||
            !IsInRange(player, 4) || !CanSee(player))
        {
            return false;
        }

        if (secondaryAction && !IsBaby)
            return await base.FeedAsync(player, hand, secondaryAction);

        SetSitting(false);
        var item = hand == InteractionHand.OffHand ? player.GetOffHandItem() : player.GetHeldItem();
        if (CanEat(item))
        {
            if (Health >= GetAttributeValue("minecraft:generic.max_health"))
                return false;
            Health = Math.Min(GetAttributeValue("minecraft:generic.max_health"), Health + 2);
            await ConsumeInteractionItemAsync(player, hand);
            SynchronizeMetadata();
            return true;
        }
        return await base.FeedAsync(player, hand, secondaryAction);
    }
    protected override async ValueTask OnDeathAsync(IEntity source)
    {
        await base.OnDeathAsync(source);
        DropItem(ItemsRegistry.RottenFlesh, Random.Next(3));
    }
}
