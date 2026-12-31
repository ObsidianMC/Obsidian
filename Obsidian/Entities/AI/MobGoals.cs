using Obsidian.API.AI;
using Obsidian.WorldData;
namespace Obsidian.Entities.AI;

internal static class RandomPosition
{
    /// <summary>
    /// DefaultRandomPos/LandRandomPos's ten sampled blocks. Draws and strict score comparison are seed-visible:
    /// X, Y, Z, then the two home-bias doubles. Land candidates rise out of solids only after the stability test.
    /// The best is what <paramref name="value"/> gives the most, or the mob's own walk target value without it.
    /// </summary>
    internal static VectorD? Find(
        PathfinderMob mob,
        int horizontal,
        int vertical,
        bool land,
        Func<Vector, double>? value = null)
    {
        VectorD? best = null;
        var score = double.NegativeInfinity;
        var restrict = Restricted(mob, horizontal);

        for (var attempt = 0; attempt < 10; attempt++)
        {
            var x = mob.Random.Next(2 * horizontal + 1) - horizontal;
            var y = mob.Random.Next(2 * vertical + 1) - vertical;
            var z = mob.Random.Next(2 * horizontal + 1) - horizontal;
            var sampled = TowardDirection(mob, horizontal, x, y, z);
            if (!Valid(mob, restrict, sampled))
                continue;

            var candidate = sampled;
            if (land)
            {
                candidate = RiseOutOfSolid(mob, sampled);
                if (IsWater(mob, candidate))
                    continue;
            }
            if (HasMalus(mob, candidate))
                continue;

            var weight = value?.Invoke(candidate) ?? mob.GetWalkTargetValue(candidate);
            if (!(weight > score))
                continue;
            score = weight;
            best = new VectorD(candidate.X + 0.5, candidate.Y, candidate.Z + 0.5);
        }
        return best;
    }

    /// <summary>
    /// DefaultRandomPos.getPosTowards: ten blocks within <paramref name="radians"/> either side of the direction to
    /// <paramref name="target"/>. Each attempt draws an angle float and a distance double, then the Y offset only when
    /// the offset stays within <paramref name="horizontal"/> on both axes, then the home-bias doubles.
    /// </summary>
    internal static VectorD? FindTowards(PathfinderMob mob, int horizontal, int vertical, VectorD target, double radians)
    {
        var direction = target - mob.Position;
        return FindWithinRadians(mob, horizontal, vertical, direction.X, direction.Z, radians);
    }

    /// <summary>DefaultRandomPos.getPosAway: like <see cref="FindTowards"/>, within a quarter turn of away from a point.</summary>
    internal static VectorD? FindAway(PathfinderMob mob, int horizontal, int vertical, VectorD from)
    {
        var direction = mob.Position - from;
        return FindWithinRadians(mob, horizontal, vertical, direction.X, direction.Z, (float)(Math.PI / 2));
    }

    /// <summary>
    /// LandRandomPos.getPosAway with a distance range: ten blocks on land within a quarter turn of away from
    /// <paramref name="from"/>, between <paramref name="minHorizontal"/> and <paramref name="maxHorizontal"/> away
    /// (times the square root of two, as vanilla scales it). A mob standing on <paramref name="from"/> draws a random
    /// direction first. Each attempt draws as <see cref="FindTowards"/>'s do; a block in a solid rises out of it.
    /// </summary>
    internal static VectorD? FindAwayOnLand(
        PathfinderMob mob,
        double minHorizontal,
        double maxHorizontal,
        int vertical,
        VectorD from)
    {
        var direction = mob.Position - from;
        if (direction.Magnitude == 0)
            direction = new VectorD(mob.Random.NextDouble() - 0.5, 0, mob.Random.NextDouble() - 0.5);

        VectorD? best = null;
        var score = double.NegativeInfinity;
        var restrict = Restricted(mob, maxHorizontal);
        var center = JavaMath.Atan2(direction.Z, direction.X) - (float)(Math.PI / 2);
        var radians = (double)(float)(Math.PI / 2);

        for (var attempt = 0; attempt < 10; attempt++)
        {
            var yaw = center + (2.0f * mob.Random.NextSingle() - 1.0f) * radians;
            var spread = Math.Sqrt(mob.Random.NextDouble());
            var distance = (minHorizontal + spread * (maxHorizontal - minHorizontal)) * JavaMath.SqrtOfTwo;
            var x = -distance * Math.Sin(yaw);
            var z = distance * Math.Cos(yaw);
            if (Math.Abs(x) > maxHorizontal || Math.Abs(z) > maxHorizontal)
                continue;

            var y = mob.Random.Next(2 * vertical + 1) - vertical;
            var sampled = TowardDirection(mob, maxHorizontal, Math.Floor(x), y, Math.Floor(z));
            if (!Valid(mob, restrict, sampled))
                continue;

            var landed = RiseOutOfSolid(mob, sampled);
            if (IsWater(mob, landed) || HasMalus(mob, landed))
                continue;

            var weight = mob.GetWalkTargetValue(landed);
            if (!(weight > score))
                continue;

            score = weight;
            best = new VectorD(landed.X + 0.5, landed.Y, landed.Z + 0.5);
        }
        return best;
    }

    /// <summary>
    /// BehaviorUtils.getRandomSwimmablePos: <see cref="Find"/>'s open sampling, drawn again up to ten more times while
    /// the chosen block isn't water a swimmer can path through.
    /// </summary>
    internal static VectorD? FindSwimmable(PathfinderMob mob, int horizontal, int vertical)
    {
        var position = Find(mob, horizontal, vertical, land: false);
        var count = 0;
        while (position is VectorD point && !IsWater(mob, (Vector)point.Floor()) && count++ < 10)
            position = Find(mob, horizontal, vertical, land: false);
        return position;
    }

    /// <summary>
    /// AirAndWaterRandomPos.getPos, for a flier or swimmer: ten blocks within <paramref name="radians"/> either side of
    /// a direction, up to <paramref name="horizontal"/> across and <paramref name="vertical"/> up or down, shifted by
    /// <paramref name="flyingHeight"/>. Unlike a land position it needs no stable ground; a block in a solid rises out
    /// of it. Each attempt draws as <see cref="FindTowards"/>'s do.
    /// </summary>
    internal static VectorD? FindInAir(
        PathfinderMob mob,
        int horizontal,
        int vertical,
        int flyingHeight,
        double directionX,
        double directionZ,
        double radians)
    {
        VectorD? best = null;
        var score = double.NegativeInfinity;
        var restrict = Restricted(mob, horizontal);
        var center = JavaMath.Atan2(directionZ, directionX) - (float)(Math.PI / 2);

        for (var attempt = 0; attempt < 10; attempt++)
        {
            var yaw = center + (2.0f * mob.Random.NextSingle() - 1.0f) * radians;
            var distance = Math.Sqrt(mob.Random.NextDouble()) * horizontal * JavaMath.SqrtOfTwo;
            var x = -distance * Math.Sin(yaw);
            var z = distance * Math.Cos(yaw);
            if (Math.Abs(x) > horizontal || Math.Abs(z) > horizontal)
                continue;

            var y = mob.Random.Next(2 * vertical + 1) - vertical + flyingHeight;
            var sampled = TowardDirection(mob, horizontal, Math.Floor(x), y, Math.Floor(z));
            if (mob.Level is AbstractLevel level && level.IsOutsideBuildHeight(sampled.Y))
                continue;
            if (restrict && !mob.IsWithinHome(sampled))
                continue;

            var candidate = RiseOutOfSolid(mob, sampled);
            if (HasMalus(mob, candidate))
                continue;

            var weight = mob.GetWalkTargetValue(candidate);
            if (!(weight > score))
                continue;
            score = weight;
            best = new VectorD(candidate.X + 0.5, candidate.Y, candidate.Z + 0.5);
        }
        return best;
    }

    private static VectorD? FindWithinRadians(
        PathfinderMob mob, int horizontal, int vertical, double directionX, double directionZ, double radians)
    {
        VectorD? best = null;
        var score = double.NegativeInfinity;
        var restrict = Restricted(mob, horizontal);
        var center = JavaMath.Atan2(directionZ, directionX) - (float)(Math.PI / 2);

        for (var attempt = 0; attempt < 10; attempt++)
        {
            var yaw = center + (2.0f * mob.Random.NextSingle() - 1.0f) * radians;
            var distance = Math.Sqrt(mob.Random.NextDouble()) * horizontal * JavaMath.SqrtOfTwo;
            var x = -distance * Math.Sin(yaw);
            var z = distance * Math.Cos(yaw);
            if (Math.Abs(x) > horizontal || Math.Abs(z) > horizontal)
                continue;

            var y = mob.Random.Next(2 * vertical + 1) - vertical;
            var sampled = TowardDirection(mob, horizontal, Math.Floor(x), y, Math.Floor(z));
            if (!Valid(mob, restrict, sampled) || HasMalus(mob, sampled))
                continue;

            var weight = mob.GetWalkTargetValue(sampled);
            if (!(weight > score))
                continue;
            score = weight;
            best = new VectorD(sampled.X + 0.5, sampled.Y, sampled.Z + 0.5);
        }
        return best;
    }

    // GoalUtils.mobRestricted: the home limits sampling only while the mob is near enough to it to reach.
    private static bool Restricted(PathfinderMob mob, double horizontal)
    {
        if (!mob.HasHome)
            return false;

        var home = mob.HomePosition;
        var center = new VectorD(home.X + 0.5, home.Y + 0.5, home.Z + 0.5);
        var reach = mob.HomeRadius + horizontal + 1.0;
        return (mob.Position - center).MagnitudeSquared() < reach * reach;
    }

    // RandomPos.generateRandomPosTowardDirection: the offset leans half the range toward the home, then lands on the
    // block holding the mob's position plus the offset.
    private static Vector TowardDirection(PathfinderMob mob, double horizontal, double x, int y, double z)
    {
        if (mob.HasHome && horizontal > 1)
        {
            var home = mob.HomePosition;
            x += (mob.Position.X > home.X ? -1 : 1) * mob.Random.NextDouble() * horizontal / 2.0;
            z += (mob.Position.Z > home.Z ? -1 : 1) * mob.Random.NextDouble() * horizontal / 2.0;
        }
        return (Vector)(mob.Position + new VectorD(x, y, z)).Floor();
    }

    // RandomPos.moveUpOutOfSolid: the first block above a solid one, stopping at the top of the world.
    private static Vector RiseOutOfSolid(PathfinderMob mob, Vector position)
    {
        var candidate = position;
        while (mob.Terrain.GetBlock(candidate)?.IsSolid() == true)
        {
            candidate += Vector.Up;
            if (mob.Level is AbstractLevel bounds && bounds.IsOutsideBuildHeight(candidate.Y - 1))
                break;
        }
        return candidate;
    }

    // GoalUtils.isOutsideLimits, isRestricted and isNotStable, in vanilla's order.
    private static bool Valid(PathfinderMob mob, bool restrict, Vector sampled)
    {
        if (mob.Level is AbstractLevel level && level.IsOutsideBuildHeight(sampled.Y))
            return false;
        if (restrict && !mob.IsWithinHome(sampled))
            return false;
        return Stable(mob, sampled);
    }

    // GoalUtils.hasMalus.
    private static bool HasMalus(PathfinderMob mob, Vector position)
    {
        var type = PathTypeClassifier.Static(mob.Terrain, position.X, position.Y, position.Z);
        return mob.GetPathfindingMalus(type) != 0;
    }

    private static bool Stable(PathfinderMob mob, Vector position)
    {
        // PathNavigation.isStableDestination; Bee supplies its own flying-navigation predicate.
        var below = mob.Terrain.GetBlock(position - Vector.Up);
        if (mob is Turtle turtle && turtle.TravelPosition is not null)
            return mob.Terrain.GetBlock(position)?.RegistryId == BlockIds.Water;
        if (mob is Axolotl or Frog or Turtle or Bee or Drowned)
            return below is { IsAir: false };
        if (mob.SwimmingNavigation)
            return mob.Terrain.GetBlock(position)?.IsSolidRender() == false;
        if (mob.FlyingNavigation)
        {
            var block = mob.Terrain.GetBlock(position);
            return block?.HasFullTopCollisionFace() == true;
        }
        return below?.IsSolidRender() == true;
    }

    internal static bool IsWater(PathfinderMob mob, Vector position) =>
        mob.Terrain.GetBlock(position) is IBlock block && WorldData.Fluids.FluidState.Of(block).IsWater;

    // Other goals still use the pre-existing directional/column-search approximation. Keep that overload
    // separate from the seeded stroll and panic sampling until those goals receive their own vanilla captures.
    public static VectorD? Find(PathfinderMob mob, int horizontalRange, VectorD? awayFrom = null)
    {
        var evaluator = new WalkNodeEvaluator(mob.PathBody);
        VectorD? best = null;
        var bestScore = double.NegativeInfinity;
        for (var attempt = 0; attempt < 10; attempt++)
        {
            var x = (int)Math.Floor(mob.Position.X) + mob.Random.Next(-horizontalRange, horizontalRange + 1);
            var z = (int)Math.Floor(mob.Position.Z) + mob.Random.Next(-horizontalRange, horizontalRange + 1);
            VectorD? position;
            if (VolumeMovement.UsesVolume(mob))
            {
                var point = new VectorD(x + 0.5f, mob.Position.Y + mob.Random.Next(-3, 4), z + 0.5f);
                position = VolumeMovement.CanOccupy(mob.PathBody, point) ? point : null;
            }
            else
            {
                position = evaluator.FindGround(x, z, mob.Position.Y + mob.Random.Next(-3, 4));
            }

            if (position is not VectorD candidate)
                continue;

            var score = awayFrom is VectorD threat ? (candidate - threat).MagnitudeSquared() : mob.Random.NextSingle();
            if (score > bestScore)
            {
                bestScore = score;
                best = candidate;
            }
        }
        return best;
    }
}

// Minecraft's Mth.atan2, Java's Math.atan2 and the float square root of two, ported so the directions vanilla takes
// from each match exactly. The two arctangents round differently, so each caller needs the one vanilla calls there.
internal static class JavaMath
{
    internal const double SqrtOfTwo = 1.41421353816986083984375;

    private static readonly double FracBias = BitConverter.Int64BitsToDouble(4805340802404319232L);
    private static readonly double[] AsinTable = new double[257];
    private static readonly double[] CosTable = new double[257];

    static JavaMath()
    {
        for (var index = 0; index < 257; index++)
        {
            var asin = Math.Asin(index / 256.0);
            CosTable[index] = Math.Cos(asin);
            AsinTable[index] = asin;
        }
    }

    /// <summary>
    /// Java's own <c>Math.atan2</c> for finite arguments, not Minecraft's table (<see cref="Atan2"/>). It takes the
    /// arctangent of the rounded quotient, so its last bit often isn't .NET's, and a long jump's launch shows it.
    /// </summary>
    internal static double MathAtan2(double y, double x)
    {
        const double PiRemainder = 1.2246467991473532e-16;

        // The quotient says nothing about a zero height, and isn't a number at the origin: the signs alone decide.
        if (y == 0)
            return double.IsNegative(x) ? Math.CopySign(Math.PI, y) : y;

        var angle = Math.Atan(Math.Abs(y / x));
        if (x < 0)
            angle = Math.PI - (angle - PiRemainder);

        return Math.CopySign(angle, y);
    }

    // A table lookup with one correction step, folded into the first octant and unfolded after.
    internal static double Atan2(double y, double x)
    {
        var lengthSquared = x * x + y * y;
        if (double.IsNaN(lengthSquared))
            return double.NaN;

        var negativeY = y < 0;
        if (negativeY)
            y = -y;

        var negativeX = x < 0;
        if (negativeX)
            x = -x;

        var steep = y > x;
        if (steep)
            (x, y) = (y, x);

        var inverse = FastInvSqrt(lengthSquared);
        x *= inverse;
        y *= inverse;

        var biased = FracBias + y;
        var index = unchecked((int)BitConverter.DoubleToInt64Bits(biased));
        var phi = AsinTable[index];
        var cosPhi = CosTable[index];
        var sinPhi = biased - FracBias;
        var sinDelta = y * cosPhi - x * sinPhi;
        var delta = (6.0 + sinDelta * sinDelta) * sinDelta * 0.16666666666666666;
        var theta = phi + delta;

        if (steep)
            theta = Math.PI / 2 - theta;
        if (negativeX)
            theta = Math.PI - theta;
        if (negativeY)
            theta = -theta;
        return theta;
    }

    private static double FastInvSqrt(double value)
    {
        var half = 0.5 * value;
        var bits = 6910469410427058090L - (BitConverter.DoubleToInt64Bits(value) >> 1);
        var guess = BitConverter.Int64BitsToDouble(bits);
        return guess * (1.5 - half * guess * guess);
    }
}

public sealed class FloatGoal : Goal
{
    private readonly PathfinderMob mob;

    public FloatGoal(PathfinderMob mob)
    {
        this.mob = mob;
        // Vanilla's FloatGoal constructor sets canFloat on the navigator, letting ground paths start from water.
        if (mob.Navigator is Navigator navigator)
            navigator.CanFloat = true;
    }

    public override GoalControls Controls => GoalControls.Jump;
    public override bool TickEveryTick => true;
    public override bool CanStart() => mob.InWater || mob.InLava;

    public override ValueTask TickAsync()
    {
        if (mob.Random.NextSingle() < 0.8f)
            mob.JumpControl.Jump();
        return default;
    }
}

public abstract class NavigationGoal(PathfinderMob mob, double speed) : Goal
{
    /// <summary>A goal moving at a float speed modifier, widened to the double the goal keeps.</summary>
    protected NavigationGoal(PathfinderMob mob, float speed) : this(mob, (double)speed)
    {
    }

    protected PathfinderMob Mob { get; } = mob;
    protected Navigator Navigation => (Navigator)Mob.Navigator!;

    /// <summary>The goal's speed modifier as a float; the goal moves at <see cref="SpeedModifier"/>.</summary>
    protected float Speed => (float)SpeedModifier;

    // The goal's speed modifier, a double like vanilla's.
    private protected double SpeedModifier { get; } = speed;

    public override GoalControls Controls => GoalControls.Move;
    public override void Stop() => Navigation.Stop();

    protected void MoveTo(VectorD position)
    {
        Navigation.Speed = SpeedModifier;
        Navigation.NavigateTo(position);
    }

    protected void MoveTo(IEntity entity)
    {
        Navigation.Speed = SpeedModifier;
        Navigation.MoveTo(entity);
    }
}

/// <summary>
/// Vanilla's <c>PanicGoal</c>: after a hit whose damage type is in the goal's damage-type tag, within the last 40
/// ticks, the mob runs to nearby water when it's burning, or else to a random position within 5 blocks across and 4
/// up or down.
/// </summary>
public sealed class PanicGoal : NavigationGoal
{
    internal const string PanicCauses = "minecraft:panic_causes";
    internal const string EnvironmentalCauses = "minecraft:panic_environmental_causes";

    private readonly Func<string> damageTag;

    public PanicGoal(PathfinderMob mob, double speed) : this(mob, speed, PanicCauses)
    {
    }

    public PanicGoal(PathfinderMob mob, float speed) : this(mob, (double)speed)
    {
    }

    internal PanicGoal(PathfinderMob mob, double speed, string damageTag) : this(mob, speed, () => damageTag)
    {
    }

    /// <summary>A goal whose damage-type tag the mob's state picks, as a polar bear's age does.</summary>
    internal PanicGoal(PathfinderMob mob, double speed, Func<string> damageTag) : base(mob, speed)
    {
        this.damageTag = damageTag;
    }

    internal VectorD Destination { get; private set; }

    /// <summary>The goal's navigation speed modifier.</summary>
    internal double PanicSpeed => SpeedModifier;

    /// <summary>The damage-type tag the last hit must be in.</summary>
    internal string DamageTag => damageTag();

    /// <summary>
    /// The horizontal reach of a water search the goal makes before its random position even when the mob isn't
    /// burning, as vanilla's TurtlePanicGoal does within 7 blocks; null for the default goal.
    /// </summary>
    internal int? AlwaysSeeksWaterWithin { get; init; }

    public override bool CanStart()
    {
        if (!ShouldPanic())
            return false;

        if (AlwaysSeeksWaterWithin is not null || Mob.Burning)
        {
            if (FindWater(AlwaysSeeksWaterWithin ?? 5) is VectorD water)
            {
                Destination = water;
                return true;
            }
        }

        if (RandomPosition.Find(Mob, 5, 4, land: false) is not VectorD point)
            return false;
        Destination = point;
        return true;
    }

    // LivingEntity.getLastDamageSource().is(tag): the last hit's damage type, kept 40 ticks.
    private bool ShouldPanic() =>
        Mob.RecentDamageType is string identifier
        && CodecRegistry.DamageType.All.TryGetValue(identifier, out var damage)
        && TagsRegistry.Contains("damage_type", DamageTag, damage.Id);

    // PanicGoal.lookForWater: the first water block in BlockPos's Manhattan order within the horizontal reach and one
    // block up or down, unless the mob's own block has collision.
    private VectorD? FindWater(int reach)
    {
        var origin = (Vector)Mob.Position.Floor();
        var block = Mob.Terrain.GetBlock(origin);
        if (block is null || BlockCollisionShapes.Get(Mob.Level, origin, block).Count != 0)
            return null;

        // BlockPos's Manhattan order: increasing distance, X then Y ascending, positive Z before its mirror.
        for (var distance = 0; distance <= 2 * reach + 1; distance++)
        {
            for (var x = -Math.Min(reach, distance); x <= Math.Min(reach, distance); x++)
            {
                var reachY = Math.Min(1, distance - Math.Abs(x));
                for (var y = -reachY; y <= reachY; y++)
                {
                    var z = distance - Math.Abs(x) - Math.Abs(y);
                    if (z > reach)
                        continue;
                    var point = origin + new Vector(x, y, z);
                    if (RandomPosition.IsWater(Mob, point))
                        return (VectorD)point;
                    if (z != 0)
                    {
                        point.Z = origin.Z - z;
                        if (RandomPosition.IsWater(Mob, point))
                            return (VectorD)point;
                    }
                }
            }
        }
        return null;
    }

    public override ValueTask StartAsync()
    {
        MoveTo(Destination);
        return default;
    }
    public override bool CanContinue() => Navigation.IsNavigating;

    // PanicGoal.stop does not cancel navigation: a newly selected move goal may already have replaced the path.
    public override void Stop() { }
}

public class RandomStrollGoal : NavigationGoal
{
    private readonly int interval;
    private volatile bool forceTrigger;

    public RandomStrollGoal(PathfinderMob mob, double speed) : this(mob, speed, 120) { }

    public RandomStrollGoal(PathfinderMob mob, float speed) : this(mob, (double)speed) { }

    internal RandomStrollGoal(PathfinderMob mob, double speed, int interval) : base(mob, speed)
    {
        this.interval = interval;
    }

    internal VectorD Destination { get; private set; }

    internal static RandomStrollGoal ForAnimal(FarmAnimal mob) => mob switch
    {
        Strider => new RandomStrollGoal(mob, 1, 60),
        Turtle turtle => new TurtleRandomStrollGoal(turtle),
        Rabbit => new WaterAvoidingRandomStrollGoal(mob, 0.6),
        _ => new WaterAvoidingRandomStrollGoal(mob, 1)
    };

    /// <summary>
    /// The goal's controls: movement, plus looking for a guardian's stroll, which vanilla flags so.
    /// </summary>
    internal GoalControls StrollControls { get; init; } = GoalControls.Move;

    public override GoalControls Controls => StrollControls;

    /// <summary>
    /// Vanilla's <c>RandomStrollGoal.trigger</c>: the goal's next start attempt skips the idleness test and the
    /// interval draw. The trigger lasts until a start finds a position.
    /// </summary>
    internal void Trigger() => forceTrigger = true;

    public override bool CanStart()
    {
        if (Mob.ControllingPassenger is not null)
            return false;
        if (!forceTrigger && (Mob.NoActionTime >= 100 || Mob.Random.Next((interval + 1) / 2) != 0))
            return false;
        var position = GetPosition();
        if (position is not VectorD point)
            return false;
        Destination = point;
        forceTrigger = false;
        return true;
    }

    private protected virtual VectorD? GetPosition() => RandomPosition.Find(Mob, 10, 7, land: false);

    public override ValueTask StartAsync()
    {
        MoveTo(Destination);
        return default;
    }
    public override bool CanContinue() => Navigation.IsNavigating && Mob.ControllingPassenger is null;
}

internal sealed class WaterAvoidingRandomStrollGoal(PathfinderMob mob, double speed, float probability = 0.001f)
    : RandomStrollGoal(mob, speed)
{
    private protected override VectorD? GetPosition()
    {
        if (Mob.InWater)
            return RandomPosition.Find(Mob, 15, 7, land: true) ?? base.GetPosition();
        return Mob.Random.NextSingle() >= probability
            ? RandomPosition.Find(Mob, 10, 7, land: true)
            : base.GetPosition();
    }
}

/// <summary>
/// The visibility rules vanilla's <c>TargetingConditions</c> applies to a target's distance.
/// </summary>
internal static class TargetVisibility
{
    // LivingEntity.getVisibilityPercent: sneaking hides a little, invisibility a lot unless armour shows. Targeting
    // conditions that test it scale their range by it, down to 2 blocks.
    internal static double Percent(IEntity entity)
    {
        var visibility = entity.Sneaking ? 0.8 : 1;
        if (entity.Invisible)
        {
            var armor = entity is IPlayer player
                ? Enumerable.Range(5, 4).Count(slot => player.Inventory.GetItem(slot) is { Count: > 0 })
                : 0;
            visibility *= 0.7 * Math.Max(0.1f, armor / 4f);
        }
        return visibility;
    }

    /// <summary>
    /// TargetingConditions' range test: whether <paramref name="target"/> is within <paramref name="range"/> of
    /// <paramref name="from"/>, scaled by how visible it is unless <paramref name="ignoreVisibility"/>.
    /// </summary>
    internal static bool InRange(IEntity from, IEntity target, double range, bool ignoreVisibility = false) =>
        InRange(from, target, target.Position, range, ignoreVisibility);

    /// <summary>The same for a target that stood at <paramref name="place"/>.</summary>
    internal static bool InRange(IEntity from, IEntity target, VectorD place, double range, bool ignoreVisibility = false)
    {
        var visibility = ignoreVisibility ? 1 : Percent(target);
        var reach = Math.Max(range * visibility, 2.0);
        return (place - from.Position).MagnitudeSquared() <= reach * reach;
    }
}

/// <summary>
/// Vanilla's <c>AvoidEntityGoal</c>: the mob runs from the nearest threat that its targeting conditions see, to a
/// random position away from it that leaves it no nearer and that it can find a path to, sprinting while the threat is
/// within 7 blocks. A threat must be alive, not a spectator or creative player, not in peaceful difficulty when it's
/// a player, within the maximum distance scaled by its visibility, and in the mob's line of sight.
/// </summary>
internal sealed class AvoidEntityGoal : NavigationGoal
{
    private readonly Func<IEntity, bool> predicate;
    private readonly float maxDistance;
    private readonly double walkSpeed;
    private readonly double sprintSpeed;
    private IEntity? threat;

    /// <summary>A goal that walks and sprints at the same <paramref name="speed"/>.</summary>
    public AvoidEntityGoal(PathfinderMob mob, Func<IEntity, bool> predicate, float range, double speed)
        : this(mob, predicate, range, speed, speed)
    {
    }

    public AvoidEntityGoal(
        PathfinderMob mob, Func<IEntity, bool> predicate, float maxDistance, double walkSpeed, double sprintSpeed)
        : base(mob, walkSpeed)
    {
        this.predicate = predicate;
        this.maxDistance = maxDistance;
        this.walkSpeed = walkSpeed;
        this.sprintSpeed = sprintSpeed;
    }

    internal VectorD Destination { get; private set; }

    internal override bool ForgetEvictedEntities(HashSet<IEntity> removed)
    {
        if (threat is null || !removed.Contains(threat))
            return false;

        threat = null;
        return true;
    }

    public override bool CanStart()
    {
        threat = FindThreat();
        if (threat is null)
            return false;

        if (RandomPosition.FindAway(Mob, 16, 7, threat.Position) is not VectorD point)
            return false;

        if ((point - threat.Position).MagnitudeSquared() < (Mob.Position - threat.Position).MagnitudeSquared())
            return false;

        Destination = point;
        return Navigation.TryFindPath(point, out var path, 0) && path is not null;
    }

    // The nearest candidate whose box meets the mob's box grown by the maximum distance across and 3 up and down.
    private IEntity? FindThreat()
    {
        var area = Mob.BoundingBox;
        area = new BoundingBox(
            area.Min - new VectorD(maxDistance, 3, maxDistance),
            area.Max + new VectorD(maxDistance, 3, maxDistance));
        var width = Mob.Dimension.Width;
        var reach = (float)Math.Sqrt(2 * Math.Pow(maxDistance + width + 2, 2) + Math.Pow(Mob.Dimension.Height + 6, 2));

        IEntity? nearest = null;
        var nearestDistance = double.MaxValue;
        foreach (var entity in Mob.Level.GetEntitiesInRange(Mob.Position, reach, entity => predicate(entity)))
        {
            if (!Overlaps(area, entity.Dimension.CreateBBFromPosition(entity.Position)) || !IsThreat(entity))
                continue;

            var distance = (entity.Position - Mob.Position).MagnitudeSquared();
            if (distance < nearestDistance)
            {
                nearestDistance = distance;
                nearest = entity;
            }
        }
        return nearest;
    }

    // TargetingConditions.forCombat().range(maxDistance), with the default selector, which skips spectators.
    private bool IsThreat(IEntity entity)
    {
        if (ReferenceEquals(entity, Mob) || entity.Health <= 0 || entity is Mob { IsRemoved: true })
            return false;

        if (entity is IPlayer player)
        {
            if (player.GameMode is GameMode.Spectator or GameMode.Creative)
                return false;
            if (Mob.Level.LevelData.Difficulty == Difficulty.Peaceful)
                return false;
        }

        var range = Math.Max(maxDistance * TargetVisibility.Percent(entity), 2.0);
        if ((entity.Position - Mob.Position).MagnitudeSquared() > range * range)
            return false;
        return Mob.CanSee(entity);
    }

    private static bool Overlaps(BoundingBox first, BoundingBox second) =>
        first.Min.X < second.Max.X && first.Max.X > second.Min.X
        && first.Min.Y < second.Max.Y && first.Max.Y > second.Min.Y
        && first.Min.Z < second.Max.Z && first.Max.Z > second.Min.Z;

    public override ValueTask StartAsync()
    {
        Navigation.Speed = walkSpeed;
        Navigation.MoveTo(Destination, 0);
        return default;
    }

    public override bool CanContinue() => Navigation.IsNavigating;

    public override ValueTask TickAsync()
    {
        var near = threat is not null && (Mob.Position - threat.Position).MagnitudeSquared() < 49;
        Navigation.Speed = near ? sprintSpeed : walkSpeed;
        return default;
    }

    // Vanilla's stop forgets the threat and leaves the path to whatever goal moves the mob next.
    public override void Stop() => threat = null;
}

public sealed class LookAtPlayerGoal(Mob mob, float range) : Goal
{
    private IPlayer? player;
    private long endTick;

    internal override bool ForgetEvictedEntities(HashSet<IEntity> removed)
    {
        if (player is null || !removed.Contains(player))
            return false;

        player = null;
        return true;
    }

    public override GoalControls Controls => GoalControls.Look;

    public override bool CanStart()
    {
        if (mob.Random.NextSingle() >= 0.02f)
            return false;
        player = mob.Level.GetPlayersInRange(mob.Position, range)
            .Where(target => target.Health > 0 && target.GameMode != GameMode.Spectator && !Rides(target))
            .MinBy(target => (target.Position - mob.Position).MagnitudeSquared());
        return player != null;
    }

    // Vanilla's EntitySelector.notRiding: the mob doesn't look at a player riding it, directly or higher up a stack.
    private bool Rides(IEntity entity)
    {
        for (var vehicle = entity.Vehicle; vehicle is not null; vehicle = vehicle.Vehicle)
        {
            if (ReferenceEquals(vehicle, mob))
                return true;
        }
        return false;
    }

    public override ValueTask StartAsync()
    {
        endTick = mob.AiTick + 40 + mob.Random.Next(40);
        return default;
    }

    public override bool CanContinue() => player != null && player.Level == mob.Level && player.Health > 0 &&
        player.GameMode != GameMode.Spectator && mob.AiTick < endTick &&
        (player.Position - mob.Position).MagnitudeSquared() <= range * range;

    public override ValueTask TickAsync()
    {
        mob.LookControl.LookAt(player!);
        return default;
    }

    public override void Stop() => player = null;
}

public sealed class RandomLookAroundGoal(Mob mob) : Goal
{
    private double relativeX;
    private double relativeZ;
    private int lookTime;

    // Vanilla's RandomLookAroundGoal holds the move control too, so it doesn't run alongside a stroll.
    public override GoalControls Controls => GoalControls.Move | GoalControls.Look;
    public override bool TickEveryTick => true;
    public override bool CanStart() => mob.Random.NextSingle() < 0.02f;

    public override ValueTask StartAsync()
    {
        // Vanilla draws the direction as a double and the duration after it.
        var angle = Math.PI * 2 * mob.Random.NextDouble();
        relativeX = Math.Cos(angle);
        relativeZ = Math.Sin(angle);
        lookTime = 20 + mob.Random.Next(20);
        return default;
    }

    public override bool CanContinue() => lookTime >= 0;

    public override ValueTask TickAsync()
    {
        lookTime--;
        var target = new VectorD(mob.Position.X + relativeX, mob.EyePosition.Y, mob.Position.Z + relativeZ);
        mob.LookControl.LookAt(target);
        return default;
    }
}

public sealed class TemptGoal : NavigationGoal
{
    // Vanilla's TemptGoal: the distance it stops short of the player at, and how close a player must come before a
    // goal that can scare checks them for sudden moves.
    private const double StopDistance = 2.5;
    private const double ScareDistance = 6;

    private readonly Animal mob;
    private readonly Func<Obsidian.API.Inventory.ItemStack?, bool> food;
    private IPlayer? player;
    private int calmDown;

    // Vanilla's px, py, pz, pRotX and pRotY: where the player stood and looked when last checked.
    private VectorD playerPosition;
    private float playerPitch;
    private float playerYaw;

    public TemptGoal(Animal mob, Func<Obsidian.API.Inventory.ItemStack?, bool> food, double speed = 1.2)
        : base(mob, speed)
    {
        this.mob = mob;
        this.food = food;
    }

    public TemptGoal(Animal mob, Func<Obsidian.API.Inventory.ItemStack?, bool> food, float speed)
        : this(mob, food, (double)speed)
    {
    }

    /// <summary>
    /// Vanilla's <c>canScare</c>: whether a player tempting the mob scares it off by moving or turning sharply while
    /// close, asked of that player. Null for a goal that can't scare.
    /// </summary>
    internal Func<IPlayer, bool>? CanScare { get; init; }

    /// <summary>A further condition for the goal to start or go on, after it looks for a player, as the cat's.</summary>
    internal Func<bool>? Allowed { get; init; }

    /// <summary>Runs after each of the goal's ticks with the player it follows, as the cat's goal picks a player.</summary>
    internal Action<IPlayer>? Ticked { get; init; }

    internal override bool ForgetEvictedEntities(HashSet<IEntity> removed)
    {
        if (player is null || !removed.Contains(player))
            return false;

        player = null;
        return true;
    }

    public override GoalControls Controls => GoalControls.Move | GoalControls.Look;

    // Vanilla counts the calm down off in the checks that would start the goal, not in ticks.
    public override bool CanStart()
    {
        if (calmDown > 0)
        {
            calmDown--;
            return false;
        }

        // TemptGoal's targeting: the tempt range attribute, scaled by how visible the player is, without sight. A
        // range of 0 or less sets no distance limit, as TargetingConditions tests distance only for a positive range.
        var range = mob.GetAttributeValueDouble("minecraft:tempt_range");
        // Keep the float query broad enough even after it squares the radius. The exact test below uses the double.
        var candidates = range > 0
            ? mob.Level.GetPlayersInRange(mob.Position, MathF.BitIncrement((float)Math.Max(range, 2)))
            : mob.Level.Players.Values;
        player = candidates
            .Where(target => IsTempting(target) && (range <= 0 || TargetVisibility.InRange(mob, target, range)))
            .MinBy(target => (target.Position - mob.Position).MagnitudeSquared());
        return player != null && (Allowed is null || Allowed());
    }

    private bool IsTempting(IPlayer target) => target.Health > 0 && target.GameMode != GameMode.Spectator &&
        (food(target.GetHeldItem()) || food(target.GetOffHandItem()));

    // Vanilla's goal goes on only as long as it could start again: the nearest tempting player may change. A goal
    // that can scare first gives up when its player, close by, moved or turned since the last check.
    public override bool CanContinue()
    {
        if (player is not null && CanScare is not null && CanScare(player) && ScaredBy(player))
            return false;

        return CanStart();
    }

    // Vanilla's canContinueToUse checks for a goal that can scare: a player within 6 blocks scares the mob by having
    // moved more than 0.1 blocks from where they stood, or turned more than 5 degrees either way since the last check.
    private bool ScaredBy(IPlayer target)
    {
        if ((target.Position - mob.Position).MagnitudeSquared() < ScareDistance * ScareDistance)
        {
            if ((target.Position - playerPosition).MagnitudeSquared() > 0.010000000000000002)
                return true;

            if (Math.Abs(target.Pitch - playerPitch) > 5 || Math.Abs(target.Yaw - playerYaw) > 5)
                return true;
        }
        else
        {
            playerPosition = target.Position;
        }

        playerPitch = target.Pitch;
        playerYaw = target.Yaw;
        return false;
    }

    public override ValueTask StartAsync()
    {
        playerPosition = player!.Position;
        return default;
    }

    public override ValueTask TickAsync()
    {
        mob.LookControl.LookAt(player!, mob.MaxHeadYawOffset + 20, mob.MaxHeadPitch);
        if ((player!.Position - mob.Position).MagnitudeSquared() < StopDistance * StopDistance)
            Navigation.Stop();
        else
            MoveTo(player);

        Ticked?.Invoke(player);
        return default;
    }

    public override void Stop()
    {
        base.Stop();
        player = null;
        // Vanilla's reducedTickDelay(100): checks come every other tick.
        calmDown = 50;
    }
}

public sealed class FollowParentGoal(Animal mob) : NavigationGoal(mob, 1.1)
{
    private Animal? parent;
    private long nextPathTick;

    internal override bool ForgetEvictedEntities(HashSet<IEntity> removed)
    {
        if (parent is null || !removed.Contains(parent))
            return false;

        parent = null;
        return true;
    }

    public override GoalControls Controls => GoalControls.None;

    public override bool CanStart()
    {
        if (!mob.IsBaby)
            return false;
        parent = mob.GetEntitiesNear(16).OfType<Animal>().Where(target => target.Type == mob.Type && !target.IsBaby && target.Alive && !target.IsRemoved &&
            Math.Abs(target.Position.X - mob.Position.X) <= 8 + mob.Dimension.Width &&
            Math.Abs(target.Position.Y - mob.Position.Y) <= 4 + mob.Dimension.Height &&
            Math.Abs(target.Position.Z - mob.Position.Z) <= 8 + mob.Dimension.Width)
            .MinBy(target => (target.Position - mob.Position).MagnitudeSquared());
        return parent != null && (parent.Position - mob.Position).MagnitudeSquared() >= 9;
    }

    public override bool CanContinue()
    {
        if (!mob.IsBaby || parent == null || !parent.Alive || parent.IsRemoved || parent.Level != mob.Level)
            return false;
        var distance = (parent.Position - mob.Position).MagnitudeSquared();
        return distance is >= 9 and <= 256;
    }

    public override ValueTask TickAsync()
    {
        if (mob.AiTick >= nextPathTick)
        {
            nextPathTick = mob.AiTick + 10;
            MoveTo(parent!);
        }
        return default;
    }

    public override void Stop()
    {
        parent = null;
    }
}

public sealed class BreedGoal(Animal mob) : NavigationGoal(mob, 1)
{
    private Animal? mate;
    private long startTick;

    internal override bool ForgetEvictedEntities(HashSet<IEntity> removed)
    {
        if (mate is null || !removed.Contains(mate))
            return false;

        mate = null;
        return true;
    }

    public override GoalControls Controls => GoalControls.Move | GoalControls.Look;
    public override bool TickEveryTick => true;

    public override bool CanStart()
    {
        if (!mob.CanBreed)
            return false;
        mate = mob.GetEntitiesNear(8).OfType<Animal>().Where(mob.CanMateWith)
            .MinBy(target => (target.Position - mob.Position).MagnitudeSquared());
        return mate != null;
    }

    public override ValueTask StartAsync()
    {
        startTick = mob.AiTick;
        return default;
    }
    public override bool CanContinue() => mob.CanBreed && mate != null && mate.CanBreed && mate.Level == mob.Level && mob.AiTick - startTick < 60;

    public override ValueTask TickAsync()
    {
        mob.LookControl.LookAt(mate!);
        MoveTo(mate!);
        if (mob.AiTick - startTick >= 59 && (mate!.Position - mob.Position).MagnitudeSquared() < 9)
            mob.BreedWith(mate);
        return default;
    }

    public override void Stop()
    {
        base.Stop();
        mate = null;
    }
}

public sealed class NearestAttackableTargetGoal(PathfinderMob mob, Func<IEntity, bool> predicate, bool mustSee = true) : Goal
{
    private IEntity? candidate;
    private int unseenTicks;

    internal override bool ForgetEvictedEntities(HashSet<IEntity> removed)
    {
        if (candidate is null || !removed.Contains(candidate))
            return false;

        candidate = null;
        return true;
    }

    public override GoalControls Controls => GoalControls.Target;

    public override bool CanStart()
    {
        if (mob.Random.Next(5) != 0)
            return false;
        candidate = mob.Level.GetEntitiesInRange(mob.Position, mob.FollowRange, predicate)
            .Where(target => mob.IsValidTarget(target) && (!mustSee || mob.CanSee(target)))
            .MinBy(target => (target.Position - mob.Position).MagnitudeSquared());
        return candidate != null;
    }

    public override async ValueTask StartAsync()
    {
        await mob.ChangeTargetAsync(candidate, TargetReason.NearestTarget);
        unseenTicks = 0;
    }

    public override bool CanContinue()
    {
        var target = mob.AttackTarget;
        if (target == null || !mob.IsValidTarget(target) ||
            (target.Position - mob.Position).MagnitudeSquared() > mob.FollowDistance * mob.FollowDistance)
        {
            return false;
        }

        unseenTicks = !mustSee || mob.CanSee(target) ? 0 : unseenTicks + 2;
        return unseenTicks <= 60;
    }

    public override void Stop()
    {
        mob.ClearTarget();
        candidate = null;
    }
}

/// <summary>
/// Vanilla's <c>HurtByTargetGoal</c>: the mob targets what hurt it and, with <see cref="AlertsOthers"/>, alerts the
/// mobs of its kind nearby, as <c>setAlertOthers</c> does.
/// </summary>
public sealed class HurtByTargetGoal(PathfinderMob mob) : Goal
{
    private static readonly IReadOnlySet<EntityType> none = new HashSet<EntityType>();

    /// <summary>The types of vanilla's <c>Raider</c> class, which illagers' goals ignore damage from.</summary>
    internal static readonly IReadOnlySet<EntityType> Raiders = new HashSet<EntityType>
    {
        EntityType.Evoker,
        EntityType.Illusioner,
        EntityType.Pillager,
        EntityType.Ravager,
        EntityType.Vindicator,
        EntityType.Witch
    };

    private long handledHurtTick = -100;
    private IEntity? candidate;

    /// <summary>
    /// Whether the mob alerts the mobs of the <see cref="AlertedTypes"/> around it when it's hurt, as vanilla's
    /// <c>setAlertOthers</c> does; off by default, as in vanilla.
    /// </summary>
    internal bool AlertsOthers { get; init; }

    /// <summary>
    /// The types it alerts: vanilla alerts the mob's class and its subclasses except those <c>setAlertOthers</c>
    /// names. Null alerts the mob's own type.
    /// </summary>
    internal IReadOnlySet<EntityType>? AlertedTypes { get; init; }

    /// <summary>
    /// The attackers it doesn't turn on, vanilla's <c>ignoreDamageFromTheseTypes</c> (a class and its subclasses).
    /// </summary>
    internal IReadOnlySet<EntityType> IgnoresDamageFrom { get; init; } = none;

    /// <summary>
    /// A species' own rule for an ally it would alert, given the ally and the attacker, like vanilla's overrides of
    /// <c>alertOther</c>. Null alerts every one.
    /// </summary>
    internal Func<Mob, IEntity, bool>? Alerts { get; init; }

    internal override bool ForgetEvictedEntities(HashSet<IEntity> removed)
    {
        if (candidate is null || !removed.Contains(candidate))
            return false;

        candidate = null;
        return true;
    }

    public override GoalControls Controls => GoalControls.Target;

    public override bool CanStart()
    {
        if (mob.LastHurtTick != handledHurtTick)
        {
            candidate = mob.LastAttacker;
            if (candidate?.Type is EntityType attacker && IgnoresDamageFrom.Contains(attacker))
                return false;
        }
        else
        {
            candidate = mob.AlertedTarget;
        }

        return candidate != null && mob.IsValidTarget(candidate);
    }

    public override async ValueTask StartAsync()
    {
        var hurt = mob.LastHurtTick != handledHurtTick;
        var reason = hurt ? TargetReason.HurtBy : TargetReason.AlertedByAlly;
        handledHurtTick = mob.LastHurtTick;
        mob.AlertedTarget = null;
        if (!await mob.ChangeTargetAsync(candidate, reason))
            return;

        // Vanilla alerts others only from the mob that was hurt, not from one it alerted.
        if (hurt && AlertsOthers && candidate is IEntity attacker)
            await AlertOthersAsync(attacker);
    }

    // HurtByTargetGoal.alertOthers: the mobs of its kind whose boxes meet the block-sized box at its position grown
    // by its follow range across and 10 up and down, that have no target, each targeting the attacker.
    private async ValueTask AlertOthersAsync(IEntity attacker)
    {
        var range = mob.FollowDistance;
        var corner = mob.Position;
        var area = new BoundingBox(
            corner - new VectorD(range, 10, range),
            corner + new VectorD(range + 1, 11, range + 1));
        var reach = (float)Math.Sqrt(2 * Math.Pow(range + 1, 2) + 11 * 11) + 4;
        var alerted = AlertedTypes ?? (mob.Type is EntityType own ? new HashSet<EntityType> { own } : none);

        var allies = mob.Level.GetEntitiesInRange(corner, reach)
            .OfType<Mob>()
            .Where(ally => !ReferenceEquals(ally, mob)
                && ally.Type is EntityType type
                && alerted.Contains(type)
                && !ally.IsRemoved
                && Overlaps(area, ally.Dimension.CreateBBFromPosition(ally.Position)))
            .ToArray();

        foreach (var ally in allies)
        {
            if (ally.AttackTarget is not null || Alerts?.Invoke(ally, attacker) == false)
                continue;

            if (ally.IsValidTarget(attacker))
                await ally.ChangeTargetAsync(attacker, TargetReason.AlertedByAlly);
        }
    }

    private static bool Overlaps(BoundingBox first, BoundingBox second) =>
        first.Min.X < second.Max.X && first.Max.X > second.Min.X
        && first.Min.Y < second.Max.Y && first.Max.Y > second.Min.Y
        && first.Min.Z < second.Max.Z && first.Max.Z > second.Min.Z;

    public override bool CanContinue() => mob.AttackTarget is IEntity target && mob.IsValidTarget(target) &&
        (target.Position - mob.Position).MagnitudeSquared() <= mob.FollowDistance * mob.FollowDistance;

    public override void Stop() => mob.ClearTarget();
}

public class MeleeAttackGoal(PathfinderMob mob, double speed = 1) : NavigationGoal(mob, speed)
{
    public MeleeAttackGoal(PathfinderMob mob, float speed) : this(mob, (double)speed)
    {
    }

    private long lastUseTick = -20;
    private long nextAttackTick;
    private long nextPathTick;
    private VectorD lastTargetPosition;
    protected int AttackCooldown => (int)Math.Max(0, nextAttackTick - Mob.AiTick);
    internal long PathDelay => Math.Max(0, nextPathTick - Mob.AiTick);
    public override bool TickEveryTick => true;
    public override GoalControls Controls => GoalControls.Move | GoalControls.Look;

    public override bool CanStart()
    {
        if (Mob.AiTick - lastUseTick < 20)
            return false;
        lastUseTick = Mob.AiTick;
        return Mob.AttackTarget is IEntity target && Mob.IsValidTarget(target) &&
            (Mob.IsWithinMeleeRange(target) || FindPath(target.Position) != null);
    }

    // Through the navigator, which then doesn't look for the same path again when the goal starts.
    private MobPath? FindPath(VectorD to) => Mob.Navigator is Navigator navigator
        && navigator.TryFindPath(to, out var path, 0)
        ? path
        : new PathFinder(Mob.PathBody).FindPath(to, 0);

    private bool MoveToTarget(IEntity target)
    {
        Navigation.Speed = SpeedModifier;
        return Navigation.MoveTo(target, 0);
    }

    public override bool CanContinue() => Mob.AttackTarget is IEntity target && Mob.IsValidTarget(target) &&
        (Navigation.IsNavigating || Mob.IsWithinMeleeRange(target));

    public override ValueTask StartAsync()
    {
        nextAttackTick = Mob.AiTick;
        nextPathTick = Mob.AiTick;
        MoveToTarget(Mob.AttackTarget!);
        Mob.SetAggressive(true);
        return default;
    }

    public override async ValueTask TickAsync()
    {
        if (Mob.AttackTarget is not IEntity target || !Mob.IsValidTarget(target))
            return;
        Mob.LookControl.LookAt(target, 30, 30);
        if (Mob.CanSee(target) && Mob.AiTick >= nextPathTick &&
            (lastTargetPosition == VectorD.Zero || (lastTargetPosition - target.Position).MagnitudeSquared() >= 1 || Mob.Random.NextSingle() < 0.05f))
        {
            lastTargetPosition = target.Position;
            var distance = (target.Position - Mob.Position).MagnitudeSquared();
            nextPathTick = Mob.AiTick + 4 + Mob.Random.Next(7) + (distance > 1024 ? 10 : distance > 256 ? 5 : 0);
            if (!MoveToTarget(target))
                nextPathTick += 15;
        }
        if (AttackCooldown == 0 && Mob.IsWithinMeleeRange(target) && Mob.CanSee(target))
        {
            nextAttackTick = Mob.AiTick + 20;
            await Mob.PerformMeleeAttackAsync(target);
        }
    }

    public override void Stop()
    {
        base.Stop();
        Mob.SetAggressive(false);
    }
}

public sealed class ZombieAttackGoal(Zombie zombie) : MeleeAttackGoal(zombie)
{
    private int raiseArmTicks;

    // Vanilla's zombie doesn't follow a target it can't see (MeleeAttackGoal's followingTargetEvenIfNotSeen is
    // false), so it keeps attacking only while its path lasts, however close the target is.
    public override bool CanContinue() => zombie.AttackTarget is IEntity { Health: > 0 } && Navigation.IsNavigating;

    public override async ValueTask StartAsync()
    {
        await base.StartAsync();
        raiseArmTicks = 0;
        zombie.SetAggressive(false);
    }

    public override async ValueTask TickAsync()
    {
        await base.TickAsync();
        zombie.SetAggressive(++raiseArmTicks >= 5 && AttackCooldown < 10);
    }
}
