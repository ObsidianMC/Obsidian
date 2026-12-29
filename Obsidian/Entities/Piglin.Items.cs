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

    // Guards everything it carries: the eight stacks, the equipment with its drop chances, and the memory of admiring
    // that comes with the gold. The lock order is a player's inventory, the level's transfer lock, this one, then the
    // equipment's own and the level's entity locks. A step that needs the piglin alive and in its level takes the
    // transfer lock first, which damage, conversion and travel commit under. Comparing and copying stacks can run a
    // plugin's code, so that's done before, on reads the commit checks again; drops, sounds and packets come after.
    private readonly Lock carriedGate = new();

    /// <summary>
    /// The eight stacks it carries besides what it holds and wears, vanilla's <c>inventory</c>. A stack in here never
    /// changes: another one takes its place, so a copy of the array is a snapshot.
    /// </summary>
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
            if (!item.Removed && item.CanPickup)
                await PickUpAsync(level, item);
        }
    }

    // Vanilla's PiglinAi.pickUpItem: all of a stack of nuggets, and one of anything else. The stack leaves the ground
    // and reaches the piglin in one step, or stays there if it, the piglin or what the piglin carries changed meanwhile.
    private async ValueTask PickUpAsync(AbstractLevel level, ItemEntity source)
    {
        var offHand = ReadSlot(EquipmentSlot.OffHand);
        var expected = source.Item;
        var version = expected.Version;
        if (!WantsItem(expected))
            return;

        var takesAll = expected.Holder.Id == ItemIds.GoldNugget;
        var wanted = new ItemStack(expected, takesAll ? expected.Count : 1);
        var count = wanted.Count;
        var admires = PiglinSensor.IsLoved(wanted);
        var eats = !admires && IsFood(wanted) && !MemoryStore.Has(VanillaMemories.AteRecently);

        Placement? placement = null;
        if (admires)
            placement = new Placement(new Wearing(offHand, wanted), Stored: null);
        else if (!eats)
            placement = PlanPlacement(wanted);

        bool emptied;
        var replacedChance = 0f;
        using (level.TransferLock.Enter())
        {
            lock (carriedGate)
            {
                if (!CanReceive(level) || !source.CanTake(level, expected) || expected.Version != version)
                    return;

                if (placement is not null && !TryPlace(placement, out replacedChance))
                    return;

                emptied = source.TakeKnownStack(expected, wanted).Emptied;
                if (admires)
                    MemoryStore.Set(VanillaMemories.AdmiringItem, true, AdmireTicks);
            }
        }

        StopWalking();
        PacketBroadcaster.QueuePacketToLevelInRange(level, Position, new TakeItemEntityPacket
        {
            CollectedEntityId = source.EntityId,
            CollectorEntityId = EntityId,
            PickupItemCount = count
        });

        if (!emptied)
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

        if (admires)
            FinishHolding(level, offHand, wanted);
        else if (placement is not null)
            FinishPlacing(level, placement, replacedChance);
        else
            MemoryStore.Set(VanillaMemories.AteRecently, true, EatCooldownTicks);
    }

    private void FinishHolding(AbstractLevel level, EquipmentRead replaced, ItemStack item)
    {
        MemoryStore.Erase(VanillaMemories.TimeTryingToReachAdmireItem);
        AnnounceEquipment(replaced, item);
        if (!IsEmpty(replaced.Item))
            ItemEntity.PublishDrop(ItemEntity.CreateDropAt(level, Position, replaced.Item));

        if (!IsBarterCurrency(item))
            PersistenceRequired = true;
    }

    private EquipmentRead ReadSlot(EquipmentSlot slot) => new(slot, GetEquipment(slot));

    // Whether it's still there to be given something. Call under the level's transfer lock.
    private bool CanReceive(AbstractLevel level) => Alive && IsTravelResident(level);

    // Vanilla's LivingEntity.setItemSlot makes the new item's sound, though not before the first tick.
    private void AnnounceEquipment(EquipmentRead replaced, ItemStack item) =>
        FinishEquipmentChange(replaced.Slot, item, changed: AiTick != 0 && !SameItem(replaced.Item, item));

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

        var offHand = ReadSlot(EquipmentSlot.OffHand);
        if (IsEmpty(offHand.Item))
            return;

        if (IsBaby)
            FinishAsBaby(level, offHand);
        else if (!IsBarterCurrency(offHand.Item))
            PlaceFromOffHand(level, offHand, PlanPlacement(offHand.Item, emptied: EquipmentSlot.OffHand));
        else if (TryEmptyOffHand(level, offHand, placement: null, out _, out _) && barters)
            ThrowItems(level, RollBarter(level));
    }

    private void FinishAsBaby(AbstractLevel level, EquipmentRead offHand)
    {
        var held = offHand.Item;
        if (PlanWearing(held, emptied: EquipmentSlot.OffHand) is Wearing worn)
        {
            PlaceFromOffHand(level, offHand, new Placement(worn, Stored: null));
            return;
        }

        var mainHand = ReadSlot(EquipmentSlot.MainHand);
        var stored = PiglinSensor.IsLoved(mainHand.Item) ? PlanStoring(mainHand.Item) : null;
        var placement = new Placement(new Wearing(mainHand, held), stored);
        if (!TryEmptyOffHand(level, offHand, placement, out var placed, out _))
            return;

        if (!placed)
        {
            ThrowSomewhere(level, [held]);
            return;
        }

        if (stored is not null)
            ThrowSomewhere(level, [stored.Left]);
        else
            ThrowItems(level, [mainHand.Item]);

        AnnounceEquipment(mainHand, held);
        PersistenceRequired = true;
    }

    private void PlaceFromOffHand(AbstractLevel level, EquipmentRead offHand, Placement placement)
    {
        if (!TryEmptyOffHand(level, offHand, placement, out var placed, out var replacedChance))
            return;

        if (placed)
            FinishPlacing(level, placement, replacedChance);
        else
            ThrowSomewhere(level, [offHand.Item]);
    }

    // Takes the stack out of the off hand and puts it where it goes, in one step. If what it carries changed since the
    // placement was planned, the stack isn't placed and is the caller's to throw.
    private bool TryEmptyOffHand(
        AbstractLevel level, EquipmentRead offHand, Placement? placement, out bool placed, out float replacedChance)
    {
        placed = false;
        replacedChance = 0;
        using (level.TransferLock.Enter())
        {
            lock (carriedGate)
            {
                if (!CanReceive(level) || !TryReplaceEquipment(offHand, ItemStack.Air))
                    return false;

                placed = placement is not null && TryPlace(placement, out replacedChance);
                return true;
            }
        }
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

    /// <summary>A stack for an equipment slot, and what the slot held as that was decided.</summary>
    private readonly record struct Wearing(EquipmentRead Replaced, ItemStack Item);

    /// <summary>The inventory before and after a stack goes in, and what of the stack doesn't fit.</summary>
    private sealed record Storing(ItemStack?[] Before, ItemStack?[] After, ItemStack Left);

    /// <summary>What changes as it puts stacks away: an equipment slot, the inventory, or both.</summary>
    private sealed record Placement(Wearing? Worn, Storing? Stored);

    // It equips the item, or else stores it. The emptied slot counts as empty, whatever it still holds.
    private Placement PlanPlacement(ItemStack item, EquipmentSlot? emptied = null) =>
        PlanWearing(item, emptied) is Wearing worn
            ? new Placement(worn, Stored: null)
            : new Placement(Worn: null, PlanStoring(item));

    // The choice of vanilla's Mob.equipItemIfPossible. An armor slot takes one of a stack and the rest is lost, as
    // vanilla counts the whole stack as equipped.
    private Wearing? PlanWearing(ItemStack item, EquipmentSlot? emptied = null)
    {
        var (slot, fits) = SlotFor(item);
        if (!fits)
            return null;

        var current = ReadUnlessEmptied(slot);
        var replaces = CanReplace(item, current.Item, slot);
        if (IsArmorSlot(slot) && !replaces)
        {
            slot = EquipmentSlot.MainHand;
            current = ReadUnlessEmptied(slot);
            replaces = IsEmpty(current.Item);
        }

        if (!replaces)
            return null;

        var limited = IsArmorSlot(slot) && item.Count > 1 ? new ItemStack(item, 1) : item;
        return new Wearing(current, limited);

        EquipmentRead ReadUnlessEmptied(EquipmentSlot read) =>
            read == emptied ? new EquipmentRead(read, ItemStack.Air) : ReadSlot(read);
    }

    private Storing PlanStoring(ItemStack item)
    {
        var before = SnapshotInventory();
        ItemStack?[] after = [.. before];
        return new Storing(before, after, AddTo(after, item));
    }

    // Makes all of the placement's changes, or none if a slot no longer holds what it did as they were planned. Call
    // under the piglin's lock. A new item always drops if the piglin is killed (vanilla's setItemSlotAndDropWhenKilled);
    // the chance the replaced one had is handed out.
    private bool TryPlace(Placement placement, out float replacedChance)
    {
        replacedChance = 0;
        if (placement.Stored is Storing planned && !planned.Before.AsSpan().SequenceEqual(Inventory, SameReference))
            return false;

        if (placement.Worn is Wearing worn)
        {
            var slot = worn.Replaced.Slot;
            if (!TryReplaceEquipment(worn.Replaced, worn.Item))
                return false;

            replacedChance = GetEquipmentDropChance(slot);
            GuaranteeDrop(slot);
        }

        placement.Stored?.After.CopyTo(Inventory, 0);
        return true;
    }

    // Equality of stacks compares components, which can run a plugin's code.
    private static readonly IEqualityComparer<ItemStack?> SameReference = ReferenceEqualityComparer.Instance;

    // What follows as an item was equipped or stored: the replaced one may drop, or what didn't fit is thrown.
    private void FinishPlacing(AbstractLevel level, Placement placement, float replacedChance)
    {
        if (placement.Worn is Wearing worn)
        {
            var replaced = worn.Replaced.Item;
            if (!IsEmpty(replaced) && Math.Max(Random.NextSingle() - 0.1f, 0) < replacedChance)
                ItemEntity.PublishDrop(ItemEntity.CreateDropAt(level, Position, replaced));

            AnnounceEquipment(worn.Replaced, worn.Item);
            PersistenceRequired = true;
        }
        else if (placement.Stored is Storing stored)
        {
            // Vanilla's PiglinAi.putInInventory always throws what's left, even when that's nothing: the empty item
            // takes an entity ID, an item's random and the draws for where to throw it, and is gone on its first tick.
            ThrowSomewhere(level, [stored.Left]);
        }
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
        var enchantments = item.Enchantments.Count;
        var currentEnchantments = current.Enchantments.Count;
        if (enchantments != currentEnchantments)
            return enchantments > currentEnchantments;

        if (item.Damage != current.Damage)
            return item.Damage < current.Damage;

        return item.ContainsKey(DataComponentType.CustomName) && !current.ContainsKey(DataComponentType.CustomName);
    }

    private static bool IsFood(ItemStack item) => TagsRegistry.Item.PiglinFood.Entries.Contains(item.Holder.Id);

    // Vanilla's SimpleContainer.canAddItem: room for one is enough, whatever the stack's size.
    private bool HasRoomFor(ItemStack item) =>
        Array.Exists(SnapshotInventory(), slot => IsNullOrEmpty(slot) || Joins(slot, item));

    private static bool IsNullOrEmpty([System.Diagnostics.CodeAnalysis.NotNullWhen(false)] ItemStack? item) =>
        item is null || IsEmpty(item);

    private static bool Joins(ItemStack slot, ItemStack item) =>
        slot.Count < slot.MaxStackSize && HasSameContents(slot, item);

    // Vanilla's ItemStack.isSameItemSameComponents, which compares what the stacks have in effect: one a default was
    // removed from isn't like one that has it.
    private static bool HasSameContents(ItemStack slot, ItemStack item)
    {
        if (!slot.Holder.Equals(item.Holder))
            return false;

        if (slot.RemoveComponents.Count == 0 && item.RemoveComponents.Count == 0 && slot.Equals(item))
            return true;

        return slot.HasSameEffectiveComponents(item, DefaultsFor(slot, item));
    }

    // The item with its defaults of the components either stack sets or removes: in all others they can't differ.
    private static ItemStack DefaultsFor(ItemStack slot, ItemStack item)
    {
        var plain = new ItemStack(slot.Holder);
        var components = new NbtCompound("components");
        foreach (var identifier in ChangedComponents(slot).Union(ChangedComponents(item)))
        {
            var value = CombatItems.Component(plain, identifier.Replace("minecraft:", "", StringComparison.Ordinal));
            if (value.ValueKind != JsonValueKind.Undefined)
                components.Add(identifier, JsonNbt.ToNbt(identifier, value));
        }

        if (components.Count == 0)
            return plain;

        var saved = new NbtCompound
        {
            new NbtTag<string>("id", slot.Holder.UnlocalizedName),
            components
        };
        return saved.ItemFromNbt() ?? plain;
    }

    private static IEnumerable<string> ChangedComponents(ItemStack item) => item.Patch
        .Select(component => component.Type)
        .Concat(item.RemoveComponents)
        .Select(OpaqueDataComponent.GetIdentifier)
        .Concat((item.UnmodeledComponents ?? []).Select(entry => entry.Key));

    private ItemStack?[] SnapshotInventory()
    {
        lock (carriedGate)
            return [.. Inventory];
    }

    private ItemStack?[] TakeInventory()
    {
        lock (carriedGate)
        {
            ItemStack?[] carried = [.. Inventory];
            Array.Clear(Inventory);
            return carried;
        }
    }

    // Vanilla's SimpleContainer.addItem: part stacks first, then empty slots. Returns what didn't fit.
    private static ItemStack AddTo(ItemStack?[] slots, ItemStack item)
    {
        if (IsEmpty(item))
            return ItemStack.Air;

        var left = item.Count;
        for (var index = 0; index < slots.Length; index++)
        {
            var slot = slots[index];
            if (IsNullOrEmpty(slot) || !Joins(slot, item))
                continue;

            var moved = Math.Min(left, slot.MaxStackSize - slot.Count);
            slots[index] = new ItemStack(slot, slot.Count + moved);
            left -= moved;
            if (left == 0)
                return ItemStack.Air;
        }

        var rest = new ItemStack(item, left);
        var empty = Array.FindIndex(slots, IsNullOrEmpty);
        if (empty < 0)
            return rest;

        slots[empty] = rest;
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
    // guaranteed drops. Each stack is taken from its slot before it's spawned, so nothing else can have it too.
    private void DropCarriedItems(AbstractLevel level)
    {
        // One that turned has handed its things over. A dead one neither turns nor receives anything more.
        using (level.TransferLock.Enter())
        {
            if (IsRemoved)
                return;
        }

        var killedByPlayer = RecentPlayerAttacker is not null;
        foreach (var (slot, _) in SavedEquipmentSlots)
        {
            EquipmentRead worn;
            float chance;
            lock (carriedGate)
            {
                worn = ReadSlot(slot);
                chance = GetEquipmentDropChance(slot);
            }

            var item = worn.Item;
            var guaranteed = chance > 1;
            if (chance == 0
                || IsEmpty(item)
                || CombatItems.EnchantmentLevel(item, EnchantmentsRegistry.VanishingCurse) > 0
                || !killedByPlayer && !guaranteed
                || Random.NextSingle() >= chance)
            {
                continue;
            }

            lock (carriedGate)
            {
                if (!TryReplaceEquipment(worn, ItemStack.Air))
                    continue;
            }

            if (!guaranteed && TakesDamage(item))
            {
                var kept = Random.Next(1 + Random.Next(Math.Max(item.MaxDamage - 3, 1)));
                item[DataComponentType.Damage] = ComponentBuilder.Damage with { Value = item.MaxDamage - kept };
            }

            ItemEntity.PublishDrop(ItemEntity.CreateDropAt(level, Position, item));
        }

        foreach (var carried in TakeInventory())
        {
            if (!IsNullOrEmpty(carried))
                ItemEntity.PublishDrop(ItemEntity.CreateDropAt(level, Position, carried));
        }
    }

    // Vanilla's ItemStack.isDamageableItem. An item that has durability has the damage component by default too; one that
    // only got a max damage doesn't.
    private static bool TakesDamage(ItemStack item)
    {
        var hasDamage = item.ContainsKey(DataComponentType.Damage) || item.Holder.MaxDamage > 0;
        return item.MaxDamage > 0
            && !item.Unbreakable
            && hasDamage
            && !item.RemoveComponents.Contains(DataComponentType.Damage);
    }

    // Vanilla saves the stacks without their slots and adds them one by one as it loads, which closes gaps and joins
    // part stacks.
    private void SaveInventory(INbtWriter writer)
    {
        ItemStack[] stacks = [.. SnapshotInventory().Where(slot => !IsNullOrEmpty(slot)).Select(slot => slot!)];
        var saved = new NbtList(stacks.Length == 0 ? NbtTagType.End : NbtTagType.Compound, "Inventory");
        foreach (var stack in stacks)
            saved.Add(stack.ToNbt());

        writer.WriteTag(saved);
    }

    private void LoadInventory(NbtCompound tag)
    {
        var loaded = new ItemStack?[Inventory.Length];
        if (tag.TryGetTag<NbtList>("Inventory", out var saved))
        {
            foreach (var entry in saved.OfType<NbtCompound>())
            {
                if (entry.ItemFromNbt() is ItemStack stack)
                    AddTo(loaded, stack);
            }
        }

        lock (carriedGate)
            loaded.CopyTo(Inventory, 0);
    }
}
