using Obsidian.API.Effects;
using Obsidian.API.Inventory;
using Obsidian.Net.Packets.Play.Clientbound;

namespace Obsidian.Entities;

public partial class Living
{
    // Vanilla's default swing, for items without an attack_animation component: a whack over 6 ticks.
    private static readonly SwingAnimation defaultSwing = new() { Type = SwingAnimationType.Whack, Duration = 6 };

    // The swing under way, if any, its length in ticks after mining effects and the level time it started at.
    private int swingDuration;
    private long swingStart = -1;

    /// <summary>The length in ticks of the last swing.</summary>
    internal int SwingDurationTicks => this.swingDuration;

    /// <summary>
    /// The level time the last swing started at, or -1 before the first. Set only by a replay, to take back a swing its
    /// capture leaves out.
    /// </summary>
    internal long SwingStart
    {
        get => this.swingStart;
        set => this.swingStart = value;
    }

    /// <summary>
    /// Swings the arm in <paramref name="hand"/> for an attack, with the held item's attack animation, and shows the
    /// swing to the players around, but not to this entity's own client, which swung first.
    /// </summary>
    /// <returns>Whether the swing started: a swing past its first half, or none at all, can be cut short.</returns>
    internal bool SwingForAttack(InteractionHand hand)
    {
        var animation = AttackAnimation(this switch
        {
            PlayerBase player => hand == InteractionHand.MainHand ? player.GetHeldItem() : player.GetOffHandItem(),
            Mob mob => mob.GetEquipment(hand == InteractionHand.MainHand ? EquipmentSlot.MainHand : EquipmentSlot.OffHand),
            _ => null
        });

        return this.Swing(hand, animation, includeSelf: false);
    }

    /// <summary>
    /// Swings the arm in <paramref name="hand"/> for a use that succeeded, with the used item's interact animation,
    /// like vanilla's <c>swingAndResetAttackStrength</c>. The user's own client is shown it only for a use it doesn't
    /// predict (<see cref="WorldData.UseResult.SuccessServer"/>).
    /// </summary>
    internal bool SwingForUse(InteractionHand hand, ItemStack? used, bool includeSelf)
    {
        if (!this.Swing(hand, Animation(used, "interact_animation"), includeSelf))
            return false;

        if (this is PlayerBase player)
            player.ResetAttackStrength();

        return true;
    }

    internal bool Swing(InteractionHand hand, SwingAnimation animation, bool includeSelf)
    {

        // Vanilla's SwingState.startIfAble: a new swing replaces one that has run past half its length, or one that
        // started this tick.
        var now = this.Level.LevelData.GameTime;
        var elapsed = now - this.swingStart;
        if (this.swingStart >= 0 && elapsed > 0 && elapsed <= this.swingDuration / 2)
            return false;

        this.swingStart = now;
        this.swingDuration = this.SwingDuration(animation.Duration);
        this.PacketBroadcaster.QueuePacketToLevelInRange(this.Level, this.Position, new SwingAnimationPacket
        {
            EntityId = this.EntityId,
            Hand = hand,
            Animation = animation
        }, includeSelf ? [] : [this.EntityId]);
        return true;
    }

    private static SwingAnimation AttackAnimation(ItemStack? item) => Animation(item, "attack_animation");

    // The item's swing animation component of that name, or vanilla's default whack.
    private static SwingAnimation Animation(ItemStack? item, string componentName)
    {
        var component = CombatItems.Component(item, componentName);
        if (component.ValueKind != System.Text.Json.JsonValueKind.Object)
            return defaultSwing;

        return new SwingAnimation
        {
            Type = component.TryGetProperty("type", out var type) && type.GetString() is { } name
                ? Enum.Parse<SwingAnimationType>(name, ignoreCase: true)
                : defaultSwing.Type,
            Duration = component.TryGetProperty("duration", out var duration) ? duration.GetInt32() : defaultSwing.Duration
        };
    }

    // Vanilla's getModifiedSwingDuration: haste or conduit power shortens a swing, mining fatigue lengthens it.
    private int SwingDuration(int duration)
    {
        var haste = Math.Max(this.EffectAmplifier(PotionEffect.Haste), this.EffectAmplifier(PotionEffect.ConduitPower));
        if (haste >= 0)
            return duration - (1 + haste);

        var fatigue = this.EffectAmplifier(PotionEffect.MiningFatigue);
        return fatigue >= 0 ? duration + (1 + fatigue) * 2 : duration;
    }

    // The amplifier of the entity's active effect, or -1 without it.
    internal int EffectAmplifier(PotionEffect effect) =>
        this.ActivePotionEffects.TryGetValue((int)effect - 1, out var active) ? active.EffectData.Amplifier : -1;
}
