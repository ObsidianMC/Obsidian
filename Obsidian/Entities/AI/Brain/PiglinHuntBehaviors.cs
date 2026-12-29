using Obsidian.API.AI;

namespace Obsidian.Entities.AI.Brain;

/// <summary>
/// The brain behaviours with which the ordinary piglin hunts hoglins: starting a hunt with the adults near it, and
/// resting from hunting once the hoglin is dead. Each matches vanilla's behaviour of the same job, its memory conditions
/// and the order of its draws from the level's random.
/// </summary>
internal static class PiglinHuntBehaviors
{
    /// <summary>
    /// Vanilla's <c>StartHuntingHoglin</c>: an adult that sees a hoglin it may hunt, isn't angry and hasn't hunted lately
    /// gets angry at it for <paramref name="angerTicks"/> and tells the adults near it, unless an adult it sees has
    /// hunted lately. All of them then rest from hunting for a while. It doesn't ask whether the piglin hunts at all.
    /// </summary>
    public static OneShotBehavior StartHunting(int angerTicks) => new(
        "start_hunting_hoglin",
        [
            (VanillaMemories.NearestVisibleHuntableHoglin, MemoryState.Present),
            (VanillaMemories.AngryAt, MemoryState.Absent),
            (VanillaMemories.HuntedRecently, MemoryState.Absent),
            (VanillaMemories.NearestVisibleAdultPiglins, MemoryState.Registered),
        ],
        context =>
        {
            var visibleAdults = VisibleAdults(context);
            if (context.Mob is not Piglin { IsBaby: false } piglin
                || visibleAdults.Any(HasHuntedRecently)
                || !context.Memories.TryGet(VanillaMemories.NearestVisibleHuntableHoglin, out var hoglin))
            {
                return false;
            }

            // Vanilla's order of the cooldowns, each a draw: one with the piglin's own anger, a second for itself, one
            // with the anger of each adult it tells, and one for each adult it sees, a brute included.
            if (VanillaSensor.IsAttackableIgnoringSight(piglin, hoglin))
            {
                context.Memories.Erase(VanillaMemories.CantReachWalkTargetSince);
                context.Memories.Set(VanillaMemories.AngryAt, hoglin.Uuid, angerTicks);
                PiglinAnger.PostponeHunt(piglin);
            }

            PiglinAnger.PostponeHunt(piglin);
            PiglinAnger.TellAdults(piglin, hoglin);
            foreach (var adult in visibleAdults)
                PiglinAnger.PostponeHunt(adult);

            return true;
        });

    /// <summary>
    /// Vanilla's <c>RememberIfHoglinWasKilled</c>: a piglin whose target is a dead hoglin rests from hunting for a while,
    /// counted anew.
    /// </summary>
    public static OneShotBehavior RestAfterKill() => new(
        "remember_if_hoglin_was_killed",
        [
            (VanillaMemories.AttackTarget, MemoryState.Present),
            (VanillaMemories.HuntedRecently, MemoryState.Registered),
        ],
        context =>
        {
            if (context.Memories.TryGet(VanillaMemories.AttackTarget, out var target)
                && target.Type == EntityType.Hoglin
                && target.Health <= 0)
            {
                PiglinAnger.PostponeHunt(context.Mob);
            }

            return true;
        });

    private static Mob[] VisibleAdults(in BrainContext context) =>
        context.Memories.TryGet(VanillaMemories.NearestVisibleAdultPiglins, out var adults)
            ? [.. PiglinAnger.StillWith(context.Mob, adults)]
            : [];

    private static bool HasHuntedRecently(Mob adult) => adult.MemoryStore.Has(VanillaMemories.HuntedRecently);
}
