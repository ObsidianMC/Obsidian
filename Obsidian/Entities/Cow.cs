namespace Obsidian.Entities;

[MinecraftEntity("minecraft:cow")]
public partial class Cow : FarmAnimal
{
    public int SoundVariant { get; set; }

    public Cow() => Type = EntityType.Cow;
    public int Variant { get; set; } = 1;
    protected override string? SoundName => "cow";

    // Vanilla's AbstractCow panics at 2.0, which cows and mooshrooms share.
    private protected override double PanicSpeedModifier => 2;

    // Vanilla's AbstractCow strolls at 5, with nothing between following its parent and strolling.
    protected override int StrollPriority => 5;

    protected override void FinalizeSpawn() => Variant = GetFarmVariant();

    internal override async ValueTask<bool> FeedAsync(IPlayer player, InteractionHand hand)
    {
        if (!CanInteract(player))
            return false;
        var held = hand == InteractionHand.OffHand ? player.GetOffHandItem() : player.GetHeldItem();
        if (!IsBaby && held is { Count: > 0, Holder.Id: ItemIds.Bucket })
        {
            await GiveInteractionItemAsync(player, hand, ItemsRegistry.MilkBucket);
            return true;
        }

        return await base.FeedAsync(player, hand);
    }

    protected bool CanInteract(IPlayer player) => Alive && !IsRemoved && player.Health > 0 && player.Level == Level &&
        player.GameMode != GameMode.Spectator && IsInRange(player, 4) && CanSee(player);

    protected override IEntity CreateOffspring(Animal mate)
    {
        var child = (Cow)base.CreateOffspring(mate);
        child.Variant = Random.Next(2) == 0 ? Variant : ((Cow)mate).Variant;
        child.SynchronizeMetadata();
        return child;
    }

    protected override ValueTask OnDeathAsync(IEntity source)
    {
        this.DropVanillaLoot(source);
        return default;
    }

    public override void Write(INetStreamWriter writer)
    {
        base.Write(writer);
        if (Type == EntityType.Cow)
        {
            writer.WriteEntityMetadataType(AgeableMetadataCount, EntityMetadataType.CowVariant);
            writer.WriteVarInt(Variant);
            writer.WriteEntityMetadataType(AgeableMetadataCount + 1, EntityMetadataType.CowSoundVariant);
            writer.WriteVarInt(SoundVariant);
        }
    }
}
