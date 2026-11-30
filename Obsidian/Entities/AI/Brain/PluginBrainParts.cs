using Obsidian.API.AI;
using Obsidian.Plugins;
using Obsidian.Plugins.PluginProviders;
using System.Runtime.Loader;

namespace Obsidian.Entities.AI.Brain;

/// <summary>
/// Whose a behaviour or sensor given through the API is: the plugin whose code it is, or else the plugin whose call
/// added it. Calls into a plugin's code are calls into the plugin, refused once it starts unloading, so none of its
/// code runs while it's released; its mobs then drop what it gave them (<see cref="MobBrain.ReleasePluginParts"/>).
/// </summary>
internal readonly struct PluginPartOwner
{
    // The plugin whose code the part is, whose calls are guarded; null for the server's code.
    private readonly PluginContainer? plugin;

    public PluginPartOwner(object code)
    {
        var codeContext = AssemblyLoadContext.GetLoadContext(code.GetType().Assembly);
        this.plugin = codeContext is PluginLoadContext { Container: PluginContainer container } ? container : null;
        this.Context = codeContext as PluginLoadContext ?? PluginCall.CurrentPlugin?.LoadContext;
    }

    /// <summary>
    /// The load context of the plugin the part belongs to, or null for the server's.
    /// </summary>
    public AssemblyLoadContext? Context { get; }

    /// <summary>
    /// Starts a call into the part's code: null and allowed for the server's code, null and refused for a plugin
    /// that's unloading.
    /// </summary>
    public PluginCall? Enter(out bool allowed)
    {
        if (this.plugin is null)
        {
            allowed = true;
            return null;
        }

        var call = this.plugin.TryEnter();
        allowed = call is not null;
        return call;
    }
}

/// <summary>
/// A <see cref="MobBehavior"/> given through the API, run as a brain behaviour. Each of its methods is called once
/// per tick that needs its answer, under no lock.
/// </summary>
internal sealed class PluginBehavior : BrainBehavior
{
    private readonly MobBehavior behavior;
    private readonly PluginPartOwner owner;
    private readonly IReadOnlyList<(MemoryKey Key, MemoryState State)> conditions;

    public PluginBehavior(MobBehavior behavior) : base(behavior.GetType().Name)
    {
        this.behavior = behavior;
        this.owner = new PluginPartOwner(behavior);
        this.conditions = [.. behavior.Conditions.Select(condition => (condition.Key, StateOf(condition.Requirement)))];
    }

    public AssemblyLoadContext? Owner => this.owner.Context;

    public override IEnumerable<MemoryKey> Memories => this.conditions.Select(condition => condition.Key);

    public override bool TryStart(in BrainContext context)
    {
        if (!Satisfies(context.Memories, this.conditions))
            return false;

        using var call = this.owner.Enter(out var allowed);
        if (!allowed || !this.behavior.CanStart())
            return false;

        this.IsRunning = true;
        this.behavior.Start();
        return true;
    }

    public override void TickOrStop(in BrainContext context)
    {
        using var call = this.owner.Enter(out var allowed);
        if (!allowed)
        {
            // Its plugin is unloading: it stops without calling into the plugin.
            this.IsRunning = false;
            return;
        }

        if (this.behavior.CanContinue())
        {
            this.behavior.Tick();
            return;
        }

        this.IsRunning = false;
        this.behavior.Stop();
    }

    public override void Stop(in BrainContext context)
    {
        this.IsRunning = false;
        using var call = this.owner.Enter(out var allowed);
        if (allowed)
            this.behavior.Stop();
    }

    private static MemoryState StateOf(MemoryRequirement requirement) => requirement switch
    {
        MemoryRequirement.Present => MemoryState.Present,
        MemoryRequirement.Absent => MemoryState.Absent,
        MemoryRequirement.Registered => MemoryState.Registered,
        _ => throw new ArgumentOutOfRangeException(nameof(requirement), requirement, null),
    };
}

/// <summary>
/// A <see cref="MobSensor"/> given through the API, run as a brain sensor. It's never delayed, so it scans on the
/// brain's first tick after it's added and draws nothing from the mob's random.
/// </summary>
internal sealed class PluginSensor(MobSensor sensor) : BrainSensor(sensor.Interval)
{
    private readonly PluginPartOwner owner = new(sensor);

    public AssemblyLoadContext? Owner => this.owner.Context;

    public override IEnumerable<MemoryKey> Memories => sensor.Memories;

    protected override void Scan(in BrainContext context)
    {
        using var call = this.owner.Enter(out var allowed);
        if (allowed)
            sensor.Scan();
    }
}
