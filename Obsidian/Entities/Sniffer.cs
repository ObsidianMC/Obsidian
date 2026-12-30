using Obsidian.API.AI;
using Obsidian.API.Inventory;
using Obsidian.Entities.AI;
using Obsidian.Entities.AI.Brain;
using Obsidian.WorldData;

namespace Obsidian.Entities;

/// <summary>What a sniffer is doing, by the ids its metadata sends.</summary>
internal enum SnifferState
{
    Idling,
    FeelingHappy,
    Scenting,
    Sniffing,
    Searching,
    Digging,
    Rising,
}

[MinecraftEntity("minecraft:sniffer")]
public sealed partial class Sniffer : FarmAnimal
{
    public Sniffer()
    {
        Type = EntityType.Sniffer;

        // Vanilla's Sniffer constructor keeps its paths out of these.
        SetPathfindingMalus(PathType.WATER, -1);
        SetPathfindingMalus(PathType.ON_TOP_OF_POWDER_SNOW, -1);
        SetPathfindingMalus(PathType.DAMAGE_CAUTIOUS, -1);
    }

    // Vanilla's Sniffer.getAmbientSound: its idle sound, none while searching or digging.
    protected internal override string? AmbientSound =>
        State is SnifferState.Searching or SnifferState.Digging ? null : "minecraft:entity.sniffer.idle";

    // Vanilla's Sniffer.getMaxHeadYRot.
    internal override int MaxHeadYawOffset => 50;

    // Vanilla's sniffer type sets its eye height, 0.6 of its height, and scales it with its size.
    internal override float EyeHeight => 1.05f * DimensionScale * AttributeScale;

    internal SnifferState State { get; private set; }

    /// <summary>The entity tick a dig drops its seed at. It keeps its last value when the dig ends.</summary>
    internal int DropSeedAt { get; private set; }

    protected override int StartingBabyAge => -48000;

    protected override string? SoundName => "sniffer";

    private protected override bool KeepsExactFollowRange => true;

    protected override bool CanEat(ItemStack? item) =>
        item is { Count: > 0, Holder.Id: ItemIds.TorchflowerSeeds };

    internal bool IsFood(ItemStack? stack) => CanEat(stack);

    protected override void ConfigureAi(IAiBuilder ai)
    {
        NavigationBackend.CanFloat = true;
        Brain = SnifferAi.CreateBrain(this);
    }

    private protected override void UpdateBrainActivity(MobBrain brain) => SnifferAi.UpdateActivity(brain);

    protected override void FinalizeSpawn()
    {
        if (Level is not AbstractLevel level)
            return;

        var random = level.GrowthRandom;
        (double FollowBonus, bool LeftHanded) draws;
        lock (random)
        {
            draws = DrawMobSpawn(random);
        }

        ApplyMobSpawnDraws(draws);
    }

    protected override IEntity CreateOffspring(Animal mate)
    {
        var egg = new ItemEntity
        {
            Level = Level,
            EntityId = Server.GetNextEntityId(),
            Position = Position,
            Item = ItemsRegistry.GetSingleItem(ItemsRegistry.SnifferEgg),
            CanPickup = false
        };
        Level.SpawnEntity(egg);
        return egg;
    }

    /// <summary>
    /// Changes what the sniffer is doing, with the sound that starts it. Digging's own entry (its drop tick, size and
    /// entity event) isn't handled here yet.
    /// </summary>
    internal void TransitionTo(SnifferState state)
    {
        switch (state)
        {
            case SnifferState.FeelingHappy:
                PlaySound("minecraft:entity.sniffer.happy");
                break;
            case SnifferState.Scenting:
                PlaySound("minecraft:entity.sniffer.scenting", 1, IsBaby ? 1.3f : 1);
                break;
            case SnifferState.Sniffing:
                PlaySound("minecraft:entity.sniffer.sniffing");
                break;
            case SnifferState.Rising:
                PlaySound("minecraft:entity.sniffer.digging_stop");
                break;
        }

        if (State == state)
            return;

        State = state;
        SynchronizeMetadata();
    }

    public override void Write(INetStreamWriter writer)
    {
        base.Write(writer);
        writer.WriteEntityMetadataType(AgeableMetadataCount, EntityMetadataType.SnifferState);
        writer.WriteVarInt((int)State);
        writer.WriteEntityMetadataType(AgeableMetadataCount + 1, EntityMetadataType.VarInt);
        writer.WriteVarInt(DropSeedAt);
    }
}
