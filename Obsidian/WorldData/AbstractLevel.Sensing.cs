using System.Threading;

namespace Obsidian.WorldData;

public abstract partial class AbstractLevel
{
    private double sensorTargetingRange = 16;

    /// <summary>
    /// The range within which the level's mobs with a brain see and attack targets: the follow range of the mob whose
    /// sensor scanned last, 16 before the first scan. It's vanilla's static range in <c>Sensor</c>, kept per level
    /// because levels tick in parallel.
    /// </summary>
    internal double SensorTargetingRange
    {
        get => Volatile.Read(ref this.sensorTargetingRange);
        set => Volatile.Write(ref this.sensorTargetingRange, value);
    }
}
