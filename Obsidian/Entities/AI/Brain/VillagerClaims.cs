using Obsidian.WorldData;

namespace Obsidian.Entities.AI.Brain;

/// <summary>
/// Which points of interest a villager's memories stand for, by its profession's number in
/// <see cref="Villager.Professions"/>.
/// </summary>
internal static class VillagerClaims
{
    private const int NoProfession = 0;

    // Each profession's own workstation type, null for the two without one.
    private static readonly PoiType?[] heldJobs =
        [.. Villager.Professions.Select(profession => PoiType.Get($"minecraft:{profession}"))];

    private static readonly PoiType home = PoiType.Get("minecraft:home")!;
    private static readonly PoiType meeting = PoiType.Get("minecraft:meeting")!;

    public static bool IsHome(PoiType type) => ReferenceEquals(type, home);

    public static bool IsMeetingPoint(PoiType type) => ReferenceEquals(type, meeting);

    /// <summary>Whether a villager without a profession could take one from it.</summary>
    public static bool IsAnyJob(PoiType type) => type.IsInTag("minecraft:acquirable_job_site");

    /// <summary>Whether it's the workstation of the profession.</summary>
    public static bool IsHeldJob(int profession, PoiType type) => ReferenceEquals(heldJobs[profession], type);

    /// <summary>
    /// Whether a villager of the profession looks for it: any workstation without one, its own kind with one, and
    /// none as a nitwit.
    /// </summary>
    public static bool IsWantedJob(int profession, PoiType type) =>
        profession == NoProfession ? IsAnyJob(type) : IsHeldJob(profession, type);

    /// <summary>The profession a workstation gives, or null if it gives none.</summary>
    public static int? ProfessionOf(PoiType type)
    {
        var profession = Array.IndexOf(heldJobs, type);
        return profession < 0 ? null : profession;
    }

    /// <summary>
    /// The points of interest of the level a claim is in, seen from another of the same world, or null if it isn't
    /// there.
    /// </summary>
    public static PoiIndex? PoisOf(ILevel level, string dimension)
    {
        if (level.DimensionName == dimension)
            return (level as AbstractLevel)?.Pois;

        var world = level as IWorld ?? (level as WorldData.Dimension)?.ParentWorld;
        return (world?.GetLevel(dimension) as AbstractLevel)?.Pois;
    }
}
