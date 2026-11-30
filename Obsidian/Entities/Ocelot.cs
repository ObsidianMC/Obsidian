using Obsidian.API.AI;
using Obsidian.API.Inventory;
using Obsidian.Entities.AI;

namespace Obsidian.Entities;

[MinecraftEntity("minecraft:ocelot")]
public sealed partial class Ocelot : Animal
{
    public Ocelot() => Type = EntityType.Ocelot;
    public bool Trusting { get; set; }
    protected override bool UsesAi => true;
    protected override string? SoundName => "ocelot";
    protected internal override float AttackDamage => 3;
    protected override bool CanEat(ItemStack? item) =>
        item is { Count: > 0, Holder.Id: ItemIds.Cod or ItemIds.Salmon };
    protected override int GetExperienceReward() => IsBaby ? 0 : Random.Next(1, 4);

    protected override void ConfigureAi(IAiBuilder ai)
    {
        ai.Goals.Add(0, "minecraft:float", new FloatGoal(this));
        ai.Goals.Add(1, "minecraft:panic", new PanicGoal(this, 1.33));
        // Vanilla's OcelotTemptGoal: sudden moves scare the ocelot off until it trusts players.
        ai.Goals.Add(2, "minecraft:tempt", new TemptGoal(this, CanEat, 0.6) { CanScare = _ => !Trusting });
        ai.Goals.Add(3, "minecraft:breed", new BreedGoal(this));
        ai.Goals.Add(
            4,
            "minecraft:avoid_entity",
            new AvoidEntityGoal(this, entity => !Trusting && entity is IPlayer player &&
                player.GameMode is not GameMode.Creative and not GameMode.Spectator &&
                !CanEat(player.GetHeldItem()) && !CanEat(player.GetOffHandItem()), 16, 1.33));
        ai.Goals.Add(5, "minecraft:melee_attack", new MeleeAttackGoal(this, 1.2));
        ai.Goals.Add(6, "minecraft:follow_parent", new FollowParentGoal(this));
        ai.Goals.Add(7, "minecraft:water_avoiding_random_stroll",
            new WaterAvoidingRandomStrollGoal(this, 0.8, 1.0000001E-5f));
        ai.Goals.Add(8, "minecraft:look_at_player", new LookAtPlayerGoal(this, 6));
        ai.Goals.Add(9, "minecraft:random_look_around", new RandomLookAroundGoal(this));
        ai.TargetGoals.Add(
            1,
            "minecraft:nearest_attackable_target",
            new NearestAttackableTargetGoal(this, entity => entity.Type == EntityType.Chicken));
    }

    internal override async ValueTask<bool> FeedAsync(IPlayer player, InteractionHand hand)
    {
        if (!Alive || IsRemoved || player.Health <= 0 || player.Level != Level || player.GameMode == GameMode.Spectator ||
            !IsInRange(player, 3) || !CanSee(player))
        {
            return false;
        }

        var item = hand == InteractionHand.OffHand ? player.GetOffHandItem() : player.GetHeldItem();
        if (!Trusting && CanEat(item))
        {
            await ConsumeInteractionItemAsync(player, hand);
            Trusting = Random.Next(3) == 0;
            if (Trusting)
                PersistenceRequired = true;
            SendEntityEvent(Trusting ? (byte)41 : (byte)40);
            SynchronizeMetadata();
            return true;
        }
        return await base.FeedAsync(player, hand);
    }

    public override void Write(INetStreamWriter writer)
    {
        base.Write(writer);
        writer.WriteEntityMetadataType(AgeableMetadataCount, EntityMetadataType.Boolean);
        writer.WriteBoolean(Trusting);
    }
}
