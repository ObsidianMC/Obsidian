using Obsidian.API.AI;
using Obsidian.API.Inventory;
using Obsidian.WorldData;

namespace Obsidian.Entities.AI.Brain;

/// <summary>
/// A sensor of one of vanilla's sensor types, which gives its scan interval and the memories it registers.
/// </summary>
internal abstract class VanillaSensor(string id) : BrainSensor(VanillaSensorTypes.All[id].Interval)
{
    public override IEnumerable<MemoryKey> Memories =>
        VanillaSensorTypes.All[id].Memories.Select(identifier =>
            MemoryKey.TryGet(identifier, out var key)
                ? key
                : throw new InvalidOperationException($"The sensor {id} registers the unknown memory {identifier}."));

    /// <summary>
    /// The mob's follow range, which vanilla's sensors scan and target within.
    /// </summary>
    protected static double FollowRange(Mob mob) => mob.GetAttributeValueDouble("minecraft:generic.follow_range");

    /// <summary>
    /// Vanilla's <c>Sensor.updateTargetingConditionRanges</c>: every scan of any mob sets the range all mobs of the
    /// level target within, until the next scan. Vanilla keeps it in static fields, for the whole server.
    /// </summary>
    protected override void OnScanning(in BrainContext context) =>
        context.Level.SensorTargetingRange = FollowRange(context.Mob);

    // The range the last scan in the level left, which isn't the mob's own when another mob scanned after it.
    private static double TargetingRange(Mob mob) =>
        mob.Level is AbstractLevel level ? level.SensorTargetingRange : FollowRange(mob);

    /// <summary>
    /// Vanilla's <c>Sensor.isEntityTargetable</c>: a living, non-spectating entity other than the mob, within the
    /// targeting range the level's last scan left (scaled by how visible it is, unless it's the brain's attack
    /// target) and in its line of sight.
    /// </summary>
    protected static bool IsTargetable(Mob mob, ILiving entity)
    {
        if (ReferenceEquals(entity, mob) || entity.Health <= 0 || entity is IPlayer { GameMode: GameMode.Spectator })
            return false;

        // Peek reads nothing for a brain without the attack-target memory, whatever target the mob has.
        var isAttackTarget = ReferenceEquals(mob.MemoryStore.Peek(VanillaMemories.AttackTarget), entity);
        return TargetVisibility.InRange(mob, entity, TargetingRange(mob), ignoreVisibility: isAttackTarget)
            && mob.CanSee(entity);
    }

    /// <summary>
    /// Vanilla's <c>Sensor.isEntityAttackable</c>: targetable, a target the mob may attack, and no ally of its team.
    /// </summary>
    internal static bool IsAttackable(Mob mob, ILiving entity) =>
        CombatBehaviors.CanAttack(mob, entity) && !IsTeammate(mob, entity) && IsTargetable(mob, entity);

    /// <summary>
    /// Vanilla's <c>Sensor.isEntityAttackableIgnoringLineOfSight</c>: <see cref="IsAttackable"/> for an entity the mob
    /// needn't see.
    /// </summary>
    internal static bool IsAttackableIgnoringSight(Mob mob, ILiving entity)
    {
        if (ReferenceEquals(entity, mob) || !CombatBehaviors.CanAttack(mob, entity) || IsTeammate(mob, entity))
            return false;

        var isAttackTarget = ReferenceEquals(mob.MemoryStore.Peek(VanillaMemories.AttackTarget), entity);
        return TargetVisibility.InRange(mob, entity, TargetingRange(mob), ignoreVisibility: isAttackTarget);
    }

    // Vanilla's Entity.isAlliedTo for entities without an owner: both on the same scoreboard team.
    internal static bool IsTeammate(Mob mob, ILiving entity)
    {
        if (mob.Level is not AbstractLevel { OwningServer: { } server }
            || server.ScoreboardManager.DefaultScoreboard is not Scoreboard { HasTeams: true } board)
        {
            return false;
        }

        var team = board.TeamOf(ScoreHolderArgument.NameOf(mob));
        return team is not null && ReferenceEquals(team, board.TeamOf(ScoreHolderArgument.NameOf(entity)));
    }

    protected static double DistanceSquared(Mob mob, IEntity entity) => (entity.Position - mob.Position).MagnitudeSquared();
}

/// <summary>
/// Vanilla's <c>nearest_living_entities</c> sensor: the living entities whose boxes meet the mob's box grown by its
/// follow range, nearest first, and which of them it can see, decided once each until the next scan.
/// </summary>
internal class NearestLivingEntitiesSensor(string id = "minecraft:nearest_living_entities") : VanillaSensor(id)
{
    protected override void Scan(in BrainContext context)
    {
        var mob = context.Mob;
        var range = FollowRange(mob);
        var bounds = mob.BoundingBox;
        var area = new BoundingBox(bounds.Min - range, bounds.Max + range);

        // A sphere wide enough to hold the grown box, narrowed to the living entities whose boxes meet it, filtered
        // before they're sorted. Vanilla then sorts them by distance, and entities at the same distance keep the order
        // of its lookup: section by section, and in each the order they came into it.
        var reach = (float)((range + mob.Dimension.Width + mob.Dimension.Height) * 2);
        var nearby = context.Level.GetEntitiesInRange(mob.Position, reach, entity => IsNearby(mob, area, entity))
            .Cast<ILiving>()
            .OrderBy(entity => DistanceSquared(mob, entity))
            .ThenBy(SectionOrder)
            .ThenBy(entity => (entity as Entity)?.SectionEntry ?? 0)
            .ToList();

        var known = new Dictionary<ILiving, bool>(ReferenceEqualityComparer.Instance);
        bool IsVisible(ILiving entity)
        {
            if (!known.TryGetValue(entity, out var visible))
            {
                visible = IsTargetable(mob, entity);
                known[entity] = visible;
            }
            return visible;
        }

        context.Memories.Set(VanillaMemories.Mobs, nearby);
        context.Memories.Set(VanillaMemories.VisibleMobs, new VisibleLivingEntities(nearby, IsVisible));
    }

    // Vanilla's EntitySectionStorage walks its sections by x, then by z and by y as unsigned numbers, so a negative
    // z or y comes after every other.
    private static (int X, uint Z, uint Y) SectionOrder(ILiving entity)
    {
        var cell = (Vector)entity.Position.Floor();
        return (cell.X >> 4, (uint)(cell.Z >> 4), (uint)(cell.Y >> 4));
    }

    private static bool IsNearby(Mob mob, BoundingBox area, IEntity entity) =>
        entity is ILiving { Health: > 0 } living
        && !ReferenceEquals(living, mob)
        && MobTerrain.Overlaps(area, living.Dimension.CreateBBFromPosition(living.Position));
}

/// <summary>
/// Vanilla's <c>nearest_players</c> sensor: the level's non-spectating players within the mob's follow range,
/// nearest first, and the nearest of them it can see and could attack.
/// </summary>
internal sealed class NearestPlayersSensor() : VanillaSensor("minecraft:nearest_players")
{
    protected override void Scan(in BrainContext context)
    {
        var mob = context.Mob;
        var range = FollowRange(mob);
        var players = mob.Level.Players.Values
            .Where(player => player.GameMode != GameMode.Spectator)
            .Where(player => DistanceSquared(mob, player) < range * range)
            .OrderBy(player => DistanceSquared(mob, player))
            .ToList();
        var visible = players.Where(player => IsTargetable(mob, player)).ToList();
        var attackable = visible.Where(player => IsAttackable(mob, player)).ToList();

        var memories = context.Memories;
        memories.Set<IReadOnlyList<IPlayer>>(VanillaMemories.NearestPlayers, players);
        memories.Set(VanillaMemories.NearestVisiblePlayer, visible.FirstOrDefault());
        memories.Set<IReadOnlyList<IPlayer>>(VanillaMemories.NearestVisibleTargetablePlayers, attackable);
        memories.Set(VanillaMemories.NearestVisibleTargetablePlayer, attackable.FirstOrDefault());
    }
}

/// <summary>
/// Vanilla's <c>hurt_by</c> sensor: the last hit within 40 ticks and the living entity that caused it, which is
/// forgotten once it dies or leaves the level.
/// </summary>
internal sealed class HurtBySensor() : VanillaSensor("minecraft:hurt_by")
{
    protected override void Scan(in BrainContext context)
    {
        var mob = context.Mob;
        var memories = context.Memories;
        if (mob.RecentDamageSource is { } source)
        {
            memories.Set(VanillaMemories.HurtBy, source);
            if (source.Attacker is ILiving attacker)
                memories.Set(VanillaMemories.HurtByEntity, attacker);
        }
        else
        {
            memories.Erase(VanillaMemories.HurtBy);
        }

        if (memories.TryGet(VanillaMemories.HurtByEntity, out var entity) && (entity.Health <= 0 || entity.Level != mob.Level))
            memories.Erase(VanillaMemories.HurtByEntity);
    }
}

/// <summary>
/// Vanilla's tempting sensors: the nearest non-spectating player within the mob's tempt range, line of sight
/// ignored, who holds a tempting item in either hand and doesn't ride the mob.
/// </summary>
internal sealed class TemptingSensor(string id, Func<ItemStack, bool> tempts) : VanillaSensor(id)
{
    /// <summary>
    /// Vanilla's <c>frog_temptations</c> sensor: items tagged <c>minecraft:frog_food</c>.
    /// </summary>
    public static TemptingSensor Frog() => new(
        "minecraft:frog_temptations",
        stack => stack is { Count: > 0 } && TagsRegistry.Contains("item", "minecraft:frog_food", stack.Holder.Id));

    /// <summary>
    /// Vanilla's <c>nautilus_temptations</c> sensor: items tagged <c>minecraft:nautilus_food</c>.
    /// </summary>
    public static TemptingSensor Nautilus() => new(
        "minecraft:nautilus_temptations",
        Obsidian.Entities.Nautilus.IsFood);

    /// <summary>
    /// Vanilla's <c>food_temptations</c> sensor (<c>TemptingSensor.forAnimal</c>): the items the animal eats.
    /// </summary>
    public static TemptingSensor Food(Func<ItemStack?, bool> isFood) => new(
        "minecraft:food_temptations",
        stack => isFood(stack));

    protected override void Scan(in BrainContext context)
    {
        var mob = context.Mob;
        var range = mob.GetAttributeValueDouble("minecraft:tempt_range");
        var player = mob.Level.Players.Values
            .Where(candidate => candidate.GameMode != GameMode.Spectator && candidate.Health > 0)
            .Where(candidate => range <= 0 || TargetVisibility.InRange(mob, candidate, range))
            .Where(candidate => tempts(candidate.GetHeldItem()) || tempts(candidate.GetOffHandItem()))
            .Where(candidate => !mob.Passengers.Any(passenger => ReferenceEquals(passenger, candidate)))
            .MinBy(candidate => DistanceSquared(mob, candidate));

        context.Memories.Set(VanillaMemories.TemptingPlayer, player);
    }
}

/// <summary>
/// Vanilla's <c>nearest_adult</c> sensor: from the mob's last scan of visible living entities, the nearest of its own
/// type that isn't a baby.
/// </summary>
internal sealed class AdultSensor() : VanillaSensor("minecraft:nearest_adult")
{
    protected override void Scan(in BrainContext context)
    {
        var mob = context.Mob;
        if (!context.Memories.TryGet(VanillaMemories.VisibleMobs, out var visible))
            return;

        var adult = visible.FindClosest(entity => entity.Type == mob.Type && entity is not IAgeable { IsBaby: true });
        context.Memories.Set(VanillaMemories.NearestVisibleAdult, adult);
    }
}

/// <summary>
/// Vanilla's <c>axolotl_attackables</c> sensor: from the mob's last scan of visible living entities, the nearest one
/// within 8 blocks that is in water, that it may attack, and that is always hostile to it or, while it doesn't cool
/// down from hunting, its prey.
/// </summary>
internal sealed class AxolotlAttackablesSensor() : VanillaSensor("minecraft:axolotl_attackables")
{
    private const double Reach = 8;

    protected override void Scan(in BrainContext context)
    {
        var mob = context.Mob;
        var hunts = !context.Memories.Has(VanillaMemories.HasHuntingCooldown);
        context.Memories.TryGet(VanillaMemories.VisibleMobs, out var visible);
        var target = visible?.FindClosest(entity =>
            DistanceSquared(mob, entity) <= Reach * Reach
            && entity is Mob { InWater: true } prey
            && (TagsRegistry.EntityType.AxolotlAlwaysHostiles.Entries.Contains(prey.TypeId)
                || hunts && TagsRegistry.EntityType.AxolotlHuntTargets.Entries.Contains(prey.TypeId))
            && IsAttackable(mob, entity));
        context.Memories.Set(VanillaMemories.NearestAttackable, target);
    }
}
