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

    /// <summary>
    /// Vanilla's <c>isStuck</c>: whether the mob had barely moved at the last displacement check. Unlike
    /// <see cref="NavigationStatus.Stuck"/>, a node timeout doesn't set it but clears it, as an accepted path does.
    /// </summary>
    internal bool HasBarelyMoved { get; private set; }

    // The cell the current route was searched for: the request moved onto the terrain surface, as vanilla's
    // targetPos. Unset until a search succeeds.
    private Vector? targetCell;
    private int reach = 1;
    private bool delayedRecompute;
    private long lastRecompute;
    private bool requested;
    private NavigationKind pathKind;
    private bool followEntity;
    private long followSearchTick;
    private long requestVersion;

    // The fewest navigation ticks between the legacy entity adapter's automatic searches, as its old 10-19 tick
    // delay bounded them; fixed so the adapter never draws from the mob's random.
    private const int FollowSearchInterval = 10;

    // A path a goal found this tick (see FindPath), kept until the navigator ticks.
    private PreparedPath? preparedPath;

    /// <summary>
    /// The speed modifier the mob follows its path at, vanilla's <c>PathNavigation.speedModifier</c>, kept as a double
    /// like vanilla's.
    /// </summary>
    internal double Speed { get; set; } = 1;

    // Whether a path, a request's own speed or a plugin settled the speed. Until then a mob may report vanilla's 0,
    // which a request without a speed doesn't move at (see ApplyMove).
    private bool speedSettled;

    /// <summary>The speed modifier the mob follows its path at, as a float; it reads and writes <see cref="Speed"/>.</summary>
    public float SpeedModifier
    {
        get => (float)Speed;
        set
        {
            // With the gate ApplyMove holds, so a first path doesn't put its default over a speed set beside it.
            lock (completionGate)
            {
                Speed = value;
                speedSettled = true;
            }
        }
    }

    public bool CanOpenDoors { get; set; }

    /// <summary>
    /// Vanilla's <c>NodeEvaluator.getPathType(mob, pos)</c> as <c>MoveControl.isWalkable</c> reads it: whether the
    /// navigation's own rules make one block walkable. A swimmer's rules make a block water, a breach or blocked, never
    /// walkable. With no mob, as vanilla's with no evaluator, any block is.
    /// </summary>
    internal bool IsWalkable(Vector cell)
    {
        if (mob is null)
            return true;

        var body = mob.PathBody;
        var terrain = body.Terrain;
        var minimumY = body.Level.DimensionType.Element.MinY;
        var type = Kind switch
        {
            NavigationKind.Flying => PathTypeClassifier.FlyStatic(
                terrain,
                cell.X,
                cell.Y,
                cell.Z,
                minimumY,
                (Vector)body.Position.Floor()),
            NavigationKind.Amphibious => PathTypeClassifier.AmphibiousStatic(terrain, cell.X, cell.Y, cell.Z, minimumY),
            NavigationKind.Frog => PathTypeClassifier.FrogStatic(terrain, cell.X, cell.Y, cell.Z, minimumY),
            NavigationKind.WaterBound => PathType.WATER,
            _ => PathTypeClassifier.Static(terrain, cell.X, cell.Y, cell.Z, minimumY)
        };

        return type == PathType.WALKABLE;
    }

    // Vanilla's canFloat: set by FloatGoal (and a few mobs' constructors). A ground path may start from a water
    // surface and a flying one above water. Swimming and amphibious navigation ignore it, as vanilla's setCanFloat
    // does for them.
    private bool canFloat;

    internal bool CanFloat
    {
        get => canFloat && Kind is NavigationKind.Ground or NavigationKind.Flying;
        set => canFloat = value;
    }
    internal float RequiredPathLength { get; set; } = 16;
    internal float MaxVisitedNodesMultiplier { get; set; } = 1;
    internal bool CanPathBelowSurface { get; set; }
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

    public void NavigateTo(VectorD to) => MoveTo(to, reach: 1, keepPathOnFailure: false, defaultsSpeed: true);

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
        long? expectedRequestVersion = null,
        bool defaultsSpeed = false,
        bool exactReach = false)
    {
        var request = PrepareMove(to, reach, exactReach);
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
            // Only the public adapter follows a live entity, and it takes no speed either.
            defaultsSpeed |= followTarget;
            result = ApplyMove(
                request, to, reach, keepPathOnFailure, entity, speed, followTarget, defaultsSpeed, exactReach);
        }

        CompleteTick();
        return result;
    }

    private PathRequest PrepareMove(VectorD to, int reach, bool exactReach = false)
    {
        if (!double.IsFinite(to.X) || !double.IsFinite(to.Y) || !double.IsFinite(to.Z))
            throw new ArgumentOutOfRangeException(nameof(to));
        ArgumentOutOfRangeException.ThrowIfNegative(reach);
        var level = owner.Level;
        if (mob is null)
            return new PathRequest(null, NavigationKind.Ground, level, null, default, null);

        // Terrain reads stay outside completionGate: the surface and the mob's water may be a plugin's to answer.
        var cell = NavigationTarget(to);
        var kind = Kind;
        var from = TempMobPosition(kind);
        PreparedPath? prepared;
        lock (completionGate)
        {
            // Vanilla's createPath keeps a path to the same block, whatever reach it was searched with. A plugin's
            // request is told when its own reach is met, so it keeps only a path searched with that reach.
            if (cell is not null && targetCell == cell && (!exactReach || this.reach == reach)
                && path is not null && nextNode < path.Nodes.Count)
            {
                return new PathRequest(path, pathKind, level, cell, from, path);
            }

            prepared = preparedPath;
            preparedPath = null;
        }

        // Searching may call an overridden path cost. Never call plugin code under completionGate.
        var found = prepared is not null && prepared.From == mob.Position && prepared.Cell == cell
            && prepared.Kind == kind && prepared.Reach == reach && prepared.Tick == mob.AiTick
            ? prepared.Path : SearchCell(cell, reach);
        // Vanilla's moveTo trims the route it accepts. The cauldron check reads terrain a plugin's chunk may answer,
        // so it runs here too, and acceptance installs the trimmed copy.
        return new PathRequest(found, kind, level, cell, from, found is null ? null : TrimPath(found));
    }

    // Applying a request and attaching its completion are one transition. A concurrent Stop or start sees
    // either the previous request or the fully registered new one, never movement without its completion.
    // With defaultsSpeed, a first path on a navigator still at vanilla's initial 0 is followed at a speed of 1.
    private bool ApplyMove(
        PathRequest request,
        VectorD to,
        int reach,
        bool keepPathOnFailure,
        IEntity? entity = null,
        double? speed = null,
        bool followTarget = false,
        bool defaultsSpeed = false,
        bool exactReach = false)
    {
        if (request.Path is null && keepPathOnFailure)
            return false;

        requestVersion++;
        if (speed is double modifier)
        {
            Speed = modifier;
            speedSettled = true;
        }

        if (mob is null)
        {
            Status = NavigationStatus.NoPath;
            return false;
        }

        var reuse = request.Cell is not null && targetCell == request.Cell && (!exactReach || this.reach == reach)
            && path is not null && nextNode < path.Nodes.Count;
        // Publish the identity and destination together only after the entity request is accepted.
        TargetType = entity is null ? TargetType.Location : TargetType.Entity;
        Target = entity;
        TargetLocation = to;
        if (!reuse)
            this.reach = reach;

        requested = true;
        followEntity = followTarget;
        // Vanilla keeps the stored target when a search fails.
        if (request.Path is not null)
        {
            targetCell = request.Cell;
            if (defaultsSpeed && !speedSettled && Speed == 0)
                Speed = 1;
            speedSettled = true;
        }

        if (reuse)
        {
            stuckCheckTick = navigationTick;
            stuckCheckPosition = request.From;
            Status = NavigationStatus.Moving;
            return true;
        }
        // Vanilla's moveTo trims the route it accepts; a recomputed route isn't trimmed.
        SetPath(request.Path, request.Kind, request.From, request.Trimmed);
        return IsNavigating;
    }

    // A move's search result, with the surface cell it was searched for, the mob's stuck-check position and the
    // route trimmed for cauldrons, which acceptance installs.
    private readonly record struct PathRequest(
        MobPath? Path,
        NavigationKind Kind,
        ILevel Level,
        Vector? Cell,
        VectorD From,
        MobPath? Trimmed);

    /// <summary>
    /// Vanilla <c>GroundPathNavigation.createPath</c>'s target: none while its chunk isn't loaded, otherwise moved
    /// onto the terrain surface by <see cref="SurfaceCell"/> unless the mob is allowed to path below it.
    /// Other navigation kinds search for the target's own cell.
    /// </summary>
    private Vector? NavigationTarget(VectorD to)
    {
        var cell = (Vector)to.Floor();
        if (mob is null || Kind != NavigationKind.Ground)
            return cell;
        var unloaded = mob.Level is Obsidian.WorldData.AbstractLevel level
            && level.GetLoadedChunk(cell.X >> 4, cell.Z >> 4) is null;
        if (unloaded)
            return null;

        return CanPathBelowSurface ? cell : SurfaceCell(cell);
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

    private MobPath? Search(VectorD to, int reach) => SearchCell(NavigationTarget(to), reach);

    private MobPath? SearchCell(Vector? cell, int reach, float? maxPathLength = null)
    {
        if (cell is not Vector target || !MayPath())
            return null;

        return FindCellPath([target], reach, maxPathLength);
    }

    // Vanilla's createPath gives no path to a mob below the world or one that can't update its path.
    private bool MayPath() =>
        mob is not null && !(mob.Position.Y < mob.Level.DimensionType.Element.MinY) && CanUpdatePath();

    // The search itself, for a caller that has asked MayPath.
    private MobPath? FindCellPath(ReadOnlySpan<Vector> targets, int reach, float? maxPathLength = null)
    {
        var retained = Interlocked.CompareExchange(ref searching, 1, 0) == 0;
        var finder = retained ? pathFinder ??= new PathFinder(mob!.PathBody) : new PathFinder(mob!.PathBody);
        try
        {
            finder.RequiredPathLength = RequiredPathLength;
            finder.MaxVisitedNodesMultiplier = MaxVisitedNodesMultiplier;
            return finder.FindPath(targets, reach, maxPathLength);
        }
        finally
        {
            if (retained)
                Volatile.Write(ref searching, 0);
        }
    }

    // Installs a route. A new move also starts the displacement check from where the mob stands (vanilla's
    // moveTo); a recomputed route keeps it running. A move installs the trimmed copy of the route it found, which
    // its preparation made outside completionGate; the untrimmed route decides whether it replaces the current one.
    private void SetPath(MobPath? found, NavigationKind kind, VectorD? stuckCheckFrom, MobPath? trimmed = null)
    {
        // Reset only when the caller accepts a search result under completionGate. A discarded search must not
        // clear the timeout accumulated by a newer request while its plugin callbacks were running.
        if (found is not null)
            ResetStuckTimeoutLocked();

        if (path is null || found is null || !path.Nodes.SequenceEqual(found.Nodes))
        {
            path = trimmed ?? found;
            nextNode = 0;
        }
        pathKind = kind;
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
        HasBarelyMoved = false;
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
        // A corpse keeps its path and never searches again (see EndRequest).
        if (mob is not { Alive: true })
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

        var kind = Kind;
        var cell = NavigationTarget((VectorD)destination);
        var found = SearchCell(cell, targetReach);
        lock (completionGate)
        {
            if (version != requestVersion || !ReferenceEquals(level, mob.Level))
                return;

            path = null;
            SetPath(found, kind, stuckCheckFrom: null);
            if (found is not null)
                targetCell = cell;
            lastRecompute = now;
            delayedRecompute = false;
        }
    }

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

    /// <summary>
    /// Ends the request of a mob that died and leaves its path to be read, as vanilla's corpse keeps it: a plugin's
    /// move completes as cancelled, no search still running changes the path, and no block change starts one.
    /// </summary>
    internal void EndRequest()
    {
        lock (completionGate)
        {
            requestVersion++;
            requested = false;
            delayedRecompute = false;

            // The rest of the mob's tick still ticks the navigator, which must not follow its target to a new path.
            followEntity = false;
            CancelMoveLocked();
        }

        CompleteTick();
    }

    /// <summary>
    /// Drops the destination and path and leaves the move control as it is, as vanilla's mob does when it swaps in
    /// a new navigation (a happy ghast growing up).
    /// </summary>
    internal void Replace() => ClearRequest();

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
        return Snapshot(Search(to, reach), 0);
    }

    /// <summary>
    /// Probes a cell as vanilla's <c>PathNavigation.createPath</c> does for a jump or a ram.
    /// A found path records its destination and reach without installing a route.
    /// </summary>
    internal MobPath? ProbePath(Vector to, int reach, float? maxPathLength = null)
    {
        if (mob is null || mob.Position.Y < mob.Level.DimensionType.Element.MinY || !CanUpdatePath())
            return null;

        var level = mob.Level;
        var cell = NavigationTarget((VectorD)to);
        long version;
        lock (completionGate)
        {
            if (cell is not null && cell == targetCell && path is not null && nextNode < path.Nodes.Count)
                return path;

            version = requestVersion;
        }

        // Path costs may call a plugin's path rules, so the search runs outside the navigation lock.
        var found = SearchCell(cell, reach, maxPathLength);
        if (found is null)
            return null;

        lock (completionGate)
        {
            if (version == requestVersion && ReferenceEquals(level, mob.Level))
            {
                targetCell = cell;
                this.reach = reach;
                ResetStuckTimeoutLocked();
            }
        }

        return found;
    }

    /// <summary>
    /// Probes several cells in one search, as vanilla's <c>PathNavigation.createPath</c> does for a set of points of
    /// interest. The cells are searched as given, without <see cref="ProbePath"/>'s move onto the terrain surface.
    /// <see cref="PathFinder.FindPath(ReadOnlySpan{Vector}, int, float?)"/> has the rules for which cell wins; ties can
    /// depend on the order of <paramref name="targets"/>, so pass them in the order they were accepted.
    /// A found path, partial or not, records its cell and reach without installing a route.
    /// </summary>
    /// <returns>
    /// The path, with the cell it belongs to in <see cref="MobPath.Target"/> and whether that cell was reached in
    /// <see cref="MobPath.ReachedTarget"/>. While the mob still follows a route and its recorded cell is one of
    /// <paramref name="targets"/>, that route is returned instead. Its own target may be another cell, since a probe
    /// records a cell without replacing the route. Null without targets or when the mob can't path.
    /// </returns>
    internal MobPath? ProbePaths(ReadOnlySpan<Vector> targets, int reach)
    {
        if (targets.IsEmpty || !MayPath())
            return null;

        var level = mob!.Level;
        long version;
        lock (completionGate)
        {
            if (targetCell is Vector recorded && targets.Contains(recorded)
                && path is not null && nextNode < path.Nodes.Count)
            {
                return path;
            }

            version = requestVersion;
        }

        // Path costs may call a plugin's path rules, so the search runs outside the navigation lock.
        var found = FindCellPath(targets, reach);
        if (found is null)
            return null;

        lock (completionGate)
        {
            if (version == requestVersion && ReferenceEquals(level, mob.Level))
            {
                targetCell = found.Target;
                this.reach = reach;
                ResetStuckTimeoutLocked();
            }
        }

        return found;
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
        // Vanilla's createPath asks whether the mob may path before it looks at the path it follows. The check may read
        // terrain, so it's made once, outside completionGate, for the kept path and the search alike.
        var mayPath = cell is not null && MayPath();
        lock (completionGate)
        {
            // Vanilla's createPath answers with the path it already follows to that block.
            if (mayPath && targetCell == cell && path is not null && nextNode < path.Nodes.Count)
            {
                found = path;
                return true;
            }
        }

        found = mayPath ? FindCellPath([cell!.Value], reach) : null;
        preparedPath = new PreparedPath(found, mob.Position, cell, Kind, reach, mob.AiTick);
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
        NavigationKind routeKind;
        lock (completionGate)
        {
            version = requestVersion;
            if (!requested)
                return version;
            current = path;
            node = nextNode;
            routeKind = pathKind;
            destination = TargetLocation;
            targetReach = reach;
        }

        // A mob whose navigation changed kind (a plugin's mob that took off, say) searches again by its new rules.
        var kind = Kind;
        if (current is not null && routeKind != kind)
        {
            var level = mob.Level;
            var found = Search(destination, targetReach);
            lock (completionGate)
            {
                if (version != requestVersion || !ReferenceEquals(current, path)
                    || !ReferenceEquals(level, mob.Level))
                {
                    return null;
                }
                SetPath(found, kind, mob.Position);
                current = path;
                node = nextNode;
                routeKind = kind;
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
        var measured = TempMobPosition(routeKind);
        var width = mob.Dimension.Width;
        var tolerance = width > 0.75f ? width / 2 : 0.75f - width / 2;
        var canUpdate = CanUpdatePath();
        var advanced = node;
        if (advanced < current.Nodes.Count)
        {
            var difference = current.Nodes[advanced] - mobPosition;
            var close = Math.Abs(difference.X) < tolerance && Math.Abs(difference.Z) < tolerance
                && Math.Abs(difference.Y) < MaxVerticalDistanceToWaypoint(routeKind);
            if (canUpdate && (close || CanSkipCorner(current, advanced, measured, routeKind)))
            {
                advanced++;
            }
            else if (!canUpdate && PassesWithoutUpdate(current, advanced, routeKind, measured))
            {
                advanced++;
            }
        }

        var waypoint = advanced < current.Nodes.Count
            ? MoveTarget(current.Nodes[advanced], routeKind)
            : default;
        // Vanilla's stuck detection reads the speed the move control last moved the mob at, and game time.
        var speed = mob.MoveControl.Speed;
        var now = mob.Level.LevelData.GameTime;
        double modifier;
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
            modifier = Speed;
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
            HasBarelyMoved = (measured - stuckCheckPosition).MagnitudeSquared() < required * required;
            if (HasBarelyMoved)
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

    private sealed record PreparedPath(
        MobPath? Path, VectorD From, Vector? Cell, NavigationKind Kind, int Reach, long Tick);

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
        return MoveTo(target, reach, keepPathOnFailure: false, speed: speed, exactReach: true);
    }

    bool IMobNavigation.MoveTo(IEntity target, float speed, int reach)
    {
        ArgumentNullException.ThrowIfNull(target);
        ValidateSpeed(speed);
        return MoveTo(target.Position, reach, keepPathOnFailure: true, entity: target, speed: speed, exactReach: true);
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
