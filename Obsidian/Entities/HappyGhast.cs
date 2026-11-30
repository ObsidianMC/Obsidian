using Obsidian.API.AI;
using Obsidian.API.Inventory;
using Obsidian.Entities.AI;
using Obsidian.Nbt;
using Obsidian.Nbt.Interfaces;

namespace Obsidian.Entities;

[MinecraftEntity("minecraft:happy_ghast")]
public sealed partial class HappyGhast : FarmAnimal, IRideable
{
    internal override float GetWalkTargetValue(Vector position)
    {
        if (Terrain.GetBlock(position)?.IsAir != true)
            return 0;
        var aboveGround = Terrain.GetBlock(position - Vector.Up)?.IsAir == true &&
            Terrain.GetBlock(position - Vector.Up * 2)?.IsAir == false;
        return aboveGround ? 10 : 5;
    }

    private int stillTimeout;
    internal bool WanderStillTimeout => stillTimeout > 0;
    private VectorD? home;
    protected override int MaximumPassengers => 4;

    protected override VectorD PassengerOffset(int index)
    {
        var angle = (Yaw + index * 90) * MathF.PI / 180;
        return new VectorD(-MathF.Sin(angle) * 1.1f * this.AttributeScale, Dimension.Height,
            MathF.Cos(angle) * 1.1f * this.AttributeScale);
    }

    public HappyGhast()
    {
        Type = EntityType.HappyGhast;

        // Vanilla's BabyFlyingPathNavigation: a flier that doesn't open doors but floats, searching up to 48 blocks,
        // whose straight-line check ignores fluids. An adult's vanilla navigation is a ground one its goals never use;
        // this one's goals navigate it at any age, so it keeps the baby's.
        var navigation = NavigationBackend;
        navigation.Kind = AI.NavigationKind.Flying;
        navigation.CanOpenDoors = false;
        navigation.CanFloat = true;
        navigation.RequiredPathLength = 48;
        navigation.FlightClipsFluids = false;
    }

    internal override bool FlyingNavigation => true;
    protected override bool TakesFallDamage => false;
    protected override float DimensionScale => IsBaby ? 0.2375f : 1;
    internal override bool CanBreed => false;
    protected override string? SoundName => "happy_ghast";
    protected override bool CanEat(ItemStack? item) => item is { Count: > 0 } && TagsRegistry.Item.HappyGhastFood.Entries.Contains(item.Holder.Id);
    protected override VectorD Travel() => VolumeMovement.Travel(this, true);

    protected override void ConfigureAi(IAiBuilder ai)
    {
        ai.Goals.Add(0, "minecraft:panic", new PanicGoal(this, 2));
        ai.Goals.Add(
            1,
            "minecraft:tempt",
            new TemptGoal(
                this,
                item => CanEat(item) || item is { Count: > 0 } && item.Holder.UnlocalizedName.EndsWith("_harness", StringComparison.Ordinal), 1));
        ai.Goals.Add(2, "minecraft:random_stroll", new RandomStrollGoal(this, 1));
        ai.Goals.Add(3, "minecraft:look_at_player", new LookAtPlayerGoal(this, 8));
    }

    protected override async ValueTask TickMobAsync()
    {
        await base.TickMobAsync();
        home ??= Position;
        if (Rider != null)
            home = Position;
        if (stillTimeout > 0)
            stillTimeout--;
        if (!IsBaby && Level.GetPlayersInRange(Position, 5).Any(player => player.Vehicle is null &&
            player.Position.Y >= Position.Y + Dimension.Height - 0.2 && player.Position.Y <= Position.Y + Dimension.Height + 1 &&
            Math.Abs(player.Position.X - Position.X) <= Dimension.Width / 2 && Math.Abs(player.Position.Z - Position.Z) <= Dimension.Width / 2))
        {
            stillTimeout = 10;
        }

        if (stillTimeout > 0 && Rider == null)
        {
            GoalController?.Pause();
            MoveControl.Stop();
            Motion = VectorD.Zero;
        }
        else if (Rider == null && GoalController is GoalSelector { IsPaused: true } goals)
        {
            goals.Resume();
        }

        var radius = IsBaby || !GetEquipment(EquipmentSlot.Body).IsAir ? 32 : 64;
        if (Rider == null && stillTimeout == 0 && home is { } center && (Position - center).MagnitudeSquared() > radius * radius)
            MoveControl.MoveTo(center, 1);
        var fast = Terrain.IsRainingAt((Vector)Position.Floor()) || Terrain.GetTemperature((Vector)Position.Floor()) < 0.15;
        if (AiTick % (fast ? 20 : 600) == 0)
            Health = Math.Min(GetAttributeValue("minecraft:generic.max_health"), Health + 1);
    }

    internal override async ValueTask<bool> FeedAsync(IPlayer player, InteractionHand hand)
    {
        if (!Alive
            || IsRemoved
            || player.Level != Level
            || player.GameMode == GameMode.Spectator
            || !IsInRange(player, 4)
            || !CanSee(player))
        {
            return false;
        }

        var held = hand == InteractionHand.OffHand ? player.GetOffHandItem() : player.GetHeldItem();
        if (IsBaby && CanEat(held))
            return await base.FeedAsync(player, hand);
        if (IsBaby)
            return false;
        if (held is { Count: > 0 } && held.Holder.UnlocalizedName.EndsWith("_harness", StringComparison.Ordinal))
        {
            if (!GetEquipment(EquipmentSlot.Body).IsAir)
                DropItem(GetEquipment(EquipmentSlot.Body));
            SetEquipment(EquipmentSlot.Body, new ItemStack(held));
            await ConsumeInteractionItemAsync(player, hand);
            return true;
        }

        if (held is { Count: > 0, Holder.Id: ItemIds.Shears }
            && !GetEquipment(EquipmentSlot.Body).IsAir
            && Rider == null)
        {
            DropItem(GetEquipment(EquipmentSlot.Body));
            SetEquipment(EquipmentSlot.Body, ItemStack.Air);
            await DamageInteractionToolAsync(player, hand, 1);
            return true;
        }

        // Like vanilla's, an adult happy ghast gives the held item its use before the player mounts.
        if (await Obsidian.Plugins.ItemBehaviors.UseOnEntityAsync(player, hand, this))
            return true;

        // Like vanilla's, its goals keep running while it's ridden; a harnessed rider steering it replaces its travel.
        return !player.Sneaking && !GetEquipment(EquipmentSlot.Body).IsAir && Mount(player);
    }

    // Like vanilla's HappyGhast.getControllingPassenger: a player on a harnessed ghast off its still timeout.
    private protected override IPlayer? SteeringPlayer =>
        !GetEquipment(EquipmentSlot.Body).IsAir && stillTimeout == 0 ? Rider : null;

    protected override void TickRidden()
    {
        base.TickRidden();
        if (Rider == null)
            return;
        if (MobBitMask.HasFlag(MobBitmask.NoAi))
            return;
        Yaw = Rider.Yaw;
        LookControl.SnapHeadYaw(Yaw);
        Pitch = Rider.Pitch;
        var forward = (Rider.Input.HasFlag(PlayerInput.Forward) ? 1f : 0) - (Rider.Input.HasFlag(PlayerInput.Backward) ? 0.5f : 0);
        var sideways = (Rider.Input.HasFlag(PlayerInput.Left) ? 1f : 0) - (Rider.Input.HasFlag(PlayerInput.Right) ? 1f : 0);
        var yaw = Yaw * MathF.PI / 180;
        var input = (VectorD)Rider.GetLookDirection() * forward + new VectorD(MathF.Cos(yaw) * sideways,
            Rider.Input.HasFlag(PlayerInput.Jump) ? 0.5f : 0, MathF.Sin(yaw) * sideways);
        if (input.MagnitudeSquared() > 1)
            input /= input.Magnitude;
        MoveControl.Acceleration = input * (GetAttributeValue("minecraft:generic.flying_speed") * 0.78f);
        Motion *= 0.8;
    }

    protected override ValueTask OnDeathAsync(IEntity source)
    {
        if (!GetEquipment(EquipmentSlot.Body).IsAir)
            DropItem(GetEquipment(EquipmentSlot.Body));
        return default;
    }

    public override void Write(INetStreamWriter writer)
    {
        base.Write(writer);
        writer.WriteEntityMetadataType(AgeableMetadataCount, EntityMetadataType.Boolean);
        writer.WriteBoolean(false);
        writer.WriteEntityMetadataType(AgeableMetadataCount + 1, EntityMetadataType.Boolean);
        writer.WriteBoolean(stillTimeout > 0);
    }

    protected override void WriteAdditionalSave(INbtWriter writer)
    {
        writer.WriteInt("still_timeout", stillTimeout);
        if (home is { } center)
            writer.WriteArray("ObsidianHome", new[] { (int)center.X, (int)center.Y, (int)center.Z });
    }

    protected override void ReadAdditionalSave(NbtCompound tag)
    {
        stillTimeout = tag.TryGetNumber<int>("still_timeout", out var timeout) ? Math.Clamp(timeout, 0, 60) : 0;
        if (tag.TryGetTag<NbtArray<int>>("ObsidianHome", out var saved) && saved.Count == 3)
        {
            var values = saved.GetArray();
            home = new VectorD(values[0], values[1], values[2]);
    }
}
}
