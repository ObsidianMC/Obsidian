using Obsidian.API;
using Obsidian.API.AI;
using Obsidian.API.ChunkData;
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

public sealed class MobNavigationApi
{
    private static readonly VectorD destination = new(10.5, 65, 2.5);

    [Theory(Timeout = TestServerFactory.TestTimeout)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StopOrReplacementCancelsThePendingMove(bool replace)
    {
        await using var context = TestServerFactory.CreateServer($"navigation-stop-{Guid.NewGuid():N}");
        var mob = CreateMob(context.World);
        var navigation = mob.Navigation;
        var move = navigation.MoveToAsync(destination);
        Assert.False(move.IsCompleted);

        if (replace)
            Assert.True(navigation.MoveTo(destination + new VectorD(0, 0, 3), speed: 0.8f));
        else
            navigation.Stop();

        Assert.Equal(NavigationStatus.Cancelled, await move);
        Assert.Equal(replace ? NavigationStatus.Moving : NavigationStatus.Idle, navigation.Status);
    }

    [Theory(Timeout = TestServerFactory.TestTimeout)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OverlappingAsyncMovesKeepBothResultsValid(bool consumeNewestFirst)
    {
        await using var context = TestServerFactory.CreateServer($"navigation-overlap-{Guid.NewGuid():N}");
        var mob = CreateMob(context.World);
        var first = mob.Navigation.MoveToAsync(destination);
        var second = mob.Navigation.MoveToAsync(destination + new VectorD(0, 0, 3));

        Assert.True(first.IsCompleted);
        Assert.False(second.IsCompleted);
        FollowPath(mob);

        if (consumeNewestFirst)
        {
            Assert.Equal(NavigationStatus.Reached, await second);
            Assert.Equal(NavigationStatus.Cancelled, await first);
        }
        else
        {
            Assert.Equal(NavigationStatus.Cancelled, await first);
            Assert.Equal(NavigationStatus.Reached, await second);
        }
    }

    [Theory(Timeout = TestServerFactory.TestTimeout)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RemovalOrLevelChangeCancelsThePendingMove(bool changeLevel)
    {
        await using var context = TestServerFactory.CreateServer($"navigation-lifecycle-{Guid.NewGuid():N}");
        await using var next = TestServerFactory.CreateServer($"navigation-level-{Guid.NewGuid():N}");
        var mob = CreateMob(context.World);
        var move = mob.Navigation.MoveToAsync(destination);
        Assert.False(move.IsCompleted);

        if (changeLevel)
        {
            mob.Level = next.World;
            mob.InitializeAi(false);
        }
        else
        {
            await mob.RemoveAsync();
        }

        Assert.Equal(NavigationStatus.Cancelled, await move);
        Assert.Null(mob.Navigation.Path);
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task ConcurrentStartsAndStopNeverLoseAPendingCompletion()
    {
        await using var context = TestServerFactory.CreateServer($"navigation-race-{Guid.NewGuid():N}");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var resume = new ManualResetEventSlim();
        var mob = new BlockingSearchZombie(entered, resume) { Level = context.World };
        CreateMob(context.World, mob);
        mob.BlockNextSearch();

        // Pause the first thread inside a path-cost callback. The second must be able to stop and start:
        // no plugin callback runs under the transition lock, and the later commit cancels its predecessor.
        var starting = Task.Run(() => mob.Navigation.MoveToAsync(destination));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        try
        {
            await Task.Run(mob.Navigation.Stop).WaitAsync(TimeSpan.FromSeconds(10));
            var second = mob.Navigation.MoveToAsync(destination + new VectorD(0, 0, 3));
            Assert.False(second.IsCompleted);

            resume.Set();
            var first = await starting;
            Assert.Equal(NavigationStatus.Cancelled, await second.AsTask().WaitAsync(TimeSpan.FromSeconds(10)));

            mob.Navigation.Stop();
            Assert.Equal(NavigationStatus.Cancelled, await first);
            Assert.Equal(NavigationStatus.Idle, mob.Navigation.Status);
        }
        finally
        {
            resume.Set();
            await starting;
        }
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task AutomaticLegacyFollowReplacementCancelsAPendingAsyncMove()
    {
        await using var context = TestServerFactory.CreateServer($"navigation-follow-race-{Guid.NewGuid():N}");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var resume = new ManualResetEventSlim();
        var mob = new BlockingSearchZombie(entered, resume) { Level = context.World };
        CreateMob(context.World, mob);
        var target = new Zombie { Level = context.World, Position = destination, Health = 20 };
        var navigation = mob.NavigationBackend;
#pragma warning disable CS0618 // Verifies the legacy adapter's automatic replacement of the new API's move.
        INavigator legacy = navigation;
#pragma warning restore CS0618
        legacy.NavigateTo(target);
        target.Position += new VectorD(0, 0, 3);
        for (var tick = 1; tick < 10; tick++)
            Tick(navigation);
        mob.BlockNextSearch();

        // An automatic search runs outside the transition lock. A move accepted meanwhile must be cancelled
        // when that search commits, with completion delivered after the navigation tick.
        var following = Task.Run(() => Tick(navigation));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        try
        {
            var move = mob.Navigation.MoveToAsync(destination);
            Assert.False(move.IsCompleted);

            resume.Set();
            await following;

            Assert.Equal(NavigationStatus.Cancelled, await move.AsTask().WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.Same(target, navigation.Target);
            Assert.Equal(target.Position, navigation.TargetLocation);
            Assert.Equal(NavigationStatus.Moving, mob.Navigation.Status);
        }
        finally
        {
            resume.Set();
            await following;
        }
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task LegacyFollowDoesNotRestartAfterStuckDetection()
    {
        await using var context = TestServerFactory.CreateServer($"navigation-follow-stuck-{Guid.NewGuid():N}");
        var mob = CreateMob(context.World);
        var target = new Zombie { Level = context.World, Position = destination, Health = 20 };
        var navigation = mob.NavigationBackend;
#pragma warning disable CS0618 // Stuck detection must stop following for existing plugins too.
        INavigator legacy = navigation;
#pragma warning restore CS0618
        legacy.NavigateTo(target);
        Assert.True(navigation.IsNavigating);

        for (var tick = 0; navigation.IsNavigating && tick < 102; tick++)
            Tick(navigation);
        Assert.Equal(NavigationStatus.Stuck, mob.Navigation.Status);

        target.Position += new VectorD(0, 0, 3);
        for (var tick = 0; tick < 10; tick++)
            Tick(navigation);

        Assert.Equal(NavigationStatus.Stuck, mob.Navigation.Status);
        Assert.False(navigation.IsNavigating);
        Assert.Null(mob.Navigation.Path);
    }

    private sealed class BlockingSearchZombie(TaskCompletionSource entered, ManualResetEventSlim resume) : Zombie
    {
        private int blockNext;

        internal void BlockNextSearch() => blockNext = 1;

        protected internal override float GetPathCost(Vector position, IBlock feet, IBlock floor)
        {
            if (Interlocked.Exchange(ref blockNext, 0) == 1)
            {
                entered.SetResult();
                if (!resume.Wait(TimeSpan.FromSeconds(10)))
                    throw new TimeoutException("The concurrent navigation operation did not finish.");
            }

            return base.GetPathCost(position, feet, floor);
        }
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task TokenCancellationCompletesAndStopsFollowingOnTheNextTick()
    {
        await using var context = TestServerFactory.CreateServer($"navigation-token-{Guid.NewGuid():N}");
        var mob = CreateMob(context.World);
        using var cancellation = new CancellationTokenSource();
        var move = mob.Navigation.MoveToAsync(destination, cancellationToken: cancellation.Token);
        Assert.False(move.IsCompleted);

        await Task.Run(cancellation.Cancel);
        Assert.Equal(NavigationStatus.Cancelled, await move);
        Tick(mob.NavigationBackend);

        Assert.Equal(NavigationStatus.Idle, mob.Navigation.Status);
        Assert.Null(mob.Navigation.Path);

        // Cancellation of the old token must not stop a request made after consuming its result.
        var next = mob.Navigation.MoveToAsync(destination);
        Tick(mob.NavigationBackend);
        Assert.False(next.IsCompleted);
        mob.Navigation.Stop();
        Assert.Equal(NavigationStatus.Cancelled, await next);
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task CompletionIsPublishedAfterTickAndAContinuationCanMoveAgain()
    {
        await using var context = TestServerFactory.CreateServer($"navigation-continuation-{Guid.NewGuid():N}");
        var mob = CreateMob(context.World);
        var navigation = mob.NavigationBackend;
        var move = mob.Navigation.MoveToAsync(mob.Position, reach: 0);
        var continued = ContinueWithAnotherMove(mob, move);

        navigation.Tick();
        Assert.False(move.IsCompleted);
        Assert.False(continued.IsCompleted);
        navigation.CompleteTick();

        Assert.Equal(NavigationStatus.Reached, await continued);
        Assert.Equal(NavigationStatus.Moving, mob.Navigation.Status);
        Assert.Equal(destination, navigation.TargetLocation);
    }

    private static async Task<NavigationStatus> ContinueWithAnotherMove(
        Zombie mob,
        ValueTask<NavigationStatus> move)
    {
        var result = await move;
        Assert.True(mob.Navigation.MoveTo(destination));
        return result;
    }

    [Theory(Timeout = TestServerFactory.TestTimeout)]
    [InlineData(NavigationStatus.Reached)]
    [InlineData(NavigationStatus.Partial)]
    [InlineData(NavigationStatus.Stuck)]
    public async Task AsyncMoveReturnsTheNavigatorsTerminalState(NavigationStatus expected)
    {
        await using var context = TestServerFactory.CreateServer($"navigation-result-{Guid.NewGuid():N}");
        var mob = CreateMob(context.World);
        var target = expected == NavigationStatus.Partial ? new VectorD(60.5, 65, 2.5) : destination;
        var move = mob.Navigation.MoveToAsync(target, reach: 0);
        Assert.False(move.IsCompleted);

        if (expected == NavigationStatus.Stuck)
        {
            for (var i = 0; mob.NavigationBackend.IsNavigating && i < 102; i++)
                Tick(mob.NavigationBackend);
        }
        else
        {
            FollowPath(mob);
        }

        Assert.Equal(expected, await move);
        Assert.Equal(expected, mob.Navigation.Status);
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task ConsumedMovesReuseCompletionWithoutAllocating()
    {
        await using var context = TestServerFactory.CreateServer($"navigation-reuse-{Guid.NewGuid():N}");
        // A body without pathfinding finishes NoPath without allocating a search. This isolates completion costs.
        IMobNavigation navigation = new Mob { Level = context.World }.Navigation;
        for (var i = 0; i < 100; i++)
            Assert.Equal(NavigationStatus.NoPath, await navigation.MoveToAsync(destination));

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1000; i++)
            await navigation.MoveToAsync(destination);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task RulesChangeTheNextSearchAndPathSnapshotsAreReadOnly()
    {
        await using var context = TestServerFactory.CreateServer($"navigation-rules-{Guid.NewGuid():N}");
        var mob = CreateMob(context.World);
        var navigation = mob.Navigation;
        var builder = new AiBuilder(mob);
        Assert.Same(navigation.Rules, builder.Navigation);
        var walkable = PathNodeMapping.ToPublic(PathType.WALKABLE);
        var originalMalus = navigation.Rules.GetMalus(walkable);

        var original = Assert.IsType<NavigationPath>(navigation.FindPath(destination, reach: 0));
        Assert.True(original.ReachedTarget);
        navigation.Rules.SetMalus(walkable, -1);
        var blocked = navigation.FindPath(destination, reach: 0);
        Assert.True(blocked is null || !blocked.ReachedTarget);
        Assert.True(original.ReachedTarget);

        navigation.Rules.SetMalus(walkable, originalMalus);
        var restored = Assert.IsType<NavigationPath>(navigation.FindPath(destination, reach: 0));
        Assert.True(restored.ReachedTarget);
        var nodes = Assert.IsAssignableFrom<IList<VectorD>>(restored.Nodes);
        Assert.Throws<NotSupportedException>(() => nodes[0] = destination);

        navigation.Rules.MaxFall = 1;
        navigation.Rules.CanFloat = true;
        navigation.Rules.CanOpenDoors = true;
        Assert.Equal(1, mob.PathBody.MaxFall);
        Assert.True(mob.PathBody.CanFloat);
        Assert.True(mob.PathBody.CanOpenDoors);
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task LegacyNavigatorStillDrivesTheMobAndControlsForwardRequests()
    {
        await using var context = TestServerFactory.CreateServer($"navigation-legacy-{Guid.NewGuid():N}");
        var mob = CreateMob(context.World);
#pragma warning disable CS0618 // Verifies compatibility for existing plugin calls.
        INavigator legacy = ((IEntity)mob).Navigator!;
        legacy.NavigateTo(destination);
#pragma warning restore CS0618
        Assert.Equal(NavigationStatus.Moving, mob.Navigation.Status);
        Tick(mob.NavigationBackend);
        mob.MoveControl.Tick();
        Assert.True(mob.MoveControl.Acceleration.MagnitudeSquared() > 0);

        mob.Controls.Strafe(1, 0);
        Assert.True(mob.MoveControl.IsStrafing);
        mob.Controls.Jump();
        Assert.True(mob.JumpControl.Consume());
        mob.Controls.MoveTo(destination);
        mob.MoveControl.Tick();
        Assert.True(mob.MoveControl.Acceleration.MagnitudeSquared() > 0);
        mob.Controls.LookAt(destination);
        mob.LookControl.Tick();
        Assert.NotEqual(0, mob.LookControl.HeadYaw);
    }

    internal static Zombie CreateMob(World world, Zombie mob = null)
    {
        var chunk = new Chunk(0, 0);
        chunk.SetChunkStatus(ChunkGenStage.full);
        world.LoadRegionByChunk(0, 0).SetChunk(chunk);
        for (var x = 0; x < 16; x++)
        {
            for (var z = 0; z < 16; z++)
                chunk.SetBlock(x, 64, z, BlocksRegistry.Stone);
        }

        mob ??= new Zombie { Level = world };
        mob.Position = new VectorD(2.5, 65, 2.5);
        mob.InitializeAi(false);
        mob.MovementFlags = MovementFlags.OnGround;
        Assert.True(world.TrySpawnEntity(mob, hostOwned: true));
        return mob;
    }

    private static void FollowPath(Zombie mob)
    {
        var navigation = mob.NavigationBackend;
        for (var i = 0; navigation.IsNavigating && i < 128; i++)
        {
            var path = navigation.CurrentPath!;
            mob.Position = path.Nodes[navigation.NextNodeIndex];
            Tick(navigation);
        }

        Assert.False(navigation.IsNavigating);
    }

    private static void Tick(Navigator navigation)
    {
        navigation.Tick();
        navigation.CompleteTick();
    }
}
