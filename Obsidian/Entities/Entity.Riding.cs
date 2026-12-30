using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.WorldData;
using System.Threading;

namespace Obsidian.Entities;

// Riding as a relationship between any two entities: a player on a horse, a skeleton on a skeleton horse, a plugin's
// mob on another. The vehicle positions its passengers each tick (see PositionPassengers) and level travel carries the
// whole passenger tree (see Entity.Travel.cs).
public partial class Entity
{
    // Changed under the transfer lock of the level the entity is in (see EntityTransferLock): riders and their vehicle
    // share a level, so one lock covers both ends of a link. Published arrays are never mutated or exposed for writing,
    // so reads never wait for that lock, which a container click lock comes before.
    private volatile IReadOnlyList<Entity> passengers = Array.AsReadOnly<Entity>([]);
    private volatile Entity? vehicle;

    // Vanilla's Entity.boardingCooldown after any dismount.
    private const int BoardingCooldownTicks = 60;
    private int boardingCooldown;

    /// <summary>
    /// The entity's ticks left until it may board again after getting off, vanilla's <c>boardingCooldown</c>, which
    /// isn't saved. Players have none.
    /// </summary>
    internal int BoardingCooldown => Volatile.Read(ref this.boardingCooldown);

    /// <summary>The entity this one rides, or null.</summary>
    internal Entity? Vehicle => this.vehicle;

    /// <summary>The entities riding this one, in seat order. The first one controls a mount.</summary>
    internal IReadOnlyList<Entity> Passengers => this.passengers;

    /// <summary>The bottom of this entity's vehicle chain: itself when it rides nothing.</summary>
    internal Entity RootVehicle
    {
        get
        {
            var root = this;
            var visited = new HashSet<Entity>();
            // Concurrent reparenting can make successive reads revisit a link even though every committed graph
            // is acyclic. Return a sampled ancestor rather than looping over a changing graph forever.
            while (visited.Add(root) && root.Vehicle is Entity vehicle)
                root = vehicle;

            return root;
        }
    }

    /// <summary>
    /// Whether the entity is alive, not removed and not a spectator, like vanilla's check before an entity uses
    /// portals or holds a lead.
    /// </summary>
    internal bool IsActive => this is not Living { Alive: false }
        && this is not Mob { IsRemoved: true }
        && this is not ItemEntity { Removed: true }
        && this is not IPlayer { GameMode: GameMode.Spectator }
        && this is not IPlayer { Connected: false };

    /// <summary>How many passengers the entity seats when they board normally.</summary>
    protected virtual int MaximumPassengers => 1;

    /// <summary>
    /// Where the passenger in seat <paramref name="index"/> sits, relative to the vehicle: as vanilla's
    /// <c>positionRider</c> places it, the vehicle's passenger attachment point less the passenger's vehicle
    /// attachment point.
    /// </summary>
    protected virtual VectorD PassengerOffset(int index, Entity passenger, int passengerCount) =>
        this.PassengerAttachmentPoint(index, passenger, passengerCount) - RiderAttachment(passenger);

    /// <summary>The vehicle's passenger attachment point for seat <paramref name="index"/>: by default its top.</summary>
    private protected virtual VectorD PassengerAttachmentPoint(int index, Entity passenger, int passengerCount) =>
        new(0, this is Hoglin { IsBaby: true } ? BabyHoglinSeat * this.AttributeScale : this.Dimension.Height, 0);

    // The passenger attachment of vanilla's Hoglin.BABY_DIMENSIONS, a little above its box, and the vehicle attachment
    // of Piglin.BABY_DIMENSIONS.
    private const double BabyHoglinSeat = 0.875;
    private const double BabyPiglinAttachment = 0.1875;

    // An attachment along the vehicle's length rotates with its yaw.
    private protected VectorD RotatePassengerAttachment(double height, double forward, float yawOffset = 0)
    {
        var yaw = (this.Yaw + yawOffset) * (Math.PI / 180);
        return new VectorD(-Math.Sin(yaw) * forward, height, Math.Cos(yaw) * forward);
    }

    /// <summary>
    /// Vanilla's vehicle attachment point of <paramref name="passenger"/>, scaled with the rider.
    /// </summary>
    private protected static VectorD RiderAttachment(Entity passenger)
    {
        return passenger switch
        {
            IPlayer => new VectorD(0, 0.6 * passenger.AttributeScale, 0),
            { Type: EntityType.Skeleton } => new VectorD(0, -0.7f * (double)passenger.AttributeScale, 0),
            Piglin { IsBaby: true } => new VectorD(0, BabyPiglinAttachment * passenger.AttributeScale, 0),
            _ => VectorD.Zero
        };
    }

    IEntity? IEntity.Vehicle => this.Vehicle;

    IReadOnlyList<IEntity> IEntity.Passengers => this.Passengers;

    public virtual bool StartRiding(IEntity vehicle) =>
        vehicle is Entity entity && this.TryBoard(entity, ignoreCooldown: true);

    /// <summary>
    /// Boards <paramref name="vehicle"/> as the game's own rules do, which wait for the boarding cooldown, unlike
    /// <see cref="StartRiding"/>. A species may take another seat instead.
    /// </summary>
    internal virtual bool TryBoard(Entity vehicle, bool ignoreCooldown = false) =>
        this.Ride(vehicle, ignoreCooldown: ignoreCooldown);

    public virtual void StopRiding() => this.LeaveVehicle();

    /// <summary>
    /// Boards <paramref name="vehicle"/>, leaving any current vehicle. <paramref name="force"/> skips the seat limit,
    /// <see cref="CanRide"/> and the boarding cooldown, as when travel puts passengers back on their vehicle;
    /// <paramref name="ignoreCooldown"/> skips only the cooldown.
    /// </summary>
    /// <returns>Whether the entity boarded, or its boarding was queued until the inventory transaction ends.</returns>
    internal bool Ride(Entity vehicle, bool force = false, bool ignoreCooldown = false)
    {
        if (DeferRidingChange(() => this.Ride(vehicle, force, ignoreCooldown)))
            return true;

        // Evaluate the virtual seat policy without the graph lock. The graph shares the level's transfer lock so its
        // level checks and travel commits agree; never acquire a tick lock or run plugin code while holding it.
        if (!force && !this.CanRide(vehicle))
            return false;

        var seats = force ? 0 : vehicle.MaximumPassengers;
        Entity? previous;
        VectorD seat;
        using (this.EnterOwningLevel(out var level))
        {
            // The vehicle can't leave the level while its lock is held, so they share it for as long as this holds.
            if (ReferenceEquals(vehicle, this) || ReferenceEquals(vehicle, this.Vehicle) || vehicle.Level != level)
                return false;

            // An entity waiting to be taken into the level (see CommitRespawn) is in none of its regions: a vehicle
            // carrying it would move it into one without taking it in, so it rides and carries nobody until it is.
            if (this.arrivingAt is not null || vehicle.arrivingAt is not null)
                return false;

            // Validate and publish together: opposing concurrent mounts cannot both close the same cycle.
            for (var link = vehicle; link is not null; link = link.Vehicle)
            {
                if (ReferenceEquals(link, this))
                    return false;
            }

            var waits = !ignoreCooldown && this.BoardingCooldown > 0;
            if (!force && (waits || vehicle.passengers.Count >= seats))
                return false;

            seat = this.Position;
            previous = this.Vehicle;
            if (previous is not null)
            {
                previous.passengers = Array.AsReadOnly(previous.passengers.Where(rider => rider != this).ToArray());
                this.StartBoardingCooldown();
            }

            this.vehicle = vehicle;

            // Like vanilla, a player boarding a vehicle that a non-player controls takes the controlling seat.
            if (this is IPlayer && vehicle.passengers.Count > 0 && vehicle.passengers[0] is not IPlayer)
                vehicle.passengers = Array.AsReadOnly<Entity>([this, .. vehicle.passengers]);
            else
                vehicle.passengers = Array.AsReadOnly<Entity>([.. vehicle.passengers, this]);
        }

        this.OnBoarded();
        previous?.SynchronizePassengers();

        // Vanilla's ServerPlayer.startRiding: a player sits down at once, before its client hears that it rides, where
        // a mob waits for its next ride tick. Travel seats the riders it carries itself.
        if (this is PlayerBase player && PlacesPlayers(vehicle) && !EntityTransferLock.IsAnyHeldByCurrentThread)
            vehicle.SeatPlayer(player);

        vehicle.SynchronizePassengers();
        vehicle.OnPassengerAdded(this);
        if (previous is not null)
            this.StepOff(previous, seat, riding: vehicle);

        return true;
    }

    // Moves a player that just boarded to its seat. Riding doesn't move one whose client still has a position to
    // confirm, so there the seat takes that position's place, as vanilla's teleport to the seat does.
    private void SeatPlayer(PlayerBase player)
    {
        if (!player.HasPendingTeleport)
        {
            this.PositionPassengers(passenger => passenger == player);
            return;
        }

        var riders = this.Passengers;
        var index = riders.TakeWhile(rider => rider != player).Count();
        var seat = this.Position + this.PassengerOffset(index, player, riders.Count);
        using (player.EnterOwningLevel(out var level))
        {
            if (player.Vehicle != this || level is not AbstractLevel resident)
                return;

            if (!resident.TryMoveEntity(player, player.Position, seat))
                return;

            _ = player.SendPositionAsync(VectorD.Zero, position: seat);
        }

        player.PositionPassengers();
    }

    /// <summary>Whether the entity rides <paramref name="vehicle"/> when nothing forces it to.</summary>
    private protected virtual bool CanRide(Entity vehicle) => true;

    /// <summary>What the entity does once it has boarded a vehicle, before players hear of it.</summary>
    private protected virtual void OnBoarded()
    {
    }

    /// <summary>What the vehicle does once <paramref name="passenger"/> has boarded, as vanilla's addPassenger.</summary>
    private protected virtual void OnPassengerAdded(Entity passenger)
    {
    }

    /// <summary>
    /// Gets off the vehicle the entity rides, if any. A mob then stands beside or on top of it, and a player on top of
    /// a mob that is no animal. From anything else a player stays where it sat (see docs/known-gaps/camels.md).
    /// </summary>
    /// <param name="setDown">
    /// Whether it's set down beside or on top of the vehicle. One that travels on at once isn't, and stays where it sat
    /// until then.
    /// </param>
    internal void LeaveVehicle(bool setDown = true)
    {
        if (DeferRidingChange(() => this.LeaveVehicle(setDown)))
            return;

        Entity vehicle;
        VectorD seat;
        using (this.EnterOwningLevel(out _))
        {
            if (this.Vehicle is not Entity current)
                return;

            vehicle = current;
            seat = this.Position;
            this.vehicle = null;
            vehicle.passengers = Array.AsReadOnly(vehicle.passengers.Where(rider => rider != this).ToArray());
            this.StartBoardingCooldown();
        }

        vehicle.SynchronizePassengers();
        if (setDown)
            this.StepOff(vehicle, seat);
        else
            this.EmitDismount(vehicle);
    }

    /// <summary>Takes every passenger off this entity.</summary>
    internal void EjectPassengers()
    {
        if (DeferRidingChange(this.EjectPassengers))
            return;

        IReadOnlyList<Entity> riders;
        VectorD[] seats;
        using (this.EnterOwningLevel(out _))
        {
            riders = this.passengers;
            if (riders.Count == 0)
                return;

            seats = riders.Select(rider => rider.Position).ToArray();
            foreach (var passenger in riders)
            {
                passenger.vehicle = null;
                passenger.StartBoardingCooldown();
            }

            this.passengers = Array.AsReadOnly<Entity>([]);
        }

        this.SynchronizePassengers();
        for (var index = 0; index < riders.Count; index++)
            riders[index].StepOff(this, seats[index]);
    }

    // Vanilla's Entity.removeVehicle: a rider that gets off is heard where its vehicle is, before it steps aside. No
    // event goes out for a mob already removed, nor while the thread holds a transfer lock, as travel does when it
    // detaches riders.
    private void EmitDismount(Entity vehicle)
    {
        if (this is Mob { IsRemoved: true } || EntityTransferLock.IsAnyHeldByCurrentThread)
            return;

        if (this.Level is AbstractLevel level && vehicle.Level == level)
            level.EmitGameEvent(MobGameEvent.EntityDismount, vehicle.Position, this);
    }

    // The vehicles that seat a player as it boards and set it down on top of them as it gets off, which is vanilla's
    // general rule. Animals, boats and minecarts have spots of their own to set it down at, which Obsidian doesn't know
    // for players: there it's seated by the vehicle's next tick, and stays where it sat (docs/known-gaps/camels.md).
    private static bool PlacesPlayers(Entity vehicle) => vehicle is Mob { IsRemoved: false } and not Animal;

    // Whether the entity is set down as it gets off vehicle. A player that changes mounts takes its new seat instead.
    private bool IsSetDownFrom(Entity vehicle, Entity? riding) => this switch
    {
        Mob mob => !mob.IsRemoved && mob.Alive,
        PlayerBase player => riding is null
            && player.Alive
            && player.Connected
            && PlacesPlayers(vehicle),
        _ => false
    };

    // A region lists a player its vehicle carried in only as the tick ends, so a player is looked up in the level.
    private bool IsHeldBy(AbstractLevel level) => this is IPlayer player
        ? level.Players.TryGetValue(player.Uuid, out var listed) && ReferenceEquals(listed, this)
        : this.IsTravelResident(level);

    // Vanilla's LivingEntity.dismountVehicle: a dead or removed entity only gets off. Travel detaches riders under its
    // level's transfer lock and places them itself. The entity left the vehicle at seat, for riding when it changed
    // mounts.
    private void StepOff(Entity vehicle, VectorD seat, Entity? riding = null)
    {
        this.EmitDismount(vehicle);

        if (!this.IsSetDownFrom(vehicle, riding) || EntityTransferLock.IsAnyHeldByCurrentThread)
            return;

        if (this.Level is not AbstractLevel level || vehicle.Level != level)
            return;

        // A plugin may override the dimension and the box, so neither member is called under the lock.
        var spot = DismountSpots.Find(level, this, vehicle);
        var box = this.Dimension.CreateBBFromPosition(spot);
        using (TransferLockOf(level).Enter())
        {
            // While the spot was picked, another thread may have moved, removed or seated the entity, or sent what it
            // rode to another level: it then stays there.
            if (this.Vehicle != riding
                || this.Position != seat
                || !this.IsSetDownFrom(vehicle, riding)
                || !this.IsHeldBy(level)
                || vehicle.Level != level)
            {
                return;
            }

            if (!level.TryMoveEntity(this, seat, spot))
                return;

            this.TickStartPosition = spot;
            if (this is PlayerBase player)
            {
                // Its own client is teleported there, keeping its speed, and moves it sent from the seat don't count.
                _ = player.SendPositionAsync(VectorD.Zero, KeptSpeed, spot);
            }
            else
            {
                // The box goes with the position, into the entity's own storage: a later teleport's box must not be
                // overwritten by this one.
                this.Position = spot;
                this.boundingBox = box;
            }
        }

        this.PositionPassengers();

        // Clients still show it off its seat by as much as it last moved. One on another mount follows that.
        if (riding is null)
            this.ShowSetDown();
    }

    private const PositionFlags KeptSpeed = PositionFlags.DeltaX | PositionFlags.DeltaY | PositionFlags.DeltaZ;

    private void ShowSetDown()
    {
        if (this is Mob mob)
        {
            mob.SynchronizeTeleport();
            return;
        }

        var packet = new TeleportEntityPacket
        {
            EntityId = this.EntityId,
            Position = this.Position,
            Delta = this.Motion,
            Yaw = this.Yaw,
            Pitch = this.Pitch,
            OnGround = this.MovementFlags.HasFlag(MovementFlags.OnGround)
        };
        this.PacketBroadcaster.QueuePacketToLevelInRange(this.Level, this.Position, packet, this.EntityId);
    }

    // Vanilla's Player.removeVehicle clears the cooldown, so a player can board again at once.
    private void StartBoardingCooldown()
    {
        if (this is not IPlayer)
            Volatile.Write(ref this.boardingCooldown, BoardingCooldownTicks);
    }

    /// <summary>Counts the boarding cooldown down as a tick of the entity begins, as vanilla's base tick does.</summary>
    internal void TickBoardingCooldown()
    {
        // A dismount on another thread starts the cooldown anew, which this mustn't overwrite.
        var ticks = this.BoardingCooldown;
        if (ticks > 0)
            Interlocked.CompareExchange(ref this.boardingCooldown, ticks - 1, ticks);
    }

    // Inventory hooks must not acquire a transfer lock after a click lock. Travel that already owns its level's
    // transfer lock can change the graph immediately: it must detach riders atomically with its level commit.
    private static bool DeferRidingChange(Action change) =>
        !EntityTransferLock.IsAnyHeldByCurrentThread && DeferredInventoryWork.TryDefer(change);

    /// <summary>
    /// Moves every passenger to its seat, and their passengers to theirs. A passenger whose new position its level
    /// can't hold gets off.
    /// </summary>
    internal void PositionPassengers() => this.PositionPassengers(_ => true);

    /// <summary>
    /// Moves the players that ride this to their seats, at the end of its tick. Anything else takes its seat after its
    /// own tick (<see cref="ReturnToSeat"/>), as in vanilla: until then it sees and moves from where it was.
    /// </summary>
    internal void PositionPlayers() => this.PositionPassengers(passenger => passenger is IPlayer);

    /// <summary>
    /// Whether the entity took its seat (<see cref="ReturnToSeat"/>) since the level's tick of it began. Only that tick
    /// uses it.
    /// </summary>
    internal bool IsBackInSeat { get; set; }

    /// <summary>
    /// Puts the entity back in its seat, as vanilla does once a rider has had its own tick, and the players that ride it
    /// in theirs. Call it once in that tick, while the level still claims the entity.
    /// </summary>
    internal void ReturnToSeat()
    {
        this.IsBackInSeat = true;
        var mount = this.Vehicle;
        mount?.PositionPassengers(passenger => passenger == this || passenger is IPlayer && passenger.Vehicle != mount);
    }

    private void PositionPassengers(Func<Entity, bool> takesSeat)
    {
        var riders = this.Passengers;
        for (var index = 0; index < riders.Count; index++)
        {
            if (!takesSeat(riders[index]))
                continue;
            var passenger = riders[index];
            var player = passenger as PlayerBase;
            var generation = player?.CaptureMovementGeneration();
            if (passenger.Vehicle != this)
                continue;

            var position = this.Position + this.PassengerOffset(index, passenger, riders.Count);
            var clientGeneration = this switch
            {
                Boat boat when passenger is IPlayer rider => boat.ClientControl.AcceptedGeneration(rider),
                PluginMob mob when passenger is IPlayer rider => mob.ClientControl.AcceptedGeneration(rider),
                _ => null
            };
            // Server-driven seats need the same generation/membership recheck as accepted client moves. The
            // virtual offset calculation above may have been overtaken by travel, including detach and reseat.
            if (player is not null && (clientGeneration ?? generation) is long seatGeneration)
            {
                if (!player.PositionFromVehicle(this, position, seatGeneration))
                    passenger.LeaveVehicle();

                passenger.PositionPassengers(takesSeat);
                continue;
            }

            // It got off while its seat was worked out.
            if (passenger.Vehicle != this)
                continue;

            // Already there: it keeps the last position that says how it moved this tick.
            if (position == passenger.Position)
            {
                passenger.PositionPassengers(takesSeat);
                continue;
            }

            if (this.Level is AbstractLevel level && !level.TryMoveEntity(passenger, passenger.Position, position))
            {
                passenger.LeaveVehicle();
                continue;
            }

            passenger.LastPosition = passenger.Position;
            passenger.Position = position;
            if (passenger is not IPlayer)
                passenger.BoundingBox = passenger.Dimension.CreateBBFromPosition(position);

            passenger.PositionPassengers(takesSeat);
        }
    }

    /// <summary>Tells a player that just started tracking this entity who rides it.</summary>
    internal ValueTask SendPassengersToAsync(Player player) => this.Passengers.Count == 0
        ? default
        : player.Client.QueuePacketAsync(this.CreatePassengersPacket());

    private protected void SynchronizePassengers() =>
        this.PacketBroadcaster.QueuePacketToLevelInRange(this.Level, this.Position, this.CreatePassengersPacket());

    private SetPassengersPacket CreatePassengersPacket() => new()
    {
        EntityId = this.EntityId,
        Passengers = this.Passengers.Select(passenger => passenger.EntityId).ToArray()
    };
}
