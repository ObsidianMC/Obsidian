namespace Obsidian.Entities;

// How a villager's offers are filled up again as it works, and how their demand, which raises their prices, changes.
public sealed partial class Villager
{
    private const int RestocksPerDay = 2;
    private const int TicksBetweenRestocks = 2400;
    private const int HalfDay = 12000;
    private const int TicksPerDay = 24000;

    private int restocks;
    private long lastRestock;

    /// <summary>The game time of the last restock, or 0 before the first.</summary>
    internal long LastRestock => lastRestock;

    /// <summary>How often the villager has restocked since its count last started over.</summary>
    internal int RestocksToday => restocks;

    /// <summary>The day of the last look at whether to restock, by the level's clock. It isn't saved.</summary>
    internal long LastRestockCheckDay { get; private set; }

    /// <summary>
    /// Vanilla's <c>Villager.shouldRestock</c>: whether an offer was used and the villager may restock now, twice a
    /// day with a while in between. A new day, or half of one since the last restock, starts its count over first and
    /// makes up for the restocks it missed.
    /// </summary>
    internal bool ShouldRestock()
    {
        var now = Level.LevelData.GameTime;
        var day = Level.LevelData.Time / TicksPerDay;
        var isNewDay = now > lastRestock + HalfDay || LastRestockCheckDay > 0 && day > LastRestockCheckDay;
        LastRestockCheckDay = day;

        if (isNewDay)
        {
            lastRestock = now;
            CatchUpDemand();
            restocks = 0;
        }

        var isAllowed = restocks == 0 || restocks < RestocksPerDay && now > lastRestock + TicksBetweenRestocks;
        if (!isAllowed)
            return false;

        EnsureTrades();
        return offers.Any(offer => offer.UsedCount > 0);
    }

    /// <summary>
    /// Vanilla's <c>Villager.restock</c>: takes the uses into the demand, then fills every offer up.
    /// </summary>
    internal void Restock()
    {
        EnsureTrades();
        UpdateDemand();
        ResetUses();

        lastRestock = Level.LevelData.GameTime;
        restocks++;
    }

    /// <summary>
    /// Restocks if that's due while a customer has the menu open. Call it in turn with their clicks.
    /// </summary>
    /// <returns>The offers to show the customer, or null if none changed.</returns>
    internal ImmutableArray<TradeEntry>? RestockForCustomer()
    {
        // Catching up on missed restocks moves the time too, with or without a restock after it.
        var before = lastRestock;
        if (ShouldRestock())
            Restock();

        if (lastRestock == before)
            return null;

        if (TradingPlayer is IPlayer customer)
            UpdatePrices(customer);

        return offers;
    }

    // For each restock missed, the demand falls as if nothing had been bought: the offers are filled up first.
    private void CatchUpDemand()
    {
        var missed = RestocksPerDay - restocks;
        if (missed <= 0)
            return;

        EnsureTrades();
        ResetUses();
        for (var update = 0; update < missed; update++)
        {
            UpdateDemand();
        }
    }

    // Vanilla's MerchantOffer.updateDemand: up by the uses, down by those left. It may become negative.
    private void UpdateDemand()
    {
        foreach (var offer in offers)
        {
            offer.Demand += offer.UsedCount - (offer.MaxCount - offer.UsedCount);
        }
    }

    private void ResetUses()
    {
        foreach (var offer in offers)
        {
            offer.UsedCount = 0;
            offer.IsDisabled = false;
        }
    }
}
