namespace Obsidian.Entities.AI.Brain;

/// <summary>
/// A villager brain's schedule: which activity vanilla's <c>minecraft:villager_schedule</c> timeline gives its age at
/// the level's time of day. Each brain has its own, as it keeps when it last looked.
/// </summary>
internal sealed class VillagerSchedule(bool isBaby)
{
    private const int DayLength = 24000;

    // It looks again only once more than this many ticks have passed.
    private const long TicksBetweenChecks = 20;

    // Each activity with the time of day it starts at. Before the first, the last of the day before goes on.
    private static readonly (int From, BrainActivity Activity)[] adultDay =
    [
        (10, BrainActivity.Idle),
        (2000, VillagerAi.Work),
        (9000, VillagerAi.Meet),
        (11000, BrainActivity.Idle),
        (12000, VillagerAi.Rest),
    ];

    private static readonly (int From, BrainActivity Activity)[] babyDay =
    [
        (10, BrainActivity.Idle),
        (3000, VillagerAi.Play),
        (6000, BrainActivity.Idle),
        (10000, VillagerAi.Play),
        (12000, VillagerAi.Rest),
    ];

    private long lastCheck = -9999;

    /// <summary>
    /// Switches the brain to the scheduled activity when a check is due and it isn't running it, or to its default one
    /// if the scheduled one can't start, as vanilla's <c>Brain.updateActivityFromSchedule</c>.
    /// </summary>
    public void Update(MobBrain brain)
    {
        var clock = brain.Mob.Level.LevelData;
        if (clock.GameTime - this.lastCheck <= TicksBetweenChecks)
            return;

        this.lastCheck = clock.GameTime;
        var scheduled = this.ActivityAt(clock.DayTime);
        if (!brain.IsActive(scheduled))
            brain.SetActivityIfPossible(scheduled);
    }

    private BrainActivity ActivityAt(int dayTime)
    {
        var day = isBaby ? babyDay : adultDay;
        var time = dayTime % DayLength;
        if (time < 0)
            time += DayLength;

        var activity = day[^1].Activity;
        foreach (var (from, started) in day)
        {
            if (time >= from)
                activity = started;
        }

        return activity;
    }
}
