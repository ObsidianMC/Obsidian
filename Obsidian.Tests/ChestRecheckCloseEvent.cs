using Obsidian.API;
using Obsidian.API.BlockEntities;
using Obsidian.API.Events;
using Obsidian.API.Registries;
using Obsidian.Registries;
using Obsidian.Tests.Fakes;
using Obsidian.WorldData;
using System;
using System.Threading.Tasks;
using Xunit;

namespace Obsidian.Tests;

/// <summary>
/// A copper chest's scheduled opener recheck looks through every player's window. It must leave the window of another
/// container that is being removed alone, so that plugins still hear that window close, once.
/// </summary>
public sealed class ChestRecheckCloseEvent
{
    [Fact]
    public async Task RecheckLeavesARemovedContainersCloseEventToItsRemoval()
    {
        await using var context = TestServerFactory.CreateServer($"chest-recheck-{Guid.NewGuid():N}");
        var world = context.World;
        await BlockUpdates.AddChunksAsync(world);

        var copperViewer = TestServerFactory.CreateConnectedPlayer(context.Server, world, "CopperViewer");
        var barrelViewer = TestServerFactory.CreateConnectedPlayer(context.Server, world, "BarrelViewer");
        world.Players.TryAdd(copperViewer.Uuid, copperViewer);
        world.Players.TryAdd(barrelViewer.Uuid, barrelViewer);

        var copperChest = await PlaceAsync(world, new Vector(0, 72, 0), BlocksRegistry.CopperChest);
        var barrel = await PlaceAsync(world, new Vector(4, 72, 0), BlocksRegistry.Barrel);
        await copperViewer.OpenInventoryAsync(copperChest.Inventory);
        await barrelViewer.OpenInventoryAsync(barrel.Inventory);
        await world.RunQueuedEntityActionsAsync();

        var closes = 0;
        context.EventDispatcher.RegisterEvent(null, (Func<ContainerClosedEventArgs, ValueTask>)(closed =>
        {
            if (ReferenceEquals(closed.Container, barrel.Inventory))
                closes++;

            return ValueTask.CompletedTask;
        }));

        // The barrel's removal has retired its inventory, and has yet to close its windows, when the recheck is due.
        Assert.True(barrel.Inventory.TryRetire());
        var scans = world.ContainerLidViewerScans;
        for (var tick = 0; tick < 5; tick++)
        {
            world.BlockUpdates.Ticks.Tick();
        }

        Assert.True(world.ContainerLidViewerScans > scans);
        Assert.Same(barrel.Inventory, barrelViewer.OpenedContainer);
        Assert.Equal(0, closes);

        world.QueueBlockEntityRemoval(barrel);
        await world.RunQueuedEntityActionsAsync();

        Assert.Null(barrelViewer.OpenedContainer);
        Assert.Equal(1, closes);
        Assert.Same(copperChest.Inventory, copperViewer.OpenedContainer);
    }

    private static async Task<ContainerBlockEntity> PlaceAsync(World world, Vector position, IBlock block)
    {
        await world.SetBlockAsync(position, block);
        return Assert.IsAssignableFrom<ContainerBlockEntity>(await world.GetBlockEntityAsync(position));
    }
}
