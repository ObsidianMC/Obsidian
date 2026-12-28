using Obsidian.API.AI;

namespace Obsidian.Entities.AI.Brain;

/// <summary>A mob's pose, collision size and friction while a brain-directed long jump is in flight.</summary>
internal interface ILongJumpMob
{
    EntityDimension JumpDimensions { get; }

    void SetJumpFriction(bool discard);

    void SetJumpPose(bool jumping);
}

/// <summary>Searches for a landing beyond walking reach, then holds the chosen launch for 40 ticks.</summary>
internal class LongJumpSearchBehavior(
    int horizontalRange,
    int verticalRange,
    float velocityMultiplier,
    int minCooldown,
    int maxCooldown,
    Func<string> launchSound,
    Func<PathfinderMob, Vector, bool>? landingPredicate = null) : TimedBehavior(
    "long_jump_search",
    [
        (VanillaMemories.LookTarget, MemoryState.Registered),
        (VanillaMemories.LongJumpCoolingDown, MemoryState.Absent),
        (VanillaMemories.LongJumpMidJump, MemoryState.Absent),
    ],
    200,
    200)
{
    private readonly List<(Vector Cell, int Weight)> candidates = [];
    private int remainingWeight;
    private VectorD start;
    private VectorD? launch;
    private long launchAt;
    private int attempts;

    /// <summary>Draws the next Fisher–Yates index from a stream independent of the mob and the level.</summary>
    internal Func<int, int> NextAngleSwap { get; set; } = Random.Shared.Next;

    /// <summary>How many cells are still to be drawn.</summary>
    internal int CandidateCount => this.candidates.Count;

    /// <summary>How many more cells it may try.</summary>
    internal int Attempts => this.attempts;

    /// <summary>The chosen launch, or null while it still searches.</summary>
    internal VectorD? Launch => this.launch;

    /// <summary>The game time it jumps at, once it has a launch.</summary>
    internal long LaunchAt => this.launchAt;

    protected override bool CanStart(in BrainContext context)
    {
        var mob = context.Mob;
        var startCell = (Vector)mob.Position.Floor();
        if (mob.MovementFlags.HasFlag(MovementFlags.OnGround)
            && !mob.InWater && !mob.InLava
            && mob.Terrain.GetBlock(startCell)?.RegistryId != BlockIds.HoneyBlock)
        {
            return true;
        }

        this.ApplyRetryCooldown(context);
        return false;
    }

    protected override void Start(in BrainContext context)
    {
        this.start = context.Mob.Position;
        this.launch = null;
        this.attempts = 20;
        this.candidates.Clear();
        this.remainingWeight = 0;

        var origin = (Vector)this.start.Floor();
        // Vanilla's cuboid iterator advances X fastest, then Y and Z. Weighted picks retain that ordering.
        for (var z = -horizontalRange; z <= horizontalRange; z++)
        {
            for (var y = -verticalRange; y <= verticalRange; y++)
            {
                for (var x = -horizontalRange; x <= horizontalRange; x++)
                {
                    var weight = x * x + y * y + z * z;
                    if (weight == 0)
                        continue;

                    this.candidates.Add((origin + new Vector(x, y, z), weight));
                    this.remainingWeight += weight;
                }
            }
        }
    }

    protected override bool CanContinue(in BrainContext context)
    {
        if (context.Mob.Position == this.start && !context.Mob.InWater
            && this.attempts > 0 && (this.launch.HasValue || this.HasCandidates))
        {
            return true;
        }

        if (!context.Memories.Has(VanillaMemories.LongJumpMidJump))
        {
            this.ApplyRetryCooldown(context);
            context.Memories.Erase(VanillaMemories.LookTarget);
        }
        return false;
    }

    protected override void Tick(in BrainContext context)
    {
        if (this.launch is not VectorD vector)
        {
            this.Search(context, (PathfinderMob)context.Mob);
            return;
        }

        if (context.GameTime < this.launchAt)
            return;

        var mob = context.Mob;
        mob.Yaw = mob.LookControl.BodyYaw;
        ((ILongJumpMob)mob).SetJumpFriction(true);
        var boost = mob.ActivePotionEffects.TryGetValue((int)PotionEffect.JumpBoost - 1, out var effect)
            ? 0.1f * (effect.EffectData.Amplifier + 1)
            : 0;
        var magnitude = vector.Magnitude;
        var launch = vector * ((magnitude + boost) / magnitude);
        // A launch with no speed (a goat without gravity) scales to NaN, which vanilla's velocity setter ignores.
        if (double.IsFinite(launch.X) && double.IsFinite(launch.Y) && double.IsFinite(launch.Z))
            mob.Motion = launch;

        context.Memories.Set(VanillaMemories.LongJumpMidJump, true);
        LongJumpFlight.PlaySound(context, launchSound());
    }

    protected override void Finish(in BrainContext context)
    {
        this.candidates.Clear();
        this.remainingWeight = 0;
    }

    protected virtual bool HasCandidates => this.remainingWeight > 0;

    /// <summary>Pulls one cell, leaving the others in order for the next weighted draw.</summary>
    protected virtual bool TryTakeCandidate(in BrainContext context, out Vector cell)
    {
        if (this.remainingWeight == 0)
        {
            cell = default;
            return false;
        }

        var ticket = context.NextLevelInt(this.remainingWeight);
        for (var index = 0; index < this.candidates.Count; index++)
        {
            var candidate = this.candidates[index];
            ticket -= candidate.Weight;
            if (ticket >= 0)
                continue;

            this.candidates.RemoveAt(index);
            this.remainingWeight -= candidate.Weight;
            cell = candidate.Cell;
            return true;
        }

        throw new InvalidOperationException("Long jump candidate weights do not match their sum.");
    }

    private void Search(in BrainContext context, PathfinderMob mob)
    {
        this.attempts--;
        var origin = (Vector)this.start.Floor();
        while (this.TryTakeCandidate(context, out var cell))
        {
            if (cell.X == origin.X && cell.Z == origin.Z)
                continue;

            var acceptable = landingPredicate?.Invoke(mob, cell) ?? DefaultLanding(mob, cell);
            if (!acceptable || this.FindLaunch(mob, (VectorD)cell + 0.5) is not VectorD vector)
                continue;

            var path = mob.NavigationBackend.ProbePath(cell, reach: 0, maxPathLength: 8);
            if (!mob.CanGoOnIn(context.Level))
                return;

            context.Memories.Set(VanillaMemories.LookTarget, new PositionTarget.Block(cell));
            if (path is { ReachedTarget: true })
                continue;

            this.launch = vector;
            this.launchAt = context.GameTime + 40;
            return;
        }
    }

    internal static bool DefaultLanding(PathfinderMob mob, Vector cell)
    {
        if (mob.Terrain.GetBlock(cell - new Vector(0, 1, 0))?.IsSolidRender() != true)
            return false;

        var type = PathTypeClassifier.Static(mob.Terrain, cell.X, cell.Y, cell.Z, mob.Level.DimensionType.Element.MinY);
        return mob.GetPathfindingMalus(type) == 0;
    }

    private VectorD? FindLaunch(PathfinderMob mob, VectorD destination)
    {
        Span<int> angles = [65, 70, 75, 80];
        for (var width = angles.Length; width > 1; width--)
        {
            var swap = this.NextAngleSwap(width);
            (angles[width - 1], angles[swap]) = (angles[swap], angles[width - 1]);
        }

        var speedLimit = (float)(mob.GetAttributeValueDouble("minecraft:jump_strength") * velocityMultiplier);
        foreach (var degrees in angles)
        {
            var velocity = LongJumpFlight.TryLaunchVector(mob, destination, degrees, speedLimit);
            if (velocity.HasValue)
                return velocity;
        }
        return null;
    }

    private void ApplyRetryCooldown(in BrainContext context) =>
        context.Memories.Set(VanillaMemories.LongJumpCoolingDown, SampleCooldown(context, minCooldown, maxCooldown) / 2);

    internal static int SampleCooldown(in BrainContext context, int min, int max) => min + context.NextLevelInt(max - min + 1);
}
