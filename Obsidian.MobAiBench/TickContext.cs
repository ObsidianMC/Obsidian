using System.Collections.Concurrent;

namespace Obsidian.MobAiBench;

// The level's empty player-tracking Parallel.ForEachAsync can yield even with no players. Pump captured
// continuations on the measuring thread; do not change the server or mistake its asynchronous tail for I/O.
internal sealed class TickContext : SynchronizationContext, IDisposable
{
    private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> pending = new();

    public override void Post(SendOrPostCallback callback, object? state) => pending.Add((callback, state));

    public void Run(Func<Task> action)
    {
        var previous = Current;
        SetSynchronizationContext(this);
        try
        {
            var task = action();
            while (!task.IsCompleted)
            {
                var work = pending.Take();
                work.Callback(work.State);
            }
            task.GetAwaiter().GetResult();
        }
        finally
        {
            SetSynchronizationContext(previous);
        }
    }

    public void Dispose() => pending.Dispose();
}
