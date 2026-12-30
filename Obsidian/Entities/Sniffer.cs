using Obsidian.API.AI;
using Obsidian.API.Inventory;
using Obsidian.Entities.AI;
using Obsidian.Entities.AI.Brain;
using Obsidian.Net.Packets.Play.Clientbound;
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

    // Vanilla's Sniffer.canMate: neither of the pair may be busy with a scent or a dig.
    internal override bool CanMateWith(Animal mate) =>
        mate is Sniffer partner && IsFreeToMate(State) && IsFreeToMate(partner.State) && base.CanMateWith(mate);

    private static bool IsFreeToMate(SnifferState state) =>
        state is SnifferState.Idling or SnifferState.Scenting or SnifferState.FeelingHappy;

    // Vanilla's Animal.mobInteract makes the eating sound, and Sniffer.mobInteract makes it again.
    internal override async ValueTask<bool> FeedInReachAsync(IPlayer player, InteractionHand hand)
    {
        var fed = await base.FeedInReachAsync(player, hand);
        if (fed)
            PlayEatingSound();

        return fed;
    }

    // Vanilla draws the pitch from the level's random, then the sound's seed.
    private protected override void PlayEatingSound()
    {
        if (Level is not AbstractLevel level)
            return;

        var random = level.GrowthRandom;
        float roll;
        lock (random)
        {
            roll = random.NextFloat();
        }

        var packet = new SoundEntityPacket
        {
            EntityId = EntityId,
            SoundLocation = "minecraft:entity.sniffer.eat",
            Category = SoundCategory.Neutral,
            Volume = 1,
            Pitch = roll * (1.2f - 0.8f) + 0.8f,
            Seed = level.NextSoundSeed()
        };
        level.PacketBroadcaster.QueuePacketToLevelInRange(level, Position, packet);
    }

    // Vanilla's Sniffer.spawnChildFromBreeding: an egg to pick up instead of a baby. It's made before the experience
    // and joins the level after it and the plop, which decides the entity ids and the draws' order.
    internal override void SpawnChildFromBreeding(Animal mate)
    {
        if (Level is not AbstractLevel level)
            return;

        var egg = ItemEntity.CreateDropAt(level, Position, ItemsRegistry.GetSingleItem(ItemsRegistry.SnifferEgg));
        FinishBreeding(mate);

        var pitch = (Random.NextSingle() - Random.NextSingle()) * 0.2f + 0.5f;
        PlaySound("minecraft:block.sniffer_egg.plop", 1, pitch);
        ItemEntity.PublishDrop(egg);
    }

    // Vanilla drops breeding experience as one orb of the whole value, pushed as its own random draws.
    private protected override void DropBreedingExperience(int value)
    {
        if (Level is not AbstractLevel level)
            return;

        var orb = new ExperienceOrb
        {
            Level = level,
            EntityId = Server.GetNextEntityId(),
            Position = Position,
            Value = value
        };

        var random = level.CreateEntityRandom(orb);
        orb.Yaw = random.NextFloat() * 360;
        var x = (random.NextDouble() * 0.2 - 0.1) * 2;
        var y = random.NextDouble() * 0.2 * 2;
        var z = (random.NextDouble() * 0.2 - 0.1) * 2;
        orb.Motion = new VectorD(x, y, z);
        level.TrySpawnEntity(orb, hostOwned: true);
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
