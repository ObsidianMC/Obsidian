using Obsidian.API.World.Generator.RandomSources;
using Obsidian.ChunkData;
using Obsidian.Entities;
using Obsidian.Registries;
using System.Threading;

namespace Obsidian.WorldData;

public abstract partial class AbstractLevel
{
    // Vanilla's ServerLevel.randValue, which picks the blocks random ticks reach.
    private int randomTickValue = Random.Shared.Next();

    /// <summary>
    /// The random plants grow with on the level's tick, from random ticks and bone meal, like vanilla's level random.
    /// Tests set their own.
    /// </summary>
    internal IRandomSource GrowthRandom { get; set; } = new LegacyRandomSource(Random.Shared.NextInt64());

    /// <summary>
    /// Supplies the random a projectile or drop uses for its own draws. A drop asks at construction, while an arrow
    /// can ask as late as its first hit. Replays can supply the capture's seed.
    /// </summary>
    internal Func<Entity, IRandomSource> CreateEntityRandom { get; set; } =
        _ => new LegacyRandomSource(Random.Shared.NextInt64());

    /// <summary>
    /// Where plants find and place the features they grow into (see <see cref="WorldData.GrowthFeatures"/>). Tests
    /// set their own.
    /// </summary>
    internal GrowthFeatures GrowthFeatures { get; set; } = GrowthFeatures.Registered;

    /// <summary>
    /// The clock the level reads the server's local date from, as vanilla's <c>SpecialDates</c> reads it (Halloween
    /// pumpkins on mobs). Tests give it a fixed date.
    /// </summary>
    internal TimeProvider TimeProvider { get; set; } = TimeProvider.System;

    /// <summary>
    /// Where random ticks and the precipitation pass pick their next block from (vanilla's <c>randValue</c>), which
    /// moves on once for each block they pick. Tests set it to replay vanilla's picks.
    /// </summary>
    internal int RandomTickValue
    {
        get => this.randomTickValue;
        set => this.randomTickValue = value;
    }

    /// <summary>
    /// Random-ticks the chunks that tick, like vanilla's <c>ServerLevel.tickChunk</c>: the precipitation pass's
    /// chances (see <see cref="TickPrecipitation"/>), then the game rule's number of blocks in each section that holds
    /// a block or fluid that random-ticks, of which the plants that grow on random ticks grow (see
    /// <see cref="Growth"/>), plugin blocks that random-tick run their hook and lava draws its fire's chances.
    /// </summary>
    /// <remarks>
    /// Each chunk ticks under the level's <see cref="Fluids.LevelFluids.TickLock"/>, which players' block writes take
    /// too, so that a plant grows from the block it read and a tree into the space it checked.
    /// </remarks>
    internal void TickRandomBlocks()
    {
        var speed = LevelData.GetIntegerRule("random_tick_speed", 3);
        if (speed <= 0)
            return;

        var players = this.SimulatingPlayerPositions();
        var chunks = this.RandomTickingChunks(players);

        // The lock players' block writes take is taken for a batch of chunks rather than each one: taking it tens of
        // thousands of times a tick cost more than the ticks, while a batch holds it only briefly.
        const int BatchSize = 64;
        for (var start = 0; start < chunks.Count; start += BatchSize)
        {
            lock (this.Fluids.TickLock)
            {
                for (var index = start; index < Math.Min(start + BatchSize, chunks.Count); index++)
                    this.TickChunkBlocks(chunks[index], speed, players);
            }
        }
    }

    /// <summary>
    /// Uses bone meal on the block at <paramref name="position"/>, like vanilla's <c>BoneMealItem.useOn</c>, from the
    /// <paramref name="player"/>'s inventory <paramref name="slot"/> (or from nowhere, without a player).
    /// </summary>
    /// <remarks>
    /// The bone meal is used on the level's next tick, with the block there then, so that uses queued together each
    /// see the block the one before left. If it still takes bone meal, it grows when its chance comes up, players see
    /// the bone meal's particles and hear its sound, and the player's bone meal is used up unless they're in creative
    /// mode. If not, or the player no longer holds bone meal in the slot, nothing happens and nothing is used up.
    /// </remarks>
    /// <returns>Whether the block takes bone meal now, so that the use goes ahead.</returns>
    internal bool UseBoneMeal(Vector position, IPlayer? player = null, int slot = 0)
    {
        if (GameEventBlock(position) is not IBlock block || !Growth.IsValidBonemealTarget(this, position, block))
            return false;

        EnqueueEntityAction(() => this.ApplyBoneMealAsync(position, player, slot));
        return true;
    }

    // Vanilla's BoneMealItem.growCrop: a block that takes bone meal uses it up, whether it grows or not.
    private async ValueTask ApplyBoneMealAsync(Vector position, IPlayer? player, int slot)
    {
        if (player is not null && player.Inventory.GetItem(slot) is not { Count: > 0, Holder.Id: ItemIds.BoneMeal })
            return;

        if (!this.TryGrowWithBoneMeal(position))
            return;

        BroadcastLevelEvent(Growth.BoneMealEvent, position, Growth.BoneMealParticles);

        if (player is null || player.GameMode == GameMode.Creative)
            return;

        player.Inventory.RemoveItem(slot, 1);
        await player.SendInventorySlotAsync(slot);
    }

    /// <summary>
    /// Vanilla's <c>BoneMealItem.growCrop</c> done now, for a caller in the level's tick such as a villager: grows the
    /// block at <paramref name="position"/> if it takes bone meal. The caller uses the bone meal up and shows it.
    /// </summary>
    /// <remarks>It runs under the lock players' block writes take, like random ticks.</remarks>
    /// <returns>Whether the block took the bone meal, which it may without growing.</returns>
    internal bool TryGrowWithBoneMeal(Vector position)
    {
        lock (this.Fluids.TickLock)
        {
            if (GameEventBlock(position) is not IBlock block
                || !Growth.IsValidBonemealTarget(this, position, block, this.GrowthRandom))
            {
                return false;
            }

            Growth.ApplyBonemeal(this, position, block, this.GrowthRandom);
            return true;
        }
    }

    // Vanilla's tickChunk for blocks: first the precipitation pass, then each section that holds something that
    // random-ticks gets the speed's blocks, from the position sequence, and both the block and the fluid of the state
    // read there tick. Sections without one draw no position, as in vanilla, which keeps the sequence vanilla's.
    private void TickChunkBlocks(Chunk chunk, int speed, List<VectorD> players)
    {
        // Vanilla's tickChunk draws nextInt(48) from the level random once per random tick of speed, before any
        // section, and runs the precipitation pass when it comes up 0. It has to match, draw for draw, because the
        // random ticks after it share the random and the position sequence.
        for (var draw = 0; draw < speed; draw++)
        {
            if (this.GrowthRandom.NextInt(48) == 0)
                this.TickPrecipitation(chunk);
        }

        var sections = chunk.Sections;
        for (var index = 0; index < sections.Length; index++)
        {
            if (sections[index] is not ChunkSection { IsRandomlyTicking: true } section)
                continue;

            for (var tick = 0; tick < speed; tick++)
            {
                var (x, y, z) = this.NextRandomTickOffset();

                // Vanilla only ticks a state whose isRandomlyTicking holds (a grown crop or non-decaying leaves
                // don't), and most picks land on stone, air or water, so the state is checked before its block and
                // behaviours are looked up. Plugin states always pass (see BlockPhysics.IsRandomlyTicking).
                var stateId = section.GetStateId(x, y, z);
                if (!BlockPhysics.IsRandomlyTicking(stateId))
                    continue;

                var block = section.GetBlock(x, y, z);
                var position = new Vector(chunk.X * 16 + x, chunk.MinY + index * 16 + y, chunk.Z * 16 + z);

                if (Growth.VanillaRandomTick(block) is IRandomTickBehavior vanilla)
                    vanilla.RandomTick(this, position, block, this.GrowthRandom);
                else if (Growth.IsRandomlyTicking(block))
                    Growth.RandomTick(this, position, block, this.GrowthRandom);

                this.BlockUpdates.RandomTick(position, block);

                if (block.GetFluid() is FluidKind.Lava or FluidKind.FlowingLava)
                    this.RandomTickLava(position, players);
            }
        }
    }

    // The positions of the players chunks tick around, read once a tick: those that aren't spectators, as for
    // IsMobTicking.
    internal bool CanSpreadFireAround(Vector position) => this.CanSpreadFireAround(position, this.SimulatingPlayerPositions());

    private List<VectorD> SimulatingPlayerPositions()
    {
        var positions = new List<VectorD>();
        foreach (var (_, player) in this.Players)
        {
            if (player.GameMode != GameMode.Spectator)
                positions.Add(player.Position);
        }

        return positions;
    }

    // Simulated chunks, from players or tickets, whose eight neighbours are complete too, so growth never reaches
    // a chunk that isn't there. Tickets use the same random-tick path as players.
    private List<Chunk> RandomTickingChunks(List<VectorD> players)
    {
        var distance = (int)Configuration.SimulationDistance;
        var seen = new HashSet<long>();
        var chunks = new List<Chunk>();

        // In the tick, the simulation area has the squares around the players already. Each chunk is looked up once:
        // checking the neighbours of each looked most of them up eight more times.
        if (Volatile.Read(ref this.simulationCurrent))
        {
            // Read before any chunk is looked up, and again after: a chunk is only remembered as complete when
            // nothing left the loaded chunks in between (see randomTickVerified).
            var epoch = this.ReadNeighbourEpoch();
            var loaded = this.randomTickLoaded;
            loaded.Clear();
            var candidates = new List<(long Key, Chunk Chunk)>();
            foreach (var key in this.simulation.Chunks)
            {
                if (this.IsLoaded(key, loaded) is Chunk chunk)
                    candidates.Add((key, chunk));
            }

            foreach (var key in Volatile.Read(ref this.ticketChunks).Ticking)
            {
                NumericsHelper.LongToInts(key, out var x, out var z);
                if (!this.simulation.Contains(x, z) && this.IsLoaded(key, loaded) is Chunk chunk)
                    candidates.Add((key, chunk));
            }

            var verified = this.randomTickVerified;
            verified.Clear();
            foreach (var (key, chunk) in candidates)
            {
                if (chunk.NeighboursLoadedEpoch == epoch)
                {
                    chunks.Add(chunk);
                    continue;
                }

                if (!this.HasLoadedNeighbours(key, loaded))
                    continue;

                chunks.Add(chunk);
                if (AreTracked(key, loaded))
                    verified.Add(chunk);
            }

            if (this.ReadNeighbourEpoch() == epoch)
            {
                foreach (var chunk in verified)
                    chunk.NeighboursLoadedEpoch = epoch;
            }

            verified.Clear();

            // So it doesn't keep chunks unloaded meanwhile.
            loaded.Clear();
            return chunks;
        }

        foreach (var player in players)
        {
            var (centerX, centerZ) = Region.ChunkOf(player);
            for (var x = centerX - distance; x <= centerX + distance; x++)
            {
                for (var z = centerZ - distance; z <= centerZ + distance; z++)
                {
                    if (!seen.Add(NumericsHelper.IntsToLong(x, z)))
                        continue;

                    if (GetLoadedChunk(x, z) is Chunk chunk && this.HasLoadedNeighbours(x, z))
                        chunks.Add(chunk);
                }
            }
        }

        foreach (var key in Volatile.Read(ref this.ticketChunks).Ticking)
        {
            if (!seen.Add(key))
                continue;

            NumericsHelper.LongToInts(key, out var x, out var z);
            if (this.GetLoadedChunk(x, z) is Chunk chunk && this.HasLoadedNeighbours(x, z))
                chunks.Add(chunk);
        }

        return chunks;
    }

    // The loaded chunks a tick's random ticks looked up, and null for those that aren't (see RandomTickingChunks).
    private readonly Dictionary<long, IChunk?> randomTickLoaded = [];

    private IChunk? IsLoaded(long key, Dictionary<long, IChunk?> loaded)
    {
        if (!loaded.TryGetValue(key, out var chunk))
        {
            NumericsHelper.LongToInts(key, out var x, out var z);
            loaded[key] = chunk = this.GetLoadedChunk(x, z);
        }

        return chunk;
    }

    // The chunks this tick found complete, to remember as such once the neighbour epoch is known not to have moved
    // while they were checked. Chunks leave the loaded set only in unloading passes (every 30 seconds), as regions
    // close and when a chunk loses its completion, which move the epoch on, while loading only adds neighbours. So a
    // chunk remembered at the current epoch still has its eight neighbours, and its lookups are skipped.
    private readonly List<Chunk> randomTickVerified = [];

    // Whether the chunk and its neighbours, looked up already, are Obsidian's own chunks, whose losing completion moves
    // the neighbour epoch on (see Chunk.CompletionLosses). A plugin's own IChunk may stop being complete without it,
    // so a neighbourhood holding one is checked again each tick.
    private static bool AreTracked(long key, Dictionary<long, IChunk?> loaded)
    {
        NumericsHelper.LongToInts(key, out var chunkX, out var chunkZ);
        for (var x = chunkX - 1; x <= chunkX + 1; x++)
        {
            for (var z = chunkZ - 1; z <= chunkZ + 1; z++)
            {
                if (loaded.GetValueOrDefault(NumericsHelper.IntsToLong(x, z)) is not Chunk)
                    return false;
            }
        }

        return true;
    }

    private bool HasLoadedNeighbours(long key, Dictionary<long, IChunk?> loaded)
    {
        NumericsHelper.LongToInts(key, out var chunkX, out var chunkZ);
        for (var x = chunkX - 1; x <= chunkX + 1; x++)
        {
            for (var z = chunkZ - 1; z <= chunkZ + 1; z++)
            {
                if (this.IsLoaded(NumericsHelper.IntsToLong(x, z), loaded) is null)
                    return false;
            }
        }

        return true;
    }

    private bool HasLoadedNeighbours(int chunkX, int chunkZ)
    {
        for (var x = chunkX - 1; x <= chunkX + 1; x++)
        {
            for (var z = chunkZ - 1; z <= chunkZ + 1; z++)
            {
                if (GetLoadedChunk(x, z) is null)
                    return false;
            }
        }

        return true;
    }

    // Vanilla's LavaFluid.randomTick: within the fire spread radius of a player, lava sets fire to an air block next to
    // a block that lava ignites (BlockStateBase.ignitedByLava), either by climbing up to three blocks or on the
    // lava's own level. The draws are vanilla's, in its order.
    private void RandomTickLava(Vector position, List<VectorD> players)
    {
        if (!this.CanSpreadFireAround(position, players))
            return;

        var random = this.GrowthRandom;
        var climbs = random.NextInt(3);
        if (climbs > 0)
        {
            var at = position;
            for (var climb = 0; climb < climbs; climb++)
            {
                var dx = random.NextInt(3) - 1;
                var dz = random.NextInt(3) - 1;
                at += new Vector(dx, 1, dz);

                // Vanilla stops at a chunk that isn't loaded, and at a block in the way.
                if (GameEventBlock(at) is not IBlock block)
                    return;

                if (block.IsAir)
                {
                    if (this.LavaIgnitesAnyNeighbour(at))
                    {
                        this.SetLavaFire(at);
                        return;
                    }
                }
                else if (block.BlocksMotion())
                {
                    return;
                }
            }

            return;
        }

        for (var spot = 0; spot < 3; spot++)
        {
            var dx = random.NextInt(3) - 1;
            var dz = random.NextInt(3) - 1;
            var ground = position + new Vector(dx, 0, dz);

            if (GameEventBlock(ground) is not IBlock groundBlock)
                return;

            // Vanilla sets fire on the air above a block that lava ignites.
            var above = ground + Vector.Up;
            if (GameEventBlock(above) is { IsAir: true } && BlocksRegistry.GetIgnitedByLava(groundBlock.RegistryId))
                this.SetLavaFire(above);
        }
    }

    // Vanilla's LavaFluid.b over the six directions around a position.
    private bool LavaIgnitesAnyNeighbour(Vector position)
    {
        Vector[] offsets = [Vector.Up, Vector.Down, new(1, 0, 0), new(-1, 0, 0), new(0, 0, 1), new(0, 0, -1)];
        foreach (var offset in offsets)
        {
            if (GameEventBlock(position + offset) is IBlock neighbour && BlocksRegistry.GetIgnitedByLava(neighbour.RegistryId))
                return true;
        }

        return false;
    }

    // Vanilla's setBlockAndUpdate with BaseFireBlock.getState; the fire's placement schedules its first tick.
    private void SetLavaFire(Vector position) =>
        this.BlockUpdates.SetBlock(position, FireBlockBehavior.StateFor(this.BlockUpdates, position));

    // Vanilla's canSpreadFireAround: the game rule's radius around a player that isn't a spectator, or everywhere.
    private bool CanSpreadFireAround(Vector position, List<VectorD> players)
    {
        var radius = LevelData.GetIntegerRule("fire_spread_radius_around_player", 128);
        if (radius == -1)
            return true;

        foreach (var player in players)
        {
            if ((player - (VectorD)position).Magnitude < radius)
                return true;
        }

        return false;
    }
}
