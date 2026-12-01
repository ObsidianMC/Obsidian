using Obsidian.API.Inventory;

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

    // Vanilla's CamelHusk.isMobControlled: a mob riding up front, such as the husk's parched rider, steers it.
    internal override bool IsMobControlled => Passengers.FirstOrDefault() is Mob;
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
