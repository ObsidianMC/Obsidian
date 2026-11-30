using Obsidian.API.AI;
using Obsidian.WorldData;
using Obsidian.API.Inventory;
using Obsidian.Entities.AI;

namespace Obsidian.Entities;

[MinecraftEntity("minecraft:creeper")]
public sealed partial class Creeper : PathfinderMob
{
    // Vanilla's creeper makes no ambient sound.
    protected internal override string? AmbientSound => null;

    internal override float GetWalkTargetValue(Vector position) =>
        -WalkLightValue(position);

    public Creeper() => Type = EntityType.Creeper;
    public bool Powered { get; set; }
    public bool Ignited { get; set; }
    public int Fuse { get; set; } = 30;
    public int ExplosionRadius { get; set; } = 3;
    public int FuseTicks { get; internal set; }
    public int Swell { get; private set; } = -1;
    protected override bool UsesAi => true;
    protected override string? SoundName => "creeper";
    protected override SoundCategory MobSoundCategory => SoundCategory.Hostile;
    protected override int GetExperienceReward() => 5;

    protected override void ConfigureAi(IAiBuilder ai)
    {
        ai.Goals.Add(1, "minecraft:float", new FloatGoal(this));
        ai.Goals.Add(2, "minecraft:creeper_swell", new CreeperSwellGoal(this));
        ai.Goals.Add(
            3,
            "minecraft:avoid_entity",
            new AvoidEntityGoal(this, entity => entity.Type is EntityType.Ocelot, 6, 1, 1.2));
        ai.Goals.Add(
            3,
            "minecraft:avoid_entity_cat",
            new AvoidEntityGoal(this, entity => entity.Type is EntityType.Cat, 6, 1, 1.2));
        ai.Goals.Add(4, "minecraft:melee_attack", new MeleeAttackGoal(this));
        ai.Goals.Add(5, "minecraft:water_avoiding_random_stroll", new WaterAvoidingRandomStrollGoal(this, 0.8));
        ai.Goals.Add(6, "minecraft:look_at_player", new LookAtPlayerGoal(this, 8));
        ai.Goals.Add(6, "minecraft:random_look_around", new RandomLookAroundGoal(this));
        ai.TargetGoals.Add(
            1,
            "minecraft:nearest_attackable_target",
            new NearestAttackableTargetGoal(this, entity => entity is IPlayer));
        // Vanilla's Creeper.registerGoals: HurtByTargetGoal, alerting no one.
        ai.TargetGoals.Add(2, "minecraft:hurt_by_target", new HurtByTargetGoal(this));
    }

    protected internal override ValueTask PerformMeleeAttackAsync(IEntity target) => default;

    // Vanilla's Creeper.thunderHit: struck like anything living, then charged.
    internal override async ValueTask ThunderHitAsync(LightningBolt bolt)
    {
        await base.ThunderHitAsync(bolt);
        Powered = true;
        SynchronizeMetadata();
    }

    internal override async ValueTask<bool> InteractAsync(IPlayer player, InteractionHand hand)
    {
        if (!Alive || IsRemoved || player.Level != Level || player.Health <= 0 || player.GameMode == GameMode.Spectator ||
            !IsInRange(player, 4) || !CanSee(player))
        {
            return false;
        }

        var held = hand == InteractionHand.OffHand ? player.GetOffHandItem() : player.GetHeldItem();
        if (held is not { Count: > 0 } || held.Holder.Id is not ItemIds.FlintAndSteel and not ItemIds.FireCharge)
            return false;
        Ignited = true;
        SynchronizeMetadata();
        if (held.Is(ItemsRegistry.FlintAndSteel))
        {
            await DamageInteractionToolAsync(player, hand);
        }
        else if (player.GameMode != GameMode.Creative)
        {
            player.Inventory.RemoveItem(hand == InteractionHand.OffHand ? 45 : player.CurrentHeldItemSlot, 1);
            var slot = hand == InteractionHand.OffHand ? 45 : player.CurrentHeldItemSlot;
            await player.SendInventorySlotAsync(slot);
        }

        return true;
    }

    protected override async ValueTask TickMobAsync()
    {
        if (Level.LevelData.Difficulty == Difficulty.Peaceful)
        {
            await RemoveAsync();
            return;
        }
        var swell = Ignited || AttackTarget is { } target && IsValidTarget(target) && CanSee(target) &&
            (target.Position - Position).MagnitudeSquared() < (Swell > 0 ? 49 : 9) ? 1 : -1;
        if (Swell != swell)
        {
            if (swell > 0 && FuseTicks == 0)
                PlayMobSound("primed");
            Swell = swell;
            SynchronizeMetadata();
        }
        if (Swell > 0)
            (Navigator as Navigator)?.Stop();
        FuseTicks = Math.Clamp(FuseTicks + Swell, 0, Fuse);
        if (FuseTicks >= Fuse && Level is Obsidian.WorldData.AbstractLevel level)
        {
            await level.ExplodeAsync(this, Powered ? ExplosionRadius * 2 : ExplosionRadius);
            await RemoveAsync();
        }
    }

    protected override ValueTask OnDeathAsync(IEntity source)
    {
        this.DropVanillaLoot(source);
        return default;
    }

    public override void Write(INetStreamWriter writer)
    {
        base.Write(writer);
        writer.WriteEntityMetadataType(16, EntityMetadataType.VarInt);
        writer.WriteVarInt(Swell);
        writer.WriteEntityMetadataType(17, EntityMetadataType.Boolean);
        writer.WriteBoolean(Powered);
        writer.WriteEntityMetadataType(18, EntityMetadataType.Boolean);
        writer.WriteBoolean(Ignited);
    }
}

internal sealed class CreeperSwellGoal(Creeper creeper) : Goal
{
    public override GoalControls Controls => GoalControls.Move;
    public override bool TickEveryTick => true;
    public override bool CanStart() => creeper.Swell > 0;
    public override ValueTask StartAsync()
    {
        (creeper.Navigator as Navigator)?.Stop();
        return default;
    }
    public override ValueTask TickAsync()
    {
        (creeper.Navigator as Navigator)?.Stop();
        return default;
    }
}
