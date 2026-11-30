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
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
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

    [Theory(Timeout = TestServerFactory.TestTimeout)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AutomaticLegacyFollowSearchCannotReplaceANewerAsyncMove(bool failSearch)
    {
        await using var context = TestServerFactory.CreateServer($"navigation-follow-race-{Guid.NewGuid():N}");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var resume = new ManualResetEventSlim();
        var mob = new BlockingSearchZombie(entered, resume) { Level = context.World };
        CreateMob(context.World, mob);
        var target = new Zombie { Level = context.World, Position = destination, Health = 20 };
        var navigation = mob.NavigationBackend;
#pragma warning disable CS0618 // Verifies that legacy automatic searches respect newer explicit requests.
        INavigator legacy = navigation;
#pragma warning restore CS0618
        legacy.NavigateTo(target);
        target.Position += new VectorD(0, 0, 3);
        for (var tick = 1; tick < 10; tick++)
            Tick(navigation);
        mob.BlockNextSearch();

        // A successful or failed automatic search must leave a newer explicit request and its completion intact.
        var following = Task.Run(() => Tick(navigation));
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var move = mob.Navigation.MoveToAsync(destination);
            var explicitPath = navigation.CurrentPath;
            Assert.False(move.IsCompleted);

            mob.RejectSearch = failSearch;
            resume.Set();
            await following;

            Assert.False(move.IsCompleted);
            Assert.Same(explicitPath, navigation.CurrentPath);
            Assert.Null(navigation.Target);
            Assert.Equal(destination, navigation.TargetLocation);
            Assert.Equal(NavigationStatus.Moving, mob.Navigation.Status);

            // Another target move must not revive following after the stale result was discarded.
            mob.RejectSearch = false;
            target.Position += new VectorD(0, 0, 1);
            for (var tick = 0; tick < 10; tick++)
                Tick(navigation);
            Assert.False(move.IsCompleted);
            Assert.Null(navigation.Target);
            Assert.Equal(destination, navigation.TargetLocation);

            FollowPath(mob);
            Assert.Equal(NavigationStatus.Reached, await move);
        }
        finally
        {
            resume.Set();
            await following;
        }
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task FailedEntityReplacementKeepsThePreviousAsyncCompletion()
    {
        await using var context = TestServerFactory.CreateServer($"navigation-failed-move-{Guid.NewGuid():N}");
        var mob = CreateMob(context.World);
        var move = mob.Navigation.MoveToAsync(destination);
        var path = mob.NavigationBackend.CurrentPath;
        Assert.False(move.IsCompleted);

        mob.MovementFlags = MovementFlags.None;
        var target = new Zombie { Level = context.World, Position = destination + new VectorD(0, 0, 3) };
        Assert.False(mob.Navigation.MoveTo(target));

        Assert.False(move.IsCompleted);
        Assert.Same(path, mob.NavigationBackend.CurrentPath);
        Assert.Null(mob.NavigationBackend.Target);
        Assert.Equal(destination, mob.NavigationBackend.TargetLocation);

        mob.MovementFlags = MovementFlags.OnGround;
        FollowPath(mob);
        Assert.Equal(NavigationStatus.Reached, await move);
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task AcceptedLegacyFollowSearchCancelsAnOlderPendingAsyncMove()
    {
        await using var context = TestServerFactory.CreateServer($"navigation-follow-replace-{Guid.NewGuid():N}");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var resume = new ManualResetEventSlim();
        var mob = new BlockingSearchZombie(entered, resume) { Level = context.World };
        CreateMob(context.World, mob);
        var move = mob.Navigation.MoveToAsync(destination);
        var target = new Zombie
        {
            Level = context.World,
            Position = destination + new VectorD(0, 0, 3),
            Health = 20
        };
#pragma warning disable CS0618 // An accepted legacy follow request still replaces an older API move.
        INavigator legacy = mob.NavigationBackend;
#pragma warning restore CS0618
        mob.BlockNextSearch();

        var following = Task.Run(() => legacy.NavigateTo(target));
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.False(move.IsCompleted);
            resume.Set();
            await following;

            Assert.Equal(NavigationStatus.Cancelled, await move);
            Assert.Same(target, mob.NavigationBackend.Target);
            Assert.Equal(target.Position, mob.NavigationBackend.TargetLocation);

            target.Position += new VectorD(0, 0, 1);
            for (var tick = 0; tick < 10; tick++)
                Tick(mob.NavigationBackend);
            Assert.Equal(target.Position, mob.NavigationBackend.TargetLocation);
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
        // Only the navigator ticks here, so stand in for the speed the move control would have moved the mob at.
        mob.MoveControl.Speed = mob.MovementSpeed;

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

        internal bool RejectSearch { get; set; }

        internal void BlockNextSearch() => blockNext = 1;

        protected internal override float GetPathCost(Vector position, IBlock feet, IBlock floor)
        {
            if (Interlocked.Exchange(ref blockNext, 0) == 1)
            {
                entered.SetResult();
                if (!resume.Wait(TimeSpan.FromSeconds(10)))
                    throw new TimeoutException("The concurrent navigation operation did not finish.");
            }

            return RejectSearch ? -1 : base.GetPathCost(position, feet, floor);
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
        var target = destination;
        if (expected == NavigationStatus.Partial)
        {
            // Over an empty column, vanilla's findSurfacePosition lifts the target above the build height.
            target = new VectorD(12.5, 65, 2.5);
            context.World.GetLoadedChunk(0, 0)!.SetBlock(12, 64, 2, BlocksRegistry.Air);
        }

        var move = mob.Navigation.MoveToAsync(target, reach: 0);
        Assert.False(move.IsCompleted);

        if (expected == NavigationStatus.Stuck)
        {
            // Only the navigator ticks here, so stand in for the speed the move control would have moved the mob at.
            mob.MoveControl.Speed = mob.MovementSpeed;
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
    public async Task InvalidTurnLimitsDoNotReplaceAQueuedLookAndZeroHoldsBothAxes()
    {
        await using var context = TestServerFactory.CreateServer($"controls-look-input-{Guid.NewGuid():N}");
        var mob = CreateMob(context.World);
        mob.Controls.LookAt(destination);
        float[] invalid = [-1, float.NaN, float.PositiveInfinity, float.NegativeInfinity];

        foreach (var limit in invalid)
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => mob.Controls.LookAt(mob.Position, maxYawChange: limit));
            Assert.Throws<ArgumentOutOfRangeException>(() => mob.Controls.LookAt(mob.Position, maxPitchChange: limit));
        }
        double[] invalidComponents = [double.NaN, double.PositiveInfinity, double.NegativeInfinity];
        foreach (var value in invalidComponents)
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => mob.Controls.LookAt(new VectorD(value, 65, 2.5)));
            Assert.Throws<ArgumentOutOfRangeException>(() => mob.Controls.LookAt(new VectorD(10.5, value, 2.5)));
            Assert.Throws<ArgumentOutOfRangeException>(() => mob.Controls.LookAt(new VectorD(10.5, 65, value)));
        }
        mob.LookControl.Tick();
        Assert.NotEqual(0, mob.LookControl.HeadYaw);
        Assert.True(float.IsFinite(mob.Pitch));

        mob.LookControl.SnapHeadYaw(0);
        mob.Pitch = 0;
        mob.Controls.LookAt(destination, maxYawChange: 0, maxPitchChange: 0);
        mob.LookControl.Tick();
        Assert.Equal(0, mob.LookControl.HeadYaw);
        Assert.Equal(0, mob.Pitch);
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task InvalidDirectMovementInputsDoNotReplaceAQueuedMove()
    {
        await using var context = TestServerFactory.CreateServer($"controls-move-input-{Guid.NewGuid():N}");
        var mob = CreateMob(context.World);
        mob.Controls.MoveTo(destination);
        float[] invalidSpeeds = [-1, float.NaN, float.PositiveInfinity, float.NegativeInfinity];
        foreach (var speed in invalidSpeeds)
            Assert.Throws<ArgumentOutOfRangeException>(() => mob.Controls.MoveTo(destination, speed));

        double[] invalidComponents = [double.NaN, double.PositiveInfinity, double.NegativeInfinity];
        foreach (var value in invalidComponents)
        {
            // Rejected destinations lie behind the mob, so one that reached the control would turn it around.
            Assert.Throws<ArgumentOutOfRangeException>(() => mob.Controls.MoveTo(new VectorD(value, 65, 2.5)));
            Assert.Throws<ArgumentOutOfRangeException>(() => mob.Controls.MoveTo(new VectorD(-5.5, value, 2.5)));
            Assert.Throws<ArgumentOutOfRangeException>(() => mob.Controls.MoveTo(new VectorD(-5.5, 65, value)));
        }

        mob.MoveControl.Tick();
        var acceleration = mob.MoveControl.Acceleration;
        Assert.True(double.IsFinite(acceleration.X) && double.IsFinite(acceleration.Z));
        Assert.True(acceleration.X > 0);

        mob.Controls.MoveTo(destination, speed: 0);
        mob.MoveControl.Tick();
        Assert.Equal(VectorD.Zero, mob.MoveControl.Acceleration);
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task InvalidStrafeInputDoesNotReplaceAQueuedStrafe()
    {
        await using var context = TestServerFactory.CreateServer($"controls-strafe-input-{Guid.NewGuid():N}");
        var mob = CreateMob(context.World);
        mob.Controls.Strafe(-1, 0);
        float[] invalid = [float.NaN, float.PositiveInfinity, float.NegativeInfinity];
        foreach (var value in invalid)
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => mob.Controls.Strafe(value, 0));
            Assert.Throws<ArgumentOutOfRangeException>(() => mob.Controls.Strafe(0, value));
        }

        mob.MoveControl.Tick();
        var acceleration = mob.MoveControl.Acceleration;
        Assert.True(double.IsFinite(acceleration.X) && double.IsFinite(acceleration.Z));
        Assert.True(acceleration.MagnitudeSquared() > 0);
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task AlreadyCancelledRequestLeavesTheCurrentMoveRunning()
    {
        await using var context = TestServerFactory.CreateServer($"navigation-precancelled-{Guid.NewGuid():N}");
        var mob = CreateMob(context.World);
        var current = mob.Navigation.MoveToAsync(destination);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        var rejected = mob.Navigation.MoveToAsync(destination + new VectorD(0, 0, 3), cancellationToken: cancelled.Token);

        Assert.True(rejected.IsCompleted);
        Assert.Equal(NavigationStatus.Cancelled, await rejected);
        Assert.False(current.IsCompleted);
        Assert.Equal(destination, mob.NavigationBackend.TargetLocation);
        FollowPath(mob);
        Assert.Equal(NavigationStatus.Reached, await current);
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
        mob.MoveControl.Tick();
        Assert.False(mob.MoveControl.IsStrafing);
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
