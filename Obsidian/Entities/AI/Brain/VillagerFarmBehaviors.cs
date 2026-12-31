using Obsidian.API.AI;
using Obsidian.API.Inventory;
using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.WorldData;

namespace Obsidian.Entities.AI.Brain;

/// <summary>What harvesting and bone meal share: the cells around the villager's feet, and its walk to one.</summary>
internal static class VillagerFarming
{
    /// <summary>How near the middle of a cell the villager has to be to work on it, in blocks.</summary>
    public const double WorkDistance = 1;

    private const float WalkSpeed = 0.5f;

    /// <summary>
    /// The feet's cell and those around it, by x, then y, then z: the order the draws choose from them in.
    /// </summary>
    public static readonly Vector[] Around =
    [
        .. from x in Enumerable.Range(-1, 3)
           from y in Enumerable.Range(-1, 3)
           from z in Enumerable.Range(-1, 3)
           select new Vector(x, y, z)
    ];

    /// <summary>Has the villager walk up to a cell and look at it.</summary>
    public static void Approach(in BrainContext context, Vector cell)
    {
        var target = new PositionTarget.Block(cell);
        context.Memories.Set(VanillaMemories.WalkTarget, new WalkTarget(target, WalkSpeed, 1));
        context.Memories.Set(VanillaMemories.LookTarget, target);
    }
}

/// <summary>
/// Vanilla's <c>HarvestFarmland</c>: a farmer with farmland nearby picks one of the ripe crops and bare plots around it
/// at random, walks up to it, breaks the crop and plants the first seed it carries. Once a crop grows there it goes on
/// to another. The choices draw from the level's random.
/// </summary>
internal sealed class HarvestFarmlandBehavior(bool isFarmer) : TimedBehavior(
    "harvest_farmland",
    [
        (VanillaMemories.LookTarget, MemoryState.Absent),
        (VanillaMemories.WalkTarget, MemoryState.Absent),
        (VanillaMemories.SecondaryJobSite, MemoryState.Present),
    ],
    Duration,
    Duration)
{
    private const int Duration = 60;
    private const int MaxTicksWorked = 200;

    // How long after a run the next one gets to work, and how long it waits after turning to another cell.
    private const int RestTicks = 40;
    private const int TurnTicks = 20;

    private readonly List<Vector> cells = [];
    private Vector? target;
    private long waitsUntil;
    private int ticksWorked;

    protected override bool CanStart(in BrainContext context)
    {
        if (!isFarmer || !context.Level.LevelData.GetBooleanRule("mob_griefing"))
            return false;

        this.cells.Clear();
        foreach (var offset in VillagerFarming.Around)
        {
            var cell = (Vector)(context.Mob.Position + (VectorD)offset).Floor();
            if (NeedsWork(context.Mob.Terrain, cell))
                this.cells.Add(cell);
        }

        this.target = this.Choose(context);
        return this.target is not null;
    }

    // While it still waits it starts all the same, without going anywhere.
    protected override void Start(in BrainContext context)
    {
        if (context.GameTime > this.waitsUntil && this.target is Vector cell)
            VillagerFarming.Approach(context, cell);
    }

    protected override bool CanContinue(in BrainContext context) => this.ticksWorked < MaxTicksWorked;

    protected override void Tick(in BrainContext context)
    {
        if (this.target is Vector cell)
        {
            if (!VillagerPoiBehaviors.IsNear(context.Mob, cell, VillagerFarming.WorkDistance))
                return;

            if (context.GameTime > this.waitsUntil)
                this.WorkOn(context, cell);
        }

        this.ticksWorked++;
    }

    protected override void Finish(in BrainContext context)
    {
        context.Memories.Erase(VanillaMemories.LookTarget);
        context.Memories.Erase(VanillaMemories.WalkTarget);
        this.ticksWorked = 0;
        this.waitsUntil = context.GameTime + RestTicks;
    }

    // One step a tick: the crop breaks, the seed goes in on the next, and only then does the farmer see it growing and
    // turn to another cell.
    private void WorkOn(in BrainContext context, Vector cell)
    {
        if (context.Mob is not Villager villager || villager.Terrain.GetBlock(cell) is not IBlock block)
            return;

        if (Growth.IsRipeCrop(block))
        {
            var level = context.Level;
            villager.Brain!.Defer(() => level.DestroyBlockInTickAsync(cell, villager, expected: block));
        }
        else if (block.IsAir)
        {
            Plant(context.Level, villager, cell);
        }
        else if (Growth.IsCrop(block))
        {
            this.TurnFrom(context, cell);
        }
    }

    private void TurnFrom(in BrainContext context, Vector cell)
    {
        this.cells.Remove(cell);
        this.target = this.Choose(context);
        if (this.target is not Vector next)
            return;

        this.waitsUntil = context.GameTime + TurnTicks;
        VillagerFarming.Approach(context, next);
    }

    private Vector? Choose(in BrainContext context) =>
        this.cells.Count == 0 ? null : this.cells[context.NextLevelInt(this.cells.Count)];

    private static bool NeedsWork(MobTerrain terrain, Vector cell) =>
        terrain.GetBlock(cell) is IBlock block
        && (Growth.IsRipeCrop(block) || block.IsAir && IsFarmland(terrain.GetBlock(cell + Vector.Down)));

    private static bool IsFarmland(IBlock? block) => block?.RegistryId == BlockIds.Farmland;

    // The first slot with something to plant gives one of it.
    private static void Plant(AbstractLevel level, Villager villager, Vector cell)
    {
        for (var slot = 0; slot < VillagerInventory.SlotCount; slot++)
        {
            var seed = villager.Inventory[slot];
            if (seed.IsAir
                || !TagsRegistry.Contains("item", "minecraft:villager_plantable_seeds", seed.Holder.Id)
                || !BlocksRegistry.TryGetBlock(seed.Holder, out var crop))
            {
                continue;
            }

            if (level.PlantForMob(cell, crop, villager))
                villager.Inventory.Take(slot, 1);

            return;
        }
    }
}

/// <summary>
/// Vanilla's <c>UseBonemeal</c>: a villager that carries bone meal holds one up, walks to one of the growing crops
/// around it and uses it there every 40 ticks. The choices, and how far a crop grows, draw from the level's random.
/// </summary>
internal sealed class UseBoneMealBehavior() : TimedBehavior(
    "use_bonemeal",
    [
        (VanillaMemories.LookTarget, MemoryState.Absent),
        (VanillaMemories.WalkTarget, MemoryState.Absent),
    ],
    Duration,
    Duration)
{
    private const int Duration = 60;
    private const int MaxTicksWorked = 80;
    private const int TicksBetweenUses = 40;

    // In the mob's own ticks: how often it looks for a crop, and how long after a run.
    private const int CheckInterval = 10;
    private const int TicksBetweenRuns = 160;

    private Vector? target;
    private long nextUse;
    private long lastRun;
    private int ticksWorked;

    protected override bool CanStart(in BrainContext context)
    {
        var ticks = context.Mob.AiTick;
        if (ticks % CheckInterval != 0
            || this.lastRun != 0 && this.lastRun + TicksBetweenRuns > ticks
            || context.Mob is not Villager villager
            || villager.Inventory.IndexOf(ItemIds.BoneMeal) < 0)
        {
            return false;
        }

        this.target = Choose(context);
        return this.target is not null;
    }

    protected override void Start(in BrainContext context)
    {
        if (this.target is Vector crop)
            VillagerFarming.Approach(context, crop);

        ((Villager)context.Mob).ShowInHand(ItemsRegistry.GetSingleItem(ItemsRegistry.BoneMeal));
        this.nextUse = context.GameTime;
        this.ticksWorked = 0;
    }

    protected override bool CanContinue(in BrainContext context) =>
        this.ticksWorked < MaxTicksWorked && this.target is not null;

    // Bone meal that does nothing isn't used up, and is tried again on the next tick.
    protected override void Tick(in BrainContext context)
    {
        if (this.target is not Vector crop
            || context.GameTime < this.nextUse
            || !VillagerPoiBehaviors.IsNear(context.Mob, crop, VillagerFarming.WorkDistance))
        {
            return;
        }

        var inventory = ((Villager)context.Mob).Inventory;
        var slot = inventory.IndexOf(ItemIds.BoneMeal);
        if (slot >= 0 && context.Level.TryGrowWithBoneMeal(crop))
        {
            inventory.Take(slot, 1);
            context.Level.BroadcastLevelEvent(Growth.BoneMealEvent, crop, Growth.BoneMealParticles);

            this.target = Choose(context);
            if (this.target is Vector next)
                VillagerFarming.Approach(context, next);

            this.nextUse = context.GameTime + TicksBetweenUses;
        }

        this.ticksWorked++;
    }

    protected override void Finish(in BrainContext context)
    {
        ((Villager)context.Mob).ShowInHand(ItemStack.Air);
        this.lastRun = context.Mob.AiTick;
    }

    // Each growing crop takes the place of the choice so far at one in the number seen, which draws once for each.
    private static Vector? Choose(in BrainContext context)
    {
        var terrain = context.Mob.Terrain;
        var feet = (Vector)context.Mob.Position.Floor();
        Vector? chosen = null;
        var seen = 0;

        foreach (var offset in VillagerFarming.Around)
        {
            var cell = feet + offset;
            var isGrowing = terrain.GetBlock(cell) is IBlock block
                && Growth.IsCrop(block)
                && !Growth.IsRipeCrop(block);
            if (!isGrowing)
                continue;

            seen++;
            if (context.NextLevelInt(seen) == 0)
                chosen = cell;
        }

        return chosen;
    }
}
