using Obsidian.API.Registries;
using Obsidian.API.Data;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.API.Inventory;
using Obsidian.API.Inventory.DataComponents;

namespace Obsidian.API.Loot;

/// <summary>
/// The state shared while generating loot from a table, like vanilla's <c>LootContext</c>: the random source every
/// draw comes from, the luck and the optional context parameters.
/// </summary>
/// <remarks>
/// A context is used for a single generation; it isn't thread-safe. Use <see cref="LootTable.CreateRandom"/> to seed
/// <see cref="Random"/> the way vanilla does for a stored loot table seed.
/// </remarks>
public sealed class LootContext
{
    private readonly HashSet<LootTable> visitedTables = [];

    /// <summary>
    /// Gets the random source every draw of the generation comes from, in vanilla's order.
    /// </summary>
    public required IRandomSource Random { get; init; }

    private NumberContext? numbers;

    /// <summary>
    /// The shared provider context, using the same random stream and predicates as this loot evaluation.
    /// </summary>
    public NumberContext Numbers => this.numbers ??= new NumberContext
    {
        Random = this.Random,
        TestCondition = condition => LootTableJson.ReadCondition(condition).Test(this),
        EnchantmentLevel = this.EnchantmentLevel
    };

    /// <summary>The enchantment-level context parameter, when evaluating an enchantment's data.</summary>
    public int? EnchantmentLevel { get; init; }

    /// <summary>
    /// Raises the weight of entries with a quality and adds bonus rolls. For containers this is the opening player's
    /// luck attribute, 0 without luck effects.
    /// </summary>
    public float Luck { get; init; }

    /// <summary>
    /// Where the loot is generated (vanilla's <c>origin</c> parameter); for containers, the center of the block.
    /// </summary>
    public VectorD? Origin { get; init; }

    /// <summary>
    /// The entity the loot is generated for (vanilla's <c>this_entity</c> parameter), e.g. the player opening a container.
    /// </summary>
    public IEntity? ThisEntity { get; init; }

    /// <summary>
    /// The entity an action targets (vanilla's <c>target_entity</c>), like the one <c>/compute entity</c> selects.
    /// </summary>
    public IEntity? TargetEntity { get; init; }

    /// <summary>The stack used to break a block, or null for an empty hand or explosion.</summary>
    public ItemStack? Tool { get; init; }

    /// <summary>
    /// The entity responsible for killing the entity whose loot this is (vanilla's <c>attacking_entity</c>), like the
    /// player who shot it.
    /// </summary>
    public IEntity? AttackingEntity { get; init; }

    /// <summary>The projectile or entity that dealt the final hit, for direct_attacker predicates.</summary>
    public IEntity? DirectAttackingEntity { get; init; }

    /// <summary>Whether this loot is evaluated with a damage source, including one with no attacking entity.</summary>
    internal bool HasDamageSource { get; init; }

    /// <summary>
    /// Resolves a furnace recipe. Return its result stack, or null when the input cannot be smelted.
    /// </summary>
    public Func<ItemStack, ItemStack?>? SmeltItem { get; init; }

    internal Func<IEntity, string, ItemStack?>? EntityEquipment { get; init; }
    internal Func<IEntity, bool>? EntityIsOnFire { get; init; }
    internal Func<IEntity, bool>? EntityIsBaby { get; init; }

    /// <summary>The entity's cube size, or null for an entity that is not a cube mob.</summary>
    internal Func<IEntity, int?>? EntityCubeSize { get; init; }

    /// <summary>The frog's variant identifier, or null for an entity that is not a frog.</summary>
    internal Func<IEntity, string?>? EntityFrogVariant { get; init; }

    /// <summary>
    /// Whether the entity is a fishing hook in open water (the <c>minecraft:type_specific/fishing_hook</c> predicate),
    /// or null when it is not a fishing hook.
    /// </summary>
    internal Func<IEntity, bool?>? EntityFishingOpenWater { get; init; }

    /// <summary>
    /// The villager variant (<c>minecraft:villager/variant</c>, like <c>minecraft:plains</c>) of an entity, for
    /// component predicates, or null when the entity has none.
    /// </summary>
    internal Func<IEntity, string?>? EntityVillagerVariant { get; init; }

    /// <summary>
    /// Whether enchanting modifiers may add an additional trade cost to the item (vanilla's
    /// <c>additional_cost_component_allowed</c> parameter), as merchants' trade drawing allows.
    /// </summary>
    public bool AdditionalCostComponentAllowed { get; init; }

    /// <summary>The identifier of the biome at a position, for biome location checks, or null when it is not loaded.</summary>
    internal Func<VectorD, string?>? OriginBiome { get; init; }

    /// <summary>
    /// The player who hurt the entity whose loot this is lately (vanilla's <c>last_damage_player</c>), which
    /// <c>killed_by_player</c> conditions require.
    /// </summary>
    public IPlayer? LastDamagePlayer { get; init; }

    /// <summary>
    /// Fallback weapon for callers without a living attacker's equipment resolver. The server resolves enchantments
    /// from the attacker's current applicable equipment, including for projectile kills.
    /// </summary>
    public ItemStack? AttackerWeapon { get; init; }

    internal Func<string, int>? ResolveAttackerEnchantment { get; init; }

    internal int AttackerEnchantmentLevel(string identifier) => this.ResolveAttackerEnchantment is not null
        ? this.ResolveAttackerEnchantment(identifier)
        : LootTableJson.EnchantmentLevel(this.AttackerWeapon, identifier);


    /// <summary>The block before removal, for block predicates and state copying.</summary>
    public IBlock? BlockState { get; init; }

    /// <summary>The state's named values, supplied by the level.</summary>
    public IReadOnlyDictionary<string, string> BlockProperties { get; init; } =
        ImmutableDictionary<string, string>.Empty;

    /// <summary>Radius when explosion drop decay is enabled; null makes all items survive.</summary>
    public float? ExplosionRadius { get; init; }

    /// <summary>Components exposed by the broken block entity for copy_components.</summary>
    public IReadOnlyList<DataComponent> BlockEntityComponents { get; init; } = [];

    /// <summary>Dynamic drops supplied by a block entity, such as a decorated pot's contents.</summary>
    public Action<string, Action<ItemStack>>? DynamicDrops { get; init; }

    /// <summary>Tests a location predicate, including its offsets, against the containing level.</summary>
    public Func<System.Text.Json.JsonElement, bool>? TestLocation { get; init; }

    /// <summary>
    /// Resolves the tables referenced by <c>minecraft:loot_table</c> entries. Defaults to the vanilla tables in
    /// <see cref="LootTables.All"/>; unknown ids generate nothing.
    /// </summary>
    public Func<string, LootTable?> ResolveTable { get; init; } = id => LootTables.All.GetValueOrDefault(id);

    /// <summary>
    /// Creates the explorer maps of <c>minecraft:exploration_map</c> functions, or <c>null</c> where the level can't (the map
    /// is then left as is).
    /// </summary>
    public IExplorationMapFactory? ExplorationMaps { get; init; }

    /// <summary>
    /// Marks <paramref name="table"/> as being generated; returns false when it already is, which means tables
    /// reference each other in a loop.
    /// </summary>
    internal bool TryEnter(LootTable table) => this.visitedTables.Add(table);

    internal void Exit(LootTable table) => this.visitedTables.Remove(table);
}
