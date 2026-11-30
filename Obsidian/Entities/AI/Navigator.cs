using Obsidian.API.AI;
using Obsidian.API.World;
using System.Threading;

namespace Obsidian.Entities.AI;

#pragma warning disable CS0618 // Implements the legacy navigator and path-search adapters.
public partial class Navigator : INavigator, IPathfinder, IMobNavigation
#pragma warning restore CS0618
{
    private readonly Mob owner;
    private readonly PathfinderMob? mob;
    private PathFinder? pathFinder;
    private int searching;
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
    private long requestVersion;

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

    internal Navigator(Mob owner)
    {
        this.owner = owner;
        mob = owner as PathfinderMob;
        Rules = new NavigationRules(this);
    }

    public bool IsNavigating { get; private set; }

    public NavigationStatus Status { get; private set; }

    public NavigationPath? Path
    {
        get
        {
            lock (completionGate)
                return Snapshot(path, nextNode);
        }
    }

    public PathRules Rules { get; }

    internal int? MaximumFallOverride { get; private set; }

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
        return MoveTo(to.Position, reach, keepPathOnFailure: true, entity: to);
    }

    internal bool MoveTo(VectorD to, int reach = 1) => MoveTo(to, reach, keepPathOnFailure: false);

    private bool MoveTo(
        VectorD to,
        int reach,
        bool keepPathOnFailure,
        IEntity? entity = null,
        float? speed = null,
        bool followTarget = false,
        long? expectedRequestVersion = null)
    {
        var request = PrepareMove(to, reach);
        bool result;
        lock (completionGate)
        {
            // A failed keep-path search replaces nothing. An automatic follow search may also have been
            // superseded by an explicit request or stop while plugin path-cost code ran outside this lock.
            if (!ReferenceEquals(request.Level, owner.Level)
                || request.Path is null && keepPathOnFailure
                || expectedRequestVersion is long expected && expected != requestVersion)
            {
                return false;
            }

            CancelMoveLocked();
            result = ApplyMove(request, to, reach, keepPathOnFailure, entity, speed, followTarget);
        }

        CompleteTick();
        return result;
    }

    private PathRequest PrepareMove(VectorD to, int reach)
    {
        if (!double.IsFinite(to.X) || !double.IsFinite(to.Y) || !double.IsFinite(to.Z))
            throw new ArgumentOutOfRangeException(nameof(to));
        ArgumentOutOfRangeException.ThrowIfNegative(reach);
        var level = owner.Level;
        if (mob is null)
            return new PathRequest(null, false, level);

        PreparedPath? prepared;
        lock (completionGate)
        {
            if (TargetLocation.Floor() == to.Floor() && this.reach == reach
                && path is not null && nextNode < path.Nodes.Count)
            {
                return new PathRequest(path, pathUsesVolume, level);
            }

            prepared = preparedPath;
            preparedPath = null;
        }

        // Searching may call an overridden path cost. Never call plugin code under completionGate.
        var usesVolume = VolumeMovement.UsesVolume(mob);
        var found = prepared is not null && prepared.From == mob.Position && prepared.To.Floor() == to.Floor()
            && prepared.UsesVolume == usesVolume && prepared.Reach == reach && prepared.Tick == mob.AiTick
            ? prepared.Path : Search(to, reach);
        return new PathRequest(found, usesVolume, level);
    }

    // Applying a request and attaching its completion are one transition. A concurrent Stop or start sees
    // either the previous request or the fully registered new one, never movement without its completion.
    private bool ApplyMove(
        PathRequest request,
        VectorD to,
        int reach,
        bool keepPathOnFailure,
        IEntity? entity = null,
        float? speed = null,
        bool followTarget = false)
    {
        if (request.Path is null && keepPathOnFailure)
            return false;

        requestVersion++;
        if (speed is float modifier)
            SpeedModifier = modifier;
        if (mob is null)
        {
            Status = NavigationStatus.NoPath;
            return false;
        }

        var reuse = TargetLocation.Floor() == to.Floor() && this.reach == reach
            && path is not null && nextNode < path.Nodes.Count;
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
            Status = NavigationStatus.Moving;
            return true;
        }
        SetPath(request.Path, request.UsesVolume);
        return IsNavigating;
    }

    private readonly record struct PathRequest(MobPath? Path, bool UsesVolume, ILevel Level);

    private MobPath? Search(VectorD to, int reach)
    {
        if (!CanUpdatePath())
            return null;

        var retained = Interlocked.CompareExchange(ref searching, 1, 0) == 0;
        var finder = retained ? pathFinder ??= new PathFinder(mob!.PathBody) : new PathFinder(mob!.PathBody);
        try
        {
            finder.RequiredPathLength = RequiredPathLength;
            finder.MaxVisitedNodesMultiplier = MaxVisitedNodesMultiplier;
            return finder.FindPath(to, reach);
        }
        finally
        {
            if (retained)
                Volatile.Write(ref searching, 0);
        }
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
        UpdateStatus();
    }

    internal bool ShouldRecomputePath(Vector position)
    {
        lock (completionGate)
        {
            if (delayedRecompute || path is null || nextNode >= path.Nodes.Count || mob is null)
                return false;

            // Compare the changed block with the remaining path, as PathNavigation.shouldRecomputePath does.
            var middle = (path.Nodes[^1].Floor() + mob.Position) / 2;
            var center = (VectorD)position + new VectorD(0.5, 0.5, 0.5);
            var remaining = path.Nodes.Count - nextNode;
            return (center - middle).MagnitudeSquared() < remaining * remaining;
        }
    }

    internal void RecomputePath()
    {
        if (mob is null)
            return;

        var level = mob.Level;
        var now = level.LevelData.GameTime;
        var canUpdate = CanUpdatePath();
        long version;
        VectorD destination;
        int targetReach;
        lock (completionGate)
        {
            if (!requested || !ReferenceEquals(level, mob.Level))
                return;
            if (now - lastRecompute <= 20 || !canUpdate)
            {
                delayedRecompute = true;
                return;
            }

            version = requestVersion;
            destination = TargetLocation;
            targetReach = reach;
        }

        var usesVolume = VolumeMovement.UsesVolume(mob);
        var found = Search(destination, targetReach);
        lock (completionGate)
        {
            if (version != requestVersion || !ReferenceEquals(level, mob.Level))
                return;

            path = null;
            SetPath(found, usesVolume);
            lastRecompute = now;
            delayedRecompute = false;
        }
    }

    private bool CanUpdatePath() => mob is not null && (VolumeMovement.UsesVolume(mob) || mob.InWater || mob.InLava
        || mob.MovementFlags.HasFlag(MovementFlags.OnGround) || mob.Vehicle is not null);

    public void Stop()
    {
        lock (completionGate)
            StopLocked();

        CompleteTick();
    }

    private void StopLocked()
    {
        // Unlike an ordinary Stop, a cancelled or unloaded move must not come back through a deferred recompute,
        // including when a Stop applies its cancellation before the tick does.
        if (tokenCancelled != 0)
            delayedRecompute = false;
        requestVersion++;
        followEntity = false;
        IsNavigating = false;
        path = null;
        Status = NavigationStatus.Idle;
        CancelMoveLocked();
    }

    private void StopStuckLocked()
    {
        requestVersion++;
        followEntity = false;
        IsNavigating = false;
        path = null;
        Status = NavigationStatus.Stuck;
        FinishMoveLocked(NavigationStatus.Stuck);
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
        lock (completionGate)
            ClearRequestLocked();

        CompleteTick();
    }

    private void ClearRequestLocked()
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
        StopLocked();
    }

    /// <summary>
    /// Computes a path without changing navigation: unlike a goal's path, it is not kept for this tick's movement.
    /// </summary>
    public NavigationPath? FindPath(VectorD to) => FindPath(to, 1);

    public NavigationPath? FindPath(VectorD to, int reach)
    {
        if (!double.IsFinite(to.X) || !double.IsFinite(to.Y) || !double.IsFinite(to.Z))
            throw new ArgumentOutOfRangeException(nameof(to));
        ArgumentOutOfRangeException.ThrowIfNegative(reach);
        return Snapshot(Search(to, reach), 0);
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
        lock (completionGate)
        {
            ticking = true;
            navigationTick++;
            preparedPath = null;
            if (tokenCancelled != 0)
                StopLocked();
        }

        try
        {
            var processed = TickNavigation();
            lock (completionGate)
            {
                // A callback can accept another move while this tick is inspecting the previous route.
                if (processed != requestVersion)
                    return;
                if (Status != NavigationStatus.Idle && Status != NavigationStatus.Stuck)
                    UpdateStatus();
                if (Status is NavigationStatus.Reached or NavigationStatus.Partial or NavigationStatus.NoPath)
                    FinishMoveLocked(Status);
            }
        }
        finally
        {
            lock (completionGate)
                ticking = false;
        }
    }

    private long? TickNavigation()
    {
        long version;
        IEntity? target;
        VectorD destination;
        int targetReach;
        bool needsSearch;
        lock (completionGate)
        {
            version = requestVersion;
            target = followEntity ? Target : null;
            destination = TargetLocation;
            targetReach = reach;
            needsSearch = path is null || nextNode >= path.Nodes.Count;
        }

        if (mob is null || IsPaused)
        {
            if (mob is not null && IsPaused)
                mob.MoveControl.Stop();
            return version;
        }

        // Only the legacy public adapter follows a live entity; goals use vanilla snapshot requests.
        if (target is not null)
        {
            if (target.Level != mob.Level || target.Health <= 0)
            {
                lock (completionGate)
                {
                    if (version != requestVersion)
                        return null;
                    ClearRequestLocked();
                }
                mob.MoveControl.Stop();
                return null;
            }

            var position = target.Position;
            needsSearch |= position.Floor() != destination.Floor();
            bool follow;
            lock (completionGate)
            {
                follow = version == requestVersion && (position != destination || path is null)
                    && (!needsSearch || navigationTick - followSearchTick >= FollowSearchInterval);
                if (follow && needsSearch)
                    followSearchTick = navigationTick;
            }
            if (follow)
            {
                MoveTo(position, targetReach, keepPathOnFailure: true, target,
                    followTarget: true, expectedRequestVersion: version);
            }
        }

        bool recompute;
        lock (completionGate)
            recompute = delayedRecompute;
        if (recompute)
            RecomputePath();

        MobPath? current;
        int node;
        bool routeUsesVolume;
        lock (completionGate)
        {
            version = requestVersion;
            if (!requested)
                return version;
            current = path;
            node = nextNode;
            routeUsesVolume = pathUsesVolume;
            destination = TargetLocation;
            targetReach = reach;
        }

        var usesVolume = VolumeMovement.UsesVolume(mob);
        if (current is not null && routeUsesVolume != usesVolume)
        {
            var found = Search(destination, targetReach);
            lock (completionGate)
            {
                if (version != requestVersion || !ReferenceEquals(current, path))
                    return null;
                SetPath(found, usesVolume);
                current = path;
                node = nextNode;
            }
        }

        if (current is null)
        {
            lock (completionGate)
            {
                if (version != requestVersion)
                    return null;
                IsNavigating = false;
            }
            return version;
        }

        // Inspect one coherent route outside the gate: dimensions and terrain may invoke plugin code.
        var mobPosition = mob.Position;
        var width = mob.Dimension.Width;
        var tolerance = width > 0.75f ? width / 2 : 0.75f - width / 2;
        var canUpdate = CanUpdatePath();
        var advanced = node;
        if (advanced < current.Nodes.Count)
        {
            var difference = current.Nodes[advanced] - mobPosition;
            var close = Math.Abs(difference.X) < tolerance && Math.Abs(difference.Z) < tolerance
                && Math.Abs(difference.Y) < 1;
            if (canUpdate && (close || CanSkipCorner(current, advanced, mobPosition)))
            {
                advanced++;
            }
            else if (!canUpdate && mobPosition.Y > current.Nodes[advanced].Y
                && mobPosition.Floor().X == current.Nodes[advanced].Floor().X
                && mobPosition.Floor().Z == current.Nodes[advanced].Floor().Z)
            {
                advanced++;
            }
        }

        var speed = advanced < current.Nodes.Count ? mob.GetAttributeValue("minecraft:generic.movement_speed") : 0;
        VectorD waypoint;
        float modifier;
        lock (completionGate)
        {
            if (version != requestVersion || !ReferenceEquals(current, path) || nextNode != node)
                return null;

            nextNode = advanced;
            if (advanced >= current.Nodes.Count)
            {
                IsNavigating = false;
                return version;
            }

            // Preserve vanilla's displacement and node-timeout checks without touching a superseding request.
            if (navigationTick - stuckCheckTick > 100)
            {
                var factor = speed >= 1 ? speed : speed * speed;
                var required = factor * 25;
                if ((mobPosition - stuckCheckPosition).MagnitudeSquared() < required * required)
                {
                    StopStuckLocked();
                    return null;
                }
                stuckCheckTick = navigationTick;
                stuckCheckPosition = mobPosition;
            }

            waypoint = current.Nodes[advanced];
            if (advanced != nextNodeAtStart)
            {
                nextNodeAtStart = advanced;
                nodeStartTick = navigationTick;
                nodeExpectedTicks = speed > 0 ? (waypoint - mobPosition).Magnitude / speed * 20 : 0;
            }
            if (nodeExpectedTicks > 0 && navigationTick - nodeStartTick > nodeExpectedTicks * 3)
            {
                StopStuckLocked();
                return null;
            }

            IsNavigating = true;
            modifier = SpeedModifier;
        }

        mob.MoveControl.MoveTo(waypoint, modifier);
        return version;
    }

    private bool CanSkipCorner(MobPath currentPath, int node, VectorD position)
    {
        if (mob is null || node + 1 >= currentPath.Nodes.Count)
            return false;

        var current = currentPath.Nodes[node];
        var type = PathTypeClassifier.ForNode(mob.PathBody, (Vector)current.Floor());
        if (type is PathType.FIRE_IN_NEIGHBOR or PathType.DAMAGING_IN_NEIGHBOR or PathType.WALKABLE_DOOR)
            return false;

        var toCurrent = current - position;
        var distance = toCurrent.MagnitudeSquared();
        if (distance >= 4)
            return false;

        var toNext = currentPath.Nodes[node + 1] - position;
        if (toNext.MagnitudeSquared() >= distance && distance >= 0.5)
            return false;

        return toCurrent.X * toNext.X + toCurrent.Y * toNext.Y + toCurrent.Z * toNext.Z < 0;
    }

    private sealed record PreparedPath(
        MobPath? Path, VectorD From, VectorD To, bool UsesVolume, int Reach, long Tick);

    private void UpdateStatus()
    {
        if (path is null)
            Status = NavigationStatus.NoPath;
        else if (nextNode < path.Nodes.Count)
            Status = NavigationStatus.Moving;
        else
            Status = path.ReachedTarget ? NavigationStatus.Reached : NavigationStatus.Partial;
    }

    private static NavigationPath? Snapshot(MobPath? path, int next)
    {
        if (path is null)
            return null;

        return new NavigationPath(Array.AsReadOnly(path.Nodes.ToArray()), path.ReachedTarget)
        {
            NextNodeIndex = next
        };
    }

    bool IMobNavigation.MoveTo(VectorD target, float speed, int reach)
    {
        ValidateSpeed(speed);
        return MoveTo(target, reach, keepPathOnFailure: false, speed: speed);
    }

    bool IMobNavigation.MoveTo(IEntity target, float speed, int reach)
    {
        ArgumentNullException.ThrowIfNull(target);
        ValidateSpeed(speed);
        return MoveTo(target.Position, reach, keepPathOnFailure: true, entity: target, speed: speed);
    }

    NavigationPath? IMobNavigation.FindPath(VectorD target, int reach) => FindPath(target, reach);

    private static void ValidateSpeed(float speed)
    {
        if (!float.IsFinite(speed) || speed < 0)
            throw new ArgumentOutOfRangeException(nameof(speed));
    }

    private sealed class NavigationRules(Navigator navigation) : PathRules
    {
        public override bool CanOpenDoors
        {
            get => navigation.CanOpenDoors;
            set => navigation.CanOpenDoors = value;
        }

        public override bool CanFloat
        {
            get => navigation.CanFloat;
            set => navigation.CanFloat = value;
        }

        public override int MaxFall
        {
            get => navigation.mob?.PathBody.MaxFall ?? navigation.MaximumFallOverride ?? 3;
            set
            {
                ArgumentOutOfRangeException.ThrowIfNegative(value);
                navigation.MaximumFallOverride = value;
            }
        }

        public override float GetMalus(PathNodeType type)
        {
            var mapped = PathNodeMapping.ToInternal(type);
            return navigation.mob?.GetPathfindingMalus(mapped) ?? PathTypeMalus.Get(mapped);
        }

        public override void SetMalus(PathNodeType type, float malus)
        {
            var mapped = PathNodeMapping.ToInternal(type);
            if (!float.IsFinite(malus) || malus < -1)
                throw new ArgumentOutOfRangeException(nameof(malus));
            if (navigation.mob is null)
                throw new InvalidOperationException("This mob has no pathfinding body.");

            navigation.mob.SetPathfindingMalus(mapped, malus);
        }
    }
}
