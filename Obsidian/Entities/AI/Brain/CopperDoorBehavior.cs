using Obsidian.API.AI;
using Obsidian.API.Blocks;
using Obsidian.WorldData;

namespace Obsidian.Entities.AI.Brain;

internal sealed class CopperDoorBehavior() : BrainBehavior("interact_with_door")
{
    private Vector? lastNode;
    private int delay;

    public override IEnumerable<MemoryKey> Memories => [VanillaMemories.Path, VanillaMemories.DoorsToClose];

    public override bool TryStart(in BrainContext context)
    {
        var nav = context.Mob.NavigationBackend;
        var index = nav.NextNodeIndex;
        if (!context.Memories.Has(VanillaMemories.Path) || !nav.IsNavigating || index == 0
            || nav.CurrentPath is not MobPath path || index >= path.Nodes.Count)
        {
            return false;
        }

        var next = (Vector)path.Nodes[index].Floor();
        if (next == this.lastNode)
            this.delay = 20;
        else if (--this.delay > 0)
            return false;

        this.lastNode = next;
        var previous = (Vector)path.Nodes[index - 1].Floor();
        var tick = context;
        context.Mob.Brain!.Defer(() => UpdateDoorsAsync(tick, previous, next));
        return true;
    }

    private static async ValueTask UpdateDoorsAsync(BrainContext context, Vector previous, Vector next)
    {
        context.Memories.TryGet(VanillaMemories.DoorsToClose, out var existing);
        var opened = existing is null ? new HashSet<GlobalPos>() : new HashSet<GlobalPos>(existing);
        await TryOpen(previous, rememberOpen: true);
        await TryOpen(next, rememberOpen: false);

        foreach (var door in opened.ToArray())
        {
            if (door.Pos == previous || door.Pos == next)
                continue;

            opened.Remove(door);
            if (door.Dimension != context.Level.DimensionName
                || ((VectorD)door.Pos + 0.5 - context.Mob.Position).MagnitudeSquared() >= 9
                || DoorAt(door.Pos) is not { } block || block.GetProperty("open") != "true")
            {
                continue;
            }

            await context.Level.SetBlockAsync(door.Pos, block.WithProperty("open", false), true);
        }

        context.Memories.Set(VanillaMemories.DoorsToClose, opened);

        IBlock? DoorAt(Vector position)
        {
            var block = context.Level.GetLoadedBlock(position);
            return block is not null && TagsRegistry.Block.WoodenDoors.Entries.Contains(block.RegistryId) ? block : null;
        }

        async ValueTask TryOpen(Vector position, bool rememberOpen)
        {
            if (DoorAt(position) is not IBlock block)
                return;

            if (block.GetProperty("open") != "true")
                await context.Level.SetBlockAsync(position, block.WithProperty("open", true), true);
            else if (!rememberOpen)
                return;

            opened.Add(new GlobalPos { Dimension = context.Level.DimensionName, Pos = position });
        }
    }

    public override void TickOrStop(in BrainContext context) { }

    public override void Stop(in BrainContext context) { }
}
