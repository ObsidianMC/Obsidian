using Obsidian.API.AI;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.WorldData;

namespace Obsidian.Entities.AI.Brain;

/// <summary>What a villager without a bed of its own does in its time to rest.</summary>
internal static class VillagerHomelessBehaviors
{
    // Vanilla's SetClosestHomeAsWalkTarget: how long after a search, up to its jitter's ticks more, the next one may
    // come, and how near a bed the villager stays where it is.
    private const int SearchInterval = 20;
    private const int SearchJitter = 20;
    private const int AtHomeDistance = 2;

    // Vanilla's GoToClosestVillage: its tries at a place nearer a village, and how far each looks.
    private const int VillageTries = 5;
    private const int VillageHorizontal = 15;
    private const int VillageVertical = 7;
    private const int InVillageDistance = 1;

    /// <summary>
    /// Vanilla's <c>SetClosestHomeAsWalkTarget</c>: walks to a bed it can reach, claimed or not, without claiming it.
    /// A search takes the turn even if it finds none. Its time draws from the level's random.
    /// </summary>
    public static OneShotBehavior WalkToClosestHome(float speed)
    {
        var beds = new ReachableBeds();
        var lastSearch = 0L;
        return new OneShotBehavior(
            "set_closest_home_as_walk_target",
            [(VanillaMemories.WalkTarget, MemoryState.Absent), (VanillaMemories.Home, MemoryState.Absent)],
            context =>
            {
                if (context.GameTime - lastSearch < SearchInterval)
                    return false;

                var feet = (Vector)context.Mob.Position.Floor();
                var pois = context.Level.Pois;
                var closest = pois.Closest(feet, ReachableBeds.Range, VillagerClaims.IsHome, _ => true);
                var isAway = closest is Poi bed
                    && (bed.Position - feet).MagnitudeSquared() > AtHomeDistance * AtHomeDistance;
                if (!isAway)
                    return false;

                lastSearch = context.GameTime + context.NextLevelInt(SearchJitter);
                if (beds.Find(context.Mob, pois, lastSearch) is Vector found)
                {
                    var target = new PositionTarget.Block(found);
                    context.Memories.Set(VanillaMemories.WalkTarget, new WalkTarget(target, speed, 1));
                }

                return true;
            });
    }

    /// <summary>
    /// Vanilla's <c>GoToClosestVillage</c>: outside a village, walks to a random place on land in a section nearer
    /// one, or else in one just as near. Its search draws from the mob's random.
    /// </summary>
    public static OneShotBehavior WalkToClosestVillage(float speed, int closeEnough) => new(
        "go_to_closest_village",
        [(VanillaMemories.WalkTarget, MemoryState.Absent)],
        context =>
        {
            var pois = context.Level.Pois;
            var distance = pois.SectionsToVillage((Vector)context.Mob.Position.Floor());
            if (context.Mob is not PathfinderMob mob || distance <= InVillageDistance)
                return false;

            if (FindPlaceNearerVillage(mob, pois, distance) is VectorD place)
            {
                var target = AnimalBehaviors.WalkToBlock(place, speed, closeEnough);
                context.Memories.Set(VanillaMemories.WalkTarget, target);
            }

            return true;
        });

    private static VectorD? FindPlaceNearerVillage(PathfinderMob mob, PoiIndex pois, int distance)
    {
        VectorD? asNear = null;
        for (var attempt = 0; attempt < VillageTries; attempt++)
        {
            var place = RandomPosition.Find(
                mob,
                VillageHorizontal,
                VillageVertical,
                land: true,
                position => -pois.SectionsToVillage(position));
            if (place is not VectorD found)
                continue;

            var foundDistance = pois.SectionsToVillage((Vector)found.Floor());
            if (foundDistance < distance)
                return found;

            if (foundDistance == distance)
                asNear = found;
        }

        return asNear;
    }
}

/// <summary>
/// Vanilla's <c>InsideBrownianWalk</c>: under a roof, steps to a random block around that has one too and can be stood
/// on, and none while the mob's body is inside something. It takes its turn even if it finds no such block.
/// </summary>
internal sealed class InsideBrownianWalkBehavior(float speed) : BrainBehavior("inside_brownian_walk")
{
    private const int FullSkyLight = 15;

    private static readonly (MemoryKey Key, MemoryState State)[] conditions =
    [
        (VanillaMemories.WalkTarget, MemoryState.Absent),
    ];

    /// <summary>What shuffles the blocks around, a random of its own as vanilla's is.</summary>
    internal IRandomSource Random { get; set; } = new LegacyRandomSource(System.Random.Shared.NextInt64());

    public override IEnumerable<MemoryKey> Memories => conditions.Select(condition => condition.Key);

    public override bool TryStart(in BrainContext context)
    {
        var mob = context.Mob;
        var feet = (Vector)mob.Position.Floor();
        if (!Satisfies(context.Memories, conditions) || SeesSky(mob, feet))
            return false;

        this.IsRunning = true;
        foreach (var cell in this.ShuffleCells(feet))
        {
            if (SeesSky(mob, cell) || !CanStandOn(mob, cell) || !HasRoom(mob))
                continue;

            var target = new PositionTarget.Block(cell);
            context.Memories.Set(VanillaMemories.WalkTarget, new WalkTarget(target, speed, 0));
            break;
        }

        return true;
    }

    public override void TickOrStop(in BrainContext context) => this.Stop(context);

    public override void Stop(in BrainContext context) => this.IsRunning = false;

    internal static bool SeesSky(Mob mob, Vector cell) => mob.Terrain.GetSkyLight(cell) >= FullSkyLight;

    internal static bool CanStandOn(Mob mob, Vector cell) =>
        mob.Terrain.GetBlock(cell)?.HasFullTopCollisionFace() == true;

    /// <summary>Whether the mob's body is clear of blocks where it is now.</summary>
    internal static bool HasRoom(Mob mob) => mob.Terrain.IsFree(mob.BoundingBox);

    // The mob's block and those around it, listed along x, then y, then z, and shuffled from the last one down.
    private List<Vector> ShuffleCells(Vector center)
    {
        var cells = new List<Vector>();
        for (var z = -1; z <= 1; z++)
        {
            for (var y = -1; y <= 1; y++)
            {
                for (var x = -1; x <= 1; x++)
                {
                    cells.Add(center + new Vector(x, y, z));
                }
            }
        }

        for (var left = cells.Count; left > 1; left--)
        {
            var other = this.Random.NextInt(left);
            (cells[left - 1], cells[other]) = (cells[other], cells[left - 1]);
        }

        return cells;
    }
}

/// <summary>
/// A search for a bed within 48 blocks that a mob can walk to, claimed or not. It tries up to four beds at once that
/// it hasn't tried lately, the first it finds rather than the closest.
/// </summary>
internal sealed class ReachableBeds
{
    /// <summary>How far away, in blocks, a bed may be.</summary>
    public const int Range = 48;

    // A search that comes to this many untried beds tries only those before.
    private const int BatchLimit = 5;

    // How long after a search a bed isn't tried again for.
    private const int RetryDelay = 40;

    // The beds tried, with the time each may be forgotten at.
    private readonly Dictionary<Vector, long> tried = [];

    /// <param name="time">The time the search counts as made at, which may be a few ticks ahead.</param>
    /// <returns>The bed the mob can walk to, or null if none was found.</returns>
    public Vector? Find(Mob mob, PoiIndex pois, long time)
    {
        var untried = 0;
        var beds = new List<Poi>();
        foreach (var bed in pois.InRange((Vector)mob.Position.Floor(), Range, VillagerClaims.IsHome))
        {
            if (this.tried.ContainsKey(bed.Position) || ++untried >= BatchLimit)
                continue;

            this.tried.Add(bed.Position, time + RetryDelay);
            beds.Add(bed);
        }

        if (PoiPaths.Find(mob, beds) is { ReachedTarget: true, Target: Vector target })
            return pois.Find(target) is null ? null : target;

        if (untried >= BatchLimit)
            return null;

        foreach (var (position, expiry) in this.tried)
        {
            if (expiry < time)
                this.tried.Remove(position);
        }

        return null;
    }
}
