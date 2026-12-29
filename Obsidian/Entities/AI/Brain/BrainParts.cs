using Obsidian.API.AI;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.WorldData;

namespace Obsidian.Entities.AI.Brain;

/// <summary>
/// One of vanilla's activities, which a brain runs behaviours for, by name.
/// </summary>
internal sealed class BrainActivity
{
    public static readonly BrainActivity Core = new("core");

    public static readonly BrainActivity Idle = new("idle");

    public BrainActivity(string name)
    {
        this.Name = name;
        this.JavaHash = JavaStringHash(name);
    }

    public string Name { get; }

    // Vanilla's Activity.hashCode is its name's String.hashCode, which orders the activities of a priority in
    // Brain's HashMap.
    public int JavaHash { get; }

    public override string ToString() => this.Name;

    private static int JavaStringHash(string value)
    {
        var hash = 0;
        foreach (var character in value)
        {
            hash = unchecked(31 * hash + character);
        }
        return hash;
    }
}

/// <summary>
/// A sensor type's scan interval and memories, from <see cref="VanillaSensorTypes"/>.
/// </summary>
internal sealed record SensorTypeInfo(string Id, int Interval, string[] Memories);

/// <summary>
/// A memory a behaviour needs before it starts, like vanilla's MemoryStatus entry conditions.
/// </summary>
internal enum MemoryState
{
    Present,
    Absent,
    Registered,
}

/// <summary>
/// What a brain passes its sensors and behaviours each tick: the mob, its level and the level's game time.
/// </summary>
internal readonly record struct BrainContext(Mob Mob, AbstractLevel Level, long GameTime)
{
    public MobMemories Memories => this.Mob.MemoryStore;

    /// <summary>
    /// Draws <c>nextInt(bound)</c> from the level's random, vanilla's <c>Level.random</c> (Obsidian's
    /// <see cref="AbstractLevel.GrowthRandom"/>), which run durations come from.
    /// </summary>
    public int NextLevelInt(int bound)
    {
        var random = this.Level.GrowthRandom;
        lock (random)
            return random.NextInt(bound);
    }
}

/// <summary>
/// A sensor: scans every <see cref="Interval"/> ticks, starting after a random delay drawn from the mob's random
/// when the brain is built, as vanilla's Sensor.randomlyDelayStart does (Brain.java:85).
/// </summary>
internal abstract class BrainSensor(int interval)
{
    private long untilScan;

    public int Interval { get; } = interval;

    internal long TicksUntilScan => this.untilScan;

    /// <summary>
    /// The memories the brain registers for the sensor.
    /// </summary>
    public abstract IEnumerable<MemoryKey> Memories { get; }

    /// <summary>
    /// Draws the first scan's delay from the mob's random: one <c>nextInt(interval)</c>.
    /// </summary>
    public void DelayStart(Random mobRandom) => this.untilScan = mobRandom.Next(this.Interval);

    /// <summary>
    /// Counts down and scans when the count reaches zero, like vanilla's Sensor.tick.
    /// </summary>
    public void Tick(in BrainContext context)
    {
        this.untilScan--;
        if (this.untilScan > 0)
            return;

        this.untilScan = this.Interval;
        this.OnScanning(context);
        this.Scan(context);
    }

    /// <summary>
    /// Runs as a scan begins, before <see cref="Scan"/>.
    /// </summary>
    protected virtual void OnScanning(in BrainContext context)
    {
    }

    protected abstract void Scan(in BrainContext context);
}
