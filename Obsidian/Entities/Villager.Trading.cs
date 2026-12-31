using Obsidian.API.Inventory;

namespace Obsidian.Entities;

// The player a villager trades with, and how it takes or refuses one.
public sealed partial class Villager
{
    private const string OwnSpawnEgg = "minecraft:villager_spawn_egg";

    // How long a villager that can't trade shakes its head.
    private const int UnhappyDuration = 40;

    // How long after another sound it doesn't answer a payment.
    private const int AnswerDelay = 20;

    // How far past their usual reach the customer may go before the menu closes.
    private const double TradingReachBuffer = 4;

    // Vanilla's usual chance that a mob drops what it holds.
    private const float HandDropChance = 0.085f;

    // What part of its cost an offer is cheaper by for a hero of the village, and for each level of the effect.
    private const float HeroShare = 0.3f;
    private const float HeroSharePerLevel = 0.0625f;

    // The menu opened last, closed or not. The level's thread sets it; a customer's clicks read it on another.
    private volatile MerchantContainer? lastMenu;

    /// <summary>The menu a player trades with the villager in now, or null.</summary>
    /// <remarks>
    /// It's the menu that knows whether it's open, so however it closes, the villager has no customer from then on.
    /// </remarks>
    internal MerchantContainer? TradeMenu
    {
        get => lastMenu is { IsOpen: true } open ? open : null;
        set => lastMenu = value;
    }

    /// <summary>Vanilla's trading player: the one with the villager's trade menu open, or null.</summary>
    internal IPlayer? TradingPlayer => TradeMenu?.Customer;

    /// <summary>For how many more ticks the villager shakes its head, vanilla's unhappy counter.</summary>
    internal int UnhappyTicks { get; private set; }

    // Vanilla's Villager.mobInteract. A baby, or a villager with nothing to sell, still takes the interaction.
    internal override async ValueTask<bool> InteractAsync(IPlayer player, InteractionHand hand)
    {
        var held = hand == InteractionHand.OffHand ? player.GetOffHandItem() : player.GetHeldItem();
        if (held?.Holder.UnlocalizedName == OwnSpawnEgg || !Alive || TradingPlayer is not null || IsAsleep)
            return false;

        if (IsBaby)
        {
            ShakeHead();
            return true;
        }

        if (GetOffers().IsEmpty)
        {
            if (hand == InteractionHand.MainHand)
                ShakeHead();

            return true;
        }

        UpdatePrices(player);
        await MerchantTrading.OpenAsync(this, player, offers, VillagerLevel, VillagerXp, true, CompleteTrade);
        return true;
    }

    /// <summary>What the villager trades, drawn now if nothing asked for its offers yet.</summary>
    internal ImmutableArray<TradeEntry> GetOffers()
    {
        // During a trade it has them, and a click that raises its level draws the next ones on the customer's thread.
        if (TradeMenu is null)
            EnsureTrades();

        return offers;
    }

    /// <summary>Holds up what a trade gives. It never drops.</summary>
    internal void ShowTrade(ItemStack result)
    {
        ShowInHand(result);
        SetEquipmentDropChance(EquipmentSlot.MainHand, 0);
    }

    /// <summary>Empties the hand that holds up trades.</summary>
    internal void ClearShownTrade()
    {
        ShowInHand(ItemStack.Air);
        SetEquipmentDropChance(EquipmentSlot.MainHand, HandDropChance);
    }

    /// <summary>
    /// Vanilla's <c>AbstractVillager.stillValid</c>: whether the customer may keep the menu open.
    /// </summary>
    internal bool IsStillTradingIn(MerchantContainer menu) =>
        ReferenceEquals(TradeMenu, menu)
            && IsResidentIn(menu.Customer.Level)
            && (menu.Customer is not PlayerBase customer || customer.CanReach(this, TradingReachBuffer));

    /// <summary>
    /// Vanilla's <c>Villager.updateSpecialPrices</c>: sets what each offer costs the player more or less for what the
    /// villager thinks of them, and for a hero of the village. The offers keep it after the trade.
    /// </summary>
    /// <remarks>
    /// With a menu open, call it in turn with the customer's clicks: see
    /// <see cref="MerchantContainer.ChangeOffersAsync"/>.
    /// </remarks>
    internal void UpdatePrices(IPlayer player)
    {
        var reputation = Gossips.ReputationOf(player.Uuid);
        var isHero = player.ActivePotionEffects.TryGetValue((int)PotionEffect.HeroOfTheVillage - 1, out var hero);

        // Vanilla works the reductions out in single precision, which decides which way some of them round.
        var heroShare = isHero ? HeroShare + HeroSharePerLevel * hero!.EffectData.Amplifier : 0;
        foreach (var offer in offers)
        {
            var price = 0;
            if (reputation != 0)
                price -= (int)MathF.Floor(reputation * offer.Multiplier);

            if (isHero)
                price -= Math.Max((int)Math.Floor((double)heroShare * offer.FirstInput.Count), 1);

            offer.Discount = price;
        }
    }

    /// <summary>
    /// Works the prices out again for the player the villager trades with and shows them, or does nothing without one.
    /// It takes turns with their clicks.
    /// </summary>
    internal async ValueTask RefreshCustomerPricesAsync()
    {
        if (TradeMenu is not MerchantContainer menu)
            return;

        await menu.ChangeOffersAsync(() =>
        {
            if (!menu.IsOpen)
                return null;

            UpdatePrices(menu.Customer);
            return offers;
        });
    }

    /// <summary>
    /// Vanilla's <c>AbstractVillager.notifyTradeUpdated</c>: says yes or no to what the customer pays, unless it made
    /// a sound within the last second.
    /// </summary>
    internal void AnswerPayment(bool isEnough)
    {
        if (AmbientSoundTime <= AnswerDelay - AmbientSoundInterval)
            return;

        AmbientSoundTime = -AmbientSoundInterval;
        PlayMobSound(isEnough ? "yes" : "no");
    }

    // Vanilla's Villager.setUnhappy. The clients count down by themselves.
    private void ShakeHead()
    {
        UnhappyTicks = UnhappyDuration;
        PlayMobSound("no");
        SynchronizeMetadata();
    }

    private void TickUnhappiness()
    {
        if (UnhappyTicks > 0 && --UnhappyTicks == 0)
            SynchronizeMetadata();
    }

    // Vanilla closes the menu of a villager left with nothing to sell, as one that lost its profession.
    private async ValueTask TickTradeMenuAsync()
    {
        if (TradeMenu is MerchantContainer menu && offers.IsEmpty)
            await menu.CloseAsync(menu.Customer);

        // Lets go of the player it was.
        if (lastMenu is { IsClosed: true })
            lastMenu = null;
    }
}