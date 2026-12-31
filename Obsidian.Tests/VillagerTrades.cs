using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Text.Json;
using Obsidian.API;
using Obsidian.API.Inventory;
using Obsidian.API.Inventory.DataComponents;
using Obsidian.API.Loot;
using Obsidian.API.Registries;
using Obsidian.API.Utilities;
using Obsidian.Entities;
using Obsidian.Nbt;
using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.Tests.Fakes;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Obsidian.Tests.Utilities;
using Obsidian.WorldData;
using Xunit;
using Trades = Obsidian.Entities.VillagerTrades;

namespace Obsidian.Tests;

public sealed class VillagerTrades
{
    // Vanilla 26.3's offers for each merchant of two worlds, merchants in order (TradeFixtures.java).
    private static readonly Lazy<JsonDocument> capture = new(() =>
    {
        var assembly = typeof(Server).Assembly;
        using var stream = assembly.GetManifestResourceStream("Obsidian.Assets.villager-trades-26.3.json")!;
        return JsonDocument.Parse(stream);
    });

    [Fact]
    public void OffersMatchVanillaTradeSetDraws()
    {
        foreach (var world in capture.Value.RootElement.EnumerateArray())
        {
            // The world's merchants share its random sequences, so each continues where the previous one left off.
            var seed = world.GetProperty("seed").GetInt64();
            var sequences = new RandomSequences(seed);

            foreach (var merchant in world.GetProperty("merchants").EnumerateArray())
            {
                var expected = merchant.GetProperty("levels").EnumerateArray()
                    .Select(level => level.EnumerateArray().Select(DescribeCaptured).ToList())
                    .ToList();

                var actual = Draw(merchant, sequences);

                var profession = merchant.GetProperty("profession").GetString();
                Assert.Equal(expected.Count, actual.Count);
                for (var level = 0; level < expected.Count; level++)
                {
                    var label = $"{seed} {profession} level {level + 1}";
                    Assert.Equal(Label(label, expected[level]), Label(label, actual[level]));
                }
            }
        }
    }

    [Fact]
    public void SavedOffersKeepComponentsUsesAndPricesAcrossReloads()
    {
        // Librarian offers sell enchanted books for emeralds and a book; the trader buys a water bottle, a cost with a
        // component. Uses, demand and discount change as the offers are traded.
        var offers = LibrarianOffers(seed: 12345);
        offers.Add(WaterBottleOffer());
        foreach (var (offer, index) in offers.Select((offer, index) => (offer, index)))
        {
            offer.UsedCount = index;
            offer.Demand = index - 2;
            offer.Discount = -index;
            offer.RewardExp = index % 2 == 0;
            offer.IsDisabled = offer.UsedCount >= offer.MaxCount;
        }

        var restored = Reload([.. offers]);

        Assert.Equal(offers.Select(Describe), restored.Select(Describe));
        Assert.Equal(offers.Select(Progress), restored.Select(Progress));
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task PlayerTradeExperienceMatchesVanillaRegardlessOfMobDrops()
    {
        // Every captured trade, with and without mob drops.
        using var stream = typeof(Server).Assembly.GetManifestResourceStream("Obsidian.Assets.merchant-xp-26.3.json")!;
        using var captured = JsonDocument.Parse(stream);
        var cases = Enumerable.Range(0, captured.RootElement.GetArrayLength())
            .SelectMany(index => new[] { (Index: index, MobDrops: false), (Index: index, MobDrops: true) });

        await FixtureCases.AssertAllAsync(
            cases,
            row => $"index={row.Index}, mobDrops={row.MobDrops}",
            row => AssertPlayerTradeExperienceMatchesVanillaRegardlessOfMobDrops(row.Index, row.MobDrops));
    }

    private static async Task AssertPlayerTradeExperienceMatchesVanillaRegardlessOfMobDrops(int index, bool mobDrops)
    {
        await using var context = TestServerFactory.CreateServer($"trade-xp-{Guid.NewGuid():N}");
        WorldBlockEntities.AddEmptyChunk(context.World);
        context.World.LevelData.GameRules["mob_drops"] = mobDrops ? "true" : "false";
        using var stream = typeof(Server).Assembly.GetManifestResourceStream("Obsidian.Assets.merchant-xp-26.3.json")!;
        using var captured = JsonDocument.Parse(stream);
        var row = captured.RootElement[index];
        var random = new CapturedMerchantRandom(row.GetProperty("seed").GetInt64());
        var player = TestServerFactory.CreateConnectedPlayer(context.Server, context.World, "Customer");
        var merchant = await OpenCapturedXpMerchantAsync(context, player, row, random);
        var menu = Assert.IsType<MerchantContainer>(player.OpenedContainer);
        SupplyCosts(player, LastOffers(player).Offers[0]);
        await menu.SelectAsync(0);

        await MenuClicks.ClickAsync(context.Server, player, 2, 0, ClickType.Pickup, StateId(player));
        var awarded = context.World.GetNonPlayerEntitiesInRange(player.Position, 4)
            .OfType<ExperienceOrb>().Sum(orb => orb.Value);

        Assert.Equal(row.GetProperty("reward").GetInt32(), awarded);
        Assert.Equal(row.GetProperty("nextInt").GetInt32(), random.Source.NextInt());
        Assert.Equal(row.GetProperty("levelAfter").GetInt32(), LastOffers(player).VillagerLevel);
        if (merchant is Villager villager)
            Assert.Equal(row.GetProperty("xpAfter").GetInt32(), villager.VillagerXp);
    }

    private static async Task<Mob> OpenCapturedXpMerchantAsync(RealServerContext context,
        Obsidian.Entities.Player player, JsonElement row, CapturedMerchantRandom random)
    {
        var saved = new NbtCompound
        {
            new NbtCompound("Offers")
            {
                new NbtList(NbtTagType.Compound, "Recipes")
                {
                    VanillaLoot.CapturedCompound("", row.GetProperty("offer"))
                }
            }
        };
        var offers = MerchantOffers.Read(saved);
        if (row.GetProperty("merchant").GetString() == "villager")
        {
            var villager = NewVillager(context.World, player.Position, random);
            villager.VillagerProfession = 1;
            villager.VillagerXp = row.GetProperty("xpBefore").GetInt32();
            villager.RestoreVillagerOffers(saved);
            // The captured merchant has no brain, so the trade makes its random's first draw. This one's brain has
            // drawn by now.
            random.Reseed();
            await villager.InteractAsync(player, InteractionHand.MainHand);
            return villager;
        }

        var trader = new WanderingTrader
        {
            Level = context.World,
            EntityId = Server.GetNextEntityId(),
            Position = player.Position,
            Health = 20,
            Random = random
        };
        await MerchantTrading.OpenAsync(trader, player, offers, 1, 0, canRestock: false);
        return trader;
    }

    private sealed class CapturedMerchantRandom(long seed) : Random
    {
        internal Obsidian.API.World.Generator.RandomSources.LegacyRandomSource Source { get; private set; } = new(seed);

        internal void Reseed() => Source = new(seed);

        public override int Next(int maxValue) => Source.NextInt(maxValue);
    }

    [Fact]
    public void EmptyEntityComponentPredicatesMatchVanilla()
    {
        using var stream = typeof(Server).Assembly.GetManifestResourceStream(
            "Obsidian.Assets.merchant-predicates-26.3.json")!;
        using var captured = JsonDocument.Parse(stream);
        var row = captured.RootElement[0];
        var condition = LootTableJson.ReadCondition(row.GetProperty("predicate"));
        var context = new LootContext
        {
            Random = new Obsidian.API.World.Generator.RandomSources.LegacyRandomSource(0),
            ThisEntity = new Villager { Level = null! }
        };

        var matches = condition.Test(context);

        Assert.Equal(row.GetProperty("result").GetBoolean(), matches);
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task LevelUpDrawsAndSendsOffersBeforeAnotherMerchantUsesTheSequence()
    {
        await using var context = TestServerFactory.CreateServer($"trade-level-{Guid.NewGuid():N}");
        WorldBlockEntities.AddEmptyChunk(context.World);
        using var stream = typeof(Server).Assembly.GetManifestResourceStream(
            "Obsidian.Assets.merchant-transition-26.3.json")!;
        using var captured = JsonDocument.Parse(stream);
        var row = captured.RootElement;
        var player = TestServerFactory.CreateConnectedPlayer(context.Server, context.World, "Customer");
        var villager = NewVillager(context.World, player.Position);
        villager.VillagerProfession = 1;
        villager.VillagerXp = row.GetProperty("xpBefore").GetInt32();
        await villager.InteractAsync(player, InteractionHand.MainHand);
        var before = LastOffers(player);
        Assert.Equal(row.GetProperty("initial").EnumerateArray().Select(DescribeCaptured),
            before.Offers.Select(Describe));
        SupplyCosts(player, before.Offers[0]);
        var merchant = Assert.IsType<MerchantContainer>(player.OpenedContainer);
        await merchant.SelectAsync(0);

        await MenuClicks.ClickAsync(context.Server, player, 2, 0, ClickType.Pickup, StateId(player));
        var after = LastOffers(player);
        var saved = EntityNbt.Save(villager)!;
        await merchant.CloseAsync(player);
        var following = NewVillager(context.World, player.Position);
        following.VillagerProfession = 1;
        await following.InteractAsync(player, InteractionHand.MainHand);

        Assert.Equal(row.GetProperty("afterTrade").EnumerateArray().Select(DescribeCaptured),
            after.Offers.Select(Describe));
        Assert.Equal(after.Offers.Select(Describe), MerchantOffers.Read(saved).Select(Describe));
        Assert.Equal(2, saved.GetInt("ObsidianTradingLevel"));
        Assert.Equal(2, after.VillagerLevel);
        Assert.Equal(row.GetProperty("xpAfter").GetInt32(), after.VillagerExperience);
        Assert.Equal(row.GetProperty("followingMerchant").EnumerateArray().Select(DescribeCaptured),
            LastOffers(player).Offers.Select(Describe));
    }

    private static MerchantOffersPacket LastOffers(Obsidian.Entities.Player player) =>
        ((TestClient)player.Client).SentPackets
            .OfType<MerchantOffersPacket>().Last();

    private static void SupplyCosts(Obsidian.Entities.Player player, TradeEntry offer)
    {
        player.Inventory.SetItem(9,
            new ItemStack(ItemsRegistry.Get(offer.FirstInput.ID), 64, offer.FirstInput.Components));
        if (offer.SecondInput.Count > 0)
        {
            player.Inventory.SetItem(10,
                new ItemStack(ItemsRegistry.Get(offer.SecondInput.ID), 64, offer.SecondInput.Components));
        }
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task VanillaSavedOffersSurviveLoadingAndFirstInteraction()
    {
        bool[] cases =
        [
            false,
            true
        ];

        await FixtureCases.AssertAllAsync(
            cases,
            row => $"empty={row}",
            AssertVanillaSavedOffersSurviveLoadingAndFirstInteraction);
    }

    private static async Task AssertVanillaSavedOffersSurviveLoadingAndFirstInteraction(bool empty)
    {
        await using var context = TestServerFactory.CreateServer($"vanilla-offers-{Guid.NewGuid():N}");
        WorldBlockEntities.AddEmptyChunk(context.World);
        using var stream = typeof(Server).Assembly.GetManifestResourceStream(
            "Obsidian.Assets.villager-saved-26.3.nbt")!;
        var saved = Assert.IsType<NbtCompound>(new NbtReader(stream).ReadNextTag());
        var vanillaOffers = Assert.IsType<NbtCompound>(saved["Offers"]);
        if (empty)
        {
            vanillaOffers.Remove("Recipes");
            vanillaOffers.Add(new NbtList(NbtTagType.Compound, "Recipes"));
        }

        var recipes = Assert.IsType<NbtList>(vanillaOffers["Recipes"]).OfType<NbtCompound>().ToList();
        var villager = NewVillager(context.World, context.World.LevelData.SpawnPosition);
        var player = TestServerFactory.CreateConnectedPlayer(context.Server, context.World, "Customer");

        villager.ReadNbt(saved);
        villager.Position = player.Position;
        var loaded = MerchantOffers.Read(EntityNbt.Save(villager)!);
        await villager.InteractAsync(player, InteractionHand.MainHand);
        var afterInteraction = EntityNbt.Save(villager)!;

        Assert.Equal(recipes.Count, loaded.Length);
        for (var index = 0; index < recipes.Count; index++)
        {
            AssertSavedVanillaOffer(recipes[index], loaded[index]);
        }

        Assert.Equal(5, afterInteraction.GetInt("ObsidianTradingLevel"));
        Assert.Equal(loaded.Select(Describe), MerchantOffers.Read(afterInteraction).Select(Describe));
        if (empty)
        {
            Assert.Null(player.OpenedContainer);
        }
        else
        {
            var shown = ((TestClient)player.Client).SentPackets
                .OfType<MerchantOffersPacket>().Last();
            Assert.Equal(loaded.Select(Describe), shown.Offers.Select(Describe));
            Assert.Equal(loaded.Select(Progress), Reload(loaded).Select(Progress));
        }
    }

    private static void AssertSavedVanillaOffer(NbtCompound saved, TradeEntry actual)
    {
        var first = Assert.IsType<NbtCompound>(saved["buy"]).ItemFromNbt()!;
        var output = Assert.IsType<NbtCompound>(saved["sell"]).ItemFromNbt()!;
        var second = saved.TryGetTag<NbtCompound>("buyB", out var buyB) ? buyB.ItemFromNbt() : null;
        Assert.Equal(Describe(first), Describe(actual.FirstInput));
        Assert.Equal(Describe(output), Describe(actual.Output));
        Assert.Equal(second is null ? "nothing" : Describe(second),
            actual.SecondInput.Count == 0 ? "nothing" : Describe(actual.SecondInput));
        Assert.Equal(saved.TryGetTagValue<int>("uses", out var uses) ? uses : 0, actual.UsedCount);
        Assert.Equal(saved.TryGetTagValue<int>("maxUses", out var maximum) ? maximum : 4, actual.MaxCount);
        Assert.Equal(saved.TryGetTagValue<int>("xp", out var xp) ? xp : 1, actual.XP);
        Assert.Equal(saved.TryGetTagValue<int>("demand", out var demand) ? demand : 0, actual.Demand);
        var specialPrice = saved.TryGetTagValue<int>("specialPrice", out var price) ? price : 0;
        Assert.Equal(specialPrice, actual.Discount);
        Assert.Equal(saved.TryGetTagValue<float>("priceMultiplier", out var multiplier) ? multiplier : 0,
            actual.Multiplier);
        Assert.Equal(!saved.TryGetBool("rewardExp", out var reward) || reward, actual.RewardExp);
        Assert.Equal(actual.UsedCount >= actual.MaxCount, actual.IsDisabled);
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task MerchantInputsSurviveEveryWindowExit()
    {
        string[] cases =
        [
            "disconnect",
            "server_close",
            "dimension_change",
            "replacement"
        ];

        await FixtureCases.AssertAllAsync(cases, row => $"exit={row}", AssertMerchantInputsSurviveEveryWindowExit);
    }

    private static async Task AssertMerchantInputsSurviveEveryWindowExit(string exit)
    {
        await using var context = TestServerFactory.CreateServer($"trade-exit-{Guid.NewGuid():N}");
        await using var destination = TestServerFactory.CreateServer($"trade-target-{Guid.NewGuid():N}");
        var nether = AddNether(destination);
        AddTravelChunks(nether);
        var player = TestServerFactory.CreateConnectedPlayer(context.Server, context.World, "Customer");
        await player.LoadAsync(loadFromPersistentWorld: false);
        context.World.TryAddPlayer(player);
        context.World.TryAddEntity(player);
        player.Inventory.SetItem(9, new ItemStack(ItemsRegistry.Emerald, 64));
        player.Inventory.SetItem(10, new ItemStack(ItemsRegistry.Book, 3));
        var villager = NewVillager(context.World, player.Position);
        var offer = LibrarianOffers(seed: 12345).First(offer => offer.SecondInput.Count > 0);
        await MerchantTrading.OpenAsync(villager, player, [offer], 1, 0, canRestock: true);
        var merchant = Assert.IsType<MerchantContainer>(player.OpenedContainer);
        await merchant.SelectAsync(0);
        Assert.Equal(0, Count(player, ItemsRegistry.Emerald));
        Assert.Equal(0, Count(player, ItemsRegistry.Book));

        switch (exit)
        {
            case "disconnect":
                await player.DisconnectAsync(ChatMessage.Simple("Leaving"));
                await context.EventDispatcher.ExecuteEventAsync(new Obsidian.API.Events.PlayerLeaveEventArgs(
                    player, context.Server, DateTimeOffset.UtcNow));
                break;
            case "server_close":
                await ((IPlayer)player).CloseContainerAsync(null);
                break;
            case "dimension_change":
                await player.TeleportAsync(nether, new VectorD(0.5, 64, 0.5));
                Assert.Same(nether, player.Level);
                break;
            case "replacement":
                await player.OpenInventoryAsync(new Container(9));
                break;
        }

        Assert.Equal(64, Count(player, ItemsRegistry.Emerald));
        Assert.Equal(3, Count(player, ItemsRegistry.Book));
        Assert.Null(merchant.GetItem(0));
        Assert.Null(merchant.GetItem(1));
        if (exit == "server_close")
        {
            var inventory = ((TestClient)player.Client).SentPackets.OfType<ContainerSetContentPacket>()
                .Last(packet => packet.ContainerId == 0);
            Assert.Equal(64, inventory.Items[9]?.Count);
            Assert.Equal(3, inventory.Items[10]?.Count);
        }

        // Closing again must not duplicate items, and recovery must precede the disconnect/travel save.
        await merchant.CloseAsync(player);
        if (exit is "server_close" or "replacement")
            await player.SaveAsync();

        var world = player.Level is Obsidian.API.IDimension dimension
            ? dimension.ParentWorld
            : Assert.IsAssignableFrom<IWorld>(player.Level);
        var restored = TestServerFactory.CreateConnectedPlayer(context.Server, world, "Customer", uuid: player.Uuid);
        await restored.LoadAsync(loadFromPersistentWorld: false);
        Assert.Equal(64, Count(restored, ItemsRegistry.Emerald));
        Assert.Equal(3, Count(restored, ItemsRegistry.Book));
    }

    private static Obsidian.WorldData.Dimension AddNether(RealServerContext context)
    {
        var dimension = new Obsidian.WorldData.Dimension(
            Microsoft.Extensions.Logging.Abstractions.NullLogger<Obsidian.WorldData.Dimension>.Instance,
            context.Broadcaster,
            new TestOptionsMonitor<Obsidian.API.Configuration.ServerConfiguration>(context.World.Configuration),
            context.EventDispatcher,
            new Obsidian.WorldData.Generators.EmptyWorldGenerator(),
            "minecraft:the_nether",
            context.World);
        dimension.Initialize(CodecRegistry.Dimensions.All["minecraft:the_nether"]);
        context.World.RegisterDimension(dimension);
        return dimension;
    }

    private static void AddTravelChunks(Obsidian.WorldData.AbstractLevel world)
    {
        for (var x = -3; x <= 3; x++)
        {
            for (var z = -3; z <= 3; z++)
            {
                var chunk = new Obsidian.WorldData.Chunk(x, z, world.MinY, world.Height,
                    ChunkGenStage.full);
                world.LoadRegionByChunk(x, z).SetChunk(chunk);
            }
        }
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task ARegionWithAMerchantSavesItsOffers()
    {
        await using var context = TestServerFactory.CreateServer($"merchant-region-{Guid.NewGuid():N}");
        var world = context.World;
        WorldBlockEntities.AddEmptyChunk(world);
        var region = (Region)world.LoadRegionByChunk(0, 0);

        // One offer whose cost has a component, and one with two costs.
        TradeEntry[] offers =
        [
            WaterBottleOffer(),
            LibrarianOffers(seed: 12345).First(offer => offer.SecondInput.Count > 0)
        ];
        var villager = NewVillager(world, new VectorD(8.5, 70, 8.5));
        var offersTag = MerchantOffers.ToNbt([.. offers]);
        villager.RestoreVillagerOffers(new NbtCompound { offersTag });
        Assert.True(world.TrySpawnEntity(villager, hostOwned: true));

        await region.FlushAsync();

        // What the region file holds.
        var loaded = await SnapshotInventoryLocking.ReloadDiskAsync(region);
        var pending = Assert.Single(loaded.PendingEntities);
        var saved = EntityNbt.ToNbt(pending);

        // The villager loaded from it, and saved again.
        var entity = EntityNbt.Load(saved, world);
        var restored = Assert.IsType<Villager>(entity);
        var savedAgain = EntityNbt.Save(restored)!;
        var restoredOffers = MerchantOffers.Read(savedAgain);

        Assert.Equal(offers.Select(Describe), restoredOffers.Select(Describe));
        Assert.Equal(offers.Select(Progress), restoredOffers.Select(Progress));
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task ARegionWithAVillagerSavesWhatItCarries()
    {
        await using var context = TestServerFactory.CreateServer($"villager-region-{Guid.NewGuid():N}");
        var world = context.World;
        WorldBlockEntities.AddEmptyChunk(world);
        var region = (Region)world.LoadRegionByChunk(0, 0);

        var villager = NewVillager(world, new VectorD(8.5, 70, 8.5));
        villager.Inventory.Add(new ItemStack(ItemsRegistry.Book, 7));
        Assert.True(world.TrySpawnEntity(villager, hostOwned: true));

        await region.FlushAsync();

        // The villager loaded from what the region file holds.
        var loaded = await SnapshotInventoryLocking.ReloadDiskAsync(region);
        var pending = Assert.Single(loaded.PendingEntities);
        var saved = EntityNbt.ToNbt(pending);
        var entity = EntityNbt.Load(saved, world);
        var restored = Assert.IsType<Villager>(entity);

        var slots = Enumerable.Range(0, VillagerInventory.SlotCount).Select(slot => restored.Inventory[slot]);
        var carried = Assert.Single(slots, stack => !stack.IsAir);
        Assert.Equal(ItemsRegistry.Book.Id, carried.Holder.Id);
        Assert.Equal(7, carried.Count);
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task TradingTakesTheCostsOnceAndGivesTheDrawnItem()
    {
        await using var context = TestServerFactory.CreateServer($"trades-{Guid.NewGuid():N}");
        var player = TestServerFactory.CreateConnectedPlayer(context.Server, context.World, "Customer");
        var offer = LibrarianOffers(seed: 12345).First(offer => offer.SecondInput.Count > 0);
        var price = offer.FirstInput.Count;
        player.Inventory.SetItem(9, new ItemStack(ItemsRegistry.Emerald, 64));
        player.Inventory.SetItem(10, new ItemStack(ItemsRegistry.Book, 3));
        var villager = NewVillager(context.World, player.Position);

        await MerchantTrading.OpenAsync(villager, player, [offer], 1, 0, canRestock: true);
        var merchant = Assert.IsType<MerchantContainer>(player.OpenedContainer);
        await merchant.SelectAsync(0);
        await MenuClicks.ClickAsync(context.Server, player, 2, 0, ClickType.Pickup, StateId(player));
        var bought = player.CarriedItem!;
        await merchant.CloseAsync(player);

        Assert.Equal(Describe(offer.Output), Describe(bought));
        Assert.Equal(64 - price, Count(player, ItemsRegistry.Emerald));
        Assert.Equal(2, Count(player, ItemsRegistry.Book));
        Assert.Equal(1, offer.UsedCount);
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task CostComponentsMustMatchExactly()
    {
        await using var context = TestServerFactory.CreateServer($"trade-costs-{Guid.NewGuid():N}");
        var player = TestServerFactory.CreateConnectedPlayer(context.Server, context.World, "Customer");
        var offer = WaterBottleOffer();
        var villager = NewVillager(context.World, player.Position);
        player.Inventory.SetItem(9, Potion(Obsidian.API.Potion.Awkward));

        // An awkward potion isn't the water bottle the offer wants, so nothing is sold.
        await MerchantTrading.OpenAsync(villager, player, [offer], 1, 0, canRestock: true);
        var merchant = Assert.IsType<MerchantContainer>(player.OpenedContainer);
        await merchant.SelectAsync(0);
        await MenuClicks.ClickAsync(context.Server, player, 2, 0, ClickType.Pickup, StateId(player));
        await merchant.CloseAsync(player);

        Assert.Null(player.CarriedItem);
        Assert.Equal(0, offer.UsedCount);
        Assert.Equal(1, Count(player, ItemsRegistry.Potion));
    }

    // Drawing reads only the merchant, so its level is left out.
    private static List<List<string>> Draw(JsonElement merchant, RandomSequences sequences)
    {
        var profession = merchant.GetProperty("profession").GetString()!;
        var levels = new List<List<string>>();
        if (profession == "wandering_trader")
        {
            var trader = new WanderingTrader { Level = null! };
            var offers = new List<TradeEntry>();
            Trades.AddOffers(Trades.WanderingTraderBuying, trader, sequences, null, offers);
            Trades.AddOffers(Trades.WanderingTraderUncommon, trader, sequences, null, offers);
            Trades.AddOffers(Trades.WanderingTraderCommon, trader, sequences, null, offers);
            levels.Add(offers.Select(Describe).ToList());
            return levels;
        }

        var type = merchant.GetProperty("type").GetString()!["minecraft:".Length..];
        var villager = new Villager
        {
            Level = null!,
            VillagerProfession = Array.IndexOf(Obsidian.Entities.Villager.Professions, profession),
            VillagerType = Array.IndexOf(Obsidian.Entities.Villager.BiomeTypes, type)
        };
        for (var level = 1; level <= merchant.GetProperty("levels").GetArrayLength(); level++)
        {
            var offers = new List<TradeEntry>();
            Trades.AddOffers(Trades.LevelTradeSet(profession, level), villager, sequences, null, offers);
            levels.Add(offers.Select(Describe).ToList());
        }

        return levels;
    }

    private static List<TradeEntry> LibrarianOffers(long seed)
    {
        var librarian = new Villager { Level = null!, VillagerProfession = 9 };
        var sequences = new RandomSequences(seed);
        var offers = new List<TradeEntry>();
        for (var level = 1; level <= 5; level++)
        {
            Trades.AddOffers(Trades.LevelTradeSet("librarian", level), librarian, sequences, null, offers);
        }

        return offers;
    }

    // Like the wandering trader's: a water bottle for an emerald.
    private static TradeEntry WaterBottleOffer() => new()
    {
        FirstInput = new TradeItem(ItemsRegistry.Potion.Id, 1,
            [new PotionContentsDataComponent { Potion = Obsidian.API.Potion.Water }]),
        SecondInput = new TradeItem(ItemsRegistry.Air.Id, 0, []),
        Output = new ItemStack(ItemsRegistry.Emerald),
        MaxCount = 2,
        Multiplier = 0.05f
    };

    private static ItemStack Potion(Potion potion) =>
        new(ItemsRegistry.Potion, 1, new PotionContentsDataComponent { Potion = potion });

    private static Villager NewVillager(IWorld world, VectorD position, Random? random = null)
    {
        var villager = new Villager
        {
            Level = world,
            EntityId = Server.GetNextEntityId(),
            Position = position,
            Health = 20,
            Random = random ?? new Random()
        };
        villager.InitializeAi(finalizeSpawn: false);
        return villager;
    }

    private static ImmutableArray<TradeEntry> Reload(ImmutableArray<TradeEntry> offers)
    {
        using var writer = new RawNbtWriter("");
        MerchantOffers.Write(writer, offers);
        writer.EndCompound();

        using var stream = new MemoryStream(writer.Data.ToArray());
        var root = (NbtCompound)new NbtReader(stream).ReadNextTag()!;
        return MerchantOffers.Read(root);
    }

    private static int StateId(Obsidian.Entities.Player player) =>
        ((TestClient)player.Client).SentPackets
            .OfType<Obsidian.Net.Packets.Play.Clientbound.ContainerSetContentPacket>().Last().StateId;

    private static int Count(Obsidian.Entities.Player player, Item item)
    {
        var carried = player.CarriedItem is { } cursor && cursor.Holder == item ? cursor.Count : 0;
        var stored = Enumerable.Range(9, 36)
            .Select(player.Inventory.GetItem)
            .Where(stack => stack is not null && stack.Holder == item)
            .Sum(stack => stack!.Count);
        return carried + stored;
    }

    private static string Label(string merchant, List<string> offers) => $"{merchant}: {string.Join(" | ", offers)}";

    private static string Progress(TradeEntry offer) =>
        $"{offer.UsedCount}/{offer.MaxCount} demand {offer.Demand} discount {offer.Discount} " +
        $"{offer.IsDisabled} reward {offer.RewardExp}";

    // An offer as vanilla's MerchantOffer.CODEC wrote it, with its defaults (4 uses, 1 experience).
    private static string DescribeCaptured(JsonElement offer)
    {
        var buyB = offer.TryGetProperty("buyB", out var second) ? DescribeCapturedStack(second) : "nothing";
        var maxUses = offer.TryGetProperty("maxUses", out var uses) ? uses.GetInt32() : 4;
        var xp = offer.TryGetProperty("xp", out var experience) ? experience.GetInt32() : 1;
        var multiplier = offer.TryGetProperty("priceMultiplier", out var price) ? price.GetSingle() : 0;

        var sell = DescribeCapturedStack(offer.GetProperty("sell"));
        var buy = DescribeCapturedStack(offer.GetProperty("buy"));
        return Describe(buy, buyB, sell, maxUses, xp, multiplier);
    }

    private static string DescribeCapturedStack(JsonElement stack)
    {
        var saved = VanillaLoot.CapturedCompound("", stack);
        return Describe(saved.ItemFromNbt()!);
    }

    private static string Describe(TradeEntry offer)
    {
        var buy = Describe(offer.FirstInput);
        var buyB = offer.SecondInput.Count > 0 ? Describe(offer.SecondInput) : "nothing";
        return Describe(buy, buyB, Describe(offer.Output), offer.MaxCount, offer.XP, offer.Multiplier);
    }

    private static string Describe(string buy, string buyB, string sell, int maxUses, int xp, float multiplier)
    {
        var price = multiplier.ToString(CultureInfo.InvariantCulture);
        return $"{buy} + {buyB} -> {sell} (uses {maxUses}, xp {xp}, multiplier {price})";
    }

    private static string Describe(TradeItem cost) =>
        Describe(new ItemStack(ItemsRegistry.Get(cost.ID), cost.Count, cost.Components));

    // The stack as saved, in a compact SNBT-like form.
    private static string Describe(ItemStack stack) => Describe(stack.ToNbt());

    private static string Describe(INbtTag tag)
    {
        // Compound entries are unordered (vanilla's enchantment maps are in hash order), so they're sorted.
        if (tag is NbtCompound compound)
        {
            var entries = compound.OrderBy(entry => entry.Key, StringComparer.Ordinal)
                .Select(entry => $"{entry.Key}:{Describe(entry.Value)}");
            return "{" + string.Join(",", entries) + "}";
        }

        if (tag is NbtList list)
            return "[" + string.Join(",", list.Select(Describe)) + "]";

        // A value's text follows its type and name.
        var text = tag.ToString()!;
        return text[(text.IndexOf("): ", StringComparison.Ordinal) + 3)..];
    }
}
