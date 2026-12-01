using Obsidian.API;
using Obsidian.API.AI;
using Obsidian.API.ChunkData;
using Obsidian.Entities;
using Obsidian.Entities.AI;
using Obsidian.Tests.Fakes;
using Obsidian.WorldData;
using System.Diagnostics;

namespace Obsidian.MobAiBench;

/// <summary>
/// What a scenario's mobs run: <see cref="Goals"/>, land, air and water mobs on benchmark route goals; or
/// <see cref="Tadpoles"/>, tadpoles on their own brains and fish goals, as the server configures them.
/// </summary>
internal enum Workload
{
    Goals,
    Tadpoles,
}

internal sealed class Scenario : IDisposable
{
    public const int MobCount = 448;
    private readonly string folder = Path.Join(Path.GetTempPath(), $"obsidian-mob-bench-{Guid.NewGuid():N}");
    private readonly IDisposable ticket;
    private readonly Dictionary<Type, (double Ms, int Count)> entityTimes;
    private readonly List<PathfinderMob> mobs = [];
    private readonly TickContext context = new();
    private readonly Func<Task> tickWorld;
    public World World { get; }
    public Counters Counters { get; } = new();

    public Scenario(Workload workload = Workload.Goals)
    {
        World = TestWorldFactory.Create("mob-bench", folder: folder);
        tickWorld = World.DoWorldTickAsync;
        BenchAccess.DisableSaves(World);
        World.LevelData.GameRules["random_tick_speed"] = "0";
        World.LevelData.GameRules["spawn_mobs"] = "false";
        World.LevelData.GameRules["advance_weather"] = "false";
        World.LevelData.Difficulty = Difficulty.Normal;
        BuildTerrain();
        ticket = World.AddChunkTicket(0, 0, radius: 4);
        entityTimes = BenchAccess.Times(World);
        if (workload == Workload.Tadpoles)
        {
            // The level's random, which brain behaviours draw their run times from, seeded so that runs replay.
            BenchAccess.SeedLevel(World, 67890L);
            CreateTadpoles();
        }
        else
        {
            CreateMobs();
        }
    }

    private static int Surface(int x, int z) => 63 + ((x + 80) / 12 + (z + 80) / 16) % 3;

    private void BuildTerrain()
    {
        var stone = BenchAccess.Block("minecraft:stone");
        var water = BenchAccess.Block("minecraft:water");
        var fence = BenchAccess.Block("minecraft:oak_fence");
        var slab = BenchAccess.Block("minecraft:stone_slab");
        for (var cx = -5; cx <= 5; cx++)
        {
            for (var cz = -5; cz <= 5; cz++)
            {
                var chunk = new Chunk(cx, cz);
                for (var dx = 0; dx < 16; dx++)
                {
                    for (var dz = 0; dz < 16; dz++)
                    {
                        var x = cx * 16 + dx;
                        var z = cz * 16 + dz;
                        var pool = x is >= 40 and <= 63 && z is >= -32 and <= 31;
                        var surface = pool ? 61 : Surface(x, z);
                        for (var y = 60; y <= surface; y++)
                            chunk.SetBlock(x, y, z, stone);

                        if (pool)
                        {
                            for (var y = 62; y <= 68; y++)
                                chunk.SetBlock(x, y, z, water);
                        }
                        else if (x % 17 == 0 && z % 11 is >= 2 and <= 6)
                        {
                            chunk.SetBlock(x, surface + 1, z, fence);
                        }
                        else if (x % 13 == 0 && z % 9 == 0)
                        {
                            chunk.SetBlock(x, surface + 1, z, slab);
                        }
                    }
                }

                chunk.SetChunkStatus(ChunkGenStage.full);
                World.LoadRegionByChunk(cx, cz).SetChunk(chunk);
                Complete(World.GetChunkAsync(cx, cz, scheduleGeneration: false));
            }
        }
    }

    private void CreateMobs()
    {
        for (var index = 0; index < MobCount; index++)
        {
            PathfinderMob mob;
            VectorD position;
            if (index < 384)
            {
                mob = (index % 3) switch
                {
                    0 => new Pig { Level = World },
                    1 => new Cow { Level = World },
                    _ => new Sheep { Level = World }
                };
                var x = -48 + index % 24 * 3;
                var z = -30 + index / 24 * 4;
                position = new VectorD(x + 0.5, Surface(x, z) + 1, z + 0.5);
            }
            else if (index < 416)
            {
                mob = new Parrot { Level = World };
                position = new VectorD(-36 + index % 8 * 8 + 0.5, 74, -24 + index % 4 * 16 + 0.5);
            }
            else
            {
                mob = new Cod { Level = World };
                position = new VectorD(44 + index % 4 * 4 + 0.5, 65, -24 + index % 8 * 6 + 0.5);
            }

            BenchAccess.SetEntityId(mob, index + 1);
            BenchAccess.SetUuid(mob, new Guid(index + 1, 0, 0, new byte[8]));
            mob.Level = World;
            mob.Position = position;
            mob.MovementFlags = MovementFlags.OnGround;
            mob.PersistenceRequired = true;
            BenchAccess.Seed(mob, 12345L + index);
            BenchAccess.InitializeAi(mob, false);
            var goals = ((IMob)mob).Goals;
            ((GoalSelector)goals).Clear();
            mob.TargetGoals.Clear();
            goals.Add(0, "benchmark:route", new RouteGoal(mob, index, position, mobs, Counters));
            goals.Add(1, "benchmark:look", new RandomLookAroundGoal(mob));
            if (!World.TryAddEntity(mob))
                throw new InvalidOperationException($"Could not add mob {index}.");
            mobs.Add(mob);
        }
    }

    // Tadpoles across the pool, 8 to a row along x and 3 blocks apart, at five depths, each a few blocks from dozens of
    // others, so their nearest-living sensors see full lists. They keep the goals and brain the server gives them.
    private void CreateTadpoles()
    {
        for (var index = 0; index < MobCount; index++)
        {
            var tadpole = new Tadpole { Level = World };
            var x = 41 + index % 8 * 3;
            var z = -31 + index / 8;
            var y = 63 + index % 5;
            var position = new VectorD(x + 0.5, y, z + 0.5);
            Place(tadpole, index, position);
        }
    }

    // Puts the mob in the world with a fixed identity and random, and starts its AI as spawning would.
    private void Place(PathfinderMob mob, int index, VectorD position)
    {
        BenchAccess.SetEntityId(mob, index + 1);
        BenchAccess.SetUuid(mob, new Guid(index + 1, 0, 0, new byte[8]));
        mob.Level = World;
        mob.Position = position;
        mob.PersistenceRequired = true;
        BenchAccess.Seed(mob, 12345L + index);
        BenchAccess.InitializeAi(mob, false);
        if (!World.TryAddEntity(mob))
            throw new InvalidOperationException($"Could not add mob {index}.");
        mobs.Add(mob);
    }

    public double Tick()
    {
        context.Run(tickWorld);
        var milliseconds = 0.0;
        var count = 0;
        foreach (var times in entityTimes.Values)
        {
            milliseconds += times.Ms;
            count += times.Count;
        }

        if (count != MobCount || mobs.Any(mob => !mob.Alive))
            throw new InvalidOperationException($"Expected {MobCount} live mob ticks, got {count}.");
        return milliseconds;
    }

    public string Fingerprint()
    {
        // Stable across processes and runtimes: never use randomized GetHashCode for replay validation.
        var hash = 14695981039346656037UL;
        foreach (var mob in mobs)
        {
            Mix(BitConverter.DoubleToUInt64Bits(mob.Position.X));
            Mix(BitConverter.DoubleToUInt64Bits(mob.Position.Y));
            Mix(BitConverter.DoubleToUInt64Bits(mob.Position.Z));
            Mix(BitConverter.DoubleToUInt64Bits(mob.Motion.X));
            Mix(BitConverter.DoubleToUInt64Bits(mob.Motion.Y));
            Mix(BitConverter.DoubleToUInt64Bits(mob.Motion.Z));
        }

        return hash.ToString("x16");

        void Mix(ulong value) => hash = unchecked((hash ^ value) * 1099511628211UL);
    }

    public void Dispose()
    {
        ticket.Dispose();
        World.DisposeAsync().AsTask().GetAwaiter().GetResult();
        context.Dispose();
        // Only the unique temporary directory created by this scenario is removed.
        if (Directory.Exists(folder))
            Directory.Delete(folder, recursive: true);
    }

    private static void Complete<T>(ValueTask<T> task)
    {
        if (!task.IsCompleted)
            throw new InvalidOperationException("Benchmark chunk loading unexpectedly yielded.");
        task.GetAwaiter().GetResult();
    }
}

internal sealed class Counters
{
    public long Searches;
    public long SearchTimestampTicks;
    public long SearchBytes;
    public long Reached;

    public void Clear()
    {
        Searches = 0;
        SearchTimestampTicks = 0;
        SearchBytes = 0;
        Reached = 0;
    }
}

// Controlled load generator, not a replacement implementation of a vanilla goal. Every accepted request first
// discards its path, so it causes one real search. No legacy automatic following or block changes add hidden searches.
internal sealed class RouteGoal(
    PathfinderMob mob,
    int index,
    VectorD home,
    List<PathfinderMob> mobs,
    Counters counters) : Goal
{
    private readonly Random random = new(54321 + index);
    private int tick;
    public override GoalControls Controls => GoalControls.Move;
    public override bool TickEveryTick => true;
    public override bool CanStart() => true;
    public override bool CanContinue() => true;

    public override ValueTask TickAsync()
    {
        if ((tick++ + index) % 20 != 0)
            return default;

        var navigator = (Navigator)mob.Navigation;
        mob.Navigation.Stop();
        if (!BenchAccess.CanUpdatePath(navigator))
            return default;

        var target = home;
        if (index < 384 && index % 3 == 1)
        {
            target = mobs[index - 1].Position;
        }
        else if (index % 3 == 2)
        {
            var side = tick / 20 % 4;
            target += new VectorD(side < 2 ? 7 : -7, 0, side % 2 == 0 ? 7 : -7);
        }
        else
        {
            target += new VectorD(random.Next(-8, 9), 0, random.Next(-8, 9));
        }

        if (index >= 416)
            target = new VectorD(Math.Clamp(target.X, 42.5, 61.5), 65, Math.Clamp(target.Z, -29.5, 28.5));

        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var started = Stopwatch.GetTimestamp();
        var moving = mob.Navigation.MoveTo(target);
        counters.SearchTimestampTicks += Stopwatch.GetTimestamp() - started;
        counters.SearchBytes += GC.GetAllocatedBytesForCurrentThread() - allocated;
        counters.Searches++;
        if (moving && navigator.ReachedTarget)
            counters.Reached++;
        return default;
    }
}
