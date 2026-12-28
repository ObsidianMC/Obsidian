using Obsidian.API.Registry.Codecs.Biomes;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.Entities.Factories;
using Obsidian.WorldData;

namespace Obsidian.Entities;

[MinecraftEntity("minecraft:cow")]
public partial class Cow : FarmAnimal
{
    public int SoundVariant { get; set; }

    public Cow() => Type = EntityType.Cow;
    public int Variant { get; set; } = 1;
    protected override string? SoundName => Type == EntityType.Cow && SoundVariant == 1 ? "cow_moody" : "cow";

    // Vanilla's AbstractCow panics at 2.0, which cows and mooshrooms share.
    private protected override double PanicSpeedModifier => 2;

    // Vanilla's AbstractCow strolls at 5, with nothing between following its parent and strolling.
    protected override int StrollPriority => 5;

    protected override void FinalizeSpawn()
    {
        if (Level is not AbstractLevel level)
            return;

        // In vanilla, MushroomCow inherits the base finalizer from AbstractCow, bypassing Cow's variants.
        var drawsVariants = Type == EntityType.Cow;
        var biome = drawsVariants ? this.CoatBiome(level) : null;
        var random = level.GrowthRandom;
        (double FollowBonus, bool LeftHanded) draws;
        lock (random)
        {
            if (drawsVariants)
            {
                Variant = SelectCoat(biome, random);
                SoundVariant = random.NextInt(2);
            }

            draws = DrawMobSpawn(random);
        }

        ApplyMobSpawnDraws(draws);
    }

    private BiomeCodec? CoatBiome(AbstractLevel level)
    {
        var (x, z) = Position.ToChunkCoord();
        var chunk = level.GetLoadedChunk(x, z);
        var cell = (Vector)Position.Floor();
        return chunk is null ? null : level.BiomeAt(chunk, cell.X, cell.Y, cell.Z);
    }

    private static int SelectCoat(BiomeCodec? biome, IRandomSource random)
    {
        var cold = biome is not null && TagsRegistry.Worldgen.Biome.SpawnsColdVariantFarmAnimals.Entries.Contains(biome.Id);
        var warm = biome is not null && TagsRegistry.Worldgen.Biome.SpawnsWarmVariantFarmAnimals.Entries.Contains(biome.Id);

        // VariantUtils picks uniformly among the highest-priority matching entries, even when there is only one.
        var choice = random.NextInt(cold && warm ? 2 : 1);
        return (cold, warm, choice) switch
        {
            (true, _, 0) => 0,
            (_, true, _) => 2,
            _ => 1
        };
    }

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
        player.GameMode != GameMode.Spectator;

    protected override IEntity CreateOffspring(Animal mate)
    {
        // Cow and MushroomCow create their offspring with BREEDING and skip COMMAND spawn finalization.
        var child = (Cow)EntitySpawner.Create(Type!.Value, Level);
        child.EntityId = Server.GetNextEntityId();
        child.Position = Position;
        child.IsBaby = true;
        child.InitializeAi(finalizeSpawn: false);
        child.Variant = Random.Next(2) == 0 ? Variant : ((Cow)mate).Variant;
        return Level.SpawnEntity(child);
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
