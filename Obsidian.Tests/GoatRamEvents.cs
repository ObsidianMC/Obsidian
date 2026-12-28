#nullable enable

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Obsidian.API;
using Obsidian.API.AI;
using Obsidian.API.ChunkData;
using Obsidian.API.Events;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.Entities;
using Obsidian.Entities.AI.Brain;
using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.Registries;
using Obsidian.Tests.Fakes;
using Obsidian.WorldData;
using Xunit;

namespace Obsidian.Tests;

public sealed class GoatRamEvents
{
    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task GoatDrawsUnderTheLevelRandomLockBeforeUpdatingItsAttributes()
    {
        await using var context = TestServerFactory.CreateServer($"goat-spawn-{Guid.NewGuid():N}");
        var goat = new Goat { Level = context.World };
        Assert.True(goat.TryUpdateAttribute("minecraft:attack_damage", 7));
        var followRange = goat.FollowRange;
        var random = new SpawnLockRandom(() => goat.AttackDamage == 7 && goat.FollowRange == followRange);
        context.World.GrowthRandom = random;

        goat.InitializeAi();

        Assert.False(random.DrewOutsideLock);
        Assert.False(random.DrewAfterAttributeUpdate);
        Assert.Equal(2, goat.AttackDamage);
        Assert.NotEqual(followRange, goat.FollowRange);
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task CowUpdatesFollowRangeOutsideTheLevelRandomLock()
    {
        await using var context = TestServerFactory.CreateServer($"cow-spawn-{Guid.NewGuid():N}");
        var cow = new SpawnLockCow { Level = context.World };
        var random = new SpawnLockRandom(() => cow.HeldGrowthRandomInCallback is null);
        context.World.GrowthRandom = random;

        cow.InitializeAi();

        Assert.False(random.DrewOutsideLock);
        Assert.False(random.DrewAfterAttributeUpdate);
        Assert.False(cow.HeldGrowthRandomInCallback);
    }

    [Theory(Timeout = TestServerFactory.TestTimeout)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AGoatKilledOrRemovedDuringTheHitDoesNothingMore(bool remove)
    {
        await CheckRamAsync(interrupt: null);
        await CheckRamAsync(async (goat, victim) =>
        {
            if (remove)
            {
                var unloaded = new VectorD(1024.5, 64, 4.5);
                Assert.Null(((World)goat.Level).GetRegionForLocation(unloaded));
                goat.Position = unloaded;
                await goat.RemoveAsync();
                Assert.True(goat.IsRemoved);
            }
            else
            {
                await goat.KillAsync(victim);
                Assert.False(goat.Alive);
            }

            Assert.Same(goat, ((World)goat.Level).FindEntity(goat.Uuid));
        });
    }

    // The second case resumes after the ram's 200 ticks have run out, where the ram stops without another tick.
    [Theory(Timeout = TestServerFactory.TestTimeout)]
    [InlineData(0)]
    [InlineData(201)]
    public async Task AGoatResumingAiFinishesTheRamWithoutHittingAgain(int ticksAway)
    {
        await using var context = TestServerFactory.CreateServer($"goat-ram-{Guid.NewGuid():N}");
        var (goat, victim) = SpawnRamPair(context.World);
        var victimPosition = victim.Position;
        var startingHealth = victim.Health;
        var hits = 0;
        var motionInHit = VectorD.Zero;
        context.EventDispatcher.RegisterEvent<MobTargetEventArgs>(null, targeting =>
        {
            if (ReferenceEquals(targeting.Mob, victim) && ReferenceEquals(targeting.Target, goat))
            {
                hits++;
                motionInHit = victim.Motion;
                goat.AiEnabled = false;
                targeting.Cancel();
            }

            return ValueTask.CompletedTask;
        });

        StartRamAtContact(goat);
        await goat.TickAsync();

        Assert.False(goat.AiEnabled);
        Assert.Equal(1, hits);
        Assert.Equal(startingHealth - goat.AttackDamage, victim.Health);
        Assert.Equal(motionInHit, victim.Motion);
        Assert.True(goat.MemoryStore.Has(VanillaMemories.RamTarget));
        Assert.False(goat.MemoryStore.Has(VanillaMemories.RamCooldownTicks));

        // Let the victim's hurt immunity expire and put it back in contact before resuming the goat.
        for (var tick = 0; tick < 10; tick++)
        {
            await victim.TickAsync();
        }

        victim.Position = victimPosition;
        victim.Motion = motionInHit;
        context.World.LevelData.GameTime += ticksAway;
        goat.AiEnabled = true;
        await goat.TickAsync();

        Assert.Equal(1, hits);
        Assert.Equal(startingHealth - goat.AttackDamage, victim.Health);
        Assert.Equal(motionInHit, victim.Motion);
        Assert.False(goat.MemoryStore.Has(VanillaMemories.RamTarget));
        Assert.True(goat.MemoryStore.Has(VanillaMemories.RamCooldownTicks));
    }

    private static async Task CheckRamAsync(Func<Goat, Zoglin, ValueTask>? interrupt)
    {
        await using var context = TestServerFactory.CreateServer($"goat-ram-{Guid.NewGuid():N}");
        var (goat, victim) = SpawnRamPair(context.World);

        var observer = TestServerFactory.CreateConnectedPlayer(
            context.Server, context.World, "Observer", new VectorD(4.5, 64, 9.5));
        observer.GameMode = GameMode.Creative;
        Assert.True(context.Server.AddPlayer(observer));
        Assert.True(context.World.TryAddPlayer(observer));
        var client = (TestClient)observer.Client;

        StartRamAtContact(goat);

        VectorD? motionInHit = null;
        context.EventDispatcher.RegisterEvent<MobTargetEventArgs>(null, async targeting =>
        {
            if (!ReferenceEquals(targeting.Mob, victim) || motionInHit is not null)
                return;

            motionInHit = victim.Motion;
            if (interrupt is not null)
                await interrupt(goat, victim);

            client.ClearPackets();
        });

        for (var tick = 0; tick < 10 && motionInHit is null; tick++)
        {
            await goat.TickAsync();
        }

        Assert.NotNull(motionInHit);
        var completed = interrupt is null;
        Assert.Equal(completed, victim.Motion != motionInHit);
        Assert.Equal(completed, goat.MemoryStore.Has(VanillaMemories.RamCooldownTicks));
        Assert.Equal(completed, client.SentPackets.OfType<SetEntityMotionPacket>()
            .Any(packet => packet.EntityId == victim.EntityId));
        Assert.Equal(completed, client.SentPackets.OfType<EntityEventPacket>()
            .Any(packet => packet.EntityId == goat.EntityId && packet.Event == PrepareGoatRamBehavior.RaiseHead));
        Assert.Equal(completed, client.SentPackets.OfType<SoundEntityPacket>()
            .Any(packet => packet.EntityId == goat.EntityId && packet.SoundLocation == goat.GoatSound("ram_impact")));
    }

    private static (Goat Goat, Zoglin Victim) SpawnRamPair(World world)
    {
        LoadFloor(world);
        var goat = new Goat { Level = world, EntityId = 2000, Position = new VectorD(4.5, 64, 4.5) };
        var victim = new Zoglin { Level = world, EntityId = 2001, Position = new VectorD(4.9, 64, 4.5) };
        Assert.True(world.TrySpawnEntity(goat));
        Assert.True(world.TrySpawnEntity(victim));
        victim.AiEnabled = false;
        return (goat, victim);
    }

    private static void StartRamAtContact(Goat goat)
    {
        // Begin at contact so the test exercises the hit and the plugin event.
        goat.MemoryStore.Erase(VanillaMemories.RamCooldownTicks);
        goat.MemoryStore.Set(VanillaMemories.RamTarget, new VectorD(5, 64, 4.5));
        GoatAi.UpdateActivity(goat.Brain!);
    }

    private static void LoadFloor(World world)
    {
        var chunk = new Chunk(0, 0);
        for (var x = 0; x < 16; x++)
        {
            for (var z = 0; z < 16; z++)
            {
                chunk.SetBlock(x, 63, z, BlocksRegistry.Stone);
            }
        }

        chunk.SetChunkStatus(ChunkGenStage.full);
        world.LoadRegionByChunk(0, 0).SetChunk(chunk);
    }

    private sealed class SpawnLockRandom(Func<bool> attributesPending) : LegacyRandomSource(1)
    {
        public bool DrewOutsideLock { get; private set; }
        public bool DrewAfterAttributeUpdate { get; private set; }

        public override int Next(int bits)
        {
            this.DrewOutsideLock |= !Monitor.IsEntered(this);
            this.DrewAfterAttributeUpdate |= !attributesPending();
            return base.Next(bits);
        }
    }

    private sealed class SpawnLockCow : Cow
    {
        public bool? HeldGrowthRandomInCallback { get; private set; }

        protected override void OnAttributeChanged(string name)
        {
            if (name is "minecraft:follow_range" or "minecraft:generic.follow_range")
            {
                this.HeldGrowthRandomInCallback = Monitor.IsEntered(((World)Level).GrowthRandom);
            }

            base.OnAttributeChanged(name);
        }
    }
}
