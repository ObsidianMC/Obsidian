#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Obsidian.API;
using Obsidian.API.AI;
using Obsidian.API.Events;
using Obsidian.API.Registries;
using Obsidian.Entities;
using Obsidian.Entities.AI;
using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.Registries;
using Obsidian.Tests.Fakes;
using Obsidian.WorldData;
using Xunit;

namespace Obsidian.Tests;

/// <summary>
/// The target events plugins get as a player's look wakes a creaking and as it goes dormant, and what a handler may do
/// in them: cancel, set another target, or take the creaking away. Plus a plugin's goals on a creaking. What a creaking
/// does in the game is <see cref="CreakingBrainReplay"/>'s.
/// </summary>
public sealed class CreakingMobTargetEvents
{
    // Longer than a sensor's scan interval, so the brain has seen the player.
    private const int ScanTicks = 25;

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task ACancelledProvocationLeavesItDormantAndItsNextOneWakesIt()
    {
        await using var context = CreateServer("cancelled");
        var (creaking, player) = SpawnWatched(context);
        var cancel = true;
        var seen = new List<(TargetReason Reason, ILiving? Target)>();
        context.EventDispatcher.RegisterEvent(null, (Func<MobTargetEventArgs, ValueTask>)(targeting =>
        {
            seen.Add((targeting.Reason, targeting.Target));
            if (cancel)
                targeting.Cancel();

            return ValueTask.CompletedTask;
        }));

        // Every tick it's looked at asks again, once.
        await TickAsync(creaking, ScanTicks);
        Assert.NotEmpty(seen);
        var asked = seen.Count;
        await creaking.TickAsync();

        Assert.Equal(asked + 1, seen.Count);
        Assert.All(seen, change => Assert.Equal((TargetReason.Provoked, player), change));
        Assert.False(creaking.Active);
        Assert.True(creaking.CanMove);
        Assert.Null(creaking.Target);

        cancel = false;
        await creaking.TickAsync();

        Assert.True(creaking.Active);
        Assert.False(creaking.CanMove);
        Assert.Same(player, creaking.Target);
        Assert.Equal(asked + 2, seen.Count);
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task GoingDormantForgetsTheTarget()
    {
        await using var context = CreateServer("forgotten");
        var (creaking, player) = SpawnWatched(context);
        var seen = new List<TargetReason>();
        context.EventDispatcher.RegisterEvent(null, (Func<MobTargetEventArgs, ValueTask>)(targeting =>
        {
            seen.Add(targeting.Reason);
            return ValueTask.CompletedTask;
        }));
        await TickAsync(creaking, ScanTicks);
        Assert.True(creaking.Active);

        player.GameMode = GameMode.Creative;
        await creaking.TickAsync();

        Assert.Equal([TargetReason.Provoked, TargetReason.Forgotten], seen);
        Assert.False(creaking.Active);
        Assert.Null(creaking.Target);
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task AHandlersReplacementSurvivesTheProvocation()
    {
        await using var context = CreateServer("replaced");
        var (creaking, watcher) = SpawnWatched(context);
        var other = AddPlayer(context, "other", -5.5, yaw: 90);
        var seen = new List<(TargetReason Reason, ILiving? Target)>();
        Handle(context, async targeting =>
        {
            seen.Add((targeting.Reason, targeting.Target));
            if (targeting.Reason == TargetReason.Provoked)
                Assert.True(await creaking.SetTargetAsync(other, TargetReason.Custom));
        });

        await TickUntilAsync(creaking, () => seen.Count > 0);

        Assert.Equal([(TargetReason.Provoked, watcher), (TargetReason.Custom, other)], seen);
        Assert.Same(other, creaking.Target);
        Assert.False(creaking.Active);
        Assert.Equal(0, Sounds(watcher, "activate"));
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task ACancelledForgettingKeepsItAwakeUntilOneGoesThrough()
    {
        await using var context = CreateServer("kept");
        var (creaking, player) = SpawnWatched(context);
        await TickUntilAsync(creaking, () => creaking.Active);
        var cancel = true;
        var forgotten = 0;
        Handle(context, targeting =>
        {
            if (targeting.Reason == TargetReason.Forgotten)
                forgotten++;

            if (cancel)
                targeting.Cancel();

            return ValueTask.CompletedTask;
        });

        player.GameMode = GameMode.Creative;
        await creaking.TickAsync();

        Assert.True(forgotten > 0);
        Assert.True(creaking.Active);
        Assert.Same(player, creaking.Target);
        Assert.Equal(0, Sounds(player, "deactivate"));

        cancel = false;
        await creaking.TickAsync();

        Assert.False(creaking.Active);
        Assert.Null(creaking.Target);
        Assert.Equal(1, Sounds(player, "deactivate"));
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task ACancelledForgettingIsNotAskedForAgainByItsFight()
    {
        await using var context = CreateServer("kept-fighting");
        var (creaking, player) = SpawnWatched(context);
        await TickUntilAsync(creaking, () => creaking.Active);

        // Looked away from, it can move and its fight activity runs.
        player.Yaw = -90;
        await TickUntilAsync(creaking, () => creaking.Brain!.Activity == CreakingAi.Fight);
        Assert.Same(player, creaking.Target);
        var seen = new List<TargetReason>();
        Handle(context, targeting =>
        {
            seen.Add(targeting.Reason);
            targeting.Cancel();
            return ValueTask.CompletedTask;
        });

        // Going dormant and the fight both want a player it can't attack gone.
        player.GameMode = GameMode.Creative;
        await creaking.TickAsync();

        Assert.Equal([TargetReason.Forgotten], seen);
        Assert.True(creaking.Active);
        Assert.Same(player, creaking.Target);

        await creaking.TickAsync();

        Assert.Equal([TargetReason.Forgotten, TargetReason.Forgotten], seen);
        Assert.Same(player, creaking.Target);
    }

    [Theory(Timeout = TestServerFactory.TestTimeout)]
    [InlineData(TargetReason.Provoked, "nothing")]
    [InlineData(TargetReason.Provoked, "removed")]
    [InlineData(TargetReason.Provoked, "transferred")]
    [InlineData(TargetReason.Forgotten, "nothing")]
    [InlineData(TargetReason.Forgotten, "removed")]
    [InlineData(TargetReason.Forgotten, "transferred")]
    public async Task ACreakingTakenAwayDuringItsTargetEventEndsItsTick(TargetReason reason, string change)
    {
        await using var context = CreateServer("taken");
        await using var destination = CreateServer("taken-destination");
        var (creaking, player) = SpawnWatched(context);
        var armed = false;
        Handle(context, async targeting =>
        {
            if (!armed)
            {
                if (targeting.Reason == reason)
                    targeting.Cancel();

                return;
            }

            if (change == "removed")
                await creaking.RemoveAsync();
            else if (change == "transferred")
                creaking.Level = destination.World;
        });

        // A provocation is asked again each tick; the target is only forgotten once the player can't be attacked.
        await TickAsync(creaking, ScanTicks);
        var active = reason == TargetReason.Forgotten;
        Assert.Equal(active, creaking.Active);
        if (active)
            player.GameMode = GameMode.Creative;

        // A brain behaviour that runs on every tick that goes on to the AI step.
        var later = new CountingBehavior();
        creaking.Brain!.AddBehavior("minecraft:core", 99, later);
        armed = true;
        await creaking.TickAsync();

        var goesOn = change == "nothing";
        var sound = active ? "deactivate" : "activate";
        Assert.Equal(goesOn ? 1 : 0, Sounds(player, sound));
        Assert.Equal(goesOn ? !active : active, creaking.Active);
        Assert.Equal(goesOn ? active : !active, creaking.CanMove);
        Assert.Equal(goesOn ? 1 : 0, later.Starts);
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task APlayerWhoLeftSinceTheScanIsNotAskedAbout()
    {
        await using var context = CreateServer("left");
        var (creaking, player) = SpawnWatched(context);
        var asked = 0;
        Handle(context, targeting =>
        {
            asked++;
            targeting.Cancel();
            return ValueTask.CompletedTask;
        });
        await TickUntilAsync(creaking, () => asked > 0);

        Assert.True(context.World.TryRemovePlayer(player));
        await creaking.TickAsync();

        Assert.Equal(1, asked);
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task APluginsMeleeGoalSwingsTheArmOnce()
    {
        await using var context = CreateServer("goal-swing");
        var (creaking, player) = SpawnBeside(context);
        ((IMob)creaking).Goals.Add(1, "test:melee", new MeleeAttackGoal(creaking));
        Assert.True(await creaking.SetTargetAsync(player, TargetReason.Custom));

        // Its brain only fights from the next tick on.
        await creaking.TickAsync();

        Assert.Equal(1, Attacks(player));
        Assert.Equal(1, Swings(player));
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task ItsBrainsAttackSwingsTheArmOnce()
    {
        await using var context = CreateServer("brain-swing");
        var (creaking, player) = SpawnBeside(context);
        Assert.True(await creaking.SetTargetAsync(player, TargetReason.Custom));

        // A target the brain drops before its first scan is set again.
        await TickUntilAsync(creaking, () => Attacks(player) > 0, async () =>
            await creaking.SetTargetAsync(player, TargetReason.Custom));

        Assert.Equal(1, Attacks(player));
        Assert.Equal(1, Swings(player));
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task APluginsGoalPausesWhileItIsFrozen()
    {
        await using var context = CreateServer("goal-pause");
        var (creaking, player) = SpawnWatched(context);
        var goal = new CountingGoal();
        ((IMob)creaking).Goals.Add(1, "test:counting", goal);
        await TickUntilAsync(creaking, () => !creaking.CanMove);
        var ticks = goal.Ticks;
        Assert.True(ticks > 0);

        await TickAsync(creaking, 6);

        Assert.False(creaking.CanMove);
        Assert.Equal(ticks, goal.Ticks);
        Assert.Equal(1, goal.Stops);

        player.Yaw = -90;
        await TickAsync(creaking, 2);

        Assert.True(creaking.CanMove);
        Assert.True(goal.Ticks > ticks);
    }

    private static void Handle(RealServerContext context, Func<MobTargetEventArgs, ValueTask> handler) =>
        context.EventDispatcher.RegisterEvent(null, handler);

    private static int Sounds(Obsidian.Entities.Player player, string name) =>
        Sent<SoundEntityPacket>(player).Count(packet => packet.SoundLocation == $"minecraft:entity.creaking.{name}");

    // The attack events, which clients play the attack from.
    private static int Attacks(Obsidian.Entities.Player player) =>
        Sent<EntityEventPacket>(player).Count(packet => (int)packet.Event == 4);

    private static int Swings(Obsidian.Entities.Player player) =>
        Sent<SwingAnimationPacket>(player).Count();

    private static IEnumerable<T> Sent<T>(Obsidian.Entities.Player player) =>
        Assert.IsType<TestClient>(player.Client).SentPackets.OfType<T>();

    private static async Task TickUntilAsync(Creaking creaking, Func<bool> done, Func<Task>? beforeEach = null)
    {
        for (var tick = 0; tick < 2 * ScanTicks && !done(); tick++)
        {
            if (beforeEach is not null)
                await beforeEach();

            await creaking.TickAsync();
        }

        Assert.True(done());
    }

    private static async Task TickAsync(Creaking creaking, int ticks)
    {
        for (var tick = 0; tick < ticks; tick++)
        {
            await creaking.TickAsync();
        }
    }

    // A creaking and a player four blocks from it who looks at it.
    private static (Creaking Creaking, Obsidian.Entities.Player Player) SpawnWatched(RealServerContext context)
    {
        var creaking = (Creaking)context.World.SpawnEntity(new VectorD(0.5, 64, 0.5), EntityType.Creaking);
        return (creaking, AddPlayer(context, "watcher", 4.5, yaw: 90));
    }

    // A creaking and a player within its reach who looks away from it.
    private static (Creaking Creaking, Obsidian.Entities.Player Player) SpawnBeside(RealServerContext context)
    {
        var creaking = (Creaking)context.World.SpawnEntity(new VectorD(0.5, 64, 0.5), EntityType.Creaking);
        return (creaking, AddPlayer(context, "victim", 1.5, yaw: -90));
    }

    private static Obsidian.Entities.Player AddPlayer(RealServerContext context, string name, double x, float yaw)
    {
        var player = TestServerFactory.CreateConnectedPlayer(
            context.Server,
            context.World,
            name,
            new VectorD(x, 64, 0.5),
            Guid.NewGuid());
        player.GameMode = GameMode.Survival;
        player.Health = 20;
        player.Yaw = yaw;
        player.Pitch = 0;
        Assert.True(context.Server.AddPlayer(player));
        Assert.True(context.World.TryAddPlayer(player));
        return player;
    }

    // A stone floor under empty air.
    private static RealServerContext CreateServer(string name)
    {
        var context = TestServerFactory.CreateServer($"creaking-target-{name}-{Guid.NewGuid():N}");
        var world = context.World;
        for (var x = -2; x <= 1; x++)
        {
            for (var z = -2; z <= 1; z++)
            {
                var chunk = new Chunk(x, z, world.MinY, world.Height, ChunkGenStage.full);
                for (var column = 0; column < 256; column++)
                {
                    chunk.SetBlock((x << 4) + column % 16, 63, (z << 4) + column / 16, BlocksRegistry.Stone);
                }

                world.LoadRegionByChunk(x, z).SetChunk(chunk);
            }
        }

        world.LevelData.Difficulty = Difficulty.Normal;
        return context;
    }

    private sealed class CountingBehavior : MobBehavior
    {
        public int Starts { get; private set; }

        public override void Start() => this.Starts++;
    }

    private sealed class CountingGoal : MobGoal
    {
        public int Ticks { get; private set; }

        public int Stops { get; private set; }

        public override GoalControls Controls => GoalControls.None;

        public override bool TickEveryTick => true;

        public override bool CanStart() => true;

        public override ValueTask TickAsync()
        {
            this.Ticks++;
            return default;
        }

        public override void Stop() => this.Stops++;
    }
}
