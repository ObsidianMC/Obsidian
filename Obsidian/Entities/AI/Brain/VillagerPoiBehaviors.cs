using Obsidian.API.AI;
using Obsidian.WorldData;

namespace Obsidian.Entities.AI.Brain;

/// <summary>
/// What a villager does with the points of interest it claims, or is about to: finding, checking, walking to, handing
/// on and giving up its bed, workstation and meeting point. Only the searches draw, except where a member says so.
/// </summary>
internal static class VillagerPoiBehaviors
{
    private const byte HappyEvent = 14;
    private const string SleepableBeds = "minecraft:villagers_can_sleep_on_bed";

    /// <summary>
    /// The search for a workstation of the profession, or for any without one. A place found is only a potential job
    /// site, until the villager gets there.
    /// </summary>
    public static AcquirePoiBehavior AcquireJobSite(int profession) => new(
        "acquire_poi:potential_job_site",
        [(VanillaMemories.JobSite, MemoryState.Absent), (VanillaMemories.PotentialJobSite, MemoryState.Absent)],
        VanillaMemories.PotentialJobSite,
        type => VillagerClaims.IsWantedJob(profession, type),
        adultsOnly: true);

    /// <summary>The search for a bed, which babies make too. A bed someone lies in won't do.</summary>
    public static AcquirePoiBehavior AcquireHome() => new(
        "acquire_poi:home",
        [(VanillaMemories.Home, MemoryState.Absent)],
        VanillaMemories.Home,
        VillagerClaims.IsHome,
        adultsOnly: false,
        HappyEvent,
        (level, position) => level.BlockUpdates.GetBlock(position) is IBlock block && IsBed(block) && !IsOccupied(block));

    /// <summary>The search for a bell to meet at.</summary>
    public static AcquirePoiBehavior AcquireMeetingPoint() => new(
        "acquire_poi:meeting_point",
        [(VanillaMemories.MeetingPoint, MemoryState.Absent)],
        VanillaMemories.MeetingPoint,
        VillagerClaims.IsMeetingPoint,
        adultsOnly: true,
        HappyEvent);

    private static bool IsBed(IBlock block) => TagsRegistry.Contains("block", SleepableBeds, block.RegistryId);

    private static bool IsOccupied(IBlock block) => block.GetProperty("occupied") == "true";
}
