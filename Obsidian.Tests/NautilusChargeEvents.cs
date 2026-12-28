#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Obsidian.API;
using Obsidian.API.AI;
using Obsidian.API.ChunkData;
using Obsidian.API.Events;
using Obsidian.API.Inventory;
using Obsidian.API.Registries;
using Obsidian.Entities;
using Obsidian.Entities.AI;
using Obsidian.Registries;
using Obsidian.Tests.Fakes;
using Obsidian.WorldData;
using Xunit;

namespace Obsidian.Tests;

/// <summary>
/// What a nautilus's charge does when a plugin's event handler steps in during its hit or at its end, and that a zombie
/// nautilus spawns outside the build height. A zoglin is what gets hit, as it asks plugins about its attacker during
/// the hit itself.
/// </summary>
public sealed class NautilusChargeEvents
{
    // Enough ticks for anything a test waits for; a test that gets there fails.
    private const int TickLimit = 100;

    // Enough feedings for a one in three chance of taming.
    private const int FeedLimit = 200;

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task ATargetSetDuringTheHitOutlastsTheCharge()
    {
        await using var context = TestServerFactory.CreateServer($"nautilus-charge-{Guid.NewGuid():N}");
        FillWithWater(context.World);
        var nautilus = Spawn(new Nautilus { Level = context.World }, 4.5);
        var victim = Spawn(new Zoglin { Level = context.World }, 9.5);
        var other = Spawn(new Pufferfish { Level = context.World }, 12.5);
        await nautilus.SetTargetAsync(victim, TargetReason.NearestTarget);

        var hit = false;
        var asked = new List<(ILiving? Target, TargetReason Reason)>();
        OnTarget(context, async targeting =>
        {
            if (ReferenceEquals(targeting.Mob, nautilus))
                asked.Add((targeting.Target, targeting.Reason));

            if (ReferenceEquals(targeting.Mob, victim) && !hit)
            {
                hit = true;
                await nautilus.SetTargetAsync(other, TargetReason.Custom);
            }
        });

        await TickUntilAsync(nautilus, () => hit);

        // The charge's behaviour stops, and rests, once more on the tick after the hit.
        await nautilus.TickAsync();

        Assert.Equal([(other, TargetReason.Custom)], asked);
        Assert.Same(other, nautilus.Target);
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task ANautilusRemovedDuringTheHitDoesNothingMore()
    {
        foreach (var remove in (bool[])[false, true])
        {
            await using var context = TestServerFactory.CreateServer($"nautilus-charge-{Guid.NewGuid():N}");
            FillWithWater(context.World);
            var nautilus = Spawn(new Nautilus { Level = context.World }, 4.5);
            var victim = Spawn(new Zoglin { Level = context.World }, 9.5);
            await nautilus.SetTargetAsync(victim, TargetReason.NearestTarget);

            VectorD? motionInHit = null;
            OnTarget(context, async targeting =>
            {
                if (!ReferenceEquals(targeting.Mob, victim) || motionInHit is not null)
                    return;

                motionInHit = victim.Motion;
                if (remove)
                    await nautilus.RemoveAsync();
            });

            await TickUntilAsync(nautilus, () => motionInHit is not null);

            // A nautilus that stayed pushes its victim, so the check for one that left can fail.
            Assert.Equal(remove, victim.Motion == motionInHit);
            Assert.Equal(!remove, nautilus.MemoryStore.Has(VanillaMemories.ChargeCooldownTicks));
        }
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task ANautilusRemovedInAnUnloadedRegionDoesNotPushItsVictim()
    {
        await using var context = TestServerFactory.CreateServer($"nautilus-charge-{Guid.NewGuid():N}");
        FillWithWater(context.World);
        var nautilus = Spawn(new Nautilus { Level = context.World }, 4.5);
        var victim = Spawn(new Zoglin { Level = context.World }, 9.5);
        var unloaded = new VectorD(1024.5, 64, 4.5);
        Assert.Null(context.World.GetRegionForLocation(unloaded));
        await nautilus.SetTargetAsync(victim, TargetReason.NearestTarget);

        VectorD? motionInHit = null;
        OnTarget(context, async targeting =>
        {
            if (!ReferenceEquals(targeting.Mob, victim) || motionInHit is not null)
                return;

            motionInHit = victim.Motion;
            nautilus.Position = unloaded;
            await nautilus.RemoveAsync();
        });

        await TickUntilAsync(nautilus, () => motionInHit is not null);

        Assert.True(nautilus.IsRemoved);
        Assert.Equal(motionInHit, victim.Motion);
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task SpawnUpdatesFollowRangeOutsideTheLevelRandomLock()
    {
        await using var context = TestServerFactory.CreateServer($"nautilus-spawn-{Guid.NewGuid():N}");
        var nautilus = new SpawnLockNautilus { Level = context.World };

        nautilus.InitializeAi();

        Assert.False(nautilus.HeldGrowthRandomInCallback);
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task TamingAZombieNautilusForgetsItsTargetThroughTheEvent()
    {
        foreach (var cancel in (bool[])[false, true])
        {
            await using var context = TestServerFactory.CreateServer($"nautilus-charge-{Guid.NewGuid():N}");
            FillWithWater(context.World);
            var nautilus = Spawn(new ZombieNautilus { Level = context.World }, 4.5);
            var prey = Spawn(new Pufferfish { Level = context.World }, 9.5);
            await TameAsync(context, nautilus);
            await nautilus.SetTargetAsync(prey, TargetReason.Custom);

            var asked = new List<(ILiving? Target, TargetReason Reason)>();
            OnTarget(context, targeting =>
            {
                asked.Add((targeting.Target, targeting.Reason));
                if (cancel)
                    targeting.Cancel();

                return ValueTask.CompletedTask;
            });

            await TickUntilAsync(nautilus, () => asked.Count > 0 || nautilus.Target is null);

            Assert.Equal([(null, TargetReason.Forgotten)], asked);
            Assert.Same(cancel ? prey : null, nautilus.Target);
        }
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task AZombieNautilusSpawnsOutsideTheBuildHeight()
    {
        await using var context = TestServerFactory.CreateServer($"nautilus-charge-{Guid.NewGuid():N}");
        FillWithWater(context.World);

        foreach (var y in (double[])[-5000, -65, 320, 5000])
        {
            var nautilus = new ZombieNautilus { Level = context.World, Position = new VectorD(4.5, y, 4.5) };

            Assert.Null(Record.Exception(() => nautilus.InitializeAi()));
        }
    }

    private static void OnTarget(RealServerContext context, Func<MobTargetEventArgs, ValueTask> handler) =>
        context.EventDispatcher.RegisterEvent(null, handler);

    // Ticks the nautilus to the end of the first tick that brings the condition about.
    private static async Task TickUntilAsync(Nautilus nautilus, Func<bool> done)
    {
        for (var tick = 0; tick < TickLimit && !done(); tick++)
        {
            await nautilus.TickAsync();
        }

        Assert.True(done());
    }

    private static async Task TameAsync(RealServerContext context, Nautilus nautilus)
    {
        var player = TestServerFactory.CreateConnectedPlayer(
            context.Server,
            context.World,
            "Tamer",
            new VectorD(4.5, 64, 6.5));
        player.GameMode = GameMode.Creative;
        player.Health = 20;
        var food = ItemsRegistry.Get(TagsRegistry.Item.NautilusTamingItems.Entries.First());
        player.Inventory.SetItem(player.CurrentHeldItemSlot, new ItemStack(food, 64));

        for (var feeding = 0; feeding < FeedLimit && nautilus.Owner == Guid.Empty; feeding++)
        {
            await nautilus.FeedAsync(player, InteractionHand.MainHand, secondaryAction: false);
        }

        Assert.Equal(player.Uuid, nautilus.Owner);
    }

    // Adds a mob in the water; all but the nautiluses hold still.
    private static T Spawn<T>(T mob, double x) where T : Mob
    {
        mob.EntityId = 2000 + (int)x;
        mob.Position = new VectorD(x, 64, 4.5);
        Assert.True(((World)mob.Level).TrySpawnEntity(mob));
        mob.AiEnabled = mob is Nautilus;
        return mob;
    }

    private static void FillWithWater(World world)
    {
        var chunk = new Chunk(0, 0);
        for (var x = 0; x < 16; x++)
        {
            for (var z = 0; z < 16; z++)
            {
                for (var y = 60; y < 70; y++)
                {
                    chunk.SetBlock(x, y, z, BlocksRegistry.Water);
                }
            }
        }

        chunk.SetChunkStatus(ChunkGenStage.full);
        world.LoadRegionByChunk(0, 0).SetChunk(chunk);
    }

    private sealed class SpawnLockNautilus : Nautilus
    {
        public bool? HeldGrowthRandomInCallback { get; private set; }

        protected override void OnAttributeChanged(string name)
        {
            if (name is "minecraft:follow_range" or "minecraft:generic.follow_range")
                HeldGrowthRandomInCallback = Monitor.IsEntered(((World)Level).GrowthRandom);

            base.OnAttributeChanged(name);
        }
    }
}
