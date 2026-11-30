using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Obsidian.API;
using Obsidian.API.AI;
using Obsidian.API.Inventory.DataComponents;
using Obsidian.API.Registries;
using Obsidian.Commands.Framework;
using Obsidian.Entities;
using Obsidian.Nbt;
using Obsidian.Plugins;
using Obsidian.Registries;
using Obsidian.Tests.Fakes;
using Obsidian.WorldData;
using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Xunit;

namespace Obsidian.Tests;

/// <summary>
/// What a plugin adds to a brain mob's brain through <see cref="IAiBuilder.Brain"/>: its behaviour and sensor run, and
/// unloading the plugin removes them, its memory key and the key's value from the mob, with nothing left holding them.
/// </summary>
// Loading plugins merges their tags into vanilla's, which PluginTagFiles changes too.
[Collection(nameof(PluginTagFiles))]
public sealed class PluginBrains : IDisposable
{
    private static readonly VectorD position = new(8, 70, 8);

    private readonly string folder = Path.Join(Path.GetTempPath(), $"obsidian-plugins-{Guid.NewGuid():N}");

    public PluginBrains() => Directory.CreateDirectory(this.folder);

    public void Dispose()
    {
        PluginBrainProbe.ClearCounts();
        Directory.Delete(this.folder, recursive: true);
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task Unload_RemovesTheBehaviourSensorAndMemoryKeyItAddedToABrain()
    {
        await using var context = TestServerFactory.CreateServer($"probe-brain-{Guid.NewGuid():N}");
        AddEmptyChunk(context.World);
        await using var manager = CreateManager(context);
        var path = Path.Join(this.folder, "probe.obby");
        await File.WriteAllBytesAsync(path, PluginLoading.ProbeArchive("1.0.0"));

        // The tadpole's first tick builds its brain.
        var tadpole = (Tadpole)context.World.SpawnEntity(position, EntityType.Tadpole);
        await tadpole.TickAsync();
        Assert.NotNull(tadpole.Brain);

        // The plugin's sensor fills its memory, and its behaviour starts on it and ticks.
        var parts = await AddPluginPartsAsync(manager, path, tadpole);
        await TickAsync(tadpole, 6);
        Assert.True(PluginBrainProbe.Count(PluginBrainProbe.Scans) > 0);
        Assert.Equal(1, PluginBrainProbe.Count(PluginBrainProbe.Starts));
        Assert.True(PluginBrainProbe.Count(PluginBrainProbe.Ticks) > 0);
        Assert.True(MemoryKey.TryGet(PluginBrainProbe.SeenKey, out _));
        Assert.Contains(tadpole.MemoryStore.Keys, key => key.Identifier == PluginBrainProbe.SeenKey);

        // Mobs drop what the plugin gave them on their level's next tick; its key is no longer found from the unload.
        await UnloadAllAsync(manager);
        Assert.False(MemoryKey.TryGet(PluginBrainProbe.SeenKey, out _));
        await context.World.DoWorldTickAsync();

        // The key and its value are gone from the mob, its saved value is kept as saved, and nothing of the plugin runs.
        Assert.DoesNotContain(tadpole.MemoryStore.Keys, key => key.Identifier == PluginBrainProbe.SeenKey);
        var memories = (NbtCompound)tadpole.MemoryStore.Save()["memories"];
        Assert.True(memories.HasTag(PluginBrainProbe.SeenKey));
        PluginBrainProbe.ClearCounts();
        await TickAsync(tadpole, 6);
        Assert.Equal(0, PluginBrainProbe.Count(PluginBrainProbe.Scans));
        Assert.Equal(0, PluginBrainProbe.Count(PluginBrainProbe.Starts));
        Assert.Equal(0, PluginBrainProbe.Count(PluginBrainProbe.Ticks));

        // Nothing holds the behaviour, the sensor or the key: a full collection takes them.
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.All(parts, part => Assert.False(part.IsAlive, $"{part.Target} is still referenced."));
    }

    // Loads the plugin and has its code add a behaviour and a sensor to the tadpole's brain, in a call into the plugin
    // as an event handler's is. Out of the test method so that no local keeps them alive.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<WeakReference[]> AddPluginPartsAsync(
        PluginManager manager,
        string path,
        Tadpole tadpole)
    {
        var container = (await manager.LoadPluginAsync(path))!;
        var assembly = container.Plugin!.GetType().Assembly;
        var probe = assembly.GetType(typeof(PluginBrainProbe).FullName!)!;
        var add = probe.GetMethod(nameof(PluginBrainProbe.Add))!;

        using var call = container.TryEnter();
        return (WeakReference[])add.Invoke(null, [tadpole, new Entities.AI.AiBuilder(tadpole)])!;
    }

    private static async Task TickAsync(Mob mob, int ticks)
    {
        for (var tick = 0; tick < ticks; tick++)
        {
            await mob.TickAsync();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task UnloadAllAsync(PluginManager manager)
    {
        foreach (var plugin in manager.Plugins.ToArray())
        {
            await manager.UnloadPluginAsync(plugin);
        }
    }

    // An empty plains chunk at the test's position, complete, so that the level ticks its entities.
    private static void AddEmptyChunk(World world)
    {
        var chunk = new Chunk(0, 0);
        for (var x = 0; x < 16; x += 4)
        {
            for (var z = 0; z < 16; z += 4)
            {
                for (var y = -64; y < 320; y += 4)
                {
                    chunk.SetBiome(x, y, z, CodecRegistry.Biomes.Plains);
                }
            }
        }

        chunk.SetChunkStatus(ChunkGenStage.full);
        world.LoadRegionByChunk(0, 0).SetChunk(chunk);
    }

    private static PluginManager CreateManager(RealServerContext context) => new(
        context.Server,
        context.Provider,
        context.EventDispatcher,
        context.Provider.GetRequiredService<CommandHandler>(),
        NullLogger<PluginManager>.Instance,
        new ConfigurationBuilder().Build());
}

/// <summary>
/// Plugin code for <see cref="PluginBrains"/>, run from the probe plugin's copy of the test assembly: a sensor that
/// counts its scans into a saved memory of its own, and a behaviour that runs while that memory holds a value. It
/// counts what ran in <see cref="AppContext"/> data, since its static fields belong to its own copy of the assembly.
/// </summary>
public static class PluginBrainProbe
{
    public const string SeenKey = "probe:seen";

    public const string Scans = "Obsidian.Tests.PluginBrainProbe.Scans";

    public const string Starts = "Obsidian.Tests.PluginBrainProbe.Starts";

    public const string Ticks = "Obsidian.Tests.PluginBrainProbe.Ticks";

    /// <summary>
    /// Adds the sensor and the behaviour to the mob's brain, and returns weak references to them and their key, of a
    /// type both copies of the assembly share.
    /// </summary>
    public static WeakReference[] Add(IMob mob, IAiBuilder ai)
    {
        var codec = new ComponentCodec<int>(
            value => new NbtTag<int>("", value),
            tag => ((NbtTag<int>)tag).Value);
        var seen = MemoryKey.Create(SeenKey, codec);
        var behavior = new SeenBehavior(MemoryCondition.Present(seen));
        var sensor = new SeenSensor(mob, seen);

        ai.Brain!.AddSensor(sensor);
        ai.Brain.AddBehavior("minecraft:core", 4, behavior);
        return [new WeakReference(behavior), new WeakReference(sensor), new WeakReference(seen)];
    }

    public static int Count(string name) => (int)(AppContext.GetData(name) ?? 0);

    public static void ClearCounts()
    {
        AppContext.SetData(Scans, null);
        AppContext.SetData(Starts, null);
        AppContext.SetData(Ticks, null);
    }

    private static void Increment(string name) => AppContext.SetData(name, Count(name) + 1);

    private sealed class SeenSensor(IMob mob, MemoryKey<int> seen) : MobSensor(2, seen)
    {
        public override void Scan()
        {
            Increment(Scans);
            mob.Memories.Set(seen, Count(Scans));
        }
    }

    private sealed class SeenBehavior(MemoryCondition seen) : MobBehavior(seen)
    {
        public override void Start() => Increment(Starts);

        public override bool CanContinue() => true;

        public override void Tick() => Increment(Ticks);
    }
}
