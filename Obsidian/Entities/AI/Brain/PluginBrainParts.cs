using Microsoft.Extensions.Logging;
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

    // The plugin the part belongs to: the one whose code it is, or else the one whose call added it.
    private readonly PluginContainer? owner;

    public PluginPartOwner(object code)
    {
        var codeContext = AssemblyLoadContext.GetLoadContext(code.GetType().Assembly);
        this.plugin = codeContext is PluginLoadContext { Container: PluginContainer container } ? container : null;
        this.owner = this.plugin ?? PluginCall.CurrentPlugin;
        this.Context = codeContext as PluginLoadContext ?? PluginCall.CurrentPlugin?.LoadContext;
    }

    /// <summary>
    /// The load context of the plugin the part belongs to, or null for the server's.
    /// </summary>
    public AssemblyLoadContext? Context { get; }

    /// <summary>
    /// Whether the plugin the part belongs to has started unloading, so the part mustn't join a brain.
    /// </summary>
    public bool IsClosing => this.owner?.IsClosing == true;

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
/// <remarks>
/// A method that throws is logged with the level's logger, as a plugin block's hook is, and the level's tick goes on: a
/// <see cref="MobBehavior.CanStart"/> that throws doesn't start the behaviour, nor does a <see cref="MobBehavior.Start"/>
/// that throws, which leaves it stopped without a <see cref="MobBehavior.Stop"/>. A
/// <see cref="MobBehavior.CanContinue"/> or <see cref="MobBehavior.Tick"/> that throws stops it, calling its Stop.
/// </remarks>
internal sealed partial class PluginBehavior : BrainBehavior
{
    private readonly MobBehavior behavior;
    private readonly IReadOnlyList<(MemoryKey Key, MemoryState State)> conditions;

    public PluginBehavior(MobBehavior behavior) : base(behavior.GetType().Name)
    {
        this.behavior = behavior;
        this.Owner = new PluginPartOwner(behavior);
        this.conditions = [.. behavior.Conditions.Select(condition => (condition.Key, StateOf(condition.Requirement)))];
    }

    public PluginPartOwner Owner { get; }

    public override IEnumerable<MemoryKey> Memories => this.conditions.Select(condition => condition.Key);

    public override bool TryStart(in BrainContext context)
    {
        if (!Satisfies(context.Memories, this.conditions))
            return false;

        using var call = this.Owner.Enter(out var allowed);
        if (!allowed || !this.Run(context, nameof(MobBehavior.CanStart), static behavior => behavior.CanStart()))
            return false;

        this.IsRunning = true;
        if (this.Run(context, nameof(MobBehavior.Start), static behavior => Called(behavior.Start)))
            return true;

        this.IsRunning = false;
        return false;
    }

    public override void TickOrStop(in BrainContext context)
    {
        // A brain refresh earlier in this tick stopped it already.
        if (!this.IsRunning)
            return;

        using var call = this.Owner.Enter(out var allowed);
        if (!allowed)
        {
            // Its plugin is unloading: it stops without calling into the plugin.
            this.IsRunning = false;
            return;
        }

        // Either callback may have the brain refreshed, which stops this: nothing more is called then.
        var continues = this.Run(context, nameof(MobBehavior.CanContinue), static behavior => behavior.CanContinue());
        if (!this.IsRunning)
            return;

        if (continues && this.Run(context, nameof(MobBehavior.Tick), static behavior => Called(behavior.Tick)))
            return;

        if (!this.IsRunning)
            return;

        this.IsRunning = false;
        this.Run(context, nameof(MobBehavior.Stop), static behavior => Called(behavior.Stop));
    }

    public override void Stop(in BrainContext context)
    {
        this.IsRunning = false;
        using var call = this.Owner.Enter(out var allowed);
        if (allowed)
            this.Run(context, nameof(MobBehavior.Stop), static behavior => Called(behavior.Stop));
    }

    // Calls one of the behaviour's methods, false when it threw, which is logged.
    private bool Run(in BrainContext context, string method, Func<MobBehavior, bool> call)
    {
        try
        {
            return call(this.behavior);
        }
        catch (Exception exception)
        {
            PartFailed(context.Level.Logger, exception, this.behavior.GetType().FullName, method);
            return false;
        }
    }

    private static bool Called(Action method)
    {
        method();
        return true;
    }

    private static MemoryState StateOf(MemoryRequirement requirement) => requirement switch
    {
        MemoryRequirement.Present => MemoryState.Present,
        MemoryRequirement.Absent => MemoryState.Absent,
        MemoryRequirement.Registered => MemoryState.Registered,
        _ => throw new ArgumentOutOfRangeException(nameof(requirement), requirement, null),
    };

    [LoggerMessage(Level = LogLevel.Error, Message = "The brain behaviour {Behavior}'s {Method} failed")]
    private static partial void PartFailed(ILogger logger, Exception exception, string? behavior, string method);
}

/// <summary>
/// A <see cref="MobSensor"/> given through the API, run as a brain sensor. It's never delayed, so it scans on the
/// brain's first tick after it's added and draws nothing from the mob's random. A scan that throws is logged with the
/// level's logger, and the level's tick goes on.
/// </summary>
internal sealed partial class PluginSensor(MobSensor sensor) : BrainSensor(sensor.Interval)
{
    public PluginPartOwner Owner { get; } = new(sensor);

    public override IEnumerable<MemoryKey> Memories => sensor.Memories;

    protected override void Scan(in BrainContext context)
    {
        using var call = this.Owner.Enter(out var allowed);
        if (!allowed)
            return;

        try
        {
            sensor.Scan();
        }
        catch (Exception exception)
        {
            ScanFailed(context.Level.Logger, exception, sensor.GetType().FullName);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The brain sensor {Sensor}'s Scan failed")]
    private static partial void ScanFailed(ILogger logger, Exception exception, string? sensor);
}
