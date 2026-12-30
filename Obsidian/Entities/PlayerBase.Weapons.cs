using Microsoft.Extensions.Logging;
using Obsidian.API.Events;
using Obsidian.API.Inventory;
using Obsidian.API.Inventory.DataComponents;
using Obsidian.Entities.AI;
using Obsidian.Net;
using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.WorldData;
using System.Text.Json;

namespace Obsidian.Entities;

public partial class PlayerBase
{
    private ItemStack? usingWeapon;
    private int weaponSlot;
    private int weaponTicks;

    // A shield blocks from this many ticks after it's raised (vanilla's block_delay_seconds of 0.25).
    private const int ShieldDelayTicks = 5;

    // How long an axe's blow puts shields down for, and a warden's.
    private const int ShieldDisableTicks = 100;

    /// <summary>
    /// Whether a shield is raised and past its delay, so that it blocks what comes from the front. One that broke while
    /// raised is empty and blocks nothing.
    /// </summary>
    internal bool IsShieldRaised =>
        usingWeapon is { Count: > 0 } weapon && weapon.Is(ItemsRegistry.Shield) && weaponTicks >= ShieldDelayTicks;

    /// <summary>How much of a disabled shield's cooldown is left, from 1 down to 0.</summary>
    internal float ShieldCooldownFraction => (float)shieldCooldown / ShieldDisableTicks;

    private int riptideTicks;
    private float riptideDamage;
    private readonly Dictionary<int, int> spearContacts = [];

    public async ValueTask UseItemAsync(InteractionHand hand = InteractionHand.MainHand)
    {
        var use = new PlayerInteractEventArgs(this, Server)
        {
            Item = hand == InteractionHand.MainHand ? GetHeldItem() : GetOffHandItem(),
            Hand = hand,
        };

        await Server.EventDispatcher.ExecuteEventAsync(use);
        if (use.IsCancelled)
            return;

        if (use.Item is { Count: > 0 } stack
            && Plugins.ItemBehaviors.CanUseItems(this)
            && await Plugins.ItemBehaviors.UseAsync(new ItemUseContext { Player = this, Stack = stack, Hand = hand }))
        {
            return;
        }

        // Vanilla's Item.use for items whose owner class has a counterpart (throwables, eyes of ender), by owner class.
        if (use.Item is { Count: > 0 } thrown && ItemUseBehaviors.For(thrown) is { } useBehavior)
        {
            await useBehavior.UseAsync(this, hand, thrown);
            return;
        }

        if (use.Item is { Count: > 0 } boat && await VehicleItems.UseBoatAsync(this, hand, boat))
            return;

        await StartUsingItemAsync(hand);
    }

    public void StopUsingItem()
    {
        CancelWeaponUse();
        CancelEating();
    }

    private void PlayEquipSound(ItemStack item)
    {
        var equippable = item.GetComponent<EquippableDataComponent>(DataComponentType.Equippable);
        var sound = equippable?.EquipSound.ResourceLocation;
        if (sound is null)
        {
            var component = CombatItems.Component(item, "equippable");
            if (component.ValueKind == JsonValueKind.Object
                && component.TryGetProperty("equip_sound", out var name)
                && name.ValueKind == JsonValueKind.String)
            {
                sound = name.GetString();
            }
        }

        if (sound is null || Silent)
            return;

        var packet = new SoundPacket
        {
            SoundLocation = sound,
            SoundPosition = new SoundPosition(Position.X, Position.Y, Position.Z),
            Category = SoundCategory.Players,
            Volume = 1,
            Pitch = 1,
            Seed = Globals.Random.NextInt64()
        };

        PacketBroadcaster.QueuePacketToLevelInRange(Level, Position, packet);
    }

    internal async ValueTask StartUsingItemAsync(InteractionHand hand)
    {
        if (!Alive || Respawning || GameMode == GameMode.Spectator || usingWeapon != null || eatingItem != null)
            return;

        var slot = hand == InteractionHand.OffHand ? 45 : CurrentHeldItemSlot;
        var item = Inventory.GetItem(slot);
        if (item is not { Count: > 0 } || item.IsAir)
            return;

        var armorSlot = CombatItems.PlayerArmorSlot(item);
        if (armorSlot >= 0)
        {
            await EquipArmorAsync(item, slot, armorSlot);
            return;
        }

        var charged = item.GetComponent<SimpleDataComponent<ImmutableArray<ItemStack>>>(
            DataComponentType.ChargedProjectiles);
        if (item.Is(ItemsRegistry.Crossbow) && charged?.Value is { Length: > 0 } loaded)
        {
            await FireChargedCrossbowAsync(item, slot, loaded);
            return;
        }

        var spear = CombatItems.Component(item, "kinetic_weapon").ValueKind == JsonValueKind.Object;
        var bundle = ItemOwners.IsBundle(item);
        var usable = item.Holder.Id is ItemIds.Bow or ItemIds.Crossbow or ItemIds.Trident or ItemIds.Shield;
        if (!usable && !spear && !bundle)
        {
            StartEating(hand);
            return;
        }

        if (!CanStartUsing(item))
            return;

        usingWeapon = item;
        weaponSlot = slot;
        weaponTicks = 0;
        spearContacts.Clear();
        LivingBitMask |= LivingBitMask.HandActive;
        if (hand == InteractionHand.OffHand)
            LivingBitMask |= LivingBitMask.ActiveHand;
        else
            LivingBitMask &= ~LivingBitMask.ActiveHand;

        SyncFoodMetadata();
        EmitShieldUse(MobGameEvent.ItemInteractStart);
    }

    // Vanilla's ItemStack.causeUseVibration, which the start and the end of using a shield are heard by. A broken one
    // is empty and has none.
    private void EmitShieldUse(MobGameEvent kind)
    {
        var usesShield = usingWeapon is { Count: > 0 } weapon && weapon.Is(ItemsRegistry.Shield);
        if (usesShield && Level is AbstractLevel level)
            level.EmitGameEvent(kind, Position, this);
    }

    /// <summary>Swaps a worn item into its armor slot, unless the piece there is cursed with binding.</summary>
    private async ValueTask EquipArmorAsync(ItemStack item, int slot, int armorSlot)
    {
        var existing = Inventory.GetItem(armorSlot);
        var cursed = CombatItems.EnchantmentLevel(existing, EnchantmentsRegistry.BindingCurse) > 0;
        if (cursed && GameMode != GameMode.Creative)
            return;

        var equipped = new ItemStack(item);
        Inventory.SetItem(armorSlot, equipped);
        Inventory.RemoveItem(slot, 1);
        if (existing is { Count: > 0 } && !existing.IsAir)
            Inventory.SetItem(slot, existing);

        // Vanilla's LivingEntity.onEquipItem: a changed equipment slot plays its equip sound to everyone nearby.
        if (!equipped.Equals(existing))
            PlayEquipSound(equipped);

        await SyncInventorySlotAsync(slot);
        await SyncInventorySlotAsync(armorSlot);
    }

    private async ValueTask FireChargedCrossbowAsync(ItemStack item, int slot, ImmutableArray<ItemStack> loaded)
    {
        if (await ShootCrossbowAsync(item, loaded))
        {
            this.Statistics.Increment(item.Holder.UnlocalizedName, type: "minecraft:used");
            item[DataComponentType.ChargedProjectiles] = ComponentBuilder.ChargedProjectiles with { Value = [] };
            var fireworks = loaded.Any(projectile => projectile.Is(ItemsRegistry.FireworkRocket));
            await DamageInventoryItemAsync(slot, fireworks ? 3 : 1);
            await SyncInventorySlotAsync(slot);
        }
    }

    /// <summary>
    /// A bow or crossbow needs ammunition outside creative, a shield can't be raised while disabled, and a trident
    /// can't be used about to break, or with riptide out of water and rain.
    /// </summary>
    private bool CanStartUsing(ItemStack item)
    {
        if (item.Holder.Id is ItemIds.Bow or ItemIds.Crossbow
            && FindAmmunition(item.Is(ItemsRegistry.Crossbow)) < 0
            && GameMode != GameMode.Creative)
        {
            return false;
        }

        if (item.Is(ItemsRegistry.Shield) && shieldCooldown > 0)
            return false;

        if (item.Is(ItemsRegistry.Trident)
            && (item.Damage >= CombatItems.MaxDamage(item) - 1
                || CombatItems.EnchantmentLevel(item, EnchantmentsRegistry.Riptide) > 0 && !IsWet()))
        {
            return false;
        }

        return true;
    }

    internal void CancelWeaponUse()
    {
        if (usingWeapon == null)
            return;

        // Vanilla's stopUsingItem: the end of a use is heard, for items whose use_effects allow it. The brush and the
        // shield emit it here (see known-gaps/brushing-and-armor-stands.md); a broken one is empty and has none.
        if (usingWeapon.Is(ItemsRegistry.Brush) && usingWeapon.Count > 0 && Level is WorldData.AbstractLevel level)
            level.EmitGameEvent(WorldData.MobGameEvent.ItemInteractFinish, Position, this);

        EmitShieldUse(MobGameEvent.ItemInteractFinish);
        usingWeapon = null;
        weaponTicks = 0;
        spearContacts.Clear();
        LivingBitMask &= ~(LivingBitMask.HandActive | LivingBitMask.ActiveHand);
        SyncFoodMetadata();
    }

    private bool IsWet()
    {
        var terrain = new MobTerrain(Level);
        return terrain.GetBlock((Vector)Position.Floor())?.RegistryId == BlockIds.Water
            || terrain.IsRainingAt((Vector)Position.Floor());
    }

    private int FindAmmunition(bool crossbow)
    {
        var slots = new[] { 45, (int)CurrentHeldItemSlot }.Concat(Enumerable.Range(9, 36)).Distinct();
        foreach (var slot in slots)
        {
            if (Inventory.GetItem(slot) is { Count: > 0 } item &&
                (item.Holder.Id is ItemIds.Arrow or ItemIds.TippedArrow or ItemIds.SpectralArrow
                    || crossbow
                        && (slot == 45 || slot == CurrentHeldItemSlot)
                        && item.Is(ItemsRegistry.FireworkRocket)))
            {
                return slot;
            }
        }

        return -1;
    }

    /// <summary>The stack in <paramref name="ammunitionSlot"/>, or in creative without one, a free arrow.</summary>
    private ItemStack? GetAmmunition(int ammunitionSlot)
    {
        if (ammunitionSlot >= 0)
            return Inventory.GetItem(ammunitionSlot)!;

        return GameMode == GameMode.Creative ? new ItemStack(ItemsRegistry.Arrow) : null;
    }

    private int CrossbowChargeTicks(ItemStack item)
    {
        var quickCharge = CombatItems.EnchantmentLevel(item, EnchantmentsRegistry.QuickCharge);
        return Math.Max(1, (int)((1.25f - 0.25f * quickCharge) * 20));
    }

    public async ValueTask ReleaseUsingItemAsync()
    {
        CancelEating();
        if (usingWeapon is not { } item)
            return;

        var slot = weaponSlot;
        var ticks = weaponTicks;
        var valid = ReferenceEquals(Inventory.GetItem(slot), item)
            && item.Count > 0
            && (slot == 45 || slot == CurrentHeldItemSlot)
            && Alive
            && !Respawning;
        CancelWeaponUse();
        if (!valid)
            return;

        if (item.Is(ItemsRegistry.Bow))
            await ReleaseBowAsync(item, slot, ticks);
        else if (item.Is(ItemsRegistry.Trident) && ticks >= 10)
            await ReleaseTridentAsync(item, slot);
    }

    private async ValueTask ReleaseBowAsync(ItemStack item, int slot, int ticks)
    {
        var draw = ticks / 20f;
        draw = Math.Min(1, (draw * draw + draw * 2) / 3);
        if (draw < 0.1f)
            return;

        var ammunitionSlot = FindAmmunition(false);
        var ammunition = GetAmmunition(ammunitionSlot);
        if (ammunition == null)
            return;

        var infinite = GameMode == GameMode.Creative
            || ammunition.Is(ItemsRegistry.Arrow)
                && CombatItems.EnchantmentLevel(item, EnchantmentsRegistry.Infinity) > 0;
        var pickup = infinite ? ArrowPickup.CreativeOnly : ArrowPickup.Allowed;
        if (!ShootArrow(item, ammunition, draw * 3, draw == 1, pickup))
            return;

        if (!infinite && ammunitionSlot >= 0)
        {
            Inventory.RemoveItem(ammunitionSlot, 1);
            await SyncInventorySlotAsync(ammunitionSlot);
        }

        this.Statistics.Increment(item.Holder.UnlocalizedName, type: "minecraft:used");
        await DamageInventoryItemAsync(slot, 1);
    }

    private async ValueTask ReleaseTridentAsync(ItemStack item, int slot)
    {
        var riptide = CombatItems.EnchantmentLevel(item, EnchantmentsRegistry.Riptide);
        if (riptide > 0)
        {
            await StartRiptideAsync(item, slot, riptide);
            return;
        }

        var thrown = new Trident
        {
            Level = Level,
            EntityId = Obsidian.Server.GetNextEntityId(),
            Owner = this,
            Position = Position + new VectorD(0, 1.52, 0),
            Motion = ShotDirection(0) * 2.5 + CombatMotion,
            Weapon = new ItemStack(item),
            PickupItem = new ItemStack(item),
            Pickup = GameMode == GameMode.Creative ? ArrowPickup.CreativeOnly : ArrowPickup.Allowed,
            LoyaltyLevel = CombatItems.EnchantmentLevel(item, EnchantmentsRegistry.Loyalty)
        };

        if (!Level.TryAddEntity(thrown))
            return;

        this.Statistics.Increment(item.Holder.UnlocalizedName, type: "minecraft:used");
        await DamageInventoryItemAsync(slot, 1);
        thrown.PickupItem = new ItemStack(item);
        if (GameMode != GameMode.Creative)
        {
            Inventory.RemoveItem(slot, 1);
            await SyncInventorySlotAsync(slot);
        }

        thrown.SpawnEntity();
    }

    private async ValueTask StartRiptideAsync(ItemStack item, int slot, int riptide)
    {
        if (!IsWet())
            return;

        await DamageInventoryItemAsync(slot, 1);
        this.Statistics.Increment(item.Holder.UnlocalizedName, type: "minecraft:used");
        riptideTicks = 20;
        riptideDamage = CombatItems.Attribute(item, "attack_damage", "mainhand", 0);
        LivingBitMask |= LivingBitMask.InRiptideSpinAttack;
        var lift = MovementFlags.HasFlag(MovementFlags.OnGround) ? new VectorD(0, 1.2, 0) : VectorD.Zero;
        ApplyImpulse(GetLookDirection() * (1.5f + riptide * 0.75f) + lift);
        SyncFoodMetadata();
    }

    /// <summary>
    /// Vanilla's <c>Entity.getHandHoldingItemAngle</c> for a player: where a held item sits, half a block out from the
    /// body, on the arm that holds it (the other arm only when just the off hand holds it, else the main arm).
    /// </summary>
    internal VectorD HandHoldingItemAngle(Item item)
    {
        var mainHandHolds = Inventory.GetItem(CurrentHeldItemSlot) is { Count: > 0 } main && main.Is(item);
        var offHandHolds = Inventory.GetItem(45) is { Count: > 0 } off && off.Is(item);
        // Vanilla Entity.getHandHoldingItemAngle: the opposite arm only when the off hand alone holds the item.
        var holdingArm = offHandHolds && !mainHandHolds
            ? (ClientInformation.MainHand == HumanoidArm.Right ? HumanoidArm.Left : HumanoidArm.Right)
            : ClientInformation.MainHand;
        var yaw = (Yaw + (holdingArm == HumanoidArm.Right ? 80 : -80)) * Math.PI / 180;
        return new VectorD(-Math.Sin(yaw), 0, Math.Cos(yaw)) * 0.5;
    }

    internal VectorD ShotDirection(float angle)
    {
        VectorD direction = GetLookDirection();
        var radians = angle * Math.PI / 180;
        direction = new VectorD(
            direction.X * Math.Cos(radians) - direction.Z * Math.Sin(radians),
            direction.Y,
            direction.X * Math.Sin(radians) + direction.Z * Math.Cos(radians));
        // Vanilla's triangular inaccuracy distribution, with divergence 1.
        direction += new VectorD(
            (Globals.Random.NextDouble() - Globals.Random.NextDouble()) * 0.0172275,
            (Globals.Random.NextDouble() - Globals.Random.NextDouble()) * 0.0172275,
            (Globals.Random.NextDouble() - Globals.Random.NextDouble()) * 0.0172275);
        return direction / direction.Magnitude;
    }

    private bool ShootArrow(
        ItemStack weapon,
        ItemStack ammunition,
        float speed,
        bool critical,
        ArrowPickup pickup,
        float angle = 0,
        bool crossbow = false)
    {
        var arrow = new Arrow
        {
            Level = Level,
            EntityId = Obsidian.Server.GetNextEntityId(),
            Owner = this,
            Type = ammunition.Is(ItemsRegistry.SpectralArrow) ? EntityType.SpectralArrow : EntityType.Arrow,
            Position = Position + new VectorD(0, 1.52, 0),
            Motion = ShotDirection(angle) * speed + (crossbow ? VectorD.Zero : CombatMotion),
            Weapon = new ItemStack(weapon),
            PickupItem = new ItemStack(ammunition),
            Pickup = pickup,
            Crit = critical,
            HitSound = crossbow ? Arrow.CrossbowHitSound : Arrow.DefaultHitSound,
            PiercingLevel = crossbow ? CombatItems.EnchantmentLevel(weapon, EnchantmentsRegistry.Piercing) : 0,
            KnockbackLevel = CombatItems.EnchantmentLevel(weapon, EnchantmentsRegistry.Punch),
            FireSeconds = CombatItems.EnchantmentLevel(weapon, EnchantmentsRegistry.Flame) > 0 ? 5 : 0,
            Effect = ammunition.Is(ItemsRegistry.SpectralArrow) ? (int)PotionEffect.Glowing - 1 : -1,
            EffectDuration = ammunition.Is(ItemsRegistry.SpectralArrow) ? 200 : 0
        };

        var power = CombatItems.EnchantmentLevel(weapon, EnchantmentsRegistry.Power);
        if (power > 0)
            arrow.Damage += power * 0.5f + 0.5f;

        if (!Level.TryAddEntity(arrow))
            return false;

        arrow.SpawnEntity();
        return true;
    }

    private ValueTask<bool> ShootCrossbowAsync(ItemStack weapon, ImmutableArray<ItemStack> ammunition)
    {
        var fired = false;
        for (var index = 0; index < ammunition.Length; index++)
        {
            var angle = CrossbowShotAngle(index);
            var round = ammunition[index];
            if (round.Is(ItemsRegistry.FireworkRocket))
            {
                fired |= ShootCrossbowRocket(round, angle);
            }
            else
            {
                var pickup = GameMode == GameMode.Creative || index > 0
                    ? ArrowPickup.CreativeOnly
                    : ArrowPickup.Allowed;
                fired |= ShootArrow(weapon, round, 3.15f, true, pickup, angle, true);
            }
        }

        return ValueTask.FromResult(fired);
    }

    /// <summary>
    /// A multishot crossbow fires its first round straight ahead, the others 10 degrees to each side.
    /// </summary>
    private static int CrossbowShotAngle(int index)
    {
        if (index == 0)
            return 0;

        return index % 2 == 1 ? -10 : 10;
    }

    private bool ShootCrossbowRocket(ItemStack round, int angle)
    {
        var rocket = new FireworkRocket
        {
            Level = Level,
            EntityId = Obsidian.Server.GetNextEntityId(),
            Owner = this,
            Item = new ItemStack(round),
            Position = Position + new VectorD(0, 1.52, 0),
            Motion = ShotDirection(angle) * 1.6,
            ShotAtAngle = true
        };

        if (!Level.TryAddEntity(rocket))
            return false;

        rocket.SpawnEntity();
        return true;
    }

    internal async ValueTask TickWeaponUseAsync()
    {
        if (!Alive || Respawning)
        {
            riptideTicks = 0;
            LivingBitMask &= ~LivingBitMask.InRiptideSpinAttack;
            CancelWeaponUse();
            return;
        }

        if (riptideTicks > 0)
            await TickRiptideAsync();

        if (usingWeapon is not { } item)
            return;

        if (IsSpentBrush(item))
        {
            await TickSpentBrushAsync();
            return;
        }

        var lostWeapon = !Alive
            || Respawning
            || GameMode == GameMode.Spectator
            || !ReferenceEquals(Inventory.GetItem(weaponSlot), item)
            || item.Count <= 0
            || weaponSlot != 45 && weaponSlot != CurrentHeldItemSlot;
        if (lostWeapon)
        {
            CancelWeaponUse();
            return;
        }

        if (ItemOwners.IsBundle(item))
        {
            await TickBundleUseAsync(item);
            return;
        }

        if (item.Is(ItemsRegistry.Brush))
        {
            await TickBrushingAsync(item);
            return;
        }

        weaponTicks++;
        if (item.Is(ItemsRegistry.Crossbow) && weaponTicks >= CrossbowChargeTicks(item))
        {
            await ChargeCrossbowAsync(item);
        }
        else if (CombatItems.Component(item, "kinetic_weapon") is { ValueKind: JsonValueKind.Object } kinetic)
        {
            await TickSpearAsync(item, kinetic);
        }
    }

    /// <summary>A riptide spin ends after its ticks run out, or on hitting the first living entity it meets.</summary>
    private async ValueTask TickRiptideAsync()
    {
        if (--riptideTicks == 0)
        {
            LivingBitMask &= ~LivingBitMask.InRiptideSpinAttack;
            SyncFoodMetadata();
        }
        else
        {
            await HitRiptideTargetAsync();
        }
    }

    private async ValueTask HitRiptideTargetAsync()
    {
        foreach (var target in Level.GetEntitiesInRange(Position, 1.5f).OfType<Living>())
        {
            if (!ReferenceEquals(target, this))
            {
                await target.DamageCombatAsync(this, riptideDamage, CombatDamageKind.Melee, GetHeldItem());
                riptideTicks = 0;
                LivingBitMask &= ~LivingBitMask.InRiptideSpinAttack;
                SyncFoodMetadata();
                return;
            }
        }
    }

    private async ValueTask TickBundleUseAsync(ItemStack item)
    {
        // Vanilla's BundleItem.onUseTick: the remaining use time decides the drops; the use ends with the duration.
        if (Bundles.DropsOnTick(Bundles.UseDurationTicks - weaponTicks))
            await DropBundleContentsAsync(item);

        weaponTicks++;
        if (weaponTicks >= Bundles.UseDurationTicks)
            CancelWeaponUse();
    }

    /// <summary>A fully drawn crossbow loads one round, three with multishot, from the player's ammunition.</summary>
    private async ValueTask ChargeCrossbowAsync(ItemStack item)
    {
        var slot = FindAmmunition(true);
        var ammunition = GetAmmunition(slot);
        if (ammunition == null)
        {
            CancelWeaponUse();
            return;
        }

        var count = CombatItems.EnchantmentLevel(item, EnchantmentsRegistry.Multishot) > 0 ? 3 : 1;
        var rounds = Enumerable.Range(0, count)
            .Select(_ => new ItemStack(ammunition))
            .ToImmutableArray();
        item[DataComponentType.ChargedProjectiles] = ComponentBuilder.ChargedProjectiles with { Value = rounds };
        if (GameMode != GameMode.Creative && slot >= 0)
        {
            Inventory.RemoveItem(slot, 1);
            await SyncInventorySlotAsync(slot);
        }

        await SyncInventorySlotAsync(weaponSlot);
        CancelWeaponUse();
    }

    /// <summary>
    /// Vanilla's <c>BundleItem.dropContent</c>: takes the selected stack (or the first) out of the bundle and drops it
    /// from the player, with the remove sound; a drop from the bundle counts as use and plays the drop sound.
    /// </summary>
    private async ValueTask DropBundleContentsAsync(ItemStack bundle)
    {
        // The stack leaves the bundle only once the drop is in the world, so a refused drop loses nothing. The
        // inventory lock covers selection, drop and removal, so a click can't change the bundle between them.
        using (await Inventory.LockAsync())
        {
            if (Bundles.Selected(bundle) is not { } selected)
                return;

            if (!ItemEntity.Drop(this, selected))
            {
                Log.BundleDropRefused(this.Logger, this.Username, selected.Holder.UnlocalizedName, selected.Count);
                return;
            }

            Bundles.RemoveOne(bundle);
        }

        PlayBundleSound("minecraft:item.bundle.remove_one", 0.8f);
        PlayBundleSound("minecraft:item.bundle.drop_contents", 1f);
        this.Statistics.Increment(bundle.Holder.UnlocalizedName, type: "minecraft:used");
        await SyncInventorySlotAsync(weaponSlot);
    }

    private void PlayBundleSound(string sound, float volume)
    {
        var packet = new SoundPacket
        {
            SoundLocation = sound,
            SoundPosition = new SoundPosition(Position.X, Position.Y, Position.Z),
            Category = SoundCategory.Players,
            Volume = volume,
            Pitch = 1,
            Seed = Globals.Random.NextInt64()
        };

        PacketBroadcaster.QueuePacketToLevelInRange(Level, Position, packet);
    }

    private IEnumerable<Living> SpearTargets(ItemStack item)
    {
        var range = CombatItems.Component(item, "attack_range");
        var creative = GameMode == GameMode.Creative;
        var reach = CombatItems.Number(range, creative ? "max_creative_reach" : "max_reach", 4.5f);
        var minimum = CombatItems.Number(range, creative ? "min_creative_reach" : "min_reach", 2);
        var eye = EyePosition(this);
        var direction = GetLookDirection();
        var start = eye + direction * minimum;
        var ray = direction * (reach - minimum);
        var margin = new VectorD(CombatItems.Number(range, "hitbox_margin", 0.125f));
        return Level.GetEntitiesInRange(Position, reach + 2)
            .OfType<Living>()
            .Where(target => !ReferenceEquals(target, this)
                && target.Alive
                && MobTerrain.SegmentIntersects(GetSpearHitbox(target, margin), start, ray)
                && CanAttack(target, item));
    }

    private static BoundingBox GetSpearHitbox(Living target, VectorD margin)
    {
        var bounds = target.Dimension.CreateBBFromPosition(target.Position);
        return new BoundingBox(bounds.Min - margin, bounds.Max + margin);
    }

    public async ValueTask StabAsync()
    {
        var item = GetHeldItem();
        if (item == null
            || CombatItems.Component(item, "piercing_weapon").ValueKind != JsonValueKind.Object
            || AttackCharge < 1
            || !Alive
            || Respawning
            || GameMode == GameMode.Spectator)
        {
            return;
        }

        try
        {
            foreach (var target in SpearTargets(item).ToArray())
            {
                var (damage, critical) = GetAttackDamage(target);
                var attack = new PlayerAttackEntityEventArgs(this, target, Server, Sneaking)
                {
                    Damage = damage,
                    IsCrit = critical,
                    Weapon = item,
                    WeaponSlot = CurrentHeldItemSlot,
                    PiercingAttack = true
                };

                await EventDispatcher.ExecuteEventAsync(attack);
            }
        }
        finally
        {
            attackTicks = 0;
        }

        var lunge = CombatItems.EnchantmentLevel(item, EnchantmentsRegistry.Lunge);
        if (lunge > 0 && FoodLevel >= 6 && !IsWet() && !FlyingWithElytra && Vehicle == null)
        {
            var look = GetLookDirection();
            ApplyImpulse(new VectorD(look.X, 0, look.Z) * (0.458f * lunge));
            AddExhaustion(4 * lunge);
            await DamageInventoryItemAsync(CurrentHeldItemSlot, 1);
        }
    }

    private async ValueTask TickSpearAsync(ItemStack item, JsonElement kinetic)
    {
        var elapsed = weaponTicks - KineticSpear.DelayTicks(kinetic);
        if (elapsed < 0)
            return;

        var look = GetLookDirection();
        var ownMotion = Vehicle?.Motion ?? CombatMotion;
        var speed = (ownMotion.X * look.X + ownMotion.Y * look.Y + ownMotion.Z * look.Z) * 20;
        foreach (var target in SpearTargets(item).ToArray())
        {
            if (spearContacts.TryGetValue(target.EntityId, out var tick)
                && weaponTicks - tick < KineticSpear.ContactCooldownTicks(kinetic))
            {
                continue;
            }

            spearContacts[target.EntityId] = weaponTicks;
            await ChargeSpearAtAsync(item, kinetic, target, look, speed, elapsed);
        }
    }

    /// <summary>
    /// A charged spear damages, knocks back or dismounts <paramref name="target"/> as far as the charge's duration,
    /// speed and speed relative to the target meet each effect's conditions.
    /// </summary>
    private async ValueTask ChargeSpearAtAsync(
        ItemStack item,
        JsonElement kinetic,
        Living target,
        VectorD look,
        double speed,
        int elapsed)
    {
        var targetMotion = target is PlayerBase player ? player.CombatMotion : target.Motion;
        var targetSpeed = (targetMotion.X * look.X + targetMotion.Y * look.Y + targetMotion.Z * look.Z) * 20;
        var contact = KineticSpear.Touch(kinetic, elapsed, speed, targetSpeed);
        if (contact.HasEffect)
        {
            var hand = weaponSlot == 45 ? "offhand" : "mainhand";
            var baseDamage = CombatItems.Attribute(item, "attack_damage", hand, 1);
            var amount = baseDamage + contact.SpeedDamage + CombatEffects.DamageBonus(item, target);
            var attack = new PlayerAttackEntityEventArgs(this, target, Server, Sneaking)
            {
                Damage = contact.Damages ? amount : 0,
                Weapon = item,
                WeaponSlot = weaponSlot,
                ChargeAttack = true,
                ChargeKnockback = contact.KnocksBack,
                ChargeDismount = contact.Dismounts
            };

            // Charge damage has its own per-target contact cooldown, independent of jab cooldown.
            await EventDispatcher.ExecuteEventAsync(attack);
        }
    }

    // Blocks the damage with a raised shield facing incomingFrom, where it comes from. Returns the shield that blocked
    // it, which is empty if the hit broke it, or null if nothing did.
    private async ValueTask<ItemStack?> TryBlockDamageAsync(
        IEntity source,
        float amount,
        CombatDamageKind kind,
        ItemStack? weapon,
        VectorD incomingFrom)
    {
        if (usingWeapon is not ItemStack shield
            || !IsShieldRaised
            || shieldCooldown > 0
            || kind is not (CombatDamageKind.Melee
                or CombatDamageKind.Projectile
                or CombatDamageKind.Explosion
                or CombatDamageKind.Thorns))
        {
            return null;
        }

        if (kind == CombatDamageKind.Projectile
            && CombatItems.EnchantmentLevel(weapon, EnchantmentsRegistry.Piercing) > 0)
        {
            return null;
        }

        if (!ShieldCovers(incomingFrom))
            return null;

        if (amount >= 3)
            await DamageInventoryItemAsync(weaponSlot, 1 + (int)Math.Floor(amount));

        var axeBlow = source is Living
            && weapon?.Holder.UnlocalizedName.EndsWith("_axe", StringComparison.Ordinal) == true;
        var disabledTicks = axeBlow ? ShieldDisableTicks : (source as Mob)?.ShieldDisableTicks ?? 0;

        // The shield wore first, and one that broke isn't put down for a while: another can be raised at once.
        if (kind == CombatDamageKind.Melee && disabledTicks > 0 && IsShieldRaised)
            await DisableShieldAsync(disabledTicks);

        return shield;
    }

    // Whether a raised shield covers what comes from position: up to 90 degrees to either side of where the player
    // faces, that angle included, however far up or down they look. The mix of float and double is vanilla's
    // (LivingEntity.applyItemBlocking), as its rounding decides a hit from exactly the side.
    private bool ShieldCovers(VectorD position)
    {
        const float widestAngle = (float)(Math.PI / 180) * 90;

        var toward = position - Position;
        var distance = Math.Sqrt(toward.X * toward.X + toward.Z * toward.Z);
        if (distance < 1e-5f)
            return true;

        var facing = ViewVector(0, Yaw);
        var angle = Math.Acos(toward.X / distance * facing.X + toward.Z / distance * facing.Z);

        // Straight ahead can round to a cosine past 1, whose angle isn't a number. That's covered too.
        return !(angle > widestAngle);
    }

    // Vanilla's BlocksAttacks.disable: the shield goes down and cools down, which its holder's client is told, and is
    // heard to break.
    private async ValueTask DisableShieldAsync(int ticks)
    {
        shieldCooldown = ticks;
        await this.QueuePacketAsync(new CooldownPacket
        {
            CooldownGroup = ItemsRegistry.Shield.UnlocalizedName,
            CooldownTicks = ticks
        });

        CancelWeaponUse();
        PlayShieldSound(Level, "minecraft:item.shield.break", volume: 0.8f);
    }

    // Vanilla's BlocksAttacks.onBlocked plays only after a fresh hit clears the damage cooldown.
    private void PlayShieldBlockSound(ILevel level) =>
        PlayShieldSound(level, "minecraft:item.shield.block", volume: 1);

    // Its pitch draws from the level's random before its seed does from the level's sounds.
    private void PlayShieldSound(ILevel level, string sound, float volume)
    {
        if (level is not AbstractLevel sounds)
            return;

        float draw;
        lock (sounds.GrowthRandom)
            draw = sounds.GrowthRandom.NextFloat();

        var packet = new SoundPacket
        {
            SoundLocation = sound,
            SoundPosition = new SoundPosition(Position.X, Position.Y, Position.Z),
            Category = SoundCategory.Players,
            Volume = volume,
            Pitch = 0.8f + draw * 0.4f,
            Seed = sounds.NextSoundSeed()
        };

        PacketBroadcaster.QueuePacketToLevelInRange(level, Position, packet);
    }

    internal async ValueTask<bool> ReceiveProjectileAsync(ItemStack item, bool creativeOnly)
    {
        if (!Alive || Respawning || GameMode == GameMode.Spectator || creativeOnly && GameMode != GameMode.Creative)
            return false;

        if (creativeOnly)
            return true;

        ContainerSetSlotPacket? update;
        ClickWindowState state;

        // Taken like an item pickup takes it, which the slot is sent in order with too (see PickupNearbyItemsAsync).
        using (await Inventory.LockAsync())
        {
            update = StoreReceivedProjectile(item, out state);
        }

        if (update is null)
            return false;

        // Through plugins' packet handlers, after the lock; a slot changed meanwhile is sent later, with the window.
        await WindowSnapshots.SendChangeAsync(this, state, [update]);

        return true;
    }

    /// <summary>
    /// Adds <paramref name="item"/> to a hotbar or main inventory stack of it with room, else to the first empty slot,
    /// returning the slot update and the window state after it (null and default when nothing has room).
    /// </summary>
    private ContainerSetSlotPacket? StoreReceivedProjectile(ItemStack item, out ClickWindowState state)
    {
        for (var pass = 0; pass < 2; pass++)
        {
            foreach (var slot in Enumerable.Range(36, 9).Concat(Enumerable.Range(9, 27)))
            {
                var existing = Inventory.GetItem(slot);
                var empty = existing.IsNullOrAir() || existing.Count <= 0;
                var skip = pass == 0
                    ? empty || existing != item || existing.Count >= existing.MaxStackSize
                    : !empty;
                if (skip)
                    continue;

                if (empty)
                    Inventory.SetItem(slot, new ItemStack(item));
                else
                    existing.Count++;

                var update = new ContainerSetSlotPacket
                {
                    ContainerId = 0,
                    Slot = (short)slot,
                    SlotData = NetworkBuffer.SnapshotItemStack(Inventory.GetItem(slot)!),
                    StateId = Inventory.StateId++
                };

                state = ClickWindowState.Of(this);
                return update;
            }
        }

        state = default;
        return null;
    }

    private static partial class Log
    {
        [LoggerMessage(
            Level = LogLevel.Warning,
            Message = "{Username} couldn't drop {Count} {Item} from a bundle; they stay in it")]
        public static partial void BundleDropRefused(ILogger logger, string username, string item, int count);
    }
}
