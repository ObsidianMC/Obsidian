using Obsidian.MobAiBench;
using System.Diagnostics;
using System.Globalization;
using System.Runtime;
using System.Runtime.InteropServices;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
var runs = 7;
var ticks = 2000;
var warmup = 400;
var cpu = -1;
var workload = Workload.Goals;
for (var index = 0; index < args.Length; index += 2)
{
    if (args[index] == "--workload" && index + 1 < args.Length
        && Enum.TryParse<Workload>(args[index + 1], ignoreCase: true, out var chosen) && Enum.IsDefined(chosen))
    {
        workload = chosen;
        continue;
    }

    if (index + 1 == args.Length || !int.TryParse(args[index + 1], out var value)
        || value < 0 || value == 0 && args[index] != "--cpu")
    {
        throw new ArgumentException("Use --runs N --ticks N --warmup N (positive), and optional --cpu N (zero based) "
            + "and --workload goals|tadpoles.");
    }
    switch (args[index])
    {
        case "--runs":
            runs = value;
            break;
        case "--ticks":
            ticks = value;
            break;
        case "--warmup":
            warmup = value;
            break;
        case "--cpu":
            cpu = value;
            break;
        default:
            throw new ArgumentException($"Unknown option {args[index]}.");
    }
}

if (cpu >= 0)
{
    if ((!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux()) || cpu >= 64)
        throw new ArgumentException("--cpu supports Windows/Linux processor indices 0..63.");
    using var process = Process.GetCurrentProcess();
    process.ProcessorAffinity = (nint)(1L << cpu);
}

Console.WriteLine($"{RuntimeInformation.OSDescription}; {RuntimeInformation.FrameworkDescription}; "
    + $"{RuntimeInformation.ProcessArchitecture}; CPUs={Environment.ProcessorCount}; serverGC={GCSettings.IsServerGC}; "
    + $"affinity_cpu={cpu}");
var mobs = workload == Workload.Tadpoles
    ? "448 tadpoles on their brains and fish goals"
    : "448 mobs: 128 pigs, 128 cows, 128 sheep, 32 parrots, 32 cod";
Console.WriteLine($"{mobs}; seed=12345; warmup={warmup}; ticks={ticks}; runs={runs}");
Console.WriteLine("mob_phase is the level's inclusive mob entity phase (AI, travel, environment, contacts), "
    + "not pure AI CPU time. search is timed MoveTo; searches/s uses elapsed compute time (unpaced).");
Console.WriteLine("run,ms/tick,mob_phase_ms/tick,mob_phase_pct,search_ms/tick,searches/s,searches/tick,"
    + "bytes/tick,search_bytes/tick,gc0,gc1,gc2,reached_pct,fingerprint");
var samples = new List<Sample>();
string? expected = null;
for (var run = 1; run <= runs; run++)
{
    using var scenario = new Scenario(workload);
    for (var tick = 0; tick < warmup; tick++)
        scenario.Tick();

    scenario.Counters.Clear();
    GC.Collect();
    GC.WaitForPendingFinalizers();
    GC.Collect();
    var gc0 = GC.CollectionCount(0);
    var gc1 = GC.CollectionCount(1);
    var gc2 = GC.CollectionCount(2);
    BenchEvents.Log.MeasureStart(run);
    var allocated = GC.GetTotalAllocatedBytes(precise: true);
    var mobMilliseconds = 0.0;
    var started = Stopwatch.GetTimestamp();
    for (var tick = 0; tick < ticks; tick++)
        mobMilliseconds += scenario.Tick();
    var elapsed = Stopwatch.GetElapsedTime(started).TotalSeconds;
    var bytes = GC.GetTotalAllocatedBytes(precise: true) - allocated;
    var count0 = GC.CollectionCount(0) - gc0;
    var count1 = GC.CollectionCount(1) - gc1;
    var count2 = GC.CollectionCount(2) - gc2;
    BenchEvents.Log.MeasureStop(run);
    var fingerprint = scenario.Fingerprint();
    expected ??= fingerprint;
    if (expected != fingerprint)
        throw new InvalidOperationException($"Non-deterministic replay: {expected} != {fingerprint}.");

    var counters = scenario.Counters;
    var sample = new Sample(elapsed * 1000 / ticks, mobMilliseconds / ticks,
        mobMilliseconds / (elapsed * 1000) * 100,
        counters.SearchTimestampTicks * 1000.0 / Stopwatch.Frequency / ticks,
        counters.Searches / elapsed, counters.Searches / (double)ticks,
        bytes / (double)ticks, counters.SearchBytes / (double)ticks, count0, count1, count2);
    samples.Add(sample);
    Console.WriteLine($"{run},{sample.TickMs:F4},{sample.MobMs:F4},{sample.MobPercent:F2},"
        + $"{sample.SearchMs:F4},{sample.SearchRate:F2},{sample.Searches:F4},{sample.Bytes:F2},"
        + $"{sample.SearchBytes:F2},{count0},{count1},{count2},"
        + $"{100.0 * counters.Reached / Math.Max(1, counters.Searches):F2},{fingerprint}");
}

Console.WriteLine("metric,mean,sample_sd,min,max");
Summary("ms/tick", sample => sample.TickMs);
Summary("mob_phase_ms/tick", sample => sample.MobMs);
Summary("mob_phase_pct", sample => sample.MobPercent);
Summary("search_ms/tick", sample => sample.SearchMs);
Summary("searches/s", sample => sample.SearchRate);
Summary("searches/tick", sample => sample.Searches);
Summary("bytes/tick", sample => sample.Bytes);
Summary("search_bytes/tick", sample => sample.SearchBytes);
Summary("gc0/run", sample => sample.Gc0);
Summary("gc1/run", sample => sample.Gc1);
Summary("gc2/run", sample => sample.Gc2);

void Summary(string name, Func<Sample, double> select)
{
    var values = samples.Select(select).ToArray();
    var mean = values.Average();
    var variance = values.Sum(value => (value - mean) * (value - mean)) / Math.Max(1, values.Length - 1);
    Console.WriteLine($"{name},{mean:F4},{Math.Sqrt(variance):F4},{values.Min():F4},{values.Max():F4}");
}

internal sealed record Sample(
    double TickMs,
    double MobMs,
    double MobPercent,
    double SearchMs,
    double SearchRate,
    double Searches,
    double Bytes,
    double SearchBytes,
    int Gc0,
    int Gc1,
    int Gc2);
