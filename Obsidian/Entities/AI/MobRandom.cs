using Obsidian.API.World.Generator.RandomSources;
using System.Diagnostics;
using System.Threading;

namespace Obsidian.Entities.AI;

/// <summary>
/// Keeps existing Random call sites on vanilla Entity's LegacyRandomSource stream. Next() is Java's signed
/// nextInt and NextInt64() is signed nextLong. Long/byte/float/double/Gaussian operations share the existing
/// Java LCG under one per-instance lock, including their caches and compound draws.
/// </summary>
internal sealed class MobRandom(LegacyRandomSource source) : Random
{
    private static long uniqueSeed = 8682522807148012L;
    private LegacyRandomSource source = source;

    public MobRandom(long seed) : this(new LegacyRandomSource(seed)) { }

    public MobRandom() : this(CreateSeed()) { }

    private readonly Lock streamLock = new();

    internal void SetSeed(long seed)
    {
        lock (streamLock)
            source.SetSeed(seed);
    }

    /// <summary>Draws from another stream from now on, as the capture replays give a mob the scenario's.</summary>
    internal void UseSource(LegacyRandomSource replacement)
    {
        lock (streamLock)
            source = replacement;
    }

    /// <summary>Java's nextBoolean, one bit of the stream.</summary>
    internal bool NextBoolean()
    {
        lock (streamLock)
            return source.NextBoolean();
    }

    internal double NextGaussian()
    {
        lock (streamLock)
            return source.NextGaussian();
    }

    // The mob stream deliberately exposes Java's signed nextInt/nextLong. Production callers of NextInt64
    // use seeds; no production caller uses the parameterless Next(). Empty ranges follow System.Random (below).
    public override int Next()
    {
        lock (streamLock)
            return source.NextInt();
    }

    // An empty range returns its only value without drawing, as System.Random does; vanilla never asks for one (Java
    // throws), so this changes no vanilla draw and keeps callers written against System.Random working.
    public override int Next(int maxValue)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxValue);
        if (maxValue == 0)
            return 0;
        lock (streamLock)
            return source.NextInt(maxValue);
    }

    public override int Next(int minValue, int maxValue)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(minValue, maxValue);
        if (minValue == maxValue)
            return minValue;
        lock (streamLock)
            return source.NextInt(minValue, maxValue);
    }

    public override long NextInt64()
    {
        lock (streamLock)
            return source.NextLong();
    }

    public override long NextInt64(long maxValue)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxValue);
        if (maxValue == 0)
            return 0;
        lock (streamLock)
            return DrawLong(0, maxValue);
    }

    public override long NextInt64(long minValue, long maxValue)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(minValue, maxValue);
        if (minValue == maxValue)
            return minValue;
        lock (streamLock)
            return DrawLong(minValue, maxValue);
    }

    private long DrawLong(long minValue, long maxValue)
    {
        // Java RandomGenerator's bounded-long derivation over BitRandomSource.nextLong: the two signed
        // 32-bit LCG draws stay together, and rejection retries consume complete nextLong values.
        var value = source.NextLong();
        var range = unchecked(maxValue - minValue);
        var mask = unchecked(range - 1);
        if ((range & mask) == 0)
            return unchecked((value & mask) + minValue);
        if (range > 0)
        {
            var bits = value >>> 1;
            var offset = bits % range;
            while (unchecked(bits + mask - offset) < 0)
            {
                bits = source.NextLong() >>> 1;
                offset = bits % range;
            }
            return unchecked(offset + minValue);
        }
        while (value < minValue || value >= maxValue)
        {
            value = source.NextLong();
        }
        return value;
    }

    public override void NextBytes(byte[] buffer)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        NextBytes(buffer.AsSpan());
    }

    public override void NextBytes(Span<byte> buffer)
    {
        lock (streamLock)
        {
            var index = 0;
            while (index < buffer.Length)
            {
                // java.util.Random.nextBytes consumes one signed integer per four low-byte-first bytes,
                // including one complete integer for a partial final group.
                var value = source.NextInt();
                var end = index + Math.Min(4, buffer.Length - index);
                while (index < end)
                {
                    buffer[index++] = unchecked((byte)value);
                    value >>= 8;
                }
            }
        }
    }

    public override float NextSingle()
    {
        lock (streamLock)
            return source.NextFloat();
    }

    public override double NextDouble()
    {
        lock (streamLock)
            return source.NextDouble();
    }

    protected override double Sample() => NextDouble();

    private static long CreateSeed()
    {
        // RandomSupport.generateUniqueSeed's counter multiplier. The clock is process-local, not a world seed;
        // captures reseed after construction, just as they do on vanilla.
        long before;
        long after;
        do
        {
            before = Volatile.Read(ref uniqueSeed);
            after = unchecked(before * 1181783497276652981L);
        }
        while (Interlocked.CompareExchange(ref uniqueSeed, after, before) != before);

        return after ^ Stopwatch.GetTimestamp();
    }
}
