using Obsidian.API.AI;

namespace Obsidian.Entities.AI;

public class Navigator : INavigator, IPathfinder
{
    private readonly PathfinderMob? mob;
    private PathFinder? pathFinder;
    private MobPath? path;
    private int nextNode;
    // Vanilla's PathNavigation bookkeeping: a tick counter, the last displacement check, and the time spent on the current node.
    private long navigationTick;
    private long stuckCheckTick;
    private VectorD stuckCheckPosition;
    private int nextNodeAtStart = -1;
    private long nodeStartTick;
    private double nodeExpectedTicks;
    private int reach = 1;
    private bool delayedRecompute;
    private long lastRecompute;
    private bool requested;
    private bool pathUsesVolume;
    private bool followEntity;
    private long followSearchTick;

    // The fewest navigation ticks between the legacy entity adapter's automatic searches, as its old 10-19 tick
    // delay bounded them; fixed so the adapter never draws from the mob's random.
    private const int FollowSearchInterval = 10;

    // A path a goal found this tick (see FindPath), kept until the navigator ticks.
    private PreparedPath? preparedPath;

    public float SpeedModifier { get; set; } = 1;
    public bool CanOpenDoors { get; set; }

    // Vanilla's canFloat: set by FloatGoal (and a few mobs' constructors); lets a ground path start from a water surface.
    internal bool CanFloat { get; set; }
    internal float RequiredPathLength { get; set; } = 16;
    internal float MaxVisitedNodesMultiplier { get; set; } = 1;
    internal MobPath? CurrentPath => path;
    internal int NextNodeIndex => nextNode;
    public bool ReachedTarget { get; private set; }

    public Navigator() { }

    internal Navigator(PathfinderMob mob) => this.mob = mob;

    public bool IsNavigating { get; set; }

    public bool IsPaused { get; set; }

    public TargetType TargetType { get; set; }

    public VectorD TargetLocation { get; set; }
    public IEntity? Target { get; set; }

    public void NavigateTo(VectorD to) => MoveTo(to);

    public void NavigateTo(IEntity to)
    {
        ArgumentNullException.ThrowIfNull(to);
        followSearchTick = navigationTick;
        // Recorded even when it can't search yet, such as in the air: Tick retries it (see FollowSearchInterval).
        MoveTo(to.Position, 1, keepPathOnFailure: false, to, followTarget: true);
    }

    internal bool MoveTo(IEntity to, int reach = 1)
    {
        ArgumentNullException.ThrowIfNull(to);
        return MoveTo(to.Position, reach, keepPathOnFailure: true, to);
    }

    internal bool MoveTo(VectorD to, int reach = 1) => MoveTo(to, reach, keepPathOnFailure: false);

    private bool MoveTo(VectorD to, int reach, bool keepPathOnFailure,
        IEntity? entity = null, bool followTarget = false)
    {
        if (!double.IsFinite(to.X) || !double.IsFinite(to.Y) || !double.IsFinite(to.Z))
            throw new ArgumentOutOfRangeException(nameof(to));
        if (mob is null)
            return false;

        var reuse = TargetLocation.Floor() == to.Floor() && this.reach == reach
            && path is not null && nextNode < path.Nodes.Count;
        var prepared = preparedPath;
        preparedPath = null;
        var usesVolume = VolumeMovement.UsesVolume(mob);
        var found = path;
        if (!reuse)
        {
            var canUsePrepared = prepared is not null && prepared.From == mob.Position
                && prepared.To.Floor() == to.Floor() && prepared.UsesVolume == usesVolume
                && prepared.Reach == reach && prepared.Tick == mob.AiTick;
            found = canUsePrepared ? prepared!.Path : Search(to, reach);
        }
        if (found is null && keepPathOnFailure)
            return false;

        // Publish the identity and destination together only after the entity request is accepted.
        TargetType = entity is null ? TargetType.Location : TargetType.Entity;
        Target = entity;
        TargetLocation = to;
        this.reach = reach;
        requested = true;
        followEntity = followTarget;
        if (reuse)
        {
            stuckCheckTick = navigationTick;
            stuckCheckPosition = mob.Position;
            return true;
        }
        SetPath(found, usesVolume);
        return IsNavigating;
    }

    private MobPath? Search(VectorD to, int reach)
    {
        if (!CanUpdatePath())
            return null;

        pathFinder ??= new PathFinder(mob!.PathBody);
        pathFinder.RequiredPathLength = RequiredPathLength;
        pathFinder.MaxVisitedNodesMultiplier = MaxVisitedNodesMultiplier;
        return pathFinder.FindPath(to, reach);
    }

    private void SetPath(MobPath? found, bool usesVolume)
    {
        if (path is null || found is null || !path.Nodes.SequenceEqual(found.Nodes))
        {
            path = found;
            nextNode = 0;
        }
        pathUsesVolume = usesVolume;
        ReachedTarget = path?.ReachedTarget == true;
        IsNavigating = path is not null && nextNode < path.Nodes.Count;
        stuckCheckTick = navigationTick;
        stuckCheckPosition = mob!.Position;
        nextNodeAtStart = -1;
    }

    internal bool ShouldRecomputePath(Vector position)
    {
        if (delayedRecompute || path is null || nextNode >= path.Nodes.Count || mob is null)
            return false;

        // PathNavigation.shouldRecomputePath measures from the changed block's center to the midpoint
        // between the mob and the last node's integer position, using the remaining node count as radius.
        var middle = (path.Nodes[^1].Floor() + mob.Position) / 2;
        var center = (VectorD)position + new VectorD(0.5, 0.5, 0.5);
        var remaining = path.Nodes.Count - nextNode;
        return (center - middle).MagnitudeSquared() < remaining * remaining;
    }

    internal void RecomputePath()
    {
        if (mob is null || !requested)
            return;

        var now = mob.Level.LevelData.GameTime;
        if (now - lastRecompute <= 20 || !CanUpdatePath())
        {
            delayedRecompute = true;
            return;
        }

        path = null;
        SetPath(Search(TargetLocation, reach), VolumeMovement.UsesVolume(mob));
        lastRecompute = now;
        delayedRecompute = false;
    }

    private bool CanUpdatePath() => mob is not null && (VolumeMovement.UsesVolume(mob) || mob.InWater || mob.InLava
        || mob.MovementFlags.HasFlag(MovementFlags.OnGround) || mob.Vehicle is not null);

    public void Stop()
    {
        followEntity = false;
        IsNavigating = false;
        path = null;
    }

    // Lifecycle boundaries discard the destination as well as movement; ordinary goal stops retain it.
    internal void Reset()
    {
        ClearRequest();
        mob?.MoveControl.Stop();
    }

    // Plugin eviction must not reach a custom MoveControl.Stop override.
    internal void ClearForUnload()
    {
        ClearRequest();
        mob?.MoveControl.ClearForUnload();
    }

    private void ClearRequest()
    {
        Target = null;
        TargetLocation = default;
        reach = 1;
        delayedRecompute = false;
        requested = false;
        preparedPath = null;
        lastRecompute = 0;
        ReachedTarget = false;
        nextNode = 0;
        Stop();
    }

    /// <summary>
    /// Computes a path without changing navigation: unlike a goal's path, it is not kept for this tick's movement.
    /// </summary>
    public NavigationPath? FindPath(VectorD to)
    {
        if (!double.IsFinite(to.X) || !double.IsFinite(to.Y) || !double.IsFinite(to.Z))
            throw new ArgumentOutOfRangeException(nameof(to));
        if (mob == null)
            throw new InvalidOperationException("This navigator is not attached to a mob, so it cannot compute paths.");

        return Search(to, 1) is { } found ? new NavigationPath(found.Nodes, found.ReachedTarget) : null;
    }

    /// <summary>
    /// Finds a path from the mob to <paramref name="to"/> for a goal deciding whether it can start, like vanilla's
    /// <c>createPath</c> in <c>canUse</c>. If the goal starts navigating there, this tick's navigation uses the path rather
    /// than finding it again.
    /// </summary>
    /// <returns>Whether the navigator could look: false for one that isn't a mob's.</returns>
    internal bool TryFindPath(VectorD to, out MobPath? found, int reach = 1)
    {
        found = null;
        if (mob is null)
            return false;

        found = Search(to, reach);
        preparedPath = new PreparedPath(found, mob.Position, to, VolumeMovement.UsesVolume(mob), reach, mob.AiTick);
        return true;
    }

    internal void Tick()
    {
        navigationTick++;
        preparedPath = null;
        if (mob is null || IsPaused)
        {
            if (mob is not null && IsPaused)
                mob.MoveControl.Stop();
            return;
        }
        // Only the legacy public adapter follows a live entity; goals use vanilla snapshot requests.
        if (followEntity && Target is IEntity target)
        {
            if (target.Level != mob.Level || target.Health <= 0)
            {
                Reset();
                return;
            }
            // Moving within the target cell reuses an unfinished path, as MoveTo does; anything else searches, at
            // most once per FollowSearchInterval.
            var searches = path is null || nextNode >= path.Nodes.Count
                || target.Position.Floor() != TargetLocation.Floor();
            if ((target.Position != TargetLocation || path is null)
                && (!searches || navigationTick - followSearchTick >= FollowSearchInterval))
            {
                if (searches)
                    followSearchTick = navigationTick;
                MoveTo(target.Position, reach, keepPathOnFailure: true, target, followTarget: true);
            }
        }
        if (delayedRecompute)
            RecomputePath();
        if (!requested)
            return;

        var usesVolume = VolumeMovement.UsesVolume(mob);
        if (path is not null && pathUsesVolume != usesVolume)
            SetPath(Search(TargetLocation, reach), usesVolume);

        if (path == null)
        {
            IsNavigating = false;
            return;
        }

        // followThePath advances at most one node each tick, with a width-dependent horizontal tolerance.
        var tolerance = mob.Dimension.Width > 0.75f ? mob.Dimension.Width / 2 : 0.75f - mob.Dimension.Width / 2;
        var canUpdate = CanUpdatePath();
        if (nextNode < path.Nodes.Count)
        {
            var difference = path.Nodes[nextNode] - mob.Position;
            var close = Math.Abs(difference.X) < tolerance && Math.Abs(difference.Z) < tolerance
                && Math.Abs(difference.Y) < 1;
            if (canUpdate && (close || CanSkipCorner()))
            {
                nextNode++;
            }
            else if (!canUpdate && mob.Position.Y > path.Nodes[nextNode].Y
                && mob.Position.Floor().X == path.Nodes[nextNode].Floor().X
                && mob.Position.Floor().Z == path.Nodes[nextNode].Floor().Z)
            {
                nextNode++;
            }
        }

        if (nextNode >= path.Nodes.Count)
        {
            IsNavigating = false;
            return;
        }

        // Vanilla's stuck checks: every 100 ticks the mob must have moved a speed-scaled distance, and it must not spend
        // more than three times the expected travel time on one node.
        var speed = mob.GetAttributeValue("minecraft:generic.movement_speed");
        if (navigationTick - stuckCheckTick > 100)
        {
            var factor = speed >= 1 ? speed : speed * speed;
            var required = factor * 25;
            if ((mob.Position - stuckCheckPosition).MagnitudeSquared() < required * required)
            {
                Stop();
                return;
            }
            stuckCheckTick = navigationTick;
            stuckCheckPosition = mob.Position;
        }

        if (nextNode != nextNodeAtStart)
        {
            nextNodeAtStart = nextNode;
            nodeStartTick = navigationTick;
            nodeExpectedTicks = speed > 0 ? (path.Nodes[nextNode] - mob.Position).Magnitude / speed * 20 : 0;
        }
        if (nodeExpectedTicks > 0 && navigationTick - nodeStartTick > nodeExpectedTicks * 3)
        {
            Stop();
            return;
        }

        IsNavigating = true;
        mob.MoveControl.MoveTo(path.Nodes[nextNode], SpeedModifier);
    }

    private bool CanSkipCorner()
    {
        if (mob is null || path is null || nextNode + 1 >= path.Nodes.Count)
            return false;

        var current = path.Nodes[nextNode];
        var type = PathTypeClassifier.ForNode(mob.PathBody, (Vector)current.Floor());
        if (type is PathType.FIRE_IN_NEIGHBOR or PathType.DAMAGING_IN_NEIGHBOR or PathType.WALKABLE_DOOR)
            return false;

        var toCurrent = current - mob.Position;
        var distance = toCurrent.MagnitudeSquared();
        if (distance >= 4)
            return false;

        var toNext = path.Nodes[nextNode + 1] - mob.Position;
        if (toNext.MagnitudeSquared() >= distance && distance >= 0.5)
            return false;

        // Only the sign of the dot product matters; normalizing the vectors cannot change it.
        return toCurrent.X * toNext.X + toCurrent.Y * toNext.Y + toCurrent.Z * toNext.Z < 0;
    }

    private sealed record PreparedPath(
        MobPath? Path, VectorD From, VectorD To, bool UsesVolume, int Reach, long Tick);
}
