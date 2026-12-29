using Obsidian.API.Inventory;
using System.Text.Json;

namespace Obsidian.Entities;

/// <summary>
/// What a spear, an item with vanilla's <c>kinetic_weapon</c> component, does to whatever its lowered point touches.
/// Players and mobs share the rule and differ only in how fast they have to be.
/// </summary>
internal static class KineticSpear
{
    /// <summary>The item's kinetic weapon component, or null if it has none or the stack had it removed.</summary>
    internal static JsonElement? Of(ItemStack? item)
    {
        if (item?.RemoveComponents.Contains(DataComponentType.KineticWeapon) == true)
            return null;

        var kinetic = CombatItems.Component(item, "kinetic_weapon");
        return kinetic.ValueKind == JsonValueKind.Object ? kinetic : null;
    }

    /// <summary>How many ticks the spear is lowered before it touches anything.</summary>
    internal static int DelayTicks(JsonElement kinetic) => (int)CombatItems.Number(kinetic, "delay_ticks");

    /// <summary>
    /// Vanilla's <c>computeDamageUseDuration</c>: the delay, then the longest the spear can still do damage.
    /// </summary>
    internal static int DamageUseTicks(JsonElement kinetic)
    {
        var damaging = kinetic.TryGetProperty("damage_conditions", out var conditions)
            ? (int)CombatItems.Number(conditions, "max_duration_ticks")
            : 0;
        return DelayTicks(kinetic) + damaging;
    }

    /// <summary>How many ticks must pass before the spear can touch the same entity again.</summary>
    internal static float ContactCooldownTicks(JsonElement kinetic) =>
        CombatItems.Number(kinetic, "contact_cooldown_ticks", 10);

    /// <summary>
    /// What touching something does, <paramref name="elapsed"/> ticks after the delay. The speeds are in blocks per
    /// second along the attacker's look. <paramref name="speedFactor"/> scales the speeds the component asks for.
    /// </summary>
    internal static Contact Touch(
        JsonElement kinetic,
        int elapsed,
        double speed,
        double targetSpeed,
        double speedFactor = 1)
    {
        var relative = Math.Max(0, speed - targetSpeed);

        bool Meets(string name) =>
            kinetic.TryGetProperty(name, out var condition)
            && elapsed <= CombatItems.Number(condition, "max_duration_ticks")
            && speed >= CombatItems.Number(condition, "min_speed") * speedFactor
            && relative >= CombatItems.Number(condition, "min_relative_speed") * speedFactor;

        return new Contact(
            Meets("damage_conditions"),
            Meets("knockback_conditions"),
            Meets("dismount_conditions"),
            (float)Math.Floor(relative * CombatItems.Number(kinetic, "damage_multiplier", 1)));
    }

    /// <summary>
    /// The effects of one touch, and the damage its speed adds to the attacker's own.
    /// </summary>
    internal readonly record struct Contact(bool Damages, bool KnocksBack, bool Dismounts, float SpeedDamage)
    {
        public bool HasEffect => this.Damages || this.KnocksBack || this.Dismounts;
    }
}
