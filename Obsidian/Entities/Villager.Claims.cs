using Obsidian.API.AI;
using Obsidian.Entities.AI.Brain;
using Obsidian.Nbt;
using Obsidian.WorldData;

namespace Obsidian.Entities;

// The villager's claims on points of interest, which its brain remembers, and what comes and goes with them.
public sealed partial class Villager
{
    // The memories of what a villager claims, in the order vanilla gives it all back.
    private static readonly MemoryKey<GlobalPos>[] claims =
    [
        VanillaMemories.Home,
        VanillaMemories.JobSite,
        VanillaMemories.PotentialJobSite,
        VanillaMemories.MeetingPoint,
    ];

    /// <summary>The bed the villager claimed in the level it's in, or null without one there.</summary>
    internal Vector? Home =>
        MemoryStore.Peek(VanillaMemories.Home) is GlobalPos home && home.Dimension == Level.DimensionName
            ? home.Pos
            : null;

    /// <summary>
    /// Changes the profession, as vanilla's <c>setVillagerData</c> and <c>refreshBrain</c> do together: the offers of
    /// the old one go, and the brain is built again for the new one.
    /// </summary>
    /// <param name="profession">Its number in <see cref="Professions"/>.</param>
    internal void ChangeProfession(int profession)
    {
        if (profession != VillagerProfession)
        {
            VillagerProfession = profession;
            offers = [];
            tradingLevel = 0;
            SynchronizeMetadata();
        }

        RefreshBrain();
    }

    /// <summary>
    /// Vanilla's <c>Villager.releasePoi</c>: gives back the ticket of the place a memory holds, wherever it is, if
    /// there's still a point of interest of the memory's kind. The memory stays.
    /// </summary>
    internal void ReleaseClaim(MemoryKey<GlobalPos> claim)
    {
        if (FindClaim(claim) is var (pois, position))
            pois.Release(position);
    }

    // Vanilla's Villager.die: the claims are free before the loot drops, and the dying villager still remembers them.
    protected override async ValueTask OnDeathAsync(IEntity source)
    {
        foreach (var claim in claims)
        {
            ReleaseClaim(claim);
        }

        await base.OnDeathAsync(source);
    }

    // The index and position of a remembered place whose ticket the villager holds, as far as its type tells. A
    // workstation has to be its profession's own.
    private (PoiIndex Pois, Vector Position)? FindClaim(MemoryKey<GlobalPos> claim)
    {
        if (MemoryStore.Peek(claim) is not GlobalPos place)
            return null;

        var pois = VillagerClaims.PoisOf(Level, place.Dimension);
        if (pois?.Find(place.Pos) is not Poi poi)
            return null;

        var isOwnKind = claim == VanillaMemories.Home && VillagerClaims.IsHome(poi.Type)
            || claim == VanillaMemories.JobSite && VillagerClaims.IsHeldJob(VillagerProfession, poi.Type)
            || claim == VanillaMemories.PotentialJobSite && VillagerClaims.IsAnyJob(poi.Type)
            || claim == VanillaMemories.MeetingPoint && VillagerClaims.IsMeetingPoint(poi.Type);
        return isOwnKind ? (pois, place.Pos) : null;
    }

    // A villager saved before its brain kept its claims has them in keys of Obsidian's own. The tickets aren't taken
    // here: its chunk may still be loading.
    private void LoadOldClaim(NbtCompound tag, string name, MemoryKey<GlobalPos> claim)
    {
        if (MemoryStore.Has(claim) || !tag.TryGetTag<NbtArray<int>>(name, out var saved) || saved.Count != 3)
            return;

        var values = saved.GetArray();
        MemoryStore.Set(claim, new GlobalPos
        {
            Dimension = Level.DimensionName,
            Pos = new Vector(values[0], values[1], values[2])
        });
    }
}
