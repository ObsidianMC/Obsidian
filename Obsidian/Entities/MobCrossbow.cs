using System.Collections.Immutable;
using System.Numerics;
using Obsidian.API.Inventory;
using Obsidian.API.Inventory.DataComponents;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.WorldData;

namespace Obsidian.Entities;

/// <summary>
/// A crossbow in a mob's hand, as vanilla's <c>CrossbowItem</c> treats it: loading while it's used, and shooting what
/// it's loaded with. The timing, the sounds and the draws match vanilla's, since clients and captures see them.
/// </summary>
internal static class MobCrossbow
{
    /// <summary>Vanilla's <c>CrossbowItem.DEFAULT_RANGE</c>: how near its target must be for a mob to use it.</summary>
    public const int Range = 8;

    // Vanilla's CrossbowItem.MOB_ARROW_POWER and Projectile.shoot's spread per point of uncertainty.
    private const float MobShotSpeed = 1.6f;
    private const double SpreadPerUncertainty = 0.0172275;

    // When its loading is heard, as parts of the time it takes.
    private const float StartSoundAt = 0.2f;
    private const float MiddleSoundAt = 0.5f;

    private const float DefaultSpread = 0;
    private const float MultishotSpread = 10;

    /// <summary>Vanilla's <c>getChargeDuration</c>: 25 ticks, 5 fewer for each level of Quick Charge.</summary>
    public static int ChargeTicks(ItemStack crossbow)
    {
        var quickCharge = CombatItems.EnchantmentLevel(crossbow, EnchantmentsRegistry.QuickCharge);
        return (int)MathF.Floor(MathF.Max(0, 1.25f - 0.25f * quickCharge) * 20);
    }

    /// <summary>What <paramref name="crossbow"/> is loaded with, empty if it isn't.</summary>
    public static ImmutableArray<ItemStack> LoadOf(ItemStack crossbow)
    {
        var charged = crossbow.GetComponent<SimpleDataComponent<ImmutableArray<ItemStack>>>(
            DataComponentType.ChargedProjectiles);
        return charged is null || charged.Value.IsDefault ? [] : charged.Value;
    }

    /// <summary>
    /// Vanilla's <c>onUseTick</c>: the loading sounds as they come due, and the load once it's fully drawn.
    /// </summary>
    public static void TickUse(Mob mob, Mob.ItemUse use)
    {
        var chargeTicks = ChargeTicks(use.Item);
        var drawn = Drawn(use.Ticks, chargeTicks);
        var drawnBefore = use.Ticks == 0 ? -1 : Drawn(use.Ticks - 1, chargeTicks);

        // Each time ticks once, so each sound plays on the first tick past its part.
        if (drawn >= StartSoundAt && drawnBefore < StartSoundAt)
            PlayLoadingSound(mob, StartSound(use.Item));

        if (drawn >= MiddleSoundAt && drawnBefore < MiddleSoundAt && !HasQuickCharge(use.Item))
            PlayLoadingSound(mob, "minecraft:item.crossbow.loading_middle");

        if (drawn < 1 || !LoadOf(use.Item).IsEmpty)
            return;

        if (!TryLoad(mob, use))
            return;

        float pitch;
        var random = ((AbstractLevel)mob.Level).GrowthRandom;
        lock (random)
            pitch = 1 / (random.NextFloat() * 0.5f + 1) + 0.2f;

        mob.PlayItemSound("minecraft:item.crossbow.loading_end", 1, pitch);
    }

    /// <summary>
    /// Vanilla's <c>CrossbowAttackMob.performCrossbowAttack</c>: empties the crossbow the mob holds and shoots what was
    /// in it at <paramref name="target"/>, each shot wearing the crossbow.
    /// </summary>
    public static void Shoot(Mob mob, ILiving target)
    {
        var slot = Mob.HandSlot(mob.HandHolding(ItemsRegistry.Crossbow));
        var expected = new Mob.EquipmentRead(slot, mob.GetEquipment(slot));
        var load = LoadOf(expected.Item);
        if (!expected.Item.Is(ItemsRegistry.Crossbow) || load.IsEmpty)
            return;

        var crossbow = new ItemStack(expected.Item, expected.Item.Count);
        Unload(crossbow);
        if (!mob.TryReplaceEquipment(expected, crossbow))
            return;

        var spread = CombatItems.EnchantmentLevel(crossbow, EnchantmentsRegistry.Multishot) > 0
            ? MultishotSpread
            : DefaultSpread;
        var level = (AbstractLevel)mob.Level;
        var uncertainty = 14 - 4 * (int)level.LevelData.Difficulty;
        for (var index = 0; index < load.Length; index++)
        {
            // Straight ahead, then to either side in turn.
            var side = index % 2 == 0 ? 1 : -1;
            var step = load.Length == 1 ? 0 : 2 * spread / (load.Length - 1);
            var angle = (load.Length - 1) % 2 * step / 2 + side * ((index + 1) / 2) * step;

            var round = load[index];
            var isRocket = round.Is(ItemsRegistry.FireworkRocket);
            expected = new Mob.EquipmentRead(slot, crossbow);
            Entity projectile = isRocket ? CreateRocket(mob, level, round) : CreateArrow(mob, level, crossbow, round);
            projectile.Motion = Aim(mob, target, projectile, angle, uncertainty);

            var pitch = index == 0 ? 1 : ExtraShotPitch(mob, index % 2 == 1);
            mob.PlayItemSound("minecraft:item.crossbow.shoot", 1, pitch);
            if (!level.TrySpawnEntity(projectile, hostOwned: true))
                continue;

            var worn = new ItemStack(crossbow, crossbow.Count);
            var broke = CombatItems.HurtItem(worn, isRocket ? 3 : 1);
            if (broke || worn.Damage != crossbow.Damage)
            {
                mob.TryReplaceEquipment(expected, worn.Count > 0 ? worn : ItemStack.Air);
                crossbow = worn;
                if (worn.Count <= 0)
                    return;
            }
        }
    }

    private static float Drawn(int ticks, int chargeTicks) => (float)ticks / chargeTicks;

    // Vanilla's Monster.getProjectile uses held ammunition first. Multishot's further rounds are free copies.
    private static bool TryLoad(Mob mob, Mob.ItemUse use)
    {
        var expected = new Mob.EquipmentRead(Mob.HandSlot(use.Hand), use.Item);
        var held = new Mob.EquipmentRead(EquipmentSlot.OffHand, mob.GetEquipment(EquipmentSlot.OffHand));
        if (!IsAmmo(held.Item))
            held = new Mob.EquipmentRead(EquipmentSlot.MainHand, mob.GetEquipment(EquipmentSlot.MainHand));

        var crossbow = new ItemStack(expected.Item, expected.Item.Count);
        ItemStack round;
        ItemStack? left = null;
        if (IsAmmo(held.Item))
        {
            round = new ItemStack(held.Item);
            left = held.Item.Count > 1 ? new ItemStack(held.Item, held.Item.Count - 1) : ItemStack.Air;
        }
        else
        {
            round = ItemsRegistry.GetSingleItem(ItemsRegistry.Arrow);
        }

        var count = CombatItems.EnchantmentLevel(crossbow, EnchantmentsRegistry.Multishot) > 0 ? 3 : 1;
        ImmutableArray<ItemStack> rounds = [.. Enumerable.Range(0, count).Select(_ => new ItemStack(round))];
        crossbow[DataComponentType.ChargedProjectiles] = ComponentBuilder.ChargedProjectiles with { Value = rounds };

        if (!mob.TryReplaceEquipment(expected, crossbow, left is null ? null : held, left))
            return false;

        use.Item = crossbow;
        return true;
    }

    private static bool IsAmmo(ItemStack stack) => stack.Count > 0
        && (stack.Is(ItemsRegistry.FireworkRocket) || TagsRegistry.Item.Arrows.Entries.Contains(stack.Holder.Id));

    // An empty crossbow is the item's default, so nothing is left on the stack, not even that something was removed.
    private static void Unload(ItemStack crossbow)
    {
        crossbow.Remove(DataComponentType.ChargedProjectiles);
        crossbow.RemoveComponents.Remove(DataComponentType.ChargedProjectiles);
    }

    // The shot belongs to the level it's fired in, also if the mob has left it by now.
    private static Arrow CreateArrow(Mob mob, AbstractLevel level, ItemStack crossbow, ItemStack round)
    {
        var spectral = round.Is(ItemsRegistry.SpectralArrow);
        var arrow = new Arrow
        {
            Level = level,
            EntityId = Server.GetNextEntityId(),
            Type = spectral ? EntityType.SpectralArrow : EntityType.Arrow,
            Owner = mob,
            Weapon = new ItemStack(crossbow),
            PickupItem = new ItemStack(round),
            PiercingLevel = CombatItems.EnchantmentLevel(crossbow, EnchantmentsRegistry.Piercing),
            HitSound = Arrow.CrossbowHitSound,
            Effect = spectral ? (int)PotionEffect.Glowing - 1 : -1,
            EffectDuration = spectral ? 200 : 0,
        };
        arrow.PlaceAt(mob.EyePosition - new VectorD(0, 0.1f, 0));
        return arrow;
    }

    private static FireworkRocket CreateRocket(Mob mob, AbstractLevel level, ItemStack round) => new()
    {
        Level = level,
        EntityId = Server.GetNextEntityId(),
        Position = mob.EyePosition - new VectorD(0, 0.15f, 0),
        Owner = mob,
        Item = new ItemStack(round),
        ShotAtAngle = true,
    };

    // Vanilla's CrossbowItem.shootProjectile and Projectile.getMovementToShoot: at a third of the target's height, higher
    // the further it is, in single precision until the projectile's own random spreads it.
    private static VectorD Aim(Mob mob, ILiving target, Entity projectile, float angle, float uncertainty)
    {
        var x = target.Position.X - mob.Position.X;
        var z = target.Position.Z - mob.Position.Z;
        var aimedAt = target.Position.Y + (float)target.Dimension.Height * 0.3333333333333333;
        var y = aimedAt - projectile.Position.Y + Math.Sqrt(x * x + z * z) * 0.2f;

        var shot = Turn(Normalize(new Vector3((float)x, (float)y, (float)z)), angle);
        var direction = new VectorD(shot.X, shot.Y, shot.Z);
        direction /= Math.Sqrt(direction.MagnitudeSquared());

        var random = projectile is Arrow arrow
            ? arrow.ReleaseRandom
            : ((AbstractLevel)mob.Level).CreateEntityRandom(projectile);
        var deviation = SpreadPerUncertainty * uncertainty;
        var spread = new VectorD(
            deviation * (random.NextDouble() - random.NextDouble()),
            deviation * (random.NextDouble() - random.NextDouble()),
            deviation * (random.NextDouble() - random.NextDouble()));
        return (direction + spread) * MobShotSpeed;
    }

    // Vanilla's getProjectileShotVector: turned about the axis that's up from the shot itself.
    private static Vector3 Turn(Vector3 shot, float degrees)
    {
        var right = Vector3.Cross(shot, Vector3.UnitY);
        if (right.LengthSquared() <= 1.0E-7f)
            right = Vector3.Cross(shot, Vector3.UnitZ);

        var up = Rotate(shot, MathF.PI / 2, right);
        return Rotate(shot, degrees * (MathF.PI / 180), up);
    }

    // The rotation vanilla's math library makes from an axis of any length: a longer axis turns further, so it can't be
    // normalized first.
    private static Vector3 Rotate(Vector3 vector, float angle, Vector3 axis)
    {
        var sin = MathF.Sin(angle * 0.5f);
        var w = MathF.Sqrt(1 - sin * sin);
        var q = axis * sin;
        var twiceCross = 2 * Vector3.Cross(q, vector);
        var along = 2 * Vector3.Dot(q, vector) * q;
        return (w * w - q.LengthSquared()) * vector + along + w * twiceCross;
    }

    private static Vector3 Normalize(Vector3 vector)
    {
        var lengthSquared = vector.X * vector.X + (vector.Y * vector.Y + vector.Z * vector.Z);
        return vector * (1 / MathF.Sqrt(lengthSquared));
    }

    private static float ExtraShotPitch(Mob mob, bool high) =>
        1 / (mob.Random.NextSingle() * 0.5f + 1.8f) + (high ? 0.63f : 0.43f);

    private static bool HasQuickCharge(ItemStack crossbow) =>
        CombatItems.EnchantmentLevel(crossbow, EnchantmentsRegistry.QuickCharge) > 0;

    private static string StartSound(ItemStack crossbow)
    {
        var quickCharge = CombatItems.EnchantmentLevel(crossbow, EnchantmentsRegistry.QuickCharge);
        return quickCharge > 0
            ? $"minecraft:item.crossbow.quick_charge_{Math.Min(quickCharge, 3)}"
            : "minecraft:item.crossbow.loading_start";
    }

    private static void PlayLoadingSound(Mob mob, string sound) =>
        mob.PlayItemSound(sound, 0.5f, 1, SoundCategory.Players);
}
