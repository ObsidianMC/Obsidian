using System.Diagnostics.Tracing;

namespace Obsidian.MobAiBench;

[EventSource(Name = "Obsidian-MobAiBench")]
internal sealed class BenchEvents : EventSource
{
    public static readonly BenchEvents Log = new();

    [Event(1)]
    public void MeasureStart(int run) => WriteEvent(1, run);

    [Event(2)]
    public void MeasureStop(int run) => WriteEvent(2, run);
}
