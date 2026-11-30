#nullable enable
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Obsidian.API;
using Obsidian.API.BlockEntities;
using Obsidian.API.Blocks;
using Obsidian.Commands.Framework;
using Obsidian.Commands.Modules;
using Obsidian.API.Commands;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.API.World.Features;
using Obsidian.API.Registry.Codecs.Biomes;
using Obsidian.Nbt;
using Obsidian.WorldData.Structures;
using Obsidian.Entities.AI;
using Obsidian.Plugins;
using Obsidian.Registries;
using Obsidian.Tests.Fakes;
using Obsidian.Tests.Utilities;
using Obsidian.WorldData;
using Obsidian.WorldData.Redstone;
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Obsidian.Tests;

[Collection(nameof(PluginTagFiles))]
public sealed partial class CollisionNotification
{
    private static readonly Vector machinePosition = new(4, 66, 0);
    private static readonly BlockShapes empty = new([], []);
    private static readonly BlockShapes full = new(
        [new BoundingBox(new VectorD(0), new VectorD(1))], []);
    private static readonly BlockShapes divided = new(
        [new BoundingBox(new VectorD(0), new VectorD(0.5, 1, 1)),
            new BoundingBox(new VectorD(0.5, 0, 0), new VectorD(1))], []);

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task ShapePublicationsNotifyOutsideLocksAndCompareOccupiedVolume()
    {
        string[] publications = ["changed", "update", "refresh"];
        await FixtureCases.AssertAllAsync(publications, name => name, async publication =>
        {
            await using var context = TestServerFactory.CreateServer($"collision-publish-{Guid.NewGuid():N}");
            var world = context.World;
            PrepareGround(world);
            var entity = await PlaceMachine(world);
            var mob = CreateMob(world);
            var navigation = Assert.IsType<Navigator>(mob.Navigator);
            Assert.True(navigation.MoveTo(new VectorD(9.5, 65, 0.5), 0));
            AssertStarts(navigation, 0.5);
            var searched = false;
            mob.OnCost = () =>
            {
                Assert.False(world.Fluids.TickLock.IsHeldByCurrentThread);
                Assert.False(world.TransferLock.IsHeldByCurrentThread);
                searched = true;
            };
            entity.BeforeShapes = () =>
            {
                Assert.False(world.Fluids.TickLock.IsHeldByCurrentThread);
                Assert.False(world.TransferLock.IsHeldByCurrentThread);
            };

            // Each publication samples the callback once, then searches after the publication lock is released.
            mob.Position = new VectorD(2.5, 65, 0.5);
            entity.Shapes = full;
            var before = entity.ShapeReads;
            world.LevelData.GameTime = 100;
            Publish(world, entity, publication);
            Assert.Equal(before + 1, entity.ShapeReads);
            await world.RunQueuedEntityActionsAsync();
            Assert.True(searched);
            AssertStarts(navigation, 2.5);

            // A different box decomposition of the same volume must leave the current route in place.
            searched = false;
            mob.Position = new VectorD(1.5, 65, 0.5);
            entity.Shapes = divided;
            world.LevelData.GameTime = 150;
            Publish(world, entity, publication);
            await world.RunQueuedEntityActionsAsync();
            Assert.False(searched);
            AssertStarts(navigation, 2.5);

            // A null override returns to the state's collision; an empty one opens the route again.
            entity.Shapes = null;
            world.LevelData.GameTime = 200;
            Publish(world, entity, publication);
            await world.RunQueuedEntityActionsAsync();
            AssertStarts(navigation, 1.5);
            searched = false;
            mob.Position = new VectorD(0.5, 65, 0.5);
            entity.Shapes = empty;
            world.LevelData.GameTime = 250;
            Publish(world, entity, publication);
            await world.RunQueuedEntityActionsAsync();
            Assert.True(searched);
            AssertStarts(navigation, 0.5);
        });
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task ShapeCallbackRacingReplacementCannotPublishToTheNewResident()
    {
        string[] replacements = ["remove", "replace"];
        await FixtureCases.AssertAllAsync(replacements, name => name, async replacement =>
        {
            await using var context = TestServerFactory.CreateServer($"collision-race-{Guid.NewGuid():N}");
            var world = context.World;
            PrepareGround(world);
            var entity = await PlaceMachine(world);
            var mob = CreateMob(world);
            var navigation = Assert.IsType<Navigator>(mob.Navigator);
            Assert.True(navigation.MoveTo(new VectorD(9.5, 65, 0.5), 0));
            using var resume = new ManualResetEventSlim();
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            entity.Shapes = full;
            entity.BeforeShapes = () =>
            {
                entered.TrySetResult();
                Assert.True(resume.Wait(TimeSpan.FromSeconds(10)));
            };
            var reads = entity.ShapeReads;
            var publishing = Task.Run(() => world.RefreshBlockEntitySnapshot(entity));
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
                // This must finish while GetShapes is paused, proving the callback holds neither mutation lock.
                var block = replacement == "remove" ? BlocksRegistry.Air : BlocksRegistry.Stone;
                await Task.Run(async () => await world.SetBlockAsync(machinePosition, block))
                    .WaitAsync(TimeSpan.FromSeconds(10));
            }
            finally
            {
                resume.Set();
                await publishing;
            }

            Assert.False(await publishing);
            Assert.Equal(reads + 1, entity.ShapeReads);
            Assert.Same(empty, entity.ShapeData);
            Assert.Null(world.GetResidentBlockEntity(machinePosition));
            world.LevelData.GameTime = 100;
            await world.RunQueuedEntityActionsAsync();
            if (replacement == "remove")
                AssertStraight(navigation);
            else
                AssertDetour(navigation);
        });
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task PluginUnloadAndReattachmentNotifyFallbackAndRestoredCollision()
    {
        await using var context = TestServerFactory.CreateServer($"collision-plugin-{Guid.NewGuid():N}");
        var world = context.World;
        PrepareGround(world);
        await using var manager = new PluginManager(
            context.Server, context.Provider, context.EventDispatcher,
            context.Provider.GetRequiredService<CommandHandler>(), NullLogger<PluginManager>.Instance,
            new ConfigurationBuilder().Build());
        var archive = Path.Join(Path.GetTempPath(), $"collision-plugin-{Guid.NewGuid():N}.obby");
        try
        {
            await File.WriteAllBytesAsync(archive, PluginLoading.ProbeArchive("1.0.0"));
            var plugin = (await manager.LoadPluginAsync(archive))!;
            var entity = await PlaceMachine(world);
            entity.Owner = plugin;
            var mob = CreateMob(world);
            var navigation = Assert.IsType<Navigator>(mob.Navigator);
            Assert.True(navigation.MoveTo(new VectorD(9.5, 65, 0.5), 0));
            AssertStarts(navigation, 0.5);

            mob.Position = new VectorD(2.5, 65, 0.5);
            world.LevelData.GameTime = 100;
            await manager.UnloadPluginAsync(plugin);
            await world.RunQueuedEntityActionsAsync();
            Assert.IsType<DataBlockEntity>(world.GetResidentBlockEntity(machinePosition));
            AssertStarts(navigation, 2.5);
            var reads = entity.ShapeReads;
            Assert.False(world.RefreshBlockEntitySnapshot(entity));
            Assert.Equal(reads, entity.ShapeReads);

            // Rebinding a published entity at the unchanged state restores its override and notifies navigation.
            plugin = (await manager.LoadPluginAsync(archive))!;
            world.LevelData.GameTime = 150;
            mob.Position = new VectorD(1.5, 65, 0.5);
            var restored = new CollisionNotificationBlockEntity
            {
                Id = "minecraft:chest", Shapes = empty, ShapeData = empty, Owner = plugin
            };
            ((IRedstoneLevel)world).SetBlockEntityAt(machinePosition, restored);
            await world.RunQueuedEntityActionsAsync();
            AssertStarts(navigation, 1.5);
            await manager.UnloadPluginAsync(plugin);
        }
        finally
        {
            File.Delete(archive);
        }
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task DataBlockAndStructureLoadsPublishCollisionChanges()
    {
        string[] sources = ["data_block", "structure"];
        await FixtureCases.AssertAllAsync(sources, name => name, async source =>
        {
            await using var context = TestServerFactory.CreateServer($"collision-load-{Guid.NewGuid():N}");
            var world = context.World;
            PrepareGround(world);
            await using var manager = new PluginManager(
                context.Server, context.Provider, context.EventDispatcher,
                context.Provider.GetRequiredService<CommandHandler>(), NullLogger<PluginManager>.Instance,
                new ConfigurationBuilder().Build());
            var archive = Path.Join(Path.GetTempPath(), $"collision-load-{Guid.NewGuid():N}.obby");
            try
            {
                await File.WriteAllBytesAsync(archive, PluginLoading.ProbeArchive("1.0.0"));
                var plugin = (await manager.LoadPluginAsync(archive))!;
                var initial = await PlaceMachine(world);
                initial.Owner = plugin;
                Assert.Empty(initial.ShapeData!.Collision);
                var mob = CreateMob(world);
                var navigation = Assert.IsType<Navigator>(mob.Navigator);
                Assert.True(navigation.MoveTo(new VectorD(9.5, 65, 0.5), 0));
                AssertStarts(navigation, 0.5);
                mob.Position = new VectorD(2.5, 65, 0.5);
                world.LevelData.GameTime = 100;

                if (source == "data_block")
                {
                    var handler = (CommandHandler)context.Server.CommandHandler;
                    handler.RegisterCommandClass<DataCommandModule>(null);
                    handler.RegisterCommandClass<ComputeCommandModule>(null);
                    var command = new CommandContext(
                        "/data modify block 4 66 0 blocked set compute default integer {type:'constant',value:1}",
                        new CommandSender(CommandIssuers.Console, null), null, context.Server) { Level = world };
                    await handler.ProcessCommand(command);
                    Assert.True(command.Succeeded);
                }
                else
                {
                    var settings = new StructurePlaceSettings { KnownShape = true, IgnoreEntities = true };
                    var machine = new CollisionNotificationBlockEntity
                    {
                        Id = "minecraft:chest", Owner = plugin, Shapes = empty, ShapeData = empty
                    };
                    var level = new CollisionNotificationStructureLevel(world, machine, () =>
                    {
                        // Placement notifications have drained. Only the subsequent NBT publication can
                        // produce a path starting from this newer position and clock.
                        mob.Position = new VectorD(3.5, 65, 0.5);
                        world.LevelData.GameTime = 150;
                    });
                    Assert.True(MachineTemplate().PlaceInWorld(level, machinePosition, machinePosition,
                        settings, new LegacyRandomSource(0)));
                }

                var loaded = Assert.IsAssignableFrom<BlockEntity>(world.GetResidentBlockEntity(machinePosition));
                Assert.Empty(loaded.ShapeData!.Collision);
                await world.DoWorldTickAsync();
                await world.RunQueuedEntityActionsAsync();
                Assert.Single(loaded.ShapeData!.Collision);
                AssertStarts(navigation, source == "structure" ? 3.5 : 2.5);

                // /data's "same key id" unload bug retains the full NBT header in SavedData. Normalize only
                // during cleanup, after the collision assertions; this PR does not fix duplicate save headers.
                loaded.SetChanged();
                world.TakeBlockEntityChanges();
                await manager.UnloadPluginAsync(plugin);
            }
            finally
            {
                File.Delete(archive);
            }
        });
    }

    private static StructureTemplate MachineTemplate()
    {
        var palette = new NbtList(NbtTagType.Compound, "palette")
        {
            new NbtCompound { new NbtTag<string>("Name", "minecraft:chest") }
        };
        var blocks = new NbtList(NbtTagType.Compound, "blocks")
        {
            new NbtCompound
            {
                Ints("pos", 0, 0, 0), new NbtTag<int>("state", 0),
                new NbtCompound("nbt") { new NbtTag<int>("blocked", 1) }
            }
        };
        using var stream = new MemoryStream();
        using (var writer = new NbtWriterStream(stream, NbtCompression.None, ""))
        {
            writer.WriteTag(Ints("size", 1, 1, 1));
            writer.WriteTag(palette);
            writer.WriteTag(blocks);
            writer.WriteTag(new NbtList(NbtTagType.Compound, "entities"));
            writer.EndCompound();
            writer.TryFinish();
        }
        return StructureTemplate.Load(new MemoryStream(stream.ToArray()), NbtCompression.None);
    }

    private static NbtList Ints(string name, params int[] values)
    {
        var list = new NbtList(NbtTagType.Int, name);
        foreach (var value in values)
            list.Add(new NbtTag<int>("", value));
        return list;
    }

    private static async Task<CollisionNotificationBlockEntity> PlaceMachine(World world)
    {
        await world.SetBlockAsync(machinePosition, BlocksRegistry.Chest);
        var entity = new CollisionNotificationBlockEntity
        {
            Id = "minecraft:chest", Shapes = empty, ShapeData = empty
        };
        ((IRedstoneLevel)world).SetBlockEntityAt(machinePosition, entity);
        await world.RunQueuedEntityActionsAsync();
        world.SendBlockEntityUpdates();
        await world.RunQueuedEntityActionsAsync();
        return entity;
    }

    private static void Publish(World world, CollisionNotificationBlockEntity entity, string publication)
    {
        if (publication == "changed")
        {
            entity.SetChanged();
            world.TakeBlockEntityChanges();
        }
        else if (publication == "update")
        {
            entity.SendUpdate();
            world.SendBlockEntityUpdates();
        }
        else
        {
            Assert.True(world.RefreshBlockEntitySnapshot(entity));
        }
    }

    private static void AssertStarts(Navigator navigation, double x) =>
        Assert.Equal(x, Assert.IsType<MobPath>(navigation.CurrentPath).Nodes[0].X);

    private static void AssertStraight(Navigator navigation) =>
        Assert.All(Assert.IsType<MobPath>(navigation.CurrentPath).Nodes, node => Assert.Equal(0.5, node.Z));

    private static void AssertDetour(Navigator navigation) =>
        Assert.Contains(Assert.IsType<MobPath>(navigation.CurrentPath).Nodes, node => node.Z != 0.5);

    // Supplies an already constructed plugin entity to the real template's NBT load. Each live write releases
    // its lock before the template continues, and the initial placement drain cannot mask a missing load signal.
    private sealed class CollisionNotificationStructureLevel(
        World world, BlockEntity machine, Action beforeLoad) : IWorldGenLevel
    {
        public long Seed => 0;
        public int MinY => world.MinY;
        public int Height => world.Height;
        public int SeaLevel => 63;
        public IRandomSource Random { get; } = new LegacyRandomSource(0);

        public IBlock GetBlock(Vector position) => world.BlockUpdates.GetBlock(position);

        public bool SetBlock(Vector position, IBlock block)
        {
            world.SetBlockAsync(position, block).GetAwaiter().GetResult();
            return true;
        }

        public bool EnsureCanWrite(Vector position) => world.GetLoadedChunk(position.X >> 4, position.Z >> 4) is not null;

        public IBlockEntity? GetBlockEntity(Vector position)
        {
            ((IRedstoneLevel)world).SetBlockEntityAt(position, machine);
            world.RunQueuedEntityActionsAsync().GetAwaiter().GetResult();
            beforeLoad();
            return machine;
        }

        public void SetBlockEntity(Vector position, IBlockEntity entity) =>
            ((IRedstoneLevel)world).SetBlockEntityAt(position, entity);

        public int GetHeight(HeightmapType type, int x, int z) => throw new NotSupportedException();
        public BiomeCodec GetBiome(Vector position) => throw new NotSupportedException();
        public void AddEntity(GeneratedEntity entity) => throw new NotSupportedException();
        public void MarkForPostProcessing(Vector position) => throw new NotSupportedException();
        public void ScheduleFluidTick(Vector position) => throw new NotSupportedException();
    }

    private sealed class CollisionNotificationBlockEntity : BlockEntity
    {
        internal BlockShapes? Shapes;
        internal int ShapeReads;
        internal Action? BeforeShapes;

        protected internal override void Save(NbtCompound tag) =>
            tag.Add(new NbtTag<int>("blocked", ReferenceEquals(Shapes, full) ? 1 : 0));

        protected internal override void Load(NbtCompound tag) =>
            Shapes = tag.GetInt("blocked") == 0 ? empty : full;

        protected internal override BlockShapes? GetShapes()
        {
            Interlocked.Increment(ref ShapeReads);
            BeforeShapes?.Invoke();
            return Shapes;
        }
    }
}
