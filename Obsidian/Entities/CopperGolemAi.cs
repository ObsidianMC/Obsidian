using Obsidian.API.AI;
using Obsidian.Entities.AI;
using Obsidian.Entities.AI.Brain;

namespace Obsidian.Entities;

internal static class CopperGolemAi
{
    private static readonly BrainActivity[] Activities = [BrainActivity.Idle];

    public static MobBrain CreateBrain(CopperGolem golem)
    {
        BrainSensor[] sensors = [new NearestLivingEntitiesSensor(), new HurtBySensor()];
        golem.MemoryStore.Register(VanillaMemories.DoorsToClose);
        return new MobBrain(golem, sensors, [Core(), Idle()]);
    }

    public static void UpdateActivity(MobBrain brain) => brain.SetFirstValidActivity(Activities);

    private static ActivityGraph Core() => new(
        BrainActivity.Core,
        [
            (0, new AnimalPanicBehavior(1.5f)),
            (1, new LookAtTargetBehavior(45, 90)),
            (2, new MoveToTargetBehavior()),
            (3, new InteractWithDoorBehavior()),
            (4, new CountDownCooldownBehavior(VanillaMemories.GazeCooldownTicks)),
            (5, new CountDownCooldownBehavior(VanillaMemories.TransportItemsCooldownTicks)),
        ],
        [],
        []);

    private static ActivityGraph Idle()
    {
        var stroll = new OneShotBehavior("random_stroll", [(VanillaMemories.WalkTarget, MemoryState.Absent)], context =>
        {
            var point = RandomPosition.Find((CopperGolem)context.Mob, 2, 2, land: true);
            context.Memories.Set(
                VanillaMemories.WalkTarget,
                point is VectorD position ? AnimalBehaviors.WalkToBlock(position, 1, 0) : null);
            return true;
        });
        var gate = new GateBehavior(
            "run_one",
            [(VanillaMemories.WalkTarget, MemoryState.Absent),
                (VanillaMemories.TransportItemsCooldownTicks, MemoryState.Present)],
            [],
            shuffled: true,
            runOne: true,
            [(stroll, 1), (new DoNothingBehavior(30, 60), 1)]);

        return new ActivityGraph(
            BrainActivity.Idle,
            [(0, new CopperTransportBehavior()), (1, CopperPlayerGaze.Create()), (2, gate)],
            [],
            []);
    }
}
