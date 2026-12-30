using Microsoft.Extensions.Logging;
using Obsidian.API.Blocks;
using Obsidian.Entities;
using Obsidian.Entities.AI;
using Obsidian.Plugins;
using Obsidian.WorldData.BlockNotifications;
using Obsidian.WorldData.Features;
using Obsidian.WorldData.Fluids;
using Obsidian.WorldData.Redstone;
using System.Collections.Concurrent;
using System.Threading;

namespace Obsidian.WorldData;

public abstract partial class AbstractLevel
{
    private readonly ConcurrentDictionary<Vector, byte> navigationChanges = new();
    private int navigationDrainQueued;

    /// <summary>
    /// Whether navigation counts every chunk as one that's loaded but doesn't tick blocks, instead of asking
    /// <see cref="IsBlockTicking"/>. A replay sets it for a capture whose chunks vanilla only had fully loaded. The
    /// level's other block work doesn't read it.
    /// </summary>
    internal bool NavigationChunksOnlyLoaded { get; set; }

    /// <summary>
    /// The level's block ticks, and how plugin blocks, redstone components and falling blocks react to block updates.
    /// </summary>
    internal LevelBlockUpdates BlockUpdates => this.Fluids.Blocks;

    /// <inheritdoc/>
    public void ScheduleBlockTick(
        Vector location,
        IBlock block,
        int delay,
        TickPriority priority = TickPriority.Normal) =>
        this.BlockUpdates.ScheduleTick(location, block, delay, priority);

    /// <summary>
    /// The flags of a block change with or without block updates: <see cref="BlockUpdateFlags.All"/>, or none of the
    /// side effects (no neighbour or shape updates, and the new block isn't told it was placed).
    /// </summary>
    internal static BlockUpdateFlags UpdateFlags(bool doBlockUpdate) => doBlockUpdate
        ? BlockUpdateFlags.All
        : BlockUpdateFlags.KnownShape | BlockUpdateFlags.SkipOnPlace;

    /// <summary>
    /// Runs the side effects of a block <see cref="TrySetBlockUntrackedAsync"/> stored in place of
    /// <paramref name="old"/>, as <paramref name="flags"/> ask, like vanilla's <c>setBlock</c>: players see it, then
    /// the old block's removal, the new block's placement and its neighbours' updates run, and portals check their
    /// frames (see <see cref="FluidLevel.OnBlockChanged"/>).
    /// </summary>
    /// <remarks>
    /// Runs under the tick lock the block was stored under, so that the updates of block changes don't interleave: a
    /// change made meanwhile on another thread waits for them, and its updates follow these.
    /// </remarks>
    internal void AfterBlockSet(Vector position, IBlock old, IBlock block, BlockUpdateFlags flags)
    {
        if (this.ActiveBlockUse is BlockUseEffects effects)
        {
            effects.After(() => this.AfterBlockSet(position, old, block, flags));
            return;
        }

        this.Fluids.OnBlockChanged(position, old, block, flags);
        this.NotifyBlockChange(position, old, block, flags);
    }

    private void QueueNavigationChange(Vector position, IBlock old, IBlock block)
    {
        // Vanilla queries both states after replacement, when a removed entity's shape is no longer available.
        var before = BlockCollisionShapes.Get(this, position, old);
        var after = BlockCollisionShapes.Get(this, position, block);
        this.QueueNavigationChange(position, before, after);
    }

    /// <summary>
    /// Compares published collision snapshots and queues navigation without searching or calling plugins. Like
    /// vanilla, it tells no mob of a change in a chunk that doesn't tick blocks as the block changes.
    /// </summary>
    internal void QueueNavigationChange(
        Vector position,
        IReadOnlyList<BoundingBox> before,
        IReadOnlyList<BoundingBox> after)
    {
        if (SameCollision(before, after))
            return;

        if (this.NavigationChunksOnlyLoaded || !this.IsBlockTicking(position))
            return;

        navigationChanges.TryAdd(position, 0);
        if (Interlocked.Exchange(ref navigationDrainQueued, 1) == 0)
            this.EnqueueEntityAction(this.UpdateNavigations);
    }

    private ValueTask UpdateNavigations()
    {
        // Entity actions run outside the fluid/block locks. Searching can call a plugin's path body or terrain.
        Interlocked.Exchange(ref navigationDrainQueued, 0);
        if (navigationChanges.IsEmpty)
            return default;

        var changes = navigationChanges.Keys.ToArray();
        foreach (var position in changes)
            navigationChanges.TryRemove(position, out _);

        if (changes.Length == 0)
            return default;

        foreach (var mob in this.SnapshotEntities().OfType<PathfinderMob>())
        {
            if (mob.Level != this || mob.Navigator is not Navigator navigation)
                continue;
            try
            {
                if (changes.Any(navigation.ShouldRecomputePath))
                    navigation.RecomputePath();
            }
            catch (Exception exception)
            {
                Log.NavigationRecomputeFailed(this.Logger, exception, mob.EntityId);
            }
        }
        return default;
    }

    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Error, Message = "Navigation recomputation failed for mob {MobId}")]
        public static partial void NavigationRecomputeFailed(ILogger logger, Exception exception, int mobId);
    }

    private static bool SameCollision(IReadOnlyList<BoundingBox> before, IReadOnlyList<BoundingBox> after)
    {
        if (ReferenceEquals(before, after))
            return true;

        if (before.Count == after.Count)
        {
            var equal = true;
            for (var index = 0; index < before.Count; index++)
            {
                var left = before[index];
                var right = after[index];
                if (left.Min != right.Min || left.Max != right.Max)
                {
                    equal = false;
                    break;
                }
            }
            if (equal)
                return true;
        }

        // Compare occupied volume rather than box order or decomposition, as ServerLevel.sendBlockUpdated does.
        var boxes = before.Concat(after).ToArray();
        var xs = boxes.SelectMany(box => new[] { box.Min.X, box.Max.X }).Distinct().Order().ToArray();
        var ys = boxes.SelectMany(box => new[] { box.Min.Y, box.Max.Y }).Distinct().Order().ToArray();
        var zs = boxes.SelectMany(box => new[] { box.Min.Z, box.Max.Z }).Distinct().Order().ToArray();
        for (var x = 1; x < xs.Length; x++)
        {
            for (var y = 1; y < ys.Length; y++)
            {
                for (var z = 1; z < zs.Length; z++)
                {
                    var sample = new VectorD((xs[x - 1] + xs[x]) / 2,
                        (ys[y - 1] + ys[y]) / 2, (zs[z - 1] + zs[z]) / 2);
                    if (before.Any(box => Contains(box, sample)) != after.Any(box => Contains(box, sample)))
                        return false;
                }
            }
        }
        return true;
    }

    private static bool Contains(BoundingBox box, VectorD point) =>
        point.X > box.Min.X && point.X < box.Max.X && point.Y > box.Min.Y && point.Y < box.Max.Y
        && point.Z > box.Min.Z && point.Z < box.Max.Z;

    /// <summary>
    /// Queues the block notification pipeline's work for a committed change, as <paramref name="flags"/> ask, and drains it now:
    /// the redstone engine's placement reactions, and with <see cref="BlockUpdateFlags.Neighbors"/> its neighbor reactions.
    /// Call under the tick lock, after the fluid level ran the change's own updates.
    /// </summary>
    /// <remarks>
    /// The change's shape updates aren't queued: the fluid level's vanilla-ordered updater runs them, with vanilla's
    /// flags on what they write (<see cref="FluidLevel.OnBlockChanged"/>, or <see cref="FluidLevel"/>'s own writes). For
    /// a change at the top of a chain they've run when this is called; for a write nested in the chain they're queued
    /// in the updater, and run in vanilla's order after the step that wrote it. Asking the shape rules here as well
    /// converted blocks ahead of that order, stored them with every flag, and scheduled ticks vanilla doesn't.
    /// </remarks>
    internal void NotifyBlockChange(Vector position, IBlock old, IBlock block, BlockUpdateFlags flags)
    {
        if (this.ActiveBlockUse is BlockUseEffects effects)
        {
            effects.After(() => this.NotifyBlockChange(position, old, block, flags));
            return;
        }

        // Quiet changes count too, so this comes before anything the flags can skip.
        this.Pois.ChangeBlock(position, old, block);

        if ((flags & BlockUpdateFlags.Clients) != 0 && old.GetHashCode() != block.GetHashCode())
            this.QueueNavigationChange(position, old, block);

        var neighbors = (flags & BlockUpdateFlags.Neighbors) != 0;
        var shapes = (flags & BlockUpdateFlags.KnownShape) == 0;
        if (old.GetHashCode() == block.GetHashCode() || (!neighbors && !shapes))
            return;

        this.BlockNotifications.Enqueue(new BlockChange(position, old, block), flags, shapes: false);

        // The redstone engine's reactions for the change, drained now: its writes go to loaded chunks only, so they
        // complete synchronously under the tick lock. A drain already running picks this work up.
        this.BlockNotifications.DrainAsync().GetAwaiter().GetResult();
    }

    /// <summary>
    /// Vanilla <c>updateNeighborsAt</c> for the redstone components around <paramref name="position"/>, and for those one block
    /// further out: their power, connections or analog output changed without a change of the block's state. Drained now,
    /// under the tick lock, as <see cref="NotifyBlockChange"/> does.
    /// </summary>
    internal void NotifyNeighborReactionsAround(Vector position)
    {
        this.BlockNotifications.EnqueueNeighbors(position);
        foreach (var face in Obsidian.WorldData.Redstone.RedstoneEngine.Directions)
            this.BlockNotifications.EnqueueNeighbors(position.Offset(face));

        this.BlockNotifications.DrainAsync().GetAwaiter().GetResult();
    }
}
