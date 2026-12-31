using Obsidian.API.Inventory;
using Obsidian.Nbt;

namespace Obsidian.Entities;

/// <summary>
/// The eight slots a villager carries items in, filled and saved as vanilla's villager inventory: an added stack joins
/// equal ones first, then takes the first empty slot, and a save lists the stacks without their slots.
/// </summary>
/// <remarks>An empty slot holds <see cref="ItemStack.Air"/>. Only the level's tick changes the slots.</remarks>
internal sealed class VillagerInventory
{
    public const int SlotCount = 8;

    private const string SavedAs = "Inventory";

    // What a villager keeps of a stack that's no more than half full.
    private const int KeptOfStack = 24;

    private readonly ItemStack[] slots = [.. Enumerable.Repeat(ItemStack.Air, SlotCount)];

    /// <summary>The stack in a slot. A stack put in belongs to the inventory from then on.</summary>
    public ItemStack this[int slot]
    {
        get => this.slots[slot];
        set => this.slots[slot] = value;
    }

    /// <summary>How many of an item the slots hold together.</summary>
    public int Count(int itemId) => this.slots.Where(stack => IsItem(stack, itemId)).Sum(stack => stack.Count);

    /// <summary>The first slot with an item, or -1.</summary>
    public int IndexOf(int itemId) => Array.FindIndex(this.slots, stack => IsItem(stack, itemId));

    /// <summary>What the food in the slots is worth to a villager.</summary>
    public int FoodPoints => this.slots.Sum(stack => stack.Count * (VillagerFood.NutritionOf(stack) ?? 0));

    /// <summary>How many items equal to a stack's still fit.</summary>
    public int RoomFor(ItemStack stack)
    {
        var limit = stack.MaxStackSize;
        var room = 0;
        foreach (var held in this.slots)
        {
            if (held.IsAir)
                room += limit;
            else if (held.Count < limit && held == stack)
                room += limit - held.Count;
        }

        return room;
    }

    /// <summary>Puts a stack in, which belongs to the inventory from then on.</summary>
    /// <returns>What didn't fit, or null if everything did.</returns>
    public ItemStack? Add(ItemStack stack)
    {
        var limit = stack.MaxStackSize;
        foreach (var held in this.slots)
        {
            if (held.IsAir || held.Count >= limit || held != stack)
                continue;

            var moved = Math.Min(stack.Count, limit - held.Count);
            held.Count += moved;
            stack.Count -= moved;

            if (stack.Count == 0)
                return null;
        }

        var empty = Array.FindIndex(this.slots, held => held.IsAir);
        if (empty < 0)
            return stack;

        this.slots[empty] = stack;
        return null;
    }

    /// <summary>Uses up some of a slot's stack, which has at least as many.</summary>
    public void Take(int slot, int count)
    {
        var held = this.slots[slot];
        if (held.Count == count)
            this.slots[slot] = ItemStack.Air;
        else
            held.Count -= count;
    }

    /// <summary>
    /// Takes what a villager gives away of the first large enough stack: half of one that's more than half full, or
    /// else what one has over 24.
    /// </summary>
    /// <returns>A stack of its own, or null if no stack is large enough.</returns>
    public ItemStack? TakeSurplus(Func<ItemStack, bool> isOffered)
    {
        for (var slot = 0; slot < SlotCount; slot++)
        {
            var held = this.slots[slot];
            if (held.IsAir || !isOffered(held))
                continue;

            var isOverHalf = held.Count > held.MaxStackSize / 2;
            if (!isOverHalf && held.Count <= KeptOfStack)
                continue;

            // Half of a single item is nothing, and the stacks after it aren't looked at.
            var count = isOverHalf ? held.Count / 2 : held.Count - KeptOfStack;
            if (count == 0)
                return null;

            var surplus = new ItemStack(held, count);
            this.Take(slot, count);
            return surplus;
        }

        return null;
    }

    /// <summary>Uses up some of an item, from the last slot that has it to the first.</summary>
    public void TakeFromLast(int itemId, int count)
    {
        for (var slot = SlotCount - 1; slot >= 0 && count > 0; slot--)
        {
            if (!IsItem(this.slots[slot], itemId))
                continue;

            var taken = Math.Min(count, this.slots[slot].Count);
            this.Take(slot, taken);
            count -= taken;
        }
    }

    /// <summary>
    /// The saved list, of the very stacks the slots hold: a region save only accepts stacks it has seen before when it
    /// writes an entity a second time.
    /// </summary>
    public NbtList Save()
    {
        var held = this.slots.Where(stack => !stack.IsAir).ToList();
        var saved = new NbtList(held.Count == 0 ? NbtTagType.End : NbtTagType.Compound, SavedAs);
        foreach (var stack in held)
        {
            saved.Add(stack.ToNbt());
        }

        return saved;
    }

    /// <summary>
    /// Replaces the slots' stacks by the saved ones, added in their order, which closes the gaps between them.
    /// </summary>
    /// <returns>Whether the villager was saved with an inventory.</returns>
    public bool Load(NbtCompound villager)
    {
        if (!villager.TryGetTag<NbtList>(SavedAs, out var saved))
            return false;

        Array.Fill(this.slots, ItemStack.Air);
        foreach (var entry in saved.OfType<NbtCompound>())
        {
            if (entry.ItemFromNbt() is { IsAir: false, Count: > 0 } stack)
                this.Add(stack);
        }

        return true;
    }

    private static bool IsItem(ItemStack stack, int itemId) => !stack.IsAir && stack.Holder.Id == itemId;

}
