using Obsidian.API.World.Generator.RandomSources;
using System.Diagnostics;
using System.Threading;

namespace Obsidian.Entities.AI;

/// <summary>
/// Keeps existing Random call sites on vanilla Entity's LegacyRandomSource stream. Next() is Java's signed
/// nextInt; NextSingle, NextDouble and NextGaussian use the existing Java LCG and Gaussian cache.
/// </summary>
internal sealed class MobRandom(long seed) : Random
{
    private static long uniqueSeed = 8682522807148012L;
    private readonly LegacyRandomSource source = new(seed);

    public MobRandom() : this(CreateSeed()) { }

    internal void SetSeed(long seed) => this.source.SetSeed(seed);

    internal double NextGaussian() => this.source.NextGaussian();

    public override int Next() => this.source.NextInt();

    public override int Next(int maxValue) => this.source.NextInt(maxValue);

    public override int Next(int minValue, int maxValue) => this.source.NextInt(minValue, maxValue);

    public override float NextSingle() => this.source.NextFloat();

    public override double NextDouble() => this.source.NextDouble();

    protected override double Sample() => this.NextDouble();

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
