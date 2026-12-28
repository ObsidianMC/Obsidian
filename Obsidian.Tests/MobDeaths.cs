using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Obsidian.API;
using Obsidian.Entities;
using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.Tests.Fakes;
using Obsidian.WorldData;
using Xunit;

namespace Obsidian.Tests;

/// <summary>
/// What a mob's death sends the players watching it, and that callers killing it together run one death.
/// </summary>
public sealed class MobDeaths
{
    private static readonly VectorD Spot = new(8, 64, 8);

    [Theory(Timeout = TestServerFactory.TestTimeout)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WatchersAreSentTheDyingPose(bool killedByDamage)
    {
        await using var context = TestServerFactory.CreateServer($"dying-pose-{Guid.NewGuid():N}");
        WorldBlockEntities.AddEmptyChunk(context.World);
        var viewer = TestServerFactory.CreateConnectedPlayer(context.Server, context.World, "DeathWatcher", Spot);
        await TestServerFactory.JoinConnectedPlayerAsync(context.Server, viewer);
        viewer.LoadedChunks.Add(0L);
        var pig = AddMob(context.World, new Pig { Level = context.World });

        // The pose the pig has each time its data is sent.
        var sentPoses = new List<Pose>();
        ((TestClient)viewer.Client).BeforeSend = packet =>
        {
            if (packet is SetEntityDataPacket data && data.EntityId == pig.EntityId)
                sentPoses.Add(pig.Pose);
        };

        if (killedByDamage)
            await pig.DamageAsync(pig, 1000);
        else
            await pig.KillAsync(pig);

        Assert.False(pig.Alive);
        Assert.NotEmpty(sentPoses);
        Assert.Equal(Pose.Dying, sentPoses[^1]);
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task CallersKillingAMobTogetherRunItsDeathOnce()
    {
        await using var context = TestServerFactory.CreateServer($"concurrent-deaths-{Guid.NewGuid():N}");
        WorldBlockEntities.AddEmptyChunk(context.World);

        // Enough mobs that two callers meet in the death check of some.
        var mobs = new CountingMob[2000];
        for (var index = 0; index < mobs.Length; index++)
            mobs[index] = AddMob(context.World, new CountingMob { Level = context.World });

        using var together = new Barrier(2);
        await Task.WhenAll(
            Task.Factory.StartNew(KillAll, TaskCreationOptions.LongRunning),
            Task.Factory.StartNew(KillAll, TaskCreationOptions.LongRunning));

        Assert.All(mobs, mob => Assert.Equal(1, mob.Deaths));

        void KillAll()
        {
            foreach (var mob in mobs)
            {
                together.SignalAndWait();
                mob.KillAsync(mob).AsTask().GetAwaiter().GetResult();
            }
        }
    }

    private static TMob AddMob<TMob>(World world, TMob mob) where TMob : Mob
    {
        mob.EntityId = Obsidian.Server.GetNextEntityId();
        mob.Position = Spot;
        Assert.True(world.TryAddEntity(mob));
        return mob;
    }

    private sealed class CountingMob : Slime
    {
        private int deaths;

        public int Deaths => this.deaths;

        protected override ValueTask OnDeathAsync(IEntity source)
        {
            Interlocked.Increment(ref this.deaths);
            return default;
        }
    }
}
