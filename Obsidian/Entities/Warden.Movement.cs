using Obsidian.API.AI;
using Obsidian.Entities.AI.Brain;
using Obsidian.WorldData;

namespace Obsidian.Entities;

// The warden's footsteps, its air, and what its removal leaves behind.
public sealed partial class Warden
{
    private const float StepVolume = 10;

    // How much further it moves, in vanilla's moveDist, before its next step is heard.
    private const float StepLength = 0.55f;

    private protected override ValueTask AfterTravelAsync()
    {
        if (Vehicle is null && Level is AbstractLevel level)
            TakeStep(level);

        return base.AfterTravelAsync();
    }

    // Clients show how much air it has left, so they hear of each change.
    protected override async ValueTask TickAirSupplyAsync()
    {
        var previous = Air;
        await base.TickAirSupplyAsync();
        if (Air != previous && !IsRemoved)
            SynchronizeMetadata();
    }

    // Vanilla's LivingEntity.remove empties the brain's memories. A plugin's own keys aren't the brain's, and the mob's
    // removal drops the attack target itself.
    public override async ValueTask RemoveAsync()
    {
        await base.RemoveAsync();

        var memories = MemoryStore.Keys
            .Where(key => key.Owner is null && !ReferenceEquals(key, VanillaMemories.AttackTarget))
            .ToList();
        foreach (var key in memories)
        {
            MemoryStore.Erase(key);
        }
    }

    /// <summary>
    /// Vanilla's movement emission for the warden, whose steps are its own: heard from afar, and closer together than
    /// the whole blocks other mobs count by (<see cref="AbstractLevel.EmitMovementGameEventsAsync"/>, which leaves the
    /// warden out).
    /// </summary>
    private void TakeStep(AbstractLevel level)
    {
        var moved = Position - LastPosition;
        var distance = Math.Sqrt(moved.X * moved.X + moved.Z * moved.Z);
        GameEventStepDistance += (float)(distance * 0.6f);

        var walks = MovementFlags.HasFlag(MovementFlags.OnGround) && !Swimming;
        if (GameEventStepDistance <= NextGameEventStep || (!walks && !InWater))
            return;

        NextGameEventStep = GameEventStepDistance + StepLength;
        if (walks)
            PlaySound("minecraft:entity.warden.step", StepVolume);

        var kind = walks ? MobGameEvent.Step : MobGameEvent.Swim;

        // It lands before it steps, and the contact pass that lands it runs after its tick.
        if (HasLanding || ContactBounced)
            HeldMovementEvent = (kind, Position);
        else
            level.EmitGameEvent(kind, Position, this);
    }
}
