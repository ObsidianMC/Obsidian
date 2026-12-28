using Obsidian.API.Containers;
using Obsidian.API.BlockEntities;
using Obsidian.Entities;
using Obsidian.Entities.AI.Brain;
using Obsidian.WorldData.Features;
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
    private readonly Dictionary<Vector, (int Block, int Count, long RecheckAt)> openContainerLids = [];
    private readonly PriorityQueue<Vector, long> containerLidDeadlines = new();
    private readonly HashSet<Vector> inactiveContainerLids = [];

    // Each trapped chest half's viewer count, as its redstone signal reads it. Only used under the tick lock, where
    // signals are read: the lid bookkeeping above runs on the simulation path outside it.
    private readonly Dictionary<Vector, int> trappedChestViewers = [];

    private long nextInactiveContainerLidCheck = long.MaxValue;
    private readonly HashSet<int> golemChestTickTypes = [];
    private readonly Dictionary<Vector, HashSet<CopperGolem>> golemChestOpeners = [];
    private readonly Dictionary<Vector, bool> golemChestLids = [];
    private int copperChestReconcileQueued;

    internal int ChestOpenerCount(Vector position) => this.openContainerLids.GetValueOrDefault(position).Count;

    internal bool GolemChestLidOpen(Vector position) => this.golemChestLids.GetValueOrDefault(position);

    internal void OpenChestForGolem(ContainerBlockEntity chest, CopperGolem golem)
    {
        var position = chest.BlockPosition;
        if (chest.IsRemoved || this.GetLoadedBlock(position) is not IBlock block)
            return;

        if (!this.golemChestOpeners.TryGetValue(position, out var golems))
            this.golemChestOpeners.Add(position, golems = []);

        if (golems.Add(golem))
            this.UpdateChestOpeners(position, block, golem, this.ViewerCount(position));
    }

    internal void CloseChestForGolem(ContainerBlockEntity chest, CopperGolem golem)
    {
        var position = chest.BlockPosition;
        if (chest.IsRemoved || this.GetLoadedBlock(position) is not IBlock block)
            return;

        if (this.golemChestOpeners.TryGetValue(position, out var golems) && golems.Remove(golem))
            this.UpdateChestOpeners(position, block, golem, this.ViewerCount(position));
    }

    private void UpdateChestOpeners(Vector position, IBlock block, IEntity? actor, int players)
    {
        var golems = this.golemChestOpeners.GetValueOrDefault(position);
        var count = players + (golems?.Count ?? 0);
        var previous = this.ChestOpenerCount(position);
        if ((previous > 0) != (count > 0))
            this.ContainerOpenedOrClosed(position, block, count > 0, actor, vanillaRandom: true);

        if (count > 0)
        {
            this.openContainerLids[position] = (block.RegistryId, count, long.MaxValue);
            if (this.golemChestTickTypes.Add(block.RegistryId))
                this.BlockUpdates.Ticks.Register(block.RegistryId, this.RecheckGolemChest);

            // The scheduler coalesces ticks by position and block type, including across opener changes.
            this.ScheduleBlockTick(position, block, ContainerLidRecheckDelay);
        }
        else
        {
            this.openContainerLids.Remove(position);
            this.golemChestOpeners.Remove(position);
        }

        this.QueueBlockEvent(position, block.RegistryId, 1, count, trigger: () =>
        {
            // Only open lids are kept, so the map doesn't grow with every chest a golem has used.
            if (count > 0)
                this.golemChestLids[position] = true;
            else
                this.golemChestLids.Remove(position);

            return ValueTask.FromResult(true);
        });

        if (block.RegistryId == BlockIds.TrappedChest)
            this.SignalTrappedChestViewers(position, block, count);
    }

    private void RecheckGolemChest(Vector position, IBlock block)
    {
        if (this.golemChestOpeners.TryGetValue(position, out var golems))
        {
            golems.RemoveWhere(golem => !this.HasChestOpen(golem, position, block));
        }

        this.UpdateChestOpeners(position, block, null, this.ViewerCount(position));
    }

    // Whether a recheck still counts the golem: it's here, near the chest, and has this half or the joined one open.
    private bool HasChestOpen(CopperGolem golem, Vector position, IBlock block)
    {
        if (!golem.Alive || golem.IsRemoved || golem.Level != this)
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
        // The menu transition is published on the level's thread, outside the player's window lock.
        Interlocked.Exchange(ref this.copperChestReconcileQueued, 0);
        this.ReconcileContainerLids(copperOnly: true);
        return ValueTask.CompletedTask;
    }

    private static IEnumerable<Vector> ContainerLidPositions(BaseContainer? container)
    {
        if (container is DoubleChestContainer chest)
        {
            foreach (var position in ContainerLidPositions(chest.First).Concat(ContainerLidPositions(chest.Second)))
            {
                yield return position;
            }
        }
        else if (container is Container physical
            && (physical.BlockEntityOwner is not null || physical.Id is "chest" or "ender_chest" or "shulker_box"))
        {
            yield return physical.BlockPosition;
        }
    }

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

            foreach (var position in ContainerLidPositions(window).Distinct())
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

        while (!copperOnly && this.containerLidDeadlines.TryPeek(out var position, out var due) && now >= due)
        {
            this.containerLidDeadlines.Dequeue();
            if (this.openContainerLids.TryGetValue(position, out var opened) && opened.RecheckAt == due)
            {
                changed.Add(position);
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
                this.openContainerLids.Remove(position);
                this.inactiveContainerLids.Add(position);
                this.nextInactiveContainerLidCheck = Math.Min(this.nextInactiveContainerLidCheck,
                    now + ContainerLidRecheckDelay);
                continue;
            }

            this.inactiveContainerLids.Remove(position);
            var block = this.GameEventBlock(position);
            if (block is null || !HasContainerOpeners(block))
            {
                this.openContainerLids.Remove(position);
                this.ForgetTrappedChestViewers(position);
                continue;
            }

            var count = counts.GetValueOrDefault(position);
            var source = count > 0
                ? firstViewers.GetValueOrDefault(position) : closingPlayers.GetValueOrDefault(position);

            if (IsCopperChest(block) || (this.golemChestTickTypes.Contains(block.RegistryId)
                && this.BlockUpdates.Ticks.IsScheduled(position, block.UnlocalizedName)))
            {
                this.UpdateChestOpeners(position, block, source, count);
                continue;
            }

            var previous = this.openContainerLids.GetValueOrDefault(position);
            var wasOpen = previous.Block == block.RegistryId && previous.Count > 0;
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
                this.SignalTrappedChestViewers(position, block, count);
            else
                this.ForgetTrappedChestViewers(position);

            // Vanilla's shulker boxes count their viewers themselves and never recheck them.
            if (count > 0 && shulker)
            {
                this.openContainerLids[position] = (block.RegistryId, count, long.MaxValue);
            }
            else if (count > 0)
            {
                // The first recheck is due five ticks after the container opened, as vanilla schedules it then.
                var openedAt = changedAt.TryGetValue(position, out var at) ? at : now;
                var next = wasOpen && previous.RecheckAt > now
                    ? previous.RecheckAt : (wasOpen ? now : openedAt) + ContainerLidRecheckDelay;
                this.openContainerLids[position] = (block.RegistryId, count, next);
                if (!wasOpen || previous.RecheckAt != next)
                {
                    this.containerLidDeadlines.Enqueue(position, next);
                }
            }
            else
            {
                this.openContainerLids.Remove(position);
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
        IEntity? viewer,
        bool vanillaRandom = false)
    {
        this.PlayContainerLidSound(position, block, opening, vanillaRandom);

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
            return this.trappedChestViewers.GetValueOrDefault(position);
    }

    // Vanilla TrappedChestBlockEntity.signalOpenCount: when a half's viewer count changes, after the lid's block
    // event, the blocks around it and around the block below it, which it strongly powers, hear of it.
    private void SignalTrappedChestViewers(Vector position, IBlock block, int count)
    {
        lock (this.Fluids.TickLock)
        {
            var previous = this.trappedChestViewers.GetValueOrDefault(position);
            if (previous == count)
                return;

            if (count > 0)
                this.trappedChestViewers[position] = count;
            else
                this.trappedChestViewers.Remove(position);

            this.UpdateNeighbors(position, block);
            this.UpdateNeighbors(position + Vector.Down, block);
        }
    }

    // A position that no longer holds a trapped chest gives no viewers' power.
    private void ForgetTrappedChestViewers(Vector position)
    {
        lock (this.Fluids.TickLock)
            this.trappedChestViewers.Remove(position);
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

    private void PlayContainerLidSound(Vector position, IBlock block, bool opening, bool vanillaRandom)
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

        float draw;
        if (vanillaRandom)
        {
            var random = this.GrowthRandom;
            lock (random)
            {
                draw = random.NextFloat();
            }
        }
        else
        {
            draw = Globals.Random.NextSingle();
        }

        this.PacketBroadcaster.BroadcastToLevelInRange(this, center, new Net.Packets.Play.Clientbound.SoundPacket
        {
            SoundLocation = $"minecraft:block.{sound}.{action}",
            SoundPosition = new SoundPosition(center.X, center.Y, center.Z),
            Category = SoundCategory.Blocks,
            Volume = 0.5f,
            Pitch = draw * 0.1f + 0.9f,
            Seed = vanillaRandom ? this.NextSoundSeed() : Globals.Random.NextInt64()
        });
    }
}
