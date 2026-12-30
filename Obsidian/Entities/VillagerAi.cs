using Obsidian.API.AI;
using Obsidian.API.Inventory;
using Obsidian.Entities.AI.Brain;
using Obsidian.Nbt;
using static Obsidian.Entities.AI.Brain.VillagerBehaviors;
using static Obsidian.Entities.AI.Brain.VillagerPoiBehaviors;

namespace Obsidian.Entities;

/// <summary>
/// The villager's brain, laid out as vanilla's is: nine sensors, a core activity, and one other at a time, which its
/// schedule or a threat chooses. A baby plays where an adult works. Every control has its place, so the gates' random
/// streams and the order of the draws are vanilla's; those made with <see cref="VillagerBehaviors.NotBuilt"/> do
/// nothing yet.
/// </summary>
internal static class VillagerAi
{
    public static readonly BrainActivity Work = new("work");
    public static readonly BrainActivity Play = new("play");
    public static readonly BrainActivity Rest = new("rest");
    public static readonly BrainActivity Meet = new("meet");
    public static readonly BrainActivity Panic = new("panic");
    public static readonly BrainActivity PreRaid = new("pre_raid");
    public static readonly BrainActivity Raid = new("raid");
    public static readonly BrainActivity Hide = new("hide");

    private const float WalkSpeed = 0.5f;
    private const int InteractionRange = 8;
    private const int InteractionStopDistance = 2;
    private const float LookDistance = 8;

    private static readonly int farmer = Array.IndexOf(Villager.Professions, "farmer");

    // The order vanilla's brain visits the activities in at each priority. It comes from the activities' places in a
    // Java HashMap, and decides the order of the draws and which control sees another's writes, so it's kept as data.
    private static readonly Dictionary<int, BrainActivity[]> adultOrder = new()
    {
        [0] = [BrainActivity.Core, Hide, PreRaid, Raid, Panic],
        [1] = [BrainActivity.Core, Hide, Panic],
        [2] = [Rest, BrainActivity.Core, Meet, BrainActivity.Idle, Work, Raid],
        [3] = [Rest, BrainActivity.Core, Meet, BrainActivity.Idle, Work, Panic],
        [5] = [Rest, BrainActivity.Core, Hide, Meet, PreRaid, BrainActivity.Idle, Work, Raid, Panic],
        [6] = [BrainActivity.Core],
        [7] = [BrainActivity.Core],
        [8] = [BrainActivity.Core],
        [10] = [BrainActivity.Core, Meet, Work],
        [99] = [Rest, Meet, PreRaid, BrainActivity.Idle, Work, Raid],
    };

    private static readonly Dictionary<int, BrainActivity[]> babyOrder = new()
    {
        [0] = [Play, BrainActivity.Core, Hide, PreRaid, Raid, Panic],
        [1] = [BrainActivity.Core, Hide, Panic],
        [2] = [Rest, BrainActivity.Core, Meet, BrainActivity.Idle, Raid],
        [3] = [Rest, BrainActivity.Core, Meet, BrainActivity.Idle, Panic],
        [5] = [Play, Rest, BrainActivity.Core, Hide, Meet, PreRaid, BrainActivity.Idle, Raid, Panic],
        [6] = [BrainActivity.Core],
        [7] = [BrainActivity.Core],
        [8] = [BrainActivity.Core],
        [10] = [BrainActivity.Core, Meet],
        [99] = [Play, Rest, Meet, PreRaid, BrainActivity.Idle, Raid],
    };

    /// <summary>
    /// Builds the brain of the villager's age and profession on its memory store, drawing the nine sensors' first
    /// delays from its random, then loads <paramref name="saved"/> into it and looks at the schedule.
    /// </summary>
    /// <param name="saved">The memories the brain starts with, as <see cref="MobMemories.Save"/> packs them.</param>
    public static MobBrain CreateBrain(Villager villager, NbtCompound? saved = null)
    {
        var isBaby = villager.IsBaby;
        var schedule = new VillagerSchedule(isBaby);
        BrainSensor[] sensors =
        [
            new NearestLivingEntitiesSensor(),
            new NearestPlayersSensor(),
            new NearestWantedItemSensor(IsWanted),
            new NearestBedSensor(),
            new HurtBySensor(),
            new VillagerHostilesSensor(),
            new VillagerBabiesSensor(),
            new SecondaryPoisSensor(),
            new GolemDetectedSensor(),
        ];
        ActivityGraph[] activities =
        [
            isBaby ? Playing(schedule) : Working(schedule, villager.VillagerProfession == farmer),
            Core(villager.VillagerProfession),
            Meeting(schedule),
            Resting(schedule),
            Idle(schedule),
            Panicking(schedule),
            BeforeRaid(),
            InRaid(),
            Hiding(),
        ];

        var brain = new MobBrain(villager, sensors, activities, isBaby ? babyOrder : adultOrder);
        if (saved is not null)
            villager.MemoryStore.Load(saved);

        schedule.Update(brain);
        return brain;
    }

    // Vanilla also wants what the profession asks for, if the villager's inventory has room. It has no inventory yet.
    private static bool IsWanted(ItemStack stack) =>
        TagsRegistry.Contains("item", "minecraft:villager_picks_up", stack.Holder.Id);

    // The profession is the one the brain is built for: a change of it builds another.
    private static ActivityGraph Core(int profession) => new(
        BrainActivity.Core,
        [
            (0, new SwimBehavior(0.8f)),
            (0, new InteractWithDoorBehavior()),
            (0, new LookAtTargetBehavior(45, 90)),
            (0, new VillagerPanicTriggerBehavior()),
            (0, NotBuilt("wake_up")),
            (0, NotBuilt("react_to_bell", (VanillaMemories.HeardBellTime, MemoryState.Present))),
            (0, SetRaidStatus()),
            (0, NotBuilt("validate_nearby_poi:job_site", (VanillaMemories.JobSite, MemoryState.Present))),
            (0, NotBuilt(
                "validate_nearby_poi:potential_job_site",
                (VanillaMemories.PotentialJobSite, MemoryState.Present))),
            (1, new MoveToTargetBehavior()),
            (2, NotBuilt(
                "poi_competitor_scan",
                (VanillaMemories.JobSite, MemoryState.Present),
                (VanillaMemories.Mobs, MemoryState.Present))),
            (3, NotBuilt(
                "look_and_follow_trading_player_sink",
                (VanillaMemories.WalkTarget, MemoryState.Registered),
                (VanillaMemories.LookTarget, MemoryState.Registered))),
            (5, NotBuilt(
                "go_to_wanted_item",
                (VanillaMemories.WalkTarget, MemoryState.Absent),
                (VanillaMemories.LookTarget, MemoryState.Registered),
                (VanillaMemories.NearestVisibleWantedItem, MemoryState.Present),
                (VanillaMemories.ItemPickupCooldownTicks, MemoryState.Registered))),
            (6, AcquireJobSite(profession)),
            (7, NotBuilt("go_to_potential_job_site", (VanillaMemories.PotentialJobSite, MemoryState.Present))),
            (8, NotBuilt(
                "yield_job_site",
                (VanillaMemories.PotentialJobSite, MemoryState.Present),
                (VanillaMemories.JobSite, MemoryState.Absent),
                (VanillaMemories.Mobs, MemoryState.Present),
                (VanillaMemories.WalkTarget, MemoryState.Registered),
                (VanillaMemories.LookTarget, MemoryState.Registered))),
            (10, AcquireHome()),
            (10, AcquireMeetingPoint()),
            (10, NotBuilt(
                "assign_profession_from_job_site",
                (VanillaMemories.PotentialJobSite, MemoryState.Present),
                (VanillaMemories.JobSite, MemoryState.Registered))),
            (10, NotBuilt("reset_profession", (VanillaMemories.JobSite, MemoryState.Absent))),
        ],
        [],
        []);

    private static ActivityGraph Idle(VillagerSchedule schedule) => new(
        BrainActivity.Idle,
        [
            (2, RunOne(
                [],
                (InteractWith(EntityType.Villager), 2),
                (SeekPartner(), 1),
                (InteractWith(EntityType.Cat), 1),
                (Stroll(), 1),
                (AnimalBehaviors.WalkToLookTarget(WalkSpeed, InteractionStopDistance), 1),
                (JumpOnBed(), 1),
                (new DoNothingBehavior(30, 60), 1))),
            (3, GiveGiftToHero()),
            (3, LookAtCustomer()),
            (3, ShowTrades()),
            (3, TradeWithVillager()),
            (3, MakeLove()),
            (5, FullLook()),
            (99, FollowSchedule(schedule)),
        ],
        [],
        []);

    private static ActivityGraph Working(VillagerSchedule schedule, bool isFarmer) => new(
        Work,
        [
            (5, MinimalLook()),
            (5, RunOne(
                [],
                (NotBuilt(
                    isFarmer ? "work_at_composter" : "work_at_poi",
                    (VanillaMemories.JobSite, MemoryState.Present),
                    (VanillaMemories.LookTarget, MemoryState.Registered)), 7),
                (NotBuilt(
                    "stroll_around_poi:job_site",
                    (VanillaMemories.WalkTarget, MemoryState.Registered),
                    (VanillaMemories.JobSite, MemoryState.Present)), 2),
                (NotBuilt(
                    "stroll_to_poi:job_site",
                    (VanillaMemories.WalkTarget, MemoryState.Registered),
                    (VanillaMemories.JobSite, MemoryState.Present)), 5),
                (NotBuilt(
                    "stroll_to_poi_list:secondary_job_site",
                    (VanillaMemories.WalkTarget, MemoryState.Registered),
                    (VanillaMemories.SecondaryJobSite, MemoryState.Present),
                    (VanillaMemories.JobSite, MemoryState.Present)), 5),
                (NotBuilt(
                    "harvest_farmland",
                    (VanillaMemories.LookTarget, MemoryState.Absent),
                    (VanillaMemories.WalkTarget, MemoryState.Absent),
                    (VanillaMemories.SecondaryJobSite, MemoryState.Present)), isFarmer ? 2 : 5),
                (NotBuilt(
                    "use_bonemeal",
                    (VanillaMemories.LookTarget, MemoryState.Absent),
                    (VanillaMemories.WalkTarget, MemoryState.Absent)), isFarmer ? 4 : 7))),
            (10, ShowTrades()),
            (10, LookAtCustomer()),
            (2, WalkToPoi("job_site", VanillaMemories.JobSite)),
            (3, GiveGiftToHero()),
            (99, FollowSchedule(schedule)),
        ],
        [(VanillaMemories.JobSite, MemoryState.Present)],
        []);

    private static ActivityGraph Playing(VillagerSchedule schedule) => new(
        Play,
        [
            (0, new MoveToTargetBehavior(minDuration: 80, maxDuration: 120)),
            (5, FullLook()),
            (5, NotBuilt(
                "play_tag_with_other_kids",
                (VanillaMemories.VisibleVillagerBabies, MemoryState.Present),
                (VanillaMemories.WalkTarget, MemoryState.Absent),
                (VanillaMemories.LookTarget, MemoryState.Registered),
                (VanillaMemories.InteractionTarget, MemoryState.Registered))),
            (5, RunOne(
                [(VanillaMemories.VisibleVillagerBabies, MemoryState.Absent)],
                (InteractWith(EntityType.Villager), 2),
                (InteractWith(EntityType.Cat), 1),
                (Stroll(), 1),
                (AnimalBehaviors.WalkToLookTarget(WalkSpeed, InteractionStopDistance), 1),
                (JumpOnBed(), 2),
                (new DoNothingBehavior(20, 40), 2))),
            (99, FollowSchedule(schedule)),
        ],
        [],
        []);

    private static ActivityGraph Resting(VillagerSchedule schedule) => new(
        Rest,
        [
            (2, WalkToPoi("home", VanillaMemories.Home)),
            (3, NotBuilt("validate_nearby_poi:home", (VanillaMemories.Home, MemoryState.Present))),
            (3, NotBuilt(
                "sleep_in_bed",
                (VanillaMemories.Home, MemoryState.Present),
                (VanillaMemories.LastWoken, MemoryState.Registered),
                (VanillaMemories.LastSlept, MemoryState.Registered),
                (VanillaMemories.WalkTarget, MemoryState.Registered),
                (VanillaMemories.CantReachWalkTargetSince, MemoryState.Registered))),
            (5, RunOne(
                [(VanillaMemories.Home, MemoryState.Absent)],
                (NotBuilt(
                    "set_closest_home_as_walk_target",
                    (VanillaMemories.WalkTarget, MemoryState.Absent),
                    (VanillaMemories.Home, MemoryState.Absent)), 1),
                (NotBuilt("inside_brownian_walk", (VanillaMemories.WalkTarget, MemoryState.Absent)), 4),
                (NotBuilt("go_to_closest_village", (VanillaMemories.WalkTarget, MemoryState.Absent)), 2),
                (new DoNothingBehavior(20, 40), 2))),
            (5, MinimalLook()),
            (99, FollowSchedule(schedule)),
        ],
        [],
        []);

    private static ActivityGraph Meeting(VillagerSchedule schedule) => new(
        Meet,
        [
            (2, NotBuilt(
                "stroll_around_or_socialize_at_bell",
                (VanillaMemories.WalkTarget, MemoryState.Registered),
                (VanillaMemories.LookTarget, MemoryState.Registered),
                (VanillaMemories.MeetingPoint, MemoryState.Present),
                (VanillaMemories.VisibleMobs, MemoryState.Present),
                (VanillaMemories.InteractionTarget, MemoryState.Absent))),
            (10, ShowTrades()),
            (10, LookAtCustomer()),
            (2, WalkToPoi("meeting_point", VanillaMemories.MeetingPoint)),
            (3, GiveGiftToHero()),
            (3, NotBuilt("validate_nearby_poi:meeting_point", (VanillaMemories.MeetingPoint, MemoryState.Present))),
            (3, TradeWithVillager()),
            (5, FullLook()),
            (99, FollowSchedule(schedule)),
        ],
        [(VanillaMemories.MeetingPoint, MemoryState.Present)],
        []);

    private static ActivityGraph Panicking(VillagerSchedule schedule) => new(
        Panic,
        [
            (0, CalmDown(schedule)),
            (1, NotBuilt(
                "set_walk_target_away_from:nearest_hostile",
                (VanillaMemories.WalkTarget, MemoryState.Registered),
                (VanillaMemories.NearestHostile, MemoryState.Present))),
            (1, NotBuilt(
                "set_walk_target_away_from:hurt_by_entity",
                (VanillaMemories.WalkTarget, MemoryState.Registered),
                (VanillaMemories.HurtByEntity, MemoryState.Present))),
            (3, NotBuilt("village_bound_random_stroll:panic", (VanillaMemories.WalkTarget, MemoryState.Absent))),
            (5, MinimalLook()),
        ],
        [],
        []);

    private static ActivityGraph BeforeRaid() => new(
        PreRaid,
        [
            (0, NotBuilt("ring_bell", (VanillaMemories.MeetingPoint, MemoryState.Present))),
            (0, NotBuilt("approach_bell_or_stroll", (VanillaMemories.WalkTarget, MemoryState.Absent))),
            (5, MinimalLook()),
            (99, NotBuilt("reset_raid_status")),
        ],
        [],
        []);

    private static ActivityGraph InRaid() => new(
        Raid,
        [
            (0, NotBuilt("victory_stroll", (VanillaMemories.WalkTarget, MemoryState.Absent))),
            (0, NotBuilt("celebrate_villagers_survived_raid")),
            (2, LocateHidingPlace("raid")),
            (5, MinimalLook()),
            (99, NotBuilt("reset_raid_status")),
        ],
        [],
        []);

    private static ActivityGraph Hiding() => new(
        Hide,
        [
            (0, NotBuilt(
                "set_hidden_state",
                (VanillaMemories.HidingPlace, MemoryState.Present),
                (VanillaMemories.HeardBellTime, MemoryState.Present))),
            (1, LocateHidingPlace("hide")),
            (5, MinimalLook()),
        ],
        [],
        []);

    private static GateBehavior FullLook() => RunOne(
        [],
        (SocialBehaviors.LookAt(EntityType.Cat, LookDistance), 8),
        (SocialBehaviors.LookAt(EntityType.Villager, LookDistance), 2),
        (SocialBehaviors.LookAt(EntityType.Player, LookDistance), 2),
        (LookAtCategory("creature", LookDistance), 1),
        (LookAtCategory("water_creature", LookDistance), 1),
        (LookAtCategory("axolotls", LookDistance), 1),
        (LookAtCategory("underground_water_creature", LookDistance), 1),
        (LookAtCategory("water_ambient", LookDistance), 1),
        (LookAtCategory("monster", LookDistance), 1),
        (new DoNothingBehavior(30, 60), 2));

    private static GateBehavior MinimalLook() => RunOne(
        [],
        (SocialBehaviors.LookAt(EntityType.Villager, LookDistance), 2),
        (SocialBehaviors.LookAt(EntityType.Player, LookDistance), 2),
        (new DoNothingBehavior(30, 60), 8));

    // Vanilla's RunOne: the first child that starts, in an order shuffled by weight.
    private static GateBehavior RunOne(
        IReadOnlyList<(MemoryKey Key, MemoryState State)> conditions,
        params (BrainBehavior Behavior, int Weight)[] children) =>
        new("run_one", conditions, [], shuffled: true, runOne: true, children);

    // A gate of one child, which forgets whom it was about once that child stops or doesn't start.
    private static GateBehavior WithPartner(BrainBehavior behavior, MemoryKey partner) =>
        new("gate", [], [partner], shuffled: false, runOne: true, [(behavior, 1)]);

    private static GateBehavior TradeWithVillager() => WithPartner(
        NotBuilt(
            "trade_with_villager",
            (VanillaMemories.InteractionTarget, MemoryState.Present),
            (VanillaMemories.VisibleMobs, MemoryState.Present)),
        VanillaMemories.InteractionTarget);

    private static GateBehavior MakeLove() => WithPartner(
        NotBuilt(
            "villager_make_love",
            (VanillaMemories.BreedTarget, MemoryState.Present),
            (VanillaMemories.VisibleMobs, MemoryState.Present)),
        VanillaMemories.BreedTarget);

    private static OneShotBehavior InteractWith(EntityType type) =>
        SocialBehaviors.InteractWith(type, InteractionRange, WalkSpeed, InteractionStopDistance);

    // Vanilla's InteractWith for a villager ready to breed, which needs food a villager can't hold yet.
    private static OneShotBehavior SeekPartner() => NotBuilt(
        "interact_with:breed_target",
        (VanillaMemories.BreedTarget, MemoryState.Registered),
        (VanillaMemories.LookTarget, MemoryState.Registered),
        (VanillaMemories.WalkTarget, MemoryState.Absent),
        (VanillaMemories.VisibleMobs, MemoryState.Present));

    // Vanilla's VillageBoundRandomStroll. A villager outside a village with a nearer section to it heads there, which
    // needs the village distances; anywhere else it strolls on land, as here.
    private static OneShotBehavior Stroll() => AnimalBehaviors.LandStroll(WalkSpeed);

    private static OneShotBehavior JumpOnBed() => NotBuilt(
        "jump_on_bed",
        (VanillaMemories.NearestBed, MemoryState.Present),
        (VanillaMemories.WalkTarget, MemoryState.Absent));

    private static OneShotBehavior LookAtCustomer() => SocialBehaviors.LookAndInteract(EntityType.Player, 4);

    private static OneShotBehavior ShowTrades() => NotBuilt(
        "show_trades_to_player",
        (VanillaMemories.InteractionTarget, MemoryState.Present));

    private static OneShotBehavior GiveGiftToHero() => NotBuilt(
        "give_gift_to_hero",
        (VanillaMemories.WalkTarget, MemoryState.Registered),
        (VanillaMemories.LookTarget, MemoryState.Registered),
        (VanillaMemories.InteractionTarget, MemoryState.Registered),
        (VanillaMemories.NearestVisiblePlayer, MemoryState.Present));

    // Vanilla's SetWalkTargetFromBlockMemory, which gives a place it can't reach up.
    private static OneShotBehavior WalkToPoi(string name, MemoryKey<GlobalPos> place) => NotBuilt(
        $"set_walk_target_from_block_memory:{name}",
        (VanillaMemories.CantReachWalkTargetSince, MemoryState.Registered),
        (VanillaMemories.WalkTarget, MemoryState.Absent),
        (place, MemoryState.Present));

    private static OneShotBehavior LocateHidingPlace(string name) => NotBuilt(
        $"locate_hiding_place:{name}",
        (VanillaMemories.WalkTarget, MemoryState.Absent),
        (VanillaMemories.Home, MemoryState.Registered),
        (VanillaMemories.HidingPlace, MemoryState.Registered),
        (VanillaMemories.Path, MemoryState.Registered),
        (VanillaMemories.LookTarget, MemoryState.Registered),
        (VanillaMemories.BreedTarget, MemoryState.Registered),
        (VanillaMemories.InteractionTarget, MemoryState.Registered));
}
