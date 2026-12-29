using Obsidian.API.Containers;
using Obsidian.API.BlockEntities;
using Obsidian.Entities;
using Obsidian.Entities.AI.Brain;
using Obsidian.WorldData.Features;
using System.Runtime.CompilerServices;
using System.Threading;

namespace Obsidian.WorldData;

public abstract partial class AbstractLevel
{
    // Vanilla ContainerOpenersCounter schedules an opener recheck every five ticks while a container is open.
    internal const int ContainerLidRecheckDelay = 5;

    // A window opening or closing at a container, and the game time it happened at: vanilla schedules a container's
    // first opener recheck from the moment it opens.
    private readonly record struct ContainerLidChange(IPlayer? ClosingPlayer, long ChangedAt);

    private readonly ConcurrentDictionary<Vector, ContainerLidChange> changedContainerLids = [];

    // What vanilla's ContainerOpenersCounter and lid controller keep on each container's block entity. Keyed to the
    // block entity too, so that it goes with it: a new container at the position starts closed, and nothing here
    // keeps a removed or unloaded one, or the golems that had it open.
    private sealed class ContainerOpeners
    {
        /// <summary>The block last counted for: a copper chest's changes as it ages or is waxed.</summary>
        public int Block { get; set; }

        public int Count { get; set; }

        /// <summary>When the lid bookkeeping counts again, unless a scheduled block tick does.</summary>
        public long RecheckAt { get; set; } = long.MaxValue;

        /// <summary>Whether the last block event dispatched left the lid open.</summary>
        public bool LidOpen { get; set; }

        /// <summary>
        /// A trapped chest half's viewers, as its redstone signal reads them. Only used under the tick lock, where
        /// signals are read: the lid bookkeeping runs on the simulation path outside it.
        /// </summary>
        public int SignalledViewers { get; set; }

        public HashSet<CopperGolem> Golems { get; } = [];
    }

    private readonly ConditionalWeakTable<BlockEntity, ContainerOpeners> containerOpeners = [];
    private readonly PriorityQueue<(Vector Position, ContainerOpeners Openers), long>
        containerLidDeadlines = new();

    private readonly HashSet<Vector> inactiveContainerLids = [];

    private long nextInactiveContainerLidCheck = long.MaxValue;

    // The blocks whose scheduled ticks run RecheckGolemChest. Only used under the tick lock.
    private readonly HashSet<int> golemChestTickTypes = [];
    private int copperChestReconcileQueued;

    internal int ChestOpenerCount(Vector position) => this.OpenersAt(position)?.Count ?? 0;

    internal bool GolemChestLidOpen(Vector position) => this.OpenersAt(position)?.LidOpen == true;

    private BlockEntity? ResidentContainer(Vector position) =>
        this.GetResidentBlockEntity(position) is BlockEntity { IsRemoved: false } resident ? resident : null;

    private ContainerOpeners? OpenersAt(Vector position) =>
        this.ResidentContainer(position) is BlockEntity resident
            && this.containerOpeners.TryGetValue(resident, out var openers)
                ? openers
                : null;

    private ContainerOpeners OpenersOf(BlockEntity container) =>
        this.containerOpeners.GetValue(container, static _ => new());

    internal void OpenChestForGolem(ContainerBlockEntity chest, CopperGolem golem)
    {
        var position = chest.BlockPosition;
        if (!ReferenceEquals(this.ResidentContainer(position), chest)
            || this.GetLoadedBlock(position) is not IBlock block)
        {
            return;
        }

        if (this.OpenersOf(chest).Golems.Add(golem))
            this.UpdateChestOpeners(chest, block, golem, this.ViewerCount(position));
    }

    internal void CloseChestForGolem(ContainerBlockEntity chest, CopperGolem golem)
    {
        var position = chest.BlockPosition;
        if (!ReferenceEquals(this.ResidentContainer(position), chest)
            || this.GetLoadedBlock(position) is not IBlock block)
        {
            return;
        }

        if (this.OpenersOf(chest).Golems.Remove(golem))
            this.UpdateChestOpeners(chest, block, golem, this.ViewerCount(position));
    }

    private void UpdateChestOpeners(BlockEntity chest, IBlock block, IEntity? actor, int players)
    {
        var position = chest.BlockPosition;
        var openers = this.OpenersOf(chest);
        var count = players + openers.Golems.Count;
        if ((openers.Count > 0) != (count > 0))
            this.ContainerOpenedOrClosed(position, block, count > 0, actor);

        lock (this.Fluids.TickLock)
        {
            openers.Count = count;
            openers.RecheckAt = long.MaxValue;

            // Another thread may have waxed the chest since: the recheck is for the block that's there now.
            var current = this.GetLoadedBlock(position) ?? block;
            openers.Block = current.RegistryId;
            if (count > 0 && !chest.IsRemoved)
                this.ScheduleChestRecheck(position, current);
        }

        var queuedFor = new WeakReference<BlockEntity>(chest);
        this.QueueBlockEvent(position, block.RegistryId, 1, count,
            trigger: () => ValueTask.FromResult(this.MoveChestLid(position, queuedFor, count)));

        if (block.RegistryId == BlockIds.TrappedChest)
            this.SignalTrappedChestViewers(position, openers, block, count);
    }

    // The block event's server side for a chest a golem can use: its lid opens or closes. An update queued for a chest
    // that's gone doesn't move a new one's lid, unless it's also the new one's: equal pending events are queued once.
    private bool MoveChestLid(Vector position, WeakReference<BlockEntity> queuedFor, int count)
    {
        if (this.OpenersAt(position) is not ContainerOpeners openers)
            return false;

        var sameChest = queuedFor.TryGetTarget(out var chest)
            && ReferenceEquals(chest, this.ResidentContainer(position));
        if (!sameChest && openers.Count != count)
            return false;

        openers.LidOpen = count > 0;
        return true;
    }

    // Vanilla's ContainerOpenersCounter.scheduleRecheck. The scheduler coalesces ticks by position and block, including
    // across opener changes. Called under the tick lock.
    private void ScheduleChestRecheck(Vector position, IBlock block)
    {
        if (this.golemChestTickTypes.Add(block.RegistryId))
            this.BlockUpdates.Ticks.Register(block.RegistryId, this.RecheckGolemChest);

        this.ScheduleBlockTick(position, block, ContainerLidRecheckDelay);
    }

    /// <summary>
    /// Keeps an open chest's recheck going when its block changes and its block entity stays, as when a copper chest is
    /// waxed: the pending tick is for the old block, and is dropped when due. Called under the tick lock.
    /// </summary>
    private void RearmChestRecheck(BlockEntity kept, IBlock block)
    {
        if (!this.containerOpeners.TryGetValue(kept, out var openers)
            || openers.Count == 0
            || openers.Block == block.RegistryId)
        {
            return;
        }

        if (!IsCopperChest(block) && block.RegistryId is not (BlockIds.Chest or BlockIds.TrappedChest))
            return;

        openers.Block = block.RegistryId;
        this.ScheduleChestRecheck(kept.BlockPosition, block);
    }

    private bool HasPendingGolemRecheck(Vector position, IBlock block)
    {
        lock (this.Fluids.TickLock)
        {
            return this.golemChestTickTypes.Contains(block.RegistryId)
                && this.BlockUpdates.Ticks.IsScheduled(position, block.UnlocalizedName);
        }
    }

    private void RecheckGolemChest(Vector position, IBlock block)
    {
        if (this.ResidentContainer(position) is not BlockEntity chest)
            return;

        this.OpenersOf(chest).Golems.RemoveWhere(golem => !this.HasChestOpen(golem, position, block));
        this.UpdateChestOpeners(chest, block, null, this.ViewerCount(position));
    }

    // Whether a recheck still counts the golem: it's here, near the chest, and has this half or the joined one open.
    private bool HasChestOpen(CopperGolem golem, Vector position, IBlock block)
    {
        if (!golem.Alive || golem.IsRemoved || golem.Level != this)
            return false;

        // A golem unloaded with its chunk keeps its Level and isn't removed: it only leaves the level's entities.
        if (!ReferenceEquals(golem.Grid, this.EntityGrid))
            return false;

        if (golem.OpenedChest is not Vector opened)
            return false;

        if (opened != position)
        {
            var connected = CopperTransportBehavior.ConnectedChest(this, block, position);
            if (connected?.BlockPosition != opened)
                return false;
        }

        var center = (VectorD)position + 0.5;
        return (golem.Position - center).MagnitudeSquared() <= 49;
    }

    internal long ContainerLidViewerScans { get; private set; }

    internal bool IsContainerWindowValid(BaseContainer container)
    {
        if (container is not Container { Id: "ender_chest" } ender)
            return true;

        BlockEntity? owner;
        if (container.WindowBlockEntity is { } binding)
        {
            if (!binding.TryGetTarget(out owner))
                return false;
        }
        else
        {
            owner = this.GetResidentBlockEntity(ender.BlockPosition) as BlockEntity;
            if (owner?.Id != "minecraft:ender_chest")
                return false;

            container.WindowBlockEntity = new(owner);
        }

        return !owner.IsRemoved && ReferenceEquals(owner, this.GetResidentBlockEntity(ender.BlockPosition));
    }

    internal void ContainerWindowChanged(BaseContainer? container, IPlayer? closingPlayer = null)
    {
        var now = this.LevelData?.GameTime ?? 0;
        foreach (var position in ContainerLidPositions(container))
        {
            if (closingPlayer is null)
                this.changedContainerLids.TryAdd(position, new(null, now));
            else
                this.changedContainerLids[position] = new(closingPlayer, now);
        }

        var mightBeCopper = container is DoubleChestContainer
            || (container?.BlockEntityOwner?.TryGetTarget(out var owner) == true && owner.Id == "minecraft:chest");
        if (mightBeCopper && Interlocked.Exchange(ref this.copperChestReconcileQueued, 1) == 0)
            this.EnqueueEntityAction(this.ReconcileCopperChestLidsAsync);
    }

    private ValueTask ReconcileCopperChestLidsAsync()
    {
        this.PublishCopperChestTransitions();
        return ValueTask.CompletedTask;
    }

    // The menu transitions queued so far are published on the level's thread, outside the player's window lock.
    private void PublishCopperChestTransitions()
    {
        if (Interlocked.Exchange(ref this.copperChestReconcileQueued, 0) != 0)
            this.ReconcileContainerLids(copperOnly: true);
    }

    private static IEnumerable<Vector> ContainerLidPositions(BaseContainer? container) =>
        PhysicalContainers(container).Select(physical => physical.BlockPosition);

    // The containers a window shows that stand at a position, a double chest's halves one by one.
    private static IEnumerable<Container> PhysicalContainers(BaseContainer? container)
    {
        if (container is DoubleChestContainer chest)
        {
            foreach (var half in PhysicalContainers(chest.First).Concat(PhysicalContainers(chest.Second)))
            {
                yield return half;
            }
        }
        else if (container is Container physical
            && (physical.BlockEntityOwner is not null || physical.Id is "chest" or "ender_chest" or "shulker_box"))
        {
            yield return physical;
        }
    }

    // Vanilla's ChestBlockEntity.isOwnContainer: a viewer counts for the very container their window shows, not for a
    // new one at its position. An ender chest's window shows the player's own inventory, so its position decides.
    private bool ShowsResidentContainer(Container physical) =>
        physical.Id == "ender_chest"
        || (this.ResidentContainer(physical.BlockPosition) is ContainerBlockEntity resident
            && ReferenceEquals(resident.Inventory, physical));

    // The windows that players who count as viewers have open in this level.
    private IEnumerable<(IPlayer Viewer, BaseContainer Window)> OpenWindows()
    {
        foreach (var (_, viewer) in this.Players)
        {
            if (!viewer.Alive || viewer is PlayerBase { Connected: false }
                || viewer.GameMode == GameMode.Spectator || viewer.Level != this)
                continue;

            var window = viewer is PlayerBase player
                ? player.ContainerWindow : (viewer.OpenedContainer, this);
            if (window.Item2 == this && window.Item1 is not null)
                yield return (viewer, window.Item1);
        }
    }

    private bool IsWindowGone(BaseContainer window) => window.ShowsRetired || !this.IsContainerWindowValid(window);

    // Closes the windows whose container is gone. Only the simulation path's reconciliation does it: a scheduled
    // recheck holds the tick lock, and a container still being removed closes its own windows, with their close event.
    private void CloseGoneContainerWindows()
    {
        foreach (var (viewer, window) in this.OpenWindows())
        {
            if (viewer is PlayerBase player && this.IsWindowGone(window))
                player.CloseInvalidContainerWindow(window);
        }
    }

    // Who views each container position. It only reads: a recheck can ask while other containers are being removed.
    private IEnumerable<(Vector Position, IPlayer Viewer)> ViewedContainerPositions()
    {
        this.ContainerLidViewerScans++;
        foreach (var (viewer, window) in this.OpenWindows())
        {
            if (this.IsWindowGone(window))
                continue;

            var shown = PhysicalContainers(window).Where(this.ShowsResidentContainer);
            foreach (var position in shown.Select(physical => physical.BlockPosition).Distinct())
            {
                if (!this.inactiveContainerLids.Contains(position))
                {
                    yield return (position, viewer);
                }
            }
        }
    }

    // Runs on the simulation path immediately before the block-event drain. Connections only mark dirty positions;
    // they never compute or enqueue counts, so an older connection cannot publish a stale count after a newer one.
    private void ReconcileContainerLids() => this.ReconcileContainerLids(copperOnly: false);

    private void ReconcileContainerLids(bool copperOnly)
    {
        var now = this.LevelData.GameTime;
        var checkInactive = !copperOnly && this.inactiveContainerLids.Count > 0
            && now >= this.nextInactiveContainerLidCheck;
        if (this.changedContainerLids.IsEmpty && !checkInactive
            && (!this.containerLidDeadlines.TryPeek(out _, out var deadline) || now < deadline))
        {
            return;
        }

        var changed = new HashSet<Vector>();
        var closingPlayers = new Dictionary<Vector, IPlayer?>();
        var changedAt = new Dictionary<Vector, long>();
        foreach (var (position, _) in this.changedContainerLids)
        {
            if (copperOnly && !IsCopperChest(this.GameEventBlock(position)))
                continue;

            if (this.changedContainerLids.TryRemove(position, out var change))
            {
                changed.Add(position);
                closingPlayers[position] = change.ClosingPlayer;
                changedAt[position] = change.ChangedAt;
            }
        }

        if (checkInactive)
        {
            foreach (var position in this.inactiveContainerLids.ToArray())
            {
                if (this.IsBlockTicking(position))
                {
                    this.inactiveContainerLids.Remove(position);
                    changed.Add(position);
                }
            }

            this.nextInactiveContainerLidCheck = now + ContainerLidRecheckDelay;
        }

        // A container removed meanwhile still gets its last recheck, which closes an ender chest's windows. One in a
        // chunk that stopped ticking waits for the chunk instead.
        while (!copperOnly && this.containerLidDeadlines.TryPeek(out var opened, out var due) && now >= due)
        {
            this.containerLidDeadlines.Dequeue();
            if (opened.Openers.RecheckAt == due && !this.inactiveContainerLids.Contains(opened.Position))
            {
                changed.Add(opened.Position);
            }
        }

        if (changed.Count == 0)
            return;

        foreach (var position in changed)
        {
            this.inactiveContainerLids.Remove(position);
        }

        if (!copperOnly)
            this.CloseGoneContainerWindows();

        var counts = new Dictionary<Vector, int>();
        var firstViewers = new Dictionary<Vector, IPlayer>();
        foreach (var (position, viewer) in this.ViewedContainerPositions())
        {
            counts[position] = counts.GetValueOrDefault(position) + 1;
            firstViewers.TryAdd(position, viewer);
        }

        // A double chest's compound container visits the right half first, as its slot order does.
        foreach (var position in changed.OrderBy(position =>
            this.GameEventBlock(position)?.GetProperty("type") == "right" ? 0 : 1))
        {
            if (!this.IsBlockTicking(position))
            {
                if (this.OpenersAt(position) is ContainerOpeners inactive)
                {
                    lock (this.Fluids.TickLock)
                    {
                        inactive.Count = 0;
                        inactive.RecheckAt = long.MaxValue;
                    }
                }

                this.inactiveContainerLids.Add(position);
                this.nextInactiveContainerLidCheck = Math.Min(this.nextInactiveContainerLidCheck,
                    now + ContainerLidRecheckDelay);
                continue;
            }

            this.inactiveContainerLids.Remove(position);
            var block = this.GameEventBlock(position);
            if (block is null || !HasContainerOpeners(block)
                || this.ResidentContainer(position) is not BlockEntity container)
            {
                continue;
            }

            var count = counts.GetValueOrDefault(position);
            var source = count > 0
                ? firstViewers.GetValueOrDefault(position) : closingPlayers.GetValueOrDefault(position);

            if (IsCopperChest(block) || this.HasPendingGolemRecheck(position, block))
            {
                this.UpdateChestOpeners(container, block, source, count);
                continue;
            }

            var openers = this.OpenersOf(container);
            var previousRecheck = openers.RecheckAt;
            var wasOpen = openers.Block == block.RegistryId && openers.Count > 0;
            if (wasOpen != (count > 0))
            {
                this.ContainerOpenedOrClosed(position, block, count > 0, source);
            }

            var shulker = IsShulkerBox(block);
            if (block.RegistryId != BlockIds.Barrel)
            {
                // A later lifecycle change can coalesce a pending count key. Read the payload at dispatch too,
                // so an older queued request can never close a lid that has acquired a new viewer meanwhile.
                // A shulker box's lid moves on the server too, from the count the event carries.
                this.QueueBlockEvent(position, block.RegistryId, 1, count,
                    trigger: shulker ? () => this.MoveShulkerLid(position) : null,
                    parameterAtDispatch: () => this.ViewerCount(position));
            }

            if (block.RegistryId == BlockIds.TrappedChest)
                this.SignalTrappedChestViewers(position, openers, block, count);

            // RearmChestRecheck reads both under the tick lock, from another thread's block change.
            lock (this.Fluids.TickLock)
            {
                openers.Block = block.RegistryId;
                openers.Count = count;
            }

            // Vanilla's shulker boxes count their viewers themselves and never recheck them.
            if (count == 0 || shulker)
            {
                openers.RecheckAt = long.MaxValue;
                continue;
            }

            // The first recheck is due five ticks after the container opened, as vanilla schedules it then.
            var openedAt = changedAt.TryGetValue(position, out var at) ? at : now;
            var next = wasOpen && previousRecheck > now
                ? previousRecheck : (wasOpen ? now : openedAt) + ContainerLidRecheckDelay;
            openers.RecheckAt = next;
            if (!wasOpen || previousRecheck != next)
            {
                this.containerLidDeadlines.Enqueue((position, openers), next);
            }
        }
    }

    // Vanilla's ContainerOpenersCounter onOpen and onClose with their game events: the lid's sound, a barrel's open
    // state, and container_open from the first viewer or container_close from the final closing player. A periodic
    // recheck has no acting player and emits its close without a source.
    private void ContainerOpenedOrClosed(
        Vector position,
        IBlock block,
        bool opening,
        IEntity? viewer)
    {
        this.PlayContainerLidSound(position, block, opening);

        if (block.RegistryId == BlockIds.Barrel)
        {
            lock (this.Fluids.TickLock)
                this.BlockUpdates.SetBlock(position, block.WithProperty("open", opening));
        }

        var center = (VectorD)position + new VectorD(0.5, 0.5, 0.5);
        if (opening)
        {
            this.EmitGameEvent(MobGameEvent.ContainerOpen, center, viewer);
            return;
        }

        this.EmitGameEvent(MobGameEvent.ContainerClose, center, viewer);
    }

    private int ViewerCount(Vector position) =>
        this.ViewedContainerPositions().Count(viewed => viewed.Position == position);

    // The block event's server side for a shulker box: its lid starts opening or closing.
    private ValueTask<bool> MoveShulkerLid(Vector position)
    {
        if (this.GetResidentBlockEntity(position) is ShulkerBoxBlockEntity box)
            box.ViewersChanged(this.ViewerCount(position));

        return ValueTask.FromResult(true);
    }

    private static bool IsShulkerBox(IBlock block) =>
        TagsRegistry.Block.ShulkerBoxes.Entries.Contains(block.RegistryId);

    /// <summary>
    /// How many viewers the trapped chest half at <paramref name="position"/> has, as its redstone signal reads it.
    /// </summary>
    internal int TrappedChestViewers(Vector position)
    {
        lock (this.Fluids.TickLock)
            return this.OpenersAt(position)?.SignalledViewers ?? 0;
    }

    // Vanilla TrappedChestBlockEntity.signalOpenCount: when a half's viewer count changes, after the lid's block
    // event, the blocks around it and around the block below it, which it strongly powers, hear of it.
    private void SignalTrappedChestViewers(Vector position, ContainerOpeners openers, IBlock block, int count)
    {
        lock (this.Fluids.TickLock)
        {
            if (openers.SignalledViewers == count)
                return;

            openers.SignalledViewers = count;
            this.UpdateNeighbors(position, block);
            this.UpdateNeighbors(position + Vector.Down, block);
        }
    }

    private static bool HasContainerOpeners(IBlock block) =>
        block.RegistryId is BlockIds.Chest or BlockIds.TrappedChest or BlockIds.EnderChest or BlockIds.Barrel
        || IsCopperChest(block) || IsShulkerBox(block);

    private static bool IsCopperChest(IBlock? block) =>
        block is not null && TagsRegistry.Block.CopperChests.Entries.Contains(block.RegistryId);

    // Vanilla's CopperChestBlock sounds: weathered and oxidized chests have their own.
    private static string CopperChestSound(IBlock block)
    {
        var name = block.UnlocalizedName;
        if (name.Contains("oxidized", StringComparison.Ordinal))
            return "copper_chest_oxidized";

        if (name.Contains("weathered", StringComparison.Ordinal))
            return "copper_chest_weathered";

        return "copper_chest";
    }

    private void PlayContainerLidSound(Vector position, IBlock block, bool opening)
    {
        // Vanilla plays one sound for a double chest, from the right half at the joined lid's center.
        if (block.GetProperty("type") == "left")
            return;

        var sound = block.RegistryId switch
        {
            BlockIds.Chest or BlockIds.TrappedChest => "chest",
            BlockIds.EnderChest => "ender_chest",
            BlockIds.Barrel => "barrel",
            _ when TagsRegistry.Block.CopperChests.Entries.Contains(block.RegistryId) => CopperChestSound(block),
            _ when TagsRegistry.Block.ShulkerBoxes.Entries.Contains(block.RegistryId) => "shulker_box",
            _ => null
        };
        if (sound is null)
            return;

        var action = opening ? "open" : "close";
        var center = (VectorD)position + 0.5;
        if (block.GetProperty("type") == "right")
        {
            var facing = WorldData.Features.FeatureHelpers.ParseFace(block.GetProperty("facing"));
            center += (VectorD)facing.CounterClockWise().ToVector() * 0.5;
        }
        else if (block.RegistryId == BlockIds.Barrel)
        {
            // Vanilla plays a barrel's sound at the middle of its lid.
            var facing = WorldData.Features.FeatureHelpers.ParseFace(block.GetProperty("facing"));
            center += (VectorD)facing.ToVector() * 0.5;
        }

        // Vanilla draws the pitch from the level's random and the seed from its sounds' own.
        float draw;
        var random = this.GrowthRandom;
        lock (random)
            draw = random.NextFloat();

        this.PacketBroadcaster.BroadcastToLevelInRange(this, center, new Net.Packets.Play.Clientbound.SoundPacket
        {
            SoundLocation = $"minecraft:block.{sound}.{action}",
            SoundPosition = new SoundPosition(center.X, center.Y, center.Z),
            Category = SoundCategory.Blocks,
            Volume = 0.5f,
            Pitch = draw * 0.1f + 0.9f,
            Seed = this.NextSoundSeed()
        });
    }
}
