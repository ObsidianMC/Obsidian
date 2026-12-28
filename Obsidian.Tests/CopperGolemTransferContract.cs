#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Obsidian.API;
using Obsidian.API.Inventory;
using Obsidian.API.Inventory.DataComponents;
using Obsidian.API.Registries;
using Obsidian.Entities;
using Obsidian.Entities.AI.Brain;
using Obsidian.Entities.Factories;
using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.Tests.Fakes;
using Obsidian.WorldData;
using Xunit;

namespace Obsidian.Tests;

public sealed class CopperGolemTransferContract
{
    [Fact]
    public async Task ThrowingEqualityLeavesChestAndHandUnchanged()
    {
        await using var context = TestServerFactory.CreateServer($"golem-transfer-{Guid.NewGuid():N}");
        var golem = Assert.IsType<CopperGolem>(EntitySpawner.CreateMob(context.World, EntityType.CopperGolem));
        var inventory = new Container();
        var chest = new VanillaContainerBlockEntity(inventory);
        var checks = new List<(int Slot, bool Acquired)>();

        bool Check(int slot)
        {
            var acquired = inventory.TryLock(out var handle);
            handle?.Dispose();
            checks.Add((slot, acquired));
            if (slot == 1)
                throw new InvalidOperationException("Test component equality failed.");

            return true;
        }

        var held = new ItemStack(ItemsRegistry.CopperIngot, 5, new CheckedComponent(() => true));
        var first = new ItemStack(ItemsRegistry.CopperIngot, 62, new CheckedComponent(() => Check(0)));
        var second = new ItemStack(ItemsRegistry.CopperIngot, 62, new CheckedComponent(() => Check(1)));
        golem.SetCarried(held);
        inventory[0] = first;
        inventory[1] = second;

        var transferred = true;
        var error = Record.Exception(() =>
        {
            transferred = CopperTransportBehavior.Transfer(golem, [chest]);
        });

        Assert.Same(first, inventory[0]);
        Assert.Same(second, inventory[1]);
        Assert.Equal(62, first.Count);
        Assert.Equal(62, second.Count);
        Assert.Same(held, golem.Carried);
        Assert.Equal(5, held.Count);
        Assert.Null(error);
        Assert.False(transferred);
        Assert.Equal([(0, true), (1, true)], checks);
    }

    /// <summary>
    /// A scrape reads the open window only once it let go of its locks, and a plugin's window that throws then
    /// keeps back none of the scrape's sound, the worn slot and the broken axe.
    /// </summary>
    [Fact]
    public async Task ThrowingWindowLosesOnlyItsOwnUpdateAfterAScrape()
    {
        await using var context = TestServerFactory.CreateServer($"golem-scrape-{Guid.NewGuid():N}");
        var world = context.World;
        await BlockUpdates.AddChunksAsync(world);

        var golem = Assert.IsType<CopperGolem>(EntitySpawner.CreateMob(world, EntityType.CopperGolem));
        golem.Position = new VectorD(2.5, 120, 2.5);
        golem.Weather = 2;
        Assert.True(world.TrySpawnEntity(golem));

        var player = TestServerFactory.CreateConnectedPlayer(
            context.Server, world, "Scraper", new VectorD(3.5, 120, 2.5));
        player.GameMode = GameMode.Survival;
        Assert.True(world.TryAddPlayer(player));

        // The next use breaks the axe.
        var slot = player.CurrentHeldItemSlot;
        var axe = new ItemStack(ItemsRegistry.IronAxe);
        axe[DataComponentType.Damage] = ComponentBuilder.Damage with { Value = 249 };
        player.Inventory.SetItem(slot, axe);

        var lockedReads = 0;
        var window = new ThrowingWindow(() =>
        {
            var free = player.Inventory.TryLock(out var handle);
            handle?.Dispose();
            if (!free || world.TransferLock.IsHeldByCurrentThread)
                lockedReads++;
        });
        player.OpenedContainer = window;
        var client = Assert.IsType<TestClient>(player.Client);
        var sentBefore = client.SentPackets.Count;

        var used = false;
        var error = await Record.ExceptionAsync(async () =>
        {
            used = await golem.InteractAsync(player, InteractionHand.MainHand);
        });

        Assert.Null(error);
        Assert.True(used);
        Assert.True(window.Reads > 0);
        Assert.Equal(0, lockedReads);
        Assert.Equal(1, golem.Weather);
        Assert.Null(player.Inventory.GetItem(slot));

        var sent = client.SentPackets.Skip(sentBefore).ToArray();
        Assert.Contains(sent, packet => packet is SoundEntityPacket { SoundLocation: "minecraft:item.axe.scrape" });
        Assert.Contains(sent, packet => packet is EntityEventPacket { Event: 47 } broken
            && broken.EntityId == player.EntityId);

        var update = Assert.Single(sent.OfType<ContainerSetSlotPacket>());
        Assert.Equal(0, update.ContainerId);
        Assert.Equal(slot, update.Slot);
        Assert.Null(update.SlotData);
    }

    private sealed class ThrowingWindow(Action onRead) : BaseContainer(9)
    {
        public int Reads { get; private set; }

        public override long Revision
        {
            get
            {
                this.Reads++;
                onRead();
                throw new InvalidOperationException("Test window revision failed.");
            }
        }
    }

    private sealed record CheckedComponent(Func<bool> Check) : DataComponent
    {
        public override DataComponentType Type => DataComponentType.CustomData;
        public override string Identifier => "minecraft:custom_data";

        public bool Equals(CheckedComponent? other) => other is not null && Check();

        public override int GetHashCode() => 0;
    }
}
