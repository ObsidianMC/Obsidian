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

    // A flying step's clearance spans both endpoints as they are. Raising the lower endpoint first would skip the
    // obstacle below the diagonal from (0,65,0) to (1,66,0).
    [Fact]
    public async Task PluginFlyingPathsCheckTheWholeDiagonalBetweenNodes()
    {
        await using var context = TestServerFactory.CreateServer($"navigation-plugin-flight-{Guid.NewGuid():N}");
        var body = new PluginVolumeBody(context.World, flying: true)
        {
            Obstacle = new BoundingBox(new VectorD(1, 65.2, 0.4), new VectorD(1.1, 65.5, 0.6)),
        };
        var path = Assert.IsType<MobPath>(new PathFinder(body).FindPath(new VectorD(1.5, 66, 0.5), 0));

        Assert.True(path.ReachedTarget);
        Assert.Equal(new VectorD(0.5, 65, 0.5), path.Nodes[0]);
        Assert.Equal(new VectorD(1.5, 66, 0.5), path.Nodes[^1]);
        for (var index = 1; index < path.Nodes.Count; index++)
        {
            var from = body.Dimension.CreateBBFromPosition(path.Nodes[index - 1]);
            var to = body.Dimension.CreateBBFromPosition(path.Nodes[index]);
            Assert.True(body.IsFree(new BoundingBox(VectorD.Min(from.Min, to.Min), VectorD.Max(from.Max, to.Max))),
                $"The step to {path.Nodes[index]} passes the plugin's obstacle.");
        }
    }

    // A swimming body's terrain may say a point is not water although its block is. Those points stay off the path.
    [Fact]
    public async Task PluginSwimmingPathsStayInThePluginTerrainsWater()
    {
        await using var context = TestServerFactory.CreateServer($"navigation-plugin-swim-{Guid.NewGuid():N}");
        var body = new PluginVolumeBody(context.World, flying: false)
        {
            Dry = point => point is { X: 2.5, Y: 65, Z: 0.5 },
        };
        var path = Assert.IsType<MobPath>(new PathFinder(body).FindPath(new VectorD(4.5, 65, 0.5), 0));

        Assert.True(path.ReachedTarget);
        Assert.Equal(new VectorD(4.5, 65, 0.5), path.Nodes[^1]);
        Assert.All(path.Nodes, node => Assert.True(body.IsInFluid(node, water: true), $"{node} is not water."));
    }

    [Fact]
    public async Task PluginTerrainPathsOnlyUseEdgesItsBodyPermits()
    {
        await using var context = TestServerFactory.CreateServer($"navigation-surfaces-{Guid.NewGuid():N}");
        var body = new FractionalSurfaceBody(context.World);
        var finder = new PathFinder(body);
        var path = Assert.IsType<MobPath>(finder.FindPath(new VectorD(4.5, 65, 1.5), 0));
        Assert.True(path.ReachedTarget);

        Assert.Equal(body.Position, path.Nodes[0]);
        for (var index = 1; index < path.Nodes.Count; index++)
        {
            var previous = path.Nodes[index - 1];
            var next = path.Nodes[index];
            Assert.True(body.Terrain.IsFree(body.Dimension.CreateBBFromPosition(next), body.CanOpenDoors));

            // Ask the plugin directly, independently of the evaluator that produced the route.
            var raisedFrom = new VectorD(previous.X, Math.Max(previous.Y, next.Y), previous.Z);
            var raisedTo = new VectorD(next.X, raisedFrom.Y, next.Z);
            var fromBounds = body.Dimension.CreateBBFromPosition(raisedFrom);
            var toBounds = body.Dimension.CreateBBFromPosition(raisedTo);
            var passage = new BoundingBox(
                VectorD.Min(fromBounds.Min, toBounds.Min),
                VectorD.Max(fromBounds.Max, toBounds.Max));
            Assert.True(body.Terrain.IsFree(passage, body.CanOpenDoors), $"Forbidden edge: {previous} -> {next}");
        }
    }

    [Theory(Timeout = TestServerFactory.TestTimeout)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ImmobilisedVolumeMoveCompletesStuck(bool swimming)
    {
        await using var context = TestServerFactory.CreateServer($"navigation-volume-stuck-{Guid.NewGuid():N}");
        PrepareGround(context.World);
        if (swimming)
        {
            var chunk = context.World.GetLoadedChunk(0, 0)!;
            for (var x = 0; x < 16; x++)
            {
                for (var z = 0; z < 16; z++)
                {
                    for (var y = 65; y <= 68; y++)
                        chunk.SetBlock(x, y, z, BlocksRegistry.Water);
                }
            }
        }

        PathfinderMob mob = swimming
            ? new Cod { Level = context.World }
            : new Parrot { Level = context.World };
        mob.Position = new VectorD(2.5, 65, 2.5);
        mob.InitializeAi(false);
        var control = Assert.IsType<VolumeMoveControl>(mob.MoveControl);
        Assert.Equal(swimming, mob.InWater);
        var start = mob.Position;
        var move = mob.Navigation.MoveToAsync(new VectorD(10.5, 65, 2.5), reach: 0);
        Assert.False(move.IsCompleted);

        // Run navigation and controls, holding the entity in place as an immobilising plugin would.
        for (var tick = 0; tick < 102 && !move.IsCompleted; tick++)
        {
            context.World.LevelData.GameTime++;
            mob.NavigationBackend.Tick();
            mob.NavigationBackend.CompleteTick();
            control.Tick();
        }

        Assert.Equal(start, mob.Position);
        Assert.True(move.IsCompleted);
        Assert.Equal(NavigationStatus.Stuck, await move);
        Assert.False(mob.NavigationBackend.IsNavigating);
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task ForwardStrafeUsesRawInputAfterQuarterSpeedAcceleration()
    {
        await using var context = TestServerFactory.CreateServer($"navigation-strafe-input-{Guid.NewGuid():N}");
        PrepareGround(context.World);
        var mob = CreateMob(context.World);
        mob.Yaw = 0;

        mob.Controls.Strafe(1, 0);
        mob.MoveControl.Tick();

        // Vanilla restores raw STRAFE inputs after setSpeed: on ordinary ground an adult zombie's
        // 0.0575 control speed produces 0.05635 forward acceleration after the 0.98 input factor.
        var acceleration = mob.MoveControl.Acceleration;
        Assert.Equal(0, acceleration.X);
        Assert.Equal(0, acceleration.Y);
        Assert.Equal(0.05635, acceleration.Z, precision: 7);
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task IdleSwimmingControlDoesNotSeedZeroSpeedNavigationTimeout()
    {
        await using var context = TestServerFactory.CreateServer($"navigation-idle-swim-{Guid.NewGuid():N}");
        PrepareGround(context.World);
        var chunk = context.World.GetLoadedChunk(0, 0)!;
        for (var x = 0; x <= 12; x++)
            chunk.SetBlock(x, 65, 2, BlocksRegistry.Water);
        var mob = new Cod { Level = context.World, Position = new VectorD(2.5, 65, 2.5) };
        mob.InitializeAi(false);
        var control = Assert.IsType<VolumeMoveControl>(mob.MoveControl);
        Assert.True(mob.InWater);

        // Establish a positive speed, then stop and tick the waiting swimming control. Vanilla's fish control stores a
        // speed only while navigation follows a path, so the speed comes from a navigated move.
        var first = mob.Navigation.MoveToAsync(new VectorD(4.5, 65, 2.5), reach: 0);
        mob.NavigationBackend.Tick();
        mob.NavigationBackend.CompleteTick();
        control.Tick();
        Assert.True(control.Speed > 0);
        Assert.True(control.Acceleration.MagnitudeSquared() > 0);
        mob.Navigation.Stop();
        Assert.Equal(NavigationStatus.Cancelled, await first);
        control.Tick();

        var move = mob.Navigation.MoveToAsync(new VectorD(10.5, 65, 2.5), speed: 0, reach: 0);
        mob.NavigationBackend.Tick();
        mob.NavigationBackend.CompleteTick();
        Assert.False(move.IsCompleted);
        control.Tick();
        // A stale positive speed would have cached a node timeout on the first navigation tick. Advance
        // game time without reaching the separate 100-navigation-tick displacement check.
        context.World.LevelData.GameTime = 1000;
        mob.NavigationBackend.Tick();
        mob.NavigationBackend.CompleteTick();
        Assert.False(move.IsCompleted);
        Assert.Equal(NavigationStatus.Moving, mob.Navigation.Status);

        mob.Navigation.Stop();
        Assert.Equal(NavigationStatus.Cancelled, await move);
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task NavigationAfterStrafeCachesQuarterSpeedNodeTimeout()
    {
        await using var context = TestServerFactory.CreateServer($"navigation-strafe-timeout-{Guid.NewGuid():N}");
        PrepareGround(context.World);
        var mob = CreateMob(context.World);
        mob.Controls.Strafe(1, 0);
        mob.MoveControl.Tick();

        var move = mob.Navigation.MoveToAsync(new VectorD(9.5, 65, 0.5), reach: 0);
        mob.NavigationBackend.Tick();
        mob.NavigationBackend.CompleteTick();
        // Vanilla MoveControl.strafe sets a 0.25 modifier. PathNavigation caches distance / speed * 20,
        // then allows three times that limit. The first pending node is one block away.
        var timeout = 3 * 20 / (mob.MovementSpeed * 0.25f);
        mob.MoveControl.Tick();
        context.World.LevelData.GameTime = (long)Math.Floor(timeout);
        mob.NavigationBackend.Tick();
        mob.NavigationBackend.CompleteTick();
        Assert.False(move.IsCompleted);

        context.World.LevelData.GameTime++;
        mob.NavigationBackend.Tick();
        mob.NavigationBackend.CompleteTick();
        Assert.True(move.IsCompleted);
        Assert.Equal(NavigationStatus.Stuck, await move);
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

    // A plugin's flier in open air, or swimmer in open water, whose terrain adds an obstacle or dry points of its own.
#pragma warning disable CS0618 // Exercises terrain supplied through the legacy path-search contract.
    private sealed class PluginVolumeBody(ILevel level, bool flying) : IPathBody, IPathTerrain
#pragma warning restore CS0618
    {
        internal BoundingBox? Obstacle;
        internal Func<VectorD, bool> Dry = _ => false;
        public VectorD Position => new(0.5, 65, 0.5);
        public EntityDimension Dimension => new() { Width = 0.6f, Height = 1.8f };
        public ILevel Level => level;
        public IPathTerrain Terrain => this;
        public float StepHeight => 0.6f;
        public int MaxFall => 3;
        public float FollowRange => 16;
        public bool CanOpenDoors => false;
        public bool CanFloat => false;
        public bool SwimmingNavigation => !flying;
        public bool FlyingNavigation => flying;
        public bool InWater => !flying;
        public float Malus(PathNodeType type) => type == PathNodeType.BLOCKED ? -1 : 0;
        public float NodeCost(Vector position, IBlock feet, IBlock floor) => 0;

        public IBlock GetBlock(Vector position) =>
            !flying && position.Y is >= 60 and <= 70 ? BlocksRegistry.Water : BlocksRegistry.Air;

        public bool IsFree(BoundingBox bounds, bool ignoreWoodenDoors = false) =>
            Obstacle is not BoundingBox obstacle
            || bounds.Max.X <= obstacle.Min.X || bounds.Min.X >= obstacle.Max.X
            || bounds.Max.Y <= obstacle.Min.Y || bounds.Min.Y >= obstacle.Max.Y
            || bounds.Max.Z <= obstacle.Min.Z || bounds.Min.Z >= obstacle.Max.Z;

        public bool IsInFluid(VectorD point, bool water) => !flying && water && !Dry(point);
    }
}
