using System;
using System.Threading.Tasks;
using Obsidian.API;
using Obsidian.API.Inventory;
using Obsidian.API.Registries;
using Obsidian.Entities;
using Obsidian.Nbt;
using Obsidian.Net;
using Obsidian.Tests.Fakes;
using Obsidian.WorldData;
using Xunit;

namespace Obsidian.Tests;

/// <summary>
/// Tags a merchant's save holds only once, or only for a while: those of Obsidian's older saves, and a sleeper's bed.
/// Once read, they don't come back with a later save.
/// </summary>
public sealed class MerchantSaves
{
    [Theory]
    [InlineData("villager")]
    [InlineData("wandering_trader")]
    public async Task OldOffersAreSavedInTheNewFormAlone(string type)
    {
        await using var context = CreateServer();
        var old = OldSave(type);
        old.Set(OldOffers());

        var saved = Reload(old, context.World);

        Assert.False(saved.HasTag("ObsidianOffers"));
        var offer = Assert.Single(MerchantOffers.Read(saved));
        Assert.Equal(3, offer.UsedCount);

        // A use after the first save counts from then on.
        offer.UsedCount++;
        saved.Set(MerchantOffers.ToNbt([offer]));

        var savedAgain = Reload(saved, context.World);
        Assert.Equal(4, Assert.Single(MerchantOffers.Read(savedAgain)).UsedCount);
    }

    [Fact]
    public async Task OffersClearedAfterLoadingStayCleared()
    {
        await using var context = CreateServer();
        var old = OldSave("villager");
        old.Set(OldOffers());
        var withOffers = Reload(old, context.World);
        Assert.True(withOffers.HasTag("Offers"));

        // A villager that loses its profession loses its offers with it.
        var villager = Load<Villager>(withOffers, context.World);
        villager.ChangeProfession(villager.VillagerProfession + 1);
        var saved = EntityNbt.Save(villager)!;

        Assert.False(saved.HasTag("Offers"));
    }

    [Fact]
    public async Task AnOldRestockDayStartsTheCountOverOnce()
    {
        await using var context = CreateServer();
        var old = OldSave("villager");
        old.Set(new NbtTag<int>("ObsidianRestockDay", 3));
        old.Set(new NbtTag<int>("RestocksToday", 2));
        old.Set(new NbtTag<long>("LastRestock", 50_000));

        var villager = Load<Villager>(old, context.World);
        Assert.Equal(0, villager.RestocksToday);
        Assert.Equal(0, villager.LastRestock);

        villager.Restock();
        var saved = EntityNbt.Save(villager)!;
        Assert.False(saved.HasTag("ObsidianRestockDay"));

        var reloaded = Load<Villager>(saved, context.World);
        Assert.Equal(1, reloaded.RestocksToday);
        Assert.Equal(villager.LastRestock, reloaded.LastRestock);
    }

    [Fact]
    public async Task AVillagerWokenAfterLoadingStaysAwake()
    {
        await using var context = CreateServer();
        var asleep = OldSave("villager");
        asleep.Set(new NbtArray<int>("sleeping_pos", [8, 70, 8]));

        var villager = Load<Villager>(asleep, context.World);
        Assert.True(villager.IsAsleep);
        Assert.True(EntityNbt.Save(villager)!.HasTag("sleeping_pos"));

        villager.StopSleeping();
        var saved = EntityNbt.Save(villager)!;

        Assert.False(saved.HasTag("sleeping_pos"));
        Assert.False(Load<Villager>(saved, context.World).IsAsleep);
    }

    private static RealServerContext CreateServer()
    {
        var context = TestServerFactory.CreateServer($"merchant-saves-{Guid.NewGuid():N}");
        WorldBlockEntities.AddEmptyChunk(context.World);
        return context;
    }

    private static NbtCompound OldSave(string type) => new()
    {
        new NbtTag<string>("id", $"minecraft:{type}"),
        EntityNbt.DoubleList("Pos", new VectorD(8.5, 70, 8.5)),
        new NbtTag<float>("Health", 20)
    };

    // One offer, an emerald for an apple, in the form from before costs kept components.
    private static NbtList OldOffers()
    {
        using var output = new NetworkBuffer();
        output.WriteItemStack(new ItemStack(ItemsRegistry.Apple));

        return new NbtList(NbtTagType.Compound, "ObsidianOffers")
        {
            new NbtCompound
            {
                new NbtArray<byte>("Output", output.ToArray()),
                new NbtTag<int>("FirstId", ItemsRegistry.Emerald.Id),
                new NbtTag<int>("FirstCount", 1),
                new NbtTag<int>("SecondId", ItemsRegistry.Air.Id),
                new NbtTag<int>("SecondCount", 0),
                new NbtTag<int>("MaxUses", 12),
                new NbtTag<int>("Uses", 3),
                new NbtTag<int>("Xp", 1),
                new NbtTag<int>("Demand", 0),
                new NbtTag<int>("Discount", 0)
            }
        };
    }

    private static T Load<T>(NbtCompound saved, World world) where T : Entity =>
        Assert.IsType<T>(EntityNbt.Load(saved, world));

    private static NbtCompound Reload(NbtCompound saved, World world) =>
        EntityNbt.Save(EntityNbt.Load(saved, world)!)!;
}
