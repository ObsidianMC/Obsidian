#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Obsidian.API;
using Obsidian.API.AI;
using Obsidian.API.Blocks;
using Obsidian.API.Events;
using Obsidian.API.Registries;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.Entities;
using Obsidian.Entities.AI.Brain;
using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.Tests.Fakes;
using Obsidian.Registries;
using Obsidian.WorldData;
using Xunit;

namespace Obsidian.Tests;

/// <summary>
/// What a plugin's handler may do while a brain mob changes its target or hits: replace the target, cancel the change,
/// or take the mob or its victim away. Plus the velocity packet of a zoglin's throw. What a zoglin does in the game is
/// <see cref="ZoglinBrainReplay"/>'s.
/// </summary>
public sealed class BrainTargetEvents
{
    private static readonly MemoryKey<long> PursuitTimer = VanillaMemories.CantReachWalkTargetSince;

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task AHandlersReplacementSurvivesTheBrainsClear()
    {
        await using var context = CreateServer("replaced-clear");
        var (zoglin, prior) = await FightAsync(context);
        var other = Spawn(context, EntityType.Pig, -5);
        var seen = new List<TargetReason>();
        Handle(context, async targeting =>
        {
            seen.Add(targeting.Reason);
            if (targeting.Reason == TargetReason.Forgotten)
                Assert.True(await zoglin.SetTargetAsync(other, TargetReason.Custom));
        });

        prior.Health = 0;
        await zoglin.TickAsync();

        Assert.Same(other, zoglin.Target);
        Assert.Equal([TargetReason.Forgotten, TargetReason.Custom], seen);
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task AHandlersReplacementSurvivesARetaliationAndNeverExpires()
    {
        await using var context = CreateServer("replaced-retaliation");
        var zoglin = Spawn(context, EntityType.Zoglin, 0);
        var attacker = Spawn(context, EntityType.Pig, 4);
        var other = Spawn(context, EntityType.Pig, -5);
        zoglin.MemoryStore.Set(PursuitTimer, 5L);
        var replace = true;
        Handle(context, async targeting =>
        {
            if (replace && targeting.Reason == TargetReason.HurtBy)
                Assert.True(await zoglin.SetTargetAsync(other, TargetReason.Custom));
        });

        await zoglin.DamageAsync(attacker, 1);

        Assert.Same(other, zoglin.Target);
        Assert.Null(zoglin.MemoryStore.GetTimeToLive(VanillaMemories.AttackTarget));
        Assert.True(zoglin.MemoryStore.Has(PursuitTimer));

        // A stronger hit no handler contests makes the attacker the target, for a time.
        replace = false;
        await zoglin.DamageAsync(attacker, 2);

        Assert.Same(attacker, zoglin.Target);
        Assert.Equal(200, zoglin.MemoryStore.GetTimeToLive(VanillaMemories.AttackTarget));
        Assert.False(zoglin.MemoryStore.Has(PursuitTimer));
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task ACancelledChangeKeepsThePursuitTimer()
    {
        await using var context = CreateServer("cancelled-change");
        var zoglin = Spawn(context, EntityType.Zoglin, 0);
        var pig = Spawn(context, EntityType.Pig, 4);
        zoglin.MemoryStore.Set(PursuitTimer, 5L);
        var start = CombatBehaviors.StartAttacking(_ => pig);
        var brain = new MobBrain(zoglin, [], [Idle(start)]);
        var cancel = true;
        var seen = new List<TargetReason>();
        Handle(context, targeting =>
        {
            seen.Add(targeting.Reason);
            if (cancel)
                targeting.Cancel();
            return ValueTask.CompletedTask;
        });

        // The behaviours change the target through the mob's own brain, so the one under test takes its place.
        zoglin.Brain = brain;
        await zoglin.DamageAsync(pig, 1);
        Assert.True(await brain.TickAsync(10));
        Assert.Equal([TargetReason.HurtBy, TargetReason.NearestTarget], seen);
        Assert.Null(zoglin.Target);
        Assert.True(zoglin.MemoryStore.Has(PursuitTimer));

        cancel = false;
        Assert.True(await brain.TickAsync(11));
        Assert.Same(pig, zoglin.Target);
        Assert.False(zoglin.MemoryStore.Has(PursuitTimer));
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task AVetoedForgottenTargetIsAskedForOncePerTick()
    {
        await using var context = CreateServer("vetoed-forget");
        var zoglin = Spawn(context, EntityType.Zoglin, 0);
        var pig = Spawn(context, EntityType.Pig, 4);
        zoglin.Brain = new MobBrain(zoglin, [], [Idle(CombatBehaviors.StopAttackingIfTargetInvalid())]);
        Assert.True(await zoglin.TryChangeTargetAsync(pig, TargetReason.Custom, zoglin.TargetRevision, 0));
        pig.Health = 0;
        var asked = 0;
        Handle(context, targeting =>
        {
            Assert.Equal(TargetReason.Forgotten, targeting.Reason);
            asked++;
            targeting.Cancel();
            return ValueTask.CompletedTask;
        });

        // Its time ran out and it's dead, so the expiry and the behaviour both want it gone.
        await zoglin.TickAsync();
        Assert.Equal(1, asked);

        await zoglin.TickAsync();
        Assert.Equal(2, asked);
        Assert.Same(pig, zoglin.Target);
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task AVetoedClearOfAGoalIsNotAskedForAgainByTheBrain()
    {
        await using var context = CreateServer("vetoed-goal-clear");
        var zoglin = Spawn(context, EntityType.Zoglin, 0);
        var pig = Spawn(context, EntityType.Pig, 4);
        zoglin.Brain = new MobBrain(zoglin, [], [Idle(CombatBehaviors.StopAttackingIfTargetInvalid())]);
        var goal = new HoldingGoal(zoglin);
        zoglin.TargetGoals.Add(1, "test:holding", goal);
        await zoglin.TargetGoals.TickAsync();
        Assert.True(await zoglin.TryChangeTargetAsync(pig, TargetReason.Custom, zoglin.TargetRevision, 0));
        var seen = new List<TargetReason>();
        Handle(context, targeting =>
        {
            seen.Add(targeting.Reason);
            targeting.Cancel();
            return ValueTask.CompletedTask;
        });

        // The goal stops in the tick the target's time runs out, so the goal and the brain both want it gone.
        goal.Holds = false;
        await zoglin.TickAsync();

        Assert.False(zoglin.TargetGoals.IsExecuting);
        Assert.Equal([TargetReason.Forgotten], seen);
        Assert.Same(pig, zoglin.Target);

        // The goal has stopped, so this is the brain's ask alone.
        await zoglin.TickAsync();

        Assert.Equal([TargetReason.Forgotten, TargetReason.Forgotten], seen);
        Assert.Same(pig, zoglin.Target);
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task ATargetAHandlerClearedAndTookAgainIsAskedAboutAgain()
    {
        await using var context = CreateServer("retaken-target");
        var zoglin = Spawn(context, EntityType.Zoglin, 0);
        var pig = Spawn(context, EntityType.Pig, 4);
        zoglin.Brain = new MobBrain(zoglin, [], [Idle(CombatBehaviors.StopAttackingIfTargetInvalid())]);
        var goal = new HoldingGoal(zoglin);
        zoglin.TargetGoals.Add(1, "test:holding", goal);
        await zoglin.TargetGoals.TickAsync();
        Assert.True(await zoglin.TryChangeTargetAsync(pig, TargetReason.Custom, zoglin.TargetRevision, 0));
        var seen = new List<TargetReason>();
        Handle(context, async targeting =>
        {
            seen.Add(targeting.Reason);
            if (seen.Count > 1)
                return;

            // Asked the first time, the handler clears the target itself and gives it back; the target then dies.
            await zoglin.SetTargetAsync(null, TargetReason.Forgotten);
            await zoglin.SetTargetAsync(pig, TargetReason.Custom);
            pig.Health = 0;
        });

        goal.Holds = false;
        await zoglin.TickAsync();

        // The first ask is out of date once the handler changed the target; the dead one is a new target to drop.
        Assert.Equal(
            [TargetReason.Forgotten, TargetReason.Forgotten, TargetReason.Custom, TargetReason.Forgotten], seen);
        Assert.Null(zoglin.Target);
    }

    [Theory(Timeout = TestServerFactory.TestTimeout)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ATimedTargetAnInterruptedGoalDroppedKeepsItsTimeWhenItComesBack(bool startChangesTarget)
    {
        await using var context = CreateServer("restored-timer");
        var zoglin = Spawn(context, EntityType.Zoglin, 0);
        var pig = Spawn(context, EntityType.Pig, 4);
        var other = Spawn(context, EntityType.Pig, -5);
        Handle(context, targeting =>
        {
            if (ReferenceEquals(targeting.Target, other))
                targeting.Cancel();
            return ValueTask.CompletedTask;
        });
        zoglin.TargetGoals.Add(2, "test:holding", new HoldingGoal(zoglin));
        await zoglin.TargetGoals.TickAsync();
        Assert.True(await zoglin.TryChangeTargetAsync(pig, TargetReason.Custom, zoglin.TargetRevision, 150));

        // The new goal interrupts the one that holds the target, whose stop clears it.
        zoglin.TargetGoals.Add(1, "test:starting", new StartingGoal(zoglin, startChangesTarget ? other : null));
        await zoglin.TargetGoals.TickAsync();

        Assert.Same(pig, zoglin.Target);
        Assert.Equal(150, zoglin.MemoryStore.GetTimeToLive(VanillaMemories.AttackTarget));
    }

    [Theory(Timeout = TestServerFactory.TestTimeout)]
    [InlineData("nothing")]
    [InlineData("removed")]
    [InlineData("dead")]
    [InlineData("transferred")]
    [InlineData("no-ai")]
    public async Task AMobTakenAwayDuringItsTargetEventEndsItsTick(string change)
    {
        await using var context = CreateServer("taken-mob");
        await using var destination = CreateServer("taken-mob-destination");
        var (zoglin, prior) = await FightAsync(context);
        var later = new CountingBehavior();
        zoglin.Brain!.AddBehavior("minecraft:core", 99, later);

        // In the air, so a tick that goes on to travel moves it.
        zoglin.Position += new VectorD(0, 20, 0);
        var position = zoglin.Position;
        var asked = 0;
        Handle(context, async targeting =>
        {
            asked++;
            switch (change)
            {
                case "removed":
                    await zoglin.RemoveAsync();
                    break;
                case "dead":
                    zoglin.Health = 0;
                    break;
                case "transferred":
                    zoglin.Level = destination.World;
                    break;
                case "no-ai":
                    zoglin.AiEnabled = false;
                    break;
            }
        });

        prior.Health = 0;
        await zoglin.TickAsync();

        // The later behaviour comes after the one that dropped the target, and travel after the brain.
        Assert.Equal(1, asked);
        Assert.Equal(change == "nothing" ? 1 : 0, later.Starts);
        Assert.Equal(change == "nothing", zoglin.Position != position);
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task AnAttackCoolsDownOnlyOnceItsHitIsDone()
    {
        await using var context = CreateServer("cooldown-order");
        var zoglin = Spawn(context, EntityType.Zoglin, 0);
        var victim = Spawn(context, EntityType.Zoglin, 2);
        zoglin.Brain = new MobBrain(zoglin, [], [Idle(CombatBehaviors.MeleeAttack(40))]);
        zoglin.MemoryStore.Set(VanillaMemories.VisibleMobs, new VisibleLivingEntities([victim], _ => true));
        Assert.True(await zoglin.SetTargetAsync(victim, TargetReason.Custom));
        var coolingDuringHit = new List<bool>();
        Handle(context, targeting =>
        {
            Assert.Same(victim, targeting.Mob);
            coolingDuringHit.Add(zoglin.MemoryStore.Has(VanillaMemories.AttackCoolingDown));
            return ValueTask.CompletedTask;
        });

        Assert.True(await zoglin.Brain.TickAsync(10));

        Assert.Equal([false], coolingDuringHit);
        Assert.Equal(40, zoglin.MemoryStore.GetTimeToLive(VanillaMemories.AttackCoolingDown));
    }

    [Theory(Timeout = TestServerFactory.TestTimeout)]
    [InlineData("nothing")]
    [InlineData("removed")]
    [InlineData("transferred")]
    [InlineData("attacker removed")]
    public async Task AThrowReachesOnlyAVictimStillInTheHitsLevel(string change)
    {
        await using var context = CreateServer("taken-victim");
        await using var destination = CreateServer("taken-victim-destination");
        var zoglin = Spawn(context, EntityType.Zoglin, 0);
        var victim = Spawn(context, EntityType.Zoglin, 2);
        VectorD? knockedBack = null;
        Handle(context, async targeting =>
        {
            // The victim's own answer to the hit, after its knockback and before the throw.
            Assert.Same(victim, targeting.Mob);
            knockedBack = victim.Motion;
            if (change == "removed")
                await victim.RemoveAsync();
            else if (change == "transferred")
                victim.Level = destination.World;
            else if (change == "attacker removed")
                await zoglin.RemoveAsync();
        });

        await zoglin.PerformMeleeAttackAsync(victim);

        Assert.NotNull(knockedBack);
        Assert.Equal(change == "nothing", victim.Motion != knockedBack);
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task AThrownPlayersClientGetsTheThrowsVelocity()
    {
        await using var context = CreateServer("thrown-player");
        var zoglin = Spawn(context, EntityType.Zoglin, 0);
        var player = TestServerFactory.CreateConnectedPlayer(context.Server, context.World, "Thrown", At(2));
        player.GameMode = GameMode.Survival;
        Assert.True(context.World.TryAddPlayer(player));
        var client = Assert.IsType<TestClient>(player.Client);
        client.ClearPackets();

        await zoglin.PerformMeleeAttackAsync(player);

        // The hit's knockback goes out first, then the throw on top of it.
        var velocities = client.SentPackets
            .OfType<SetEntityMotionPacket>()
            .Where(packet => packet.EntityId == player.EntityId)
            .Select(packet => packet.Velocity)
            .ToList();
        Assert.Equal(2, velocities.Count);
        Assert.NotEqual(velocities[0], velocities[1]);
        Assert.Equal(new Velocity(player.Motion.X, player.Motion.Y, player.Motion.Z), velocities[1]);
    }

    // A zoglin already in its fight activity against a pig out of its reach, which it targets for good.
    private static async Task<(Mob Zoglin, Mob Prior)> FightAsync(RealServerContext context)
    {
        var zoglin = Spawn(context, EntityType.Zoglin, 0);
        var prior = Spawn(context, EntityType.Pig, 8);
        Assert.True(await zoglin.SetTargetAsync(prior, TargetReason.Custom));
        await zoglin.TickAsync();
        Assert.Equal(ZoglinAi.Fight, zoglin.Brain!.Activity);
        return (zoglin, prior);
    }

    private static ActivityGraph Idle(BrainBehavior behavior) =>
        new(BrainActivity.Idle, [(0, behavior)], [], []);

    private static void Handle(RealServerContext context, Func<MobTargetEventArgs, ValueTask> handler) =>
        context.EventDispatcher.RegisterEvent(null, handler);

    private static VectorD At(int x) => new(x + 0.5, 64, 0.5);

    private static Mob Spawn(RealServerContext context, EntityType type, int x) =>
        (Mob)context.World.SpawnEntity(At(x), type);

    // A stone floor under empty air, and a level random whose first zoglin is an adult.
    private static RealServerContext CreateServer(string name)
    {
        var context = TestServerFactory.CreateServer($"brain-target-{name}-{Guid.NewGuid():N}");
        var world = context.World;
        for (var x = -2; x <= 1; x++)
        {
            for (var z = -2; z <= 1; z++)
            {
                var chunk = new Chunk(x, z, world.MinY, world.Height, ChunkGenStage.full);
                for (var column = 0; column < 256; column++)
                {
                    chunk.SetBlock((x << 4) + column % 16, 63, (z << 4) + column / 16, BlocksRegistry.Stone);
                }

                world.LoadRegionByChunk(x, z).SetChunk(chunk);
            }
        }

        world.LevelData.Difficulty = Difficulty.Normal;
        world.GrowthRandom = new LegacyRandomSource(123456789);
        return context;
    }

    private sealed class CountingBehavior : MobBehavior
    {
        public int Starts { get; private set; }

        public override void Start() => this.Starts++;
    }

    /// <summary>A target goal that drops the mob's target as it stops, as vanilla's do.</summary>
    private sealed class HoldingGoal(Mob mob) : MobGoal
    {
        public bool Holds { get; set; } = true;

        public override GoalControls Controls => GoalControls.Target;

        public override bool CanStart() => this.Holds;

        public override bool CanContinue() => this.Holds;

        public override void Stop() => mob.ClearTarget();
    }

    /// <summary>A target goal that asks for <paramref name="target"/>, if any, as it starts.</summary>
    private sealed class StartingGoal(Mob mob, ILiving? target) : MobGoal
    {
        public override GoalControls Controls => GoalControls.Target;

        public override bool CanStart() => true;

        public override bool CanContinue() => true;

        public override async ValueTask StartAsync()
        {
            if (target is not null)
                Assert.False(await mob.SetTargetAsync(target, TargetReason.Custom));
        }
    }
}
