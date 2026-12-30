using System.Collections.Immutable;
using Obsidian.API.Inventory;
using Obsidian.API.Inventory.DataComponents;
using Obsidian.API.Loot;
using Obsidian.Entities.AI;
using Obsidian.Net.Packets.Play.Clientbound;

namespace Obsidian.Entities;

internal static class CombatEffects
{
    private const string KnockbackResistance = "minecraft:knockback_resistance";

    // The campfire enchantment effect reads feet only, including an armor stand's equipment. Avoid the armor
    // iterator and enchantment applicability/LINQ scans on this per-contact path.
    internal static bool HasFrostWalker(Living entity)
    {
        var boots = entity switch
        {
            IPlayer player => player.Inventory.GetItem(8),
            Mob mob => mob.GetEquipment(EquipmentSlot.Boots),
            ArmorStand stand => stand.GetEquipment(EquipmentSlot.Boots),
            _ => null
        };
        return HasEnchantment(boots, EnchantmentsRegistry.FrostWalker.Id);
    }

    internal static bool HasEnchantment(ItemStack? item, int id)
    {
        if (item is not { Count: > 0, IsAir: false })
            return false;

        var component = item.GetComponent<SimpleDataComponent<ImmutableArray<Enchantment>>>(DataComponentType.Enchantments);
        if (component is null)
            return false;

        foreach (var enchantment in component.Value)
        {
            if (enchantment.Id == id && enchantment.Level > 0)
                return true;
        }

        return false;
    }

    internal static IEnumerable<(ItemStack Item, string Slot)> Armor(Living entity)
    {
        if (entity is IPlayer player)
        {
            for (var index = 0; index < 4; index++)
            {
                if (player.Inventory.GetItem(5 + index) is { Count: > 0 } item)
                    yield return (item, index switch { 0 => "head", 1 => "chest", 2 => "legs", _ => "feet" });
            }
        }
        else if (entity is Mob mob)
        {
            foreach (var slot in new[] { EquipmentSlot.Helmet, EquipmentSlot.Chestplate, EquipmentSlot.Leggings, EquipmentSlot.Boots, EquipmentSlot.Body })
            {
                var item = mob.GetEquipment(slot);
                if (!item.IsAir && item.Count > 0)
                    yield return (item, slot switch { EquipmentSlot.Helmet => "head", EquipmentSlot.Chestplate => "chest", EquipmentSlot.Leggings => "legs", EquipmentSlot.Boots => "feet", _ => "body" });
            }
        }
    }

    internal static float Protect(Living entity, float amount, CombatDamageKind kind)
    {
        if (kind is CombatDamageKind.Void or CombatDamageKind.Starvation) return amount;
        if (kind is CombatDamageKind.Fire or CombatDamageKind.FireContact
            or CombatDamageKind.Campfire or CombatDamageKind.HotFloor
            && entity.HasPotionEffect((int)PotionEffect.FireResistance - 1))
        {
            return 0;
        }
        if (entity.ActivePotionEffects.TryGetValue((int)PotionEffect.Resistance - 1, out var resistance))
        {
            // Vanilla's getDamageAfterMagicAbsorb, whose order of operations decides how the damage rounds. A plugin's
            // amplifier can be any int, so the parts are counted in longs.
            var keptParts = Math.Max(0L, 25L - 5L * (resistance.EffectData.Amplifier + 1L));
            // The product overflows for a hit that kills outright, such as lightning on a turtle. It stays lethal.
            amount = Math.Min(amount * keptParts / 25f, float.MaxValue);
        }

        if (kind == CombatDamageKind.SonicBoom) return amount;
        var protection = 0;
        foreach (var (item, _) in Armor(entity))
        {
            protection += CombatItems.EnchantmentLevel(item, EnchantmentsRegistry.Protection);
            protection += kind switch
            {
                CombatDamageKind.Fall => 3 * CombatItems.EnchantmentLevel(item, EnchantmentsRegistry.FeatherFalling),
                CombatDamageKind.Fire or CombatDamageKind.FireContact
                    or CombatDamageKind.Campfire or CombatDamageKind.HotFloor =>
                    2 * CombatItems.EnchantmentLevel(item, EnchantmentsRegistry.FireProtection),
                CombatDamageKind.Explosion => 2 * CombatItems.EnchantmentLevel(item, EnchantmentsRegistry.BlastProtection),
                CombatDamageKind.Projectile => 2 * CombatItems.EnchantmentLevel(item, EnchantmentsRegistry.ProjectileProtection), _ => 0
            };
        }
        return amount * (1 - Math.Clamp(protection, 0, 20) / 25f);
    }

    internal static float DamageBonus(ItemStack? item, IEntity target)
    {
        var sharpness = CombatItems.EnchantmentLevel(item, EnchantmentsRegistry.Sharpness);
        var bonus = sharpness > 0 ? 0.5f * sharpness + 0.5f : 0;
        if (IsUndead(target.Type))
            bonus += 2.5f * CombatItems.EnchantmentLevel(item, EnchantmentsRegistry.Smite);
        if (IsArthropod(target.Type))
            bonus += 2.5f * CombatItems.EnchantmentLevel(item, EnchantmentsRegistry.BaneOfArthropods);
        if (IsAquatic(target.Type))
            bonus += 2.5f * CombatItems.EnchantmentLevel(item, EnchantmentsRegistry.Impaling);
        return bonus;
    }

    internal static async ValueTask PostAttackAsync(Living attacker, Living target, ItemStack? weapon)
    {
        var fire = CombatItems.EnchantmentLevel(weapon, EnchantmentsRegistry.FireAspect);
        if (fire > 0) target.Ignite(fire * 4);
        var bane = CombatItems.EnchantmentLevel(weapon, EnchantmentsRegistry.BaneOfArthropods);
        if (bane > 0 && IsArthropod(target.Type))
            target.AddPotionEffect((int)PotionEffect.Slowness - 1, 20 + Globals.Random.Next(10 * bane), 3);
        foreach (var (armor, slot) in Armor(target).ToArray())
        {
            var thorns = CombatItems.EnchantmentLevel(armor, EnchantmentsRegistry.Thorns);
            if (thorns <= 0 || Globals.Random.NextSingle() >= thorns * 0.15f) continue;
            await attacker.DamageCombatAsync(target, thorns > 10 ? thorns - 10 : Globals.Random.Next(1, 5), CombatDamageKind.Magic);
            if (target is IPlayer player)
                await player.DamageInventoryItemAsync(slot switch { "head" => 5, "chest" => 6, "legs" => 7, _ => 8 }, 2, true);
            else if (target is Mob mob)
                mob.DamageEquipment(slot switch { "head" => EquipmentSlot.Helmet, "chest" => EquipmentSlot.Chestplate, "legs" => EquipmentSlot.Leggings, "feet" => EquipmentSlot.Boots, _ => EquipmentSlot.Body }, 2);
        }
    }

    internal static bool IsUndead(EntityType? type) => type is EntityType.Zombie or EntityType.Husk
        or EntityType.Drowned or EntityType.ZombieVillager or EntityType.ZombifiedPiglin or EntityType.Zoglin
        or EntityType.Skeleton or EntityType.Stray or EntityType.Bogged or EntityType.Parched
        or EntityType.WitherSkeleton
        or EntityType.Wither or EntityType.Phantom or EntityType.SkeletonHorse or EntityType.ZombieHorse
        or EntityType.ZombieNautilus or EntityType.CamelHusk or EntityType.Giant;

    internal static bool IsArthropod(EntityType? type) => type is EntityType.Spider or EntityType.CaveSpider
        or EntityType.Silverfish or EntityType.Endermite or EntityType.Bee;

    internal static bool IsAquatic(EntityType? type) => type is EntityType.Axolotl or EntityType.Cod
        or EntityType.Salmon or EntityType.Pufferfish or EntityType.TropicalFish or EntityType.Squid
        or EntityType.GlowSquid or EntityType.Turtle or EntityType.Dolphin or EntityType.Guardian
        or EntityType.ElderGuardian or EntityType.Nautilus;

    internal static void Knockback(Living target, VectorD direction, double strength, Random? overlapRandom = null)
    {
        if (KnockbackMotion(target, direction, strength, overlapRandom: overlapRandom) is not VectorD motion)
            return;

        target.Motion = motion;
        var packet = new SetEntityMotionPacket { EntityId = target.EntityId, Velocity = new(motion.X, motion.Y, motion.Z) };
        target.PacketBroadcaster.QueuePacketToLevelInRange(target.Level, target.Position, packet);
    }

    internal static VectorD? KnockbackMotion(Living target, VectorD direction, double strength,
        string resistanceAttribute = KnockbackResistance, Random? overlapRandom = null)
    {
        if (target is Mob { RefusesKnockback: true })
            return null;

        // A player's worn items are in its attributes' modifiers; a mob's are added here.
        var resistance = target.GetAttributeValueDouble(resistanceAttribute);
        if (target is not IPlayer)
        {
            var armorResistance = Armor(target)
                .Sum(entry => CombatItems.Attribute(entry.Item, "knockback_resistance", entry.Slot));
            resistance = VanillaAttributes.Sanitize(KnockbackResistance, resistance + armorResistance);
        }

        strength *= 1 - resistance;
        if (strength <= 0)
            return null;

        var x = direction.X;
        var z = direction.Z;
        var squared = x * x + z * z;
        // Vanilla rerolls a direction with almost no horizontal part: an attacker that nearly overlaps the target, or
        // a projectile that falls straight down.
        while (overlapRandom is not null && squared < 1.0e-5f)
        {
            x = -(overlapRandom.NextDouble() - overlapRandom.NextDouble()) * 0.01;
            z = -(overlapRandom.NextDouble() - overlapRandom.NextDouble()) * 0.01;
            squared = x * x + z * z;
        }

        var horizontal = Math.Sqrt(squared);
        if (horizontal < 0.00001)
            return null;

        var motion = target.Motion;
        var vertical = target.MovementFlags.HasFlag(MovementFlags.OnGround)
            ? Math.Min(0.4, motion.Y / 2 + strength)
            : motion.Y;
        return new VectorD(motion.X / 2 + x / horizontal * strength, vertical, motion.Z / 2 + z / horizontal * strength);
    }
}
