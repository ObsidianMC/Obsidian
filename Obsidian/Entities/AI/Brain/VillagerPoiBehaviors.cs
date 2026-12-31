using Obsidian.API.AI;
using Obsidian.WorldData;

namespace Obsidian.Entities.AI.Brain;

/// <summary>
/// What a villager does with the points of interest it claims, or is about to: finding, checking, walking to, handing
/// on and giving up its bed, workstation and meeting point. Only the searches draw, except where a member says so.
/// </summary>
internal static class VillagerPoiBehaviors
{
    private const byte HappyEvent = 14;
    private const string SleepableBeds = "minecraft:villagers_can_sleep_on_bed";

    // A villager only checks a place it's nearer to than this, and takes a workstation's profession within this.
    private const double ValidationDistance = 16;
    private const double PromotionDistance = 2;

    // Vanilla's VillageBoundRandomStroll: how far it strolls, and how many sections around it looks for a village in.
    private const int StrollHorizontal = 10;
    private const int StrollVertical = 7;
    private const int VillageSearchSections = 2;
    private const int VillageDistance = 1;

    // Vanilla's SetWalkTargetFromBlockMemory: the steps it takes towards a far place, and its tries at one.
    private const int StepHorizontal = 15;
    private const int StepVertical = 7;
    private const int MaxStepTries = 1000;

    private const float QuarterTurn = (float)(Math.PI / 2);

    /// <summary>
    /// The search for a workstation of the profession, or for any without one. A place found is only a potential job
    /// site, until the villager gets there.
    /// </summary>
    public static AcquirePoiBehavior AcquireJobSite(int profession) => new(
        "acquire_poi:potential_job_site",
        [(VanillaMemories.JobSite, MemoryState.Absent), (VanillaMemories.PotentialJobSite, MemoryState.Absent)],
        VanillaMemories.PotentialJobSite,
        type => VillagerClaims.IsWantedJob(profession, type),
        adultsOnly: true);

    /// <summary>The search for a bed, which babies make too. A bed someone lies in won't do.</summary>
    public static AcquirePoiBehavior AcquireHome() => new(
        "acquire_poi:home",
        [(VanillaMemories.Home, MemoryState.Absent)],
        VanillaMemories.Home,
        VillagerClaims.IsHome,
        adultsOnly: false,
        HappyEvent,
        (level, position) => level.BlockUpdates.GetBlock(position) is IBlock block && IsBed(block) && !IsOccupied(block));

    /// <summary>The search for a bell to meet at.</summary>
    public static AcquirePoiBehavior AcquireMeetingPoint() => new(
        "acquire_poi:meeting_point",
        [(VanillaMemories.MeetingPoint, MemoryState.Absent)],
        VanillaMemories.MeetingPoint,
        VillagerClaims.IsMeetingPoint,
        adultsOnly: true,
        HappyEvent);

    /// <summary>
    /// Vanilla's <c>ValidateNearbyPoi</c>: near the remembered place, forgets it once it's gone or, for a bed, someone
    /// else lies in it. A bed's ticket is given back then, unless a villager lies there, whose it is taken to be.
    /// </summary>
    public static OneShotBehavior Validate(string name, MemoryKey<GlobalPos> claim, Func<PoiType, bool> types) => new(
        $"validate_nearby_poi:{name}",
        [(claim, MemoryState.Present)],
        context =>
        {
            context.Memories.TryGet(claim, out var place);
            var level = context.Level;
            var position = place!.Pos;
            if (place.Dimension != level.DimensionName || !IsNear(context.Mob, position, ValidationDistance))
                return false;

            if (!level.Pois.Exists(position, types))
            {
                context.Memories.Erase(claim);
                return true;
            }

            var isTaken = level.BlockUpdates.GetBlock(position) is IBlock block
                && IsBed(block)
                && IsOccupied(block)
                && context.Mob.Pose != Pose.Sleeping;
            if (isTaken)
            {
                context.Memories.Erase(claim);
                if (!IsVillagerAsleepAt(level, position))
                    level.Pois.Release(position);
            }

            return true;
        });

    /// <summary>
    /// Vanilla's <c>PoiCompetitorScan</c>: of the villagers nearby that remember the same workstation, the most
    /// experienced keeps it, and the later one of two that are equal. The others forget it. The ticket stays taken.
    /// </summary>
    public static OneShotBehavior CompeteForJobSite() => new(
        "poi_competitor_scan",
        [(VanillaMemories.JobSite, MemoryState.Present), (VanillaMemories.Mobs, MemoryState.Present)],
        context =>
        {
            context.Memories.TryGet(VanillaMemories.JobSite, out var place);
            if (context.Mob is not Villager keeper || context.Level.Pois.Find(place!.Pos) is not Poi poi)
                return true;

            foreach (var other in OtherVillagers(context))
            {
                var isCompetitor = other.MemoryStore.TryGet(VanillaMemories.JobSite, out var theirs)
                    && theirs.Dimension == place.Dimension
                    && theirs.Pos == place.Pos
                    && VillagerClaims.IsHeldJob(other.VillagerProfession, poi.Type);
                if (!isCompetitor)
                    continue;

                var loser = keeper.VillagerXp > other.VillagerXp ? other : keeper;
                if (ReferenceEquals(loser, keeper))
                    keeper = other;

                loser.MemoryStore.Erase(VanillaMemories.JobSite);
            }

            return true;
        });

    /// <summary>
    /// Vanilla's <c>YieldJobSite</c>: a villager without a profession leaves the workstation it's after to the first
    /// one nearby whose profession needs it and who can get there, or who already works there. The ticket goes along.
    /// </summary>
    public static OneShotBehavior YieldJobSite(float speed) => new(
        "yield_job_site",
        [
            (VanillaMemories.PotentialJobSite, MemoryState.Present),
            (VanillaMemories.JobSite, MemoryState.Absent),
            (VanillaMemories.Mobs, MemoryState.Present),
            (VanillaMemories.WalkTarget, MemoryState.Registered),
            (VanillaMemories.LookTarget, MemoryState.Registered),
        ],
        context =>
        {
            if (context.Mob is not Villager { IsBaby: false, VillagerProfession: 0 })
                return false;

            // The place is looked up here even if it's another dimension's, as vanilla does.
            context.Memories.TryGet(VanillaMemories.PotentialJobSite, out var place);
            var position = place!.Pos;
            if (context.Level.Pois.Find(position) is not Poi poi)
                return true;

            var taker = OtherVillagers(context).FirstOrDefault(other => WantsJobSite(other, poi));
            if (taker is null)
                return true;

            context.Memories.Erase(VanillaMemories.WalkTarget);
            context.Memories.Erase(VanillaMemories.LookTarget);
            context.Memories.Erase(VanillaMemories.PotentialJobSite);
            if (taker.MemoryStore.Has(VanillaMemories.JobSite))
                return true;

            WalkAndLookAt(taker.MemoryStore, position, speed);
            taker.MemoryStore.Set(
                VanillaMemories.PotentialJobSite,
                new GlobalPos { Dimension = context.Level.DimensionName, Pos = position });
            return true;
        });

    /// <summary>
    /// Vanilla's <c>AssignProfessionFromJobSite</c>: at the workstation it was after, a villager makes it its job site,
    /// and takes its profession if it had none, which has its brain built again.
    /// </summary>
    public static OneShotBehavior TakeJobSite() => new(
        "assign_profession_from_job_site",
        [
            (VanillaMemories.PotentialJobSite, MemoryState.Present),
            (VanillaMemories.JobSite, MemoryState.Registered),
        ],
        context =>
        {
            context.Memories.TryGet(VanillaMemories.PotentialJobSite, out var place);
            if (context.Mob is not Villager villager || !IsNear(villager, place!.Pos, PromotionDistance))
                return false;

            context.Memories.Erase(VanillaMemories.PotentialJobSite);
            context.Memories.Set(VanillaMemories.JobSite, place);
            villager.SendEntityEvent(HappyEvent);
            if (villager.VillagerProfession != 0)
                return true;

            var pois = VillagerClaims.PoisOf(context.Level, place.Dimension);
            if (pois?.Find(place.Pos) is Poi poi && VillagerClaims.ProfessionOf(poi.Type) is int profession)
                villager.ChangeProfession(profession);

            return true;
        });

    /// <summary>
    /// Vanilla's <c>ResetProfession</c>: a villager that lost its workstation before it ever traded loses its
    /// profession too, which has its brain built again. One whose job site from an older save still waits for its chunk
    /// keeps it meanwhile.
    /// </summary>
    public static OneShotBehavior ResetProfession() => new(
        "reset_profession",
        [(VanillaMemories.JobSite, MemoryState.Absent)],
        context =>
        {
            var isBeginner = context.Mob is Villager
            {
                VillagerProfession: not (0 or Villager.Nitwit),
                VillagerXp: 0,
                VillagerLevel: <= 1,
                AwaitsOldJobClaim: false,
            };
            if (!isBeginner)
                return false;

            ((Villager)context.Mob).ChangeProfession(0);
            return true;
        });

    /// <summary>
    /// Vanilla's <c>SetWalkTargetFromBlockMemory</c>: walks to the remembered place, in steps while it's far. One it
    /// hasn't been able to reach for too long, or in another dimension, is given up with its ticket. A step draws from
    /// the villager's random.
    /// </summary>
    /// <param name="name">The memory's name, for the control's.</param>
    /// <param name="claim">The memory of the place.</param>
    /// <param name="closeEnough">How near, in blocks along the axes, the villager needn't walk any more.</param>
    /// <param name="farthestWalk">How far, in blocks along the axes, it walks at once.</param>
    /// <param name="maxBlockedTicks">How long it keeps a place it can't reach.</param>
    public static OneShotBehavior WalkTo(
        string name,
        MemoryKey<GlobalPos> claim,
        float speed,
        int closeEnough,
        int farthestWalk,
        int maxBlockedTicks) => new(
        $"set_walk_target_from_block_memory:{name}",
        [
            (VanillaMemories.CantReachWalkTargetSince, MemoryState.Registered),
            (VanillaMemories.WalkTarget, MemoryState.Absent),
            (claim, MemoryState.Present),
        ],
        context =>
        {
            if (context.Mob is not Villager villager)
                return false;

            var memories = context.Memories;
            memories.TryGet(claim, out var place);
            var isBlocked = memories.TryGet(VanillaMemories.CantReachWalkTargetSince, out var since)
                && context.GameTime - since > maxBlockedTicks;
            if (place!.Dimension != context.Level.DimensionName || isBlocked)
            {
                GiveUp();
                return true;
            }

            var distance = BlocksBetween(villager, place.Pos);
            if (distance > farthestWalk)
            {
                if (StepTowards(villager, place.Pos, farthestWalk) is VectorD step)
                    memories.Set(VanillaMemories.WalkTarget, AnimalBehaviors.WalkToBlock(step, speed, closeEnough));
                else
                    GiveUp();
            }
            else if (distance > closeEnough)
            {
                var target = new PositionTarget.Block(place.Pos);
                memories.Set(VanillaMemories.WalkTarget, new WalkTarget(target, speed, closeEnough));
            }

            return true;

            void GiveUp()
            {
                villager.ReleaseClaim(claim);
                memories.Erase(claim);
                memories.Set(VanillaMemories.CantReachWalkTargetSince, context.GameTime);
            }
        });

    /// <summary>
    /// Vanilla's <c>VillageBoundRandomStroll</c>: strolls on land in a village, and outside one towards the nearest
    /// section around that's closer to a village, if there is one. Its search draws from the mob's random.
    /// </summary>
    public static OneShotBehavior StrollNearVillage(float speed) => new(
        "village_bound_random_stroll",
        [(VanillaMemories.WalkTarget, MemoryState.Absent)],
        context =>
        {
            if (context.Mob is not PathfinderMob mob)
                return false;

            var feet = (Vector)mob.Position.Floor();
            var closer = FindSectionNearerVillage(context.Level.Pois, feet);
            var position = closer is VectorD towards
                ? RandomPosition.FindTowards(mob, StrollHorizontal, StrollVertical, towards, QuarterTurn)
                : RandomPosition.Find(mob, StrollHorizontal, StrollVertical, land: true);
            context.Memories.Set(
                VanillaMemories.WalkTarget,
                position is VectorD point ? AnimalBehaviors.WalkToBlock(point, speed, 0) : null);
            return true;
        });

    /// <summary>Has a mob look at a block and walk to within one block of it.</summary>
    public static void WalkAndLookAt(MobMemories memories, Vector position, float speed)
    {
        var target = new PositionTarget.Block(position);
        memories.Set(VanillaMemories.LookTarget, target);
        memories.Set(VanillaMemories.WalkTarget, new WalkTarget(target, speed, 1));
    }

    // The bottom centre of the section with the least distance to a village among those around that have less than the
    // mob's own, or null in a village and where there's none. The first found wins a tie: vanilla goes along x, then
    // y, then z.
    private static VectorD? FindSectionNearerVillage(PoiIndex pois, Vector feet)
    {
        var least = pois.SectionsToVillage(feet);
        if (least <= VillageDistance)
            return null;

        Vector? nearest = null;
        for (var z = -VillageSearchSections; z <= VillageSearchSections; z++)
        {
            for (var y = -VillageSearchSections; y <= VillageSearchSections; y++)
            {
                for (var x = -VillageSearchSections; x <= VillageSearchSections; x++)
                {
                    var inSection = feet + new Vector(x, y, z) * 16;
                    var distance = pois.SectionsToVillage(inSection);
                    if (distance >= least)
                        continue;

                    least = distance;
                    nearest = inSection;
                }
            }
        }

        if (nearest is not Vector found)
            return null;

        return new VectorD((found.X & ~15) + 8.5, (found.Y & ~15) + 8, (found.Z & ~15) + 8.5);
    }

    // A random position towards a far place that's near enough to walk to, or null when none turned up. Vanilla gives
    // up on its last try even if that one would do.
    private static VectorD? StepTowards(Villager villager, Vector place, int farthestWalk)
    {
        var towards = new VectorD(place.X + 0.5, place.Y, place.Z + 0.5);
        for (var attempt = 1; attempt <= MaxStepTries; attempt++)
        {
            var step = RandomPosition.FindTowards(villager, StepHorizontal, StepVertical, towards, QuarterTurn);
            var isUsable = step is VectorD found && BlocksBetween(villager, (Vector)found.Floor()) <= farthestWalk;
            if (isUsable && attempt < MaxStepTries)
                return step;
        }

        return null;
    }

    private static bool WantsJobSite(Villager villager, Poi poi)
    {
        var memories = villager.MemoryStore;
        if (memories.Has(VanillaMemories.PotentialJobSite)
            || !VillagerClaims.IsHeldJob(villager.VillagerProfession, poi.Type))
        {
            return false;
        }

        if (memories.TryGet(VanillaMemories.JobSite, out var jobSite))
            return jobSite.Pos == poi.Position;

        return villager.NavigationBackend.ProbePath(poi.Position, poi.Type.ValidRange) is { ReachedTarget: true };
    }

    // The living villagers of the last scan, seen or not, in its order.
    private static IEnumerable<Villager> OtherVillagers(BrainContext context)
    {
        context.Memories.TryGet(VanillaMemories.Mobs, out var nearby);
        return nearby!
            .OfType<Villager>()
            .Where(other => !ReferenceEquals(other, context.Mob) && other.Alive && !other.IsRemoved);
    }

    internal static bool IsNear(Mob mob, Vector position, double distance) =>
        ((VectorD)position + 0.5 - mob.Position).MagnitudeSquared() < distance * distance;

    private static int BlocksBetween(Mob mob, Vector position)
    {
        var offset = position - (Vector)mob.Position.Floor();
        return Math.Abs(offset.X) + Math.Abs(offset.Y) + Math.Abs(offset.Z);
    }

    internal static bool IsBed(IBlock block) => TagsRegistry.Contains("block", SleepableBeds, block.RegistryId);

    internal static bool IsOccupied(IBlock block) => block.GetProperty("occupied") == "true";

    private static bool IsVillagerAsleepAt(AbstractLevel level, Vector position) => level
        .EntitiesIn((VectorD)position, (VectorD)position + 1)
        .Any(entity => entity is Villager { Pose: Pose.Sleeping });
}

/// <summary>
/// Vanilla's <c>GoToPotentialJobSite</c>: keeps walking to the workstation the villager is after, for up to 1200 ticks,
/// while it idles, works or plays. A place still remembered when it stops is given up with its ticket. Its fixed run
/// time takes a draw from the level's random.
/// </summary>
internal sealed class GoToPotentialJobSiteBehavior(float speed) : TimedBehavior(
    "go_to_potential_job_site",
    [(VanillaMemories.PotentialJobSite, MemoryState.Present)],
    MaxTicks,
    MaxTicks)
{
    private const int MaxTicks = 1200;

    protected override bool CanStart(in BrainContext context)
    {
        var activity = context.Mob.Brain!.Activity;
        return activity is null
            || activity == BrainActivity.Idle
            || activity == VillagerAi.Work
            || activity == VillagerAi.Play;
    }

    protected override bool CanContinue(in BrainContext context) =>
        context.Memories.Has(VanillaMemories.PotentialJobSite);

    protected override void Tick(in BrainContext context)
    {
        context.Memories.TryGet(VanillaMemories.PotentialJobSite, out var place);
        VillagerPoiBehaviors.WalkAndLookAt(context.Memories, place!.Pos, speed);
    }

    protected override void Finish(in BrainContext context)
    {
        if (context.Memories.TryGet(VanillaMemories.PotentialJobSite, out var place))
            VillagerClaims.PoisOf(context.Level, place.Dimension)?.Release(place.Pos);

        context.Memories.Erase(VanillaMemories.PotentialJobSite);
    }
}
