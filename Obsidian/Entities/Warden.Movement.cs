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

    // What a fall gains each tick, before drag.
    private const double Gravity = 0.08;

    /// <summary>Whether the warden dug itself in, or gave up on it, and goes away as this tick of it ends.</summary>
    internal bool IsLeaving { get; private set; }

    // Vanilla keeps the path of a mob it takes away.
    private protected override void EndNavigation() => NavigationBackend.EndRequest();

    private protected override bool LeavesBeforeTick => true;

    /// <summary>
    /// Takes the warden out of its level once it has moved. Vanilla discards it at once, which empties its memories,
    /// but still finishes the tick it's in.
    /// </summary>
    internal void Leave()
    {
        IsLeaving = true;
        ForgetAll();
    }

    // Vanilla's Entity.move ends early for a warden that was discarded in the same tick: the ground it stands on
    // doesn't stop its fall.
    protected override VectorD Travel()
    {
        var fall = Motion.Y;
        var position = base.Travel();
        if (IsLeaving && VerticalCollision)
            Motion = new VectorD(Motion.X, (fall - Gravity) * 0.98f, Motion.Z);

        return position;
    }

    private protected override async ValueTask AfterTravelAsync()
    {
        if (IsLeaving)
        {
            await RemoveAsync();
            return;
        }

        if (Vehicle is null && Level is AbstractLevel level)
            TakeStep(level);

        await base.AfterTravelAsync();
    }

    // Clients show how much air it has left, so they hear of each change.
    protected override async ValueTask TickAirSupplyAsync()
    {
        var previous = Air;
        await base.TickAirSupplyAsync();
        if (Air != previous && !IsRemoved)
            SynchronizeMetadata();
    }

    public override async ValueTask RemoveAsync()
    {
        await base.RemoveAsync();
        ForgetAll();
    }

    // Vanilla's LivingEntity.remove empties the brain's memories. A plugin's own keys aren't the brain's, and the mob's
    // removal drops the attack target itself.
    private void ForgetAll()
    {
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
            HeldMovementEvent = (kind, Position, moved);
        else
            level.EmitMovementGameEvent(this, kind, Position, moved);
    }
}
