using Obsidian.API.AI;
using Obsidian.API.Inventory;
using System.Text.Json;

namespace Obsidian.Entities.AI;

/// <summary>
/// Vanilla's <c>SpearUseGoal</c>: a mob holding a spear (an item with a kinetic weapon) at its target closes in,
/// lowers the spear for the weapon's damage window, then backs off to a random spot on land away from the target, and
/// charges again from there until its retreat ends. The goal keeps vanilla's class name, which the tick replay
/// compares.
/// </summary>
/// <remarks>
/// Obsidian doesn't yet give a mob's lowered spear its kinetic hits, so the goal never starts and a spear-holding
/// mob keeps fighting with its melee goal (see docs/known-gaps/mob-spear-hits.md). Its checks draw nothing from the
/// mob's random, so leaving it idle changes no other goal's draws.
/// </remarks>
internal sealed class SpearUseGoal(
    PathfinderMob mob,
    double chargeSpeed,
    double repositionSpeed,
    float approachDistance,
    float targetInRangeRadius) : Goal
{
    private static readonly int MaxFleeingTime = ReducedTickDelay(100);

    private readonly float approachDistanceSquared = approachDistance * approachDistance;
    private readonly float targetInRangeSquared = targetInRangeRadius * targetInRangeRadius;

    private Charge? charge;

    public override GoalControls Controls => GoalControls.Move | GoalControls.Look;

    private Navigator Navigation => (Navigator)mob.Navigator!;

    private bool UsingSpear => mob.LivingBitMask.HasFlag(LivingBitMask.HandActive);

    /// <summary>Whether a mob's lowered spear hits anything yet; until it does, the goal leaves fighting to melee.</summary>
    internal static bool SpearHitsImplemented => false;

    public override bool CanStart() => SpearHitsImplemented && AbleToAttack() && !UsingSpear;

    public override bool CanContinue() => charge is { Done: false } && AbleToAttack();

    public override ValueTask StartAsync()
    {
        mob.SetAggressive(true);
        charge = new Charge();
        return default;
    }

    public override void Stop()
    {
        Navigation.Stop();
        mob.SetAggressive(false);
        charge = null;
        mob.SetHandActive(false);
    }

    public override ValueTask TickAsync()
    {
        if (charge is null || mob.AttackTarget is not IEntity target)
            return default;

        var distanceSquared = (mob.Position - target.Position).MagnitudeSquared();
        var speedModifier = mob.RootVehicle is Mob mount ? mount.ChargeSpeedModifier : 1;
        var mountDistance = mob.Vehicle is null ? 0 : 2;
        mob.TurnTowards(target, 30, 30);
        mob.LookControl.LookAt(target, 30, 30);

        if (charge.NotEngagedYet)
        {
            if (distanceSquared > approachDistanceSquared)
            {
                MoveTo(target, speedModifier * repositionSpeed);
                return default;
            }

            charge.StartEngagement(SpearDownTime());
            mob.SetHandActive(true);
        }

        if (charge.TickEngagement())
        {
            mob.SetHandActive(false);
            var distance = Math.Sqrt(distanceSquared);
            charge.AwayPosition = RandomPosition.FindAwayOnLand(
                mob,
                Math.Max(0.0, 9 + mountDistance - distance),
                Math.Max(1.0, 11 + mountDistance - distance),
                7,
                target.Position);
            charge.FleeingTime = 1;
        }

        if (charge.TickFleeing())
            return default;

        if (charge.AwayPosition is VectorD away)
        {
            MoveTo(away, speedModifier * repositionSpeed);
            if (!Navigation.IsNavigating)
            {
                if (charge.FleeingTime > 0)
                {
                    charge.Done = true;
                    return default;
                }

                charge.AwayPosition = null;
            }

            return default;
        }

        MoveTo(target, speedModifier * chargeSpeed);
        if (distanceSquared < targetInRangeSquared || !Navigation.IsNavigating)
        {
            var distance = Math.Sqrt(distanceSquared);
            charge.AwayPosition = RandomPosition.FindAwayOnLand(
                mob,
                6 + mountDistance - distance,
                7 + mountDistance - distance,
                7,
                target.Position);
        }

        return default;
    }

    private bool AbleToAttack() =>
        mob.AttackTarget is not null && KineticWeapon(mob.GetEquipment(EquipmentSlot.MainHand)) is not null;

    // Vanilla's KineticWeapon.computeDamageUseDuration, counted in selection checks: the delay before the spear
    // hits, then the longest it keeps doing damage.
    private int SpearDownTime()
    {
        if (KineticWeapon(mob.GetEquipment(EquipmentSlot.MainHand)) is not JsonElement kinetic)
            return 0;

        var delay = (int)CombatItems.Number(kinetic, "delay_ticks");
        var damaging = kinetic.TryGetProperty("damage_conditions", out var conditions)
            ? (int)CombatItems.Number(conditions, "max_duration_ticks")
            : 0;
        return ReducedTickDelay(delay + damaging);
    }

    private static JsonElement? KineticWeapon(ItemStack item)
    {
        var kinetic = CombatItems.Component(item, "kinetic_weapon");
        return kinetic.ValueKind == JsonValueKind.Object ? kinetic : null;
    }

    private void MoveTo(IEntity target, double speed)
    {
        Navigation.SpeedModifier = speed;
        Navigation.MoveTo(target);
    }

    private void MoveTo(VectorD position, double speed)
    {
        Navigation.SpeedModifier = speed;
        Navigation.NavigateTo(position);
    }

    /// <summary>
    /// One run of the goal, vanilla's <c>SpearUseState</c>: the selection checks left with the spear lowered, those
    /// spent retreating, and where it retreats to.
    /// </summary>
    private sealed class Charge
    {
        private int engageTime = -1;

        public int FleeingTime { get; set; } = -1;

        public VectorD? AwayPosition { get; set; }

        public bool Done { get; set; }

        public bool NotEngagedYet => engageTime < 0;

        public void StartEngagement(int spearDownTime) => engageTime = spearDownTime;

        /// <summary>Counts down the lowered spear; true on the check it comes back up.</summary>
        public bool TickEngagement()
        {
            if (engageTime <= 0)
                return false;

            engageTime--;
            return engageTime == 0;
        }

        /// <summary>Counts the retreat; true, and done, once it has gone on too long.</summary>
        public bool TickFleeing()
        {
            if (FleeingTime <= 0)
                return false;

            FleeingTime++;
            if (FleeingTime <= MaxFleeingTime)
                return false;

            Done = true;
            return true;
        }
    }
}
