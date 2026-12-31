using Obsidian.API.World.Generator.RandomSources;
using Obsidian.Entities;
using Obsidian.Entities.AI;
using Obsidian.Entities.AI.Brain;
using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.WorldData.Features;
using Obsidian.WorldData.Redstone;
using Obsidian.WorldData.TrialSpawners;

namespace Obsidian.WorldData;

internal enum MobGameEvent
{
    Step, Land, Bounce, Swim, ProjectileShoot, ProjectileLand, BlockPlace, BlockDestroy, BlockChange,
    EntityDamage, EntityDie, EntityInteract, NoteBlockPlay, JukeboxPlay, JukeboxStop, SculkSensorClick,
    BlockActivate, BlockDeactivate, BlockOpen, BlockClose, ContainerOpen, ContainerClose, Eat, FluidPickup,
    FluidPlace, PrimeFuse, EntityPlace, ItemInteractFinish, ItemInteractStart, Shear, Equip, Unequip, Explode,
    LightningStrike, Splash, Shriek, EntityAction, EntityDismount
}

internal static class MobGameEvents
{
    /// <summary>The game event's identifier in vanilla's <c>minecraft:game_event</c> registry.</summary>
    internal static string Identifier(this MobGameEvent kind) => kind switch
    {
        MobGameEvent.ProjectileShoot => "minecraft:projectile_shoot",
        MobGameEvent.ProjectileLand => "minecraft:projectile_land",
        MobGameEvent.NoteBlockPlay => "minecraft:note_block_play",
        MobGameEvent.JukeboxStop => "minecraft:jukebox_stop_play",
        MobGameEvent.SculkSensorClick => "minecraft:sculk_sensor_tendrils_clicking",
        MobGameEvent.Land => "minecraft:hit_ground",
        _ => "minecraft:" + kind.ToString().ToSnakeCase()
    };

    /// <summary>
    /// The vibration frequency of the game event with an identifier, or 0 for one without a frequency or a kind here.
    /// </summary>
    internal static int FrequencyOf(string identifier)
    {
        foreach (var kind in Enum.GetValues<MobGameEvent>())
        {
            if (kind.Identifier() == identifier)
                return AbstractLevel.GameEventFrequency(kind);
        }

        return 0;
    }
}

internal readonly record struct MobVibration(
    MobGameEvent Kind,
    VectorD Position,
    IEntity? Source,
    IEntity? Owner,
    IBlock? AffectedBlock);

public abstract partial class AbstractLevel
{
    // Each event with the game time it was emitted at, which times its arrival at sculk.
    private readonly ConcurrentQueue<(MobVibration Vibration, long EmittedAt)> mobGameEvents = new();
    private readonly Dictionary<Vector, PendingMobVibration> blockVibrations = [];
    private readonly Dictionary<Vector, int> activeSculk = [];
    private readonly Dictionary<Guid, WardenWarning> wardenWarnings = [];
    private long gameEventTick;

    internal ValueTask EmitMovementGameEventsAsync(Entity entity, VectorD oldPosition, MovementFlags oldFlags)
    {
        // Vanilla measures no movement for a passenger or a flying player (Entity.move, Player.getMovementEmission), so
        // neither brings the next event closer.
        var flying = entity is PlayerBase player && player.Abilities.HasFlag(PlayerAbility.Flying);
        if (flying || entity.Vehicle is not null)
            return default;

        var grounded = entity.MovementFlags.HasFlag(MovementFlags.OnGround);

        var delta = entity.Position - oldPosition;
        var distance = Math.Sqrt(delta.X * delta.X + delta.Z * delta.Z);
        if (distance > 8 || entity is Warden or Allay)
            return default;

        // Vanilla's Entity.applyMovementEmissionAndPlaySound: 0.6 of each horizontal move adds up, in the air too. Once
        // the sum passes the next whole number, about every 1.67 blocks walked, an event goes out as soon as the entity
        // is on the ground or in water. Sculk hears every one, so the spacing has to be vanilla's. The sum here is of
        // each update's whole horizontal move, where vanilla adds every collided move and counts height while climbing.
        // An update that moved nothing sideways adds nothing, but can still be the landing a waiting event goes out on.
        if (distance > 0.00001)
            entity.GameEventStepDistance += (float)(distance * 0.6f);

        // Water's surface is below its block's top, so a mob falling into the block isn't in the water yet.
        var water = entity is Mob mob
            ? mob.InWater
            : GameEventBlock((Vector)entity.Position.Floor())?.RegistryId == BlockIds.Water;
        // Vanilla asks whether the entity is swimming, not for its pose: a player crawling through a dry gap steps.
        var step = grounded && !entity.Swimming;
        if (!step && !water)
            return default;

        if (entity.GameEventStepDistance <= entity.NextGameEventStep)
            return default;

        entity.NextGameEventStep = (int)entity.GameEventStepDistance + 1;
        var kind = step ? MobGameEvent.Step : MobGameEvent.Swim;

        // Vanilla's Entity.move lands before it steps, but the contact pass that lands runs after a mob's tick. A
        // player may move several times before that pass, so theirs aren't held.
        if (entity is Mob && (entity.HasLanding || entity.ContactBounced))
        {
            entity.HeldMovementEvent = (kind, entity.Position, delta);
            return default;
        }

        this.EmitMovementGameEvent(entity, kind, entity.Position, delta);
        return default;
    }

    /// <summary>Emits an entity's step or swim, with the step's sound first.</summary>
    /// <param name="entity">The entity that moved.</param>
    /// <param name="kind">The step or the swim.</param>
    /// <param name="position">Where the move ended.</param>
    /// <param name="movement">The move, which may have taken it off the block it stepped on.</param>
    internal void EmitMovementGameEvent(Entity entity, MobGameEvent kind, VectorD position, VectorD movement)
    {
        IBlock? stepped = null;
        if (kind == MobGameEvent.Step)
        {
            entity.OnStep(movement);
            stepped = EntityContactPass.SteppedBlock(this, entity, position, movement);
        }

        this.EmitGameEvent(kind, position, entity, affectedBlock: stepped);
    }

    private sealed record PendingMobVibration(MobVibration Event, long SelectedAt, long ArrivalAt, double Distance);

    private sealed record WardenWarning(int Level, long LastWarning);

    void IRedstoneLevel.EmitGameEvent(MobGameEvent kind, Vector position, IEntity? source) =>
        this.EmitGameEvent(kind, (VectorD)position + new VectorD(0.5, 0.5, 0.5), source);

    /// <summary>
    /// Takes the game events emitted since the level last dispatched them, in order, without dispatching them. Parity
    /// replays compare these with vanilla's.
    /// </summary>
    internal List<MobVibration> TakeGameEvents()
    {
        var taken = new List<MobVibration>();
        while (this.mobGameEvents.TryDequeue(out var queued))
            taken.Add(queued.Vibration);

        return taken;
    }

    /// <summary>
    /// Observes each game event as it's queued for dispatch, before the tick delivers it: for parity replays that tick
    /// the level, which leaves nothing for <see cref="TakeGameEvents"/>.
    /// </summary>
    internal Action<MobVibration>? GameEventQueued { get; set; }

    internal void EmitGameEvent(
        MobGameEvent kind,
        VectorD position,
        IEntity? source = null,
        IEntity? owner = null,
        IBlock? affectedBlock = null)
    {
        if (this.ActiveBlockUse is BlockUseEffects effects)
        {
            effects.After(() => this.EmitGameEvent(kind, position, source, owner, affectedBlock));
            return;
        }

        // Vanilla's step and landing carry the block under the entity, as it is once the landing's hooks ran. A landing
        // names the very block that holds it up, such as a composter's floor.
        if (kind == MobGameEvent.Land && source is Entity lander)
            affectedBlock ??= EntityContactPass.SupportUnder(this, lander, position)?.Block;

        if (kind is MobGameEvent.Step or MobGameEvent.Land && source is Entity mover)
            affectedBlock ??= EntityContactPass.SupportAt(this, mover, position)?.Item2;

        var vibration = new MobVibration(kind, position, source, owner, affectedBlock);
        this.GameEventQueued?.Invoke(vibration);
        mobGameEvents.Enqueue((vibration, this.Fluids.Clock.GameTime));

        // Allays hear jukeboxes and note blocks as they're emitted, not when the queue is dispatched.
        if (kind is MobGameEvent.JukeboxPlay or MobGameEvent.JukeboxStop)
            NotifyJukeboxListeners(vibration);
        else if (kind == MobGameEvent.NoteBlockPlay && ValidVibration(vibration))
            OfferNoteToAllays(vibration);

        // Wardens too are offered an event as it happens. They pick one, and count its travel, in their own ticks.
        if (EntityGrid.HasWardens && IsAudibleToWardens(vibration))
            OfferToWardens(vibration);
    }

    internal async ValueTask TickMobGameEventsAsync()
    {
        gameEventTick++;
        TickJukeboxes();

        // Like vanilla's, active sculk settles (a scheduled block tick) before sculk hears vibrations (its block
        // entity's tick), so a sensor activated this tick isn't counted down until the next.
        await TickActiveSculkAsync();
        await DeliverBlockVibrationsAsync();
        while (mobGameEvents.TryDequeue(out var queued))
            DispatchGameEvent(queued.Vibration, queued.EmittedAt);

        // A vibration from before this tick that travels a single tick reaches sculk now, as vanilla's does.
        await DeliverBlockVibrationsAsync();
    }

    /// <summary>Activates each sculk sensor, and sets off each shrieker, a vibration has reached this tick.</summary>
    private async ValueTask DeliverBlockVibrationsAsync()
    {
        foreach (var (point, pending) in blockVibrations.ToArray())
        {
            if (pending.ArrivalAt > gameEventTick)
                continue;

            blockVibrations.Remove(point);
            var block = GameEventBlock(point);
            if (block?.RegistryId is BlockIds.SculkSensor or BlockIds.CalibratedSculkSensor)
                await ActivateSculkSensorAsync(point, block, pending);
            else if (block?.RegistryId == BlockIds.SculkShrieker)
                await ShriekAsync(point, pending.Event.Owner ?? pending.Event.Source);
        }
    }

    private async ValueTask ActivateSculkSensorAsync(Vector point, IBlock block, PendingMobVibration pending)
    {
        if (block.GetProperty("sculk_sensor_phase") != "inactive")
            return;

        var calibrated = block.Is(BlockIds.CalibratedSculkSensor);
        var sensorRange = calibrated ? 16 : 8;
        var sensorPower = Math.Max(1, 15 - (int)(pending.Distance / sensorRange * 15));
        var activeSensor = block.WithProperty("sculk_sensor_phase", "active")
            .WithProperty("power", sensorPower);

        // Vanilla stores the frequency before activating, so comparators the activation updates read it.
        var chunk = GetLoadedChunk(point.X >> 4, point.Z >> 4);
        if (chunk?.GetBlockEntity(point.X, point.Y, point.Z) is DataBlockEntity sensor)
            sensor.Set("last_vibration_frequency", GameEventFrequency(pending.Event.Kind));

        await SetBlockAsync(point, activeSensor, true);

        // Vanilla's getActiveTicks: a calibrated sensor stays active for 10 ticks, a plain one for 30.
        activeSculk[point] = calibrated ? 10 : 30;
        var center = (VectorD)point + new VectorD(0.5, 0.5, 0.5);
        EmitGameEvent(MobGameEvent.SculkSensorClick, center, pending.Event.Source, pending.Event.Owner);
    }

    /// <summary>Counts down active sculk, and settles each block whose time is up.</summary>
    private async ValueTask TickActiveSculkAsync()
    {
        foreach (var (point, ticks) in activeSculk.ToArray())
        {
            if (!IsMobTicking((VectorD)point))
                continue;

            if (ticks > 1)
            {
                activeSculk[point] = ticks - 1;
                continue;
            }

            activeSculk.Remove(point);
            await SettleSculkAsync(point);
        }
    }

    /// <summary>
    /// A shrieker stops shrieking (and summons a warden when it was told to); a sensor goes from active to cooling
    /// down, and from cooling down to inactive.
    /// </summary>
    private async ValueTask SettleSculkAsync(Vector point)
    {
        var block = GameEventBlock(point);
        if (block?.RegistryId == BlockIds.SculkShrieker)
        {
            await SetBlockAsync(point, block.WithProperty("shrieking", false), true);
            if (shriekerSummons.Remove(point))
                TrySummonWarden(point);
        }
        else if (block?.RegistryId is BlockIds.SculkSensor or BlockIds.CalibratedSculkSensor)
        {
            var cooling = block.GetProperty("sculk_sensor_phase") == "active";
            var settled = block.WithProperty("sculk_sensor_phase", cooling ? "cooldown" : "inactive")
                .WithProperty("power", 0);
            await SetBlockAsync(point, settled, true);
            if (cooling)
                activeSculk[point] = 10;
        }
    }

    private void DispatchGameEvent(MobVibration vibration, long emittedAt)
    {
        // Jukebox events aren't vibrations: only allays hear them, and they did when the event was emitted.
        if (vibration.Kind is MobGameEvent.JukeboxPlay or MobGameEvent.JukeboxStop)
            return;

        if (!ValidVibration(vibration))
            return;

        OfferToSculk(vibration, emittedAt);
    }

    // Vanilla's notification radius for both jukebox events.
    private const int JukeboxHearingRange = 10;

    private void NotifyJukeboxListeners(MobVibration vibration)
    {
        // Filtered before the query sorts its matches: most entities near a jukebox aren't allays. The query measures
        // to their feet, so it reaches past the range for those whose listener is still inside it.
        var allays = GetNonPlayerEntitiesInRange(
                vibration.Position,
                JukeboxHearingRange + 2,
                static entity => entity is Allay)
            .Cast<Allay>();
        var jukebox = (Vector)vibration.Position.Floor();
        foreach (var allay in allays)
        {
            var listener = (Vector)AllayNoteListener.PositionOf(allay).Floor();
            if (IsWithinHearing(jukebox, listener, JukeboxHearingRange))
                allay.ReceiveJukeboxEvent(jukebox, vibration.Kind == MobGameEvent.JukeboxPlay);
        }
    }

    // Vanilla's listener registry measures between the blocks the event and the listener are in, which decides who
    // hears an event at the edge of its range.
    private static bool IsWithinHearing(Vector source, Vector listener, int range) =>
        ((VectorD)listener - source).MagnitudeSquared() <= range * range;

    private void OfferNoteToAllays(MobVibration vibration)
    {
        var origin = (Vector)vibration.Position.Floor();
        var range = AllayNoteListener.Range;
        // The listener registry compares floored coordinates. Include the blocks at the outer edge of the search.
        var listeners = GetNonPlayerEntitiesInRange(vibration.Position, range + 2, static entity => entity is Allay)
            .Cast<Allay>();
        foreach (var allay in listeners)
        {
            var receiver = AllayNoteListener.PositionOf(allay);
            var cell = (Vector)receiver.Floor();
            if (!IsWithinHearing(origin, cell, range)
                || GetLoadedChunk(cell.X >> 4, cell.Z >> 4) is null
                || !allay.AcceptsNoteAt(origin)
                || WoolOccludes(vibration.Position, (VectorD)cell + new VectorD(0.5, 0.5, 0.5)))
            {
                continue;
            }

            var distance = (float)(receiver - vibration.Position).Magnitude;
            allay.Notes.Offer(vibration, LevelData.GameTime, distance);
        }
    }

    /// <summary>
    /// Whether an event is one wardens listen to, and neither its source nor the block it affects keeps it quiet.
    /// </summary>
    private bool IsAudibleToWardens(MobVibration vibration)
    {
        // Every other kind here is in vanilla's warden_can_listen tag.
        if (vibration.Kind is MobGameEvent.JukeboxPlay or MobGameEvent.JukeboxStop or MobGameEvent.ItemInteractStart)
            return false;

        if (vibration.Source is IPlayer { GameMode: GameMode.Spectator } or Warden)
            return false;

        // Vanilla's ignore_vibrations_sneaking tag.
        var isHushedBySneaking = vibration.Kind is MobGameEvent.Step
            or MobGameEvent.Swim
            or MobGameEvent.Land
            or MobGameEvent.ProjectileShoot
            or MobGameEvent.ItemInteractFinish;
        if (isHushedBySneaking && vibration.Source?.Sneaking == true)
            return false;

        if (vibration.Source is ItemEntity dropped
            && TagsRegistry.Item.DampensVibrations.Entries.Contains(dropped.Item.Holder.Id))
        {
            return false;
        }

        var affected = vibration.AffectedBlock;
        if (vibration.Kind is MobGameEvent.BlockPlace or MobGameEvent.BlockDestroy or MobGameEvent.BlockChange)
            affected ??= GameEventBlock((Vector)vibration.Position.Floor());

        return !DampensVibrations(affected);
    }

    private void OfferToWardens(MobVibration vibration)
    {
        var origin = (Vector)vibration.Position.Floor();

        // The query measures to the wardens' feet, and range is measured between blocks, from their eyes.
        var wardens = GetNonPlayerEntitiesInRange(
                vibration.Position,
                WardenVibrations.Range + 5,
                static entity => entity is Warden)
            .Cast<Warden>();
        foreach (var warden in wardens)
        {
            var listener = (Vector)warden.Vibrations.Position.Floor();
            if (warden.Vibrations.InFlight is not null
                || !IsWithinHearing(origin, listener, WardenVibrations.Range)
                || GetLoadedChunk(listener.X >> 4, listener.Z >> 4) is null
                || !warden.AcceptsVibration(this, vibration)
                || WoolOccludes(vibration.Position, (VectorD)listener + new VectorD(0.5, 0.5, 0.5)))
            {
                continue;
            }

            warden.Vibrations.Offer(this, vibration, LevelData.GameTime);
        }
    }

    /// <summary>
    /// Offers the vibration to the idle sculk sensors around it, or for a sensor's click caused by a player, to the
    /// idle shriekers.
    /// </summary>
    private void OfferToSculk(MobVibration vibration, long emittedAt)
    {
        var origin = (Vector)vibration.Position.Floor();
        foreach (var point in NearbySculk(origin, 16))
        {
            var block = GameEventBlock(point)!;
            var shrieker = block.Is(BlockIds.SculkShrieker);
            var radius = block.Is(BlockIds.CalibratedSculkSensor) ? 16 : 8;
            var click = vibration.Kind == MobGameEvent.SculkSensorClick;
            if (shrieker && !click || !shrieker && click)
                continue;

            if (shrieker && vibration.Source is not IPlayer && vibration.Owner is not IPlayer)
                continue;

            if (activeSculk.ContainsKey(point) || IsBusySculk(block, shrieker))
                continue;

            if (!shrieker && !CalibrationAccepts(point, block, vibration.Kind))
                continue;

            var receiver = (VectorD)point + new VectorD(0.5, 0.5, 0.5);
            var distance = (receiver - vibration.Position).Magnitude;
            if (distance > radius || WoolOccludes(vibration.Position, receiver))
                continue;

            SelectVibration(blockVibrations, point, vibration, distance, this.TicksSince(emittedAt));
        }
    }

    /// <summary>
    /// Vanilla <c>CalibratedSculkSensorBlockEntity</c>'s <c>canReceiveVibration</c>: the signal behind a calibrated
    /// sensor, when there is one, is the only frequency it hears. Plain sensors hear every frequency.
    /// </summary>
    internal bool CalibrationAccepts(Vector point, IBlock sensor, MobGameEvent kind)
    {
        if (!sensor.Is(BlockIds.CalibratedSculkSensor))
            return true;

        var back = FeatureHelpers.ParseFace(sensor.GetProperty("facing")).Opposite();
        var signal = this.GetSignal(point.Offset(back), back);
        return signal == 0 || signal == GameEventFrequency(kind);
    }

    private static bool IsBusySculk(IBlock block, bool shrieker)
    {
        if (shrieker)
            return block.GetProperty("shrieking") == "true";

        return block.GetProperty("sculk_sensor_phase") != "inactive";
    }

    /// <summary>
    /// Makes the vibration the one <paramref name="key"/> hears, unless an earlier or nearer one this tick won. It
    /// arrives a tick per whole block of <paramref name="distance"/> later, less the <paramref name="lag"/> since it
    /// was emitted: vanilla's sculk choose a vibration from before the tick and count its travel from then.
    /// </summary>
    private void SelectVibration<TKey>(
        Dictionary<TKey, PendingMobVibration> pending,
        TKey key,
        MobVibration vibration,
        double distance,
        int lag = 0)
        where TKey : notnull
    {
        if (pending.TryGetValue(key, out var previous)
            && (previous.SelectedAt != gameEventTick
                || previous.Distance < distance
                || previous.Distance == distance
                    && GameEventFrequency(previous.Event.Kind) >= GameEventFrequency(vibration.Kind)))
        {
            return;
        }

        var travelTicks = Math.Max(1, (int)Math.Floor(distance));
        var arrival = gameEventTick + Math.Max(0, travelTicks - lag);
        pending[key] = new(vibration, gameEventTick, arrival, distance);
    }

    // Whole ticks since the game time an event was emitted at: 1 for one from between ticks, 0 for one this tick.
    private int TicksSince(long emittedAt) =>
        (int)Math.Clamp(this.Fluids.Clock.GameTime - emittedAt, 0, 1);

    internal IBlock? GameEventBlock(Vector point) =>
        IsOutsideBuildHeight(point.Y) ? null : GetLoadedChunk(point.X >> 4, point.Z >> 4)?.GetBlock(point);

    private IEnumerable<Vector> NearbySculk(Vector origin, int radius, string? id = null)
    {
        for (var cx = (origin.X - radius) >> 4; cx <= (origin.X + radius) >> 4; cx++)
        {
            for (var cz = (origin.Z - radius) >> 4; cz <= (origin.Z + radius) >> 4; cz++)
            {
                // Most chunks never hold a block entity, which HasBlockEntities tells without walking the dictionary.
                if (GetLoadedChunk(cx, cz) is not Chunk chunk || !chunk.HasBlockEntities)
                    continue;

                // Read in place: each step any mob takes asks for the sculk near it.
                foreach (var (_, blockEntity) in chunk.BlockEntities)
                {
                    if (blockEntity is DataBlockEntity entity
                        && IsSculkOfId(entity, id)
                        && (entity.BlockPosition - origin).MagnitudeSquared() <= radius * radius
                        && IsMobTicking((VectorD)entity.BlockPosition))
                    {
                        yield return entity.BlockPosition;
                    }
                }
            }
        }
    }

    /// <summary>
    /// Whether the block entity has <paramref name="id"/>, or without an id, is a sensor or shrieker.
    /// </summary>
    private static bool IsSculkOfId(DataBlockEntity entity, string? id)
    {
        if (id != null)
            return entity.Id == id;

        return entity.Id is "minecraft:sculk_sensor"
            or "minecraft:calibrated_sculk_sensor"
            or "minecraft:sculk_shrieker";
    }

    private bool ValidVibration(MobVibration vibration)
    {
        // A warden muffles all it causes, its footsteps too, so sculk never hears it.
        if (vibration.Source is Warden)
            return false;

        if (vibration.Source is IPlayer { GameMode: GameMode.Spectator })
            return false;

        if (vibration.Source?.Sneaking == true
            && vibration.Kind is MobGameEvent.Step
                or MobGameEvent.Swim
                or MobGameEvent.ProjectileShoot
                or MobGameEvent.Land)
        {
            return false;
        }

        var point = (Vector)vibration.Position.Floor();
        if (vibration.Kind is MobGameEvent.Step or MobGameEvent.Land
            && (DampensVibrations(GameEventBlock(point))
                || DampensVibrations(GameEventBlock(point - new Vector(0, 1, 0)))))
        {
            return false;
        }

        return vibration.Kind is not (MobGameEvent.BlockPlace or MobGameEvent.BlockDestroy or MobGameEvent.BlockChange)
            || !DampensVibrations(vibration.AffectedBlock ?? GameEventBlock(point));
    }

    private static bool DampensVibrations(IBlock? block) =>
        block != null && TagsRegistry.Block.DampensVibrations.Entries.Contains(block.RegistryId);

    private static bool IsWool(IBlock? block) =>
        block != null && TagsRegistry.Block.OccludesVibrationSignals.Entries.Contains(block.RegistryId);

    private bool WoolOccludes(VectorD source, VectorD receiver)
    {
        var origin = (VectorD)(Vector)source.Floor() + new VectorD(0.5, 0.5, 0.5);
        VectorD[] offsets =
        [
            new(0.00001, 0, 0),
            new(-0.00001, 0, 0),
            new(0, 0.00001, 0),
            new(0, -0.00001, 0),
            new(0, 0, 0.00001),
            new(0, 0, -0.00001),
        ];
        return offsets.All(offset => WoolOnRay(origin + offset, receiver));
    }

    private bool WoolOnRay(VectorD start, VectorD end)
    {
        var cell = (Vector)start.Floor();
        var target = (Vector)end.Floor();
        var delta = end - start;
        var sx = Math.Sign(delta.X);
        var sy = Math.Sign(delta.Y);
        var sz = Math.Sign(delta.Z);
        var dx = sx == 0 ? double.PositiveInfinity : Math.Abs(1 / delta.X);
        var dy = sy == 0 ? double.PositiveInfinity : Math.Abs(1 / delta.Y);
        var dz = sz == 0 ? double.PositiveInfinity : Math.Abs(1 / delta.Z);
        var tx = sx == 0 ? double.PositiveInfinity : (cell.X + (sx > 0 ? 1 : 0) - start.X) / delta.X;
        var ty = sy == 0 ? double.PositiveInfinity : (cell.Y + (sy > 0 ? 1 : 0) - start.Y) / delta.Y;
        var tz = sz == 0 ? double.PositiveInfinity : (cell.Z + (sz > 0 ? 1 : 0) - start.Z) / delta.Z;
        var remaining = Math.Abs(target.X - cell.X) + Math.Abs(target.Y - cell.Y) + Math.Abs(target.Z - cell.Z) + 4;
        while (remaining-- > 0)
        {
            if (IsWool(GameEventBlock(cell)))
                return true;

            if (cell == target)
                return false;

            if (tx <= ty && tx <= tz)
            {
                cell += new Vector(sx, 0, 0);
                tx += dx;
            }
            else if (ty <= tz)
            {
                cell += new Vector(0, sy, 0);
                ty += dy;
            }
            else
            {
                cell += new Vector(0, 0, sz);
                tz += dz;
            }
        }

        return false;
    }

    internal static int GameEventFrequency(MobGameEvent kind) => kind switch
    {
        MobGameEvent.Step or MobGameEvent.Swim => 1,
        MobGameEvent.ProjectileLand or MobGameEvent.Land or MobGameEvent.Bounce or MobGameEvent.Splash => 2,
        MobGameEvent.ItemInteractFinish => 3,
        MobGameEvent.EntityAction => 4,
        MobGameEvent.EntityDismount => 5,
        MobGameEvent.Eat => 8,
        MobGameEvent.BlockClose or MobGameEvent.ContainerClose => 9,
        MobGameEvent.BlockOpen or MobGameEvent.ContainerOpen or MobGameEvent.PrimeFuse => 10,
        MobGameEvent.NoteBlockPlay => 10,
        MobGameEvent.BlockChange => 11,
        MobGameEvent.BlockActivate => 10,
        MobGameEvent.BlockDeactivate => 9,
        MobGameEvent.BlockDestroy => 12,
        MobGameEvent.FluidPickup => 12,
        MobGameEvent.BlockPlace or MobGameEvent.FluidPlace => 13,
        MobGameEvent.EntityPlace or MobGameEvent.LightningStrike => 14,
        MobGameEvent.EntityInteract or MobGameEvent.Shear => 6,
        MobGameEvent.Equip => 5,
        MobGameEvent.Unequip => 4,
        MobGameEvent.EntityDamage => 7,
        MobGameEvent.ProjectileShoot => 3,
        MobGameEvent.EntityDie or MobGameEvent.Explode => 15,
        _ => 0
    };

    private readonly HashSet<Vector> shriekerSummons = [];

    internal ValueTask ShriekAsync(Vector point, IEntity? source)
    {
        if (source is not IPlayer player || player.GameMode == GameMode.Spectator || activeSculk.ContainsKey(point))
            return default;

        lock (this.Fluids.TickLock)
        {
            var block = GameEventBlock(point);
            if (block?.RegistryId != BlockIds.SculkShrieker || block.GetProperty("shrieking") == "true")
                return default;

            this.BlockUpdates.SetBlock(point, block.WithProperty("shrieking", true), API.Blocks.BlockUpdateFlags.Clients);
            this.BlockUpdates.ScheduleTick(point, block, 90);
            this.BroadcastLevelEvent(3007, point, 0);
            this.EmitGameEvent(MobGameEvent.Shriek, (VectorD)point + 0.5, source);

            if (block.GetProperty("can_summon") == "true"
                && this.LevelData.Difficulty != Difficulty.Peaceful
                && this.LevelData.GetBooleanRule("spawn_wardens")
                && !this.GetNonPlayerEntitiesInRange((VectorD)point, 48).Any(entity => entity is Warden))
            {
                this.RaiseWardenWarning(point, player);
            }
        }

        return default;
    }

    /// <summary>Ends a shriek through its saved block tick; placed shriekers have no warden or darkness response.</summary>
    internal void FinishShriek(Vector point, IBlock block)
    {
        this.BlockUpdates.SetBlock(point, block.WithProperty("shrieking", false));
        if (block.GetProperty("can_summon") != "true")
            return;

        if (this.shriekerSummons.Remove(point))
            this.TrySummonWarden(point);

        foreach (var nearby in this.GetPlayersInRange((VectorD)point + 0.5, 40))
        {
            if (nearby.GameMode != GameMode.Spectator)
                nearby.AddPotionEffect((int)PotionEffect.Darkness - 1, 260);
        }
    }

    /// <summary>
    /// Raises the warning level of the shrieking player and the players near them, at most once every ten seconds; the
    /// fourth warning has the shrieker summon a warden.
    /// </summary>
    private void RaiseWardenWarning(Vector point, IPlayer player)
    {
        var players = GetPlayersInRange((VectorD)point, 16)
            .Where(nearby => nearby.GameMode != GameMode.Spectator)
            .Append(player)
            .DistinctBy(nearby => nearby.Uuid)
            .ToArray();
        var warning = players
            .Select(nearby => wardenWarnings.GetValueOrDefault(nearby.Uuid, new(0, -200)))
            .MaxBy(warning => warning.Level)!;
        var warnedRecently = players.Any(nearby => wardenWarnings.TryGetValue(nearby.Uuid, out var previous)
            && gameEventTick - previous.LastWarning < 200);
        if (warnedRecently)
            return;

        var decayed = Math.Max(0, warning.Level - (int)((gameEventTick - warning.LastWarning) / 12000));
        var next = new WardenWarning(Math.Min(4, decayed + 1), gameEventTick);
        foreach (var nearby in players)
            wardenWarnings[nearby.Uuid] = next;

        if (next.Level == 4)
            shriekerSummons.Add(point);
    }

    // Where a shrieker looks for a place for its warden, and how often.
    private const int SummonAttempts = 20;
    private const int SummonRangeAcross = 5;
    private const int SummonRangeUp = 6;

    /// <summary>
    /// Has a warden come out of the ground near a shrieker, on the highest floor of a column drawn up to 5 blocks away,
    /// where it has room. Each try's column and turn, and the warden's setup, draw from the level's random in vanilla's
    /// order, those of a try that fails too.
    /// </summary>
    /// <param name="create">
    /// Makes a warden of the level for a try, or null for a new one. Replays give it a random before its brain draws.
    /// </param>
    /// <returns>The warden, or null when none may come or no try found a place.</returns>
    internal Warden? TrySummonWarden(Vector point, Func<Warden>? create = null)
    {
        if (!LevelData.GetBooleanRule("spawn_wardens")
            || LevelData.Difficulty == Difficulty.Peaceful
            || GetNonPlayerEntitiesInRange((VectorD)point, 48).Any(entity => entity is Warden))
        {
            return null;
        }

        var terrain = new MobTerrain(this);
        for (var attempt = 0; attempt < SummonAttempts; attempt++)
        {
            var column = point + new Vector(DrawSummonOffset(), 0, DrawSummonOffset());
            if (!DragonEggs.InsideBorder(this, column) || FindSummonFloor(terrain, column) is not Vector spawn)
                continue;

            var warden = create?.Invoke() ?? new Warden { Level = this, EntityId = Server.GetNextEntityId() };
            warden.InitializeAi(finalizeSpawn: false);
            PlaceSummonedWarden(warden, (VectorD)spawn + new VectorD(0.5, 0, 0.5));

            // It emerges in a low pose, but it needs room to stand up.
            var standing = Warden.StandingSize.CreateBBFromPosition(warden.Position);
            if (TrialSpawnRules.IsUnobstructed(this, warden)
                && terrain.IsFreeFor(standing, warden)
                && TrySpawnEntity(warden))
            {
                return warden;
            }
        }

        return null;
    }

    private int DrawSummonOffset()
    {
        lock (GrowthRandom)
            return GrowthRandom.NextInt(2 * SummonRangeAcross + 1) - SummonRangeAcross;
    }

    // The highest place in the column to stand on: nothing to collide with, over a floor that's whole.
    private static Vector? FindSummonFloor(MobTerrain terrain, Vector column)
    {
        for (var y = SummonRangeUp; y >= -SummonRangeUp; y--)
        {
            var place = column + new Vector(0, y, 0);
            if (terrain.GetBlock(place)?.HasEmptyCollision() == true
                && terrain.GetBlock(place + Vector.Down)?.HasFullTopCollisionFace() == true)
            {
                return place;
            }
        }

        return null;
    }

    // Puts a warden at its place, turned a way drawn from the level's random, and sets it up as summoned.
    private void PlaceSummonedWarden(Warden warden, VectorD position)
    {
        float turn;
        lock (GrowthRandom)
            turn = GrowthRandom.NextFloat();

        warden.Position = position;
        warden.Yaw = Mth.WrapDegrees(turn * 360);
        warden.Pitch = 0;
        warden.LookControl.SnapHeadYaw(warden.Yaw);
        warden.FinalizeSummon(this);
    }
}
