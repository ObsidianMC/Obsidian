namespace Obsidian.API.AI;

/// <summary>
/// A sensor a brain mob's brain ticks: it scans every <see cref="Interval"/> ticks and fills its
/// <see cref="Memories"/>. A plugin adds one with <see cref="IMobBrain.AddSensor"/>.
/// </summary>
/// <remarks>
/// The brain ticks its sensors in the order they were added, the mob's own first, before it starts or ticks any
/// behaviour. A plugin's sensor scans on the brain's first tick after it's added and every
/// <see cref="Interval"/> ticks after that; unlike vanilla's, it draws no random first delay, so adding it doesn't
/// change the mob's random. <see cref="Scan"/> runs on the level's tick, under no lock of the server's.
/// </remarks>
public abstract class MobSensor
{
    /// <summary>
    /// Makes a sensor that scans every <paramref name="interval"/> ticks and fills <paramref name="memories"/>.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="interval"/> is less than 1.</exception>
    protected MobSensor(int interval, params MemoryKey[] memories)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(interval, 1);
        ArgumentNullException.ThrowIfNull(memories);
        this.Interval = interval;
        this.Memories = [.. memories];
    }

    /// <summary>
    /// Gets the number of ticks between scans.
    /// </summary>
    public int Interval { get; }

    /// <summary>
    /// Gets the memories the sensor fills. Adding the sensor registers them on the mob.
    /// </summary>
    public IReadOnlyList<MemoryKey> Memories { get; }

    /// <summary>
    /// Scans, setting or erasing the sensor's memories through <see cref="IMob.Memories"/>.
    /// </summary>
    public abstract void Scan();
}
