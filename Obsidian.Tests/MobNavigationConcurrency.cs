using Obsidian.API;
using Obsidian.API.AI;
using Obsidian.API.Blocks;
using Obsidian.API.ChunkData;
using Obsidian.API.Registry.Codecs.Biomes;
using Obsidian.API.World;
using Obsidian.Entities;
using Obsidian.Entities.AI;
using Obsidian.Registries;
using Obsidian.Tests.Fakes;
using Obsidian.WorldData;
using System;
using System.Collections.Generic;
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

    // Vanilla's moveTo trims a route through a cauldron, which reads the blocks along it. Those blocks may come
    // from a plugin's chunk, so the read must not hold the navigation's completion gate: a plugin that waits for
    // another thread's Stop would otherwise never be answered.
    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task CauldronTrimmingReadsPluginChunksOutsideTheCompletionGate()
    {
        await using var context = TestServerFactory.CreateServer($"navigation-trim-gate-{Guid.NewGuid():N}");
        var (mob, chunk) = CreateCauldronMob(context.World);
        var navigation = mob.NavigationBackend;
        var to = new VectorD(8.5, 65, 2.5);
        Assert.True(navigation.TryFindPath(to, out var found, reach: 0));
        Assert.Equal(new VectorD(2.5, 65, 2.5), Assert.IsType<MobPath>(found).Nodes[0]);

        using var stopped = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        chunk.ArmCauldronRead(() =>
        {
            entered.TrySetResult();
            if (!stopped.Wait(TimeSpan.FromSeconds(10)))
                throw new TimeoutException("Stop never ran while the cauldron read waited for it.");
        });

        var moving = Task.Run(() => navigation.MoveTo(to, reach: 0));
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await Task.Run(() => mob.Navigation.Stop()).WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            stopped.Set();
        }

        Assert.True(await moving.WaitAsync(TimeSpan.FromSeconds(10)));
        var path = Assert.IsType<MobPath>(navigation.CurrentPath);
        Assert.Equal(new VectorD(2.5, 66, 2.5), path.Nodes[0]);
        Assert.Equal(NavigationStatus.Moving, mob.Navigation.Status);
    }

    // A plugin chunk that throws while a move is trimmed must leave the move it would have replaced untouched.
    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task CauldronTrimmingFailureLeavesTheCurrentMove()
    {
        await using var context = TestServerFactory.CreateServer($"navigation-trim-throw-{Guid.NewGuid():N}");
        var (mob, chunk) = CreateCauldronMob(context.World);
        var navigation = mob.NavigationBackend;
        var current = mob.Navigation.MoveToAsync(new VectorD(8.5, 65, 5.5), reach: 0);
        var currentPath = Assert.IsType<MobPath>(navigation.CurrentPath);

        var to = new VectorD(8.5, 65, 2.5);
        Assert.True(navigation.TryFindPath(to, out _, reach: 0));
        chunk.ArmCauldronRead(() => throw new InvalidOperationException("The plugin chunk failed."));
        Assert.Throws<InvalidOperationException>(() => navigation.MoveTo(to, reach: 0));

        Assert.Same(currentPath, navigation.CurrentPath);
        Assert.Equal(new Vector(8, 65, 5), navigation.TargetCell);
        Assert.Equal(NavigationStatus.Moving, mob.Navigation.Status);

        // The current move still owns its completion: following its route reaches the target.
        for (var tick = 0; navigation.IsNavigating && tick < 128; tick++)
        {
            mob.Position = currentPath.Nodes[navigation.NextNodeIndex];
            Tick(navigation);
        }
        Assert.Equal(NavigationStatus.Reached, await current);
    }

    // A zombie standing in a cauldron, on a plugin's chunk: its route's first node lies in the cauldron.
    private static (Zombie Mob, HookedChunk Chunk) CreateCauldronMob(Obsidian.WorldData.World world)
    {
        var inner = new Chunk(0, 0);
        inner.SetChunkStatus(ChunkGenStage.full);
        for (var x = 0; x < 16; x++)
        {
            for (var z = 0; z < 16; z++)
                inner.SetBlock(x, 64, z, BlocksRegistry.Stone);
        }
        inner.SetBlock(2, 65, 2, BlocksRegistry.Cauldron);
        var chunk = new HookedChunk(inner, new Vector(2, 65, 2));
        world.LoadRegionByChunk(0, 0).SetChunk(chunk);

        var mob = new Zombie { Level = world };
        mob.Position = new VectorD(2.5, 65.3125, 2.5);
        mob.InitializeAi(false);
        mob.MovementFlags = MovementFlags.OnGround;
        Assert.True(world.TrySpawnEntity(mob, hostOwned: true));
        return (mob, chunk);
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

    // A plugin's chunk: Obsidian's own chunk behind it, with one armed callback on the next read of a chosen block.
    private sealed class HookedChunk(IChunk inner, Vector hooked) : IChunk
    {
        private Action? onRead;

        internal void ArmCauldronRead(Action action) => Volatile.Write(ref onRead, action);

        public int X => inner.X;
        public int Z => inner.Z;
        public bool IsGenerated => inner.IsGenerated;
        public ChunkGenStage ChunkStatus => inner.ChunkStatus;
        public int MinY => inner.MinY;
        public int Height => inner.Height;
        public IDictionary<HeightmapType, Heightmap> Heightmaps => inner.Heightmaps;
        public ReadOnlySpan<IChunkSection> Sections => inner.Sections;

        public IBlock GetBlock(int x, int y, int z)
        {
            if (new Vector(x, y, z) == hooked)
                Interlocked.Exchange(ref onRead, null)?.Invoke();
            return inner.GetBlock(x, y, z);
        }

        public BiomeCodec GetBiome(int x, int y, int z) => inner.GetBiome(x, y, z);
        public void SetBiome(int x, int y, int z, BiomeCodec biome) => inner.SetBiome(x, y, z, biome);
        public void SetBlock(int x, int y, int z, IBlock block) => inner.SetBlock(x, y, z, block);
        public void SetLightLevel(int x, int y, int z, LightType lt, int level) => inner.SetLightLevel(x, y, z, lt, level);
        public int GetLightLevel(int x, int y, int z, LightType lt) => inner.GetLightLevel(x, y, z, lt);
        public IBlockEntity GetBlockEntity(int x, int y, int z) => inner.GetBlockEntity(x, y, z);
        public void SetBlockEntity(int x, int y, int z, IBlockEntity tileEntityData) =>
            inner.SetBlockEntity(x, y, z, tileEntityData);
        public void RemoveBlockEntity(int x, int y, int z) => inner.RemoveBlockEntity(x, y, z);
        public IReadOnlyCollection<IBlockEntity> GetBlockEntities() => inner.GetBlockEntities();
        public void SetChunkStatus(ChunkGenStage status) => inner.SetChunkStatus(status);
        public void WriteLightMaskTo(INetStreamWriter writer, LightType lt) => inner.WriteLightMaskTo(writer, lt);
        public void WriteEmptyLightMaskTo(INetStreamWriter writer, LightType lt) => inner.WriteEmptyLightMaskTo(writer, lt);
        public void WriteLightTo(INetStreamWriter writer, LightType lt) => inner.WriteLightTo(writer, lt);
        public IChunk Clone(int x, int z) => inner.Clone(x, z);
    }
}
