#nullable enable

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Obsidian.API;
using Obsidian.API.AI;
using Obsidian.API.Events;
using Obsidian.API.Registries;
using Obsidian.Entities;
using Obsidian.Registries;
using Obsidian.Tests.Fakes;
using Obsidian.WorldData;
using Xunit;

namespace Obsidian.Tests;

/// <summary>
/// The target events plugins get as a player's look wakes a creaking and as it goes dormant, and what cancelling the
/// first does. What a creaking does in the game is <see cref="CreakingBrainReplay"/>'s.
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
        var player = TestServerFactory.CreateConnectedPlayer(
            context.Server,
            context.World,
            "watcher",
            new VectorD(4.5, 64, 0.5),
            Guid.NewGuid());
        player.GameMode = GameMode.Survival;
        player.Health = 20;
        player.Yaw = 90;
        player.Pitch = 0;
        Assert.True(context.Server.AddPlayer(player));
        Assert.True(context.World.TryAddPlayer(player));
        return (creaking, player);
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
}
