using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Obsidian.API;
using Obsidian.API.BlockEntities;
using Obsidian.API.Commands;
using Obsidian.Commands;
using Obsidian.Commands.Framework;
using Obsidian.Commands.Modules;
using Obsidian.Nbt;
using Obsidian.Plugins;
using Obsidian.Registries;
using Obsidian.Tests.Fakes;
using Obsidian.WorldData;
using Obsidian.WorldData.Redstone;
using System;
using System.IO;
using System.Threading.Tasks;
using Xunit;

namespace Obsidian.Tests;

[Collection(nameof(PluginTagFiles))]
public sealed class BlockEntityDataHeaders
{
    private static readonly Vector position = new(4, 66, 0);

    [Theory(Timeout = TestServerFactory.TestTimeout)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ComputedPluginDataSurvivesImmediateSaveOrUnload(bool unloadFirst)
    {
        await using var context = TestServerFactory.CreateServer($"data-header-plugin-{Guid.NewGuid():N}");
        var world = context.World;
        WorldBlockEntities.AddEmptyChunk(world);
        await using var manager = new PluginManager(
            context.Server, context.Provider, context.EventDispatcher,
            context.Provider.GetRequiredService<CommandHandler>(), NullLogger<PluginManager>.Instance,
            new ConfigurationBuilder().Build());
        var archive = Path.Join(Path.GetTempPath(), $"data-header-{Guid.NewGuid():N}.obby");
        try
        {
            await File.WriteAllBytesAsync(archive, PluginLoading.ProbeArchive("1.0.0"));
            var plugin = Assert.IsType<PluginContainer>(await manager.LoadPluginAsync(archive));
            Assert.True(BlocksRegistry.TryGetPluginBlock("probe:crate", out var block));
            await world.SetBlockAsync(position, block.DefaultState);
            var entity = new SavedIntegerBlockEntity { Id = "probe:crate", Owner = plugin };
            ((IRedstoneLevel)world).SetBlockEntityAt(position, entity);
            await world.RunQueuedEntityActionsAsync();
            world.TakeBlockEntityChanges();

            await ModifyAsync(context);

            // Neither a tick nor SetChanged may normalize the snapshot before the save or unload.
            if (unloadFirst)
            {
                await manager.UnloadPluginAsync(plugin);
                var kept = Assert.IsType<DataBlockEntity>(world.GetResidentBlockEntity(position));
                AssertSaved(kept, "probe:crate", 1);
            }
            else
            {
                AssertSaved(entity, "probe:crate", 1);
                await manager.UnloadPluginAsync(plugin);
                var kept = Assert.IsType<DataBlockEntity>(world.GetResidentBlockEntity(position));
                AssertSaved(kept, "probe:crate", 1);
            }
        }
        finally
        {
            File.Delete(archive);
        }
    }

    [Theory(Timeout = TestServerFactory.TestTimeout)]
    [InlineData("minecraft:chest")]
    [InlineData("minecraft:mob_spawner")]
    public async Task ComputedVanillaDataSurvivesImmediateSave(string id)
    {
        await using var context = TestServerFactory.CreateServer($"data-header-vanilla-{Guid.NewGuid():N}");
        var chunk = WorldBlockEntities.AddEmptyChunk(context.World);
        var entity = BlockEntityNbt.Create(id, position);
        chunk.SetBlockEntity(position.X, position.Y, position.Z, entity);
        context.World.AttachBlockEntity(entity);

        await ModifyAsync(context);

        AssertSaved(entity, id, 1);
    }

    [Fact]
    public void FullMetadataLoadPreservesComponentsAndUsesResidentIdentity()
    {
        var original = new DataBlockEntity { Id = "minecraft:mob_spawner", BlockPosition = position };
        original.Set("blocked", 1);
        original.Set(new NbtCompound("components")
        {
            new NbtCompound("minecraft:custom_data") { new NbtTag<int>("marker", 42) }
        });
        var full = BlockEntityNbt.Save(original)!;
        var expected = Snbt.Write(full);
        var resident = new DataBlockEntity { Id = original.Id, BlockPosition = position };

        BlockEntityNbt.LoadInto(resident, full);

        Assert.Equal(expected, Snbt.Write(BlockEntityNbt.Save(resident)!));
        var reloaded = BlockEntityNbt.Load(full, original.Id, position, pluginInstances: false);
        Assert.Equal(expected, Snbt.Write(BlockEntityNbt.Save(reloaded)!));

        // A template or /data edit cannot replace the resident's identity with fields from its payload.
        full.Remove("id");
        full.Add(new NbtTag<string>("id", "test:other"));
        full.Remove("x");
        full.Add(new NbtTag<int>("x", 200));
        full.Remove("keepPacked");
        full.Add(new NbtTag<bool>("keepPacked", true));
        BlockEntityNbt.LoadInto(resident, full);
        Assert.Equal(expected, Snbt.Write(BlockEntityNbt.Save(resident)!));
    }

    private static async Task ModifyAsync(RealServerContext context)
    {
        var handler = (CommandHandler)context.Server.CommandHandler;
        handler.RegisterCommandClass<DataCommandModule>(null);
        handler.RegisterCommandClass<ComputeCommandModule>(null);
        var command = new CommandContext(
            "/data modify block 4 66 0 blocked set compute default integer {type:'constant',value:1}",
            new CommandSender(CommandIssuers.Console, null), null, context.Server) { Level = context.World };

        await handler.ProcessCommand(command);

        Assert.True(command.Succeeded);
        Assert.Equal(1, command.Result);
    }

    private static void AssertSaved(BlockEntity entity, string id, int value)
    {
        var saved = Assert.IsType<NbtCompound>(BlockEntityNbt.Save(entity));
        Assert.Equal(id, saved.GetString("id"));
        Assert.Equal(position.X, saved.GetInt("x"));
        Assert.Equal(position.Y, saved.GetInt("y"));
        Assert.Equal(position.Z, saved.GetInt("z"));
        Assert.Equal(value, saved.GetInt("blocked"));

        var reloaded = BlockEntityNbt.Load(saved, id, position, pluginInstances: false);
        Assert.Equal(Snbt.Write(saved), Snbt.Write(BlockEntityNbt.Save(reloaded)!));
    }

    private sealed class SavedIntegerBlockEntity : BlockEntity
    {
        private int blocked;

        protected internal override void Load(NbtCompound tag) => this.blocked = tag.GetInt("blocked");

        protected internal override void Save(NbtCompound tag) => tag.Add(new NbtTag<int>("blocked", this.blocked));
    }
}
