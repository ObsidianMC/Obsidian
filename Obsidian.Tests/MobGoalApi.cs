using Obsidian.API;
using Obsidian.API.AI;
using Obsidian.API.Events;
using Obsidian.Entities;
using Obsidian.Entities.AI;
using Obsidian.Tests.Fakes;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace Obsidian.Tests;

/// <summary>
/// The plugin goal API: changing a goal set while it ticks, disabled controls, the target event and the configure
/// event.
/// </summary>
public sealed class MobGoalApi
{
    private static readonly VectorD position = new(8, 70, 8);

    [Fact]
    public async Task GoalsChangedFromAGoalsOwnTickApplyWhenTheTickEnds()
    {
        var selector = new GoalSelector();
        var leaving = new RecordingGoal();
        var changing = new ChangingGoal(selector);
        selector.Add(0, "test:changing", changing);
        selector.Add(1, "test:leaving", leaving);

        await selector.TickAsync();

        // The goal saw the set unchanged during its tick; once the tick ended, its changes applied.
        Assert.Equal(["test:changing", "test:leaving"], changing.SeenDuringTick);
        Assert.Equal(["test:changing", "test:added"], selector.Entries.Select(entry => entry.Id));
        Assert.Equal(1, leaving.Stops);
    }

    [Fact]
    public async Task DisableStopsARunningGoalAndKeepsItFromStartingUntilEnable()
    {
        var selector = new GoalSelector();
        var goal = new RecordingGoal();
        selector.Add(0, "test:walk", goal);

        await selector.TickAsync();
        Assert.True(Running(selector));

        // Disabled, the running goal stops on the next update and doesn't start again.
        selector.Disable(GoalControls.Move);
        await selector.TickAsync();
        await selector.TickAsync();
        Assert.False(Running(selector));
        Assert.Equal(1, goal.Stops);
        Assert.Equal(1, goal.Starts);

        // Enabled again, it starts.
        selector.Enable(GoalControls.Move);
        await selector.TickAsync();
        Assert.True(Running(selector));
        Assert.Equal(2, goal.Starts);
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task CancelledTargetEventLeavesTheTargetUnchanged()
    {
        await using var context = TestServerFactory.CreateServer($"mob-target-{Guid.NewGuid():N}");
        var hunter = (IMob)context.World.SpawnEntity(position, EntityType.Pig);
        var prey = (ILiving)context.World.SpawnEntity(position, EntityType.Pig);
        var cancel = true;
        var seen = new List<TargetReason>();

        context.EventDispatcher.RegisterEvent(null, (Func<MobTargetEventArgs, ValueTask>)(targeting =>
        {
            seen.Add(targeting.Reason);
            if (cancel)
                targeting.Cancel();

            return ValueTask.CompletedTask;
        }));

        // Cancelled, the target stays as it was.
        Assert.False(await hunter.SetTargetAsync(prey, TargetReason.Custom));
        Assert.Null(hunter.Target);

        // Not cancelled, the same call sets it.
        cancel = false;
        Assert.True(await hunter.SetTargetAsync(prey, TargetReason.Custom));
        Assert.Same(prey, hunter.Target);
        Assert.Equal([TargetReason.Custom, TargetReason.Custom], seen);
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task ConfigureEventFiresForAMobLoadedFromASave()
    {
        await using var context = TestServerFactory.CreateServer($"mob-configure-{Guid.NewGuid():N}");
        var configured = new List<(IMob Mob, string[] Ids)>();

        context.EventDispatcher.RegisterEvent(null, (Func<MobAiConfiguringEventArgs, ValueTask>)(configuring =>
        {
            var ids = configuring.Ai.Goals.Entries.Select(entry => entry.Id).ToArray();
            configured.Add((configuring.Mob, ids));
            return ValueTask.CompletedTask;
        }));

        var saved = EntityNbt.Save((Entity)context.World.SpawnEntity(position, EntityType.Pig))!;
        var loaded = (Mob)EntityNbt.Load(saved, context.World)!;
        await loaded.TickAsync();

        // The loaded pig was configured once its own goals were added.
        var (mob, goals) = Assert.Single(configured, entry => ReferenceEquals(entry.Mob, loaded));
        Assert.Contains("minecraft:random_stroll", goals);
    }

    private static bool Running(GoalSelector selector) => Assert.Single(selector.Entries).Running;

    // Runs whenever it can, holding Move, and counts its starts and stops.
    private sealed class RecordingGoal : MobGoal
    {
        public int Starts { get; private set; }

        public int Stops { get; private set; }

        public override bool CanStart() => true;

        public override ValueTask StartAsync()
        {
            this.Starts++;
            return ValueTask.CompletedTask;
        }

        public override void Stop() => this.Stops++;
    }

    // On its first tick adds a goal and removes test:leaving, recording the set's identifiers meanwhile.
    private sealed class ChangingGoal(GoalSelector selector) : MobGoal
    {
        public string[]? SeenDuringTick { get; private set; }

        public override GoalControls Controls => GoalControls.None;

        public override bool CanStart() => true;

        public override ValueTask TickAsync()
        {
            if (this.SeenDuringTick is not null)
                return ValueTask.CompletedTask;

            selector.Add(2, "test:added", new RecordingGoal());
            Assert.True(selector.Remove("test:leaving"));
            Assert.Throws<ArgumentException>(() => selector.Add(3, "test:added", new RecordingGoal()));
            this.SeenDuringTick = [.. selector.Entries.Select(entry => entry.Id)];
            return ValueTask.CompletedTask;
        }
    }
}
