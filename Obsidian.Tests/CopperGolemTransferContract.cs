#nullable enable

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Obsidian.API;
using Obsidian.API.Inventory;
using Obsidian.API.Registries;
using Obsidian.Entities;
using Obsidian.Entities.AI.Brain;
using Obsidian.Entities.Factories;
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

    private sealed record CheckedComponent(Func<bool> Check) : DataComponent
    {
        public override DataComponentType Type => DataComponentType.CustomData;
        public override string Identifier => "minecraft:custom_data";

        public bool Equals(CheckedComponent? other) => other is not null && Check();

        public override int GetHashCode() => 0;
    }
}
