using Obsidian.API;
using Obsidian.API.AI;
using Obsidian.API.Blocks;
using Obsidian.API.ChunkData;
using Obsidian.API.World;
using Obsidian.Entities;
using Obsidian.Entities.AI;
using Obsidian.Registries;
using Obsidian.Tests.Fakes;
using Obsidian.WorldData;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Xunit;

namespace Obsidian.Tests;

public sealed class NavigationRobustness
{
    [Fact]
    public async Task PublicEntityRequestFollowsLivePositionUntilStopped()
    {
        await using var context = TestServerFactory.CreateServer($"navigation-follow-{Guid.NewGuid():N}");
        PrepareGround(context.World);
        var mob = CreateMob(context.World);
        var target = CreateMob(context.World, new VectorD(9.5, 65, 0.5));
        var navigation = Assert.IsType<Navigator>(mob.Navigator);
#pragma warning disable CS0618 // Exercises the legacy adapter's live-follow contract.
        INavigator adapter = navigation;
#pragma warning restore CS0618
        adapter.NavigateTo(target);
        Assert.True(navigation.IsNavigating);

        // A target in a new cell is searched for again at most once every 10 navigation ticks.
        var first = adapter.TargetLocation;
        target.Position = new VectorD(12.5, 65, 0.5);
        for (var tick = 1; tick < 10; tick++)
        {
            navigation.Tick();
            Assert.Equal(first, adapter.TargetLocation);
        }
        navigation.Tick();

        Assert.Same(target, adapter.Target);
        Assert.Equal(target.Position, adapter.TargetLocation);
        var path = Assert.IsType<MobPath>(navigation.CurrentPath);
        Assert.True(path.Nodes[^1].X > 10);

        navigation.Stop();
        target.Position = new VectorD(15.5, 65, 0.5);
        navigation.Tick();
        Assert.False(navigation.IsNavigating);
        Assert.Null(navigation.CurrentPath);
    }

    [Fact]
    public async Task PublicEntityRequestIssuedInTheAirIsRetriedAfterLanding()
    {
        await using var context = TestServerFactory.CreateServer($"navigation-airborne-{Guid.NewGuid():N}");
        PrepareGround(context.World);
        var mob = CreateMob(context.World);
        var target = CreateMob(context.World, new VectorD(9.5, 65, 0.5));
        var navigation = Assert.IsType<Navigator>(mob.Navigator);
#pragma warning disable CS0618 // Exercises the legacy adapter's airborne retry contract.
        INavigator adapter = navigation;
#pragma warning restore CS0618

        mob.MovementFlags = MovementFlags.None;
        adapter.NavigateTo(target);
        Assert.False(navigation.IsNavigating);
        Assert.Same(target, adapter.Target);

        mob.MovementFlags = MovementFlags.OnGround;
        for (var tick = 0; tick < 10 && !navigation.IsNavigating; tick++)
            navigation.Tick();

        Assert.True(navigation.IsNavigating);
        Assert.True(Assert.IsType<MobPath>(navigation.CurrentPath).Nodes[^1].X > 7);
    }

    [Fact]
    public async Task PublicEntityRequestThrottlesSearchesAfterItsPathFinishes()
    {
        await using var context = TestServerFactory.CreateServer($"navigation-finished-{Guid.NewGuid():N}");
        PrepareGround(context.World);
        var mob = CreateMob(context.World);
        var target = CreateMob(context.World, new VectorD(1.5, 65, 0.5));
        var navigation = Assert.IsType<Navigator>(mob.Navigator);
#pragma warning disable CS0618 // Exercises the legacy adapter's follow-search throttle.
        INavigator adapter = navigation;
#pragma warning restore CS0618
        adapter.NavigateTo(target);
        for (var tick = 0; tick < 10 && navigation.NextNodeIndex < navigation.CurrentPath?.Nodes.Count; tick++)
            navigation.Tick();
        var finished = Assert.IsType<MobPath>(navigation.CurrentPath);
        Assert.Equal(finished.Nodes.Count, navigation.NextNodeIndex);

        // A finished path can't be reused, so moving within the cell searches again, at most once every 10 ticks.
        var searches = 0;
        for (var tick = 1; tick <= 20; tick++)
        {
            var before = adapter.TargetLocation;
            target.Position = new VectorD(1.5 + tick * 0.01, 65, 0.5);
            navigation.Tick();
            if (adapter.TargetLocation != before)
                searches++;
        }
        Assert.InRange(searches, 1, 2);
    }

    [Fact]
    public async Task FailedEntityReplacementRetainsCompletePreviousRequest()
    {
        await using var context = TestServerFactory.CreateServer($"navigation-request-{Guid.NewGuid():N}");
        PrepareGround(context.World);
        var mob = CreateMob(context.World);
        var original = CreateMob(context.World, new VectorD(9.5, 65, 0.5));
        var replacement = CreateMob(context.World, new VectorD(12.5, 65, 0.5));
        var navigation = Assert.IsType<Navigator>(mob.Navigator);
        Assert.True(navigation.MoveTo(original, 0));
        var originalPath = navigation.CurrentPath;

        mob.MovementFlags = MovementFlags.None;
        Assert.False(navigation.MoveTo(replacement));

        Assert.Same(original, navigation.Target);
        Assert.Equal(TargetType.Entity, navigation.TargetType);
        Assert.Equal(original.Position, navigation.TargetLocation);
        Assert.Same(originalPath, navigation.CurrentPath);

        // The retained reach and destination must also survive a later terrain recomputation.
        mob.MovementFlags = MovementFlags.OnGround;
        context.World.LevelData.GameTime = 100;
        navigation.RecomputePath();
        var recomputed = Assert.IsType<MobPath>(navigation.CurrentPath);
        Assert.Equal(original.Position, recomputed.Nodes[^1]);
        Assert.True(recomputed.ReachedTarget);
    }

    [Fact]
    public async Task ThrowingPluginPathCostDoesNotDropOtherMobsInvalidations()
    {
        await using var context = TestServerFactory.CreateServer($"navigation-errors-{Guid.NewGuid():N}");
        var world = context.World;
        PrepareGround(world);
        var failing = new ThrowingPathMob
        {
            Level = world,
            Position = new VectorD(0.5, 65, 0.5),
            EntityId = 1
        };
        failing.InitializeAi(false);
        failing.MovementFlags = MovementFlags.OnGround;
        Assert.True(world.TrySpawnEntity(failing, hostOwned: true));
        var healthy = CreateMob(world);
        healthy.EntityId = 2;
        Assert.True(world.TrySpawnEntity(healthy, hostOwned: true));
        Assert.True(failing.EntityId < healthy.EntityId);
        var failingNavigation = Assert.IsType<Navigator>(failing.Navigator);
        var healthyNavigation = Assert.IsType<Navigator>(healthy.Navigator);
        var target = new VectorD(9.5, 65, 0.5);
        Assert.True(failingNavigation.MoveTo(target, 0));
        Assert.True(healthyNavigation.MoveTo(target, 0));
        var original = Assert.IsType<MobPath>(healthyNavigation.CurrentPath);
        Assert.All(original.Nodes, node => Assert.Equal(0.5, node.Z));

        failing.ThrowOnPathCost = true;
        world.LevelData.GameTime = 100;
        for (var y = 65; y <= 67; y++)
            await world.SetBlockAsync(new Vector(4, y, 0), BlocksRegistry.Stone);
        await world.RunQueuedEntityActionsAsync();

        var detour = Assert.IsType<MobPath>(healthyNavigation.CurrentPath);
        Assert.True(detour.ReachedTarget);
        Assert.Contains(detour.Nodes, node => node.Z != 0.5);
        Assert.Equal(target, detour.Nodes[^1]);
    }

    [Fact]
    public async Task PluginTerrainPathsOnlyUseEdgesItsBodyPermits()
    {
        await using var context = TestServerFactory.CreateServer($"navigation-surfaces-{Guid.NewGuid():N}");
        var body = new FractionalSurfaceBody(context.World);
        var finder = new PathFinder(body);
        var path = Assert.IsType<MobPath>(finder.FindPath(new VectorD(4.5, 65, 1.5), 0));
        Assert.True(path.ReachedTarget);

        // Vanilla's nodes are whole cells, so a fractional surface can't move one. Each emitted edge must still be
        // one the plugin's terrain and body actually permitted.
        var evaluator = new GroundNodeEvaluator(body);
        evaluator.Prepare();
        var node = evaluator.Start();
        Assert.Equal(path.Nodes[0], node.Position);
        var neighbors = new List<PathNode>();
        for (var index = 1; index < path.Nodes.Count; index++)
        {
            evaluator.GetNeighbors(node, neighbors);
            node = Assert.Single(neighbors, neighbor => neighbor.Position == path.Nodes[index]);
        }
    }

    private static Zombie CreateMob(World world, VectorD? position = null)
    {
        var mob = new Zombie { Level = world, Position = position ?? new VectorD(0.5, 65, 0.5) };
        mob.InitializeAi(false);
        mob.MovementFlags = MovementFlags.OnGround;
        return mob;
    }

    private static void PrepareGround(World world)
    {
        for (var x = -1; x <= 1; x++)
        {
            for (var z = -1; z <= 1; z++)
            {
                var chunk = new Chunk(x, z);
                chunk.SetChunkStatus(ChunkGenStage.full);
                world.LoadRegionByChunk(x, z).SetChunk(chunk);
            }
        }
        for (var x = -8; x <= 24; x++)
        {
            for (var z = -8; z <= 8; z++)
                world.GetLoadedChunk(x >> 4, z >> 4)!.SetBlock(x & 15, 64, z & 15, BlocksRegistry.Stone);
        }
    }

    private sealed class ThrowingPathMob : Zombie
    {
        public bool ThrowOnPathCost { get; set; }

        protected internal override float GetPathCost(Vector position, IBlock feet, IBlock floor)
        {
            if (ThrowOnPathCost)
                throw new InvalidOperationException("Plugin path cost failed.");
            return base.GetPathCost(position, feet, floor);
        }
    }

    // Plugin terrain may supply its own clearance and costs. These two approaches accept different heights
    // in cell (1,65,1), first from the upper route and then more cheaply from the lower route.
#pragma warning disable CS0618 // Exercises terrain supplied through the legacy path-search contract.
    private sealed class FractionalSurfaceBody(ILevel level) : IPathBody, IPathTerrain
#pragma warning restore CS0618
    {
        public VectorD Position => new(0.5, 65, 0.5);
        public EntityDimension Dimension => new() { Width = 0.6f, Height = 1.8f };
        public ILevel Level => level;
        public IPathTerrain Terrain => this;
        public float StepHeight => 0.6f;
        public int MaxFall => 3;
        public float FollowRange => 16;
        public bool CanOpenDoors => false;
        public bool CanFloat => false;
        public bool SwimmingNavigation => false;
        public bool FlyingNavigation => false;
        public bool InWater => false;
        public float Malus(PathNodeType type) => 0;

        public float NodeCost(Vector position, IBlock feet, IBlock floor) => position switch
        {
            (0, 65, 0) => 0,
            (1, 65, 0) => 1.8f,
            (0, 64, 1) => 0,
            (>= 1 and <= 4, 65, 1) => 0,
            _ => -1
        };

        public IBlock GetBlock(Vector position) => position switch
        {
            (1, 65, 1) => BlocksRegistry.HoneyBlock,
            (0, 64, 0) or (1, 64, 0) or (0, 63, 1) => BlocksRegistry.Stone,
            (>= 1 and <= 4, 64, 1) => BlocksRegistry.Stone,
            _ => BlocksRegistry.Air
        };

        public bool IsFree(BoundingBox bounds, bool ignoreWoodenDoors = false)
        {
            var spansX = bounds.Max.X - bounds.Min.X > Dimension.Width + 0.01;
            var spansZ = bounds.Max.Z - bounds.Min.Z > Dimension.Width + 0.01;
            return !spansX || !spansZ;
        }

        public bool IsInFluid(VectorD point, bool water) => false;
    }
}
