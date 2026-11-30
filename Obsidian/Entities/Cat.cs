using Obsidian.API.AI;
using Obsidian.API.Inventory;
using Obsidian.Entities.AI;
using Obsidian.WorldData;

namespace Obsidian.Entities;

[MinecraftEntity("minecraft:cat")]
public sealed partial class Cat : Animal
{
    public int SoundVariant { get; set; }

    internal static readonly string[] VariantNames = ["all_black", "black", "british_shorthair", "calico", "jellie", "persian",
        "ragdoll", "red", "siamese", "tabby", "white"];
    internal static readonly string[] DyeNames = ["white", "orange", "magenta", "light_blue", "yellow", "lime", "pink", "gray",
        "light_gray", "cyan", "purple", "blue", "brown", "green", "red", "black"];
    private int variant;
    private byte collarColor = 14;
    public Cat() => Type = EntityType.Cat;
    public Guid Owner { get; set; }
    public bool Tamed => Owner != Guid.Empty;
    public bool OrderedToSit { get; set; }
    internal bool IsSitting { get; set; }
    internal bool IsLying { get; private set; }
    internal bool IsRelaxing { get; private set; }
    internal void SetResting(bool lying, bool relaxing)
    {
        if (IsLying == lying && IsRelaxing == relaxing) return;
        IsLying = lying;
        IsRelaxing = relaxing;
        SynchronizeMetadata();
    }
    public int Variant
    {
        get => variant;
        set => variant = (uint)value < VariantNames.Length ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }
    public byte CollarColor
    {
        get => collarColor;
        set => collarColor = value < DyeNames.Length ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }
    protected override bool UsesAi => true;
    protected override string? SoundName => "cat";
    protected override bool CanEat(ItemStack? item) =>
        item is { Count: > 0, Holder.Id: ItemIds.Cod or ItemIds.Salmon };
    protected override int GetExperienceReward() => IsBaby ? 0 : Random.Next(1, 4);
    protected override void FinalizeSpawn() => Variant = Random.Next(VariantNames.Length);

    // Vanilla's CatTemptGoal.selectedPlayer: the tempting player whose sudden moves don't scare the cat.
    private IPlayer? temptPickedPlayer;

    // Vanilla's CatTemptGoal.tick, after following the player: picks that player with a chance of one in 300 when it
    // has none, or else drops its pick with a chance of one in 250 (reducedTickDelay of 600 and 500: the goal ticks
    // every other tick).
    private void PickTemptingPlayer(IPlayer player)
    {
        if (temptPickedPlayer is null && Random.Next(300) == 0)
            temptPickedPlayer = player;
        else if (Random.Next(250) == 0)
            temptPickedPlayer = null;
    }

    protected override void ConfigureAi(IAiBuilder ai)
    {
        ai.Goals.Add(0, "minecraft:float", new FloatGoal(this));
        // Vanilla's TamableAnimalPanicGoal(1.5) at 1, ahead of sitting when ordered to at 2.
        ai.Goals.Add(1, "minecraft:panic", new PanicGoal(this, 1.5));
        ai.Goals.Add(2, "minecraft:cat_sit", new CatSitGoal(this));
        ai.Goals.Add(3, "minecraft:cat_relax_on_owner", new CatRelaxOnOwnerGoal(this));
        // Vanilla's CatTemptGoal: only an untamed cat is tempted, and sudden moves scare it off, except from the
        // player it picked.
        var tempt = new TemptGoal(this, CanEat, 0.6)
        {
            CanScare = player => !ReferenceEquals(player, temptPickedPlayer),
            Allowed = () => !Tamed,
            Ticked = PickTemptingPlayer
        };
        ai.Goals.Add(3, "minecraft:tempt", tempt);
        ai.Goals.Add(4, "minecraft:breed", new BreedGoal(this));
        ai.Goals.Add(
            5,
            "minecraft:avoid_entity",
            new AvoidEntityGoal(this, entity => !Tamed && entity is IPlayer player &&
                player.GameMode is not GameMode.Creative and not GameMode.Spectator &&
                !CanEat(player.GetHeldItem()) && !CanEat(player.GetOffHandItem()), 16, 1.33));
        ai.Goals.Add(6, "minecraft:cat_follow_owner", new CatFollowOwnerGoal(this));
        ai.Goals.Add(7, "minecraft:follow_parent", new FollowParentGoal(this));
        ai.Goals.Add(8, "minecraft:water_avoiding_random_stroll",
            new WaterAvoidingRandomStrollGoal(this, 0.8, 1.0000001E-5f));
        ai.Goals.Add(9, "minecraft:look_at_player", new LookAtPlayerGoal(this, 6));
        ai.Goals.Add(10, "minecraft:random_look_around", new RandomLookAroundGoal(this));
    }

    internal override async ValueTask<bool> FeedAsync(IPlayer player, InteractionHand hand)
    {
        if (!Alive || IsRemoved || player.Health <= 0 || player.Level != Level || player.GameMode == GameMode.Spectator ||
            !IsInRange(player, 3) || !CanSee(player))
        {
            return false;
        }

        var item = hand == InteractionHand.OffHand ? player.GetOffHandItem() : player.GetHeldItem();
        if (CanEat(item))
        {
            if (!Tamed)
            {
                await ConsumeInteractionItemAsync(player, hand);
                if (Random.Next(3) == 0)
                {
                    Owner = player.Uuid;
                    PersistenceRequired = true;
                    OrderedToSit = true;
                }
                SendEntityEvent(Tamed ? (byte)7 : (byte)6);
                SynchronizeMetadata();
                return true;
            }
            if (Health < GetAttributeValue("minecraft:generic.max_health"))
            {
                Health = Math.Min(GetAttributeValue("minecraft:generic.max_health"), Health + 2);
                await ConsumeInteractionItemAsync(player, hand);
                SynchronizeMetadata();
                return true;
            }
            if (IsBaby || Age == 0 && LoveTicks == 0)
            {
                OrderedToSit = false;
                return await base.FeedAsync(player, hand);
            }
        }
        if (!Tamed || Owner != player.Uuid)
            return false;
        if (item is { Count: > 0 })
        {
            var color = Array.FindIndex(DyeNames, name => item.Holder.UnlocalizedName == $"minecraft:{name}_dye");
            if (color >= 0)
            {
                // Vanilla's cat takes the interaction anyway (it sits down or stands up).
                if (color == CollarColor)
                    return true;
                CollarColor = (byte)color;
                await ConsumeInteractionItemAsync(player, hand);
                SynchronizeMetadata();
                return true;
            }
        }
        if (await AgeLocks.TryToggleAsync(this, player, hand))
            return true;

        OrderedToSit = !OrderedToSit;
        if (OrderedToSit)
            (Navigator as Navigator)?.Stop();
        SynchronizeMetadata();
        return true;
    }

    protected override ValueTask OnHurtAsync(IEntity source)
    {
        OrderedToSit = false;
        return default;
    }

    protected override IEntity CreateOffspring(Animal mate)
    {
        var child = (Cat)base.CreateOffspring(mate);
        child.Owner = Owner;
        child.PersistenceRequired = Tamed;
        child.Variant = Random.Next(2) == 0 ? Variant : ((Cat)mate).Variant;
        child.CollarColor = CollarColor;
        child.SynchronizeMetadata();
        return child;
    }

    public override void Write(INetStreamWriter writer)
    {
        base.Write(writer);
        writer.WriteEntityMetadataType(AgeableMetadataCount, EntityMetadataType.Byte);
        writer.WriteByte((byte)((Tamed ? 4 : 0) | (IsSitting ? 1 : 0)));
        writer.WriteEntityMetadataType(AgeableMetadataCount + 1, EntityMetadataType.OptionalLivingEntityReference);
        writer.WriteOptional(Tamed ? (Guid?)Owner : null);
        writer.WriteEntityMetadataType(AgeableMetadataCount + 2, EntityMetadataType.CatVariant);
        writer.WriteVarInt(Variant);
        writer.WriteEntityMetadataType(AgeableMetadataCount + 3, EntityMetadataType.Boolean);
        writer.WriteBoolean(IsLying);
        writer.WriteEntityMetadataType(AgeableMetadataCount + 4, EntityMetadataType.Boolean);
        writer.WriteBoolean(IsRelaxing);
        writer.WriteEntityMetadataType(AgeableMetadataCount + 5, EntityMetadataType.VarInt);
        writer.WriteVarInt(CollarColor);
        writer.WriteEntityMetadataType(AgeableMetadataCount + 6, EntityMetadataType.CatSoundVariant);
        writer.WriteVarInt(SoundVariant);
    }
}

internal sealed class CatSitGoal(Cat cat) : Goal
{
    public override GoalControls Controls => GoalControls.Move | GoalControls.Jump;
    public override bool CanStart() => cat.Tamed && cat.OrderedToSit && !cat.InWater &&
        cat.MovementFlags.HasFlag(MovementFlags.OnGround);
    public override ValueTask StartAsync()
    {
        var navigation = (Navigator)cat.Navigator!;
        navigation.Stop();
        navigation.IsPaused = true;
        cat.IsSitting = true;
        cat.SynchronizeMetadata();
        return default;
    }
    public override void Stop()
    {
        var navigation = (Navigator)cat.Navigator!;
        navigation.Stop();
        navigation.IsPaused = false;
        cat.IsSitting = false;
        cat.SynchronizeMetadata();
    }
}

internal sealed class CatFollowOwnerGoal(Cat cat) : NavigationGoal(cat, 1)
{
    private IPlayer? owner;
    private long nextPathTick;
    public override GoalControls Controls => GoalControls.Move | GoalControls.Look;
    public override bool CanStart()
    {
        if (!cat.Tamed || cat.OrderedToSit)
            return false;
        owner = cat.Level.Players.Values.FirstOrDefault(player => player.Uuid == cat.Owner && player.Health > 0 &&
            player.GameMode != GameMode.Spectator);
        return owner != null && (owner.Position - cat.Position).MagnitudeSquared() >= 100;
    }
    public override bool CanContinue() => owner != null && owner.Level == cat.Level && owner.Health > 0 &&
        owner.GameMode != GameMode.Spectator && owner.Uuid == cat.Owner && cat.Tamed && !cat.OrderedToSit &&
        (owner.Position - cat.Position).MagnitudeSquared() > 25 && Navigation.IsNavigating;
    public override ValueTask StartAsync()
    {
        nextPathTick = cat.AiTick;
        return default;
    }
    public override ValueTask TickAsync()
    {
        var teleport = (owner!.Position - cat.Position).MagnitudeSquared() >= 144;
        if (!teleport) cat.LookControl.LookAt(owner);
        if (cat.AiTick >= nextPathTick)
        {
            nextPathTick = cat.AiTick + 10;
            if (teleport) TryTeleport();
            else MoveTo(owner);
        }
        return default;
    }
    private void TryTeleport()
    {
        if (cat.Level is not AbstractLevel level) return;
        var origin = (Vector)owner!.Position.Floor();
        var evaluator = new WalkNodeEvaluator(cat.PathBody);
        for (var attempt = 0; attempt < 10; attempt++)
        {
            var x = cat.Random.Next(-3, 4);
            var z = cat.Random.Next(-3, 4);
            if (Math.Abs(x) < 2 && Math.Abs(z) < 2) continue;
            var point = origin + new Vector(x, cat.Random.Next(-1, 2), z);
            var floor = cat.Terrain.GetBlock(point - Vector.Up);
            var destination = new VectorD(point.X + 0.5, point.Y, point.Z + 0.5);
            var bounds = cat.Dimension.CreateBBFromPosition(destination);
            if (floor == null || TagsRegistry.Block.Leaves.Entries.Contains(floor.RegistryId) ||
                evaluator.FindGround(point.X, point.Z, point.Y) is not { } ground || ground.Y != point.Y ||
                evaluator.GetCost(destination) != 0 || !cat.Terrain.IsFree(bounds) || !cat.Terrain.IsFreeOfFluid(bounds) ||
                !level.TryMoveEntity(cat, cat.Position, destination))
            {
                continue;
            }

            cat.CompleteTeleport(destination);
            Navigation.Stop();
            return;
        }
    }
    public override void Stop()
    {
        base.Stop();
        owner = null;
    }
}

internal sealed class CatRelaxOnOwnerGoal(Cat cat) : NavigationGoal(cat, 1.1)
{
    private IPlayer? owner;
    private Vector goal;
    private int onBedTicks;
    public override GoalControls Controls => GoalControls.None;
    public override bool CanStart()
    {
        if (!cat.Tamed || cat.OrderedToSit) return false;
        owner = cat.Level.Players.Values.FirstOrDefault(player => player.Uuid == cat.Owner);
        if (owner == null || !owner.Sleeping || (owner.Position - cat.Position).MagnitudeSquared() > 100) return false;
        var position = (Vector)owner.Position.Floor();
        var bed = cat.Terrain.GetBlock(position);
        if (bed == null || !TagsRegistry.Block.Beds.Entries.Contains(bed.RegistryId)) return false;
        goal = position + (bed.GetProperty("facing") switch
        {
            "north" => new Vector(0, 0, 1),
            "south" => new Vector(0, 0, -1),
            "west" => new Vector(1, 0, 0),
            "east" => new Vector(-1, 0, 0),
            _ => Vector.Zero
        });
        return !SpaceIsOccupied();
    }
    private bool SpaceIsOccupied() => cat.GetEntitiesNear(16).OfType<Cat>().Any(other => other != cat &&
        (other.IsLying || other.IsRelaxing) && other.BoundingBox.Max.X > goal.X - 2 && other.BoundingBox.Min.X < goal.X + 3 &&
        other.BoundingBox.Max.Y > goal.Y - 2 && other.BoundingBox.Min.Y < goal.Y + 3 &&
        other.BoundingBox.Max.Z > goal.Z - 2 && other.BoundingBox.Min.Z < goal.Z + 3);
    public override bool CanContinue() => cat.Tamed && !cat.OrderedToSit && owner is { Sleeping: true } &&
        owner.Level == cat.Level && owner.Uuid == cat.Owner && !SpaceIsOccupied();
    public override ValueTask StartAsync()
    {
        cat.IsSitting = false;
        cat.SynchronizeMetadata();
        MoveTo(new VectorD(goal.X, goal.Y, goal.Z));
        return default;
    }
    public override ValueTask TickAsync()
    {
        cat.IsSitting = false;
        MoveTo(new VectorD(goal.X, goal.Y, goal.Z));
        if ((owner!.Position - cat.Position).MagnitudeSquared() < 2.5)
        {
            if (++onBedTicks > 8)
            {
                cat.SetResting(true, false);
            }
            else
            {
                cat.LookControl.LookAt(owner);
                cat.SetResting(cat.IsLying, true);
            }
        }
        else
        {
            cat.SetResting(false, cat.IsRelaxing);
        }

        return default;
    }
    public override void Stop()
    {
        cat.SetResting(false, false);
        onBedTicks = 0;
        owner = null;
        base.Stop();
    }
}
