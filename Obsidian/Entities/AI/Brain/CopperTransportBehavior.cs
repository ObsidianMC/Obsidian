using Obsidian.API.AI;
using Obsidian.API.BlockEntities;
using Obsidian.API.Blocks;
using Obsidian.API.Inventory;
using Obsidian.WorldData;

namespace Obsidian.Entities.AI.Brain;

internal sealed class CopperTransportBehavior() : TimedBehavior(
    "transport_items",
    [
        (VanillaMemories.VisitedBlockPositions, MemoryState.Registered),
        (VanillaMemories.UnreachableTransportBlockPositions, MemoryState.Registered),
        (VanillaMemories.TransportItemsCooldownTicks, MemoryState.Absent),
        (VanillaMemories.IsPanicking, MemoryState.Absent),
    ],
    60,
    60)
{
    // Vanilla's TransportItemsBetweenContainers remembers targets for 6000 ticks and transfers at frame 60.
    private const int RecallTicks = 6000;
    private const int InteractionTicks = 60;

    private enum Phase { Travelling, Queuing, Interacting }
    private enum Animation { PickupItem = 1, PickupNoItem, PlaceItem, PlaceNoItem }

    private sealed record Chest(
        Vector Position, IBlock State, ContainerBlockEntity Entity, ContainerBlockEntity? Other)
    {
        internal IEnumerable<ContainerBlockEntity> Halves()
        {
            if (Other is not null && State.GetProperty("type") == "left")
                yield return Other;

            yield return Entity;

            if (Other is not null && State.GetProperty("type") == "right")
                yield return Other;
        }

        internal IEnumerable<IItemAccess> Contents() =>
            Halves().Select(half => half.GetItemAccess(null)).OfType<IItemAccess>();
    }

    private Chest? target;
    private Phase phase;
    private Animation? animation;

    internal Vector? TargetPosition => this.target?.Position;

    internal IBlock? TargetState => this.target?.State;

    internal ContainerBlockEntity? TargetEntity => this.target?.Entity;

    internal string Mode => this.phase.ToString().ToUpperInvariant();

    internal string? Interaction => this.animation switch
    {
        Animation.PickupItem => "PICKUP_ITEM",
        Animation.PickupNoItem => "PICKUP_NO_ITEM",
        Animation.PlaceItem => "PLACE_ITEM",
        Animation.PlaceNoItem => "PLACE_NO_ITEM",
        _ => null,
    };

    internal int Frame { get; private set; }

    protected override bool TimesOut => false;

    protected override bool CanStart(in BrainContext context) => context.Mob.LeashHolder is null;

    protected override void Start(in BrainContext context) => context.Mob.NavigationBackend.CanPathBelowSurface = true;

    protected override bool CanContinue(in BrainContext context) => this.CanStart(context)
        && !context.Memories.Has(VanillaMemories.TransportItemsCooldownTicks)
        && !context.Memories.Has(VanillaMemories.IsPanicking);

    protected override void Tick(in BrainContext context)
    {
        var golem = (CopperGolem)context.Mob;
        if (!this.HasUsableTarget(context, golem))
        {
            this.ClearTarget(context);
            this.target = FindChest(context, golem);
            if (this.target is not Chest selected || !Remember(context, selected.Position, unreachable: false))
            {
                this.CoolDown(context);
                return;
            }

            this.ResetInteraction(golem);
            return;
        }

        var chest = this.target!;
        var level = context.Level;
        var busy = chest.Halves().Any(half => level.ChestOpenerCount(half.BlockPosition) > 0);
        if (this.phase == Phase.Queuing && !busy)
        {
            this.phase = Phase.Travelling;
            WalkTo(context, chest.Position);
        }

        if (this.phase == Phase.Travelling)
        {
            // Vanilla's TransportItemsBetweenContainers.onTravelToTarget queues within 3 blocks.
            if (busy && IsInReach(golem, chest, golem.Position, 3))
            {
                this.phase = Phase.Queuing;
                StopInPlace(golem);
            }
            else if (IsInReach(golem, chest, golem.Position, Reach(golem)))
            {
                this.phase = Phase.Interacting;
                this.animation = ChooseAnimation(golem, chest);
            }
            else
            {
                WalkTo(context, chest.Position);
            }
        }

        if (this.phase == Phase.Interacting)
            this.TickInteraction(context, golem, chest);
    }

    private void TickInteraction(in BrainContext context, CopperGolem golem, Chest chest)
    {
        // Vanilla's TransportItemsBetweenContainers.onReachedTarget continues within 2 blocks.
        if (!IsInReach(golem, chest, golem.Position, 2))
        {
            this.ResetInteraction(golem);
            return;
        }

        this.Frame++;
        context.Memories.Set(VanillaMemories.LookTarget, new PositionTarget.Block(chest.Position));
        StopInPlace(golem);
        if (this.Frame == 1)
        {
            foreach (var half in chest.Halves())
            {
                context.Level.OpenChestForGolem(half, golem);
            }

            golem.OpenedChest = chest.Position;
            golem.SetInteractionState((int)this.animation!.Value);
        }
        // Vanilla's CopperGolemAi.onReachedTargetInteraction plays the sound on frame 9.
        else if (this.Frame == 9)
        {
            var suffix = this.animation switch
            {
                Animation.PickupItem => "no_item_get",
                Animation.PickupNoItem => "no_item_no_get",
                Animation.PlaceItem => "item_drop",
                _ => "item_no_drop",
            };
            golem.PlayGolemSound($"minecraft:entity.copper_golem.{suffix}");
        }
        else if (this.Frame == InteractionTicks)
        {
            if (chest.Other is null && golem.OpenedChest == chest.Position)
                context.Level.CloseChestForGolem(chest.Entity, golem);

            golem.OpenedChest = null;
            if (Transfer(golem, chest))
                ClearRecall(context.Memories);

            this.ClearTarget(context);
            this.ResetInteraction(golem);
        }
    }

    private static Animation ChooseAnimation(CopperGolem golem, Chest chest)
    {
        var held = golem.Carried;
        var occupied = false;
        foreach (var inventory in chest.Contents())
        {
            for (var slot = 0; slot < inventory.SlotCount; slot++)
            {
                if (inventory.GetItem(slot) is not ItemStack item)
                    continue;

                if (held.IsAir)
                    return Animation.PickupItem;

                occupied = true;
                if (held.Holder.Id == item.Holder.Id)
                    return Animation.PlaceItem;
            }
        }

        if (held.IsAir)
            return Animation.PickupNoItem;

        return occupied ? Animation.PlaceNoItem : Animation.PlaceItem;
    }

    private static bool Transfer(CopperGolem golem, Chest chest)
    {
        var interaction = ChooseAnimation(golem, chest);
        if (interaction == Animation.PickupItem)
        {
            foreach (var inventory in chest.Contents())
            {
                for (var slot = 0; slot < inventory.SlotCount; slot++)
                {
                    // Vanilla's TransportItemsBetweenContainers.pickupItemFromContainer takes at most 16.
                    if (inventory.Extract(slot, 16) is not ItemStack stack)
                        continue;

                    golem.SetCarried(stack);
                    golem.GuaranteeDrop(EquipmentSlot.MainHand);
                    return true;
                }
            }
        }

        if (interaction != Animation.PlaceItem)
            return false;

        ItemStack? remainder = golem.Carried;
        foreach (var inventory in chest.Contents())
        {
            remainder = inventory.Insert(remainder!);
            if (remainder is null)
                break;
        }

        golem.SetCarried(remainder ?? ItemStack.Air);
        return remainder is null;
    }

    private bool HasUsableTarget(in BrainContext context, CopperGolem golem)
    {
        if (this.target is not Chest chest
            || !IsWanted(chest.State, golem.Carried.IsAir)
            || !ReferenceEquals(context.Level.GetResidentBlockEntity(chest.Position), chest.Entity)
            || BlockMenus.ChestBlockedAt(context.Level, chest.Position))
        {
            return false;
        }

        if (this.phase != Phase.Travelling)
            return true;

        var navigation = golem.NavigationBackend;
        var path = navigation.CurrentPath ?? navigation.ProbePath(chest.Position, 0);
        var feet = golem.Position;
        if (path?.Nodes.LastOrDefault() is VectorD last)
            feet = last.Floor() + new VectorD(0.5, 0, 0.5);

        var reaches = IsInReach(golem, chest, feet, Reach(golem));
        var pathUnavailable = !reaches && path is null;
        var visibleAtReach = reaches && CanSeeChest(golem, chest, feet);
        if (pathUnavailable || visibleAtReach)
            return true;

        if (!Remember(context, chest.Position, unreachable: true))
            this.CoolDown(context);

        return false;
    }

    private static Chest? FindChest(in BrainContext context, CopperGolem golem)
    {
        var origin = (Vector)golem.Position.Floor();
        // Vanilla's CopperGolemAi searches 32 blocks horizontally and 8 vertically, or 1 when riding.
        var horizontal = golem.Vehicle is null ? 32 : 1;
        var vertical = golem.Vehicle is null ? 8 : 1;
        var radius = horizontal / 16 + 1;
        var centerX = origin.X >> 4;
        var centerZ = origin.Z >> 4;
        var bestDistance = (double)float.MaxValue;
        Chest? best = null;
        for (var z = centerZ - radius; z <= centerZ + radius; z++)
        {
            for (var x = centerX - radius; x <= centerX + radius; x++)
            {
                if (context.Level.GetLoadedChunk(x, z) is not { } chunk)
                    continue;

                foreach (var candidate in chunk.GetBlockEntities().OfType<VanillaContainerBlockEntity>())
                {
                    var position = candidate.BlockPosition;
                    var distance = ((VectorD)position + 0.5 - golem.Position).MagnitudeSquared();
                    var outsideSearch = Math.Abs(position.X - origin.X) > horizontal
                        || Math.Abs(position.Z - origin.Z) > horizontal
                        || Math.Abs(position.Y - origin.Y) > vertical;
                    if (distance >= bestDistance || outsideSearch || candidate.LockPredicate is not null
                        || HasVisited(context, position))
                    {
                        continue;
                    }

                    var block = golem.Terrain.GetBlock(position);
                    if (block is null || !IsWanted(block, golem.Carried.IsAir)
                        || BlockMenus.ChestBlocked(context.Level, block, position))
                    {
                        continue;
                    }

                    var other = ConnectedChest(context.Level, block, position);
                    if (other is not null && HasVisited(context, other.BlockPosition))
                        continue;

                    best = new Chest(position, block, candidate, other);
                    bestDistance = distance;
                }
            }
        }

        return best;
    }

    internal static ContainerBlockEntity? ConnectedChest(AbstractLevel level, IBlock block, Vector position)
    {
        var type = block.GetProperty("type");
        if (type is not ("left" or "right"))
            return null;

        var facing = block.GetProperty("facing");
        if (BlockMenus.ConnectedOffset(type, facing) is not Vector offset)
            return null;

        var neighbor = position + offset;
        var other = level.GetLoadedBlock(neighbor);
        var expectedType = type == "left" ? "right" : "left";
        if (other?.RegistryId != block.RegistryId
            || other.GetProperty("facing") != facing
            || other.GetProperty("type") != expectedType)
        {
            return null;
        }

        return level.GetResidentBlockEntity(neighbor) as ContainerBlockEntity;
    }

    private static bool IsWanted(IBlock block, bool emptyHand) => emptyHand
        ? TagsRegistry.Block.CopperChests.Entries.Contains(block.RegistryId)
        : block.RegistryId is BlockIds.Chest or BlockIds.TrappedChest;

    private static bool HasVisited(in BrainContext context, Vector position)
    {
        var global = new GlobalPos { Dimension = context.Level.DimensionName, Pos = position };
        if (context.Memories.TryGet(VanillaMemories.VisitedBlockPositions, out var visited)
            && visited.Contains(global))
        {
            return true;
        }

        return context.Memories.TryGet(VanillaMemories.UnreachableTransportBlockPositions, out var failed)
            && failed.Contains(global);
    }

    private static bool Remember(in BrainContext context, Vector position, bool unreachable)
    {
        // Vanilla's TransportItemsBetweenContainers limits visited positions to 10 and unreachable positions to 50.
        var memories = context.Memories;
        var global = new GlobalPos { Dimension = context.Level.DimensionName, Pos = position };
        memories.TryGet(VanillaMemories.VisitedBlockPositions, out var seen);
        var visited = seen is null ? new HashSet<GlobalPos>() : new HashSet<GlobalPos>(seen);
        if (!unreachable)
        {
            visited.Add(global);
            if (visited.Count > 10)
                return false;
        }
        else
        {
            visited.Remove(global);
            memories.TryGet(VanillaMemories.UnreachableTransportBlockPositions, out var failed);
            var unreachablePositions = failed is null ? new HashSet<GlobalPos>() : new HashSet<GlobalPos>(failed);
            unreachablePositions.Add(global);
            if (unreachablePositions.Count > 50)
                return false;

            memories.Set(VanillaMemories.UnreachableTransportBlockPositions, unreachablePositions, RecallTicks);
        }

        memories.Set(VanillaMemories.VisitedBlockPositions, visited, RecallTicks);
        return true;
    }

    private static void WalkTo(in BrainContext context, Vector position)
    {
        var target = new PositionTarget.Block(position);
        context.Memories.Set(VanillaMemories.LookTarget, target);
        context.Memories.Set(VanillaMemories.WalkTarget, new WalkTarget(target, 1, 0));
    }

    private static void StopInPlace(CopperGolem golem)
    {
        golem.NavigationBackend.Stop();
        golem.MoveControl.ClearInput();
        golem.MoveControl.Speed = 0;
        golem.Motion = new VectorD(0, golem.Motion.Y, 0);
    }

    // Vanilla's TransportItemsBetweenContainers.getInteractionRange doubles reach at the end of a path.
    private static double Reach(CopperGolem golem) =>
        golem.NavigationBackend.CurrentPath is not null && !golem.NavigationBackend.IsNavigating ? 1 : 0.5;

    private static bool IsInReach(CopperGolem golem, Chest chest, VectorD feet, double distance)
    {
        var shapes = BlockCollisionShapes.Get(golem.Level, chest.Position, chest.State);
        if (shapes.Count == 0)
            return false;

        var min = new VectorD(
            shapes.Min(shape => shape.Min.X),
            shapes.Min(shape => shape.Min.Y),
            shapes.Min(shape => shape.Min.Z));
        var max = new VectorD(
            shapes.Max(shape => shape.Max.X),
            shapes.Max(shape => shape.Max.Y),
            shapes.Max(shape => shape.Max.Z));
        var margin = new VectorD(distance, 0.5, distance);
        var position = (VectorD)chest.Position;
        var reach = new BoundingBox(position + min - margin, position + max + margin);
        return MobTerrain.Overlaps(reach, golem.Dimension.CreateBBFromPosition(feet));
    }

    private static bool CanSeeChest(CopperGolem golem, Chest chest, VectorD feet)
    {
        Vector[] directions = [Vector.Up, Vector.Down, new(1, 0, 0), new(-1, 0, 0), new(0, 0, 1), new(0, 0, -1)];
        var center = (VectorD)chest.Position + 0.5;
        var middle = feet + new VectorD(0, golem.Dimension.Height * 0.5, 0);
        return directions.Any(direction =>
            golem.Terrain.RaycastCollisions(middle, center + (VectorD)direction * 0.5)?.Position == chest.Position);
    }

    private void ClearTarget(in BrainContext context)
    {
        this.Frame = 0;
        this.target = null;
        context.Mob.NavigationBackend.Stop();
        context.Memories.Erase(VanillaMemories.WalkTarget);
    }

    private static void ClearRecall(MobMemories memories)
    {
        memories.Erase(VanillaMemories.VisitedBlockPositions);
        memories.Erase(VanillaMemories.UnreachableTransportBlockPositions);
    }

    private void CoolDown(in BrainContext context)
    {
        this.ClearTarget(context);
        ClearRecall(context.Memories);
        // Vanilla's TransportItemsBetweenContainers.enterCooldownAfterNoMatchingTargetFound waits 140 ticks.
        context.Memories.Set(VanillaMemories.TransportItemsCooldownTicks, 140);
        this.Finish(context);
    }

    private void ResetInteraction(CopperGolem golem)
    {
        this.phase = Phase.Travelling;
        this.animation = null;
        this.Frame = 0;
        golem.OpenedChest = null;
        golem.SetInteractionState(0);
    }

    protected override void Finish(in BrainContext context)
    {
        this.ResetInteraction((CopperGolem)context.Mob);
        context.Mob.NavigationBackend.CanPathBelowSurface = false;
    }
}
