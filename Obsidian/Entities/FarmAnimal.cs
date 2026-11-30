using Obsidian.API.AI;
using Obsidian.API.Inventory;
using Obsidian.Entities.AI;

namespace Obsidian.Entities;

public abstract class FarmAnimal : Animal
{
    protected override bool UsesAi => true;
    /// <summary>The panic goal's speed modifier, as a float; the goal reads it unless the species sets its own.</summary>
    protected virtual float PanicSpeed => 1.25f;

    /// <summary>The tempt goal's speed modifier, as a float; the goal reads it unless the species sets its own.</summary>
    protected virtual float TemptSpeed => 1.25f;

    // The server's species set their speed modifiers here, as doubles like vanilla's.
    private protected virtual double PanicSpeedModifier => PanicSpeed;
    private protected virtual double TemptSpeedModifier => TemptSpeed;

    protected virtual bool UsesFloatGoal => true;

    /// <summary>
    /// The priority of the stroll goal. Looking at players and looking around take the two priorities after it, as
    /// each species' registerGoals in vanilla lays them out.
    /// </summary>
    protected virtual int StrollPriority => 6;
    protected override bool CanEat(ItemStack? item) => item is { Count: > 0, Holder.Id: ItemIds.Wheat };
    protected override int GetExperienceReward() => IsBaby ? 0 : Random.Next(1, 4);

    protected override void ConfigureAi(IAiBuilder ai)
    {
        if (UsesFloatGoal) ai.Goals.Add(0, "minecraft:float", new FloatGoal(this));
        ai.Goals.Add(1, "minecraft:panic", new PanicGoal(this, PanicSpeedModifier));
        ai.Goals.Add(2, "minecraft:breed", new BreedGoal(this));
        ai.Goals.Add(3, "minecraft:tempt", new TemptGoal(this, CanEat, TemptSpeedModifier));
        ai.Goals.Add(4, "minecraft:follow_parent", new FollowParentGoal(this));
        var stroll = RandomStrollGoal.ForAnimal(this);
        var strollId = stroll switch
        {
            WaterAvoidingRandomStrollGoal => "minecraft:water_avoiding_random_stroll",
            TurtleRandomStrollGoal => "minecraft:turtle_random_stroll",
            _ => "minecraft:random_stroll"
        };
        ai.Goals.Add(StrollPriority, strollId, stroll);
        ai.Goals.Add(StrollPriority + 1, "minecraft:look_at_player", new LookAtPlayerGoal(this, 6));
        ai.Goals.Add(StrollPriority + 2, "minecraft:random_look_around", new RandomLookAroundGoal(this));
    }

    protected ValueTask GiveInteractionItemAsync(IPlayer player, InteractionHand hand, Item result) =>
        GiveInteractionItemAsync(player, hand, ItemsRegistry.GetSingleItem(result));

    protected async ValueTask GiveInteractionItemAsync(IPlayer player, InteractionHand hand, ItemStack item)
    {
        var slot = hand == InteractionHand.OffHand ? 45 : player.CurrentHeldItemSlot;
        var held = player.Inventory.GetItem(slot);
        if (held is not { Count: > 0 })
            return;
        if (player.GameMode != GameMode.Creative && held.Count == 1)
        {
            player.Inventory.SetItem(slot, item);
        }
        else
        {
            if (player.GameMode != GameMode.Creative)
                player.Inventory.RemoveItem(slot, 1);
            var addedSlot = player.Inventory.AddItem(item);
            if (addedSlot < 0)
                DropItem(item);
            else
                await player.SendInventorySlotAsync(addedSlot);
        }
        await player.SendInventorySlotAsync(slot);
    }

    protected int GetFarmVariant()
    {
        var (x, z) = Position.ToChunkCoord();
        if (Level is not Obsidian.WorldData.AbstractLevel level || level.GetLoadedChunk(x, z) is not { } chunk)
            return 1;
        var biome = chunk.GetBiome((int)Position.X, (int)Position.Y, (int)Position.Z);
        // A chunk without loaded biome data has no cold or warm biome, so it gets the temperate variant.
        if (biome is null)
            return 1;

        return TagsRegistry.Worldgen.Biome.SpawnsColdVariantFarmAnimals.Entries.Contains(biome.Id) ? 0 :
            TagsRegistry.Worldgen.Biome.SpawnsWarmVariantFarmAnimals.Entries.Contains(biome.Id) ? 2 : 1;
    }
}
