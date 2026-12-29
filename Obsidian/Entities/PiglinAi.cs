using Obsidian.API.AI;
using Obsidian.API.Inventory;
using Obsidian.Entities.AI.Brain;
using Obsidian.WorldData;

namespace Obsidian.Entities;

/// <summary>
/// The ordinary piglin's brain, as vanilla's <c>Piglin</c> and <c>PiglinAi</c> lay it out: idle, it looks and walks
/// about and starts fights; with a target it fights; with something to avoid it flees; after a kill it celebrates; with
/// gold in sight or in its hand it admires. Idle, it also hunts hoglins with its kind, and may dance after a kill. A baby
/// rides baby hoglins now and then. A hit angers it and the adults near it, or makes it and its kind flee.
/// </summary>
internal static class PiglinAi
{
    // Vanilla's PiglinAi constants.
    private const float IdleSpeed = 0.6f;
    private const float FightSpeed = 1.0f;
    private const float AvoidSpeed = 1.0f;
    private const float CelebrateSpeed = 1.0f;
    private const float LookRange = 8;
    private const float LovedItemLookRange = 14;
    private const int InteractionRange = 8;
    private const int InteractionStopDistance = 2;
    private const int LookWalkStopDistance = 3;
    private const int PlayerInteractionRange = 4;
    private const int RepellentDistance = 8;
    private const int AvoidDistance = 12;
    private const double ZombifiedDistance = 6;
    private const int CelebrateDistance = 2;
    private const int CelebrateTicks = 300;
    private const float DanceChance = 0.1f;
    private const float DanceSpeed = 0.6f;
    private const int DanceDistance = 4;
    private const int HuntAngerTicks = 600;
    private const int MeleeCooldown = 20;
    private const int BackUpDistance = 5;
    private const float BackUpSpeed = 0.75f;
    private const double SpearSpeed = 1;
    private const float SpearApproachDistance = 10;
    private const float SpearNearDistance = 2;
    private const int AdmiringDisabledTicks = 400;
    private const int BabyFleeTicks = 100;
    private const float WantedItemSpeed = 1.0f;
    private const int WantedItemDistance = 9;
    private const int WantedItemPatience = 200;
    private const int WantedItemRestTicks = 200;
    private const float MountSpeed = 0.8f;
    private const int RideDistance = 8;

    // Vanilla's PiglinAi.AVOID_ZOMBIFIED_DURATION and BABY_AVOID_NEMESIS_DURATION, 5 to 7 seconds.
    private const int MinFearTicks = 100;
    private const int MaxFearTicks = 140;

    // Vanilla's PiglinAi.RETREAT_DURATION, 5 to 20 seconds.
    private const int MinRetreatTicks = 100;
    private const int MaxRetreatTicks = 400;

    /// <summary>Vanilla's <c>Activity.ADMIRE_ITEM</c>, which the piglin runs while it admires gold.</summary>
    internal static readonly BrainActivity AdmireItem = new("admire_item");

    /// <summary>Vanilla's <c>Activity.FIGHT</c>, which the piglin runs while it has a target.</summary>
    internal static readonly BrainActivity Fight = new("fight");

    /// <summary>Vanilla's <c>Activity.AVOID</c>, which the piglin runs while it flees from something.</summary>
    internal static readonly BrainActivity Avoid = new("avoid");

    /// <summary>Vanilla's <c>Activity.CELEBRATE</c>, which the piglin runs for a while after its target died.</summary>
    internal static readonly BrainActivity Celebrate = new("celebrate");

    /// <summary>Vanilla's <c>Activity.RIDE</c>, which a baby runs while it has something to ride.</summary>
    internal static readonly BrainActivity Ride = new("ride");

    private static readonly BrainActivity[] Activities =
        [AdmireItem, Fight, Avoid, Celebrate, Ride, BrainActivity.Idle];

    // Memories vanilla's piglin has that no sensor or behaviour here names: a saved one still loads, and a plugin can
    // set it.
    internal static readonly MemoryKey[] OtherMemories =
    [
        VanillaMemories.UniversalAnger,
        VanillaMemories.AteRecently,
        VanillaMemories.SpearFleeingTime,
        VanillaMemories.SpearFleeingPosition,
        VanillaMemories.SpearChargePosition,
        VanillaMemories.SpearEngageTime,
        VanillaMemories.SpearStatus,
        VanillaMemories.HuntedRecently,
        VanillaMemories.AdmiringDisabled,
        VanillaMemories.ItemPickupCooldownTicks,
        VanillaMemories.TimeTryingToReachAdmireItem,
        VanillaMemories.DisableWalkToAdmireItem,
    ];

    /// <summary>
    /// Builds the piglin's brain on its memory store, drawing the five sensors' first delays from its random.
    /// </summary>
    public static MobBrain CreateBrain(Piglin piglin)
    {
        // Vanilla's Piglin.BRAIN_PROVIDER: the sensors' order decides whose delay each draw is.
        BrainSensor[] sensors =
        [
            new NearestLivingEntitiesSensor(),
            new NearestPlayersSensor(),
            new NearestWantedItemSensor(piglin.WantsItem),
            new HurtBySensor(),
            new PiglinSensor(),
        ];

        // The activities in the order of vanilla's PiglinAi.getActivities, on which their order at one priority rests.
        var brain = new MobBrain(
            piglin,
            sensors,
            [Core(), Idle(), Admiring(), Fighting(), Celebrating(), Avoiding(), Riding()]);
        foreach (var memory in OtherMemories)
            piglin.MemoryStore.Register(memory);

        return brain;
    }

    /// <summary>
    /// Vanilla's <c>PiglinAi.updateActivity</c>: admires, fights, flees, celebrates or idles, the first it has a memory
    /// for, making the new activity's sound as it changes; it's aggressive while it has a target.
    /// </summary>
    public static void UpdateActivity(Piglin piglin, MobBrain brain)
    {
        var before = brain.Activity;
        brain.SetFirstValidActivity(Activities);
        if (brain.Activity != before)
            piglin.PlayActivitySound();

        // Vanilla forgets the target as it stops fighting, which it does with one only to admire. Here a plugin may keep
        // it, so whether it's still aggressive is settled after.
        if (before == Fight && brain.Activity != Fight && piglin.Target is not null)
            brain.ChangeTarget(null, TargetReason.Forgotten);

        brain.Defer(() =>
        {
            piglin.SetAggressive(piglin.Target is not null);
            return default;
        });

        // A ride ends with the memory of what it wanted to ride.
        if (!piglin.MemoryStore.Has(VanillaMemories.RideTarget) && PiglinRideBehaviors.IsBabyRidingBaby(piglin))
            piglin.StopRiding();

        // A dance ends with the celebration it's part of.
        if (!piglin.MemoryStore.Has(VanillaMemories.CelebrateLocation))
            piglin.MemoryStore.Erase(VanillaMemories.Dancing);

        piglin.SetDancing(piglin.MemoryStore.Has(VanillaMemories.Dancing));
    }

    /// <summary>
    /// Vanilla's <c>PiglinAi.getSoundForCurrentActivity</c>: the sound the piglin makes for what it's doing, which it
    /// also makes now and then while idle.
    /// </summary>
    public static string SoundKind(Piglin piglin)
    {
        var activity = piglin.Brain?.Activity;
        if (activity == Fight)
            return "angry";

        if (piglin.IsConverting || activity == Avoid && IsNearAvoided(piglin))
            return "retreat";

        if (activity == AdmireItem)
            return "admiring_item";

        if (activity == Celebrate)
            return "celebrate";

        if (piglin.MemoryStore.Has(VanillaMemories.NearestPlayerHoldingWantedItem))
            return "jealous";

        return piglin.MemoryStore.Has(VanillaMemories.NearestRepellent) ? "retreat" : "ambient";
    }

    /// <summary>
    /// Vanilla's <c>PiglinAi.wasHurtBy</c>: a hit from anything but an ordinary piglin ends its joy and what it admires,
    /// and an adult's ingot is lost. Then a baby flees
    /// from the attacker and tells the adults, an adult hit by a hoglin while hoglins outnumber its kind flees with
    /// them, and any other adult fights back (<see cref="PiglinAnger.Retaliate"/>).
    /// </summary>
    public static async ValueTask ReactToHitAsync(Piglin piglin, ILiving attacker)
    {
        if (attacker is Piglin)
            return;

        // Vanilla reacts after the death, when a killed piglin has dropped what it admired.
        if (piglin.Alive)
            piglin.StopHoldingOffHand(barters: false);

        var memories = piglin.MemoryStore;
        memories.Erase(VanillaMemories.CelebrateLocation);
        memories.Erase(VanillaMemories.Dancing);
        memories.Erase(VanillaMemories.AdmiringItem);
        if (attacker is IPlayer)
            memories.Set(VanillaMemories.AdmiringDisabled, true, AdmiringDisabledTicks);

        if (memories.TryGet(VanillaMemories.AvoidTarget, out var avoided) && avoided.Type != attacker.Type)
            memories.Erase(VanillaMemories.AvoidTarget);

        if (piglin.IsBaby)
        {
            memories.Set(VanillaMemories.AvoidTarget, attacker, BabyFleeTicks);
            if (VanillaSensor.IsAttackableIgnoringSight(piglin, attacker))
                PiglinAnger.TellAdults(piglin, attacker);
        }
        else if (attacker.Type == EntityType.Hoglin && IsOutnumbered(piglin))
        {
            await RetreatWithHerdAsync(piglin, new Threat((AbstractLevel)piglin.Level, attacker));
        }
        else
        {
            PiglinAnger.Retaliate(piglin, attacker);
        }
    }

    // Vanilla's PiglinAi.broadcastRetreat: the adult piglins it sees flee too, but no brute.
    private static async ValueTask RetreatWithHerdAsync(Piglin piglin, Threat threat)
    {
        // The list is copied before any plugin's handler runs.
        Piglin[] herd = piglin.MemoryStore.TryGet(VanillaMemories.NearestVisibleAdultPiglins, out var seen)
            ? [.. seen.OfType<Piglin>()]
            : [];

        await RetreatFromAsync(piglin, threat.Entity, threat);
        foreach (var other in herd)
        {
            if (!threat.Concerns(other))
                continue;

            // Vanilla's PiglinAi.retreatFromNearestTarget: what it flees from already and its target may each be nearer.
            other.MemoryStore.TryGet(VanillaMemories.AvoidTarget, out var avoided);
            var nearest = NearerOf(other, avoided, threat.Entity);
            await RetreatFromAsync(other, NearerOf(other, other.Target, nearest), threat);
        }
    }

    // Vanilla's PiglinAi.setAvoidTargetAndDontHuntForAWhile, with its two draws from the level's random. The target is
    // dropped through the target path: a plugin that cancels that keeps the piglin fighting, so it doesn't flee.
    private static async ValueTask RetreatFromAsync(Piglin piglin, ILiving avoided, Threat threat)
    {
        var changed = await piglin.TryChangeTargetAsync(null, TargetReason.Forgotten, piglin.TargetRevision);
        if (!changed || !threat.Concerns(piglin))
            return;

        piglin.MemoryStore.Erase(VanillaMemories.AngryAt);
        piglin.MemoryStore.Erase(VanillaMemories.WalkTarget);

        int duration;
        var random = threat.Level.GrowthRandom;
        lock (random)
            duration = MinRetreatTicks + random.NextInt(MaxRetreatTicks - MinRetreatTicks + 1);

        piglin.MemoryStore.Set(VanillaMemories.AvoidTarget, avoided, duration);
        PiglinAnger.PostponeHunt(piglin);
    }

    /// <summary>What hit a piglin, and the level that happened in.</summary>
    private readonly record struct Threat(AbstractLevel Level, ILiving Entity)
    {
        /// <summary>
        /// Whether <paramref name="piglin"/> and the threat are both still in the level. A plugin's handler of a target
        /// change may have moved or removed either.
        /// </summary>
        public bool Concerns(Piglin piglin) => this.Holds(piglin) && this.Holds(this.Entity);

        private bool Holds(ILiving entity) =>
            ReferenceEquals(entity.Level, this.Level) && ReferenceEquals(this.Level.FindEntity(entity.Uuid), entity);
    }

    // Vanilla's BehaviorUtils.getNearestTarget: the current one only when it's strictly nearer.
    private static ILiving NearerOf(Piglin piglin, ILiving? current, ILiving candidate)
    {
        if (current is null)
            return candidate;

        return DistanceSquared(piglin, current) < DistanceSquared(piglin, candidate) ? current : candidate;
    }

    private static ActivityGraph Core() => new(
        BrainActivity.Core,
        [
            (0, new LookAtTargetBehavior(45, 90)),
            (1, new MoveToTargetBehavior()),
            (2, new InteractWithDoorBehavior()),
            (3, PiglinBehaviors.Avoid(
                VanillaMemories.NearestVisibleNemesis,
                mob => !IsAdult(mob),
                MinFearTicks,
                MaxFearTicks)),
            (4, PiglinBehaviors.Avoid(
                VanillaMemories.NearestVisibleZombified,
                IsNearZombified,
                MinFearTicks,
                MaxFearTicks)),
            (5, PiglinItemBehaviors.StopHoldingItem()),
            (6, PiglinItemBehaviors.StartAdmiring()),
            (7, PiglinBehaviors.CelebrateDeadTarget(CelebrateTicks, WantsToDance)),
            (8, SocialBehaviors.StopBeingAngryIfTargetDead()),
        ],
        [],
        []);

    private static ActivityGraph Idle() => new(
        BrainActivity.Idle,
        [
            (10, SocialBehaviors.LookAt(PiglinSensor.HoldsLovedItem, LovedItemLookRange)),
            (11, StartAttacking()),
            (12, AnimalBehaviors.TriggerIf(
                mob => mob is Piglin { CannotHunt: false },
                PiglinHuntBehaviors.StartHunting(HuntAngerTicks))),
            (13, AvoidRepellent()),
            (14, PiglinRideBehaviors.SeekRide()),
            (15, IdleLook("15")),
            (16, IdleMovement("16")),
            (17, SocialBehaviors.LookAndInteract(EntityType.Player, PlayerInteractionRange)),
        ],
        [],
        []);

    // UpdateActivity forgets the target if this ends with one.
    private static ActivityGraph Fighting() => new(
        Fight,
        [
            (10, CombatBehaviors.StopAttackingIfTargetInvalid(
                (context, target) => ReferenceEquals(FindNearestValidAttackTarget(context), target))),
            (11, AnimalBehaviors.TriggerIf(
                mob => mob.IsHolding(ItemsRegistry.Crossbow),
                CombatBehaviors.BackUpIfTooClose(BackUpDistance, BackUpSpeed))),
            (12, CombatBehaviors.WalkToAttackTargetOutOfReach(FightSpeed)),
            (13, new SpearApproachBehavior(SpearSpeed, SpearApproachDistance)),
            (14, new SpearAttackBehavior(SpearSpeed, SpearSpeed, SpearNearDistance)),
            (15, new SpearRetreatBehavior(SpearSpeed)),
            (16, CombatBehaviors.MeleeAttack(MeleeCooldown)),
            (17, new PiglinCrossbowBehavior()),
            (18, PiglinHuntBehaviors.RestAfterKill()),
            (19, CombatBehaviors.ForgetTargetIf(IsNearZombified)),
        ],
        [(VanillaMemories.AttackTarget, MemoryState.Present)],
        []);

    private static ActivityGraph Avoiding() => new(
        Avoid,
        [
            (10, HoglinBehaviors.WalkAwayFrom(
                VanillaMemories.AvoidTarget,
                AvoidSpeed,
                AvoidDistance,
                interruptsWalk: true)),
            (11, IdleLook("11")),
            (12, IdleMovement("12")),
            (13, AnimalBehaviors.EraseMemoryIf(WantsToStopFleeing, VanillaMemories.AvoidTarget)),
        ],
        [(VanillaMemories.AvoidTarget, MemoryState.Present)],
        [VanillaMemories.AvoidTarget]);

    private static ActivityGraph Celebrating() => new(
        Celebrate,
        [
            (10, AvoidRepellent()),
            (11, SocialBehaviors.LookAt(PiglinSensor.HoldsLovedItem, LovedItemLookRange)),
            (12, StartAttacking()),
            (13, AnimalBehaviors.TriggerIf(
                mob => !IsDancing(mob),
                PiglinBehaviors.GoToCelebration(CelebrateSpeed, CelebrateDistance))),
            (14, AnimalBehaviors.TriggerIf(
                IsDancing,
                PiglinBehaviors.GoToCelebration(DanceSpeed, DanceDistance))),
            (15, RunOne(
                "15",
                [
                    (SocialBehaviors.LookAt(EntityType.Piglin, LookRange), 1),
                    (PiglinBehaviors.StrollNearby(IdleSpeed, 2, 1), 1),
                    (new DoNothingBehavior(10, 20), 1),
                ])),
        ],
        [(VanillaMemories.CelebrateLocation, MemoryState.Present)],
        [VanillaMemories.CelebrateLocation]);

    private static ActivityGraph Riding() => new(
        Ride,
        [
            (10, PiglinRideBehaviors.Mount(MountSpeed)),
            (11, SocialBehaviors.LookAt(PiglinSensor.HoldsLovedItem, LookRange)),
            (12, RideLook("12")),
            (13, PiglinRideBehaviors.StopRiding(RideDistance)),
        ],
        [(VanillaMemories.RideTarget, MemoryState.Present)],
        [VanillaMemories.RideTarget]);

    // With gold in its hand it stands still: these only walk to an item it hasn't picked up yet, or give up on it.
    private static ActivityGraph Admiring() => new(
        AdmireItem,
        [
            (10, ItemCarrierBehaviors.GoToWantedItem(
                WantedItemSpeed,
                WantedItemDistance,
                mob => mob.CanPickUpLoot && !PiglinSensor.IsLoved(mob.GetEquipment(EquipmentSlot.OffHand)))),
            (11, PiglinItemBehaviors.ForgetFarItem(WantedItemDistance)),
            (12, PiglinItemBehaviors.TireOfReaching(WantedItemPatience, WantedItemRestTicks)),
        ],
        [(VanillaMemories.AdmiringItem, MemoryState.Present)],
        [VanillaMemories.AdmiringItem]);

    private static BrainBehavior StartAttacking() =>
        AnimalBehaviors.TriggerIf(IsAdult, CombatBehaviors.StartAttacking(FindNearestValidAttackTarget));

    private static OneShotBehavior AvoidRepellent() => HoglinBehaviors.WalkAwayFrom(
        VanillaMemories.NearestRepellent,
        AvoidSpeed,
        RepellentDistance,
        interruptsWalk: false);

    // Vanilla's RunOne: one child at a time, shuffled by weight with the gate's own random. Two gates of one kind draw
    // from randoms of their own, so each is named by its priority.
    private static GateBehavior RunOne(string name, (BrainBehavior Behavior, int Weight)[] choices) =>
        new(name, [], [], shuffled: true, runOne: true, choices);

    private static GateBehavior IdleLook(string name) => RunOne(
        name,
        [
            (SocialBehaviors.LookAt(EntityType.Player, LookRange), 1),
            (SocialBehaviors.LookAt(EntityType.Piglin, LookRange), 1),
            (SocialBehaviors.LookAtAny(LookRange), 1),
            (new DoNothingBehavior(30, 60), 1),
        ]);

    // Only a passenger shuffles and looks. The last choice, which does nothing, always triggers.
    private static GateBehavior RideLook(string name) => new(
        name,
        [],
        [],
        shuffled: true,
        runOne: true,
        [
            (SocialBehaviors.LookAt(EntityType.Player, LookRange), 1),
            (SocialBehaviors.LookAt(EntityType.Piglin, LookRange), 1),
            (SocialBehaviors.LookAtAny(LookRange), 1),
            (AnimalBehaviors.TriggerIf("look_nowhere", _ => true), 1),
        ],
        condition: mob => mob.Vehicle is not null);

    private static GateBehavior IdleMovement(string name) => RunOne(
        name,
        [
            (AnimalBehaviors.LandStroll(IdleSpeed), 2),
            (SocialBehaviors.InteractWith(EntityType.Piglin, InteractionRange, IdleSpeed, InteractionStopDistance), 2),
            (AnimalBehaviors.TriggerIf(
                mob => !mob.MemoryStore.Has(VanillaMemories.NearestPlayerHoldingWantedItem),
                AnimalBehaviors.WalkToLookTarget(IdleSpeed, LookWalkStopDistance)), 2),
            (new DoNothingBehavior(30, 60), 1),
        ]);

    // Vanilla's PiglinAi.findNearestValidAttackTarget: nobody near a zombified piglin or zoglin; else whom it's angry at,
    // seen or not, then under universal anger the nearest player it may attack, then the nearest wither or wither
    // skeleton, then the nearest player without gold armour, if it still sees them.
    private static ILiving? FindNearestValidAttackTarget(BrainContext context)
    {
        var piglin = context.Mob;
        var memories = context.Memories;
        if (IsNearZombified(piglin))
            return null;

        if (PiglinAnger.TargetOf(piglin) is ILiving offender
            && VanillaSensor.IsAttackableIgnoringSight(piglin, offender))
        {
            return offender;
        }

        if (memories.Has(VanillaMemories.UniversalAnger) && PiglinAnger.NearestPlayer(piglin) is ILiving player)
            return player;

        if (memories.TryGet(VanillaMemories.NearestVisibleNemesis, out var nemesis))
            return nemesis;

        return memories.TryGet(VanillaMemories.NearestTargetablePlayerNotWearingGold, out var ungilded)
            && VanillaSensor.IsAttackable(piglin, ungilded)
                ? ungilded
                : null;
    }

    // Vanilla's PiglinAi.wantsToDance: only over a hoglin. The random is a new one seeded with the game time, so all
    // that roll in one tick get the same answer.
    private static bool WantsToDance(Mob mob, ILiving killed)
    {
        if (mob is not Piglin piglin || killed.Type != EntityType.Hoglin)
            return false;

        var random = piglin.CreateDanceRandom(piglin.Level.LevelData.GameTime);
        return random.NextFloat() < DanceChance;
    }

    private static bool IsDancing(Mob mob) => mob is Piglin { Dancing: true };

    private static bool IsAdult(Mob mob) => mob is Piglin { IsBaby: false };

    private static bool IsNearZombified(Mob mob) =>
        mob.MemoryStore.TryGet(VanillaMemories.NearestVisibleZombified, out var zombified)
        && DistanceSquared(mob, zombified) < ZombifiedDistance * ZombifiedDistance;

    private static bool IsNearAvoided(Piglin piglin) =>
        piglin.MemoryStore.TryGet(VanillaMemories.AvoidTarget, out var avoided)
        && DistanceSquared(piglin, avoided) < AvoidDistance * AvoidDistance;

    // Vanilla's PiglinAi.wantsToStopFleeing: from a hoglin once its kind isn't outnumbered, from a zombified mob once
    // that's no longer the nearest it sees, and from anything else only when the memory runs out.
    private static bool WantsToStopFleeing(Mob mob)
    {
        if (!mob.MemoryStore.TryGet(VanillaMemories.AvoidTarget, out var avoided))
            return true;

        if (avoided.Type == EntityType.Hoglin)
            return !IsOutnumbered(mob);

        return PiglinSensor.IsZombified(avoided)
            && !ReferenceEquals(mob.MemoryStore.Peek(VanillaMemories.NearestVisibleZombified), avoided);
    }

    // Vanilla's PiglinAi.hoglinsOutnumberPiglins: more hoglins in sight than piglins and brutes, itself included.
    private static bool IsOutnumbered(Mob mob)
    {
        mob.MemoryStore.TryGet(VanillaMemories.VisibleAdultPiglinCount, out var otherPiglins);
        mob.MemoryStore.TryGet(VanillaMemories.VisibleAdultHoglinCount, out var hoglins);
        return hoglins > otherPiglins + 1;
    }

    private static double DistanceSquared(Mob mob, ILiving entity) =>
        (entity.Position - mob.Position).MagnitudeSquared();
}