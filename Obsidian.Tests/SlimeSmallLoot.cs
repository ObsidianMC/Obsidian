using System;
using System.Threading.Tasks;
using Obsidian.API;
using Obsidian.Entities;
using Obsidian.Tests.Fakes;
using Xunit;

namespace Obsidian.Tests;

/// <summary>
/// The obsolete <c>Slime.DropSmallLoot</c>, which plugins' slimes may still override.
/// </summary>
public sealed class SlimeSmallLoot
{
    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task OnlyASizeOneSlimeCallsTheOverrideAndOnce()
    {
        await using var context = TestServerFactory.CreateServer($"slime-small-loot-{Guid.NewGuid():N}");
        WorldBlockEntities.AddEmptyChunk(context.World);

        foreach (var (size, expectedCalls) in new[] { (1, 1), (2, 0) })
        {
            var slime = new PluginSlime
            {
                Level = context.World,
                EntityId = Obsidian.Server.GetNextEntityId(),
                Position = new VectorD(8, 64, 8),
                Size = size
            };
            Assert.True(context.World.TryAddEntity(slime));

            await slime.KillAsync(slime);
            await slime.KillAsync(slime);

            Assert.False(slime.Alive);
            Assert.Equal(expectedCalls, slime.SmallLootCalls);
        }
    }

    private sealed class PluginSlime : Slime
    {
        public int SmallLootCalls { get; private set; }

#pragma warning disable CS0672 // Overrides the obsolete member as an existing plugin does.
        protected override void DropSmallLoot() => this.SmallLootCalls++;
#pragma warning restore CS0672
    }
}
