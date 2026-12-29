using Obsidian.API.AI;
using Obsidian.API.Inventory;
using Obsidian.API.Inventory.DataComponents;
using Obsidian.API.Loot;
using Obsidian.Entities.AI;
using Obsidian.Entities.AI.Brain;
using Obsidian.Nbt;
using Obsidian.Nbt.Interfaces;
using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.WorldData;
using System.Text.Json;
using System.Threading;

namespace Obsidian.Entities;

// Vanilla's item rules of the piglin: what it wants, takes, admires, barters, stores and throws.
public sealed partial class Piglin
{
    private const string BarterTable = "minecraft:gameplay/piglin_bartering";

    // How long it admires an item, as vanilla's memory of it counts: it's still there at 0, so that's one tick more.
    internal const int AdmireTicks = 119;

    // Vanilla's PiglinAi.eat.
    private const int EatCooldownTicks = 200;

    // Vanilla's PiglinAi.getRandomNearbyPos.
    private const int ThrowReach = 4;
    private const int ThrowHeight = 2;

    // Vanilla's BehaviorUtils.throwItem. The floats are widened as they're used, which decides the item's path.
    private const float ThrowSpeed = 0.3f;
    private const float ThrowBelowEyes = 0.3f;
    private const double ShortestThrow = 1.0E-5F;

    private static readonly SwingAnimation throwSwing = new() { Type = SwingAnimationType.Whack, Duration = 6 };

    // Taking an item into the off hand and letting go of it each claim it here, so a hit and a taker can't both have it.
    private readonly Lock offHandGate = new();

    /// <summary>The eight stacks it carries besides what it holds and wears, vanilla's <c>inventory</c>.</summary>
    internal ItemStack?[] Inventory { get; } = new ItemStack?[8];

    private bool HoldsLovedItem => PiglinSensor.IsLoved(GetEquipment(EquipmentSlot.OffHand));

    // The piglin's own scan follows its move (AfterTravelAsync), so the shared one takes nothing.
    private protected override bool WantsToPickUp(ItemStack item) => false;

    /// <summary>Vanilla's <c>Piglin.wantsToPickUp</c>: whether it would take the item now, here in this level.</summary>
    internal bool WantsItem(ItemStack item)
    {
        if (IsEmpty(item) || !CanPickUpLoot || !Level.LevelData.GetBooleanRule("mob_griefing"))
            return false;

        var id = item.Holder.Id;
        if (IsBaby && TagsRegistry.Item.IgnoredByPiglinBabies.Entries.Contains(id)
            || TagsRegistry.Item.PiglinRepellents.Entries.Contains(id))
        {
            return false;
        }

        if (MemoryStore.Has(VanillaMemories.AdmiringDisabled) && MemoryStore.Has(VanillaMemories.AttackTarget))
            return false;

        if (IsBarterCurrency(item))
            return !HoldsLovedItem;

        if (id == ItemIds.GoldNugget)
            return HasRoomFor(item);

        if (IsFood(item))
            return !MemoryStore.Has(VanillaMemories.AteRecently) && HasRoomFor(item);

        if (PiglinSensor.IsLoved(item))
            return !HoldsLovedItem && HasRoomFor(item);

        var (slot, _) = SlotFor(item);
        return CanReplace(item, GetEquipment(slot), slot);
    }

    // Vanilla's Mob.aiStep looks for items once the mob has moved.
    private protected override async ValueTask AfterTravelAsync()
    {
        if (!Alive || !CanPickUpLoot || Level is not AbstractLevel level)
            return;

        var margin = new VectorD(1, 0, 1);
        var reach = new BoundingBox(BoundingBox.Min - margin, BoundingBox.Max + margin);
        ItemEntity[] nearby =
        [
            .. level.GetNonPlayerEntitiesInRange(Position, 4)
                .OfType<ItemEntity>()
                .Where(item => MobTerrain.Overlaps(reach, item.BoundingBox))
                .OrderBy(item => item.EntityId)
        ];

        foreach (var item in nearby)
        {
            if (!item.Removed && item.CanPickup && WantsItem(item.Item))
                await PickUpAsync(level, item);
        }
    }

    // Vanilla's PiglinAi.pickUpItem: all of a stack of nuggets, and one of anything else.
    private async ValueTask PickUpAsync(AbstractLevel level, ItemEntity source)
    {
        var expected = source.Item;
        var takesAll = expected.Holder.Id == ItemIds.GoldNugget;
        var wanted = new ItemStack(expected, takesAll ? expected.Count : 1);
        if (source.TryTake(level, expected, wanted) is not { } taken)
            return;

        StopWalking();
        PacketBroadcaster.QueuePacketToLevelInRange(level, Position, new TakeItemEntityPacket
        {
            CollectedEntityId = source.EntityId,
            CollectorEntityId = EntityId,
            PickupItemCount = taken.Stack.Count
        });

        if (!taken.Emptied)
        {
            source.SendItemUpdate();
        }
        else
        {
            // Vanilla splits the one off, which leaves an empty stack behind; a stack taken whole stays as it was.
            if (!takesAll)
                expected.Count = 0;

            await source.RemoveAsync();
        }

        Receive(level, taken.Stack);
    }

    private void Receive(AbstractLevel level, ItemStack item)
    {
        if (PiglinSensor.IsLoved(item))
        {
            MemoryStore.Erase(VanillaMemories.TimeTryingToReachAdmireItem);
            HoldInOffHand(level, item);
            MemoryStore.Set(VanillaMemories.AdmiringItem, true, AdmireTicks);
        }
        else if (IsFood(item) && !MemoryStore.Has(VanillaMemories.AteRecently))
        {
            MemoryStore.Set(VanillaMemories.AteRecently, true, EatCooldownTicks);
        }
        else
        {
            EquipOrStore(level, item);
        }
    }

    private void HoldInOffHand(AbstractLevel level, ItemStack item)
    {
        ItemStack held;
        lock (offHandGate)
        {
            held = GetEquipment(EquipmentSlot.OffHand);
            HoldForGood(EquipmentSlot.OffHand, item);
        }

        if (!IsEmpty(held))
            ItemEntity.PublishDrop(ItemEntity.CreateDropAt(level, Position, held));

        if (!IsBarterCurrency(item))
            PersistenceRequired = true;
    }

    // Vanilla's setItemSlotAndDropWhenKilled.
    private void HoldForGood(EquipmentSlot slot, ItemStack item)
    {
        SetEquipment(slot, item);
        GuaranteeDrop(slot);
    }

    private void StopWalking()
    {
        MemoryStore.Erase(VanillaMemories.WalkTarget);
        NavigationBackend.Stop();
    }

    /// <summary>
    /// Vanilla's <c>PiglinAi.stopHoldingOffHandItem</c>. An adult barters an ingot, or loses it for nothing unless
    /// <paramref name="barters"/>, and equips or stores anything else. A baby keeps it in its main hand if it can't wear
    /// it, and stores or throws what was there.
    /// </summary>
    internal void StopHoldingOffHand(bool barters)
    {
        if (Level is not AbstractLevel level)
            return;

        ItemStack held;
        lock (offHandGate)
        {
            held = GetEquipment(EquipmentSlot.OffHand);
            if (IsEmpty(held))
                return;

            SetEquipment(EquipmentSlot.OffHand, ItemStack.Air);
        }

        if (!IsBaby)
        {
            if (!IsBarterCurrency(held))
                EquipOrStore(level, held);
            else if (barters)
                ThrowItems(level, RollBarter(level));

            return;
        }

        if (TryEquip(level, held))
            return;

        var mainHand = GetEquipment(EquipmentSlot.MainHand);
        if (PiglinSensor.IsLoved(mainHand))
            Store(level, mainHand);
        else
            ThrowItems(level, [mainHand]);

        HoldForGood(EquipmentSlot.MainHand, held);
        PersistenceRequired = true;
    }

    /// <summary>Whether it's done with what its off hand holds once it no longer admires it: a shield stays.</summary>
    internal bool HoldsSomethingToFinish()
    {
        var held = GetEquipment(EquipmentSlot.OffHand);
        return !IsEmpty(held) && !BlocksAttacks(held);
    }

    private static bool BlocksAttacks(ItemStack item) =>
        !item.RemoveComponents.Contains(DataComponentType.BlocksAttacks)
        && (item.ContainsKey(DataComponentType.BlocksAttacks)
            || CombatItems.Component(item, "blocks_attacks").ValueKind != JsonValueKind.Undefined);

    // From the table's own random sequence, as vanilla rolls it. A plugin's part of the table runs here, so nothing of
    // the piglin's is locked.
    private List<ItemStack> RollBarter(AbstractLevel level)
    {
        var resolve = PluginLootTables.CaptureResolver();
        if (resolve(BarterTable) is not LootTable table)
            return [];

        var random = table.CreateRandom(0, BlockLoot.SequencesFor(level));
        lock (random)
        {
            var context = new LootContext
            {
                Random = random,
                Origin = Position,
                ThisEntity = this,
                EntityVillagerVariant = LootEntityComponents.VillagerVariant,
                ResolveTable = resolve
            };
            return [.. table.GetRandomItems(context).Where(stack => !IsEmpty(stack))];
        }
    }

    private void EquipOrStore(AbstractLevel level, ItemStack item)
    {
        if (!TryEquip(level, item))
            Store(level, item);
    }

    // Vanilla's Mob.equipItemIfPossible.
    private bool TryEquip(AbstractLevel level, ItemStack item)
    {
        var (slot, fits) = SlotFor(item);
        if (!fits)
            return false;

        var current = GetEquipment(slot);
        var replaces = CanReplace(item, current, slot);
        if (IsArmorSlot(slot) && !replaces)
        {
            slot = EquipmentSlot.MainHand;
            current = GetEquipment(slot);
            replaces = IsEmpty(current);
        }

        if (!replaces)
            return false;

        if (!IsEmpty(current) && Math.Max(Random.NextSingle() - 0.1f, 0) < GetEquipmentDropChance(slot))
            ItemEntity.PublishDrop(ItemEntity.CreateDropAt(level, Position, current));

        HoldForGood(slot, item);
        PersistenceRequired = true;
        return true;
    }

    // Vanilla's getEquipmentSlotForItem and isEquippableInSlot: a piglin wears no body armor and no saddle.
    private static (EquipmentSlot Slot, bool Fits) SlotFor(ItemStack item)
    {
        var slot = EquippableSlot(item);
        return slot is EquipmentSlot.Body or EquipmentSlot.Saddle
            ? (EquipmentSlot.MainHand, false)
            : (slot ?? EquipmentSlot.MainHand, true);
    }

    private static bool IsArmorSlot(EquipmentSlot slot) => slot
        is EquipmentSlot.Helmet
        or EquipmentSlot.Chestplate
        or EquipmentSlot.Leggings
        or EquipmentSlot.Boots;

    // Vanilla's Piglin.canReplaceCurrentItem: what it loves or prefers comes before anything else, then the better one.
    private bool CanReplace(ItemStack item, ItemStack current, EquipmentSlot slot)
    {
        if (CombatItems.EnchantmentLevel(current, EnchantmentsRegistry.BindingCurse) > 0)
            return false;

        var wanted = PiglinSensor.IsLoved(item) || Prefers(item);
        var currentWanted = PiglinSensor.IsLoved(current) || Prefers(current);
        if (wanted != currentWanted)
            return wanted;

        if (IsEmpty(current))
            return true;

        if (IsArmorSlot(slot))
            return IsBetterArmor(item, current, slot);

        if (slot != EquipmentSlot.MainHand)
            return false;

        if (Prefers(item) != Prefers(current))
            return Prefers(item);

        var damage = GetWeaponDamage(item);
        var currentDamage = GetWeaponDamage(current);
        return damage != currentDamage ? damage > currentDamage : IsBetterCopy(item, current);
    }

    private bool Prefers(ItemStack item) => !IsBaby
        && !IsEmpty(item)
        && TagsRegistry.Item.PiglinPreferredWeapons.Entries.Contains(item.Holder.Id);

    private static bool IsBetterArmor(ItemStack item, ItemStack current, EquipmentSlot slot)
    {
        var name = SavedEquipmentSlots.First(entry => entry.Slot == slot).Name;
        foreach (var attribute in (string[])["armor", "armor_toughness"])
        {
            var value = CombatItems.Attribute(item, attribute, name);
            var currentValue = CombatItems.Attribute(current, attribute, name);
            if (value != currentValue)
                return value > currentValue;
        }

        return IsBetterCopy(item, current);
    }

    // Vanilla's Mob.canReplaceEqualItem.
    private static bool IsBetterCopy(ItemStack item, ItemStack current)
    {
        var enchantments = item.Enchantments.Count();
        var currentEnchantments = current.Enchantments.Count();
        if (enchantments != currentEnchantments)
            return enchantments > currentEnchantments;

        if (item.Damage != current.Damage)
            return item.Damage < current.Damage;

        return item.ContainsKey(DataComponentType.CustomName) && !current.ContainsKey(DataComponentType.CustomName);
    }

    private static bool IsFood(ItemStack item) => TagsRegistry.Item.PiglinFood.Entries.Contains(item.Holder.Id);

    // Vanilla's SimpleContainer.canAddItem: room for one is enough, whatever the stack's size.
    private bool HasRoomFor(ItemStack item) => Array.Exists(Inventory, slot => IsNullOrEmpty(slot) || Joins(slot, item));

    private static bool IsNullOrEmpty([System.Diagnostics.CodeAnalysis.NotNullWhen(false)] ItemStack? item) =>
        item is null || IsEmpty(item);

    private static bool Joins(ItemStack slot, ItemStack item) =>
        slot.Count < slot.MaxStackSize && SameItem(slot, item);

    // Vanilla's PiglinAi.putInInventory always throws what's left, even when that's nothing: the empty item takes an
    // entity ID, an item's random and the draws for where to throw it, and is gone on its first tick.
    private void Store(AbstractLevel level, ItemStack item) => ThrowSomewhere(level, [AddToInventory(item)]);

    // Vanilla's SimpleContainer.addItem: part stacks first, then empty slots. Returns what didn't fit.
    private ItemStack AddToInventory(ItemStack item)
    {
        if (IsEmpty(item))
            return ItemStack.Air;

        var left = new ItemStack(item, item.Count);
        foreach (var slot in Inventory)
        {
            if (IsNullOrEmpty(slot) || !Joins(slot, left))
                continue;

            var moved = Math.Min(left.Count, slot.MaxStackSize - slot.Count);
            slot.Count += moved;
            left.Count -= moved;
            if (left.Count == 0)
                return ItemStack.Air;
        }

        var empty = Array.FindIndex(Inventory, IsNullOrEmpty);
        if (empty < 0)
            return left;

        Inventory[empty] = left;
        return ItemStack.Air;
    }

    private void ThrowItems(AbstractLevel level, List<ItemStack> items)
    {
        if (MemoryStore.TryGet(VanillaMemories.NearestVisiblePlayer, out var player))
            ThrowToward(level, items, player.Position);
        else
            ThrowSomewhere(level, items);
    }

    private void ThrowSomewhere(AbstractLevel level, List<ItemStack> items)
    {
        var target = RandomPosition.Find(this, ThrowReach, ThrowHeight, land: true) ?? Position;
        ThrowToward(level, items, target);
    }

    private void ThrowToward(AbstractLevel level, List<ItemStack> items, VectorD target)
    {
        if (items.Count == 0)
            return;

        Swing(InteractionHand.OffHand, throwSwing, includeSelf: true);

        var direction = target + new VectorD(0, 1, 0) - Position;
        var length = direction.Magnitude;
        var unit = length < ShortestThrow ? VectorD.Zero : direction / length;
        var motion = new VectorD(unit.X * ThrowSpeed, unit.Y * ThrowSpeed, unit.Z * ThrowSpeed);
        var hand = new VectorD(Position.X, EyePosition.Y - ThrowBelowEyes, Position.Z);
        foreach (var item in items)
        {
            // The drop takes the draws of vanilla's item constructor; the throw then replaces its motion.
            var thrown = ItemEntity.CreateDropAt(level, hand, item);
            thrown.Motion = motion;
            thrown.Thrower = Uuid;
            ItemEntity.PublishDrop(thrown);
        }
    }

    // Vanilla's Mob.dropCustomDeathLoot, then the piglin's inventory. Without a player's part in it, only what's
    // guaranteed drops.
    private void DropCarriedItems(AbstractLevel level)
    {
        var killedByPlayer = RecentPlayerAttacker is not null;
        foreach (var (slot, _) in SavedEquipmentSlots)
        {
            var item = GetEquipment(slot);
            var chance = GetEquipmentDropChance(slot);
            var guaranteed = chance > 1;
            if (chance == 0
                || IsEmpty(item)
                || CombatItems.EnchantmentLevel(item, EnchantmentsRegistry.VanishingCurse) > 0
                || !killedByPlayer && !guaranteed
                || Random.NextSingle() >= chance)
            {
                continue;
            }

            if (!guaranteed && item.MaxDamage > 0)
            {
                var kept = Random.Next(1 + Random.Next(Math.Max(item.MaxDamage - 3, 1)));
                item[DataComponentType.Damage] = ComponentBuilder.Damage with { Value = item.MaxDamage - kept };
            }

            ItemEntity.PublishDrop(ItemEntity.CreateDropAt(level, Position, item));
            SetEquipment(slot, ItemStack.Air);
        }

        for (var slot = 0; slot < Inventory.Length; slot++)
        {
            var carried = Inventory[slot];
            Inventory[slot] = null;
            if (!IsNullOrEmpty(carried))
                ItemEntity.PublishDrop(ItemEntity.CreateDropAt(level, Position, carried));
        }
    }

    // Vanilla saves the stacks without their slots and adds them one by one as it loads, which closes gaps and joins
    // part stacks.
    private void SaveInventory(INbtWriter writer)
    {
        ItemStack[] stacks = [.. Inventory.Where(slot => !IsNullOrEmpty(slot)).Select(slot => slot!)];
        var saved = new NbtList(stacks.Length == 0 ? NbtTagType.End : NbtTagType.Compound, "Inventory");
        foreach (var stack in stacks)
            saved.Add(stack.ToNbt());

        writer.WriteTag(saved);
    }

    private void LoadInventory(NbtCompound tag)
    {
        Array.Clear(Inventory);
        if (!tag.TryGetTag<NbtList>("Inventory", out var saved))
            return;

        foreach (var entry in saved.OfType<NbtCompound>())
        {
            if (entry.ItemFromNbt() is ItemStack stack)
                AddToInventory(stack);
        }
    }
}
