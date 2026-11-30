using Obsidian.API;
using Obsidian.API.AI;
using Obsidian.API.Blocks;
using Obsidian.API.World;
using Obsidian.Entities;
using Obsidian.Entities.AI;
using Obsidian.Registries;
using Obsidian.Tests.Fakes;
using System;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Obsidian.Tests;

public sealed class MobNavigationConcurrency
{
    private static readonly VectorD destination = new(10.5, 65, 2.5);

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task MoveSearchingDuringALevelChangeIsCancelledBeforeItCommits()
    {
        await using var context = TestServerFactory.CreateServer($"navigation-old-level-{Guid.NewGuid():N}");
        await using var next = TestServerFactory.CreateServer($"navigation-new-level-{Guid.NewGuid():N}");
        var mob = CreateMob(context.World);
        using var callback = new PausedCallback();
        mob.PathCostAction = callback.Invoke;
        var starting = Task.Run(() => mob.Navigation.MoveToAsync(destination));
        try
        {
            await callback.Entered;
            mob.Level = next.World;
            mob.InitializeAi(false);
        }
        finally
        {
            callback.Resume();
            await starting;
        }

        var move = await starting;
        Assert.Equal(NavigationStatus.Cancelled, await move);
        Assert.Null(mob.Navigation.Path);
        Assert.Equal(NavigationStatus.Idle, mob.Navigation.Status);
    }

    [Theory(Timeout = TestServerFactory.TestTimeout)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TickCannotAdvanceOrFinishAReplacementOrDereferenceAStoppedPath(bool stop)
    {
        await using var context = TestServerFactory.CreateServer($"navigation-tick-state-{Guid.NewGuid():N}");
        var mob = CreateMob(context.World);
        var original = mob.Navigation.MoveToAsync(destination);
        using var callback = new PausedCallback();
        mob.DimensionAction = callback.Invoke;
        var ticking = Task.Run(() => Tick(mob.NavigationBackend));
        ValueTask<NavigationStatus> replacement = default;
        try
        {
            await callback.Entered;
            if (stop)
            {
                mob.Navigation.Stop();
            }
            else
            {
                // The replacement has one node, so incorrectly processing it in the old tick would finish it.
                replacement = mob.Navigation.MoveToAsync(mob.Position, reach: 0);
                Assert.False(replacement.IsCompleted);
            }
        }
        finally
        {
            callback.Resume();
            await ticking;
        }

        Assert.Equal(NavigationStatus.Cancelled, await original);
        if (stop)
        {
            Assert.Null(mob.Navigation.Path);
            Assert.Equal(NavigationStatus.Idle, mob.Navigation.Status);
        }
        else
        {
            Assert.False(replacement.IsCompleted);
            var path = Assert.IsType<NavigationPath>(mob.Navigation.Path);
            Assert.Single(path.Nodes);
            Assert.Equal(0, path.NextNodeIndex);
            Tick(mob.NavigationBackend);
            Assert.Equal(NavigationStatus.Reached, await replacement);
        }
    }

    [Theory(Timeout = TestServerFactory.TestTimeout)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RecomputeOrVolumeSearchCannotInstallAPathOverANewerMove(bool volumeChange)
    {
        await using var context = TestServerFactory.CreateServer($"navigation-recompute-race-{Guid.NewGuid():N}");
        var mob = CreateMob(context.World);
        var original = mob.Navigation.MoveToAsync(destination);
        context.World.LevelData.GameTime = 100;
        using var callback = new PausedCallback();
        if (volumeChange)
        {
            mob.UseVolume = true;
            mob.DimensionAction = callback.Invoke;
        }
        else
        {
            mob.PathCostAction = callback.Invoke;
        }

        var searching = Task.Run(() =>
        {
            if (volumeChange)
                Tick(mob.NavigationBackend);
            else
                mob.NavigationBackend.RecomputePath();
        });
        ValueTask<NavigationStatus> replacement = default;
        NavigationPath expected = null;
        var target = destination + new VectorD(0, 0, 3);
        try
        {
            await callback.Entered;
            replacement = mob.Navigation.MoveToAsync(target, reach: 0);
            expected = Assert.IsType<NavigationPath>(mob.Navigation.Path);
            Assert.False(replacement.IsCompleted);
        }
        finally
        {
            callback.Resume();
            await searching;
        }

        Assert.Equal(NavigationStatus.Cancelled, await original);
        Assert.False(replacement.IsCompleted);
        var actual = Assert.IsType<NavigationPath>(mob.Navigation.Path);
        Assert.Equal(expected.Nodes, actual.Nodes);
        Assert.Equal(expected.NextNodeIndex, actual.NextNodeIndex);
        Assert.Equal(target, mob.NavigationBackend.TargetLocation);

        FollowPath(mob);
        Assert.Equal(NavigationStatus.Reached, await replacement);
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task DiscardedRecomputePreservesNewerMovesAccumulatedTimeout()
    {
        await using var context = TestServerFactory.CreateServer($"navigation-timeout-race-{Guid.NewGuid():N}");
        var mob = CreateMob(context.World);
        var original = mob.Navigation.MoveToAsync(destination);
        context.World.LevelData.GameTime = 100;
        using var callback = new PausedCallback();
        mob.PathCostAction = callback.Invoke;
        var searching = Task.Run(mob.NavigationBackend.RecomputePath);
        ValueTask<NavigationStatus> replacement = default;
        NavigationPath expected = null;
        long expiresAt = 0;
        try
        {
            await callback.Entered;
            replacement = mob.Navigation.MoveToAsync(destination + new VectorD(0, 0, 3), reach: 0);
            // Isolate the timeout from control updates and physics. Only game time advances below.
            mob.MoveControl.Speed = 1;
            Tick(mob.NavigationBackend);
            expected = Assert.IsType<NavigationPath>(mob.Navigation.Path);
            var next = expected.Nodes[expected.NextNodeIndex];
            var distance = (next - mob.Position).Magnitude;
            Assert.InRange(distance, 1, 1.5);
            var timeoutTicks = (long)Math.Floor(distance * 20 * 3) + 1;
            expiresAt = 100 + timeoutTicks;

            context.World.LevelData.GameTime = 100 + timeoutTicks / 2;
            Tick(mob.NavigationBackend);
            Assert.False(replacement.IsCompleted);
        }
        finally
        {
            callback.Resume();
            await searching;
        }

        Assert.Equal(NavigationStatus.Cancelled, await original);
        var actual = Assert.IsType<NavigationPath>(mob.Navigation.Path);
        Assert.Equal(expected.Nodes, actual.Nodes);
        Assert.Equal(expected.NextNodeIndex, actual.NextNodeIndex);
        Assert.False(replacement.IsCompleted);

        context.World.LevelData.GameTime = expiresAt;
        Tick(mob.NavigationBackend);
        Assert.True(replacement.IsCompleted);
        Assert.Equal(NavigationStatus.Stuck, await replacement);
    }

    [Theory(Timeout = TestServerFactory.TestTimeout)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NestedPathSearchKeepsTheOuterRouteAndWorkspace(bool sameFinder)
    {
        await using var context = TestServerFactory.CreateServer($"navigation-nested-{Guid.NewGuid():N}");
        var mob = CreateMob(context.World);
#pragma warning disable CS0618 // A plugin may re-enter its retained legacy search as well as the mob API.
        var search = PathSearch.For(mob.PathBody);
#pragma warning restore CS0618
        var expected = Assert.IsType<NavigationPath>(mob.Navigation.FindPath(destination));
        NavigationPath nested = null;
        mob.CostOnlyAfterStart = true;
        mob.PathCostAction = () => nested = sameFinder
            ? search.FindPath(destination + new VectorD(0, 0, 3))
            : mob.Navigation.FindPath(destination + new VectorD(0, 0, 3));

        var actual = Assert.IsType<NavigationPath>(sameFinder
            ? search.FindPath(destination)
            : mob.Navigation.FindPath(destination));

        Assert.NotNull(nested);
        Assert.True(nested.ReachedTarget);
        Assert.Equal(expected.Nodes, actual.Nodes);
        Assert.Equal(expected.ReachedTarget, actual.ReachedTarget);
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task NestedTerrainSearchCannotClearTheOuterSurfaceCandidates()
    {
        await using var context = TestServerFactory.CreateServer($"navigation-surfaces-nested-{Guid.NewGuid():N}");
        var body = new PluginTerrainBody(context.World);
#pragma warning disable CS0618 // Exercises plugin-supplied terrain and a reentrant retained search.
        var search = PathSearch.For(body);
#pragma warning restore CS0618
        var target = new VectorD(3.5, 65, 0.5);
        var expected = Assert.IsType<NavigationPath>(search.FindPath(target));
        NavigationPath nested = null;
        body.OnCost = () => nested = search.FindPath(new VectorD(2.5, 65, 2.5));

        var actual = Assert.IsType<NavigationPath>(search.FindPath(target));

        Assert.NotNull(nested);
        Assert.True(nested.ReachedTarget);
        Assert.Equal(expected.Nodes, actual.Nodes);
        Assert.Equal(expected.ReachedTarget, actual.ReachedTarget);
    }

    [Theory(Timeout = TestServerFactory.TestTimeout)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TokenCancelledMoveIsNotRestoredByADeferredRecompute(bool stopBeforeTick)
    {
        await using var context = TestServerFactory.CreateServer($"navigation-cancel-recompute-{Guid.NewGuid():N}");
        var mob = CreateMob(context.World);
        using var cancellation = new CancellationTokenSource();
        var move = mob.Navigation.MoveToAsync(destination, cancellationToken: cancellation.Token);
        // A block change within 20 ticks of the last search defers the recompute to a later tick.
        context.World.LevelData.GameTime = 10;
        mob.NavigationBackend.RecomputePath();

        cancellation.Cancel();
        Assert.Equal(NavigationStatus.Cancelled, await move);
        if (stopBeforeTick)
            mob.Navigation.Stop();
        context.World.LevelData.GameTime = 100;
        Tick(mob.NavigationBackend);
        Tick(mob.NavigationBackend);

        Assert.Null(mob.Navigation.Path);
        Assert.Equal(NavigationStatus.Idle, mob.Navigation.Status);
        Assert.False(mob.NavigationBackend.IsNavigating);
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task NestedClassificationOfTheSameCellSharesTheSearchCache()
    {
        await using var context = TestServerFactory.CreateServer($"navigation-cache-nested-{Guid.NewGuid():N}");
        var terrain = new PluginTerrainBody(context.World);
        var expected = PathTypeClassifier.Static(terrain, 0, 66, 0);
        using (PathTypeClassifier.CacheDuringSearch(terrain))
        {
            // A plugin's block read searches again, and that nested search classifies the cell the outer read is for.
            PathType? nested = null;
            var depth = 0;
            terrain.OnBlock = () =>
            {
                if (depth++ == 0)
                    nested = PathTypeClassifier.Static(terrain, 0, 66, 0);
                depth--;
            };

            var outer = PathTypeClassifier.Static(terrain, 0, 66, 0);
            terrain.OnBlock = null;

            Assert.Equal(expected, nested);
            Assert.Equal(expected, outer);
        }
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task MaximumFallCannotScanBelowTheLevelsMinimumHeight()
    {
        await using var context = TestServerFactory.CreateServer($"navigation-fall-bound-{Guid.NewGuid():N}");
        var body = new PluginTerrainBody(context.World) { Empty = true, MaximumFall = int.MaxValue };
#pragma warning disable CS0618 // A plugin's legacy body can also supply an arbitrarily large fall limit.
        var search = PathSearch.For(body);
#pragma warning restore CS0618

        // The terrain throws immediately on an out-of-height read, so a regression fails without a long scan. With
        // nothing to stand on, vanilla's search ends at its start node, a partial path.
        var path = Assert.IsType<NavigationPath>(search.FindPath(destination));
        Assert.Equal(new VectorD(0.5, 65, 0.5), Assert.Single(path.Nodes));
        Assert.False(path.ReachedTarget);
    }

    private static CallbackZombie CreateMob(Obsidian.WorldData.World world)
    {
        var mob = new CallbackZombie { Level = world };
        MobNavigationApi.CreateMob(world, mob);
        return mob;
    }

    private static void FollowPath(CallbackZombie mob)
    {
        for (var tick = 0; mob.NavigationBackend.IsNavigating && tick < 128; tick++)
        {
            var path = Assert.IsType<NavigationPath>(mob.Navigation.Path);
            mob.Position = path.Nodes[path.NextNodeIndex];
            Tick(mob.NavigationBackend);
        }
        Assert.False(mob.NavigationBackend.IsNavigating);
    }

    private static void Tick(Navigator navigation)
    {
        navigation.Tick();
        navigation.CompleteTick();
    }

    private sealed class PausedCallback : IDisposable
    {
        private readonly TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ManualResetEventSlim resume = new();

        internal Task Entered => entered.Task.WaitAsync(TimeSpan.FromSeconds(10));

        internal void Invoke()
        {
            entered.TrySetResult();
            if (!resume.Wait(TimeSpan.FromSeconds(10)))
                throw new TimeoutException("The navigation callback was not resumed.");
        }

        internal void Resume() => resume.Set();

        public void Dispose() => resume.Dispose();
    }

    private sealed class CallbackZombie : Zombie
    {
        internal Action PathCostAction;
        internal Action DimensionAction;
        internal bool UseVolume;
        internal bool CostOnlyAfterStart;
        internal override bool FlyingNavigation => UseVolume;

        public override EntityDimension Dimension
        {
            get
            {
                Interlocked.Exchange(ref DimensionAction, null)?.Invoke();
                return base.Dimension;
            }
            protected set => base.Dimension = value;
        }

        protected internal override float GetPathCost(Vector position, IBlock feet, IBlock floor)
        {
            if (!CostOnlyAfterStart || position != Position.Floor())
                Interlocked.Exchange(ref PathCostAction, null)?.Invoke();
            return base.GetPathCost(position, feet, floor);
        }
    }

#pragma warning disable CS0618 // Tests the supported legacy path body boundary.
    private sealed class PluginTerrainBody(ILevel level) : IPathBody, IPathTerrain
#pragma warning restore CS0618
    {
        internal Action OnCost;
        internal Action OnBlock;
        internal bool Empty;
        internal int MaximumFall = 3;
        public VectorD Position => new(0.5, 65, 0.5);
        public EntityDimension Dimension => new() { Width = 0.6f, Height = 1.8f };
        public ILevel Level => level;
        public IPathTerrain Terrain => this;
        public float StepHeight => 0.6f;
        public int MaxFall => MaximumFall;
        public float FollowRange => 16;
        public bool CanOpenDoors => false;
        public bool CanFloat => false;
        public bool SwimmingNavigation => false;
        public bool FlyingNavigation => false;
        public bool InWater => false;
        public float Malus(PathNodeType type) => 0;

        public float NodeCost(Vector position, IBlock feet, IBlock floor)
        {
            Interlocked.Exchange(ref OnCost, null)?.Invoke();
            return position.Y == 65 ? 0 : -1;
        }

        public IBlock GetBlock(Vector position)
        {
            OnBlock?.Invoke();
            if (position.Y < level.DimensionType.Element.MinY)
                throw new InvalidOperationException("The search read below the level's minimum height.");
            if (!Empty && position.Y is 64 or 65)
                return BlocksRegistry.Stone;
            return BlocksRegistry.Air;
        }

        public bool IsFree(BoundingBox bounds, bool ignoreWoodenDoors = false) => true;
        public bool IsInFluid(VectorD point, bool water) => false;
    }
}
