using Obsidian.API.AI;
using Obsidian.Entities.AI.Brain;
using Obsidian.Nbt;
using Obsidian.Nbt.Interfaces;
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

    // The keys of Obsidian's own that held the claims before the brain did.
    private static readonly (string Tag, MemoryKey<GlobalPos> Claim)[] oldClaimTags =
    [
        ("ObsidianHome", VanillaMemories.Home),
        ("ObsidianJobSite", VanillaMemories.JobSite),
    ];

    // The claims read from those keys that no ticket was taken for yet (see TakeOldClaims).
    private readonly Dictionary<MemoryKey<GlobalPos>, GlobalPos> oldClaims = [];

    /// <summary>
    /// Whether a job site from an older save still waits for its chunk, so the villager may have one it doesn't
    /// remember yet.
    /// </summary>
    internal bool AwaitsOldJobClaim => oldClaims.ContainsKey(VanillaMemories.JobSite);

    /// <summary>The bed the villager claimed in the level it's in, or null without one there.</summary>
    internal Vector? Home => ClaimHere(VanillaMemories.Home);

    // The place a memory holds if it's in the level the villager is in, or null.
    private Vector? ClaimHere(MemoryKey<GlobalPos> claim) =>
        MemoryStore.Peek(claim) is GlobalPos place && place.Dimension == Level.DimensionName ? place.Pos : null;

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

            // Those a cure handed over unread go too, or a later load would bring them back.
            UnmodeledData.Remove("Offers");
            UnmodeledData.Remove("ObsidianOffers");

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
        await TellWitnessesAsync(source);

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

        return IsOwnKind(claim, poi.Type) ? (pois, place.Pos) : null;
    }

    private bool IsOwnKind(MemoryKey<GlobalPos> claim, PoiType type) =>
        claim == VanillaMemories.Home && VillagerClaims.IsHome(type)
            || claim == VanillaMemories.JobSite && VillagerClaims.IsHeldJob(VillagerProfession, type)
            || claim == VanillaMemories.PotentialJobSite && VillagerClaims.IsAnyJob(type)
            || claim == VanillaMemories.MeetingPoint && VillagerClaims.IsMeetingPoint(type);

    // Reads the claims of a save from before the brain kept them, whose tickets nobody took. One the brain remembers
    // already has its ticket. The keys go from what the villager was loaded with, so that no save brings them back.
    private void ReadOldClaims(NbtCompound tag)
    {
        oldClaims.Clear();
        foreach (var (name, claim) in oldClaimTags)
        {
            UnmodeledData.Remove(name);
            if (MemoryStore.Has(claim) || !tag.TryGetTag<NbtArray<int>>(name, out var saved) || saved.Count != 3)
                continue;

            var values = saved.GetArray();
            oldClaims[claim] = new GlobalPos
            {
                Dimension = Level.DimensionName,
                Pos = new Vector(values[0], values[1], values[2])
            };
        }
    }

    // Keeps the claims that still wait for their chunk.
    private void WriteOldClaims(INbtWriter writer)
    {
        foreach (var (name, claim) in oldClaimTags)
        {
            if (oldClaims.TryGetValue(claim, out var place))
                writer.WriteArray(name, new[] { place.Pos.X, place.Pos.Y, place.Pos.Z });
        }
    }

    // Takes the tickets of the claims an older save had, once the points of interest of their chunk are known. The
    // villager remembers a place only if it got a ticket there, and forgets one that's gone or that another has.
    private void TakeOldClaims()
    {
        if (oldClaims.Count == 0 || !Alive || Level is not AbstractLevel level)
            return;

        foreach (var (claim, place) in oldClaims)
        {
            var position = place.Pos;
            var isElsewhere = place.Dimension != level.DimensionName;
            var chunk = level.GetLoadedChunk(position.X >> 4, position.Z >> 4);
            if (!isElsewhere && (chunk is null || !level.Pois.HasCompared(chunk)))
                continue;

            oldClaims.Remove(claim);
            if (isElsewhere || MemoryStore.Has(claim))
                continue;

            // It's on its way to another job site by now, which would take the place of this one and leave its ticket
            // taken.
            if (claim == VanillaMemories.JobSite && MemoryStore.Has(VanillaMemories.PotentialJobSite))
                continue;

            var taken = level.Pois.Take(
                position,
                radius: 1,
                type => IsOwnKind(claim, type),
                (_, found) => found == position);
            if (taken is not null)
                MemoryStore.Set(claim, place);
        }
    }
}
