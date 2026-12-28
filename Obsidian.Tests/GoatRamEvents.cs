#nullable enable

using System;
using System.Threading;
using System.Threading.Tasks;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.Entities;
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
