using Obsidian.API.AI;
using Obsidian.WorldData;

namespace Obsidian.Entities.AI.Brain;

/// <summary>
/// The controls only a villager's brain has, and the placeholders of those not built yet.
/// </summary>
internal static class VillagerBehaviors
{
    // How near, squared, whoever hurt a villager has to be for it to stay in panic.
    private const double SafeDistanceSquared = 36;

    // A villager looks into the raid at its place on one tick in this many.
    private const int RaidCheckInterval = 20;

    /// <summary>
    /// A control that isn't built yet. It has vanilla's place in the brain and registers the memories vanilla's names,
    /// and never starts.
    /// </summary>
    /// <param name="name">Vanilla's name of the control, and its subject where a brain has several.</param>
    /// <param name="conditions">Vanilla's entry conditions.</param>
    public static OneShotBehavior NotBuilt(
        string name,
        params (MemoryKey Key, MemoryState State)[] conditions) => new(name, conditions, _ => false);

    /// <summary>
    /// Vanilla's <c>UpdateActivityFromSchedule</c>, the last control of a scheduled activity.
    /// </summary>
    public static OneShotBehavior FollowSchedule(VillagerSchedule schedule) => new(
        "update_activity_from_schedule",
        [],
        context =>
        {
            schedule.Update(context.Mob.Brain!);
            return true;
        });

    /// <summary>
    /// Vanilla's <c>SetRaidStatus</c>. Its roll comes from the level's random whether or not there is a raid; what a
    /// raid at the villager's place does isn't built yet.
    /// </summary>
    public static OneShotBehavior SetRaidStatus() => new(
        "set_raid_status",
        [],
        context => context.NextLevelInt(RaidCheckInterval) == 0);

    /// <summary>
    /// Vanilla's <c>VillagerCalmDown</c>: once nothing threatens the villager, forgets who hurt it and goes back to its
    /// schedule.
    /// </summary>
    public static OneShotBehavior CalmDown(VillagerSchedule schedule) => new(
        "villager_calm_down",
        [
            (VanillaMemories.HurtBy, MemoryState.Registered),
            (VanillaMemories.HurtByEntity, MemoryState.Registered),
            (VanillaMemories.NearestHostile, MemoryState.Registered),
        ],
        context =>
        {
            var memories = context.Memories;
            var isAttackerNear = memories.TryGet(VanillaMemories.HurtByEntity, out var attacker)
                && (attacker.Position - context.Mob.Position).MagnitudeSquared() <= SafeDistanceSquared;
            if (isAttackerNear || VillagerPanicTriggerBehavior.IsThreatened(memories))
                return true;

            memories.Erase(VanillaMemories.HurtBy);
            memories.Erase(VanillaMemories.HurtByEntity);
            schedule.Update(context.Mob.Brain!);
            return true;
        });

    /// <summary>
    /// Vanilla's <c>SetEntityLookTarget</c> for a mob category, by vanilla's name of it: looks at the nearest visible
    /// mob of it within <paramref name="maxDistance"/>.
    /// </summary>
    public static OneShotBehavior LookAtCategory(string category, float maxDistance) => SocialBehaviors.LookAt(
        entity => entity is Mob mob && MobSpawner.SpawnCategory(mob) == category,
        maxDistance);
}

/// <summary>
/// The place of vanilla's <c>AcquirePoi</c> for a potential job site. The search needs the points of interest, which
/// aren't built yet, so it never starts.
/// </summary>
internal sealed class JobSiteSearchBehavior() : BrainBehavior("acquire_poi:potential_job_site")
{
    public override IEnumerable<MemoryKey> Memories => [VanillaMemories.JobSite, VanillaMemories.PotentialJobSite];

    /// <summary>The game time of the next search, or 0 before the first is set.</summary>
    internal long NextScan => 0;

    public override bool TryStart(in BrainContext context) => false;

    public override void TickOrStop(in BrainContext context) => this.Stop(context);

    public override void Stop(in BrainContext context) => this.IsRunning = false;
}

/// <summary>
/// Vanilla's <c>VillagerPanicTrigger</c>: while something hurt or threatens the villager, drops what it was doing and
/// panics. It starts, and draws its fixed run time from the level's random, on every tick it isn't running, and
/// stops again on that tick without a threat. Calling an iron golem isn't built yet.
/// </summary>
internal sealed class VillagerPanicTriggerBehavior() : TimedBehavior("villager_panic_trigger", [], 60, 60)
{
    /// <summary>Whether something hurt the villager lately or a hostile mob is near it.</summary>
    public static bool IsThreatened(MobMemories memories) =>
        memories.Has(VanillaMemories.HurtBy) || memories.Has(VanillaMemories.NearestHostile);

    protected override bool CanContinue(in BrainContext context) => IsThreatened(context.Memories);

    protected override void Start(in BrainContext context)
    {
        var memories = context.Memories;
        if (!IsThreatened(memories))
            return;

        var brain = context.Mob.Brain!;
        if (!brain.IsActive(VillagerAi.Panic))
        {
            memories.Erase(VanillaMemories.Path);
            memories.Erase(VanillaMemories.WalkTarget);
            memories.Erase(VanillaMemories.LookTarget);
            memories.Erase(VanillaMemories.BreedTarget);
            memories.Erase(VanillaMemories.InteractionTarget);
        }

        brain.SetActivityIfPossible(VillagerAi.Panic);
    }
}
