using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Obsidian.API;
using Obsidian.API.AI;
using Obsidian.API.Blocks;
using Obsidian.API.Events;
using Obsidian.API.Inventory;
using Obsidian.API.Registries;
using Obsidian.Entities;
using Obsidian.Entities.AI;
using Obsidian.Nbt;
using Obsidian.Registries;
using Obsidian.Tests.Fakes;
using Obsidian.WorldData;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Xunit;

namespace Obsidian.Tests;

/// <summary>
/// The target changes that used to bypass <see cref="MobTargetEventArgs"/> now raise it: a goal's stop clearing the
/// target, and a hive harvest angering its bees. Plus the plugin factory's hurt-by options.
/// </summary>
public sealed class MobTargetAcquisitionEvents
{
    private static readonly Vector origin = new(8, 64, 8);
    private const BlockUpdateFlags Quiet = BlockUpdateFlags.KnownShape | BlockUpdateFlags.SkipOnPlace;

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task AGoalStoppingAsksBeforeDroppingItsTarget()
    {
        await using var context = CreateServer("goal-stop");
        var pillager = (Mob)context.World.SpawnEntity(Center(0, 0), EntityType.Pillager);
        var pig = (Mob)context.World.SpawnEntity(Center(3, 0), EntityType.Pig);
        var cancel = true;
        var seen = Record(context, targeting => cancel && targeting.Reason == TargetReason.Forgotten);

        // The hurt-by goal targets the pig, then stops once the pig is out of range: cancelled, the target stays.
        await pillager.DamageAsync(pig, 1);
        await TickAsync(pillager, 2);
        Assert.Same(pig, pillager.AttackTarget);
        pig.Position = Center(60, 0);
        await TickAsync(pillager, 2);
        Assert.Same(pig, pillager.AttackTarget);

        // Hurt again once the hit's invulnerability ends, the goal starts on the target it kept and stops again:
        // not cancelled, the target goes.
        await TickAsync(pillager, 10);
        cancel = false;
        await pillager.DamageAsync(pig, 1);
        await TickAsync(pillager, 4);
        Assert.Null(pillager.AttackTarget);

        TargetReason[] expected = [TargetReason.HurtBy, TargetReason.Forgotten, TargetReason.Forgotten];
        Assert.Equal(expected, seen.Select(targeting => targeting.Reason));
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task CancellingAHarvestsProvocationLeavesThatBeeCalm()
    {
        await using var context = CreateServer("hive");
        PrepareHive(context.World);
        var calm = (Bee)context.World.SpawnEntity(Center(3, 1), EntityType.Bee);
        var angry = (Bee)context.World.SpawnEntity(Center(-3, 1), EntityType.Bee);
        var player = Player(context, Center(6, 0));
        var seen = Record(context, targeting => ReferenceEquals(targeting.Mob, calm));

        // The harvest resolves both events before returning, so cancellation leaves only that bee calm.
        await HarvestAsync(context, player);

        Assert.Null(calm.AttackTarget);
        Assert.Equal(0, calm.AngerTicks);
        Assert.Same(player, angry.AttackTarget);
        await angry.TickAsync();
        Assert.True(angry.AngerTicks > 0);
        Assert.False(calm.HasHarvestTarget);
        Assert.False(angry.HasHarvestTarget);
        var expected = new (IMob, TargetReason)[] { (calm, TargetReason.Provoked), (angry, TargetReason.Provoked) };
        Assert.Equal(expected, seen.Select(targeting => (targeting.Mob, targeting.Reason)));
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task ADeferredClearKeepsATargetChosenByItsHandler()
    {
        await using var context = CreateServer("reentrant-clear");
        var mob = (Mob)context.World.SpawnEntity(Center(0, 0), EntityType.Pillager);
        var prior = (Mob)context.World.SpawnEntity(Center(3, 0), EntityType.Pig);
        var other = (Mob)context.World.SpawnEntity(Center(-3, 0), EntityType.Pig);
        mob.TargetGoals.Clear();
        mob.ActionGoals.Clear();
        mob.AttackTarget = prior;
        var seen = new List<TargetReason>();
        context.EventDispatcher.RegisterEvent(null, (Func<MobTargetEventArgs, ValueTask>)(async targeting =>
        {
            seen.Add(targeting.Reason);
            if (targeting.Reason == TargetReason.Forgotten)
                Assert.True(await mob.SetTargetAsync(other, TargetReason.Custom));
        }));

        mob.ClearTarget();
        await mob.TickAsync();

        Assert.Same(other, mob.Target);
        Assert.Equal([TargetReason.Forgotten, TargetReason.Custom], seen);
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task AGoalRemovingItsMobDuringStartCannotRestoreTheInterruptedTarget()
    {
        await using var context = CreateServer("removed-start");
        var mob = new Zombie
        {
            Level = context.World,
            Position = Center(0, 0),
            EntityId = Server.GetNextEntityId(),
            Random = new AlwaysSelects()
        };
        context.World.SpawnEntity(mob);
        var prior = (Mob)context.World.SpawnEntity(Center(3, 0), EntityType.Pig);
        mob.TargetGoals.Clear();
        mob.ActionGoals.Clear();
        var nearest = new NearestAttackableTargetGoal(mob, target => ReferenceEquals(target, prior), false);
        mob.TargetGoals.Add(2, "test:nearest", nearest);
        await mob.TargetGoals.TickAsync();
        Assert.Same(prior, mob.Target);
        var seen = Record(context, _ => false);

        mob.TargetGoals.Add(1, "test:remove", new RemovingTargetGoal(mob));
        await mob.TickAsync();

        Assert.True(mob.IsRemoved);
        Assert.Null(context.World.FindEntity(mob.Uuid));
        Assert.Null(mob.Target);
        Assert.Empty(seen);
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task AnAwaitingHarvestKeepsItsBeeReservationAndRunsWithoutLocks()
    {
        await using var context = CreateServer("awaiting-harvest");
        PrepareHive(context.World);
        var bee = (Bee)context.World.SpawnEntity(Center(3, 1), EntityType.Bee);
        var first = Player(context, Center(6, 0));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var seen = new List<ILiving>();
        var underLock = false;
        context.EventDispatcher.RegisterEvent(null, (Func<MobTargetEventArgs, ValueTask>)(async targeting =>
        {
            if (!ReferenceEquals(targeting.Mob, bee) || targeting.Reason != TargetReason.Provoked)
                return;

            underLock |= context.World.Fluids.TickLock.IsHeldByCurrentThread;
            if (first.Inventory.TryLock(out var inventoryLock))
                inventoryLock.Dispose();
            else
                underLock = true;

            seen.Add(targeting.Target);
            entered.TrySetResult();
            await release.Task;
        }));

        var harvest = HarvestAsync(context, first);
        // The old implementation dispatched on the next tick. Drive that tick too so both versions reach the
        // same suspended callback, without a sleep or a race with a worker thread.
        var tick = bee.TickAsync().AsTask();
        await entered.Task;
        var completedBeforeEvent = harvest.IsCompleted;
        var reservedDuringEvent = bee.HasHarvestTarget;

        try
        {
            first.Position = Center(30, 0);
            var second = Player(context, Center(6, 0));
            PrepareHive(context.World);
            await HarvestAsync(context, second);
        }
        finally
        {
            release.TrySetResult();
            await Task.WhenAll(harvest, tick);
        }

        Assert.False(completedBeforeEvent);
        Assert.True(reservedDuringEvent);
        Assert.False(underLock);
        Assert.Equal(new ILiving[] { first }, seen);
        Assert.Same(first, bee.Target);
        Assert.False(bee.HasHarvestTarget);
    }

    private sealed class AlwaysSelects : Random
    {
        public override int Next(int maxValue) => 0;
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task AGuardianCanTickAfterItsRestartedAttackLosesTheTarget()
    {
        await using var context = CreateServer("guardian-restart");
        var guardian = (Guardian)context.World.SpawnEntity(Center(0, 0), EntityType.Guardian);
        var player = Player(context, Center(6, 0));
        guardian.TargetGoals.Clear();
        guardian.ActionGoals.Clear();
        var attack = new GuardianAttackGoal(guardian);
        guardian.ActionGoals.Add(0, "test:attack", attack);
        guardian.AttackTarget = player;

        await guardian.ActionGoals.TickAsync();
        for (var tick = 0; tick < 10; tick++)
            await attack.TickAsync();
        Assert.Equal(player.EntityId, guardian.BeamTarget);

        // The close target stops and restarts the attack in one selection pass, before its clear is dispatched.
        player.Position = guardian.Position + new VectorD(2, 0, 0);
        await guardian.TickAsync();
        Assert.Null(guardian.Target);
        await guardian.ActionGoals.TickAsync(updateSelection: false);

        Assert.Null(guardian.Target);
        Assert.Equal(0, guardian.BeamTarget);
    }

    [Theory(Timeout = TestServerFactory.TestTimeout)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AGuardianLosingSightRaisesACancellableForgottenEvent(bool cancel)
    {
        await using var context = CreateServer("guardian-hidden-target");
        var guardian = (Guardian)context.World.SpawnEntity(Center(0, 0), EntityType.Guardian);
        var player = Player(context, Center(6, 0));
        guardian.AttackTarget = player;
        var attack = new GuardianAttackGoal(guardian);
        await attack.StartAsync();
        var health = player.Health;
        var seen = Record(context, _ => cancel);

        for (var y = 0; y <= 3; y++)
        {
            for (var z = -1; z <= 1; z++)
                context.World.BlockUpdates.SetBlock(origin + new Vector(3, y, z), BlocksRegistry.Stone, Quiet);
        }

        // Repeated cancelled drops keep the target but must return before charging or dealing beam damage.
        const int hiddenTicks = 100;
        for (var tick = 0; tick < hiddenTicks; tick++)
            await attack.TickAsync();

        Assert.Same(cancel ? player : null, guardian.Target);
        Assert.Equal(cancel ? hiddenTicks : 1, seen.Count);
        Assert.All(seen, targeting =>
        {
            Assert.Same(guardian, targeting.Mob);
            Assert.Equal(TargetReason.Forgotten, targeting.Reason);
            Assert.Same(player, targeting.PreviousTarget);
            Assert.Null(targeting.Target);
        });
        Assert.Equal(0, guardian.BeamTarget);
        Assert.Equal(health, player.Health);
    }

    [Theory(Timeout = TestServerFactory.TestTimeout)]
    [InlineData("removed")]
    [InlineData("transferred")]
    [InlineData("unregistered")]
    [InlineData("dead")]
    [InlineData("no-ai")]
    public async Task AHarvestCannotTargetABeeInvalidatedDuringItsEvent(string change)
    {
        await using var context = CreateServer("harvest-lifecycle");
        await using var destination = CreateServer("harvest-destination");
        PrepareHive(context.World);
        var bee = (Bee)context.World.SpawnEntity(Center(3, 1), EntityType.Bee);
        var player = Player(context, Center(6, 0));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        context.EventDispatcher.RegisterEvent(null, (Func<MobTargetEventArgs, ValueTask>)(async targeting =>
        {
            if (!ReferenceEquals(targeting.Mob, bee))
                return;

            entered.TrySetResult();
            await resume.Task;
        }));

        var harvest = HarvestAsync(context, player);
        await entered.Task;
        try
        {
            switch (change)
            {
                case "removed":
                    await bee.RemoveAsync();
                    break;
                case "transferred":
                    bee.Level = destination.World;
                    break;
                case "unregistered":
                    Assert.True(context.World.RemoveEntity(bee, transferring: false));
                    break;
                case "dead":
                    bee.Health = 0;
                    break;
                case "no-ai":
                    bee.AiEnabled = false;
                    break;
            }
        }
        finally
        {
            resume.TrySetResult();
            await harvest;
        }

        Assert.Null(bee.Target);
        Assert.Equal(0, bee.AngerTicks);
        Assert.False(bee.HasHarvestTarget);
    }

    [Theory(Timeout = TestServerFactory.TestTimeout)]
    [InlineData(EntityType.Phantom, "removed")]
    [InlineData(EntityType.Phantom, "transferred")]
    [InlineData(EntityType.Phantom, "unregistered")]
    [InlineData(EntityType.Phantom, "player-left")]
    [InlineData(EntityType.Pillager, "removed")]
    [InlineData(EntityType.Pillager, "transferred")]
    [InlineData(EntityType.Pillager, "unregistered")]
    public async Task ACompletedTargetEventCannotAssignATargetThatLeft(EntityType type, string change)
    {
        await using var context = CreateServer("target-left");
        await using var destination = CreateServer("target-destination");
        var mob = (Mob)context.World.SpawnEntity(Center(0, 0), type);
        ILiving prey = change == "player-left"
            ? Player(context, Center(3, 0))
            : (Mob)context.World.SpawnEntity(Center(3, 0), EntityType.Pig);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pause = true;
        context.EventDispatcher.RegisterEvent(null, (Func<MobTargetEventArgs, ValueTask>)(async targeting =>
        {
            if (!ReferenceEquals(targeting.Mob, mob) || !pause)
                return;

            entered.TrySetResult();
            await resume.Task;
        }));

        var targeting = mob.SetTargetAsync(prey, TargetReason.Custom).AsTask();
        await entered.Task;
        try
        {
            switch (change)
            {
                case "removed":
                    await prey.RemoveAsync();
                    break;
                case "transferred":
                    ((Entity)prey).Level = destination.World;
                    break;
                case "unregistered":
                    Assert.True(context.World.RemoveEntity(prey, transferring: false));
                    break;
                case "player-left":
                    Assert.True(context.World.TryRemovePlayer((IPlayer)prey));
                    break;
            }
        }
        finally
        {
            resume.TrySetResult();
        }

        Assert.False(await targeting);
        Assert.Null(mob.Target);

        // The same shared path still commits a resident target once the handler resumes without invalidating it.
        pause = false;
        var replacement = (Mob)context.World.SpawnEntity(Center(-3, 0), EntityType.Pig);
        Assert.True(await mob.SetTargetAsync(replacement, TargetReason.Custom));
        Assert.Same(replacement, mob.Target);
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task RemovingAMobAfterRemovingItsTargetGoalDropsThePendingTarget()
    {
        await using var context = CreateServer("removed-goal-cleanup");
        var (mob, prey) = await StartNearestAsync(context);
        var seen = Record(context, _ => false);

        Assert.True(mob.TargetGoals.Remove("test:nearest"));
        Assert.Same(prey, mob.Target);
        await mob.RemoveAsync();

        Assert.Null(mob.Target);
        Assert.Empty(seen);
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task NoAiCleanupDropsTheTargetWithoutACancellableEvent()
    {
        await using var context = CreateServer("no-ai-cleanup");
        var (mob, prey) = await StartNearestAsync(context);
        var seen = Record(context, targeting => targeting.Reason == TargetReason.Forgotten);

        mob.AiEnabled = false;
        await mob.TickAsync();

        Assert.Null(mob.Target);
        Assert.Empty(seen);
        Assert.False(mob.TargetGoals.IsExecuting);

        mob.AiEnabled = true;
        await mob.TargetGoals.TickAsync();
        Assert.Same(prey, mob.Target);
    }

    private static async Task<(Zombie Mob, Mob Prey)> StartNearestAsync(RealServerContext context)
    {
        var mob = new Zombie
        {
            Level = context.World,
            Position = Center(0, 0),
            EntityId = Server.GetNextEntityId(),
            Random = new AlwaysSelects()
        };
        context.World.SpawnEntity(mob);
        var prey = (Mob)context.World.SpawnEntity(Center(3, 0), EntityType.Pig);
        mob.TargetGoals.Clear();
        mob.ActionGoals.Clear();
        var nearest = new NearestAttackableTargetGoal(mob, target => ReferenceEquals(target, prey), false);
        mob.TargetGoals.Add(2, "test:nearest", nearest);
        await mob.TargetGoals.TickAsync();
        Assert.Same(prey, mob.Target);
        return (mob, prey);
    }

    private sealed class RemovingTargetGoal(Mob mob) : MobGoal
    {
        public override GoalControls Controls => GoalControls.Target;

        public override bool CanStart() => true;

        public override ValueTask StartAsync() => mob.RemoveAsync();
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task ThePluginHurtByFactoryTakesAlertsAndExceptions()
    {
        await using var context = CreateServer("factory");
        var zombie = (Mob)context.World.SpawnEntity(Center(0, 0), EntityType.Zombie);
        var ally = (Mob)context.World.SpawnEntity(Center(4, 0), EntityType.Zombie);
        var husk = (Mob)context.World.SpawnEntity(Center(-4, 0), EntityType.Husk);
        var pig = (Mob)context.World.SpawnEntity(Center(0, 3), EntityType.Pig);
        var vanilla = new AiBuilder(zombie).Vanilla;

        // An ignored attacker isn't targeted.
        await zombie.DamageAsync(pig, 1);
        Assert.False(vanilla.HurtByTarget(alertOthers: true, ignoreDamageFrom: [EntityType.Pig]).CanStart());

        // Without alerts, no one else turns on the pig.
        await StartAsync(vanilla.HurtByTarget(alertOthers: false));
        Assert.Same(pig, zombie.AttackTarget);
        Assert.Null(ally.AttackTarget);
        Assert.Null(husk.AttackTarget);

        // Alerting only husks, the husk does and the zombie beside it doesn't.
        zombie.AttackTarget = null;
        await zombie.DamageAsync(pig, 1);
        await StartAsync(vanilla.HurtByTarget(alertOthers: true, alerted: [EntityType.Husk]));
        Assert.Null(ally.AttackTarget);
        Assert.Same(pig, husk.AttackTarget);

        // The parameterless factory still alerts the mob's own type.
        zombie.AttackTarget = null;
        husk.AttackTarget = null;
        await zombie.DamageAsync(pig, 1);
        await StartAsync(vanilla.HurtByTarget());
        Assert.Same(pig, ally.AttackTarget);
        Assert.Null(husk.AttackTarget);
    }

    [Fact]
    public void AnExistingVanillaGoalsImplementerUsesTheDocumentedFallback()
    {
        // Compile a third-party implementation with only the original members. This checks source compatibility
        // and then invokes the default member through the interface on the loaded implementation.
        const string source = """
            using System;
            using Obsidian.API;
            using Obsidian.API.AI;

            public sealed class LegacyGoals(MobGoal goal) : IVanillaGoals
            {
                public MobGoal Float() => throw new NotSupportedException();
                public MobGoal MeleeAttack(float speed = 1) => throw new NotSupportedException();
                public MobGoal RandomStroll(float speed = 1) => throw new NotSupportedException();
                public MobGoal LookAtPlayer(float range = 8) => throw new NotSupportedException();
                public MobGoal RandomLookAround() => throw new NotSupportedException();
                public MobGoal Panic(float speed = 1.25f) => throw new NotSupportedException();
                public MobGoal HurtByTarget() => goal;
                public MobGoal NearestTarget<T>(bool mustSee = true) where T : class, ILiving =>
                    throw new NotSupportedException();
            }
            """;
        var framework = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator);
        var references = framework.Append(typeof(IVanillaGoals).Assembly.Location).Distinct()
            .Select(path => MetadataReference.CreateFromFile(path));
        var compilation = CSharpCompilation.Create(
            "LegacyVanillaGoals",
            [CSharpSyntaxTree.ParseText(source)],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var assembly = new MemoryStream();
        var result = compilation.Emit(assembly);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));

        var type = Assembly.Load(assembly.ToArray()).GetType("LegacyGoals")!;
        var goal = new FallbackGoal();
        var legacy = (IVanillaGoals)Activator.CreateInstance(type, goal)!;

        Assert.Same(goal, legacy.HurtByTarget());
        Assert.Same(goal, legacy.HurtByTarget(false, [EntityType.Pig], [EntityType.Zombie]));
    }

    private sealed class FallbackGoal : MobGoal
    {
        public override bool CanStart() => false;
    }

    private static async Task StartAsync(MobGoal goal)
    {
        Assert.True(goal.CanStart());
        await goal.StartAsync();
    }

    private static async Task TickAsync(Mob mob, int ticks)
    {
        for (var tick = 0; tick < ticks; tick++)
            await mob.TickAsync();
    }

    private static void PrepareHive(World world)
    {
        var block = BlocksRegistry.Beehive.WithProperty("facing", "south").WithProperty("honey_level", 5);
        world.BlockUpdates.SetBlock(origin, block, Quiet);
        var hive = Assert.IsType<DataBlockEntity>(world.GetResidentBlockEntity(origin));
        hive.Set(new NbtList(NbtTagType.Compound, "bees")
        {
            new NbtCompound
            {
                new NbtCompound("entity_data") { new NbtTag<string>("id", "minecraft:bee") },
                new NbtTag<int>("ticks_in_hive", 0),
                new NbtTag<int>("min_ticks_in_hive", 600)
            }
        });
    }

    private static async Task HarvestAsync(RealServerContext context, Entities.Player player)
    {
        var world = context.World;
        player.Inventory.SetItem(36, new ItemStack(ItemsRegistry.Shears, 1));
        var use = new BlockUse
        {
            Server = context.Server,
            Level = world,
            Player = player,
            Position = origin,
            Block = world.BlockUpdates.GetBlock(origin),
            BlockEntity = world.GetResidentBlockEntity(origin),
            Face = BlockFace.South,
            Cursor = new VectorD(0.5, 0.5, 0.5),
            Hand = InteractionHand.MainHand,
            HandSlot = player.CurrentHeldItemSlot,
            Item = player.GetHeldItem(),
            UsedItem = player.GetHeldItem() is ItemStack item ? new ItemStack(item, item.Count) : null,
            Sequence = 1
        };

        var behavior = BlocksRegistry.GetUseItemOnBehavior(use.Block.RegistryId);
        Assert.NotNull(behavior);
        Assert.Equal(UseResult.Success, await behavior.UseItemOnAsync(use));
        await world.RunQueuedEntityActionsAsync();
    }

    private static Entities.Player Player(RealServerContext context, VectorD position)
    {
        var player = TestServerFactory.CreateConnectedPlayer(context.Server, context.World, "Harvester", position);
        context.World.TryAddPlayer(player);
        player.GameMode = GameMode.Survival;
        return player;
    }

    private static VectorD Center(int x, int y) => new(origin.X + x + 0.5, origin.Y + y, origin.Z + 0.5);

    private static RealServerContext CreateServer(string name)
    {
        var context = TestServerFactory.CreateServer($"target-events-{name}-{Guid.NewGuid():N}");
        var world = context.World;
        for (var x = -1; x <= 5; x++)
        {
            for (var z = -1; z <= 1; z++)
                world.LoadRegionByChunk(x, z).SetChunk(new Chunk(x, z, world.MinY, world.Height, ChunkGenStage.full));
        }

        return context;
    }

    // Records every target event, cancelling those the filter picks.
    private static List<MobTargetEventArgs> Record(RealServerContext context, Func<MobTargetEventArgs, bool> cancel)
    {
        var seen = new List<MobTargetEventArgs>();
        context.EventDispatcher.RegisterEvent(null, (Func<MobTargetEventArgs, ValueTask>)(targeting =>
        {
            seen.Add(targeting);
            if (cancel(targeting))
                targeting.Cancel();

            return ValueTask.CompletedTask;
        }));

        return seen;
    }
}
