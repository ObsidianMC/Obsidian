using Obsidian.API.Inventory;
using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.WorldData;

namespace Obsidian.Entities;

public partial class Mob
{
    // Vanilla's Item.getUseDuration for a crossbow and for a kinetic weapon.
    private const int WeaponUseDuration = 72000;

    /// <summary>The held item the mob is using, or null while it uses none.</summary>
    internal ItemUse? ActiveItemUse { get; private set; }

    internal bool IsUsingItem => ActiveItemUse is not null;

    /// <summary>
    /// Vanilla's <c>canUseNonMeleeWeapon</c>: whether the mob fights with <paramref name="item"/> in another way than
    /// hitting with it, which keeps its brain from plain melee attacks while it holds one.
    /// </summary>
    internal virtual bool CanUseNonMeleeWeapon(ItemStack item) => false;

    internal bool IsHolding(Item item) =>
        GetEquipment(EquipmentSlot.MainHand).Is(item) || GetEquipment(EquipmentSlot.OffHand).Is(item);

    internal bool IsHolding(Func<ItemStack, bool> matches) =>
        matches(GetEquipment(EquipmentSlot.MainHand)) || matches(GetEquipment(EquipmentSlot.OffHand));

    /// <summary>
    /// Vanilla's <c>ProjectileUtil.getWeaponHoldingHand</c>: the main hand if it holds <paramref name="weapon"/>,
    /// otherwise the off hand.
    /// </summary>
    internal InteractionHand HandHolding(Item weapon) =>
        GetEquipment(EquipmentSlot.MainHand).Is(weapon) ? InteractionHand.MainHand : InteractionHand.OffHand;

    internal ItemStack GetItemInHand(InteractionHand hand) => GetEquipment(HandSlot(hand));

    internal static EquipmentSlot HandSlot(InteractionHand hand) =>
        hand == InteractionHand.OffHand ? EquipmentSlot.OffHand : EquipmentSlot.MainHand;

    /// <summary>
    /// Vanilla's <c>startUsingItem</c>: uses what the mob holds in <paramref name="hand"/>, unless it uses something
    /// already or that hand is empty. The use then runs in the mob's own ticks until it's released or stopped.
    /// </summary>
    internal void StartUsingItem(InteractionHand hand)
    {
        var item = GetItemInHand(hand);
        if (IsUsingItem || item.IsAir || item.Count <= 0)
            return;

        ActiveItemUse = new ItemUse(hand, item, WeaponUseDuration);
        SetHandActive(true, hand == InteractionHand.OffHand);
    }

    /// <summary>Vanilla's <c>stopUsingItem</c>: ends the use without its effect.</summary>
    internal void StopUsingItem()
    {
        ActiveItemUse = null;
        SetHandActive(false);
    }

    /// <summary>
    /// Vanilla's <c>releaseUsingItem</c>: ends the use as a player letting go would. A crossbow runs its use once more
    /// as it's released, and that's when a mob's gets loaded.
    /// </summary>
    internal void ReleaseUsingItem()
    {
        if (ActiveItemUse is ItemUse use && KeepsUsing(use) && use.Item.Is(ItemsRegistry.Crossbow))
            MobCrossbow.TickUse(this, use);

        StopUsingItem();
    }

    // Vanilla's updatingUsingItem, between LivingEntity's base tick and its AI step: a mob that no longer holds the kind
    // of item it started to use stops.
    private async ValueTask TickItemUseAsync()
    {
        if (ActiveItemUse is not ItemUse use)
            return;

        if (!KeepsUsing(use))
        {
            StopUsingItem();
            return;
        }

        if (use.Item.Is(ItemsRegistry.Crossbow))
            MobCrossbow.TickUse(this, use);
        else
            await TickHeldWeaponAsync(use);

        // A contact can run a plugin's handler that ended this use.
        if (!ReferenceEquals(ActiveItemUse, use))
            return;

        use.RemainingTicks--;
        if (use.RemainingTicks == 0 && !use.Item.Is(ItemsRegistry.Crossbow))
            StopUsingItem();
    }

    /// <summary>What using an item other than a crossbow does each tick.</summary>
    private protected virtual ValueTask TickHeldWeaponAsync(ItemUse use) => default;

    private bool KeepsUsing(ItemUse use)
    {
        var held = GetItemInHand(use.Hand);
        if (!held.Is(use.Item.Holder))
            return false;

        use.Item = held;
        return true;
    }

    /// <summary>
    /// Plays a sound at the mob's place and not from it, as vanilla's items do with <c>Level.playSound</c>: a silent
    /// mob's are heard too. <paramref name="category"/> is the mob's own unless given.
    /// </summary>
    internal void PlayItemSound(string sound, float volume, float pitch, SoundCategory? category = null)
    {
        if (Level is not AbstractLevel level)
            return;

        level.PacketBroadcaster.QueuePacketToLevelInRange(level, Position, new SoundPacket
        {
            SoundLocation = sound,
            SoundPosition = new SoundPosition(Position.X, Position.Y, Position.Z),
            Category = category ?? MobSoundCategory,
            Volume = volume,
            Pitch = pitch,
            Seed = level.NextSoundSeed()
        });
    }

    /// <summary>The mob's use of a held item, vanilla's <c>useItem</c> and <c>useItemRemaining</c>.</summary>
    internal sealed class ItemUse(InteractionHand hand, ItemStack item, int duration)
    {
        private readonly int duration = duration;

        public InteractionHand Hand { get; } = hand;

        public ItemStack Item { get; set; } = item;

        public int RemainingTicks { get; set; } = duration;

        /// <summary>
        /// When it last touched each entity with a spear, by game time, vanilla's <c>recentKineticEnemies</c>.
        /// </summary>
        public Dictionary<IEntity, long> Contacts { get; } = new(ReferenceEqualityComparer.Instance);

        /// <summary>How long it has been used, vanilla's <c>getTicksUsingItem</c>.</summary>
        public int Ticks => duration - RemainingTicks;
    }
}
