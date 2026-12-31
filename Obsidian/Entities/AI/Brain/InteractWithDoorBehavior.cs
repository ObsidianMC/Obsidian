using Obsidian.API.AI;
using Obsidian.API.Blocks;
using Obsidian.WorldData;
using Obsidian.WorldData.Placement;

namespace Obsidian.Entities.AI.Brain;

/// <summary>
/// Vanilla's <c>InteractWithDoor</c>: opens the doors on the mob's path as it reaches them and closes them behind it,
/// unless another mob of its type is on its way through. It works on the doors vanilla lets mobs use, wooden and
/// copper ones.
/// </summary>
/// <remarks>
/// It acts as the path moves on to another node, and again each tick the path stays there. After such a stay it
/// waits up to 20 ticks before it acts on the next node, as vanilla's does.
/// </remarks>
internal sealed class InteractWithDoorBehavior() : BrainBehavior("interact_with_door")
{
    // Vanilla's InteractWithDoor constants.
    private const int CooldownInSameNode = 20;
    private const double MaxClosingDistance = 3;
    private const double MaxHoldingDistance = 2;

    private static readonly (MemoryKey Key, MemoryState State)[] Conditions =
    [
        (VanillaMemories.Path, MemoryState.Present),
        (VanillaMemories.DoorsToClose, MemoryState.Registered),
        (VanillaMemories.Mobs, MemoryState.Registered),
    ];

    private Vector? lastNode;
    private int cooldown;
    private HashSet<GlobalPos>? rememberedDoors;

    public override IEnumerable<MemoryKey> Memories => Conditions.Select(condition => condition.Key);

    public override bool TryStart(in BrainContext context)
    {
        if (!Satisfies(context.Memories, Conditions))
            return false;

        context.Memories.TryGet(VanillaMemories.Path, out var path);
        if (Steps(path!) is not var (previous, next))
            return false;

        if (next == this.lastNode)
            this.cooldown = CooldownInSameNode;
        else if (--this.cooldown > 0)
            return false;

        this.lastNode = next;
        this.IsRunning = true;
        this.UseDoors(context, previous, next);
        return true;
    }

    public override void TickOrStop(in BrainContext context) => this.Stop(context);

    public override void Stop(in BrainContext context) => this.IsRunning = false;

    /// <summary>
    /// Vanilla's <c>closeDoorsThatIHaveOpenedOrPassedThrough</c> for a mob that isn't on a path: closes the doors it
    /// remembers, except those too far or that another mob is coming through, and remembers none of them.
    /// </summary>
    public static void CloseRemembered(in BrainContext context)
    {
        if (!context.Memories.TryGet(VanillaMemories.DoorsToClose, out var stored) || stored.Count == 0)
            return;

        // The memory stays, as an empty set: vanilla takes the doors out of its own set. Setting an empty one would
        // erase it, so the set is emptied after.
        HashSet<GlobalPos> remembered = [.. stored];
        context.Memories.Set(VanillaMemories.DoorsToClose, remembered);
        remembered.Clear();

        foreach (var door in stored)
        {
            CloseBehind(context, door);
        }
    }

    // Opens the doors the mob is between, then closes the ones it left behind.
    private void UseDoors(in BrainContext context, Vector previous, Vector next)
    {
        var level = context.Level;
        context.Memories.TryGet(VanillaMemories.DoorsToClose, out var stored);

        // Copy any remembered doors that this behaviour did not put there. Vanilla edits its own set in place,
        // which leaves the memory present even after it has closed every door.
        HashSet<GlobalPos> remembered = stored switch
        {
            null => [],
            HashSet<GlobalPos> doors when ReferenceEquals(doors, this.rememberedDoors) => doors,
            _ => new(stored)
        };

        // The door it's passing is its to close even if it found it open; the one ahead only if it opens it.
        if (DoorAt(level, previous) is IBlock passing
            && (IsOpen(passing) || TrySetOpen(context, previous, passing, true)))
        {
            remembered.Add(new GlobalPos { Dimension = level.DimensionName, Pos = previous });
        }

        if (DoorAt(level, next) is IBlock ahead
            && !IsOpen(ahead)
            && TrySetOpen(context, next, ahead, true))
        {
            remembered.Add(new GlobalPos { Dimension = level.DimensionName, Pos = next });
        }

        var behind = remembered
            .Where(door => door.Pos != previous && door.Pos != next)
            .ToList();

        // Setting a memory to an empty set erases it, so it's set before the doors left behind leave the set.
        if (!ReferenceEquals(stored, remembered) && remembered.Count > 0)
        {
            context.Memories.Set(VanillaMemories.DoorsToClose, remembered);
            this.rememberedDoors = remembered;
        }

        remembered.ExceptWith(behind);

        foreach (var door in behind)
        {
            CloseBehind(context, door);
        }
    }

    // Closes a door the mob left behind. It leaves one that's too far, no longer an open door, or that another mob is
    // coming through, and doesn't come back to it.
    private static void CloseBehind(in BrainContext context, GlobalPos door)
    {
        var isNear = door.Dimension == context.Level.DimensionName
            && IsWithin(context.Mob, door.Pos, MaxClosingDistance);
        if (!isNear || DoorAt(context.Level, door.Pos) is not IBlock block || !IsOpen(block))
            return;

        if (!IsHeldForAnother(context, door.Pos))
            TrySetOpen(context, door.Pos, block, false);
    }

    // Whether another mob of the same type, seen or not, is near the door with a path through it.
    private static bool IsHeldForAnother(in BrainContext context, Vector door)
    {
        if (!context.Memories.TryGet(VanillaMemories.Mobs, out var nearby))
            return false;

        foreach (var entity in nearby)
        {
            if (entity is not Mob other || other.Type != context.Mob.Type || !IsWithin(other, door, MaxHoldingDistance))
                continue;

            if (other.MemoryStore.TryGet(VanillaMemories.Path, out var path)
                && Steps(path) is var (previous, next)
                && (previous == door || next == door))
            {
                return true;
            }
        }

        return false;
    }

    // The nodes a path is between, or null for one that hasn't started or is done.
    private static (Vector Previous, Vector Next)? Steps(MemoryPath path)
    {
        var index = path.NextNodeIndex;
        return index > 0 && index < path.Nodes.Count
            ? (path.Nodes[index - 1], path.Nodes[index])
            : null;
    }

    private static bool IsWithin(Mob mob, Vector door, double distance) =>
        ((VectorD)door + 0.5 - mob.Position).MagnitudeSquared() < distance * distance;

    private static IBlock? DoorAt(AbstractLevel level, Vector position)
    {
        var block = level.GetLoadedBlock(position);
        var isDoor = block is not null
            && DoorPlacement.IsDoor(block)
            && TagsRegistry.Block.MobInteractableDoors.Entries.Contains(block.RegistryId);
        return isDoor ? block : null;
    }

    private static bool IsOpen(IBlock door) => door.GetProperty("open") == "true";

    // Vanilla's DoorBlock.setOpen: the write, whose shape update moves the other half, then the sound, whose pitch is
    // a draw of the level's random, then the game event. If the door is no longer in the state it was read in, or its
    // chunk isn't loaded, it does none of this and returns false.
    private static bool TrySetOpen(in BrainContext context, Vector position, IBlock door, bool open)
    {
        const BlockUpdateFlags flags = BlockUpdateFlags.Clients | BlockUpdateFlags.Immediate;

        // Read and written under the lock other block changes hold, so that none comes between.
        var level = context.Level;
        lock (level.Fluids.TickLock)
        {
            if (level.GetLoadedBlock(position) is not IBlock current || !current.IsSameState(door))
                return false;

            if (!level.BlockUpdates.SetBlock(position, door.WithProperty("open", open), flags))
                return false;
        }

        float draw;
        var random = level.GrowthRandom;
        lock (random)
            draw = random.NextFloat();

        level.BlockUpdates.PlaySound(position, VanillaPlacement.OpenSound(door, open), 1, draw * 0.1f + 0.9f);
        level.EmitGameEvent(
            open ? MobGameEvent.BlockOpen : MobGameEvent.BlockClose,
            (VectorD)position + 0.5,
            context.Mob);
        return true;
    }
}
