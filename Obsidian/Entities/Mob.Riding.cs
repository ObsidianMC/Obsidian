namespace Obsidian.Entities;

public partial class Mob
{
    /// <summary>The player in the controlling seat, or null when nobody or a non-player sits there.</summary>
    public IPlayer? Rider => this.Passengers is [IPlayer player, ..] ? player : null;

    /// <summary>
    /// The mob whose navigation and move control count as this one's: the mount it steers, through as many as steer one
    /// another, else itself. Vanilla's <c>Mob.getNavigation</c> and <c>getMoveControl</c> return that mob's.
    /// </summary>
    internal Mob SteeredMob
    {
        get
        {
            var steered = this;
            HashSet<Mob>? visited = null;
            while (steered.Vehicle is Mob mount && ReferenceEquals(mount.ControllingPassenger, steered))
            {
                // Mounts that change meanwhile can lead back to one already passed, as in RootVehicle.
                visited ??= [this];
                if (!visited.Add(mount))
                    break;

                steered = mount;
            }

            return steered;
        }
    }

    /// <summary>Seats a player who boards the mob, if a seat is free and the player can ride.</summary>
    internal bool Mount(IPlayer player)
    {
        if (player.Vehicle is not null || !this.Alive || !player.Alive || player.GameMode == GameMode.Spectator)
            return false;

        // Every entity the server makes is an Entity; it's another engine's player that can't board.
        return player is Entity rider && rider.Ride(this);
    }

    protected virtual void TickRidden() => this.DropInvalidPassengers();

    // Passengers get off when they die, leave or change level, or the mob dies; players also by sneaking.
    private protected void DropInvalidPassengers()
    {
        foreach (var passenger in this.Passengers.ToArray())
        {
            if (passenger.Level != this.Level
                || !passenger.IsActive
                || passenger is IPlayer && passenger.Sneaking
                || !this.Alive)
            {
                passenger.LeaveVehicle();
            }
        }
    }
}
