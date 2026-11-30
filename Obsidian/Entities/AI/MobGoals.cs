using Obsidian.API.AI;
using Obsidian.WorldData;
namespace Obsidian.Entities.AI;

internal static class RandomPosition
{
    /// <summary>
    /// DefaultRandomPos/LandRandomPos's ten sampled blocks. Draws and strict score comparison are seed-visible:
    /// X, Y, Z, then the two home-bias doubles. Land candidates rise out of solids only after the stability test.
    /// </summary>
    internal static VectorD? Find(PathfinderMob mob, int horizontal, int vertical, bool land)
    {
        VectorD? best = null;
        var score = double.NegativeInfinity;
        var home = mob.WanderHomeRadius >= 0 ? mob.WanderHome : null;
        var restrict = home is Vector center &&
            (mob.Position - new VectorD(center.X + 0.5, center.Y + 0.5, center.Z + 0.5)).MagnitudeSquared()
                < Math.Pow(mob.WanderHomeRadius + horizontal + 1.0, 2);

        for (var attempt = 0; attempt < 10; attempt++)
        {
            var x = (double)(mob.Random.Next(2 * horizontal + 1) - horizontal);
            var y = mob.Random.Next(2 * vertical + 1) - vertical;
            var z = (double)(mob.Random.Next(2 * horizontal + 1) - horizontal);
            if (home is Vector bias && horizontal > 1)
            {
                x += (mob.Position.X > bias.X ? -1 : 1) * mob.Random.NextDouble() * horizontal / 2.0;
                z += (mob.Position.Z > bias.Z ? -1 : 1) * mob.Random.NextDouble() * horizontal / 2.0;
            }

            var sampled = (Vector)(mob.Position + new VectorD(x, y, z)).Floor();
            if (mob.Level is AbstractLevel level && level.IsOutsideBuildHeight(sampled.Y))
                continue;
            if (restrict && home is Vector boundary &&
                ((VectorD)sampled - (VectorD)boundary).MagnitudeSquared()
                    >= (double)mob.WanderHomeRadius * mob.WanderHomeRadius)
                continue;
            if (!Stable(mob, sampled))
                continue;

            var candidate = sampled;
            if (land)
            {
                while (mob.Terrain.GetBlock(candidate)?.IsSolid() == true)
                {
                    candidate += Vector.Up;
                    if (mob.Level is AbstractLevel bounds && bounds.IsOutsideBuildHeight(candidate.Y - 1))
                        break;
                }
                if (IsWater(mob, candidate))
                    continue;
            }
            var type = PathTypeClassifier.Static(mob.Terrain, candidate.X, candidate.Y, candidate.Z);
            if (mob.GetPathfindingMalus(type) != 0)
                continue;

            var weight = mob.GetWalkTargetValue(candidate);
            if (!(weight > score))
                continue;
            score = weight;
            best = new VectorD(candidate.X + 0.5, candidate.Y, candidate.Z + 0.5);
        }
        return best;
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

public abstract class NavigationGoal(PathfinderMob mob, float speed) : Goal
{
    protected PathfinderMob Mob { get; } = mob;
    protected Navigator Navigation => (Navigator)Mob.Navigator!;
    protected float Speed { get; } = speed;
    public override GoalControls Controls => GoalControls.Move;
    public override void Stop() => Navigation.Stop();

    protected void MoveTo(VectorD position)
    {
        Navigation.SpeedModifier = Speed;
        Navigation.NavigateTo(position);
    }

    protected void MoveTo(IEntity entity)
    {
        Navigation.SpeedModifier = Speed;
        Navigation.MoveTo(entity);
    }
}

public sealed class PanicGoal(PathfinderMob mob, float speed) : NavigationGoal(mob, speed)
{
    internal VectorD Destination { get; private set; }
    internal string DamageTag { get; init; } = "minecraft:panic_causes";

    public override bool CanStart()
    {
        if (Mob.RecentDamageKind is not CombatDamageKind kind)
            return false;
        var identifier = DamageIdentifier(kind);
        if (!CodecRegistry.DamageType.All.TryGetValue(identifier, out var damage)
            || !TagsRegistry.Contains("damage_type", DamageTag, damage.Id))
            return false;

        var water = Mob.Burning ? FindWater() : null;
        var position = water ?? RandomPosition.Find(Mob, 5, 4, land: false);
        if (position is not VectorD point)
            return false;
        Destination = point;
        return true;
    }

    private VectorD? FindWater()
    {
        var origin = (Vector)Mob.Position.Floor();
        var block = Mob.Terrain.GetBlock(origin);
        if (block is null || BlockCollisionShapes.Get(Mob.Level, origin, block).Count != 0)
            return null;

        // BlockPos's Manhattan order: increasing distance, X then Y ascending, positive Z before its mirror.
        for (var distance = 0; distance <= 11; distance++)
        {
            for (var x = -Math.Min(5, distance); x <= Math.Min(5, distance); x++)
            {
                var reachY = Math.Min(1, distance - Math.Abs(x));
                for (var y = -reachY; y <= reachY; y++)
                {
                    var z = distance - Math.Abs(x) - Math.Abs(y);
                    if (z > 5)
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

    // CombatDamageKind groups some sources (lava/fire contact and projectile subtypes). These groups have the
    // same membership in the default panic tag. The generated entries include vanilla's nested tag references.
    private static string DamageIdentifier(CombatDamageKind kind) => "minecraft:" + (kind switch
    {
        CombatDamageKind.Melee => "mob_attack",
        CombatDamageKind.Projectile => "arrow",
        CombatDamageKind.Fall => "fall",
        CombatDamageKind.Fire => "on_fire",
        CombatDamageKind.FireContact => "in_fire",
        CombatDamageKind.Explosion => "explosion",
        CombatDamageKind.Magic => "magic",
        CombatDamageKind.Starvation => "starve",
        CombatDamageKind.Void => "out_of_world",
        CombatDamageKind.SonicBoom => "sonic_boom",
        CombatDamageKind.Suffocation => "in_wall",
        CombatDamageKind.Freezing => "freeze",
        CombatDamageKind.HotFloor => "hot_floor",
        CombatDamageKind.Thorns => "thorns",
        CombatDamageKind.Drowning => "drown",
        CombatDamageKind.FallingStalactite => "falling_stalactite",
        CombatDamageKind.SweetBerryBush => "sweet_berry_bush",
        CombatDamageKind.Lightning => "lightning_bolt",
        CombatDamageKind.Cactus => "cactus",
        CombatDamageKind.Campfire => "campfire",
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    });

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

    public RandomStrollGoal(PathfinderMob mob, float speed) : this(mob, speed, 120) { }

    internal RandomStrollGoal(PathfinderMob mob, float speed, int interval) : base(mob, speed)
    {
        this.interval = interval;
    }

    internal VectorD Destination { get; private set; }

    internal static RandomStrollGoal ForAnimal(FarmAnimal mob) => mob switch
    {
        Strider => new RandomStrollGoal(mob, 1, 60),
        Turtle turtle => new TurtleRandomStrollGoal(turtle),
        Rabbit => new WaterAvoidingRandomStrollGoal(mob, 0.6f),
        _ => new WaterAvoidingRandomStrollGoal(mob, 1)
    };

    public override bool CanStart()
    {
        if (Mob.ControllingPassenger is not null || Mob.NoActionTime >= 100 || Mob.Random.Next((interval + 1) / 2) != 0)
            return false;
        var position = GetPosition();
        if (position is not VectorD point)
            return false;
        Destination = point;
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

internal sealed class WaterAvoidingRandomStrollGoal(PathfinderMob mob, float speed, float probability = 0.001f)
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
            .Where(target => target.Health > 0 && target.GameMode != GameMode.Spectator)
            .MinBy(target => (target.Position - mob.Position).MagnitudeSquared());
        return player != null;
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
        mob.LookControl.LookAt(player!.Position + new VectorD(0, (float)(player.HeadY - player.Position.Y), 0));
        return default;
    }

    public override void Stop() => player = null;
}

public sealed class RandomLookAroundGoal(Mob mob) : Goal
{
    private VectorD direction;
    private long endTick;
    public override GoalControls Controls => GoalControls.Look;
    public override bool CanStart() => mob.Random.NextSingle() < 0.02f;

    public override ValueTask StartAsync()
    {
        var angle = mob.Random.NextSingle() * MathF.Tau;
        direction = new VectorD(MathF.Cos(angle), 0, MathF.Sin(angle));
        endTick = mob.AiTick + 20 + mob.Random.Next(20);
        return default;
    }

    public override bool CanContinue() => mob.AiTick < endTick;

    public override ValueTask TickAsync()
    {
        mob.LookControl.LookAt(mob.EyePosition + direction);
        return default;
    }
}

public sealed class TemptGoal(Animal pig, Func<Obsidian.API.Inventory.ItemStack?, bool> food, float speed = 1.2f) : NavigationGoal(pig, speed)
{
    private IPlayer? player;
    private long cooldownEnd;

    internal override bool ForgetEvictedEntities(HashSet<IEntity> removed)
    {
        if (player is null || !removed.Contains(player))
            return false;

        player = null;
        return true;
    }

    public override GoalControls Controls => GoalControls.Move | GoalControls.Look;

    public override bool CanStart()
    {
        if (pig.AiTick < cooldownEnd)
            return false;
        player = pig.Level.GetPlayersInRange(pig.Position, 10)
            .Where(IsTempting).MinBy(target => (target.Position - pig.Position).MagnitudeSquared());
        return player != null;
    }

    private bool IsTempting(IPlayer target) => target.Health > 0 && target.GameMode != GameMode.Spectator &&
        (food(target.GetHeldItem()) || food(target.GetOffHandItem()));

    public override bool CanContinue() => player != null && player.Level == pig.Level && IsTempting(player) &&
        (player.Position - pig.Position).MagnitudeSquared() <= 100;

    public override ValueTask TickAsync()
    {
        pig.LookControl.LookAt(player!);
        if ((player!.Position - pig.Position).MagnitudeSquared() < 6.25f)
            Navigation.Stop();
        else
            MoveTo(player);
        return default;
    }

    public override void Stop()
    {
        base.Stop();
        player = null;
        cooldownEnd = pig.AiTick + 100;
    }
}

public sealed class FollowParentGoal(Animal pig) : NavigationGoal(pig, 1.1f)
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
        if (!pig.IsBaby)
            return false;
        parent = pig.GetEntitiesNear(16).OfType<Animal>().Where(target => target.Type == pig.Type && !target.IsBaby && target.Alive && !target.IsRemoved &&
            Math.Abs(target.Position.X - pig.Position.X) <= 8 + pig.Dimension.Width &&
            Math.Abs(target.Position.Y - pig.Position.Y) <= 4 + pig.Dimension.Height &&
            Math.Abs(target.Position.Z - pig.Position.Z) <= 8 + pig.Dimension.Width)
            .MinBy(target => (target.Position - pig.Position).MagnitudeSquared());
        return parent != null && (parent.Position - pig.Position).MagnitudeSquared() >= 9;
    }

    public override bool CanContinue()
    {
        if (!pig.IsBaby || parent == null || !parent.Alive || parent.IsRemoved || parent.Level != pig.Level)
            return false;
        var distance = (parent.Position - pig.Position).MagnitudeSquared();
        return distance is >= 9 and <= 256;
    }

    public override ValueTask TickAsync()
    {
        if (pig.AiTick >= nextPathTick)
        {
            nextPathTick = pig.AiTick + 10;
            MoveTo(parent!);
        }
        return default;
    }

    public override void Stop()
    {
        parent = null;
    }
}

public sealed class BreedGoal(Animal pig) : NavigationGoal(pig, 1)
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
        if (!pig.CanBreed)
            return false;
        mate = pig.GetEntitiesNear(8).OfType<Animal>().Where(pig.CanMateWith)
            .MinBy(target => (target.Position - pig.Position).MagnitudeSquared());
        return mate != null;
    }

    public override ValueTask StartAsync()
    {
        startTick = pig.AiTick;
        return default;
    }
    public override bool CanContinue() => pig.CanBreed && mate != null && mate.CanBreed && mate.Level == pig.Level && pig.AiTick - startTick < 60;

    public override ValueTask TickAsync()
    {
        pig.LookControl.LookAt(mate!);
        MoveTo(mate!);
        if (pig.AiTick - startTick >= 59 && (mate!.Position - pig.Position).MagnitudeSquared() < 9)
            pig.BreedWith(mate);
        return default;
    }

    public override void Stop()
    {
        base.Stop();
        mate = null;
    }
}

public sealed class NearestAttackableTargetGoal(PathfinderMob zombie, Func<IEntity, bool> predicate, bool mustSee = true) : Goal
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
        if (zombie.Random.Next(5) != 0)
            return false;
        candidate = zombie.Level.GetEntitiesInRange(zombie.Position, zombie.FollowRange, predicate)
            .Where(target => zombie.IsValidTarget(target) && (!mustSee || zombie.CanSee(target)))
            .MinBy(target => (target.Position - zombie.Position).MagnitudeSquared());
        return candidate != null;
    }

    public override async ValueTask StartAsync()
    {
        await zombie.ChangeTargetAsync(candidate, TargetReason.NearestTarget);
        unseenTicks = 0;
    }

    public override bool CanContinue()
    {
        var target = zombie.AttackTarget;
        if (target == null || !zombie.IsValidTarget(target) ||
            (target.Position - zombie.Position).MagnitudeSquared() > zombie.FollowRange * zombie.FollowRange)
        {
            return false;
        }

        unseenTicks = !mustSee || zombie.CanSee(target) ? 0 : unseenTicks + 2;
        return unseenTicks <= 60;
    }

    public override void Stop()
    {
        zombie.ClearTarget();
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
        var range = mob.FollowRange;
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
        (target.Position - mob.Position).MagnitudeSquared() <= mob.FollowRange * mob.FollowRange;

    public override void Stop() => mob.ClearTarget();
}

public class MeleeAttackGoal(PathfinderMob mob, float speed = 1) : NavigationGoal(mob, speed)
{
    private long lastUseTick = -20;
    private long nextAttackTick;
    private long nextPathTick;
    private VectorD lastTargetPosition;
    protected int AttackCooldown => (int)Math.Max(0, nextAttackTick - Mob.AiTick);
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
        Navigation.SpeedModifier = Speed;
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
        Mob.LookControl.LookAt(target.Position + new VectorD(0, target is Mob other ? other.EyeHeight : target.Dimension.Height * 0.85f, 0), 30, 30);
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
