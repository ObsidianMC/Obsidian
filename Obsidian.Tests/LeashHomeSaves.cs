using System;
using System.Threading.Tasks;
using Obsidian.API;
using Obsidian.Entities;
using Obsidian.Entities.Factories;
using Obsidian.Nbt;
using Obsidian.Tests.Fakes;
using Xunit;

namespace Obsidian.Tests;

/// <summary>
/// A mob's lead and home saved and loaded again: a lead or home the mob lost after loading stays lost on its next save.
/// </summary>
public sealed class LeashHomeSaves
{
    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task ALeadAndHomeDroppedAfterLoadingAreNotSavedAgain()
    {
        await using var context = TestServerFactory.CreateServer($"leash-home-saves-{Guid.NewGuid():N}");
        var loaded = new NbtCompound
        {
            new NbtArray<int>("leash", [3, 64, 1]),
            new NbtTag<int>("home_radius", 5),
            new NbtArray<int>("home_pos", [3, 64, 1])
        };

        var cow = Assert.IsType<Cow>(EntitySpawner.CreateMob(context.World, EntityType.Cow));
        cow.ReadNbt(loaded);
        Assert.True(cow.HasHome);
        Assert.Equal(5, cow.HomeRadius);

        // Taking the lead off forgets the home with it.
        cow.DropLeash(false);
        Assert.False(cow.HasHome);

        var saved = new NbtCompound();
        cow.WriteNbt(saved);

        Assert.False(saved.TryGetTag<INbtTag>("leash", out _));
        Assert.False(saved.TryGetTag<INbtTag>("home_radius", out _));
        Assert.False(saved.TryGetTag<INbtTag>("home_pos", out _));

        var restored = Assert.IsType<Cow>(EntitySpawner.CreateMob(context.World, EntityType.Cow));
        restored.ReadNbt(saved);
        Assert.False(restored.HasHome);
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task ALeadWhoseFenceIsGoneTakesTheSavedHomeWithIt()
    {
        await using var context = TestServerFactory.CreateServer($"leash-fence-gone-{Guid.NewGuid():N}");
        var loaded = new NbtCompound
        {
            new NbtArray<int>("leash", [3, 64, 1]),
            new NbtTag<int>("home_radius", 5),
            new NbtArray<int>("home_pos", [3, 64, 1])
        };

        var cow = Assert.IsType<Cow>(EntitySpawner.CreateMob(context.World, EntityType.Cow));
        cow.ReadNbt(loaded);
        Assert.True(cow.HasHome);

        // No fence stands at the saved position, so the lead drops on the first leash tick.
        cow.TickLeash();

        Assert.Null(cow.LeashHolder);
        Assert.False(cow.HasHome);
        var saved = new NbtCompound();
        cow.WriteNbt(saved);
        Assert.False(saved.TryGetTag<INbtTag>("leash", out _));
        Assert.False(saved.TryGetTag<INbtTag>("home_radius", out _));
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task AHomeClearedAfterLoadingIsNotSavedAgain()
    {
        await using var context = TestServerFactory.CreateServer($"home-saves-{Guid.NewGuid():N}");
        var loaded = new NbtCompound
        {
            new NbtTag<int>("home_radius", 5),
            new NbtArray<int>("home_pos", [3, 64, 1])
        };

        var cow = Assert.IsType<Cow>(EntitySpawner.CreateMob(context.World, EntityType.Cow));
        cow.ReadNbt(loaded);
        Assert.True(cow.HasHome);

        cow.ClearHome();

        var saved = new NbtCompound();
        cow.WriteNbt(saved);

        Assert.False(saved.TryGetTag<INbtTag>("home_radius", out _));
        Assert.False(saved.TryGetTag<INbtTag>("home_pos", out _));
    }
}
