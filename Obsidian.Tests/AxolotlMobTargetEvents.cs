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
/// The target event plugins get as an axolotl starts to play dead mid-fight, which its activity choice asks for rather
/// than a behaviour, and what cancelling it does. The events of picking and losing a target are the shared behaviours'
/// (<see cref="BrainTargetEvents"/>); what an axolotl does in the game is <see cref="AxolotlBrainReplay"/>'s.
/// </summary>
public sealed class AxolotlMobTargetEvents
{
    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task PlayingDeadForgetsTheTargetOnceUnlessAHandlerKeepsIt()
    {
        foreach (var cancel in (bool[])[false, true])
        {
            await using var context = TestServerFactory.CreateServer($"axolotl-target-{Guid.NewGuid():N}");
            var (axolotl, prey) = SpawnInWater(context.World);
            await axolotl.SetTargetAsync(prey, TargetReason.NearestTarget);
            await axolotl.TickAsync();
            Assert.Same(prey, axolotl.Target);

            var seen = new List<(TargetReason Reason, ILiving? Target)>();
            context.EventDispatcher.RegisterEvent(null, (Func<MobTargetEventArgs, ValueTask>)(targeting =>
            {
                seen.Add((targeting.Reason, targeting.Target));
                if (cancel)
                    targeting.Cancel();

                return ValueTask.CompletedTask;
            }));

            axolotl.MemoryStore.Set(VanillaMemories.PlayDeadTicks, 50);
            await axolotl.TickAsync();
            await axolotl.TickAsync();

            Assert.True(axolotl.PlayingDead);
            Assert.Equal([(TargetReason.Forgotten, null)], seen);
            Assert.Same(cancel ? prey : null, axolotl.Target);
        }
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task ATargetThatDiesAsTheAxolotlPlaysDeadIsForgottenOnceWhenAHandlerKeepsIt()
    {
        await using var context = TestServerFactory.CreateServer($"axolotl-target-{Guid.NewGuid():N}");
        var (axolotl, prey) = SpawnInWater(context.World);
        await axolotl.SetTargetAsync(prey, TargetReason.NearestTarget);
        await axolotl.TickAsync();

        var seen = new List<(TargetReason Reason, ILiving? Target)>();
        context.EventDispatcher.RegisterEvent(null, (Func<MobTargetEventArgs, ValueTask>)(targeting =>
        {
            seen.Add((targeting.Reason, targeting.Target));
            targeting.Cancel();
            return ValueTask.CompletedTask;
        }));

        // The fight asks to forget the dead target within the brain's tick, the activity choice right after it.
        prey.Health = 0;
        axolotl.MemoryStore.Set(VanillaMemories.PlayDeadTicks, 50);
        await axolotl.TickAsync();

        Assert.True(axolotl.PlayingDead);
        Assert.Equal([(TargetReason.Forgotten, null)], seen);
        Assert.Same(prey, axolotl.Target);
    }

    // A water-filled chunk with an axolotl and, out of its reach, a cod that holds still.
    private static (Axolotl Axolotl, Cod Prey) SpawnInWater(World world)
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

        var axolotl = new Axolotl { Level = world, EntityId = 2000, Position = new VectorD(4.5, 64, 4.5) };
        var prey = new Cod { Level = world, EntityId = 2001, Position = new VectorD(10.5, 64, 4.5) };
        Assert.True(world.TrySpawnEntity(axolotl));
        Assert.True(world.TrySpawnEntity(prey));
        prey.AiEnabled = false;
        return (axolotl, prey);
    }
}
