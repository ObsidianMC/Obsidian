using Obsidian.API.Inventory;
using Obsidian.Entities.AI;
using Obsidian.Nbt;
using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.WorldData;

namespace Obsidian.Entities;

// What a villager carries: which items it wants, how it picks them up, and their save.
public sealed partial class Villager
{
    internal static readonly int Farmer = Array.IndexOf(Professions, "farmer");

    // How far to look for items to pick up: past the corners of an adult's box and its reach around them.
    private const float PickupSearch = 4;

    // Vanilla's requested items of the farmer, the only profession with any.
    private static readonly ImmutableArray<int> farmerItems =
        [ItemIds.Wheat, ItemIds.WheatSeeds, ItemIds.BeetrootSeeds, ItemIds.BoneMeal];

    // Vanilla's Villager.hasExcessFood and wantsMoreFood, in what the food it carries is worth.
    private const int ExcessFood = 24;
    private const int EnoughFood = 12;

    /// <summary>The items the villager's profession asks for, vanilla's <c>requestedItems</c>.</summary>
    internal ImmutableArray<int> RequestedItems => VillagerProfession == Farmer ? farmerItems : [];

    /// <summary>Whether the villager carries enough food to give some away.</summary>
    internal bool HasExcessFood => Inventory.FoodPoints >= ExcessFood;

    /// <summary>Whether the villager carries so little food that another gives it some.</summary>
    internal bool WantsMoreFood => Inventory.FoodPoints < EnoughFood;

    /// <summary>What the villager carries, apart from the item it shows in its hand.</summary>
    internal VillagerInventory Inventory { get; } = new();

    private protected override bool PicksUpLootByDefault => true;

    // It carries what it picks up (see PickUpItemsAsync), and equips none of it.
    private protected override bool WantsToPickUp(ItemStack item) => false;

    /// <summary>
    /// Vanilla's <c>Villager.wantsToPickUp</c>: whether the item is food for a villager, one all villagers take or one
    /// this one's profession asks for, and at least one of it fits.
    /// </summary>
    internal bool IsWanted(ItemStack stack)
    {
        if (stack.IsAir || stack.Count <= 0)
            return false;

        var isAsked = TagsRegistry.Contains("item", "minecraft:villager_picks_up", stack.Holder.Id)
            || RequestedItems.Contains(stack.Holder.Id)
            || VillagerFood.NutritionOf(stack) is not null;
        return isAsked && Inventory.RoomFor(stack) > 0;
    }

    /// <summary>
    /// Shows an item in the villager's hand, or nothing for air, as vanilla's <c>setItemSlot</c> does: a change is an
    /// equip game event for an item that can be worn, and an unequip one for any other or none.
    /// </summary>
    internal void ShowInHand(ItemStack item)
    {
        if (!SetEquipmentAndReportChange(EquipmentSlot.MainHand, item) || Level is not AbstractLevel level)
            return;

        var gameEvent = EquippableSlot(item) is null ? MobGameEvent.Unequip : MobGameEvent.Equip;
        level.EmitGameEvent(gameEvent, Position, this);
    }

    /// <summary>Drops a stack at the villager's waist, as vanilla's farmer drops the bread it has no room for.</summary>
    internal void DropCarried(ItemStack stack) => DropItem(stack);

    /// <summary>Throws another villager part of the first stack that's large enough to share, if there's one.</summary>
    internal void ThrowSurplus(Func<ItemStack, bool> isOffered, Villager receiver)
    {
        if (Level is AbstractLevel level && Inventory.TakeSurplus(isOffered) is ItemStack surplus)
            ThrowItemAt(level, surplus, receiver.Position);
    }

    // Vanilla's Mob.aiStep picks up once the mob has moved, before a villager ages.
    private protected override async ValueTask AfterTravelAsync()
    {
        await PickUpItemsAsync();
        if (!IsRemoved)
            await base.AfterTravelAsync();
    }

    private async ValueTask PickUpItemsAsync()
    {
        var level = Level;
        if (!CanPickUpLoot || !Alive || !level.LevelData.GetBooleanRule("mob_griefing"))
            return;

        var margin = new VectorD(1, 0, 1);
        var reach = new BoundingBox(BoundingBox.Min - margin, BoundingBox.Max + margin);

        // A villager scaled up reaches farther than the usual search: go past its box's far corner and an item's size.
        var corner = (float)(reach.Max - Position).Magnitude + 1;
        var search = Math.Max(PickupSearch, corner);
        var touched = GetEntitiesNear(search)
            .OfType<ItemEntity>()
            .Where(item => item.CanPickup && MobTerrain.Overlaps(reach, item.BoundingBox))
            .ToArray();

        foreach (var item in touched)
        {
            var stack = item.Item;
            if (!IsWanted(stack))
                continue;

            // Component copies can call plugins. Prepare the stack before the take locks the item.
            var transfer = new ItemStack(stack, Inventory.RoomFor(stack));
            if (!IsResidentIn(level))
                return;
            if (item.TryTake(level, stack, transfer) is not { } taken)
                continue;

            var count = taken.Stack.Count;
            if (Inventory.Add(taken.Stack) is ItemStack left)
                DropCarried(left);

            PacketBroadcaster.QueuePacketToLevelInRange(level, Position, new TakeItemEntityPacket
            {
                CollectedEntityId = item.EntityId,
                CollectorEntityId = EntityId,
                PickupItemCount = count,
            });

            if (!taken.Emptied)
            {
                item.SendItemUpdate();
                continue;
            }

            await item.RemoveAsync();
            if (!IsResidentIn(level))
                return;
        }
    }

    // Saves from before villagers had an inventory have none, and say that they pick nothing up.
    private void ReadInventory(NbtCompound tag)
    {
        if (!Inventory.Load(tag))
            CanPickUpLoot = true;
    }
}
