using Obsidian.API.Inventory;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.Entities.AI;
using Obsidian.Net.Packets.Play.Clientbound;
using System.Text.Json;

namespace Obsidian.Entities;

// A mob's lowered spear, vanilla's KineticWeapon.damageEntities and LivingEntity.stabAttack.
public partial class Mob
{
    // Vanilla's KineticWeapon: a mob needs only a fifth of the speed a player does.
    private const float MobSpeedFactor = 0.2f;

    private const float SpearKnockback = 0.4f;
    private const byte SpearHitEvent = 2;

    private VectorD? lastKnownPosition;

    /// <summary>
    /// Vanilla's <c>getKnownSpeed</c>: how far the mob got between the starts of its last two ticks, whatever moved it.
    /// </summary>
    internal VectorD KnownSpeed { get; private set; }

    private void TrackKnownSpeed()
    {
        KnownSpeed = Position - (lastKnownPosition ?? Position);
        lastKnownPosition = Position;
    }

    /// <summary>
    /// Runs one tick of a lowered spear: it hits what the mob's look reaches, by how fast the mob closes in on it.
    /// </summary>
    private protected async ValueTask TickSpearAsync(ItemUse use)
    {
        if (KineticSpear.Of(use.Item) is not JsonElement kinetic)
            return;

        var elapsed = use.Ticks - KineticSpear.DelayTicks(kinetic);
        if (elapsed < 0)
            return;

        // Vanilla measures the speed along the body's look and finds what the spear touches along the head's.
        var look = GetLookDirection();
        var speed = SpeedAlong(look, this);
        var affected = false;
        var level = Level;
        foreach (var target in SpearTargets(use.Item).ToArray())
        {
            // An earlier hit's handlers can have removed this one or moved it, or the mob, to another level.
            if (!StillInReach(target, level))
                continue;

            var gameTime = Level.LevelData.GameTime;
            if (use.Contacts.TryGetValue(target, out var touched)
                && gameTime - touched < KineticSpear.ContactCooldownTicks(kinetic))
            {
                continue;
            }

            use.Contacts[target] = gameTime;
            var contact = KineticSpear.Touch(kinetic, elapsed, speed, SpeedAlong(look, target), MobSpeedFactor);
            if (contact.HasEffect)
                affected |= await StabAsync(target, use.Item, contact);

            // A hit runs plugins' handlers and thorns, which can end the mob.
            if (!Alive || IsRemoved)
                return;
        }

        if (affected)
            SendEntityEvent(SpearHitEvent);
    }

    // In blocks per second.
    private static double SpeedAlong(VectorF look, Living entity)
    {
        var motion = SpeedOf(entity) * 20;
        return look.X * motion.X + look.Y * motion.Y + look.Z * motion.Z;
    }

    // A passenger is as fast as what carries it. A player's own speed counts even on a mount, as in vanilla.
    private static VectorD SpeedOf(Living entity)
    {
        if (entity is PlayerBase player)
            return player.CombatMotion;

        return entity.RootVehicle switch
        {
            Mob mob => mob.KnownSpeed,
            var vehicle => vehicle.Position - vehicle.LastPosition,
        };
    }

    // The item's attack range as a mob has it, vanilla's AttackRange: a mob's is scaled by the item's mob factor.
    private static SpearReach? SpearReachOf(ItemStack item)
    {
        var range = CombatItems.Component(item, "attack_range");
        if (range.ValueKind != JsonValueKind.Object || item.RemoveComponents.Contains(DataComponentType.AttackRange))
            return null;

        var factor = CombatItems.Number(range, "mob_factor", 1);
        return new SpearReach(
            CombatItems.Number(range, "min_reach") * factor,
            CombatItems.Number(range, "max_reach", 3) * factor,
            CombatItems.Number(range, "hitbox_margin", 0.3f));
    }

    private readonly record struct SpearReach(float Least, float Greatest, float Margin);

    // Vanilla's ProjectileUtil.getHitEntitiesAlong: everything between the weapon's least and greatest reach along the
    // head's look, up to the first block in the way. The reach grows with the mob's motion.
    private IEnumerable<Living> SpearTargets(ItemStack item)
    {
        if (SpearReachOf(item) is not SpearReach range)
            return [];

        var facing = ViewVector(Pitch, LookControl.HeadYaw);
        var look = new VectorD(facing.X, facing.Y, facing.Z);
        var ahead = Motion.X * look.X + Motion.Y * look.Y + Motion.Z * look.Z;
        var eye = EyePosition;
        var start = eye + look * range.Least;
        var end = eye + look * (range.Greatest + Math.Max(0, ahead));

        if (ProjectileBlockHits.Find(Terrain, eye, end - eye) is { } block)
        {
            end = block.Location;
            if ((end - eye).MagnitudeSquared() < (start - eye).MagnitudeSquared())
                return [];
        }

        var reach = (float)(end - eye).Magnitude;
        return Level.GetEntitiesInRange(Position, reach + 2)
            .OfType<Living>()
            .Where(target => CanStab(target) && SpearTouches(target, start, end - start, range.Margin));
    }

    // Vanilla's PiercingWeapon.canHitEntity.
    private bool CanStab(Living target) =>
        !ReferenceEquals(target, this)
        && target.Alive
        && target is not IPlayer { GameMode: GameMode.Spectator }
        && !ReferenceEquals(target.RootVehicle, RootVehicle);

    // The spear touches a box it crosses, or one it passes within the margin of with no block in between.
    private bool SpearTouches(Living target, VectorD start, VectorD path, float margin)
    {
        var bounds = target.Dimension.CreateBBFromPosition(target.Position);
        if (MobTerrain.SegmentIntersects(bounds, start, path))
            return true;

        var widening = new VectorD(margin);
        var widened = new BoundingBox(bounds.Min - widening, bounds.Max + widening);
        if (margin <= 0 || MobTerrain.RayIntersection(widened, start, path) is not double near)
            return false;

        var nearby = start + path * near;
        var inward = (bounds.Min + bounds.Max) / 2 - nearby;
        if (ProjectileBlockHits.Find(Terrain, nearby, inward) is { } obstacle)
            inward = obstacle.Location - nearby;

        return MobTerrain.RayIntersection(bounds, nearby, inward) is not null;
    }

    // Whether both are still in the level the contact began in.
    private bool StillInReach(Living target, ILevel level) =>
        ReferenceEquals(Level, level) && ReferenceEquals(target.Level, level) && target is not Mob { IsRemoved: true };

    /// <summary>Deals what one touch of the spear does, and returns whether it did anything.</summary>
    private async ValueTask<bool> StabAsync(Living target, ItemStack weapon, KineticSpear.Contact contact)
    {
        var level = Level;
        var dealt = contact.Damages && await DealSpearDamageAsync(target, weapon, contact.SpeedDamage);

        // The hit's handlers can have removed the target, or moved it or the mob to another level: the spear no
        // longer touches it.
        if (!StillInReach(target, level))
            return dealt;

        if (contact.KnocksBack)
        {
            KnockBackAlongYaw(target, SpearKnockback);

            var enchantment = CombatItems.EnchantmentLevel(weapon, EnchantmentsRegistry.Knockback);
            KnockBackAlongYaw(target, (GetAttributeValue("minecraft:generic.attack_knockback") + enchantment) / 2);
        }

        var dismounted = contact.Dismounts && target.Vehicle is not null;
        if (dismounted)
            target.LeaveVehicle();

        if (dealt)
            await CombatEffects.PostAttackAsync(this, target, weapon);

        return dealt || contact.KnocksBack || dismounted;
    }

    // Vanilla counts only the base of the mob's attack damage: neither its modifiers nor the spear's own add to it.
    private async ValueTask<bool> DealSpearDamageAsync(Living target, ItemStack weapon, float speedDamage)
    {
        var attack = (float)GetAttributeBase("minecraft:generic.attack_damage");
        var damage = attack + speedDamage + CombatEffects.DamageBonus(weapon, target);

        // Vanilla's spear damage pushes nothing by itself (its damage type has the tag no_knockback), only the contact
        // does. Obsidian deals it as a melee hit, so its push is taken back, unless something else moved the target
        // since.
        var motion = target.Motion;
        var push = CombatEffects.KnockbackMotion(target, target.Position - Position, 0.4f);
        var result = new HitResult();
        await target.DamageCombatAsync(
            this,
            ScaleForDifficulty(target, damage),
            CombatDamageKind.Melee,
            weapon,
            result: result);

        if (result.Accepted && push is VectorD pushed && target.Motion == pushed)
            SetMotion(target, motion);

        return result.Accepted;
    }

    // Vanilla's causeExtraKnockback: away along the attacker's body yaw, which slows the attacker.
    private void KnockBackAlongYaw(Living target, float strength)
    {
        if (strength <= 0)
            return;

        var radians = Yaw * (float)(Math.PI / 180);
        CombatEffects.Knockback(target, new VectorD(-Mth.Sin(radians), 0, Mth.Cos(radians)), strength);
        Motion = new VectorD(Motion.X * 0.6, Motion.Y, Motion.Z * 0.6);
    }

    private static void SetMotion(Living target, VectorD motion)
    {
        target.Motion = motion;
        target.PacketBroadcaster.QueuePacketToLevelInRange(target.Level, target.Position, new SetEntityMotionPacket
        {
            EntityId = target.EntityId,
            Velocity = new(motion.X, motion.Y, motion.Z)
        });
    }
}
