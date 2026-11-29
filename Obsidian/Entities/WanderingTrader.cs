using Obsidian.API.AI;
using Obsidian.Entities.AI;
using Obsidian.Nbt;
using Obsidian.Nbt.Interfaces;

namespace Obsidian.Entities;

[MinecraftEntity("minecraft:wandering_trader")]
public sealed partial class WanderingTrader : AgeableMob
{
    public int DespawnDelay { get; set; } = 48000;
    public Vector? WanderTarget { get; set; }
    public WanderingTrader() => Type = EntityType.WanderingTrader;
    public override void Write(INetStreamWriter writer)
    {
        base.Write(writer);
        writer.WriteEntityMetadataType(AgeableMetadataCount, EntityMetadataType.VarInt);
        writer.WriteVarInt(0); // No unhappy animation is active.
    }

    protected override bool UsesAi => true;
    protected override bool CanDespawn => false;
    protected override string? SoundName => "wandering_trader";
    public override bool IsBaby { get => false; set { } }

    internal override async ValueTask<bool> InteractAsync(IPlayer player, InteractionHand hand)
    {
        if (offers.IsEmpty)
            CreateOffers();
        await MerchantTrading.OpenAsync(this, player, offers, 1, 0, false);
        return true;
    }

    protected override void ConfigureAi(IAiBuilder ai)
    {
        ((Navigator)Navigator!).CanOpenDoors = true;
        ai.Goals.Add(0, "minecraft:float", new FloatGoal(this));
        ai.Goals.Add(1, "minecraft:panic", new PanicGoal(this, 0.5f));
        ai.Goals.Add(1, "minecraft:trader_avoid", new TraderAvoidGoal(this));
        ai.Goals.Add(2, "minecraft:trader_wander", new TraderWanderGoal(this));
        ai.Goals.Add(7, "minecraft:water_avoiding_random_stroll", new WaterAvoidingRandomStrollGoal(this, 0.35f));
        ai.Goals.Add(9, "minecraft:look_at_player", new LookAtPlayerGoal(this, 3));
        ai.Goals.Add(10, "minecraft:random_look_around", new RandomLookAroundGoal(this));
    }

    protected override async ValueTask TickMobAsync()
    {
        await base.TickMobAsync();
        var trading = Level.GetPlayersInRange(Position, 16).Any(player => player.OpenedContainer is MerchantContainer menu && ReferenceEquals(menu.Merchant, this));
        if (!trading && DespawnDelay > 0 && --DespawnDelay == 0)
        {
            await RemoveAsync();
            return;
        }
        if (trading)
        {
            GoalController?.Pause();
            return;
        }
        if (GoalController is GoalSelector { IsPaused: true } goals)
            goals.Resume();
        if (MobBitMask.HasFlag(MobBitmask.NoAi))
            return;
        var night = Level.DayTime is >= 12000 and < 24000;
        if (Invisible == night)
            return;
        if (night)
            AddPotionEffect((int)PotionEffect.Invisibility - 1, 24000);
        else
            RemovePotionEffect((int)PotionEffect.Invisibility - 1);
        PlayMobSound(night ? "disappeared" : "reappeared");
    }

    protected override void WriteAdditionalSave(INbtWriter writer)
    {
        writer.WriteInt("DespawnDelay", DespawnDelay);
        MerchantOffers.Write(writer, offers);
        if (WanderTarget is { } target)
        {
            writer.WriteCompoundStart("WanderTarget");
            writer.WriteInt("X", target.X);
            writer.WriteInt("Y", target.Y);
            writer.WriteInt("Z", target.Z);
            writer.EndCompound();
        }
    }

    protected override void ReadAdditionalSave(NbtCompound tag)
    {
        DespawnDelay = tag.TryGetNumber<int>("DespawnDelay", out var delay) ? delay : 48000;
        offers = MerchantOffers.Read(tag);
        if (tag.TryGetTag<NbtCompound>("WanderTarget", out var target) && target.TryGetNumber<int>("X", out var x) &&
            target.TryGetNumber<int>("Y", out var y) && target.TryGetNumber<int>("Z", out var z))
        {
            WanderTarget = new Vector(x, y, z);
        }
    }
}

internal sealed class TraderAvoidGoal(WanderingTrader trader) : NavigationGoal(trader, 0.5f)
{
    private IEntity? threat;
    private VectorD destination;

    public override bool CanStart()
    {
        threat = trader.GetEntitiesNear(12).Where(entity => entity.Type is EntityType.Zombie or EntityType.Husk or
            EntityType.ZombieVillager or EntityType.Drowned or EntityType.Evoker or EntityType.Vindicator or EntityType.Pillager or
            EntityType.Ravager or EntityType.Zoglin).Where(entity => trader.IsValidTarget(entity) && trader.CanSee(entity))
            .MinBy(entity => (entity.Position - trader.Position).MagnitudeSquared());
        if (threat == null || RandomPosition.Find(trader, 16, threat.Position) is not VectorD point)
            return false;
        destination = point;
        return (point - threat.Position).MagnitudeSquared() > (trader.Position - threat.Position).MagnitudeSquared();
    }

    public override ValueTask StartAsync()
    {
        MoveTo(destination);
        return default;
    }
    public override bool CanContinue() => threat != null && trader.IsValidTarget(threat) && trader.IsInRange(threat, 16) && Navigation.IsNavigating;
}

internal sealed class TraderWanderGoal(WanderingTrader trader) : NavigationGoal(trader, 0.35f)
{
    public override bool CanStart() =>
        trader.WanderTarget is { } target && (trader.Position - (VectorD)target).MagnitudeSquared() > 4;
    public override bool CanContinue() => CanStart();

    public override ValueTask TickAsync()
    {
        if (trader.WanderTarget is { } target)
            MoveTo((VectorD)target);
        return default;
    }
}
