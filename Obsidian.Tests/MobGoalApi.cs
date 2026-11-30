using Obsidian.API;
using Obsidian.API.AI;
using Obsidian.API.Events;
using Obsidian.Entities;
using Obsidian.Entities.AI;
using Obsidian.Entities.Factories;
using Obsidian.Tests.Fakes;
using Obsidian.Tests.Utilities;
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
    public async Task AGoalStoppedByAQueuedRemoveSeesTheChangesStillQueued()
    {
        var selector = new GoalSelector();
        var addThrew = false;
        var old = new CallbackGoal(onStop: () =>
        {
            addThrew = Throws(() => selector.Add(3, "test:next", new RecordingGoal()));
        });

        var driven = false;
        var driver = new CallbackGoal(onTick: () =>
        {
            if (driven)
                return;

            driven = true;
            selector.Remove("test:old");
            selector.Add(2, "test:next", new RecordingGoal());
        });

        selector.Add(0, "test:driver", driver);
        selector.Add(1, "test:old", old);

        await selector.TickAsync();

        // The removed goal's Stop ran with the queued Add still pending, so its own Add of the same id was refused.
        Assert.True(addThrew);
        Assert.Equal(["test:driver", "test:next"], selector.Entries.Select(entry => entry.Id));
    }

    [Fact]
    public async Task CancelWhileAStopRemovesAnotherGoalDoesNotThrow()
    {
        var selector = new GoalSelector();
        var removed = new RecordingGoal();
        var remover = new CallbackGoal(onStop: () => selector.Remove("test:removed"));
        selector.Add(0, "test:remover", remover);
        selector.Add(1, "test:removed", removed);
        await selector.TickAsync();

        // Cancelling stops both; the removal the first Stop asks for applies once cancelling ends.
        selector.Cancel();

        Assert.Equal(["test:remover"], selector.Entries.Select(entry => entry.Id));
        Assert.Equal(1, removed.Stops);
        Assert.False(Assert.Single(selector.Entries).Running);
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task EveryMobTypeConfiguresItsAiWithUniqueIds()
    {
        await using var context = TestServerFactory.CreateServer($"mob-ids-{Guid.NewGuid():N}");
        var types = Enum.GetValues<EntityType>()
            .Where(type => EntitySpawner.CreateMob(context.World, type) is { HasAi: true })
            .ToList();

        Assert.True(types.Count > 60, $"Only {types.Count} mob types use AI.");
        FixtureCases.AssertAll(types, type => $"type={type}", type =>
        {
            var mob = EntitySpawner.CreateMob(context.World, type)!;
            mob.InitializeAi(false);

            AssertUnique(((IMob)mob).Goals);
            AssertUnique(((IMob)mob).TargetGoals);
        });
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
    public async Task CancelledTargetChangeFromAnInterruptingGoalKeepsTheTargetItReplaced()
    {
        await using var context = TestServerFactory.CreateServer($"mob-retarget-{Guid.NewGuid():N}");
        MobTargetEventArgs? last = null;
        var (zombie, first, attacker) = await InterruptTargetAsync(context, (targeting, _) =>
        {
            last = targeting;
            targeting.Cancel();
            return ValueTask.CompletedTask;
        });

        // The cancelled change keeps the pig it had, the change being from that pig.
        Assert.Same(first, ((IMob)zombie).Target);
        Assert.NotNull(last);
        Assert.Same(attacker, last.Target);
        Assert.Same(first, last.PreviousTarget);
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task CancelledTargetChangeDoesNotRestoreATargetAHandlerChangedMeanwhile()
    {
        await using var context = TestServerFactory.CreateServer($"mob-retarget-set-{Guid.NewGuid():N}");
        var other = (ILiving)context.World.SpawnEntity(position + new VectorD(0, 0, 3), EntityType.Pig);
        var (zombie, _, _) = await InterruptTargetAsync(context, async (targeting, _) =>
        {
            // The target ends as it began, null, but it was changed: the dropped pig doesn't come back.
            Assert.True(await targeting.Mob.SetTargetAsync(other, TargetReason.Custom));
            Assert.True(await targeting.Mob.SetTargetAsync(null, TargetReason.Custom));
            targeting.Cancel();
        });

        Assert.Null(((IMob)zombie).Target);
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task CancelledTargetChangeDoesNotRestoreARemovedTarget()
    {
        await using var context = TestServerFactory.CreateServer($"mob-retarget-removed-{Guid.NewGuid():N}");
        var (zombie, first, _) = await InterruptTargetAsync(context, async (targeting, first) =>
        {
            await first.RemoveAsync();
            targeting.Cancel();
        });

        Assert.True(first.IsRemoved);
        Assert.Null(((IMob)zombie).Target);
    }

    [Fact]
    public void AddRefusesAnIdTheGoalsOwnPropertiesAddedFirst()
    {
        var selector = new GoalSelector();
        var goal = new ReenteringGoal(() => selector.Add(1, "test:same", new RecordingGoal()));

        Assert.Throws<ArgumentException>(() => selector.Add(0, "test:same", goal));

        var entry = Assert.Single(selector.Entries);
        Assert.Equal(1, entry.Priority);
    }

    // A zombie's nearest-target goal targets the nearer of two pigs; hurt by the other, its hurt-by goal interrupts the
    // nearest-target goal, whose stop clears the target, then asks for the attacker. The handler sees that change's
    // event, with the pig the zombie targeted first.
    private static async Task<(Mob Zombie, Mob First, Mob Attacker)> InterruptTargetAsync(
        RealServerContext context, Func<MobTargetEventArgs, Mob, ValueTask> onHurtBy)
    {
        var zombie = (Mob)context.World.SpawnEntity(position, EntityType.Zombie);
        var first = (Mob)context.World.SpawnEntity(position + new VectorD(1, 0, 0), EntityType.Pig);
        var attacker = (Mob)context.World.SpawnEntity(position + new VectorD(6, 0, 0), EntityType.Pig);
        var hurtBy = 0;

        context.EventDispatcher.RegisterEvent(null, (Func<MobTargetEventArgs, ValueTask>)(targeting =>
        {
            if (!ReferenceEquals(targeting.Mob, zombie) || targeting.Reason is not TargetReason.HurtBy)
                return ValueTask.CompletedTask;

            hurtBy++;
            return onHurtBy(targeting, first);
        }));

        IMob mob = zombie;
        foreach (var id in mob.TargetGoals.Entries.Select(entry => entry.Id).ToArray())
            mob.TargetGoals.Remove(id);

        var vanilla = new AiBuilder(zombie).Vanilla;
        mob.TargetGoals.Add(2, "test:nearest", vanilla.NearestTarget<IMob>(mustSee: false));
        for (var tick = 0; tick < 200 && mob.Target is null; tick++)
            await zombie.TargetGoals.TickAsync();

        Assert.Same(first, mob.Target);

        await zombie.DamageAsync(attacker, 1);
        mob.TargetGoals.Add(1, "test:hurt_by", vanilla.HurtByTarget());
        await zombie.TargetGoals.TickAsync();

        Assert.Equal(1, hurtBy);
        return (zombie, first, attacker);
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
        Assert.Contains("minecraft:water_avoiding_random_stroll", goals);
    }

    private static bool Running(GoalSelector selector) => Assert.Single(selector.Entries).Running;

    private static void AssertUnique(IGoalSet goals)
    {
        var ids = goals.Entries.Select(entry => entry.Id).ToList();
        Assert.Equal(ids.Distinct().Count(), ids.Count);
    }

    private static bool Throws(Action action)
    {
        try
        {
            action();
            return false;
        }
        catch (ArgumentException)
        {
            return true;
        }
    }

    // Starts whenever it can, holding no controls, and runs the given callbacks on its ticks and its stop.
    private sealed class CallbackGoal(Action? onTick = null, Action? onStop = null) : MobGoal
    {
        public override GoalControls Controls => GoalControls.None;

        public override bool CanStart() => true;

        public override ValueTask TickAsync()
        {
            onTick?.Invoke();
            return ValueTask.CompletedTask;
        }

        public override void Stop() => onStop?.Invoke();
    }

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

    // Runs the given callback the first time its controls are read, as the selector wraps it.
    private sealed class ReenteringGoal(Action onRead) : MobGoal
    {
        private bool read;

        public override GoalControls Controls
        {
            get
            {
                if (!this.read)
                {
                    this.read = true;
                    onRead();
                }

                return GoalControls.None;
            }
        }

        public override bool CanStart() => true;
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
