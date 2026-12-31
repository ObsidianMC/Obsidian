using Obsidian.WorldData.BlockNotifications;
using Obsidian.API.Blocks;
using Obsidian.API.Inventory;
using Obsidian.Entities;
using Obsidian.Plugins;
using Obsidian.WorldData.Fluids;
using Microsoft.Extensions.Logging;

namespace Obsidian.WorldData;

public abstract partial class AbstractLevel
{
    // Protected by the block tick lock. Repeated shape updates must not enqueue duplicate drops.
    private readonly HashSet<Vector> pendingDestruction = [];

    // Set only while CollectDestructions runs, under the block tick lock.
    private List<Func<ValueTask>>? collectedDestructions;

    /// <summary>Observes a completed environmental destruction, before its drops are spawned.</summary>
    internal Action<Vector, IBlock, bool>? BlockDestroyed { get; set; }

    /// <inheritdoc/>
    public bool DestroyBlock(Vector position, bool dropItems, IEntity? breaker = null) =>
        this.QueueBlockDestruction(
            position, dropItems, breaker, replacement: null, playEffect: true, removePartner: true);

    /// <summary>
    /// Vanilla's <c>Level.destroyBlock</c> with drops, done now rather than queued as <see cref="DestroyBlock"/>
    /// does: for a caller in the level's tick whose break vanilla makes in that same moment, like a projectile
    /// breaking a chorus flower. An unloaded or air block, or one already being destroyed, is left alone.
    /// </summary>
    /// <param name="position">The block to destroy.</param>
    /// <param name="breaker">The entity the <c>block_destroy</c> game event and the loot credit, if any.</param>
    /// <param name="expected">The only state to destroy, for a caller that chose it earlier; null for any.</param>
    internal async ValueTask DestroyBlockInTickAsync(Vector position, IEntity? breaker, IBlock? expected = null)
    {
        IBlock block;
        IBlockEntity? entity;
        lock (this.Fluids.TickLock)
        {
            if (((IBlockChangeWorld)this).GetLoadedBlock(position) is not IBlock loaded || loaded.IsAir)
                return;

            if (expected is not null && !loaded.IsSameState(expected))
                return;

            if (!this.pendingDestruction.Add(position))
                return;

            block = loaded;
            entity = this.GetResidentBlockEntity(position);
        }

        try
        {
            await this.DestroyCapturedBlockAsync(position, block, entity, dropItems: true, breaker,
                replacement: null, playEffect: true, removePartner: true, stillUnsupported: null);
        }
        catch (Exception exception)
        {
            BlockDestructionFailed(this.Logger, exception, block.UnlocalizedName, position);
        }
        finally
        {
            lock (this.Fluids.TickLock)
                this.pendingDestruction.Remove(position);
        }
    }

    /// <summary>
    /// Runs a block change and returns the destructions it causes, such as of a crop that lost its soil, rather than
    /// queueing them: for a caller in the level's tick that needs them done before it goes on, as vanilla does them
    /// within the change. The caller runs each, outside the block tick lock.
    /// </summary>
    internal List<Func<ValueTask>> CollectDestructions(Action change)
    {
        lock (this.Fluids.TickLock)
        {
            var outer = this.collectedDestructions;
            var collected = new List<Func<ValueTask>>();
            this.collectedDestructions = collected;
            try
            {
                change();
            }
            finally
            {
                this.collectedDestructions = outer;
            }

            return collected;
        }
    }

    // Environmental removal evaluates the selected state's loot. Its partner reacts through shape updates,
    // rather than redirecting an upper half's empty loot table to the lower half as a player's break does.
    // Support loss supplies a current-state survival check; explicit destroys and washout keep exact-state guards.
    internal bool QueueBlockDestruction(
        Vector position,
        bool dropItems,
        IEntity? breaker,
        IBlock? replacement,
        bool playEffect,
        bool removePartner = false,
        Func<IBlock, bool>? stillUnsupported = null)
    {
        lock (this.Fluids.TickLock)
        {
            var block = this.BlockUpdates.GetBlock(position);
            if (block.IsAir || !this.pendingDestruction.Add(position))
                return false;

            var entity = this.GetResidentBlockEntity(position);
            if (this.collectedDestructions is { } collected)
                collected.Add(DestroyAsync);
            else
                this.EnqueueEntityAction(DestroyAsync);

            return true;

            async ValueTask DestroyAsync()
            {
                try
                {
                    await this.DestroyCapturedBlockAsync(
                        position,
                        block,
                        entity,
                        dropItems,
                        breaker,
                        replacement,
                        playEffect,
                        removePartner,
                        stillUnsupported);
                }
                catch (Exception exception)
                {
                    BlockDestructionFailed(this.Logger, exception, block.UnlocalizedName, position);
                }
                finally
                {
                    lock (this.Fluids.TickLock)
                        this.pendingDestruction.Remove(position);
                }
            }
        }
    }

    /// <inheritdoc/>
    public bool SpawnItem(VectorD position, ItemStack stack)
    {
        ArgumentNullException.ThrowIfNull(stack);
        if (stack.IsAir || stack.Count <= 0)
            return false;

        if (!double.IsFinite(position.X) || !double.IsFinite(position.Y) || !double.IsFinite(position.Z))
            throw new ArgumentOutOfRangeException(nameof(position));

        lock (this.Fluids.TickLock)
        {
            var power = Globals.Random.NextSingle() * 0.1f;
            var direction = Globals.Random.NextSingle() * 6.2f;
            var motion = new VectorD(-Math.Sin(direction) * power, 0.2f, Math.Cos(direction) * power);
            return this.SpawnItem(position, stack, motion);
        }
    }

    /// <summary>
    /// Drops <paramref name="stack"/> at <paramref name="position"/> moving as given, under the tick lock.
    /// </summary>
    internal bool DropItemAt(VectorD position, ItemStack stack, VectorD motion)
    {
        lock (this.Fluids.TickLock)
        {
            return this.SpawnItem(position, stack, motion);
        }
    }

    // Both direct drops and block resources use a detached stack and explicit host ownership.
    private bool SpawnItem(VectorD position, ItemStack stack, VectorD motion) => this.TrySpawnEntity(new ItemEntity
    {
        EntityId = Server.GetNextEntityId(),
        Level = this,
        Position = position,
        Item = new ItemStack(stack, stack.Count),
        Motion = motion
    }, hostOwned: true);

    internal void PopBlockResource(Vector position, ItemStack stack)
    {
        ItemEntity item;
        bool added;
        lock (this.Fluids.TickLock)
        {
            // Vanilla's Block.popResource: three draws from the level's random place the item (Mth.nextDouble between
            // -0.25 and 0.25, added to the centre as vanilla adds it). Its turn and motion come from its own random.
            var random = this.GrowthRandom;
            var x = position.X + 0.5 + (random.NextDouble() * 0.5 + -0.25);
            var y = position.Y + 0.5 + (random.NextDouble() * 0.5 + -0.25) - ItemEntityWidth / 2;
            var z = position.Z + 0.5 + (random.NextDouble() * 0.5 + -0.25);
            var detached = new ItemStack(stack, stack.Count);
            item = ItemEntity.CreateDropAt(this, new VectorD(x, y, z), detached);

            // Unloading takes a region out under this lock, so the item can't join one that is already gone.
            added = this.TryAddEntity(item, hostOwned: true);
        }

        // Outside the lock: who sees the item is read from each player, whose type may be a plugin's.
        if (added)
            item.BroadcastDrop();
    }

    // Only called by the serial tick queue: no inherited async context may bypass the simulation gate.
    private async ValueTask DestroyCapturedBlockAsync(
        Vector position,
        IBlock block,
        IBlockEntity? expectedEntity,
        bool dropItems,
        IEntity? breaker,
        IBlock? replacement,
        bool playEffect,
        bool removePartner,
        Func<IBlock, bool>? stillUnsupported)
    {
        if (await this.GetBlockAsync(position) is not IBlock current
            || !ReferenceEquals(this.GetResidentBlockEntity(position), expectedEntity))
        {
            return;
        }

        if (!current.IsSameState(block))
        {
            // Scheduled ticks precede this queue. A state change (such as relighting) must not rescue the same
            // unsupported block, but a replacement or a block whose support was restored cancels the removal.
            lock (this.Fluids.TickLock)
            {
                if (current.RegistryId != block.RegistryId || stillUnsupported?.Invoke(current) != true)
                    return;
            }

            block = current;
            replacement = FluidState.Of(current).CreateLegacyBlock();
        }

        // A queued source can unload meanwhile. Never read its plugin implementation after that generation closes.
        if (breaker is not null && !PluginEntities.HasLoadedType(breaker))
            breaker = null;

        var parts = removePartner
            ? await TwoPartBlockBreak.PrepareAsync(this, position, block)
            : new TwoPartBlockBreak(position, block);
        await using var captured = dropItems
            ? await BlockEntityComponents.CaptureAsync(this, parts.DropPosition, null, onLevelTick: true)
            : BlockEntityComponents.None;
        if (!captured.CanBreak)
            return;

        // Vanilla Level.destroyBlock sends 2001 (sound and particles), except for fire, and a straw bed's own 2014
        // (its spawnDestroyParticles), before it rolls the loot. Water washout and dropResources/removeBlock callers
        // deliberately omit it; sending a separate sound would play it twice.
        if (playEffect)
        {
            if (block.Is(BlockIds.StrawBed))
                this.BroadcastLevelEvent(StrawBedBreakEvent, position, block.GetHashCode());
            else if (block.BlockClass() is not ("FireBlock" or "SoulFireBlock"))
                this.BroadcastLevelEvent(2001, position, block.GetHashCode());
        }

        // It evaluates an empty tool, bypasses harvesting checks, and keeps the fluid.
        var drops = dropItems && this.LevelData.GetBooleanRule("block_drops", true)
            ? await BlockLoot.GetDropsAsync(this, parts.DropPosition, parts.DropState, null,
                breaker: breaker, checkTool: false, blockEntityComponents: captured.Components,
                dynamicDrops: captured.DynamicDrops)
            : [];
        replacement ??= FluidState.Of(block).CreateLegacyBlock();
        if (!await this.TrySetBlockAsync(position, replacement, BlockUpdateFlags.All,
            state => state.GetHashCode() == block.GetHashCode()
                && ReferenceEquals(this.GetResidentBlockEntity(position), expectedEntity)
                && (captured.Source is null
                    || ReferenceEquals(this.GetResidentBlockEntity(parts.DropPosition), captured.Source))))
        {
            return;
        }

        this.BlockDestroyed?.Invoke(position, block, dropItems);

        await parts.RemovePartnerAsync(this);

        foreach (var stack in drops)
            this.PopBlockResource(parts.DropPosition, stack);

        // The game event comes last, after the drops.
        if (playEffect)
            this.EmitGameEvent(MobGameEvent.BlockDestroy, (VectorD)position + 0.5, breaker, affectedBlock: block);
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Could not destroy {Block} at {Position}")]
    private static partial void BlockDestructionFailed(
        ILogger logger, Exception exception, string block, Vector position);
}
