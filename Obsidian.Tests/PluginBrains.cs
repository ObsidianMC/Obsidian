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
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Obsidian.Tests;

/// <summary>
/// What a plugin adds to a brain mob's brain through <see cref="IAiBuilder.Brain"/>: its behaviour and sensor run,
/// unloading the plugin removes them, its memory keys and their values from the mob, and additions join between brain
/// ticks from any thread, with parts that throw logged rather than stopping the tick.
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
        var container = await LoadAsync(manager, path);
        CallProbe(container, nameof(PluginBrainProbe.Add), tadpole, new Entities.AI.AiBuilder(tadpole));
        await TickAsync(tadpole, 6);
        Assert.True(PluginBrainProbe.Count(PluginBrainProbe.Scans) > 0);
        Assert.Equal(1, PluginBrainProbe.Count(PluginBrainProbe.Starts));
        Assert.True(PluginBrainProbe.Count(PluginBrainProbe.Ticks) > 0);
        Assert.True(MemoryKey.TryGet(PluginBrainProbe.SeenKey, out _));
        Assert.Contains(tadpole.MemoryStore.Keys, key => key.Identifier == PluginBrainProbe.SeenKey);

        // The key is the plugin's: no other code gets it.
        Assert.Throws<ArgumentException>(() => MemoryKey.Create<int>(PluginBrainProbe.SeenKey));

        // Keys the plugin's code makes outside its calls are its own too, by their codec or their value type.
        PluginBrainProbe.MakeKeysOutsideACall(container);
        Assert.True(MemoryKey.TryGet(PluginBrainProbe.CodecKey, out _));
        Assert.True(MemoryKey.TryGet(PluginBrainProbe.GenericKey, out _));

        // An addition still queued when the plugin unloads never joins.
        CallProbe(container, nameof(PluginBrainProbe.AddLate), tadpole, new Entities.AI.AiBuilder(tadpole));
        Assert.True(tadpole.Brain.HasPendingAdds);
        var addLate = ProbeMethod(container, nameof(PluginBrainProbe.AddLate));

        // Mobs drop what the plugin gave them on their level's next tick; its keys are no longer found from the unload.
        await UnloadAllAsync(manager);
        Assert.False(MemoryKey.TryGet(PluginBrainProbe.SeenKey, out _));
        Assert.False(MemoryKey.TryGet(PluginBrainProbe.CodecKey, out _));
        Assert.False(MemoryKey.TryGet(PluginBrainProbe.GenericKey, out _));

        // Loaded again before the level dropped the old key, the plugin makes the identifier again and registers it:
        // with no value of its own yet, the old key's saved value stays saved when the level drops the old key.
        var reloaded = await LoadAsync(manager, path);
        var seen = Assert.IsType<MemoryKey<int>>(CallProbe(reloaded, nameof(PluginBrainProbe.MakeSeen)));
        tadpole.MemoryStore.Register(seen);
        var savedBefore = SavedSeen(tadpole);
        await context.World.DoWorldTickAsync();
        Assert.Equal(savedBefore, SavedSeen(tadpole));

        // Once the new key is set, the mob saves its value alone.
        tadpole.MemoryStore.Set(seen, 42);
        Assert.Equal(42, SavedSeen(tadpole));

        // Loaded a third time, the plugin's new key, set and then erased, saves nothing: not while the old key still
        // holds 42, nor once the level drops the old key.
        await UnloadAllAsync(manager);
        var third = await LoadAsync(manager, path);
        var seenAgain = Assert.IsType<MemoryKey<int>>(CallProbe(third, nameof(PluginBrainProbe.MakeSeen)));
        tadpole.MemoryStore.Register(seenAgain);
        tadpole.MemoryStore.Set(seenAgain, 7);
        Assert.Equal(7, SavedSeen(tadpole));
        tadpole.MemoryStore.Erase(seenAgain);
        Assert.Null(SavedSeenOrNull(tadpole));
        await context.World.DoWorldTickAsync();
        Assert.Null(SavedSeenOrNull(tadpole));

        // Set again before the plugin unloads, its value is kept once the level drops the key.
        tadpole.MemoryStore.Set(seenAgain, 42);
        Assert.Equal(42, SavedSeen(tadpole));
        await UnloadAllAsync(manager);
        await context.World.DoWorldTickAsync();

        // Nor does one the plugin's code makes once its mobs dropped its parts, outside any call into it: it's refused
        // before it's queued.
        addLate.Invoke(null, [tadpole, new Entities.AI.AiBuilder(tadpole)]);
        Assert.False(tadpole.Brain.HasPendingAdds);
        await tadpole.TickAsync();

        // Nothing of the plugin is left on the mob or queued for it, and nothing of it runs; its saved value is kept as
        // saved.
        Assert.DoesNotContain(tadpole.MemoryStore.Keys, key => key.Identifier.StartsWith("probe:"));
        Assert.DoesNotContain(tadpole.Brain.Behaviors(), behavior => behavior is Entities.AI.Brain.PluginBehavior);
        Assert.DoesNotContain(tadpole.Brain.Sensors, sensor => sensor is Entities.AI.Brain.PluginSensor);
        Assert.False(tadpole.Brain.HasPendingAdds);
        Assert.Equal(42, SavedSeen(tadpole));
        PluginBrainProbe.ClearCounts();
        await TickAsync(tadpole, 6);
        Assert.Equal(0, PluginBrainProbe.Count(PluginBrainProbe.Scans));
        Assert.Equal(0, PluginBrainProbe.Count(PluginBrainProbe.Starts));
        Assert.Equal(0, PluginBrainProbe.Count(PluginBrainProbe.Ticks));
        Assert.Equal(0, PluginBrainProbe.Count(PluginBrainProbe.LateStarts));
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task AdditionsJoinBetweenTicksAndThrowingPartsDoNotStopTheTick()
    {
        await using var context = TestServerFactory.CreateServer($"brain-parts-{Guid.NewGuid():N}");
        AddEmptyChunk(context.World);
        var tadpole = (Tadpole)context.World.SpawnEntity(position, EntityType.Tadpole);
        await tadpole.TickAsync();
        var brain = tadpole.Brain!;

        // A sensor holds the brain's tick while another thread adds a behaviour; it joins only after that tick.
        var added = new CountingBehavior();
        using var gate = new GateSensor();
        brain.AddSensor(gate);
        await tadpole.TickAsync();
        Assert.Equal(1, gate.Scans);

        var ticking = Task.Run(() => tadpole.TickAsync());
        try
        {
            Assert.True(gate.Scanning.Wait(TimeSpan.FromSeconds(10)));
            await Task.Run(() => brain.AddBehavior("minecraft:core", 9, added));
        }
        finally
        {
            gate.Release.Set();
            await ticking;
        }

        Assert.True(gate.Released);
        Assert.Equal(0, added.Starts);
        Assert.True(brain.HasPendingAdds);

        await tadpole.TickAsync();
        Assert.Equal(1, added.Starts);
        Assert.False(brain.HasPendingAdds);

        // Parts that throw are logged; the brain goes on, a behaviour whose start threw isn't running, and one whose
        // tick threw is stopped.
        var throwingStart = new ThrowingBehavior(throwOnStart: true);
        var throwingTick = new ThrowingBehavior(throwOnStart: false);
        brain.AddSensor(new ThrowingSensor());
        brain.AddBehavior("minecraft:core", 9, throwingStart);
        brain.AddBehavior("minecraft:core", 9, throwingTick);
        await TickAsync(tadpole, 2);

        // The behaviour whose start threw tries to start again on the next tick, as a stopped one does.
        Assert.Equal(2, throwingStart.Starts);
        Assert.Equal(0, throwingStart.Stops);
        Assert.Equal(1, throwingTick.Starts);
        Assert.Equal(1, throwingTick.Stops);
        Assert.Equal(2, throwingTick.Ticks);
        Assert.Equal(3, added.Ticks);
    }

    // Loads the plugin from path.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<PluginContainer> LoadAsync(PluginManager manager, string path) =>
        (await manager.LoadPluginAsync(path))!;

    // Runs one of PluginBrainProbe's methods in the plugin's copy of the test assembly, in a call into the plugin as
    // an event handler's is. Out of the test method so that no local keeps the plugin's objects alive.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static object? CallProbe(PluginContainer container, string method, params object[] arguments)
    {
        var assembly = container.Plugin!.GetType().Assembly;
        var probe = assembly.GetType(typeof(PluginBrainProbe).FullName!)!;

        using var call = container.TryEnter();
        return probe.GetMethod(method)!.Invoke(null, arguments);
    }

    // One of PluginBrainProbe's methods in the plugin's copy of the test assembly, to call outside any call into it.
    private static System.Reflection.MethodInfo ProbeMethod(PluginContainer container, string method)
    {
        var assembly = container.Plugin!.GetType().Assembly;
        return assembly.GetType(typeof(PluginBrainProbe).FullName!)!.GetMethod(method)!;
    }

    // The probe's seen memory as the mob saves it.
    private static int SavedSeen(Mob mob) =>
        SavedSeenOrNull(mob) ?? throw new KeyNotFoundException($"The mob saves no {PluginBrainProbe.SeenKey}.");

    private static int? SavedSeenOrNull(Mob mob)
    {
        var memories = (NbtCompound)mob.MemoryStore.Save()["memories"];
        if (!memories.TryGetTag<NbtCompound>(PluginBrainProbe.SeenKey, out var entry))
            return null;

        return ((NbtTag<int>)entry["value"]).Value;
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

    public const string LateStarts = "Obsidian.Tests.PluginBrainProbe.LateStarts";

    public const string CodecKey = "probe:codec_only";

    public const string GenericKey = "probe:generic";

    /// <summary>
    /// Adds the sensor and the behaviour to the mob's brain.
    /// </summary>
    public static void Add(IMob mob, IAiBuilder ai)
    {
        var seen = MakeSeen();
        ai.Brain!.AddSensor(new SeenSensor(mob, seen));
        ai.Brain.AddBehavior("minecraft:core", 4, new SeenBehavior(MemoryCondition.Present(seen)));
    }

    /// <summary>
    /// Adds a behaviour that counts its starts in <see cref="LateStarts"/>.
    /// </summary>
    public static void AddLate(IMob mob, IAiBuilder ai) => ai.Brain!.AddBehavior("minecraft:core", 5, new LateBehavior());

    /// <summary>
    /// Makes the seen memory's key, saved with a codec of the plugin's.
    /// </summary>
    public static MemoryKey<int> MakeSeen() => MemoryKey.Create(SeenKey, IntCodec());

    /// <summary>
    /// Runs the plugin's code outside any call into it, making a key whose codec is the plugin's and one whose values
    /// are a collection of a type of the plugin's.
    /// </summary>
    public static void MakeKeysOutsideACall(PluginContainer container)
    {
        var assembly = container.Plugin!.GetType().Assembly;
        var probe = assembly.GetType(typeof(PluginBrainProbe).FullName!)!;
        probe.GetMethod(nameof(MakeKeys))!.Invoke(null, null);
    }

    public static void MakeKeys()
    {
        MemoryKey.Create(CodecKey, IntCodec());
        MemoryKey.Create<List<Marker>>(GenericKey);
    }

    public static int Count(string name) => (int)(AppContext.GetData(name) ?? 0);

    public static void ClearCounts()
    {
        AppContext.SetData(Scans, null);
        AppContext.SetData(Starts, null);
        AppContext.SetData(Ticks, null);
        AppContext.SetData(LateStarts, null);
    }

    private static ComponentCodec<int> IntCodec() => new(
        value => new NbtTag<int>("", value),
        tag => ((NbtTag<int>)tag).Value);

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

    private sealed class LateBehavior : MobBehavior
    {
        public override void Start() => Increment(LateStarts);
    }

    public sealed class Marker
    {
    }
}

// Brain parts of the server's own code for PluginBrains: they count their calls on themselves.
internal sealed class CountingBehavior : MobBehavior
{
    public int Starts { get; private set; }

    public int Ticks { get; private set; }

    public override void Start() => this.Starts++;

    public override bool CanContinue() => true;

    public override void Tick() => this.Ticks++;
}

internal sealed class ThrowingBehavior(bool throwOnStart) : MobBehavior
{
    public int Starts { get; private set; }

    public int Ticks { get; private set; }

    public int Stops { get; private set; }

    public override void Start()
    {
        this.Starts++;
        if (throwOnStart)
            throw new InvalidOperationException("Start throws.");
    }

    public override bool CanContinue() => true;

    public override void Tick()
    {
        this.Ticks++;
        if (this.Ticks == 2)
            throw new InvalidOperationException("Tick throws.");
    }

    public override void Stop() => this.Stops++;
}

internal sealed class ThrowingSensor() : MobSensor(1)
{
    public override void Scan() => throw new InvalidOperationException("Scan throws.");
}

// Holds the brain's second scan until released, so another thread can act while the brain ticks.
internal sealed class GateSensor() : MobSensor(1), IDisposable
{
    public int Scans { get; private set; }

    public ManualResetEventSlim Scanning { get; } = new();

    public ManualResetEventSlim Release { get; } = new();

    // Whether the held scan was released, rather than timing out.
    public bool Released { get; private set; }

    public override void Scan()
    {
        this.Scans++;
        if (this.Scans != 2)
            return;

        this.Scanning.Set();
        this.Released = this.Release.Wait(TimeSpan.FromSeconds(10));
    }

    public void Dispose()
    {
        this.Scanning.Dispose();
        this.Release.Dispose();
    }
}
