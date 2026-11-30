using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Threading;
using Obsidian.API;
using Obsidian.API.ChunkData;
using Obsidian.API.Registries;
using Obsidian.Entities;
using Obsidian.Entities.AI;
using Obsidian.Entities.Factories;
using Obsidian.Registries;
using Obsidian.Tests.Fakes;
using Obsidian.Tests.Utilities;
using Obsidian.WorldData;
using Obsidian.WorldData.Structures;
using Xunit;

namespace Obsidian.Tests;

public sealed class MobWanderingReplay
{
    [Fact]
    public void RandomSourceMatchesJavaCapturedDraws()
    {
        using var fixture = ReadFixture();
        FixtureCases.AssertAll(fixture.RootElement.GetProperty("random").EnumerateArray(),
            row => $"seed={row.GetProperty("seed").GetInt64()}", row =>
            {
                var random = new MobRandom(row.GetProperty("seed").GetInt64());
                FixtureCases.AssertAll(row.GetProperty("draws").EnumerateArray(),
                    draw => draw.GetProperty("method").GetString()!, draw => CheckDraw(random, draw));
            });
    }

    // Callers written against System.Random may ask for an empty range, which Java never draws for: Obsidian answers
    // as System.Random does, without consuming the mob's stream.
    [Fact]
    public void RandomEmptyRangesReturnTheirOnlyValueWithoutDrawing()
    {
        var random = new MobRandom(12345);
        var untouched = new MobRandom(12345);

        Assert.Equal(0, random.Next(0));
        Assert.Equal(5, random.Next(5, 5));
        Assert.Equal(0L, random.NextInt64(0));
        Assert.Equal(7L, random.NextInt64(7, 7));
        Assert.Throws<ArgumentOutOfRangeException>(() => random.Next(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => random.NextInt64(8, 7));

        Assert.Equal(untouched.NextInt64(), random.NextInt64());
    }

    private static void CheckDraw(MobRandom random, JsonElement draw)
    {
        var value = draw.GetProperty("value");
        var method = draw.GetProperty("method").GetString();
        switch (method)
        {
            case "int":
                Assert.Equal(value.GetInt32(), random.Next());
                break;
            case "bound16":
                Assert.Equal(value.GetInt32(), random.Next(16));
                break;
            case "bound21":
                Assert.Equal(value.GetInt32(), random.Next(21));
                break;
            case "rejection":
                Assert.Equal(value.GetInt32(), random.Next(1073741825));
                break;
            case "range":
                Assert.Equal(value.GetInt32(), random.Next(-7, 8));
                break;
            case "long":
                Assert.Equal(value.GetInt64(), random.NextInt64());
                break;
            case "longBound16":
                Assert.Equal(value.GetInt64(), random.NextInt64(16));
                break;
            case "longBound37":
                Assert.Equal(value.GetInt64(), random.NextInt64(37));
                break;
            case "longRejection":
                Assert.Equal(value.GetInt64(), random.NextInt64((1L << 62) + 1));
                break;
            case "longRange":
                Assert.Equal(value.GetInt64(), random.NextInt64(-100, 100));
                break;
            case "longOverflowRange":
                Assert.Equal(value.GetInt64(), random.NextInt64(long.MinValue, long.MaxValue));
                break;
            case "bytesArray":
            case "bytesSpan":
                var bytes = new byte[draw.GetProperty("length").GetInt32()];
                if (method == "bytesArray")
                {
                    random.NextBytes(bytes);
                }
                else
                {
                    random.NextBytes(bytes.AsSpan());
                }
                Assert.Equal(value.GetString(), Convert.ToHexString(bytes).ToLowerInvariant());
                break;
            case "float":
                Assert.Equal(value.GetSingle(), random.NextSingle());
                break;
            case "double":
                Assert.Equal(value.GetDouble(), random.NextDouble());
                break;
            case "gaussian":
                Assert.Equal(value.GetDouble(), random.NextGaussian(), tolerance: 1e-15);
                break;
            case "reseedGaussian":
                random.SetSeed(777);
                Assert.Equal(value.GetDouble(), random.NextGaussian(), tolerance: 1e-15);
                break;
            default:
                Assert.Fail($"Unknown captured draw {method}");
                break;
        }
    }

    [Fact]
    public void MobPanicDamageTagsMatchVanillaResolvedEntries()
    {
        using var fixture = ReadFixture();
        FixtureCases.AssertAll(fixture.RootElement.GetProperty("damageTags").EnumerateObject(),
            tag => tag.Name, tag =>
            {
                Assert.True(TagsRegistry.TryGet("damage_type", tag.Name, out var generated));
                var expected = tag.Value.EnumerateArray()
                    .Select(value => CodecRegistry.DamageType.All[value.GetString()!].Id).ToArray();

                Assert.Equal(expected.Order(), generated.Entries.Order());
            });
    }

    [Fact]
    public async Task StrollDecisionsMatchVanillaTargetsAndTicks()
    {
        using var fixture = ReadFixture();
        await using var context = TestServerFactory.CreateServer($"stroll-replay-{Guid.NewGuid():N}");
        AddChunks(context.World);

        FixtureCases.AssertAll(fixture.RootElement.GetProperty("stroll").EnumerateArray(), Name, input =>
        {
            Prepare(context.World, input);
            var mob = CreateMob(context, input);
            if (input.TryGetProperty("home", out var home))
            {
                mob.WanderHome = BlockPosition(home);
                mob.WanderHomeRadius = home[3].GetInt32();
            }
            if (Bool(input, "attackTarget"))
            {
                mob.AttackTarget = new Pig { Level = context.World };
            }
            if (input.TryGetProperty("controller", out var controller))
            {
                var rider = EntitySpawner.CreateMob(context.World, EntityKind(controller.GetString()!))!;
                Assert.True(rider.Ride(mob, force: true));
            }
            RandomStrollGoal goal;
            if (input.GetProperty("goal").GetString() == "turtle")
            {
                var turtle = Assert.IsType<Turtle>(mob);
                turtle.GoingHome = Bool(input, "goingHome");
                if (Bool(input, "hasEgg"))
                {
                    var property = typeof(Turtle).GetProperty(nameof(Turtle.HasEgg),
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                    property.SetValue(turtle, true);
                }
                goal = RandomStrollGoal.ForAnimal(turtle);
            }
            else if (input.GetProperty("goal").GetString() == "land")
            {
                var probability = input.TryGetProperty("probability", out var chance) ? chance.GetSingle() : 0.001f;
                goal = new WaterAvoidingRandomStrollGoal(mob, 1, probability);
            }
            else
            {
                var interval = input.GetProperty("interval").GetInt32();
                goal = interval == 120
                    ? Assert.IsAssignableFrom<RandomStrollGoal>(new AiBuilder(mob).Vanilla.RandomStroll(1))
                    : new RandomStrollGoal(mob, 1, interval);
            }
            var random = Assert.IsType<MobRandom>(mob.Random);
            random.SetSeed(input.GetProperty("mobSeed").GetInt64());

            var idle = input.GetProperty("noActionTime").GetInt32();
            FixtureCases.AssertAll(input.GetProperty("observations").EnumerateArray(),
                observation => $"tick={observation.GetProperty("tick").GetInt32()}", observation =>
                {
                    mob.NoActionTime = idle;
                    if (Bool(input, "incrementIdle"))
                    {
                        idle += 2;
                    }
                    if (observation.TryGetProperty("sampleLight", out var samples))
                    {
                        foreach (var sample in samples.EnumerateArray())
                        {
                            var point = BlockPosition(sample.GetProperty("position"));
                            var chunk = context.World.GetLoadedChunk(point.X >> 4, point.Z >> 4)!;
                            chunk.SetLightLevel(point.X, point.Y, point.Z, LightType.Sky,
                                sample.GetProperty("rawLight").GetInt32());
                        }
                    }
                    var eligible = goal.CanStart();
                    Assert.Equal(observation.GetProperty("canUse").GetBoolean(), eligible);
                    if (eligible)
                    {
                        Assert.Equal(Position(observation.GetProperty("target")), goal.Destination);
                    }
                });
            Assert.Equal(input.GetProperty("nextRandom").GetInt32(), random.Next());
            mob.EjectPassengers();
        });
    }

    [Fact]
    public async Task PanicDecisionsMatchVanillaDamageWindowAndWaterTargets()
    {
        using var fixture = ReadFixture();
        await using var context = TestServerFactory.CreateServer($"panic-replay-{Guid.NewGuid():N}");
        AddChunks(context.World);

        var cases = fixture.RootElement.GetProperty("panic").EnumerateArray();
        await FixtureCases.AssertAllAsync(cases, Name, async input =>
        {
            Prepare(context.World, input);
            // Distinct clocks also check that damage admission records game time.
            context.World.Time = 6000;
            context.World.LevelData.GameTime = 1000;
            var mob = CreateMob(context, input);
            mob.EntityId = Server.GetNextEntityId();
            Assert.True(context.World.TryAddEntity(mob));
            var damage = input.GetProperty("damage");
            if (damage.ValueKind != JsonValueKind.Null)
            {
                await mob.DamageCombatAsync(mob, 1, DamageKind(damage.GetString()!));
            }
            // Reversing and stopping the overworld clock must preserve the captured game-time damage window.
            context.World.Time = 0;
            context.World.LevelData.WorldClocks.States[WorldClocks.Overworld].Rate = 0;
            mob.FireTicks = Bool(input, "fire") ? 100 : 0;
            mob.Burning = Bool(input, "fire");
            var random = Assert.IsType<MobRandom>(mob.Random);
            random.SetSeed(input.GetProperty("mobSeed").GetInt64());
            var goal = Assert.IsType<PanicGoal>(new AiBuilder(mob).Vanilla.Panic(1.25f));

            FixtureCases.AssertAll(input.GetProperty("observations").EnumerateArray(),
                observation => $"tick={observation.GetProperty("tick").GetInt32()}", observation =>
                {
                    context.World.LevelData.GameTime = 1000 + observation.GetProperty("tick").GetInt32();
                    var eligible = goal.CanStart();
                    Assert.Equal(observation.GetProperty("canUse").GetBoolean(), eligible);
                    if (eligible)
                    {
                        Assert.Equal(Position(observation.GetProperty("target")), goal.Destination);
                    }
                });
            Assert.Equal(input.GetProperty("nextRandom").GetInt32(), random.Next());
            context.World.RemoveEntity(mob, transferring: false);
        });
    }

    [Fact]
    public async Task MobWalkTargetValuesMatchVanillaSpeciesAndLightProbes()
    {
        using var fixture = ReadFixture();
        await using var context = TestServerFactory.CreateServer($"walk-value-replay-{Guid.NewGuid():N}");
        AddChunks(context.World);

        FixtureCases.AssertAll(fixture.RootElement.GetProperty("weights").EnumerateArray(), Name, input =>
        {
            Prepare(context.World, input);
            var mob = CreateMob(context, input);
            if (mob is Turtle turtle)
            {
                turtle.GoingHome = Bool(input, "goingHome");
            }
            var sample = BlockPosition(input.GetProperty("sample"));
            var light = input.GetProperty("rawLight").GetInt32();
            var chunk = context.World.GetLoadedChunk(sample.X >> 4, sample.Z >> 4)!;
            chunk.SetLightLevel(sample.X, sample.Y, sample.Z, LightType.Sky, light);
            var expected = float.Parse(input.GetProperty("value").GetString()!, CultureInfo.InvariantCulture);

            Assert.Equal(expected, mob.GetWalkTargetValue(sample));
        });
    }

    [Fact]
    public async Task MobIdlenessMatchesVanillaMonsterAndRaiderIncrements()
    {
        using var fixture = ReadFixture();
        await using var context = TestServerFactory.CreateServer($"mob-idleness-replay-{Guid.NewGuid():N}");
        AddChunks(context.World);

        FixtureCases.AssertAll(fixture.RootElement.GetProperty("idleness").EnumerateArray(),
            row => row.GetProperty("mob").GetString()!, row =>
            {
                var type = EntityKind(row.GetProperty("mob").GetString()!);
                var mob = Assert.IsAssignableFrom<PathfinderMob>(EntitySpawner.CreateMob(context.World, type));
                mob.Position = new VectorD(0.25, 64, 0.75);
                mob.InitializeAi(false);
                mob.NoActionTime = 99;
                var eye = (Vector)mob.EyePosition.Floor();
                var chunk = context.World.GetLoadedChunk(eye.X >> 4, eye.Z >> 4)!;
                chunk.SetLightLevel(eye.X, eye.Y, eye.Z, LightType.Sky, row.GetProperty("eyeLight").GetInt32());

                mob.UpdateWanderIdleness();

                Assert.Equal(row.GetProperty("noActionTime").GetInt32(), mob.NoActionTime);
            });
    }

    [Fact]
    public async Task MobDespawnDecisionAndRandomTailMatchVanilla()
    {
        using var fixture = ReadFixture();
        await using var context = TestServerFactory.CreateServer($"mob-despawn-replay-{Guid.NewGuid():N}");
        AddChunks(context.World);

        FixtureCases.AssertAll(fixture.RootElement.GetProperty("despawn").EnumerateArray(), Name, input =>
        {
            var mob = CreateMob(context, input);
            mob.NoActionTime = input.GetProperty("noActionTime").GetInt32();
            mob.PersistenceRequired = Bool(input, "persistent");
            var random = Assert.IsType<MobRandom>(mob.Random);
            random.SetSeed(input.GetProperty("mobSeed").GetInt64());
            var distance = input.GetProperty("distance");
            var squared = distance.ValueKind == JsonValueKind.Null
                ? float.MaxValue : Math.Pow(distance.GetDouble(), 2);

            var discard = mob.ShouldDespawn(squared);

            Assert.Equal(input.GetProperty("discarded").GetBoolean(), discard);
            Assert.Equal(input.GetProperty("idleAfter").GetInt32(), mob.NoActionTime);
            Assert.Equal(input.GetProperty("nextRandom").GetInt32(), random.Next());
        });
    }

    [Fact]
    public void RandomCompoundDrawsRemainAtomicAcrossThreads()
    {
        var concurrent = new MobRandom(71239);
        var sequential = new MobRandom(71239);
        CheckConcurrentDraws(concurrent.NextInt64, sequential.NextInt64);
        CheckConcurrentDraws(concurrent.NextGaussian, sequential.NextGaussian);
        CheckConcurrentDraws(() => DrawBytes(concurrent), () => DrawBytes(sequential));
        Assert.Equal(sequential.Next(), concurrent.Next());
    }

    private static void CheckConcurrentDraws<T>(Func<T> concurrent, Func<T> sequential)
    {
        const int workers = 4;
        const int perWorker = 1024;
        var expected = Enumerable.Range(0, workers * perWorker).Select(_ => sequential()).ToArray();
        var actual = new T[expected.Length];
        Parallel.For(0, workers, worker =>
        {
            for (var index = 0; index < perWorker; index++)
            {
                actual[worker * perWorker + index] = concurrent();
                if (index % 16 == 0)
                {
                    Thread.Yield();
                }
            }
        });

        Assert.Equal(expected.Order(), actual.Order());
    }

    private static string DrawBytes(MobRandom random)
    {
        var bytes = new byte[65];
        random.NextBytes(bytes);
        return Convert.ToHexString(bytes);
    }

    private static void AddChunks(World world)
    {
        for (var x = -2; x <= 1; x++)
        {
            for (var z = -2; z <= 1; z++)
            {
                var chunk = new Chunk(x, z);
                chunk.SetChunkStatus(ChunkGenStage.full);
                world.LoadRegionByChunk(x, z).SetChunk(chunk);
            }
        }
        world.DayTime = 6000;
    }

    private static void Prepare(World world, JsonElement input)
    {
        var floorY = input.TryGetProperty("floorY", out var floor) ? floor.GetInt32() : 63;
        for (var x = -16; x <= 24; x++)
        {
            for (var z = -16; z <= 24; z++)
            {
                var chunk = world.GetLoadedChunk(x >> 4, z >> 4)!;
                for (var y = 56; y <= 80; y++)
                {
                    var solid = y >= 60 && y <= 73 && (y <= floorY || Bool(input, "solid") && y <= 67);
                    IBlock block = solid ? BlocksRegistry.GrassBlock : BlocksRegistry.Air;
                    if (Bool(input, "waterVolume"))
                    {
                        block = BlocksRegistry.Water;
                    }
                    chunk.SetBlock(x, y, z, block);
                    chunk.SetLightLevel(x, y, z, LightType.Sky, 15);
                }
            }
        }
        if (Bool(input, "inWater") || Bool(input, "inLava"))
        {
            var fluid = Bool(input, "inLava") ? BlocksRegistry.Lava : BlocksRegistry.Water;
            SetBlock(world, BlockPosition(input.GetProperty("position")), fluid);
        }
        if (!input.TryGetProperty("setup", out var setup))
            return;
        foreach (var row in setup.EnumerateArray())
        {
            var state = BlockStateParser.TryParse("minecraft:" + row.GetProperty("block").GetString());
            SetBlock(world, BlockPosition(row.GetProperty("pos")), Assert.IsAssignableFrom<IBlock>(state));
        }
    }

    private static PathfinderMob CreateMob(RealServerContext context, JsonElement input)
    {
        var type = EntityKind(input.GetProperty("mob").GetString()!);
        var mob = Assert.IsAssignableFrom<PathfinderMob>(EntitySpawner.CreateMob(context.World, type));
        mob.Position = Position(input.GetProperty("position"));
        mob.InitializeAi(false);
        return mob;
    }

    private static EntityType EntityKind(string name) => Enum.Parse<EntityType>(name.Replace("_", ""), true);

    private static CombatDamageKind DamageKind(string name) => name switch
    {
        "mob_attack" => CombatDamageKind.Melee,
        "freeze" => CombatDamageKind.Freezing,
        "fall" => CombatDamageKind.Fall,
        "campfire" => CombatDamageKind.Campfire,
        "sweet_berry_bush" => CombatDamageKind.SweetBerryBush,
        "cactus" => CombatDamageKind.Cactus,
        _ => throw new InvalidDataException($"Unknown captured damage {name}")
    };

    private static void SetBlock(World world, Vector position, IBlock block) =>
        world.GetLoadedChunk(position.X >> 4, position.Z >> 4)!.SetBlock(position, block);

    private static string Name(JsonElement input) => input.GetProperty("name").GetString()!;

    private static VectorD Position(JsonElement array) => new(array[0].GetDouble(), array[1].GetDouble(),
        array[2].GetDouble());

    private static Vector BlockPosition(JsonElement array) => (Vector)Position(array).Floor();

    private static bool Bool(JsonElement input, string property) =>
        input.TryGetProperty(property, out var value) && value.GetBoolean();

    private static JsonDocument ReadFixture()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null;
            directory = directory.Parent)
        {
            var fixture = Path.Join(directory.FullName, "Obsidian.Tests", "Assets", "mob_wandering.json");
            if (File.Exists(fixture))
                return JsonDocument.Parse(File.ReadAllText(fixture));
        }
        throw new FileNotFoundException("Cannot find captured mob_wandering.json within this checkout.");
    }
}
