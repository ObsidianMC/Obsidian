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
        var offers = MerchantOffers.Read(saved);

        Assert.False(saved.HasTag("ObsidianOffers"));
        var offer = Assert.Single(offers);
        Assert.Equal(3, offer.UsedCount);

        // A use after the first save counts from then on.
        offer.UsedCount++;
        var usedOffers = MerchantOffers.ToNbt([offer]);
        saved.Set(usedOffers);

        var savedAgain = Reload(saved, context.World);
        var offersAgain = MerchantOffers.Read(savedAgain);

        var offerAgain = Assert.Single(offersAgain);
        Assert.Equal(4, offerAgain.UsedCount);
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
    public async Task OffersKeptFromACureGoWithTheProfession()
    {
        await using var context = CreateServer();
        var old = OldSave("villager");
        old.Set(OldOffers());
        var offers = MerchantOffers.Read(old);

        // A cure hands the villager the zombie villager's saved offers unread.
        var plain = OldSave("villager");
        var villager = Load<Villager>(plain, context.World);
        var inherited = MerchantOffers.ToNbt(offers);
        villager.UnmodeledData.Add(inherited);

        villager.ChangeProfession(villager.VillagerProfession + 1);
        var saved = EntityNbt.Save(villager)!;

        Assert.False(saved.HasTag("Offers"));
    }

    [Fact]
    public async Task OffersSavedWithNoLevelUnlockedAreKept()
    {
        await using var context = CreateServer();
        var old = OldSave("villager");
        old.Set(OldOffers());
        var offers = MerchantOffers.Read(old);

        // What a cured villager is saved with before anything asks for its trades: the zombie villager's offers,
        // and no level of them unlocked.
        var cured = OldSave("villager");
        cured.Set(MerchantOffers.ToNbt(offers));
        cured.Set(new NbtTag<int>("ObsidianTradingLevel", 0));

        var saved = Reload(cured, context.World);
        var savedAgain = Reload(saved, context.World);
        var offersAgain = MerchantOffers.Read(savedAgain);

        var offer = Assert.Single(offersAgain);
        Assert.Equal(3, offer.UsedCount);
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
        var savedAsleep = EntityNbt.Save(villager)!;

        Assert.True(villager.IsAsleep);
        Assert.True(savedAsleep.HasTag("sleeping_pos"));

        villager.StopSleeping();
        var saved = EntityNbt.Save(villager)!;
        var reloaded = Load<Villager>(saved, context.World);

        Assert.False(saved.HasTag("sleeping_pos"));
        Assert.False(reloaded.IsAsleep);
    }

    [Fact]
    public async Task GossipIsSavedOnceAndForgottenGossipStaysForgotten()
    {
        await using var context = CreateServer();
        var target = Guid.NewGuid();
        var old = OldSave("villager");
        old.Set(SavedGossips(target, ("minor_negative", 25), ("trading", 10)));

        var villager = Load<Villager>(old, context.World);
        Assert.Equal(-15, villager.Gossips.ReputationOf(target));

        villager.Gossips.Add(target, GossipType.Trading, 2);
        villager.Gossips.Add(target, GossipType.MinorNegative, -25);
        var saved = EntityNbt.Save(villager)!;
        var reloaded = Load<Villager>(saved, context.World);

        var only = Assert.Single(reloaded.Gossips.Entries);
        Assert.Equal(new Gossip(target, GossipType.Trading, 12), only);

        reloaded.Gossips.Add(target, GossipType.Trading, -12);
        var savedAgain = EntityNbt.Save(reloaded)!;

        Assert.True(savedAgain.TryGetTag<NbtList>("Gossips", out var none));
        Assert.Empty(none);
    }

    [Fact]
    public async Task ACureHandsOverTheGossip()
    {
        await using var context = CreateServer();
        var target = Guid.NewGuid();
        var infected = OldSave("zombie_villager");
        infected.Set(SavedGossips(target, ("major_positive", 20)));

        // The zombie villager keeps the gossip among the tags it doesn't read, which a cure hands to the villager.
        var zombie = Load<ZombieVillager>(infected, context.World);
        var plain = OldSave("villager");
        var villager = Load<Villager>(plain, context.World);
        villager.UnmodeledData = zombie.UnmodeledData;
        villager.ReadGossips(villager.UnmodeledData);

        Assert.Equal(100, villager.Gossips.ReputationOf(target));

        var saved = EntityNbt.Save(villager)!;
        var reloaded = Load<Villager>(saved, context.World);

        Assert.False(villager.UnmodeledData.HasTag("Gossips"));
        var only = Assert.Single(reloaded.Gossips.Entries);
        Assert.Equal(new Gossip(target, GossipType.MajorPositive, 20), only);
    }

    private static NbtList SavedGossips(Guid target, params (string Type, int Value)[] gossips)
    {
        var saved = new NbtList(NbtTagType.Compound, "Gossips");
        foreach (var (type, value) in gossips)
        {
            saved.Add(new NbtCompound
            {
                new NbtArray<int>("Target", EntityNbt.UuidToInts(target)),
                new NbtTag<string>("Type", type),
                new NbtTag<int>("Value", value)
            });
        }

        return saved;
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

    private static T Load<T>(NbtCompound saved, World world) where T : Entity
    {
        var entity = EntityNbt.Load(saved, world);
        return Assert.IsType<T>(entity);
    }

    private static NbtCompound Reload(NbtCompound saved, World world)
    {
        var entity = EntityNbt.Load(saved, world)!;
        return EntityNbt.Save(entity)!;
    }
}
