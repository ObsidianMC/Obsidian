#nullable enable

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Obsidian.API;
using Obsidian.API.AI;
using Obsidian.API.ChunkData;
using Obsidian.API.Events;
using Obsidian.Entities;
using Obsidian.Entities.AI;
using Obsidian.Registries;
using Obsidian.Tests.Fakes;
using Obsidian.WorldData;
using Xunit;

namespace Obsidian.Tests;

/// <summary>
/// The target events plugins get from a nautilus as it picks prey, turns on a player that hit it and ends a charge,
/// and what cancelling them does. Events every brain mob shares are <see cref="BrainTargetEvents"/>'s; what a nautilus
/// does in the game is <see cref="NautilusBrainReplay"/>'s.
/// </summary>
public sealed class NautilusMobTargetEvents
{
    // Enough ticks for anything a test waits for; a test that gets there fails.
    private const int TickLimit = 400;

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task PickingAPufferfishAsksOnceAndACancelLeavesNoTarget()
    {
        foreach (var cancel in (bool[])[false, true])
        {
            await using var context = TestServerFactory.CreateServer($"nautilus-target-{Guid.NewGuid():N}");
            var (nautilus, prey) = SpawnInWater(context.World);
            var seen = Record(context, cancel);

            await TickUntilAskedAsync(nautilus, seen);

            Assert.Equal([new Asked(nautilus, prey, TargetReason.NearestTarget)], seen);
            Assert.Same(cancel ? null : prey, nautilus.Target);
        }
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task TheEndOfAChargeForgetsTheTargetOnceATickUnlessAHandlerKeepsIt()
    {
        foreach (var cancel in (bool[])[false, true])
        {
            await using var context = TestServerFactory.CreateServer($"nautilus-target-{Guid.NewGuid():N}");
            var (nautilus, prey) = SpawnInWater(context.World);
            await nautilus.SetTargetAsync(prey, TargetReason.NearestTarget);
            var seen = Record(context, cancel);

            await TickUntilAskedAsync(nautilus, seen);

            var forgotten = new Asked(nautilus, null, TargetReason.Forgotten);
            Assert.Equal([forgotten], seen);
            Assert.Same(cancel ? prey : null, nautilus.Target);

            // The charge stops again on the next tick, and asks again only about a target a handler kept.
            seen.Clear();
            await nautilus.TickAsync();

            Assert.Equal(cancel ? [forgotten] : [], seen);
            Assert.Same(cancel ? prey : null, nautilus.Target);
        }
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task TheSearchAfterAPlayersHitAsksForThatPlayerAndAgainAfterACancel()
    {
        foreach (var cancel in (bool[])[false, true])
        {
            await using var context = TestServerFactory.CreateServer($"nautilus-target-{Guid.NewGuid():N}");
            var (nautilus, _) = SpawnInWater(context.World);
            var player = AddPlayer(context, new VectorD(4.5, 64, 8.5));
            var seen = Record(context, cancel);

            // The hit only angers it; its next search picks the player.
            await nautilus.DamageAsync(player, 1);
            Assert.Empty(seen);

            await TickUntilAskedAsync(nautilus, seen);

            var picked = new Asked(nautilus, player, TargetReason.NearestTarget);
            Assert.Equal([picked], seen);
            Assert.Same(cancel ? null : player, nautilus.Target);

            if (!cancel)
                continue;

            // Still angry, it asks again at the search after a cancelled one.
            seen.Clear();
            await TickUntilAskedAsync(nautilus, seen);

            Assert.Equal([picked], seen);
            Assert.Null(nautilus.Target);
        }
    }

    private sealed record Asked(IMob Mob, ILiving? Target, TargetReason Reason);

    // Lists every target event from now on, cancelling each if asked to.
    private static List<Asked> Record(RealServerContext context, bool cancel)
    {
        var seen = new List<Asked>();
        context.EventDispatcher.RegisterEvent(null, (Func<MobTargetEventArgs, ValueTask>)(targeting =>
        {
            seen.Add(new Asked(targeting.Mob, targeting.Target, targeting.Reason));
            if (cancel)
                targeting.Cancel();

            return ValueTask.CompletedTask;
        }));

        return seen;
    }

    // Ticks the nautilus to the end of the first tick that raises an event.
    private static async Task TickUntilAskedAsync(Nautilus nautilus, List<Asked> seen)
    {
        for (var tick = 0; tick < TickLimit && seen.Count == 0; tick++)
        {
            await nautilus.TickAsync();

            // A search that found nothing starts a long wait for the next one, which the tests skip.
            if (seen.Count == 0)
                nautilus.MemoryStore.Erase(VanillaMemories.AttackTargetCooldown);
        }
    }

    private static Obsidian.Entities.Player AddPlayer(RealServerContext context, VectorD position)
    {
        var player = TestServerFactory.CreateConnectedPlayer(context.Server, context.World, "Attacker", position);
        player.EntityId = 3000;
        player.GameMode = GameMode.Survival;
        player.Health = 20;
        Assert.True(context.Server.AddPlayer(player));
        Assert.True(context.World.TryAddPlayer(player));
        return player;
    }

    // A water-filled chunk with a nautilus and, in its sight, a pufferfish that holds still.
    private static (Nautilus Nautilus, Pufferfish Prey) SpawnInWater(World world)
    {
        var chunk = new Chunk(0, 0);
        for (var x = 0; x < 16; x++)
        {
            for (var z = 0; z < 16; z++)
            {
                for (var y = 60; y < 70; y++)
                {
                    chunk.SetBlock(x, y, z, BlocksRegistry.Water);
                }
            }
        }

        chunk.SetChunkStatus(ChunkGenStage.full);
        world.LoadRegionByChunk(0, 0).SetChunk(chunk);

        var nautilus = new Nautilus { Level = world, EntityId = 2000, Position = new VectorD(4.5, 64, 4.5) };
        var prey = new Pufferfish { Level = world, EntityId = 2001, Position = new VectorD(9.5, 64, 4.5) };
        Assert.True(world.TrySpawnEntity(nautilus));
        Assert.True(world.TrySpawnEntity(prey));
        prey.AiEnabled = false;
        return (nautilus, prey);
    }
}
