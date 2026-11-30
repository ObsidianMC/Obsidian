#nullable enable
using Obsidian.API;
using Obsidian.Entities.AI;
using Obsidian.Nbt;
using Obsidian.Plugins;
using Obsidian.Plugins.Archives;
using Obsidian.Registries;
using Obsidian.Tests.Fakes;
using Obsidian.Tests.Utilities;
using Obsidian.WorldData;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Obsidian.Tests;

public sealed partial class CollisionNotification
{
    [Fact]
    public async Task PublicReplacementNotifiesWhenEmptyCollisionReturnsToTheStateFallback()
    {
        await using var context = TestServerFactory.CreateServer($"collision-public-replace-{Guid.NewGuid():N}");
        await using var owner = LoadOwner();
        var world = context.World;
        PrepareGround(world);
        var previous = await PlaceMachine(world);
        previous.Owner = owner;
        Assert.Empty(BlockCollisionShapes.Get(world, machinePosition, BlocksRegistry.Chest));
        var mob = CreateMob(world);
        var navigation = Assert.IsType<Navigator>(mob.Navigator);
        Assert.True(navigation.MoveTo(new VectorD(9.5, 65, 0.5), 0));
        AssertStarts(navigation, 0.5);

        mob.Position = new VectorD(2.5, 65, 0.5);
        world.LevelData.GameTime = 100;
        var replacement = new CollisionNotificationBlockEntity { Id = previous.Id, Owner = owner };
        await world.SetBlockEntity(machinePosition, replacement);

        Assert.Same(replacement, world.GetResidentBlockEntity(machinePosition));
        Assert.Null(replacement.ShapeData);
        Assert.NotEmpty(BlockCollisionShapes.Get(world, machinePosition, BlocksRegistry.Chest));

        // This refresh sees fallback before and after. Only the public swap can preserve the empty-to-fallback
        // delta and cause a fresh path from the mob's new position at the unlocked drain.
        world.SendBlockEntityUpdates();
        await world.RunQueuedEntityActionsAsync();

        Assert.Null(replacement.ShapeData);
        AssertStarts(navigation, 2.5);
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task ResidentNbtLoadReturnsWhileAnotherThreadHoldsTheMutationLock()
    {
        await using var context = TestServerFactory.CreateServer($"collision-load-lock-{Guid.NewGuid():N}");
        await using var owner = LoadOwner();
        var world = context.World;
        PrepareGround(world);
        var entity = await PlaceMachine(world);
        entity.Owner = owner;
        var reads = entity.ShapeReads;
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var holding = Task.Run(() =>
        {
            lock (world.Fluids.TickLock)
            {
                held.TrySetResult();
                if (!release.Wait(TimeSpan.FromSeconds(30)))
                    throw new TimeoutException("The mutation lock holder was not released.");
            }
        });
        var loading = Task.CompletedTask;

        try
        {
            await held.Task.WaitAsync(TimeSpan.FromSeconds(10));
            loading = Task.Run(() => BlockEntityNbt.LoadInto(entity,
                new NbtCompound { new NbtTag<int>("blocked", 1) }));

            // Loading must return before the holder is released. The generous timeout only bounds a deadlock
            // regression; there are no sleeps or elapsed-time performance assertions.
            await loading.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Same(empty, entity.ShapeData);
            Assert.Equal(reads, entity.ShapeReads);
        }
        finally
        {
            release.Set();
            await Task.WhenAll(holding, loading);
        }

        await world.DoWorldTickAsync();

        Assert.Same(full, entity.ShapeData);
        Assert.Equal(reads + 1, entity.ShapeReads);
    }

    [Fact]
    public async Task StagedNbtLoadsKeepTheirInitialShapesWithOrWithoutALevel()
    {
        await using var context = TestServerFactory.CreateServer($"collision-load-staged-{Guid.NewGuid():N}");
        await using var owner = LoadOwner();
        string[] stages = ["detached", "attached_not_resident"];

        FixtureCases.AssertAll(stages, stage => stage, stage =>
        {
            var entity = new CollisionNotificationBlockEntity
            {
                Id = "minecraft:chest", BlockPosition = machinePosition,
                Owner = owner, Shapes = empty, ShapeData = empty
            };
            if (stage == "attached_not_resident")
                context.World.AttachBlockEntity(entity);

            BlockEntityNbt.LoadInto(entity, new NbtCompound { new NbtTag<int>("blocked", 1) });

            Assert.Same(full, entity.ShapeData);
            Assert.Equal(1, entity.ShapeReads);
        });
    }

    private static PluginContainer LoadOwner() => new()
    {
        Info = new PluginInfo("collisionload"),
        Archive = PluginArchive.Open("collisionload.obby", PluginArchives.Zip(new Dictionary<string, byte[]>
        {
            [PluginMetadata.FileName] = PluginArchives.Metadata("collisionload", "1.0.0", "Collision load probe")
        }))
    };
}
