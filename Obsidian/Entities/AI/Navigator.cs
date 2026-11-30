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
    // Vanilla's PathNavigation stuck bookkeeping. The displacement check counts navigation ticks from where the mob
    // stood at the last check; the node timeout adds up the game time spent on nodes since the last search, holding
    // it to three times the time the current node should take at the mob's speed.
    private long navigationTick;
    private long stuckCheckTick;
    private VectorD stuckCheckPosition;
    private Vector timeoutNode;
    private long timeoutTimer;
    private long lastTimeoutCheck;
    private double timeoutLimit;
    // The cell the current route was searched for: the request moved onto the terrain surface, as vanilla's
    // targetPos. Unset until a search succeeds.
    private Vector? targetCell;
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
    internal Vector? TargetCell => targetCell;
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
            return new PathRequest(null, false, level, null, default);

        // Terrain reads stay outside completionGate: the surface and the mob's water may be a plugin's to answer.
        var cell = NavigationTarget(to);
        var from = StuckCheckPosition(VolumeMovement.UsesVolume(mob));
        PreparedPath? prepared;
        lock (completionGate)
        {
            if (cell is not null && targetCell == cell && this.reach == reach
                && path is not null && nextNode < path.Nodes.Count)
            {
                return new PathRequest(path, pathUsesVolume, level, cell, from);
            }

            prepared = preparedPath;
            preparedPath = null;
        }

        // Searching may call an overridden path cost. Never call plugin code under completionGate.
        var usesVolume = VolumeMovement.UsesVolume(mob);
        var found = prepared is not null && prepared.From == mob.Position && prepared.Cell == cell
            && prepared.UsesVolume == usesVolume && prepared.Reach == reach && prepared.Tick == mob.AiTick
            ? prepared.Path : SearchCell(cell, reach, resetsTimeout: true);
        return new PathRequest(found, usesVolume, level, cell, from);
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

        var reuse = request.Cell is not null && targetCell == request.Cell && this.reach == reach
            && path is not null && nextNode < path.Nodes.Count;
        // Publish the identity and destination together only after the entity request is accepted.
        TargetType = entity is null ? TargetType.Location : TargetType.Entity;
        Target = entity;
        TargetLocation = to;
        this.reach = reach;
        requested = true;
        followEntity = followTarget;
        // Vanilla keeps the stored target when a search fails.
        if (request.Path is not null)
            targetCell = request.Cell;
        if (reuse)
        {
            stuckCheckTick = navigationTick;
            stuckCheckPosition = request.From;
            Status = NavigationStatus.Moving;
            return true;
        }
        SetPath(request.Path, request.UsesVolume, request.From);
        return IsNavigating;
    }

    // A move's search result, with the surface cell it was searched for and the mob's stuck-check position.
    private readonly record struct PathRequest(
        MobPath? Path,
        bool UsesVolume,
        ILevel Level,
        Vector? Cell,
        VectorD From);

    /// <summary>
    /// Vanilla <c>GroundPathNavigation.createPath</c>'s target: none while its chunk isn't loaded, otherwise moved
    /// onto the terrain surface by <see cref="SurfaceCell"/>. A flying or swimming mob's target is its own cell.
    /// </summary>
    private Vector? NavigationTarget(VectorD to)
    {
        var cell = (Vector)to.Floor();
        if (mob is null || mob.FlyingNavigation || mob.SwimmingNavigation)
            return cell;
        var unloaded = mob.Level is Obsidian.WorldData.AbstractLevel level
            && level.GetLoadedChunk(cell.X >> 4, cell.Z >> 4) is null;
        if (unloaded)
            return null;

        return SurfaceCell(cell);
    }

    // Vanilla GroundPathNavigation.findSurfacePosition: an air target drops to the cell above the first block below
    // it, or, over an empty column, rises to the first block above it; a target inside a solid block rises out of
    // it. Cells outside the build height read as air.
    private Vector SurfaceCell(Vector cell)
    {
        var dimension = mob!.Level.DimensionType.Element;
        var minimumY = dimension.MinY;
        var maximumY = dimension.MinY + dimension.Height - 1;
        if (IsAir(cell))
        {
            var column = cell + Vector.Down;
            while (column.Y >= minimumY && IsAir(column))
                column += Vector.Down;
            if (column.Y >= minimumY)
                return column + Vector.Up;

            column = cell + Vector.Up;
            while (column.Y <= maximumY && IsAir(column))
                column += Vector.Up;
            cell = column;
        }

        if (!IsSolid(cell))
            return cell;

        var above = cell + Vector.Up;
        while (above.Y <= maximumY && IsSolid(above))
            above += Vector.Up;
        return above;

        bool IsAir(Vector position) => Block(position) is not { IsAir: false };

        bool IsSolid(Vector position) => Block(position) is { } block && block.IsSolid();

        IBlock? Block(Vector position) =>
            position.Y < minimumY || position.Y > maximumY ? null : mob.Terrain.GetBlock(position);
    }

    private MobPath? Search(VectorD to, int reach, bool resetsTimeout) =>
        SearchCell(NavigationTarget(to), reach, resetsTimeout);

    private MobPath? SearchCell(Vector? cell, int reach, bool resetsTimeout)
    {
        if (cell is not Vector target || mob is null)
            return null;
        if (mob.Position.Y < mob.Level.DimensionType.Element.MinY || !CanUpdatePath())
            return null;

        var retained = Interlocked.CompareExchange(ref searching, 1, 0) == 0;
        var finder = retained ? pathFinder ??= new PathFinder(mob!.PathBody) : new PathFinder(mob!.PathBody);
        try
        {
            finder.RequiredPathLength = RequiredPathLength;
            finder.MaxVisitedNodesMultiplier = MaxVisitedNodesMultiplier;
            var found = finder.FindPath((VectorD)target, reach);
            // Vanilla's createPath starts the node timeout over whenever it finds a path for navigation.
            if (found is not null && resetsTimeout)
            {
                lock (completionGate)
                    ResetStuckTimeoutLocked();
            }
            return found;
        }
        finally
        {
            if (retained)
                Volatile.Write(ref searching, 0);
        }
    }

    // Installs a route. A new move also starts the displacement check from where the mob stands (vanilla's
    // moveTo); a recomputed route keeps it running.
    private void SetPath(MobPath? found, bool usesVolume, VectorD? stuckCheckFrom)
    {
        if (path is null || found is null || !path.Nodes.SequenceEqual(found.Nodes))
        {
            path = found;
            nextNode = 0;
        }
        pathUsesVolume = usesVolume;
        ReachedTarget = path?.ReachedTarget == true;
        IsNavigating = path is not null && nextNode < path.Nodes.Count;
        if (stuckCheckFrom is VectorD from)
        {
            stuckCheckTick = navigationTick;
            stuckCheckPosition = from;
        }
        UpdateStatus();
    }

    private void ResetStuckTimeoutLocked()
    {
        timeoutNode = default;
        timeoutTimer = 0;
        timeoutLimit = 0;
    }

    /// <summary>
    /// Vanilla <c>getTempMobPos</c>, where stuck detection measures the mob from: a ground mob's feet raised half a
    /// block to a whole cell, or the water surface above a floating mob; a flying or swimming route's own position.
    /// </summary>
    private VectorD StuckCheckPosition(bool usesVolume)
    {
        var position = mob!.Position;
        if (usesVolume)
            return position;

        if (!CanFloat || !mob.InWater)
            return new VectorD(position.X, Math.Floor(position.Y + 0.5), position.Z);

        // GroundPathNavigation.getSurfaceY: the first cell above that isn't water, giving up after 16.
        var x = (int)Math.Floor(position.X);
        var z = (int)Math.Floor(position.Z);
        var surface = (int)Math.Floor(position.Y);
        for (var steps = 0; mob.Terrain.GetBlock(new Vector(x, surface, z)) is { } block
            && Obsidian.WorldData.Fluids.FluidState.Of(block).IsWater; steps++)
        {
            if (steps >= 16)
                return new VectorD(position.X, Math.Floor(position.Y), position.Z);
            surface++;
        }

        return new VectorD(position.X, surface, position.Z);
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
        Vector destination;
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
            // Vanilla recomputes toward its stored target, and does nothing before a search has set one.
            if (targetCell is not Vector stored)
                return;

            version = requestVersion;
            destination = stored;
            targetReach = reach;
        }

        var usesVolume = VolumeMovement.UsesVolume(mob);
        var cell = NavigationTarget((VectorD)destination);
        var found = SearchCell(cell, targetReach, resetsTimeout: true);
        lock (completionGate)
        {
            if (version != requestVersion || !ReferenceEquals(level, mob.Level))
                return;

            path = null;
            SetPath(found, usesVolume, stuckCheckFrom: null);
            if (found is not null)
                targetCell = cell;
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
        targetCell = null;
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
        return Snapshot(Search(to, reach, resetsTimeout: false), 0);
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

        var cell = NavigationTarget(to);
        found = SearchCell(cell, reach, resetsTimeout: true);
        preparedPath = new PreparedPath(found, mob.Position, cell, VolumeMovement.UsesVolume(mob), reach, mob.AiTick);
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
            var found = Search(destination, targetReach, resetsTimeout: true);
            lock (completionGate)
            {
                if (version != requestVersion || !ReferenceEquals(current, path))
                    return null;
                SetPath(found, usesVolume, mob.Position);
                current = path;
                node = nextNode;
                routeUsesVolume = usesVolume;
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
        var measured = StuckCheckPosition(routeUsesVolume);
        var width = mob.Dimension.Width;
        var tolerance = width > 0.75f ? width / 2 : 0.75f - width / 2;
        var canUpdate = CanUpdatePath();
        var advanced = node;
        if (advanced < current.Nodes.Count)
        {
            var difference = current.Nodes[advanced] - mobPosition;
            var close = Math.Abs(difference.X) < tolerance && Math.Abs(difference.Z) < tolerance
                && Math.Abs(difference.Y) < 1;
            if (canUpdate && (close || CanSkipCorner(current, advanced, measured)))
            {
                advanced++;
            }
            else if (!canUpdate && IsAboveNode(current, advanced, routeUsesVolume, measured))
            {
                advanced++;
            }
        }

        var waypoint = advanced < current.Nodes.Count
            ? MoveTarget(current.Nodes[advanced], routeUsesVolume)
            : default;
        // Vanilla's stuck detection reads the speed the move control last moved the mob at, and game time.
        var speed = mob.MoveControl.Speed;
        var now = mob.Level.LevelData.GameTime;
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

            // Vanilla runs stuck detection only while following the path, never for a mob that can't update it.
            if (canUpdate && IsStuckLocked(current, advanced, measured, speed, now))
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

    // Vanilla doStuckDetection. Every 100 navigation ticks the mob must have moved a distance that grows with its
    // speed; meanwhile the game time spent on nodes since the last search may not exceed three times the time the
    // current node should take at that speed, measured when the mob first headed for it.
    private bool IsStuckLocked(MobPath current, int node, VectorD measured, float speed, long now)
    {
        if (navigationTick - stuckCheckTick > 100)
        {
            var factor = speed >= 1 ? speed : speed * speed;
            var required = factor * 100 * 0.25f;
            if ((measured - stuckCheckPosition).MagnitudeSquared() < required * required)
                return true;

            stuckCheckTick = navigationTick;
            stuckCheckPosition = measured;
        }

        var cell = (Vector)current.Nodes[node].Floor();
        if (cell == timeoutNode)
        {
            timeoutTimer += now - lastTimeoutCheck;
        }
        else
        {
            timeoutNode = cell;
            var center = new VectorD(cell.X + 0.5, cell.Y, cell.Z + 0.5);
            timeoutLimit = speed > 0 ? (measured - center).Magnitude / speed * 20 : 0;
        }

        lastTimeoutCheck = now;
        if (timeoutLimit > 0 && timeoutTimer > timeoutLimit * 3)
        {
            ResetStuckTimeoutLocked();
            return true;
        }

        return false;
    }

    // Vanilla Path.getEntityPosAtNode: a ground node's point for a mob of this width, a block's centre for a narrow
    // mob and its corner for one a block or more wide. A volume route's nodes are its points.
    private VectorD EntityPosition(VectorD node, bool usesVolume)
    {
        if (usesVolume)
            return node;

        var cell = (Vector)node.Floor();
        var offset = (int)(mob!.Dimension.Width + 1) * 0.5;
        return new VectorD(cell.X + offset, cell.Y, cell.Z + offset);
    }

    // Where navigation sends the move control: the node's point, standing on the floor below it unless that is air
    // (vanilla's getGroundY).
    private VectorD MoveTarget(VectorD node, bool usesVolume)
    {
        var target = EntityPosition(node, usesVolume);
        if (usesVolume)
            return target;

        var cell = (Vector)target.Floor();
        if (mob!.Terrain.GetBlock(cell + Vector.Down) is not { IsAir: false })
            return target;

        return new VectorD(target.X, GroundNodeEvaluator.StaticFloorLevel(mob.PathBody, cell), target.Z);
    }

    // A mob that can't update its path passes a node it has risen above within that node's column.
    private bool IsAboveNode(MobPath current, int node, bool usesVolume, VectorD measured)
    {
        var target = EntityPosition(current.Nodes[node], usesVolume);
        return measured.Y > target.Y
            && Math.Floor(measured.X) == Math.Floor(target.X)
            && Math.Floor(measured.Z) == Math.Floor(target.Z);
    }

    private bool CanSkipCorner(MobPath currentPath, int node, VectorD position)
    {
        if (mob is null || node + 1 >= currentPath.Nodes.Count)
            return false;

        // Vanilla canCutCorner reads the type the search gave the node.
        var current = currentPath.Nodes[node];
        var type = currentPath.Types is { } types
            ? types[node]
            : PathTypeClassifier.ForNode(mob.PathBody, (Vector)current.Floor());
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
        MobPath? Path, VectorD From, Vector? Cell, bool UsesVolume, int Reach, long Tick);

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
