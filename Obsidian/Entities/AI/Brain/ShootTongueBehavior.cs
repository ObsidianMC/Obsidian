using Obsidian.API.AI;

namespace Obsidian.Entities.AI.Brain;

/// <summary>Vanilla's <c>ShootTongue</c>: walks up to the prey, pulls it in with the tongue and eats it.</summary>
internal sealed class ShootTongueBehavior() : TimedBehavior(
    "shoot_tongue",
    [
        (VanillaMemories.WalkTarget, MemoryState.Absent),
        (VanillaMemories.LookTarget, MemoryState.Registered),
        (VanillaMemories.AttackTarget, MemoryState.Present),
        (VanillaMemories.IsPanicking, MemoryState.Absent),
    ],
    100,
    100)
{
    private const float CatchDistance = 1.75f;
    private const float ShortestPull = 1.0E-5f;
    private const int CatchTicks = 6;
    private const int EatTicks = 10;

    private Phase phase;
    private int phaseTicks;
    private int walkRefresh;

    /// <summary>What it's doing, how long it still keeps its walk target, and how far the catch or meal is.</summary>
    internal (Phase Phase, int WalkRefresh, int PhaseTicks) State => (this.phase, this.walkRefresh, this.phaseTicks);

    internal enum Phase
    {
        Chasing,
        Catching,
        Eating,
        Done,
    }

    protected override bool CanStart(in BrainContext context)
    {
        var frog = (Frog)context.Mob;
        context.Memories.TryGet(VanillaMemories.AttackTarget, out var prey);
        if (!CanReach(frog, prey!))
        {
            frog.Brain!.ChangeTarget(null, TargetReason.Forgotten);
            RememberUnreachable(context, prey!.Uuid);
            return false;
        }
        return frog.Pose != Pose.Croaking && Frog.IsPrey(prey!);
    }

    protected override void Start(in BrainContext context)
    {
        context.Memories.TryGet(VanillaMemories.AttackTarget, out var prey);
        context.Memories.Set(VanillaMemories.LookTarget, new PositionTarget.Entity(prey!, true));
        ((Frog)context.Mob).ShowTongueTarget(prey!.EntityId);
        WalkTo(context, prey);
        this.walkRefresh = 10;
        this.phase = Phase.Chasing;
    }

    protected override bool CanContinue(in BrainContext context) =>
        this.phase != Phase.Done
        && context.Memories.Has(VanillaMemories.AttackTarget)
        && !context.Memories.Has(VanillaMemories.IsPanicking);

    protected override void Tick(in BrainContext context)
    {
        var frog = (Frog)context.Mob;
        context.Memories.TryGet(VanillaMemories.AttackTarget, out var prey);
        frog.ShowTongueTarget(prey!.EntityId);

        switch (this.phase)
        {
            case Phase.Chasing:
                this.Chase(context, frog, prey);
                break;
            case Phase.Catching:
                if (this.phaseTicks++ < CatchTicks)
                    break;

                this.phase = Phase.Eating;
                frog.PlayLevelSound("minecraft:entity.frog.eat", SoundCategory.Neutral, volume: 2);
                var eating = context;
                frog.Brain!.Defer(() => EatAsync(eating, frog, (Living)prey));
                break;
            case Phase.Eating:
                if (this.phaseTicks >= EatTicks)
                    this.phase = Phase.Done;
                else
                    this.phaseTicks++;
                break;
        }
    }

    protected override void Finish(in BrainContext context)
    {
        var frog = (Frog)context.Mob;
        if (context.Memories.Has(VanillaMemories.AttackTarget))
            frog.Brain!.ChangeTarget(null, TargetReason.Forgotten);

        frog.ShowTongueTarget(null);
        frog.ShowPose(Pose.Standing);
    }

    private void Chase(in BrainContext context, Frog frog, ILiving prey)
    {
        var pull = frog.Position - prey.Position;
        var distance = pull.Magnitude;
        if ((float)distance < CatchDistance)
        {
            frog.PlayLevelSound("minecraft:entity.frog.tongue", SoundCategory.Neutral, volume: 2);
            frog.ShowPose(Pose.UsingTongue);

            // Vanilla's Vec3.normalize gives prey right on the frog no motion.
            var direction = distance < ShortestPull ? VectorD.Zero : pull.Normalize();
            ((Entity)prey).Motion = direction * 0.75;
            this.phaseTicks = 0;
            this.phase = Phase.Catching;
        }
        else if (this.walkRefresh <= 0)
        {
            WalkTo(context, prey);
            this.walkRefresh = 10;
        }
        else
        {
            this.walkRefresh--;
        }
    }

    // The phase has already moved on when this runs, so a hit a plugin holds up is never repeated.
    private static async ValueTask EatAsync(BrainContext context, Frog frog, Living prey)
    {
        // Vanilla bites only prey that is still alive, so a corpse that was there before the bite is left alone.
        if (!frog.CanGoOnIn(context.Level) || !IsStillThere(context, prey) || prey.Health <= 0)
            return;

        await prey.DamageCombatAsync(frog, frog.AttackDamage, CombatDamageKind.Melee);
        if (frog.CanGoOnIn(context.Level) && prey.Health <= 0 && IsStillThere(context, prey))
            await prey.RemoveAsync();
    }

    private static bool IsStillThere(in BrainContext context, Living prey) =>
        ReferenceEquals(prey.Level, context.Level)
        && ReferenceEquals(context.Level.FindEntity(prey.Uuid), prey);

    private static bool CanReach(Frog frog, ILiving prey)
    {
        var goal = prey.Position.Floor();
        if (frog.NavigationBackend.ProbePath((Vector)goal, reach: 0) is not { Nodes.Count: > 0 } path)
            return false;

        var gap = path.Nodes[^1].Floor() - goal;
        return Math.Abs(gap.X) + Math.Abs(gap.Y) + Math.Abs(gap.Z) < CatchDistance;
    }

    private static void WalkTo(in BrainContext context, ILiving prey)
    {
        var cell = new PositionTarget.Block((Vector)prey.Position.Floor());
        context.Memories.Set(VanillaMemories.WalkTarget, new WalkTarget(cell, 2, 0));
    }

    // Vanilla keeps the last five, and any failure renews the whole list for 100 ticks.
    private static void RememberUnreachable(in BrainContext context, Guid prey)
    {
        context.Memories.TryGet(VanillaMemories.UnreachableTongueTargets, out var known);
        List<Guid> targets = [.. known ?? []];
        if (!targets.Contains(prey))
        {
            if (targets.Count == 5)
                targets.RemoveAt(0);
            targets.Add(prey);
        }
        context.Memories.Set(VanillaMemories.UnreachableTongueTargets, targets, 100);
    }
}
