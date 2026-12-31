using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Threading;
using Obsidian.API;
using Obsidian.API.AI;
using Obsidian.API.ChunkData;
using Obsidian.API.Inventory;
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

        var cases = fixture.RootElement.GetProperty("stroll").EnumerateArray();
        await FixtureCases.AssertAllAsync(cases, Name, async input =>
        {
            Prepare(context.World, input);
            var mob = CreateMob(context, input);
            SetHome(mob, input);
            if (Bool(input, "attackTarget"))
            {
                mob.AttackTarget = new Pig { Level = context.World };
            }

            if (input.TryGetProperty("controller", out var controller))
            {
                var rider = EntitySpawner.CreateMob(context.World, EntityKind(controller.GetString()!))!;
                Assert.True(rider.Ride(mob, force: true));
            }

            var knot = Leash(context.World, mob, input);
            var hurt = input.TryGetProperty("hurtBeforeSeed", out var damage);
            // The world is shared by every case, so what this one adds goes even when an assertion fails.
            try
            {
                await CheckStrollAsync(context, mob, input, hurt, damage);
            }
            finally
            {
                mob.EjectPassengers();
                if (knot is not null)
                {
                    context.World.RemoveEntity(knot, transferring: false);
                }

                if (hurt)
                {
                    context.World.RemoveEntity(mob, transferring: false);
                }
            }
        });
    }

    // One stroll case's goal against its captured observations, after its mob, home, rider and lead are set up.
    private static async Task CheckStrollAsync(
        RealServerContext context,
        PathfinderMob mob,
        JsonElement input,
        bool hurt,
        JsonElement damage)
    {
        if (input.TryGetProperty("leash", out _))
        {
            AssertHome(input.GetProperty("leashHome"), mob);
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
        else if (input.GetProperty("goal").GetString() == "guardian")
        {
            // The guardian's own registered stroll, which its hurt and attack-stop paths trigger.
            goal = Assert.IsType<Guardian>(mob).StrollGoal!;
        }
        else if (input.GetProperty("goal").GetString() == "fish_swim")
        {
            goal = new FishSwimGoal(Assert.IsAssignableFrom<Fish>(mob));
        }
        else
        {
            var interval = input.GetProperty("interval").GetInt32();
            goal = interval == 120
                ? Assert.IsAssignableFrom<RandomStrollGoal>(new AiBuilder(mob).Vanilla.RandomStroll(1))
                : new RandomStrollGoal(mob, 1, interval);
        }

        if (hurt)
        {
            // Hurt first, as the capture does, so the hurt's own draws come before the pinned seed.
            mob.EntityId = Server.GetNextEntityId();
            Assert.True(context.World.TryAddEntity(mob));
            await mob.DamageCombatAsync(mob, 1, DamageKind(damage.GetString()!));
        }

        var random = Assert.IsType<MobRandom>(mob.Random);
        random.SetSeed(input.GetProperty("mobSeed").GetInt64());
        var triggers = input.TryGetProperty("triggerAt", out var triggerAt)
            ? triggerAt.EnumerateArray().Select(index => index.GetInt32()).ToHashSet()
            : [];

        var idle = input.GetProperty("noActionTime").GetInt32();
        FixtureCases.AssertAll(input.GetProperty("observations").EnumerateArray(),
            observation => $"tick={observation.GetProperty("tick").GetInt32()}", observation =>
            {
                mob.NoActionTime = idle;
                if (Bool(input, "incrementIdle"))
                {
                    idle += 2;
                }

                if (triggers.Contains(observation.GetProperty("tick").GetInt32() / 2))
                {
                    goal.Trigger();
                }

                ApplyLight(context.World, observation, "sampleLight");
                var eligible = goal.CanStart();
                Assert.Equal(observation.GetProperty("canUse").GetBoolean(), eligible);
                if (eligible)
                {
                    Assert.Equal(Position(observation.GetProperty("target")), goal.Destination);
                }
            });
        Assert.Equal(input.GetProperty("nextRandom").GetInt32(), random.Next());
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

            // The world is shared by every case, so the mob and its rider go even when an assertion fails.
            try
            {
                await CheckPanicAsync(context, mob, input);
            }
            finally
            {
                mob.EjectPassengers();
                context.World.RemoveEntity(mob, transferring: false);
            }
        });
    }

    // One panic case's goal against its captured observations, after its mob is in the world.
    private static async Task CheckPanicAsync(RealServerContext context, PathfinderMob mob, JsonElement input)
    {
        if (Bool(input, "baby"))
        {
            Assert.IsAssignableFrom<AgeableMob>(mob).IsBaby = true;
        }

        if (input.TryGetProperty("controller", out var controller))
        {
            var rider = EntitySpawner.CreateMob(context.World, EntityKind(controller.GetString()!))!;
            Assert.True(rider.Ride(mob, force: true));
        }

        var damage = input.GetProperty("damage");
        if (damage.ValueKind != JsonValueKind.Null)
        {
            var attacker = input.TryGetProperty("attacker", out var by) ? SourceEntity(context, by) : mob;
            var direct = input.TryGetProperty("direct", out var through) ? SourceEntity(context, through) : null;
            await mob.DamageCombatAsync(attacker, 1, DamageKind(damage.GetString()!), directSource: direct);
        }

        // Reversing and stopping the overworld clock must preserve the captured game-time damage window.
        context.World.Time = 0;
        context.World.LevelData.WorldClocks.States[WorldClocks.Overworld].Rate = 0;

        mob.FireTicks = Bool(input, "fire") ? 100 : 0;
        mob.Burning = Bool(input, "fire");
        var random = Assert.IsType<MobRandom>(mob.Random);
        random.SetSeed(input.GetProperty("mobSeed").GetInt64());

        PanicGoal goal;
        if (Bool(input, "registered"))
        {
            // The species' own registered panic goal, at its captured priority and speed.
            var entry = RegisteredGoal(mob, "minecraft:panic");
            goal = Assert.IsType<PanicGoal>(entry.Goal);
            Assert.Equal(input.GetProperty("priority").GetInt32(), entry.Priority);
            Assert.Equal(input.GetProperty("speed").GetDouble(), goal.PanicSpeed);
        }
        else if (input.TryGetProperty("tag", out var tag))
        {
            goal = Assert.IsType<PanicGoal>(new AiBuilder(mob).Vanilla.Panic(1.25f, tag.GetString()!));
        }
        else
        {
            goal = Assert.IsType<PanicGoal>(new AiBuilder(mob).Vanilla.Panic(1.25f));
        }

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
    }

    [Fact]
    public async Task AvoidDecisionsMatchVanillaThreatsAndPaths()
    {
        using var fixture = ReadFixture();
        await using var context = TestServerFactory.CreateServer($"avoid-replay-{Guid.NewGuid():N}");
        AddChunks(context.World);

        FixtureCases.AssertAll(fixture.RootElement.GetProperty("avoid").EnumerateArray(), Name, input =>
        {
            Prepare(context.World, input);
            var mob = CreateMob(context, input);
            // Ground navigation only finds paths for a mob on the ground, which the capture sets too.
            mob.MovementFlags |= MovementFlags.OnGround;
            SetHome(mob, input);
            var threatType = EntityKind(input.GetProperty("threat").GetString()!);
            var threat = EntitySpawner.CreateMob(context.World, threatType)!;
            threat.Position = Position(input.GetProperty("threatPosition"));
            threat.EntityId = Server.GetNextEntityId();
            Assert.True(context.World.TryAddEntity(threat));

            // The world is shared by every case, so a threat left behind would be a later case's threat too.
            try
            {
                CheckAvoid(mob, input);
            }
            finally
            {
                context.World.RemoveEntity(threat, transferring: false);
            }
        });
    }

    // One avoid case's goal against its captured observations, with its threat in the world.
    private static void CheckAvoid(PathfinderMob mob, JsonElement input)
    {
        // The species' own registered avoid goal for the captured class: its first is the bare id.
        var avoided = input.GetProperty("avoid").GetString()!;
        var id = (input.GetProperty("mob").GetString(), avoided) switch
        {
            ("creeper", "ocelot") or ("wandering_trader", "zombie") => "minecraft:avoid_entity",
            _ => "minecraft:avoid_entity_" + avoided
        };

        var goal = Assert.IsType<AvoidEntityGoal>(RegisteredGoal(mob, id).Goal);
        var random = Assert.IsType<MobRandom>(mob.Random);
        random.SetSeed(input.GetProperty("mobSeed").GetInt64());

        FixtureCases.AssertAll(
            input.GetProperty("observations").EnumerateArray().Select((value, index) => (value, index)),
            call => $"call={call.index}",
            call =>
            {
                var observation = call.value;
                var eligible = goal.CanStart();

                Assert.Equal(observation.GetProperty("canUse").GetBoolean(), eligible);
                if (eligible)
                {
                    Assert.Equal(BlockPosition(observation.GetProperty("target")),
                        (Vector)goal.Destination.Floor());
                }
            });

        Assert.Equal(input.GetProperty("nextRandom").GetInt32(), random.Next());
    }

    [Fact]
    public async Task RandomPositionsAwayAndTowardsMatchVanillaSampler()
    {
        using var fixture = ReadFixture();
        await using var context = TestServerFactory.CreateServer($"sampler-replay-{Guid.NewGuid():N}");
        AddChunks(context.World);

        FixtureCases.AssertAll(fixture.RootElement.GetProperty("sampler").EnumerateArray(), Name, input =>
        {
            Prepare(context.World, input);
            var mob = CreateMob(context, input);
            SetHome(mob, input);
            var random = Assert.IsType<MobRandom>(mob.Random);
            random.SetSeed(input.GetProperty("mobSeed").GetInt64());
            var horizontal = input.GetProperty("horizontal").GetInt32();
            var vertical = input.GetProperty("vertical").GetInt32();
            var away = input.GetProperty("method").GetString() == "away";

            FixtureCases.AssertAll(
                input.GetProperty("observations").EnumerateArray().Select((value, index) => (value, index)),
                call => $"call={call.index}",
                call =>
                {
                    var observation = call.value;
                    var result = away
                        ? RandomPosition.FindAway(mob, horizontal, vertical, Position(input.GetProperty("from")))
                        : RandomPosition.FindTowards(mob, horizontal, vertical, Position(input.GetProperty("to")),
                            input.GetProperty("radians").GetDouble());
                    VectorD? expected = observation.ValueKind == JsonValueKind.Null ? null : Position(observation);

                    Assert.Equal(expected, result);
                });
            Assert.Equal(input.GetProperty("nextRandom").GetInt32(), random.Next());
        });
    }

    [Fact]
    public async Task TurtleGoHomeAndTravelMatchVanillaGoals()
    {
        using var fixture = ReadFixture();
        await using var context = TestServerFactory.CreateServer($"turtle-goal-replay-{Guid.NewGuid():N}");
        // The travel goal refuses a leg whose chunks within 34 blocks aren't loaded, as the capture loads them.
        AddChunks(context.World, -4, 3);

        var cases = fixture.RootElement.GetProperty("turtleGoals").EnumerateArray();
        await FixtureCases.AssertAllAsync(cases, Name, async input =>
        {
            Prepare(context.World, input);
            var turtle = Assert.IsType<Turtle>(CreateMob(context, input));
            if (input.TryGetProperty("home", out var home))
            {
                turtle.SetHome(BlockPosition(home));
            }

            turtle.IsBaby = Bool(input, "baby");
            turtle.HasEgg = Bool(input, "hasEgg");
            turtle.GoingHome = Bool(input, "goingHome");
            var goHome = input.GetProperty("goal").GetString() == "go_home";
            NavigationGoal goal = goHome ? new TurtleGoHomeGoal(turtle) : new TurtleTravelGoal(turtle);
            // The controls it claims decide which goals it runs alongside: vanilla's claim none.
            Assert.Equal(Controls(input.GetProperty("flags")), goal.Controls);
            var random = Assert.IsType<MobRandom>(turtle.Random);
            random.SetSeed(input.GetProperty("mobSeed").GetInt64());

            var started = false;
            FixtureCases.AssertAll(
                input.GetProperty("observations").EnumerateArray().Select((value, index) => (value, index)),
                call => $"call={call.index}",
                call =>
                {
                    var observation = call.value;
                    started = goal.CanStart();
                    Assert.Equal(observation.GetProperty("canUse").GetBoolean(), started);
                });

            if (started)
            {
                await goal.StartAsync();
                Assert.Equal(input.GetProperty("goingHomeAfterStart").GetBoolean(), turtle.GoingHome);
                Assert.Equal(OptionalBlock(input.GetProperty("travelPosAfterStart")), turtle.TravelPosition);
                ApplyLight(context.World, input, "tickLight");

                await goal.TickAsync();

                // The capture reads the navigator's stored target, which only a path the search found sets.
                var stuck = goHome ? ((TurtleGoHomeGoal)goal).Stuck : ((TurtleTravelGoal)goal).Stuck;
                Assert.Equal(OptionalBlock(input.GetProperty("moveTarget")), turtle.NavigationBackend.TargetCell);
                Assert.Equal(input.GetProperty("stuck").GetBoolean(), stuck);
                Assert.Equal(input.GetProperty("canContinue").GetBoolean(), goal.CanContinue());
            }

            Assert.Equal(input.GetProperty("nextRandom").GetInt32(), random.Next());
            turtle.NavigationBackend.Stop();
        });
    }

    [Fact]
    public async Task HappyGhastFloatAroundMatchesVanillaHomeAndStillTimeout()
    {
        using var fixture = ReadFixture();
        await using var context = TestServerFactory.CreateServer($"happy-ghast-replay-{Guid.NewGuid():N}");
        AddChunks(context.World);

        var cases = fixture.RootElement.GetProperty("happyGhast").EnumerateArray();
        await FixtureCases.AssertAllAsync(cases, Name, async input =>
        {
            Prepare(context.World, input);
            var ghast = Assert.IsType<HappyGhast>(CreateMob(context, input));
            var mode = input.TryGetProperty("mode", out var kind) ? kind.GetString() : "float";
            if (mode == "moveToSelf")
            {
                CheckMoveToSelf(ghast, input);
                return;
            }

            if (mode == "tempt")
            {
                CheckTempt(context, ghast, input);
                return;
            }

            if (Bool(input, "restrict"))
            {
                ghast.CheckRestriction();
            }

            AssertHome(input.GetProperty("home"), ghast);
            var still = Bool(input, "still");
            if (still)
            {
                ghast.SetStillTimeout(10);
            }

            var goal = Assert.IsAssignableFrom<Goal>(RegisteredGoal(ghast, "minecraft:random_float_around").Goal);
            var control = Assert.IsType<HappyGhastMoveControl>(ghast.MoveControl);
            var random = Assert.IsType<MobRandom>(ghast.Random);
            random.SetSeed(input.GetProperty("mobSeed").GetInt64());

            await FixtureCases.AssertAllAsync(
                input.GetProperty("observations").EnumerateArray().Select((value, index) => (value, index)),
                call => $"call={call.index}",
                async call =>
                {
                    var observation = call.value;
                    var eligible = goal.CanStart();
                    Assert.Equal(observation.GetProperty("canUse").GetBoolean(), eligible);
                    if (eligible)
                    {
                        await goal.StartAsync();
                        Assert.Equal(Position(observation.GetProperty("wanted")), control.Wanted);
                    }

                    if (still)
                    {
                        control.Tick();
                        Assert.Equal(observation.GetProperty("hasWantedAfterMoveTick").GetBoolean(),
                            control.Wanted is not null);
                        Assert.Equal(Position(observation.GetProperty("motionAfterMoveTick")), ghast.Motion);
                    }
                });
            Assert.Equal(input.GetProperty("nextRandom").GetInt32(), random.Next());
        });
    }

    // The move control wanting the ghast's own position: the zero travel normalizes to no push, never NaN.
    private static void CheckMoveToSelf(HappyGhast ghast, JsonElement input)
    {
        var control = Assert.IsType<HappyGhastMoveControl>(ghast.MoveControl);
        var random = Assert.IsType<MobRandom>(ghast.Random);
        random.SetSeed(input.GetProperty("mobSeed").GetInt64());

        control.MoveTo(ghast.Position, 1);
        control.Tick();

        Assert.Equal(input.GetProperty("hasWantedAfterMoveTick").GetBoolean(), control.Wanted is not null);
        Assert.Equal(Position(input.GetProperty("motionAfterMoveTick")), ghast.Motion);
        Assert.Equal(input.GetProperty("nextRandom").GetInt32(), random.Next());
    }

    // The adult's registered tempt goal against one player, holding the captured item and maybe sneaking, with the
    // captured tempt range when the case sets one.
    private static void CheckTempt(RealServerContext context, HappyGhast ghast, JsonElement input)
    {
        if (input.TryGetProperty("temptRange", out var temptRange))
        {
            var range = temptRange.GetSingle();
            Assert.True(ghast.TryUpdateAttribute("minecraft:tempt_range", range)
                || ghast.TryAddAttribute("minecraft:tempt_range", range));
        }

        var player = TestServerFactory.CreateConnectedPlayer(context.Server, context.World, "tempting",
            Position(input.GetProperty("player")));
        if (input.TryGetProperty("item", out var item))
        {
            var held = ItemsRegistry.Get("minecraft:" + item.GetString());
            player.Inventory.SetItem(player.CurrentHeldItemSlot, new ItemStack(held));
        }

        player.Sneaking = Bool(input, "sneaking");
        Assert.True(context.World.TryAddPlayer(player));
        try
        {
            var goal = RegisteredGoal(ghast, "minecraft:tempt").Goal;
            var random = Assert.IsType<MobRandom>(ghast.Random);
            random.SetSeed(input.GetProperty("mobSeed").GetInt64());

            FixtureCases.AssertAll(
                input.GetProperty("observations").EnumerateArray().Select((value, index) => (value, index)),
                call => $"call={call.index}",
                call => Assert.Equal(call.value.GetProperty("canUse").GetBoolean(), goal.CanStart()));
            Assert.Equal(input.GetProperty("nextRandom").GetInt32(), random.Next());
        }
        finally
        {
            context.World.TryRemovePlayer(player);
        }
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

            // The capture sets the hoglin's remembered repellent itself: no sensor has run.
            if (input.TryGetProperty("repellent", out var repellent))
            {
                mob.MemoryStore.Set(VanillaMemories.NearestRepellent, BlockPosition(repellent));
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

    private static void AddChunks(World world, int from = -2, int to = 1)
    {
        for (var x = from; x <= to; x++)
        {
            for (var z = from; z <= to; z++)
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

                    // A water layer up to waterBelow, over and under the floor, with air above it.
                    if (input.TryGetProperty("waterBelow", out var water) && block == BlocksRegistry.Air
                        && y <= water.GetInt32())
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

    private static void SetHome(PathfinderMob mob, JsonElement input)
    {
        if (input.TryGetProperty("home", out var home) && home.ValueKind != JsonValueKind.Null)
        {
            mob.SetHomeTo(BlockPosition(home), home[3].GetInt32());
        }
    }

    private static void AssertHome(JsonElement expected, Mob mob)
    {
        Assert.Equal(expected.ValueKind != JsonValueKind.Null, mob.HasHome);
        if (mob.HasHome)
        {
            Assert.Equal(BlockPosition(expected), mob.HomePosition);
            Assert.Equal(expected[3].GetInt32(), mob.HomeRadius);
        }
    }

    // Ties the mob to a knot on the captured fence and runs one leash tick, which homes the mob on the knot; with
    // leashRemoved the lead comes off again, which clears the home. Null when the case has no leash.
    private static LeashKnot Leash(World world, PathfinderMob mob, JsonElement input)
    {
        if (!input.TryGetProperty("leash", out var fence))
            return null;

        var knot = Assert.IsType<LeashKnot>(LeashKnot.GetOrCreate(world, BlockPosition(fence)));
        mob.LeashTo(knot);
        mob.TickLeash();
        if (Bool(input, "leashRemoved"))
        {
            mob.DropLeash(false);
        }

        return knot;
    }

    private static GoalEntry RegisteredGoal(PathfinderMob mob, string id) =>
        Assert.Single(((IMob)mob).Goals.Entries, entry => entry.Id == id);

    // The attacker or direct source of a captured hit, in the mob's level as damage admission requires.
    private static IEntity SourceEntity(RealServerContext context, JsonElement name) => name.GetString() switch
    {
        "player" => TestServerFactory.CreateConnectedPlayer(context.Server, context.World, "panic-attacker"),
        "arrow" => new Arrow { Level = context.World, Type = EntityType.Arrow },
        "snowball" => new MobProjectile(context.World, EntityType.Snowball),
        var kind => EntitySpawner.CreateMob(context.World, EntityKind(kind!))!
    };

    private static void ApplyLight(World world, JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var samples))
            return;

        foreach (var sample in samples.EnumerateArray())
        {
            var point = BlockPosition(sample.GetProperty("position"));
            var chunk = world.GetLoadedChunk(point.X >> 4, point.Z >> 4)!;
            chunk.SetLightLevel(point.X, point.Y, point.Z, LightType.Sky, sample.GetProperty("rawLight").GetInt32());
        }
    }

    private static GoalControls Controls(JsonElement flags) => flags.EnumerateArray()
        .Select(flag => Enum.Parse<GoalControls>(flag.GetString()!, ignoreCase: true))
        .Aggregate(GoalControls.None, (all, flag) => all | flag);

    private static Vector? OptionalBlock(JsonElement array) =>
        array.ValueKind == JsonValueKind.Null ? null : BlockPosition(array);

    private static CombatDamageKind DamageKind(string name) => name switch
    {
        "mob_attack" or "player_attack" => CombatDamageKind.Melee,
        "arrow" or "thrown" => CombatDamageKind.Projectile,
        "lava" or "in_fire" => CombatDamageKind.FireContact,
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
