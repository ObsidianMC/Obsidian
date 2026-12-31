using Obsidian.API.AI;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.Entities.AI;
using Obsidian.Entities.AI.Brain;
using Obsidian.Nbt;
using Obsidian.Nbt.Interfaces;
using Obsidian.WorldData;
using Obsidian.WorldData.Maps;

namespace Obsidian.Entities;

[MinecraftEntity("minecraft:villager")]
public sealed partial class Villager : AgeableMob
{
    // Vanilla's Villager.getAmbientSound: none while asleep.
    protected internal override string? AmbientSound => IsAsleep ? null : base.AmbientSound;

    internal static readonly string[] Professions = ["none", "armorer", "butcher", "cartographer", "cleric", "farmer", "fisherman", "fletcher", "leatherworker", "librarian", "mason", "nitwit", "shepherd", "toolsmith", "weaponsmith"];
    internal static readonly string[] BiomeTypes = ["desert", "jungle", "plains", "savanna", "snow", "swamp", "taiga"];

    /// <summary>The number of the nitwit in <see cref="Professions"/>, who never works.</summary>
    internal const int Nitwit = 11;

    public int VillagerType { get; set; } = 2;
    public int VillagerProfession { get; set; }
    public int VillagerLevel { get; set; } = 1;
    public int VillagerXp { get; set; }

    /// <summary>Whether the biome no longer picks the type: it did already, or the villager was loaded with one.</summary>
    internal bool VillagerDataFinalized { get; set; }

    private ImmutableArray<TradeEntry> offers = [];
    private int restocks;
    private long restockDay = -1;
    private long lastRestock;
    private int tradingLevel;

    /// <summary>What the villager trades, or null until something first asks it for its offers.</summary>
    internal ImmutableArray<TradeEntry>? Offers => tradingLevel > 0 ? offers : null;

    /// <summary>The game time of the last restock, or 0 before the first.</summary>
    internal long LastRestock => lastRestock;

    /// <summary>How often the villager has restocked since its count last started over.</summary>
    internal int RestocksToday => restocks;

    // Kept as saved: villagers don't eat yet.
    private byte foodLevel;

    // When the villager's gossip last faded, which it does once in this many ticks, counted from its first one.
    private const int GossipDecayInterval = 24000;
    private long lastGossipDecay;

    private bool isRefreshing;
    private bool refreshRequested;

    public Villager() => Type = EntityType.Villager;

    // Vanilla's Villager.removeWhenFarAway: villagers never despawn, without being marked as persistence required, so
    // what they turn into (a witch, a zombie villager) despawns or not by its own rules.
    protected override bool CanDespawn => false;

    protected override bool UsesAi => true;
    protected override string? SoundName => "villager";

    private protected override bool KeepsExactFollowRange => true;

    // Vanilla's villager has no goals: its brain (VillagerAi) runs it. Its navigation floats and opens doors, and looks
    // for paths of up to 48 blocks.
    protected override void ConfigureAi(IAiBuilder ai)
    {
        NavigationBackend.CanOpenDoors = true;
        NavigationBackend.CanFloat = true;
        NavigationBackend.RequiredPathLength = 48;
        Brain = VillagerAi.CreateBrain(this);
    }

    // Vanilla's Villager.finalizeSpawn, for a spawn as for a cure.
    internal override SpawnCompanions FinalizeBareSpawn(AbstractLevel level, IRandomSource random)
    {
        FinalizeVillagerType();
        FinalizeMobSpawnFromLevel(random);
        return default;
    }

    protected override void FinalizeSpawn() => FinalizeVillagerType();

    // Vanilla's finalizeVillagerType: takes the type from the biome, once.
    private void FinalizeVillagerType()
    {
        if (VillagerDataFinalized || VillagerBiomes.TypeAt(this) is not int type)
            return;

        VillagerType = type;
        VillagerDataFinalized = true;
    }

    /// <summary>
    /// Vanilla's <c>Villager.refreshBrain</c>: builds the brain again for the villager's age and profession, whenever
    /// either changes. What runs stops first, saved memories carry over and the others are forgotten, and the sensors
    /// draw new first delays. It does nothing before the villager's AI starts. Asked for while one runs, as by a
    /// plugin's behaviour that stops, it runs once that one is done.
    /// </summary>
    /// <remarks>The memory keys plugins registered stay registered; their behaviours and sensors don't carry over.</remarks>
    internal void RefreshBrain()
    {
        refreshRequested = true;
        if (isRefreshing)
            return;

        isRefreshing = true;
        try
        {
            while (refreshRequested)
            {
                refreshRequested = false;
                RebuildBrain();
            }
        }
        finally
        {
            isRefreshing = false;
        }
    }

    private void RebuildBrain()
    {
        if (Brain is not MobBrain old || Level is not AbstractLevel level)
            return;

        var context = new BrainContext(this, level, level.LevelData.GameTime);
        foreach (var behavior in old.Running.ToList())
        {
            // Another's stop may have stopped it already.
            if (behavior.IsRunning)
                behavior.Stop(context);
        }

        var forgotten = MemoryStore;
        MemoryStore = new MobMemories(this);
        foreach (var key in forgotten.Keys.Where(key => key.Owner is not null))
        {
            MemoryStore.Register(key);
        }

        Brain = VillagerAi.CreateBrain(this, forgotten.Save());
    }

    private protected override void AgeBoundaryReached()
    {
        base.AgeBoundaryReached();
        BoundingBox = Dimension.CreateBBFromPosition(Position);
        RefreshBrain();
    }

    // Right after its brain, vanilla's villager rolls to splash while a raid it's in is on. Raids aren't built yet, but
    // the roll comes from the villager's random on every tick.
    private protected override void TickSpeciesAi()
    {
        base.TickSpeciesAi();
        _ = Random.Next(100);
        TickTradingUntilBuilt();
    }

    /// <summary>
    /// INTERIM, not vanilla's: keeps the villager still and facing its customer, and restocks its used offers at its
    /// workstation, as it did before it had a brain. It draws nothing.
    /// </summary>
    /// <remarks>
    /// In docs/mob-ai-brains-plan.md, row 18's restocking replaces the second half, and the following of a trading
    /// player, left over from row 17 (<c>look_and_follow_trading_player_sink</c> in <see cref="VillagerAi"/>), the
    /// first. Delete each half with its control's arrival.
    /// </remarks>
    private void TickTradingUntilBuilt()
    {
        // The brain walks a villager to within 9 blocks of its workstation. Nothing takes it closer before row 18.
        const int restockRange = 10;
        const int restocksPerDay = 2;
        const int ticksBetweenRestocks = 2000;

        var customer = Level.GetPlayersInRange(Position, 16).FirstOrDefault(player =>
            player.OpenedContainer is MerchantContainer menu && ReferenceEquals(menu.Merchant, this));
        if (customer is not null)
        {
            NavigationBackend.Stop();

            // The navigation's tick may have asked for a step already.
            MoveControl.Stop();
            LookControl.LookAt(customer);
            return;
        }

        var day = Level.Time / 24000;
        if (day != restockDay)
        {
            restockDay = day;
            restocks = 0;
        }

        var isWorkTime = Level.DayTime is >= 2000 and < 9000;
        var isRestockDue = restocks < restocksPerDay && Level.Time - lastRestock >= ticksBetweenRestocks;
        if (!isWorkTime || !isRestockDue || !offers.Any(offer => offer.UsedCount > 0))
            return;

        if (ClaimHere(VanillaMemories.JobSite) is not Vector work
            || ((VectorD)work - Position).MagnitudeSquared() > restockRange * restockRange)
        {
            return;
        }

        foreach (var offer in offers)
        {
            offer.Demand += offer.UsedCount - (offer.MaxCount - offer.UsedCount);
            offer.UsedCount = 0;
            offer.IsDisabled = false;
        }

        restocks++;
        lastRestock = Level.Time;
    }

    public override async ValueTask TickAsync()
    {
        TakeOldClaims();
        await base.TickAsync();
        TickGossipClock();
    }

    // Vanilla's Villager.maybeDecayGossip, which runs last in every tick, with or without gossip. Villagers don't
    // gossip yet, so only its clock goes on, which is saved.
    private void TickGossipClock()
    {
        var now = Level.LevelData.GameTime;
        if (lastGossipDecay == 0 || now >= lastGossipDecay + GossipDecayInterval)
            lastGossipDecay = now;
    }

    internal override async ValueTask<bool> InteractAsync(IPlayer player, InteractionHand hand)
    {
        if (!CanSee(player))
            return false;

        if (IsAsleep)
            return false;

        // Like vanilla, a baby or a villager without trades (no profession or a nitwit) still takes the interaction.
        if (IsBaby || VillagerProfession is 0 or 11)
            return true;

        EnsureTrades();
        await MerchantTrading.OpenAsync(this, player, offers, VillagerLevel, VillagerXp, true, CompleteTrade);
        return true;
    }

    private MerchantTradeUpdate CompleteTrade(TradeEntry offer)
    {
        VillagerXp += offer.XP;
        var nextLevelXp = VillagerLevel switch
        {
            1 => 10,
            2 => 70,
            3 => 150,
            4 => 250,
            _ => int.MaxValue
        };
        if (VillagerLevel < 5 && VillagerXp >= nextLevelXp)
        {
            // Vanilla increases the career once per trade, then draws that level before updating the open menu.
            VillagerLevel++;
            EnsureTrades();
            Health = GetAttributeValue("minecraft:generic.max_health");
            SynchronizeMetadata();
        }

        return new MerchantTradeUpdate(offers, VillagerLevel, VillagerXp);
    }

    // Vanilla's Villager.thunderHit: unless the difficulty is peaceful, the villager becomes a witch, finalized as a
    // spawned one is, that never despawns, and lets go of its claims. On peaceful, or if no witch takes its place, it's
    // struck like anything living.
    internal override async ValueTask ThunderHitAsync(LightningBolt bolt)
    {
        if (Level.LevelData.Difficulty == Difficulty.Peaceful || Level is not AbstractLevel level)
        {
            await base.ThunderHitAsync(bolt);
            return;
        }

        // Found first, as the conversion leaves the villager without its memories.
        var held = claims.Select(FindClaim).ToList();
        if (await ConvertToAsync(EntityType.Witch, keepHealth: false) is not Mob witch)
        {
            if (!IsRemoved)
                await base.ThunderHitAsync(bolt);
            return;
        }

        witch.FinalizeMobSpawnFromLevel(level.GrowthRandom);
        foreach (var claim in held)
        {
            if (claim is var (pois, position))
                pois.Release(position);
        }

        witch.PersistenceRequired = true;
    }

    // Draws the offers of each level reached since the last draw, from the profession's trade set for that level.
    private void EnsureTrades()
    {
        if (VillagerProfession is <= 0 or 11 or > 14)
            return;

        var profession = Professions[VillagerProfession];
        var sequences = BlockLoot.SequencesFor(Level);
        var explorationMaps = ExplorationMaps.For(Level);

        var drawn = new List<TradeEntry>();
        while (tradingLevel < VillagerLevel)
        {
            tradingLevel++;
            var tradeSet = VillagerTrades.LevelTradeSet(profession, tradingLevel);
            VillagerTrades.AddOffers(tradeSet, this, sequences, explorationMaps, drawn);
        }

        offers = offers.AddRange(drawn);
    }

    public override void Write(INetStreamWriter writer)
    {
        base.Write(writer);
        writer.WriteEntityMetadataType(AgeableMetadataCount, EntityMetadataType.VarInt);
        writer.WriteVarInt(0); // No unhappy animation is active.
        writer.WriteEntityMetadataType(AgeableMetadataCount + 1, EntityMetadataType.VillagerData);
        writer.WriteVarInt(VillagerType);
        writer.WriteVarInt(VillagerProfession);
        writer.WriteVarInt(VillagerLevel);
        writer.WriteEntityMetadataType(AgeableMetadataCount + 2, EntityMetadataType.Boolean);
        writer.WriteBoolean(false);
    }

    protected override void WriteAdditionalSave(INbtWriter writer)
    {
        writer.WriteCompoundStart("VillagerData");
        writer.WriteString("type", "minecraft:" + BiomeTypes[Math.Clamp(VillagerType, 0, 6)]);
        writer.WriteString("profession", "minecraft:" + Professions[Math.Clamp(VillagerProfession, 0, 14)]);
        writer.WriteInt("level", VillagerLevel);
        writer.EndCompound();

        writer.WriteBool("VillagerDataFinalized", VillagerDataFinalized);
        writer.WriteByte("FoodLevel", foodLevel);
        writer.WriteLong("LastGossipDecay", lastGossipDecay);

        // Gossip the villager was loaded or cured with stays among the unmodeled tags.
        if (!UnmodeledData.HasTag("Gossips"))
        {
            writer.WriteListStart("Gossips", NbtTagType.End, 0);
            writer.EndList();
        }

        writer.WriteInt("Xp", VillagerXp);
        writer.WriteInt("ObsidianTradingLevel", tradingLevel);
        writer.WriteInt("RestocksToday", restocks);
        writer.WriteLong("LastRestock", lastRestock);
        writer.WriteLong("ObsidianRestockDay", restockDay);
        WriteOldClaims(writer);
        MerchantOffers.Write(writer, offers);
    }

    protected override void ReadAdditionalSave(NbtCompound tag)
    {
        // Vanilla's load builds a brain on the saved memories, between the constructor's and the last one below. Each
        // draws its sensors' delays from the villager's random, which its later draws follow. A tag that doesn't hold
        // the memories as vanilla packs them builds none.
        if (tag.TryGetTag<NbtCompound>("Brain", out var packed) && packed.TryGetTag<NbtCompound>("memories", out _))
            RefreshBrain();

        VillagerDataFinalized = tag.TryGetBool("VillagerDataFinalized", out var finalized) && finalized;
        if (tag.TryGetTag<NbtCompound>("VillagerData", out var data))
        {
            VillagerDataFinalized = true;
            if (data.TryGetTagValue<string>("type", out var type))
                VillagerType = VillagerBiomes.TypeNamed(type);
            if (data.TryGetTagValue<string>("profession", out var profession))
                VillagerProfession = Math.Max(0, Array.IndexOf(Professions, profession.Replace("minecraft:", "")));
            if (data.TryGetNumber<int>("level", out var level))
                VillagerLevel = Math.Clamp(level, 1, 5);
        }
        VillagerXp = tag.TryGetNumber<int>("Xp", out var xp) ? Math.Max(0, xp) : 0;
        foodLevel = tag.TryGetNumber<byte>("FoodLevel", out var food) ? food : (byte)0;
        lastGossipDecay = tag.TryGetNumber<long>("LastGossipDecay", out var decayed) ? decayed : 0;
        offers = MerchantOffers.Read(tag);
        if (tag.TryGetNumber<int>("ObsidianTradingLevel", out var unlocked))
            tradingLevel = Math.Clamp(unlocked, 0, 5);
        else
            tradingLevel = tag.HasTag("ObsidianOffers") || tag.HasTag("Offers") ? VillagerLevel : 0;
        restocks = tag.TryGetNumber<int>("RestocksToday", out var stock) ? Math.Clamp(stock, 0, 2) : 0;
        if (tag.TryGetNumber<long>("LastRestock", out var last))
            lastRestock = last;
        if (tag.TryGetNumber<long>("ObsidianRestockDay", out var day))
            restockDay = day;
        ReadOldClaims(tag);

        // The brain was built before the profession was read.
        RefreshBrain();
    }

    internal void RestoreVillagerOffers(NbtCompound tag)
    {
        offers = MerchantOffers.Read(tag);
        if (tag.HasTag("ObsidianOffers") || tag.HasTag("Offers"))
            tradingLevel = VillagerLevel;
    }

    // Vanilla's mob keeps its path when it's removed.
    private protected override void EndNavigation() => NavigationBackend.EndRequest();

    // Vanilla's LivingEntity.remove forgets everything. Only a death gives the claims back: a villager that's removed
    // without one leaves them taken.
    public override async ValueTask RemoveAsync()
    {
        foreach (var player in Level.GetPlayersInRange(Position, 16))
        {
            if (player.OpenedContainer is MerchantContainer merchant && ReferenceEquals(merchant.Merchant, this))
                await merchant.CloseAsync(player);
        }

        await base.RemoveAsync();
        foreach (var key in MemoryStore.Keys.Where(key => key != VanillaMemories.AttackTarget))
        {
            MemoryStore.Erase(key);
        }
    }
}

internal sealed class VillagerAvoidThreatGoal(Villager villager) : NavigationGoal(villager, 1.2)
{
    private IEntity? threat;
    private VectorD destination;

    public override bool CanStart()
    {
        if (villager.Random.Next(5) != 0)
            return false;
        threat = villager.GetEntitiesNear(12)
            .Where(entity => entity.Type is EntityType.Zombie or EntityType.Husk or EntityType.Drowned or
                EntityType.ZombieVillager or EntityType.Pillager or EntityType.Vindicator or EntityType.Evoker or EntityType.Ravager)
            .Where(entity => villager.IsValidTarget(entity) && villager.CanSee(entity))
            .MinBy(entity => (entity.Position - villager.Position).MagnitudeSquared());
        if (threat == null || RandomPosition.Find(villager, 16, threat.Position) is not VectorD point ||
            (point - threat.Position).MagnitudeSquared() <= (villager.Position - threat.Position).MagnitudeSquared())
        {
            return false;
        }

        destination = point;
        return true;
    }

    public override ValueTask StartAsync()
    {
        MoveTo(destination);
        return default;
    }

    public override bool CanContinue() => threat != null && villager.IsValidTarget(threat) &&
        villager.IsInRange(threat, 16) && Navigation.IsNavigating;

    public override void Stop()
    {
        base.Stop();
        threat = null;
    }
}

internal sealed class VillagerShelterGoal(Villager villager) : NavigationGoal(villager, 0.8)
{
    private VectorD destination;

    public override bool CanStart()
    {
        if (!villager.Level.HasDayCycle() ||
            !villager.Level.LevelData.Raining && villager.Level.DayTime is >= 0 and < 12000 ||
            villager.Terrain.GetSkyLight((Vector)villager.Position.Floor()) < 15 || villager.Random.Next(20) != 0)
        {
            return false;
        }

        var evaluator = new WalkNodeEvaluator(villager.PathBody);
        for (var attempt = 0; attempt < 10; attempt++)
        {
            var x = (int)Math.Floor(villager.Position.X) + villager.Random.Next(-16, 17);
            var z = (int)Math.Floor(villager.Position.Z) + villager.Random.Next(-16, 17);
            if (evaluator.FindGround(x, z, villager.Position.Y + villager.Random.Next(-3, 4)) is VectorD point &&
                villager.Terrain.GetSkyLight((Vector)point.Floor()) < 15)
            {
                destination = point;
                return true;
            }
        }
        return false;
    }

    public override ValueTask StartAsync()
    {
        MoveTo(destination);
        return default;
    }
    public override bool CanContinue() => Navigation.IsNavigating;
}
