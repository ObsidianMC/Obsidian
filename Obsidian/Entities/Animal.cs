

using Obsidian.Entities.AI;

namespace Obsidian.Entities;

public class Animal : AgeableMob
{
    internal override float GetWalkTargetValue(Vector position) =>
        Terrain.GetBlock(position - Vector.Up)?.RegistryId == BlockIds.GrassBlock
            ? 10 : WalkLightValue(position);

    // Vanilla Animal: fire is a danger to walk near (16) and damages when stood in (-1).
    public Animal()
    {
        SetPathfindingMalus(PathType.FIRE_IN_NEIGHBOR, 16f);
        SetPathfindingMalus(PathType.FIRE, -1f);
    }

    public int LoveTicks { get; internal set; }

    /// <summary>
    /// Vanilla's <c>loveCause</c>: the UUID of the player whose feeding last made it ready to breed, kept once its love
    /// is over; null before that. It isn't saved, and only <see cref="FeedAsync(IPlayer, InteractionHand)"/> here sets
    /// it: a species that feeds in its own way, as horses and camels do, leaves it null.
    /// </summary>
    internal Guid? LoveCause { get; private set; }

    protected override int GetExperienceReward() => IsBaby ? 0 : Random.Next(1, 4);

    internal virtual bool CanBreed => Alive && !IsRemoved && Age == 0 && LoveTicks > 0;

    /// <summary>
    /// Vanilla's <c>canFallInLove</c>: whether feeding an adult of breeding age makes it ready to breed now.
    /// </summary>
    internal virtual bool CanFallInLove => LoveTicks <= 0;

    internal virtual bool CanMateWith(Animal mate) => !ReferenceEquals(this, mate) && mate.Type == Type && mate.CanBreed;
    protected virtual bool CanEat(Obsidian.API.Inventory.ItemStack? item) => false;
    internal override async ValueTask<bool> InteractAsync(IPlayer player, InteractionHand hand) =>
        await FeedAsync(player, hand) || await base.InteractAsync(player, hand);

    private protected async ValueTask<bool> FeedInteractionAsync(
        IPlayer player, InteractionHand hand, bool secondaryAction) =>
        await FeedAsync(player, hand, secondaryAction) || await base.InteractAsync(player, hand);

    internal virtual ValueTask<bool> FeedAsync(IPlayer player, InteractionHand hand, bool secondaryAction) =>
        FeedAsync(player, hand);

    // Animal.aiStep, after AgeableMob's: love ends for an animal that isn't of breeding age, and otherwise counts down,
    // dead or alive. Every tenth tick vanilla adds a heart particle at a spot drawn from the mob's random (three
    // gaussians for its speed, then three doubles for its position), which a server level sends no one.
    private protected override async ValueTask AfterTravelAsync()
    {
        await base.AfterTravelAsync();
        if (Age != 0)
            LoveTicks = 0;
        if (LoveTicks <= 0)
            return;

        LoveTicks--;
        if (LoveTicks % 10 != 0)
            return;

        if (Random is MobRandom random)
        {
            for (var draw = 0; draw < 3; draw++)
                random.NextGaussian();
        }
        for (var draw = 0; draw < 3; draw++)
            Random.NextDouble();
    }

    /// <summary>
    /// The animal's interaction (<see cref="InteractAsync"/>): feeding it by default, which grows a baby or makes an
    /// adult ready to breed.
    /// </summary>
    /// <returns>Whether the animal used the interaction.</returns>
    internal virtual async ValueTask<bool> FeedAsync(IPlayer player, InteractionHand hand)
    {
        if (!Alive || IsRemoved || player.Health <= 0 || player.GameMode == GameMode.Spectator || player.Level != Level ||
            !IsInRange(player, 4) || !CanSee(player))
        {
            return false;
        }

        return await FeedInReachAsync(player, hand);
    }

    /// <summary>
    /// <see cref="FeedAsync(IPlayer, InteractionHand)"/> by default, once the player may reach the animal: vanilla's
    /// <c>Animal.mobInteract</c>, which leaves the reach to the click that calls it.
    /// </summary>
    internal virtual async ValueTask<bool> FeedInReachAsync(IPlayer player, InteractionHand hand)
    {
        var slot = hand == InteractionHand.OffHand ? 45 : player.CurrentHeldItemSlot;
        var item = player.Inventory.GetItem(slot);
        // Vanilla's Animal.mobInteract: a baby whose age a golden dandelion locked doesn't eat.
        if (!CanEat(item) || !IsBaby && (Age != 0 || !CanFallInLove) || IsBaby && !CanAgeUp)
            return false;

        if (IsBaby)
        {
            // Vanilla's getSpeedUpSecondsWhenFeeding, in its float: a tenth of the seconds left, forced.
            var seconds = (int)(-Age / 20 * 0.1f);
            Grow(seconds * 20, forced: true);
        }
        else
        {
            LoveTicks = 600;
            LoveCause = player.Uuid;
            SendEntityEvent(18);
        }
        PlayEatingSound();

        if (player.GameMode != GameMode.Creative)
        {
            player.Inventory.RemoveItem(slot, 1);
            await player.SendInventorySlotAsync(slot);
        }
        SynchronizeMetadata();
        return true;
    }

    /// <summary>The sound of eating what a player fed it; none by default.</summary>
    private protected virtual void PlayEatingSound()
    {
    }

    internal void BreedWith(Animal mate)
    {
        if (!CanBreed || !CanMateWith(mate) || mate.Level != Level || !IsInRange(mate, 3))
            return;

        SpawnChildFromBreeding(mate);
    }

    /// <summary>
    /// Vanilla's <c>Animal.spawnChildFromBreeding</c>: the pair's baby, then <see cref="FinishBreeding"/>. A species
    /// that bears no child itself overrides this.
    /// </summary>
    internal virtual void SpawnChildFromBreeding(Animal mate)
    {
        CreateOffspring(mate);
        FinishBreeding(mate);
    }

    /// <summary>
    /// Vanilla's <c>Animal.finalizeSpawnChildFromBreeding</c>: both parents wait 6000 ticks to breed again and fall out
    /// of love, the hearts show, and experience worth 1 to 7, drawn from this animal's random, drops.
    /// </summary>
    private protected void FinishBreeding(Animal mate)
    {
        Age = mate.Age = 6000;
        LoveTicks = mate.LoveTicks = 0;
        SendEntityEvent(18);
        if (Level.LevelData.GetBooleanRule("mob_drops"))
            DropBreedingExperience(Random.Next(1, 8));
    }

    /// <summary>Drops the experience breeding gives, split into orbs of the usual sizes by default.</summary>
    private protected virtual void DropBreedingExperience(int value) =>
        Level.SpawnExperienceOrbs(Position, (short)value);

    protected virtual IEntity CreateOffspring(Animal mate) =>
        Level.GetNewEntitySpawner().WithEntityType(Type!.Value).AtPosition(Position).AsBaby().Spawn();

    public async override ValueTask TickAsync()
    {
        // TODO obby doesn't properly spawn entities yet
        var closest = HasAi ? null : Level.PlayersInRange((Vector)Position).MinBy(p => VectorD.Distance(Position, p.Position));
        if (closest is not null)
        {
            var closestPosition = new VectorD(closest.Position.X, closest.HeadY, closest.Position.Z);

            var lookAt = closestPosition - Position;

            // Both narrow through int so they wrap into a byte: since .NET 11 a double cast straight to a byte
            // saturates, which would clamp a negative yaw to 0 and a level pitch (256) to 255.
            var yaw = (byte)(int)((Math.Atan2(lookAt.Z, lookAt.X) * (256 / (2 * Math.PI)) - 64) % 256);
            var pitch = (byte)(int)(256 - (Math.Asin(lookAt.Y / lookAt.Magnitude) * (256 / (2 * Math.PI))));

            SetRotation(new Angle(yaw), new Angle(pitch), MovementFlags.OnGround);
            SetHeadRotation(new Angle(yaw));
        }

        await base.TickAsync();
    }
}
