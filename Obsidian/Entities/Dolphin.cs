using Obsidian.API.AI;
namespace Obsidian.Entities;

[MinecraftEntity("minecraft:dolphin")]
public sealed partial class Dolphin : AgeableMob
{
    // Vanilla's Dolphin.getMaxHeadXRot and getMaxHeadYRot.
    internal override int MaxHeadPitch => 1;

    internal override int MaxHeadYawOffset => 1;

    public Dolphin()
    {
        Type = EntityType.Dolphin;
        SetPathfindingMalus(AI.PathType.WATER, 0);
    }
    public int Moistness { get; internal set; } = 2400;
    public bool GotFish { get; internal set; }
    internal Vector? TreasurePosition { get; set; }
    protected override bool UsesAi => true;
    internal override bool SwimmingNavigation => true;
    protected override bool TakesFallDamage => false;
    protected override string? SoundName => "dolphin";

    protected override int GetExperienceReward() => IsBaby ? 0 : Random.Next(1, 4);

    protected override float DimensionScale => IsBaby ? 0.65f : 1;
    protected override VectorD Travel() => AI.VolumeMovement.Travel(this, InWater);
    protected override void FinalizeSpawn() => Air = 4800;

    protected override void ConfigureAi(IAiBuilder ai)
    {
        ai.Goals.Add(0, "minecraft:dolphin_breathe", new DolphinBreatheGoal(this));
        ai.Goals.Add(1, "minecraft:seek_water", new SeekWaterGoal(this));
        ai.Goals.Add(2, "minecraft:dolphin_swim", new DolphinSwimGoal(this));
        ai.Goals.Add(3, "minecraft:melee_attack", new AI.MeleeAttackGoal(this, 1.2));
        ai.Goals.Add(6, "minecraft:random_stroll", new AI.RandomStrollGoal(this, 1));
        ai.Goals.Add(7, "minecraft:look_at_player", new AI.LookAtPlayerGoal(this, 6));
        // Vanilla's Dolphin.registerGoals: HurtByTargetGoal(Guardian.class) with setAlertOthers(); the elder guardian
        // is a Guardian subclass.
        ai.TargetGoals.Add(
            1,
            "minecraft:hurt_by_target",
            new AI.HurtByTargetGoal(this)
            {
                AlertsOthers = true,
                IgnoresDamageFrom = new HashSet<EntityType> { EntityType.Guardian, EntityType.ElderGuardian }
            });
    }

    protected override async ValueTask TickMobAsync()
    {
        await base.TickMobAsync();
        if (MobBitMask.HasFlag(MobBitmask.NoAi))
            return;
        if (InWater || Terrain.IsRainingAt((Vector)Position.Floor()))
        {
            Moistness = 2400;
        }
        else
        {
            if (--Moistness <= 0)
                await DamageEnvironmentAsync(1);
            if (MovementFlags.HasFlag(MovementFlags.OnGround))
                Motion += new VectorD((Random.NextSingle() - 0.5f) * 0.4f, 0.5f, (Random.NextSingle() - 0.5f) * 0.4f);
        }
        if (InWater && AiTick % 100 == 0)
        {
            var item = GetEntitiesNear(2).OfType<ItemEntity>().FirstOrDefault(entity => entity.CanPickup);
            if (item != null)
            {
                item.Motion = GetLookDirection() * 0.3f + new VectorD(0, 0.2f, 0);
                PlayMobSound("play");
            }
        }
    }

    protected override async ValueTask TickAirSupplyAsync()
    {
        // Vanilla never drowns a mob whose eyes are in a bubble column, and a dolphin refills at once out of water.
        var eyeInBubbleColumn = Terrain.GetBlock((Vector)EyePosition.Floor())?.RegistryId == BlockIds.BubbleColumn;
        var breathes = !Terrain.IsInFluid(EyePosition, water: true) || eyeInBubbleColumn;
        if (MobBitMask.HasFlag(MobBitmask.NoAi) || breathes)
        {
            Air = 4800;
        }
        else if (--Air <= -20)
        {
            Air = 0;
            await DamageEnvironmentAsync(2);
        }
    }

    internal override async ValueTask<bool> InteractAsync(IPlayer player, InteractionHand hand)
    {
        if (!Alive
            || player.Health <= 0
            || player.Level != Level
            || player.GameMode == GameMode.Spectator
            || !IsInRange(player, 4))
        {
            return false;
        }

        var item = hand == InteractionHand.OffHand ? player.GetOffHandItem() : player.GetHeldItem();
        if (item is not { Count: > 0, Holder.Id: ItemIds.Cod or ItemIds.Salmon })
            return false;
        await ConsumeInteractionItemAsync(player, hand);
        if (!Silent && Level is Obsidian.WorldData.AbstractLevel sounds)
            Obsidian.WorldData.LevelSounds.Play(sounds, Position, "minecraft:entity.dolphin.eat", MobSoundCategory, 1, 1);
        if (CanAgeUp)
        {
            // Vanilla's getSpeedUpSecondsWhenFeeding: a tenth of the seconds left, in ticks.
            Grow((int)(-Age / 20 * 0.1f) * 20, forced: true);
        }
        else
        {
            GotFish = true;
            TreasurePosition = Level is Obsidian.WorldData.AbstractLevel level && level.Generator is Obsidian.WorldData.Generators.MojangGenerator generator
                ? await generator.FindDolphinTreasureAsync((Vector)Position.Floor()) : null;
        }
        SynchronizeMetadata();
        return true;
    }

    protected override ValueTask OnDeathAsync(IEntity source)
    {
        if (!IsBaby)
            DropItem(ItemsRegistry.Cod, Random.Next(0, 2));
        return default;
    }

    public override void Write(INetStreamWriter writer)
    {
        base.Write(writer);
        writer.WriteEntityMetadataType(AgeableMetadataCount, EntityMetadataType.Boolean);
        writer.WriteBoolean(GotFish);
        writer.WriteEntityMetadataType(AgeableMetadataCount + 1, EntityMetadataType.VarInt);
        writer.WriteVarInt(Moistness);
    }

    protected override void WriteAdditionalSave(Obsidian.Nbt.Interfaces.INbtWriter writer)
    {
        writer.WriteBool("GotFish", GotFish);
        writer.WriteInt("Moistness", Moistness);
        if (TreasurePosition is Vector point)
            writer.WriteArray("ObsidianTreasurePos", new[] { point.X, point.Y, point.Z });
    }

    protected override void ReadAdditionalSave(Obsidian.Nbt.NbtCompound tag)
    {
        GotFish = tag.TryGetBool("GotFish", out var fish) && fish;
        Moistness = tag.TryGetNumber<int>("Moistness", out var moistness) ? Math.Clamp(moistness, 0, 2400) : 2400;
        if (tag.TryGetTag<Obsidian.Nbt.NbtArray<int>>("ObsidianTreasurePos", out var point) && point.Count == 3)
            TreasurePosition = new Vector(point[0], point[1], point[2]);
    }
}

internal sealed class DolphinBreatheGoal(Dolphin dolphin) : AI.NavigationGoal(dolphin, 1.5)
{
    public override bool TickEveryTick => true;
    public override bool CanStart() => dolphin.InWater && dolphin.Air < 140;
    public override bool CanContinue() => dolphin.InWater && dolphin.Air < 4800;

    public override ValueTask TickAsync()
    {
        var origin = (Vector)dolphin.Position.Floor();
        for (var y = 1; y <= 8; y++)
        {
            var point = new Vector(origin.X, origin.Y + y, origin.Z);
            if (dolphin.Terrain.GetBlock(point)?.IsAir == true)
            {
                MoveTo(new VectorD(point.X + 0.5f, point.Y - 0.4f, point.Z + 0.5f));
                break;
            }
        }
        dolphin.Motion += new VectorD(0, 0.02f, 0);
        return default;
    }
}

internal sealed class DolphinSwimGoal(Dolphin dolphin) : AI.NavigationGoal(dolphin, 1.5)
{
    private IPlayer? swimmer;
    public override bool TickEveryTick => true;

    public override bool CanStart()
    {
        if (!dolphin.InWater)
            return false;
        if (dolphin.GotFish && dolphin.TreasurePosition != null)
            return true;
        swimmer = dolphin.Level.GetPlayersInRange(dolphin.Position, 10).FirstOrDefault(player => player.Swimming &&
            player.Health > 0 && player.GameMode != GameMode.Spectator);
        return swimmer != null;
    }

    public override ValueTask TickAsync()
    {
        if (dolphin.GotFish && dolphin.TreasurePosition is Vector treasure)
        {
            var delta = (VectorD)treasure - dolphin.Position;
            delta.Y = 0;
            if (delta.MagnitudeSquared() < 16)
            {
                dolphin.GotFish = false;
                dolphin.SynchronizeMetadata();
            }
            else
            {
                MoveTo(dolphin.Position + delta / delta.Magnitude * 8);
            }
        }
        else if (swimmer != null && swimmer.Level == dolphin.Level && swimmer.Swimming)
        {
            MoveTo(swimmer.Position);
            if (swimmer is Living living)
                living.AddPotionEffect((int)PotionEffect.DolphinsGrace - 1, 100);
        }
        return default;
    }
}
