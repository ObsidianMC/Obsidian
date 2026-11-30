using System;
using System.Linq;
using System.Threading.Tasks;
using Obsidian.API;
using Obsidian.API.AI;
using Obsidian.Entities;
using Obsidian.Entities.AI;
using Obsidian.Registries;
using Obsidian.Tests.Fakes;
using Obsidian.WorldData;
using Xunit;

namespace Obsidian.Tests;

/// <summary>
/// The turtle's go-home and travel goals in the selector: like vanilla's, they hold no controls, so they run beside
/// the goal that moves the turtle, and stopping one leaves that goal's path alone.
/// </summary>
public sealed class TurtleGoalSelection
{
    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task GoHomeRunsBesideAGoalHoldingMove()
    {
        await using var context = TestServerFactory.CreateServer($"turtle-selection-{Guid.NewGuid():N}");
        PrepareGround(context.World);
        var turtle = CreateTurtle(context.World);
        turtle.SetHome(new Vector(200, 64, 0));
        turtle.HasEgg = true;

        turtle.ActionGoals.Clear();
        var mover = new MovingGoal();
        turtle.ActionGoals.Add(0, "test:move", mover);
        turtle.ActionGoals.Add(4, "minecraft:turtle_go_home", new TurtleGoHomeGoal(turtle));

        await turtle.ActionGoals.TickAsync();

        Assert.True(turtle.GoingHome);
        Assert.All(turtle.ActionGoals.Entries, entry => Assert.True(entry.Running, entry.Id));
        Assert.Equal(1, mover.Starts);
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task TravelStopKeepsTheTurtlesPath()
    {
        await using var context = TestServerFactory.CreateServer($"turtle-travel-stop-{Guid.NewGuid():N}");
        PrepareGround(context.World);
        var turtle = CreateTurtle(context.World);
        var navigation = turtle.NavigationBackend;
        navigation.NavigateTo(new VectorD(9.5, 65, 0.5));
        Assert.True(navigation.IsNavigating);
        turtle.TravelPosition = new Vector(100, 64, 0);

        new TurtleTravelGoal(turtle).Stop();

        Assert.Null(turtle.TravelPosition);
        Assert.True(navigation.IsNavigating);
    }

    private static Turtle CreateTurtle(World world)
    {
        var turtle = new Turtle { Level = world, Position = new VectorD(0.5, 65, 0.5) };
        turtle.InitializeAi(false);
        turtle.MovementFlags = MovementFlags.OnGround;
        return turtle;
    }

    private static void PrepareGround(World world)
    {
        for (var x = -1; x <= 1; x++)
        {
            for (var z = -1; z <= 1; z++)
            {
                var chunk = new Chunk(x, z);
                chunk.SetChunkStatus(ChunkGenStage.full);
                world.LoadRegionByChunk(x, z).SetChunk(chunk);
            }
        }

        for (var x = -8; x <= 24; x++)
        {
            for (var z = -8; z <= 8; z++)
            {
                world.GetLoadedChunk(x >> 4, z >> 4)!.SetBlock(x & 15, 64, z & 15, BlocksRegistry.Stone);
            }
        }
    }

    // Starts whenever it can and holds Move, as a goal walking the turtle would.
    private sealed class MovingGoal : MobGoal
    {
        public int Starts { get; private set; }

        public override bool CanStart() => true;

        public override ValueTask StartAsync()
        {
            this.Starts++;
            return ValueTask.CompletedTask;
        }
    }
}
