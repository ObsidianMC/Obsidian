using Obsidian.API.AI;
using Obsidian.WorldData.Portals;

namespace Obsidian.Entities.AI.Brain;

internal sealed class PrepareGoatRamBehavior() : TimedBehavior(
    "prepare_goat_ram",
    [
        (VanillaMemories.VisibleMobs, MemoryState.Present),
        (VanillaMemories.LookTarget, MemoryState.Registered),
        (VanillaMemories.RamCooldownTicks, MemoryState.Absent),
        (VanillaMemories.RamTarget, MemoryState.Absent),
    ],
    160,
    160)
{
    internal const int LowerHead = 58;
    internal const int RaiseHead = 59;
    private const int MinRunUp = 4;
    private const int MaxRunUp = 7;
    private const int HoldTicks = 20;

    private static readonly Vector[] Directions =
        [new(0, 0, -1), new(1, 0, 0), new(0, 0, 1), new(-1, 0, 0)];

    private sealed record RunUp(ILiving Target, Vector VictimCell, Vector StartCell);

    private RunUp? runUp;
    private long? arrivedAt;

    protected override void Start(in BrainContext context)
    {
        var goat = (Goat)context.Mob;
        context.Memories.TryGet(VanillaMemories.VisibleMobs, out var visible);
        var target = visible?.FindClosest(entity => CanRam(goat, entity));
        var next = target is null ? null : FindRunUp(context, goat, target);
        if (!goat.CanGoOnIn(context.Level))
            return;

        this.runUp = next;
        this.arrivedAt = null;
    }

    protected override bool CanContinue(in BrainContext context) =>
        this.runUp?.Target is ILiving { Health: > 0 } target
        && target is not (Mob { IsRemoved: true } or ArmorStand { IsRemoved: true })
        && ReferenceEquals(target.Level, context.Level)
        && ReferenceEquals(context.Level.FindEntity(target.Uuid), target);

    protected override void Tick(in BrainContext context)
    {
        var goat = (Goat)context.Mob;
        var plan = this.runUp!;
        var targetMoved = (Vector)plan.Target.Position.Floor() != plan.VictimCell;
        RunUp? next = null;
        if (targetMoved)
        {
            this.runUp = null;
            this.arrivedAt = null;
            goat.NavigationBackend.Stop();
            next = FindRunUp(context, goat, plan.Target);
            if (!goat.CanGoOnIn(context.Level))
                return;
        }

        var destination = new PositionTarget.Block(plan.StartCell);
        context.Memories.Set(VanillaMemories.WalkTarget, new WalkTarget(destination, 1.25f, 0));
        context.Memories.Set(VanillaMemories.LookTarget, new PositionTarget.Entity(plan.Target, true));

        if (targetMoved)
        {
            goat.SendEntityEvent(RaiseHead);
            this.runUp = next;
            return;
        }

        if ((Vector)goat.Position.Floor() != plan.StartCell)
            return;

        goat.SendEntityEvent(LowerHead);
        this.arrivedAt ??= context.GameTime;
        if (context.GameTime - this.arrivedAt < HoldTicks)
            return;

        var x = 0.5 + Math.Sign(plan.VictimCell.X - plan.StartCell.X) * 0.5;
        var z = 0.5 + Math.Sign(plan.VictimCell.Z - plan.StartCell.Z) * 0.5;
        var ramDestination = (VectorD)plan.VictimCell + new VectorD(x, 0, z);
        context.Memories.Set(VanillaMemories.RamTarget, ramDestination);
        goat.PlaySound(goat.GoatSound("prepare_ram"), pitch: goat.VoicePitch);
        this.runUp = null;
    }

    protected override void Finish(in BrainContext context)
    {
        this.runUp = null;
        this.arrivedAt = null;

        var goat = (Goat)context.Mob;
        if (!goat.CanGoOnIn(context.Level))
            return;

        if (context.Memories.Has(VanillaMemories.RamTarget))
            return;

        goat.SendEntityEvent(RaiseHead);
        context.Memories.Set(VanillaMemories.RamCooldownTicks, GoatAi.RamCooldown(goat).Min);
    }

    internal static bool CanRam(Goat goat, ILiving target)
    {
        if (target.Type == EntityType.Goat
            || target.Type == EntityType.ArmorStand && !goat.Level.LevelData.GetBooleanRule("mob_griefing")
            || !CombatBehaviors.CanAttack(goat, target)
            || VanillaSensor.IsTeammate(goat, target)
            || !goat.CanSee(target))
        {
            return false;
        }

        var bounds = target is Entity entity ? entity.CurrentBox : target.BoundingBox;
        var border = goat.Level.LevelData;
        var half = border.BorderSize * 0.5;
        return InsideAxis(bounds.Min.X, bounds.Max.X, border.BorderCenterX)
            && InsideAxis(bounds.Min.Z, bounds.Max.Z, border.BorderCenterZ);

        bool InsideAxis(double min, double max, double center)
        {
            const int limit = LevelPortals.WorldBorderLimit;
            var lower = Math.Clamp(center - half, -limit, limit);
            var upper = Math.Clamp(center + half, -limit, limit);
            // Vanilla's AABB check samples the upper corner just inside the box.
            var insetMax = max - 1e-5f;
            return min >= lower && min < upper && insetMax >= lower && insetMax < upper;
        }
    }

    private static RunUp? FindRunUp(in BrainContext context, Goat goat, ILiving target)
    {
        var victimCell = (Vector)target.Position.Floor();
        if (!LongJumpSearchBehavior.DefaultLanding(goat, victimCell))
            return null;

        var endpoints = new List<Vector>(Directions.Length);
        foreach (var direction in Directions)
        {
            var cell = victimCell;
            var distance = 0;
            while (distance < MaxRunUp && LongJumpSearchBehavior.DefaultLanding(goat, cell + direction))
            {
                cell += direction;
                distance++;
            }

            if (distance >= MinRunUp)
                endpoints.Add(cell);
        }

        var goatCell = goat.Position.Floor();
        foreach (var cell in endpoints.OrderBy(cell => ((VectorD)cell - goatCell).MagnitudeSquared()))
        {
            var path = goat.NavigationBackend.ProbePath(cell, reach: 0);
            if (!goat.CanGoOnIn(context.Level))
                return null;

            if (path is { ReachedTarget: true })
                return new RunUp(target, victimCell, cell);
        }
        return null;
    }
}
