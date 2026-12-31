using Obsidian.API.AI;

namespace Obsidian.Entities.AI.Brain;

/// <summary>What villagers do around the bell they meet at.</summary>
internal static class VillagerMeetBehaviors
{
    private const double StrollDistance = 40;

    // Vanilla's SocializeAtBell: one try in this many goes on, this near the bell, with someone this near, squared.
    private const int SocializeInterval = 100;
    private const double BellDistance = 4;
    private const double PartnerDistanceSquared = 32;
    private const float SocializeSpeed = 0.3f;

    /// <summary>Vanilla's <c>StrollAroundPoi</c> for the meeting point.</summary>
    public static OneShotBehavior StrollAroundBell() =>
        VillagerWorkBehaviors.StrollAround("meeting_point", VanillaMemories.MeetingPoint, StrollDistance);

    /// <summary>
    /// Vanilla's <c>SocializeAtBell</c>: beside the bell, now and then turns to the nearest villager it sees and walks
    /// up to it. The level's random decides on every try, before anything else is asked.
    /// </summary>
    /// <remarks>It takes the turn, doing nothing, when the villagers it sees are all too far away.</remarks>
    public static OneShotBehavior SocializeAtBell() => new(
        "socialize_at_bell",
        [
            (VanillaMemories.WalkTarget, MemoryState.Registered),
            (VanillaMemories.LookTarget, MemoryState.Registered),
            (VanillaMemories.MeetingPoint, MemoryState.Present),
            (VanillaMemories.VisibleMobs, MemoryState.Present),
            (VanillaMemories.InteractionTarget, MemoryState.Absent),
        ],
        context =>
        {
            var mob = context.Mob;
            var memories = context.Memories;
            if (context.NextLevelInt(SocializeInterval) != 0
                || !VillagerWorkBehaviors.IsNearPlace(context, VanillaMemories.MeetingPoint, BellDistance, out _)
                || !memories.TryGet(VanillaMemories.VisibleMobs, out var visible)
                || visible.FindClosest(entity => entity.Type == EntityType.Villager) is null)
            {
                return false;
            }

            var partner = visible.FindClosest(entity => entity.Type == EntityType.Villager
                && (entity.Position - mob.Position).MagnitudeSquared() <= PartnerDistanceSquared);
            if (partner is null)
                return true;

            var feet = new PositionTarget.Entity(partner, false);
            memories.Set(VanillaMemories.InteractionTarget, partner);
            memories.Set(VanillaMemories.LookTarget, new PositionTarget.Entity(partner, true));
            memories.Set(VanillaMemories.WalkTarget, new WalkTarget(feet, SocializeSpeed, 1));
            return true;
        });
}