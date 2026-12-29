using Obsidian.API.Inventory;
using Obsidian.API.Inventory.DataComponents;
using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.WorldData;
using Obsidian.WorldData.Dispensing;
using System.Text.Json;

namespace Obsidian.Entities;

/// <summary>The inventory state and secondary use supplied by the click, before it joins the level's action queue.</summary>
internal sealed record MobUse(
    PlayerBase Player, AbstractLevel Level, InteractionHand Hand, bool SecondaryAction, int Slot,
    ItemStack? Item, ItemStack? UsedItem)
{
    internal static MobUse? TryCapture(
        PlayerBase player, AbstractLevel level, InteractionHand hand, bool secondaryAction)
    {
        if (!player.Inventory.TryLock(out var handLock))
            return null;

        using (handLock)
        {
            var slot = hand == InteractionHand.OffHand ? 45 : player.CurrentHeldItemSlot;
            var item = player.Inventory.GetItem(slot);
            var copy = item is { Count: > 0, Holder.Id: ItemIds.Shears } ? new ItemStack(item, item.Count) : null;
            return new MobUse(player, level, hand, secondaryAction, slot, item, copy);
        }
    }
}

public partial class Mob
{
    private readonly Dictionary<EquipmentSlot, ItemStack> equipment = [];
    private readonly Dictionary<EquipmentSlot, float> equipmentDropChances = [];
    public bool CanPickUpLoot { get; set; }
    private static readonly EquipmentSlot[] armorSlots = [EquipmentSlot.Helmet, EquipmentSlot.Chestplate, EquipmentSlot.Leggings, EquipmentSlot.Boots];
    private static readonly Dictionary<string, (int Helmet, int Chest, int Legs, int Boots, int Durability, float Toughness)> armorMaterials = new()
    {
        ["leather"] = (1, 3, 2, 1, 5, 0), ["copper"] = (2, 4, 3, 1, 11, 0),
        ["chainmail"] = (2, 5, 4, 1, 15, 0), ["iron"] = (2, 6, 5, 2, 15, 0),
        ["golden"] = (2, 5, 3, 1, 7, 0), ["diamond"] = (3, 8, 6, 3, 33, 2),
        ["turtle"] = (2, 6, 5, 2, 25, 0), ["netherite"] = (3, 8, 6, 3, 37, 3)
    };

    public float GetEquipmentDropChance(EquipmentSlot slot) => equipmentDropChances.GetValueOrDefault(slot, 0.085f);
    protected void SetEquipmentDropChance(EquipmentSlot slot, float chance) => equipmentDropChances[slot] = chance;

    /// <summary>Vanilla's <c>Mob.setGuaranteedDrop</c>: the mob always drops what it wears in the slot.</summary>
    internal void GuaranteeDrop(EquipmentSlot slot) => SetEquipmentDropChance(slot, 2);

    private static (int Armor, int Durability, float Toughness) GetArmorStats(ItemStack item, EquipmentSlot slot)
    {
        var name = item.Holder.UnlocalizedName.Replace("minecraft:", "", StringComparison.Ordinal);
        if (slot == EquipmentSlot.Body && (name.EndsWith("_nautilus_armor", StringComparison.Ordinal) || name.EndsWith("_horse_armor", StringComparison.Ordinal)))
        {
            var bodyMaterial = name[..name.IndexOf('_')];
            var armor = bodyMaterial switch { "leather" => 3, "copper" => 4, "iron" => 5, "golden" => 7, "diamond" => 11, "netherite" => 19, _ => 0 };
            var durability = name.EndsWith("_nautilus_armor", StringComparison.Ordinal) && armorMaterials.TryGetValue(bodyMaterial, out var bodyStats) ? bodyStats.Durability * 16 : 0;
            return (armor, durability, 0);
        }
        var separator = name.IndexOf('_');
        var suffix = slot switch { EquipmentSlot.Helmet => "_helmet", EquipmentSlot.Chestplate => "_chestplate", EquipmentSlot.Leggings => "_leggings", EquipmentSlot.Boots => "_boots", _ => "" };
        if (suffix.Length == 0 || !name.EndsWith(suffix, StringComparison.Ordinal))
            return default;
        if (separator < 0 || !armorMaterials.TryGetValue(name[..separator], out var material))
            return default;
        return slot switch
        {
            EquipmentSlot.Helmet => (material.Helmet, material.Durability * 11, material.Toughness),
            EquipmentSlot.Chestplate => (material.Chest, material.Durability * 16, material.Toughness),
            EquipmentSlot.Leggings => (material.Legs, material.Durability * 15, material.Toughness),
            EquipmentSlot.Boots => (material.Boots, material.Durability * 13, material.Toughness),
            _ => default
        };
    }

    // The armor that counts for a mob whose armor applies as it ticks (AppliesArmorOnTick): what it wore by then.
    private (float Armor, float Toughness) appliedArmor;

    private float EquipmentArmor => AppliesArmorOnTick ? appliedArmor.Armor : WornArmor;
    private float EquipmentToughness => AppliesArmorOnTick ? appliedArmor.Toughness : WornToughness;

    private float WornArmor => armorSlots.Append(EquipmentSlot.Body)
        .Sum(slot => GetArmorStats(GetEquipment(slot), slot).Armor);

    private float WornToughness => armorSlots.Sum(slot => GetArmorStats(GetEquipment(slot), slot).Toughness);

    /// <summary>
    /// Whether armor protects the mob only once it has ticked with it on (<see cref="ApplyWornArmor"/>), as vanilla's
    /// <c>detectEquipmentUpdates</c> applies it to every mob; here only a species that overrides this follows it.
    /// </summary>
    private protected virtual bool AppliesArmorOnTick => false;

    private protected void ApplyWornArmor() => appliedArmor = (WornArmor, WornToughness);

    protected void PopulateDefaultArmor() =>
        this.PopulateDefaultArmor(this.Random.NextSingle, this.Random.Next, this.SpecialDifficulty);

    /// <summary>
    /// Vanilla's <c>Mob.populateDefaultEquipmentSlots</c>: a chance of armour, of a tier that may go up three times,
    /// from the helmet down, each piece after the first a chance to stop. Its draws, in vanilla's order, come from
    /// <paramref name="nextFloat"/> and <paramref name="nextInt"/>.
    /// </summary>
    protected void PopulateDefaultArmor(Func<float> nextFloat, Func<int, int> nextInt, float special)
    {
        if (nextFloat() >= 0.15f * special)
            return;

        var tier = nextInt(3);
        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (nextFloat() < 0.1087f)
                tier++;
        }

        // Vanilla's getEquipmentForSlot, by tier.
        ReadOnlySpan<string> materials = ["leather", "copper", "golden", "chainmail", "iron", "diamond"];
        var stopChance = Level.LevelData.Difficulty == Difficulty.Hard ? 0.1f : 0.25f;
        for (var index = 0; index < armorSlots.Length; index++)
        {
            if (index > 0 && nextFloat() < stopChance)
                break;

            var slot = armorSlots[index];
            if (!GetEquipment(slot).IsAir)
                continue;

            var name = slot switch
            {
                EquipmentSlot.Helmet => "helmet",
                EquipmentSlot.Chestplate => "chestplate",
                EquipmentSlot.Leggings => "leggings",
                _ => "boots"
            };
            SetEquipment(slot, ItemsRegistry.GetSingleItem($"minecraft:{materials[tier]}_{name}"));
        }
    }

    private async ValueTask PickupEquipmentAsync()
    {
        if (!CanPickUpLoot || !Alive || !Level.LevelData.GetBooleanRule("mob_griefing"))
            return;
        foreach (var entity in GetEntitiesNear(1.5f).OfType<ItemEntity>().Where(item => item.CanPickup && item.Item.Count > 0).ToArray())
        {
            var item = entity.Item;
            if (!WantsToPickUp(item))
                continue;

            var name = item.Holder.UnlocalizedName;
            var slot = name.EndsWith("_helmet", StringComparison.Ordinal) ? EquipmentSlot.Helmet :
                name.EndsWith("_chestplate", StringComparison.Ordinal) ? EquipmentSlot.Chestplate :
                name.EndsWith("_leggings", StringComparison.Ordinal) ? EquipmentSlot.Leggings :
                name.EndsWith("_boots", StringComparison.Ordinal) ? EquipmentSlot.Boots : EquipmentSlot.MainHand;
            var current = GetEquipment(slot);
            var incomingScore = slot == EquipmentSlot.MainHand ? GetWeaponDamage(item) : GetArmorStats(item, slot).Armor + GetArmorStats(item, slot).Toughness * 0.01f;
            var currentScore = slot == EquipmentSlot.MainHand ? GetWeaponDamage(current) : GetArmorStats(current, slot).Armor + GetArmorStats(current, slot).Toughness * 0.01f;
            if (!current.IsAir && (incomingScore < currentScore || incomingScore == currentScore && item.Damage >= current.Damage))
                continue;

            // Taken as a player's pickup takes it, so one a hopper took or that went through a portal meanwhile isn't
            // equipped as well. Taking draws nothing, so the drop chance is drawn when it was.
            if (entity.TryTake(Level, 1, stack => stack == item) is not { } taken)
                continue;
            if (!current.IsAir && Math.Max(Random.NextSingle() - 0.1f, 0) < GetEquipmentDropChance(slot))
                DropItem(current);
            SetEquipment(slot, taken.Stack);
            equipmentDropChances[slot] = 2;
            PersistenceRequired = true;
            PacketBroadcaster.QueuePacketToLevelInRange(Level, Position, new TakeItemEntityPacket
            {
                CollectedEntityId = entity.EntityId, CollectorEntityId = EntityId, PickupItemCount = 1
            }, EntityId);
            if (taken.Emptied)
                await entity.RemoveAsync();
        }
    }

    /// <summary>
    /// Vanilla's <c>wantsToPickUp</c>: whether the mob considers equipping the item; a species may refuse kinds.
    /// </summary>
    private protected virtual bool WantsToPickUp(ItemStack item) => true;

    protected static float GetWeaponDamage(ItemStack item)
    {
        return CombatItems.Attribute(item, "attack_damage", "mainhand");
    }

    public ItemStack GetEquipment(EquipmentSlot slot)
    {
        lock (equipment)
            return equipment.GetValueOrDefault(slot, ItemStack.Air);
    }

    public void SetEquipment(EquipmentSlot slot, ItemStack item)
    {
        SetEquipmentAndReportChange(slot, item);
    }

    private protected bool SetEquipmentAndReportChange(EquipmentSlot slot, ItemStack item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (!Enum.IsDefined(slot))
            throw new ArgumentOutOfRangeException(nameof(slot));

        var changed = AiTick != 0 && !SameItem(GetEquipment(slot), item);
        StoreEquipment(slot, item);
        FinishEquipmentChange(slot, item, changed);
        return changed;
    }

    private protected void StoreEquipment(EquipmentSlot slot, ItemStack item)
    {
        lock (equipment)
            equipment[slot] = item;
    }

    internal readonly record struct EquipmentRead(EquipmentSlot Slot, ItemStack Item, long Version)
    {
        internal EquipmentRead(EquipmentSlot slot, ItemStack item) : this(slot, item, item.Version) { }
    }

    private bool StillEquipped(EquipmentRead read) =>
        ReferenceEquals(equipment.GetValueOrDefault(read.Slot, ItemStack.Air), read.Item)
        && read.Item.Version == read.Version;

    // Prepare stack copies and run component code before committing either slot.
    internal bool TryReplaceEquipment(
        EquipmentRead expected,
        ItemStack replacement,
        EquipmentRead? ammo = null,
        ItemStack? ammoLeft = null)
    {
        lock (equipment)
        {
            if (!StillEquipped(expected) || ammo is EquipmentRead read && !StillEquipped(read))
                return false;

            equipment[expected.Slot] = replacement;
            if (ammo is EquipmentRead used && ammoLeft is not null)
                equipment[used.Slot] = ammoLeft;
        }

        return true;
    }

    // Called with the level's transfer lock, before the incoming gold leaves its owner.
    private protected bool TrySwapOffHandForGold(
        AbstractLevel level, EquipmentRead hand, ItemStack gold, ItemEntity? drop)
    {
        lock (equipment)
        {
            if (!StillEquipped(hand) || drop is not null && !level.TryAddEntity(drop, hostOwned: true))
                return false;

            equipment[EquipmentSlot.OffHand] = gold;
            return true;
        }
    }

    private protected void ReleaseConvertedOffHand(ItemStack dropped)
    {
        lock (equipment)
        {
            if (ReferenceEquals(equipment.GetValueOrDefault(EquipmentSlot.OffHand), dropped))
                equipment.Remove(EquipmentSlot.OffHand);
        }
    }

    private protected void FinishEquipmentChange(EquipmentSlot slot, ItemStack item, bool changed)
    {
        if (changed)
            PlayEquipSound(slot, item);
    }

    private sealed record ShearedEquipment(EquipmentSlot Slot, ItemStack Item, string Sound, VectorD DropPosition);

    // Vanilla's interaction entry can do species-specific work before the shared mob action.
    internal virtual void BeginPlayerInteraction(IPlayer player)
    {
    }

    /// <summary>Apply the packet's secondary use to mobs that handle it.</summary>
    internal virtual ValueTask<bool> InteractWithSecondaryUseAsync(
        IPlayer player, InteractionHand hand, bool secondaryAction) => InteractAsync(player, hand);

    /// <summary>Handles a shears click or refuses an expired click before ordinary mob use can run.</summary>
    internal async ValueTask<bool> TryHandleShearsAsync(MobUse use)
    {
        if (use.UsedItem is not { Count: > 0, Holder.Id: ItemIds.Shears })
            return false;

        var player = use.Player;
        if (player.GameMode == GameMode.Spectator)
            return true;

        var level = use.Level;
        var position = Position;
        if (!TryCommitMobUse(use, out var removal, out var leads))
        {
            await player.SyncInventorySlotAsync(use.Slot);
            return true;
        }

        if (removal is null && leads is null)
            return false;

        if (removal is not null)
        {
            if (AiTick != 0)
                level.EmitGameEvent(MobGameEvent.Unequip, position, this);
            level.EmitGameEvent(MobGameEvent.Shear, position, player);
            level.DropItemAt(removal.DropPosition, removal.Item, new VectorD(0, 0.2, 0));
            await player.FireProgressAsync("player_sheared_equipment", item: removal.Item, entity: this);

            if (!Silent)
                QueueEquipmentSound(removal.Sound, level.NextSoundSeed());
        }
        else
        {
            FinishShearingLeads(level, player, position, leads!);
        }

        await player.SyncInventorySlotAsync(use.Slot);
        await player.FireProgressAsync("player_interacted_with_entity", item: use.UsedItem, entity: this);
        // Vanilla's SUCCESS is predicted by the clicking client and sent to the observers.
        player.SwingForUse(use.Hand, use.UsedItem, includeSelf: false);
        return true;
    }

    private bool TryCommitMobUse(MobUse use, out ShearedEquipment? removal, out List<VectorD>? leads)
    {
        removal = null;
        leads = null;
        var player = use.Player;
        var level = use.Level;
        lock (level.Fluids.TickLock)
        {
            if (!player.Connected || !player.Alive || player.Respawning || player.HasPendingTeleport
                || player.GameMode == GameMode.Spectator || !ReferenceEquals(player.Level, level)
                || use.Hand == InteractionHand.MainHand && player.CurrentHeldItemSlot != use.Slot
                || !player.Inventory.TryLock(out var handLock))
            {
                return false;
            }

            using (handLock)
            using (level.TransferLock.Enter())
            {
                var held = player.Inventory.GetItem(use.Slot);
                if (!IsResidentForUse(level) || !ReferenceEquals(held, use.Item)
                    || held is not null && (held.Count != use.UsedItem?.Count || !held.Equals(use.UsedItem)))
                {
                    return false;
                }

                if (held is not { Count: > 0, Holder.Id: ItemIds.Shears } shears)
                    return true;

                leads = CutLeads(level);
                var creative = player.GameMode == GameMode.Creative;
                if (leads is null && !use.SecondaryAction && CanShearEquipment(player))
                {
                    removal = FindShearableEquipment(creative);
                    if (removal is not null)
                        StoreEquipment(removal.Slot, ItemStack.Air);
                }

                if ((removal is not null || leads is not null) && !creative
                    && CombatItems.HurtItem(shears, 1) && shears.Count == 0)
                {
                    player.Inventory.SetItem(use.Slot, null);
                }

                return true;
            }
        }
    }

    private bool IsResidentForUse(AbstractLevel level) =>
        Alive && !IsRemoved && ReferenceEquals(Level, level)
        && level.GetRegionForLocation(Position)?.Entities.TryGetValue(EntityId, out var resident) == true
        && ReferenceEquals(resident, this);

    private protected virtual bool CanShearEquipment(IPlayer player) => Passengers.Count == 0;

    // Most native attachments are the rider's seat. Dynamic seats supply their static attachment separately.
    private protected virtual VectorD ShearedEquipmentOffset
    {
        get
        {
            var count = MaximumPassengers;
            var attachment = VectorD.Zero;
            for (var seat = 0; seat < count; seat++)
                attachment += PassengerAttachmentPoint(seat, this, count);

            attachment /= count;
            var yaw = Yaw * (Math.PI / 180);
            var sin = Math.Sin(yaw);
            var cos = Math.Cos(yaw);
            return new VectorD(attachment.X * cos + attachment.Z * sin, attachment.Y,
                -attachment.X * sin + attachment.Z * cos);
        }
    }

    private ShearedEquipment? FindShearableEquipment(bool creative)
    {
        // Vanilla's equipment slot order puts nautilus body armor before the saddle.
        foreach (var (slot, _) in SavedEquipmentSlots)
        {
            var item = GetEquipment(slot);
            if (item.IsAir || Wearable.Of(item)?.ShearingSound is not string sound)
                continue;

            if (!creative && CombatItems.EnchantmentLevel(item, EnchantmentsRegistry.BindingCurse) > 0)
                continue;

            return new ShearedEquipment(slot, item, sound, Position + ShearedEquipmentOffset);
        }

        return null;
    }

    /// <summary>
    /// The sound the mob plays when <paramref name="item"/> goes in <paramref name="slot"/>, its own slot: the item's
    /// equip sound unless the species has its own, or null for none.
    /// </summary>
    protected virtual string? GetEquipSound(EquipmentSlot slot, ItemStack item)
    {
        if (item.GetComponent<EquippableDataComponent>(DataComponentType.Equippable) is { } custom)
            return custom.EquipSound.ResourceLocation;

        var component = CombatItems.Component(item, "equippable");
        if (component.ValueKind != JsonValueKind.Object || !component.TryGetProperty("equip_sound", out var sound))
            return "minecraft:item.armor.equip_generic";

        return sound.ValueKind == JsonValueKind.String ? sound.GetString() : null;
    }

    // Vanilla's LivingEntity.onEquipItem: once the mob has ticked, a different item that goes in its own slot plays
    // its equip sound where the mob is. Vanilla seeds that sound from the mob's random, not the level's sound stream,
    // so it takes a long from the mob's random even where no player hears it.
    private void PlayEquipSound(EquipmentSlot slot, ItemStack item)
    {
        if (Silent || EquippableSlot(item) != slot || GetEquipSound(slot, item) is not string sound)
            return;

        QueueEquipmentSound(sound, Random.NextInt64());
    }

    private void QueueEquipmentSound(string sound, long seed) =>
        PacketBroadcaster.QueuePacketToLevelInRange(Level, Position, new SoundPacket
        {
            SoundLocation = sound,
            SoundPosition = new SoundPosition(Position.X, Position.Y, Position.Z),
            Category = MobSoundCategory,
            Volume = 1,
            Pitch = 1,
            Seed = seed
        });

    // Vanilla's ItemStack.isSameItemSameComponents, with air as the empty stack.
    private protected static bool SameItem(ItemStack previous, ItemStack next)
    {
        if (previous.IsAir || next.IsAir)
            return previous.IsAir && next.IsAir;

        return previous.Equals(next);
    }

    // The slot of the item's equippable component, from the stack's own component or its item's default.
    private protected static EquipmentSlot? EquippableSlot(ItemStack item)
    {
        if (item.IsAir || item.RemoveComponents.Contains(DataComponentType.Equippable))
            return null;

        if (item.GetComponent<EquippableDataComponent>(DataComponentType.Equippable) is { } custom)
            return custom.Slot;

        var component = CombatItems.Component(item, "equippable");
        if (component.ValueKind != JsonValueKind.Object || !component.TryGetProperty("slot", out var slot))
            return null;

        return slot.GetString() switch
        {
            "mainhand" => EquipmentSlot.MainHand,
            "offhand" => EquipmentSlot.OffHand,
            "feet" => EquipmentSlot.Boots,
            "legs" => EquipmentSlot.Leggings,
            "chest" => EquipmentSlot.Chestplate,
            "head" => EquipmentSlot.Helmet,
            "body" => EquipmentSlot.Body,
            "saddle" => EquipmentSlot.Saddle,
            _ => null
        };
    }

    // Each slot as the mob's own ticks last sent it, vanilla's lastEquipmentItems, with the stack that was read then.
    private readonly Dictionary<EquipmentSlot, SentEquipment> sentEquipment = [];

    private readonly record struct SentEquipment(EquipmentRead Source, ItemStack Copy);

    /// <summary>
    /// Vanilla's <c>LivingEntity.detectEquipmentUpdates</c>: sends the slots that changed since the mob's last tick, and
    /// all of its gear in its first. Two hands that swapped are sent as the swap's entity event instead.
    /// </summary>
    private void SendEquipmentChanges()
    {
        List<Equipment>? changes = null;
        foreach (var (slot, _) in SavedEquipmentSlots)
        {
            var current = new EquipmentRead(slot, GetEquipment(slot));
            var sent = sentEquipment.TryGetValue(slot, out var last)
                ? last
                : new SentEquipment(default, ItemStack.Air);

            // The version counts every change to a stack but a direct edit of its list of removed components.
            if (ReferenceEquals(sent.Source.Item, current.Item)
                && sent.Source.Version == current.Version
                && RemovesSameComponents(sent.Copy, current.Item))
            {
                continue;
            }

            if (MatchesSent(sent.Copy, current.Item))
            {
                sentEquipment[slot] = sent with { Source = current };
                continue;
            }

            changes ??= [];
            changes.Add(new Equipment { Slot = slot, Item = CopyOf(current.Item) });
            sentEquipment[slot] = sent with { Source = current };
        }

        if (changes is null)
            return;

        if (TakeHandSwap(changes))
            SendEntityEvent(HandSwapEvent);

        if (changes.Count == 0)
            return;

        foreach (var change in changes)
            sentEquipment[change.Slot] = sentEquipment[change.Slot] with { Copy = change.Item };

        var packet = new SetEquipmentPacket { EntityId = EntityId, Equipment = changes };
        PacketBroadcaster.QueuePacketToLevelInRange(Level, Position, packet, EntityId);
    }

    // The entity event that makes clients swap what the entity holds.
    private const byte HandSwapEvent = 55;

    // Takes both hands out of the changes when each now holds what the other was last sent with.
    private bool TakeHandSwap(List<Equipment> changes)
    {
        var mainHand = changes.Find(change => change.Slot == EquipmentSlot.MainHand);
        var offHand = changes.Find(change => change.Slot == EquipmentSlot.OffHand);
        if (mainHand is null || offHand is null)
            return false;

        var swapped = MatchesSent(LastSent(EquipmentSlot.OffHand), mainHand.Item)
            && MatchesSent(LastSent(EquipmentSlot.MainHand), offHand.Item);
        if (!swapped)
            return false;

        sentEquipment[EquipmentSlot.MainHand] = sentEquipment[EquipmentSlot.MainHand] with { Copy = mainHand.Item };
        sentEquipment[EquipmentSlot.OffHand] = sentEquipment[EquipmentSlot.OffHand] with { Copy = offHand.Item };
        changes.Remove(mainHand);
        changes.Remove(offHand);
        return true;
    }

    private ItemStack LastSent(EquipmentSlot slot) =>
        sentEquipment.TryGetValue(slot, out var sent) ? sent.Copy ?? ItemStack.Air : ItemStack.Air;

    // Vanilla's ItemStack.matches, which unlike SameItem compares the counts and the removed components too.
    private static bool MatchesSent(ItemStack sent, ItemStack current)
    {
        if (IsEmpty(sent) && IsEmpty(current))
            return true;

        return sent.Count == current.Count
            && SameItem(sent, current)
            && RemovesSameComponents(sent, current);
    }

    // Whether the removals of two stacks of one item hide the same components from a client.
    private static bool RemovesSameComponents(ItemStack sent, ItemStack current)
    {
        if (sent.RemoveComponents.Count == 0 && current.RemoveComponents.Count == 0)
            return true;

        // Holds the defaults every item has, and those a plugin gave its own item.
        var fresh = new ItemStack(current.Holder);
        return LacksRemoved(sent, current, fresh) && LacksRemoved(current, sent, fresh);
    }

    // Whether the other stack doesn't show anything this one removes: it removes it too, or has none of its own nor by
    // default. A stack that lists a removal directly may still hold the component it hides, which its copy doesn't.
    private static bool LacksRemoved(ItemStack item, ItemStack other, ItemStack fresh)
    {
        foreach (var type in item.RemoveComponents)
        {
            if (other.RemoveComponents.Contains(type))
                continue;

            if (other.ContainsKey(type) || fresh.ContainsKey(type) || HasVanillaDefault(other, type))
                return false;
        }

        return true;
    }

    private static bool HasVanillaDefault(ItemStack item, DataComponentType type)
    {
        if (!DataComponentTypesRegistry.IsVanilla(type))
            return false;

        var name = OpaqueDataComponent.GetIdentifier(type)["minecraft:".Length..];
        return CombatItems.Component(item, name).ValueKind != JsonValueKind.Undefined;
    }

    private protected static bool IsEmpty(ItemStack item) => item.IsAir || item.Count <= 0;

    private static ItemStack CopyOf(ItemStack item) => IsEmpty(item) ? ItemStack.Air : new ItemStack(item, item.Count);

    // What a client that starts to see the mob is told, vanilla's ServerEntity.sendPairingData.
    private void SynchronizeEquipment()
    {
        var snapshot = EquipmentPacket();
        if (snapshot.Equipment.Count > 0)
            PacketBroadcaster.QueuePacketToLevelInRange(Level, Position, snapshot, EntityId);
    }

    internal ValueTask SendEquipmentToAsync(Player player)
    {
        var snapshot = EquipmentPacket();
        return snapshot.Equipment.Count == 0 ? default : player.Client.QueuePacketAsync(snapshot);
    }

    private SetEquipmentPacket EquipmentPacket()
    {
        lock (equipment)
        {
            return new SetEquipmentPacket
            {
                EntityId = EntityId,
                Equipment = equipment.Select(pair => new Equipment { Slot = pair.Key, Item = pair.Value }).ToList()
            };
        }
    }

    internal bool DamageEquipment(EquipmentSlot slot, int amount)
    {
        var item = GetEquipment(slot);
        var broke = CombatItems.HurtItem(item, amount, slot is not EquipmentSlot.MainHand and not EquipmentSlot.OffHand);
        if (broke && item.Count == 0)
            SetEquipment(slot, ItemStack.Air);

        return broke;
    }

    private bool droppingDeathLoot;

    protected void DropItem(Item item, int count = 1)
    {
        if (count <= 0)
            return;
        var stack = ItemsRegistry.GetSingleItem(item);
        stack.Count = count;
        DropItem(stack);
    }

    protected void DropItem(ItemStack item)
    {
        // Legacy death handlers use the same origin as the entity loot table.
        this.DropItem(item, droppingDeathLoot ? 0 : 0.5);
    }

    private void DropItem(ItemStack item, double height)
    {
        var dropsDisabled = deathStarted != 0 && !Level.LevelData.GetBooleanRule("mob_drops");
        if (item.Count <= 0 || item.IsAir || dropsDisabled)
            return;

        var entity = new ItemEntity
        {
            Level = Level,
            EntityId = Server.GetNextEntityId(),
            Position = Position + new VectorD(0, height, 0),
            Item = item
        };
        if (Level.TryAddEntity(entity))
            entity.SpawnEntity(new Velocity(0, 0.2f, 0));
    }

    public override void SpawnEntity(Velocity? velocity = null, int additionalData = 0)
    {
        base.SpawnEntity(velocity, additionalData);
        SynchronizeEquipment();
        if (Passengers.Count > 0)
            SynchronizePassengers();
    }
}
