using Obsidian.API.AI;
using Obsidian.API.Inventory;
using Obsidian.Entities.AI;
using Obsidian.WorldData;

namespace Obsidian.Entities;

[MinecraftEntity("minecraft:wolf")]
public sealed partial class Wolf : Animal
{
    // Vanilla's Wolf.getMaxHeadXRot: a sitting wolf pitches its head less.
    internal override int MaxHeadPitch => IsSitting ? 20 : base.MaxHeadPitch;

    internal static readonly string[] VariantNames = ["ashen", "black", "chestnut", "pale", "rusty", "snowy", "spotted", "striped", "woods"];
    internal static readonly string[] SoundVariantNames = ["angry", "big", "classic", "cute", "grumpy", "puglin", "sad"];
    private Guid owner;
    private byte collarColor = 14;
    private int variant = 3;
    private int soundVariant = 2;
    internal Guid AngryAt { get; set; }
    private bool begging;
    private bool wet;
    private int shakeTicks;
    public Wolf()
    {
        Type = EntityType.Wolf;
        // Vanilla Wolf: powder snow is impassable, including standing on top of it.
        SetPathfindingMalus(PathType.POWDER_SNOW, -1f);
        SetPathfindingMalus(PathType.ON_TOP_OF_POWDER_SNOW, -1f);
    }

    public Guid Owner
    {
        get => owner;
        set
        {
            owner = value;
            TryUpdateAttribute("minecraft:generic.max_health", Tamed ? 40 : 8);
            TryUpdateAttribute("minecraft:generic.attack_damage", 4);
        }
    }

    public bool Tamed => Owner != Guid.Empty;
    public bool OrderedToSit { get; set; }
    internal bool IsSitting { get; set; }
    internal long AngerTicks { get; set; }

    public byte CollarColor
    {
        get => collarColor;
        set => collarColor = value < 16 ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }

    public int Variant
    {
        get => variant;
        set => variant = (uint)value < 9 ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }

    public int SoundVariant
    {
        get => soundVariant;
        set => soundVariant = (uint)value < 7 ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }

    protected override bool UsesAi => true;
    protected override string? SoundName => SoundVariant == 2 ? "wolf" : $"wolf_{SoundVariantNames[SoundVariant]}";

    protected override bool CanEat(ItemStack? item) => Tamed && item is { Count: > 0 } &&
        TagsRegistry.Item.WolfFood.Entries.Contains(item.Holder.Id);

    protected override int GetExperienceReward() => IsBaby ? 0 : Random.Next(1, 4);

    protected override void FinalizeSpawn()
    {
        var point = (Vector)Position.Floor();
        var name = (Level as AbstractLevel)?.GetLoadedChunk(point.X >> 4, point.Z >> 4)?.GetBiome(point.X, point.Y, point.Z).Name;
        Variant = name switch
        {
            "minecraft:snowy_taiga" => 0,
            "minecraft:old_growth_pine_taiga" => 1,
            "minecraft:old_growth_spruce_taiga" => 2,
            "minecraft:jungle" or "minecraft:sparse_jungle" or "minecraft:bamboo_jungle" => 4,
            "minecraft:grove" => 5,
            "minecraft:savanna" or "minecraft:savanna_plateau" or "minecraft:windswept_savanna" => 6,
            "minecraft:badlands" or "minecraft:wooded_badlands" or "minecraft:eroded_badlands" => 7,
            "minecraft:forest" => 8,
            _ => 3
        };
        SoundVariant = Random.Next(7);
    }

    protected override void ConfigureAi(IAiBuilder ai)
    {
        ai.Goals.Add(1, "minecraft:float", new FloatGoal(this));
        ai.Goals.Add(2, "minecraft:wolf_sit", new WolfSitGoal(this));
        ai.Goals.Add(
            3,
            "minecraft:avoid_entity",
            new AvoidEntityGoal(this, entity => entity.Type == EntityType.Llama && !Tamed, 24, 1.5));
        ai.Goals.Add(4, "minecraft:melee_attack", new MeleeAttackGoal(this));
        ai.Goals.Add(5, "minecraft:wolf_follow_owner", new WolfFollowOwnerGoal(this));
        ai.Goals.Add(6, "minecraft:breed", new BreedGoal(this));
        ai.Goals.Add(7, "minecraft:water_avoiding_random_stroll", new WaterAvoidingRandomStrollGoal(this, 1));
        ai.Goals.Add(8, "minecraft:look_at_player", new LookAtPlayerGoal(this, 8));
        ai.Goals.Add(9, "minecraft:random_look_around", new RandomLookAroundGoal(this));
        ai.TargetGoals.Add(1, "minecraft:wolf_retaliate", new WolfRetaliateGoal(this));
        ai.TargetGoals.Add(
            4,
            "minecraft:nearest_attackable_target",
            new NearestAttackableTargetGoal(this, entity => !Tamed && !OrderedToSit &&
                entity.Type is EntityType.Sheep or EntityType.Rabbit or EntityType.Fox));
        ai.TargetGoals.Add(
            5,
            "minecraft:nearest_attackable_target_skeleton",
            new NearestAttackableTargetGoal(this, entity => !OrderedToSit &&
                entity.Type is EntityType.Skeleton or EntityType.Stray or EntityType.Bogged or EntityType.Parched));
    }

    internal bool CanAttack(IEntity target) => IsValidTarget(target) && target.Type is not EntityType.Creeper and not EntityType.Ghast &&
        (target is not IPlayer player || player.Uuid != Owner) &&
        (target is not Wolf wolf || !wolf.Tamed || wolf.Owner != Owner) &&
        (target is not AbstractHorse horse || !horse.HorseMask.HasFlag(HorseMask.Tamed)) &&
        target is not Cat { Tamed: true };

    internal static void AlertOwnedWolves(IPlayer player, IEntity target)
    {
        foreach (var wolf in player.Level.GetEntitiesInRange(player.Position, 16).OfType<Wolf>())
        {
            if (wolf.Owner == player.Uuid && wolf.CanAttack(target))
            {
                wolf.OrderedToSit = false;
                wolf.AlertedTarget = target;
            }
        }
    }

    protected override async ValueTask TickMobAsync()
    {
        await base.TickMobAsync();
        if (!Tamed || OrderedToSit || Health < GetAttributeValue("minecraft:generic.max_health"))
            LoveTicks = 0;
        if (!MobBitMask.HasFlag(MobBitmask.NoAi))
        {
            var interested = Level.GetPlayersInRange(Position, 8).FirstOrDefault(player => player.Health > 0 &&
                player.GameMode != GameMode.Spectator && (CanEat(player.GetHeldItem()) || CanEat(player.GetOffHandItem()) ||
                    !Tamed
                    && (player.GetHeldItem()?.Is(ItemsRegistry.Bone) == true
                        || player.GetOffHandItem()?.Is(ItemsRegistry.Bone) == true)));
            if (interested != null && AttackTarget == null)
                LookControl.LookAt(interested);
            if (begging != (interested != null))
            {
                begging = interested != null;
                SynchronizeMetadata();
            }
            if (!Tamed && AngerTicks > 0 && AttackTarget == null && Level.LevelData.Difficulty != Difficulty.Peaceful)
                AlertedTarget = Level.GetPlayersInRange(Position, FollowRange).FirstOrDefault(player => player.Uuid == AngryAt && CanAttack(player));
        }
        if (AngerTicks > 0 && --AngerTicks == 0)
        {
            // Its anger ran out: cancelled, the wolf keeps its target and stays aggressive. An untamed wolf's
            // retaliate goal then stops with its anger; that stop's clear raises the event again only in a later tick,
            // as a mob asks about a target once a tick.
            if (await ForgetTargetAsync())
            {
                AngryAt = Guid.Empty;
                SetAggressive(false);
            }

            SynchronizeMetadata();
        }
        if (Level.LevelData.Difficulty == Difficulty.Peaceful && AttackTarget is IPlayer)
        {
            AttackTarget = null;
            AngerTicks = 0;
            SetAggressive(false);
        }
        if (InWater || Terrain.IsRainingAt((Vector)Position.Floor()))
        {
            wet = true;
            shakeTicks = 0;
        }
        else if (wet && MovementFlags.HasFlag(MovementFlags.OnGround))
        {
            if (shakeTicks++ == 0)
            {
                SendEntityEvent(8);
                PlayMobSound("shake");
            }
            if (shakeTicks >= 40)
            {
                wet = false;
                shakeTicks = 0;
        }
    }
    }

    // Vanilla's Wolf.hurtServer lets the wolf stand up once its immunities let the hit through, before the hurt cooldown
    // and the damage.
    private protected override ValueTask<float?> FilterIncomingDamageAsync(
        IEntity source,
        float amount,
        CombatDamageKind kind,
        IncomingHit? hit)
    {
        OrderedToSit = false;
        return base.FilterIncomingDamageAsync(source, amount, kind, hit);
    }

    protected override ValueTask OnHurtAsync(IEntity source)
    {
        if (!Tamed && !ReferenceEquals(source, this) && IsValidTarget(source))
        {
            AngerTicks = Random.Next(400, 800);
            AngryAt = source.Uuid;
            SynchronizeMetadata();
        }
        return default;
    }

    private protected override bool CanShearEquipment(IPlayer player) => Tamed && Owner == player.Uuid;

    private protected override VectorD ShearedEquipmentOffset => IsBaby
        ? new VectorD(0, 0.4375 * AttributeScale, 0)
        : new VectorD(0, 0.81875 * AttributeScale, -0.0625 * AttributeScale);

    internal override async ValueTask<bool> FeedAsync(IPlayer player, InteractionHand hand)
    {
        if (!Alive || IsRemoved || player.Health <= 0 || player.Level != Level || player.GameMode == GameMode.Spectator ||
            !IsInRange(player, 3) || !CanSee(player))
        {
            return false;
        }

        var item = hand == InteractionHand.OffHand ? player.GetOffHandItem() : player.GetHeldItem();
        if (!Tamed && AngerTicks == 0 && item?.Is(ItemsRegistry.Bone) == true)
        {
            await ConsumeInteractionItemAsync(player, hand);
            if (Random.Next(3) == 0)
            {
                Owner = player.Uuid;
                Health = 40;
                PersistenceRequired = true;
                OrderedToSit = true;
                AttackTarget = null;
            }
            SendEntityEvent(Tamed ? (byte)7 : (byte)6);
            SynchronizeMetadata();
            return true;
        }
        if (Tamed && CanEat(item))
        {
            if (Health < GetAttributeValue("minecraft:generic.max_health"))
            {
                var food = item!.GetComponent<Obsidian.API.Inventory.DataComponents.FoodDataComponent>(DataComponentType.Food);
                Health = Math.Min(GetAttributeValue("minecraft:generic.max_health"), Health + 2 * (food?.Nutrition ?? 1));
                await ConsumeInteractionItemAsync(player, hand);
                SynchronizeMetadata();
                return true;
            }

            return !OrderedToSit && await base.FeedAsync(player, hand);
        }
        if (!Tamed || Owner != player.Uuid)
            return false;
        var armor = GetEquipment(EquipmentSlot.Body);
        if (!IsBaby && item is { Count: > 0, Holder.Id: ItemIds.WolfArmor } && armor.IsAir)
        {
            var equipped = new Obsidian.API.Inventory.ItemStack(item) { Count = 1 };
            SetEquipment(EquipmentSlot.Body, equipped);
            SetEquipmentDropChance(EquipmentSlot.Body, 2);
            await ConsumeInteractionItemAsync(player, hand);
            PlayMobSound("armor.equip");
            return true;
        }
        if (OrderedToSit && armor.Is(ItemsRegistry.WolfArmor) && armor.Damage > 0 &&
            item is { Count: > 0, Holder.Id: ItemIds.ArmadilloScute })
        {
            var maximum = armor.GetComponent<Obsidian.API.Inventory.DataComponents.SimpleDataComponent<int>>(
                DataComponentType.MaxDamage)?.Value ?? 64;
            var damage = Obsidian.API.Inventory.DataComponents.ComponentBuilder.Damage with
            {
                Value = Math.Max(0, armor.Damage - (int)(maximum * 0.125f))
            };
            armor[DataComponentType.Damage] = damage;
            SetEquipment(EquipmentSlot.Body, armor);
            await ConsumeInteractionItemAsync(player, hand);
            PlayMobSound("armor.repair");
            return true;
        }
        var color = item == null ? -1 : Array.FindIndex(Cat.DyeNames, name => item.Holder.UnlocalizedName == $"minecraft:{name}_dye");
        if (color >= 0)
        {
            if (CollarColor != color)
            {
                CollarColor = (byte)color;
                await ConsumeInteractionItemAsync(player, hand);
            }
        }
        else
        {
            if (await AgeLocks.TryToggleAsync(this, player, hand))
                return true;

            OrderedToSit = !OrderedToSit;
            AttackTarget = null;
            ((Navigator)Navigator!).Stop();
        }
        SynchronizeMetadata();
        return true;
    }

    protected override IEntity CreateOffspring(Animal mate)
    {
        var child = (Wolf)base.CreateOffspring(mate);
        child.Owner = Owner;
        child.Health = Tamed ? 40 : 8;
        child.PersistenceRequired = Tamed;
        child.CollarColor = CollarColor;
        child.Variant = Random.Next(2) == 0 ? Variant : ((Wolf)mate).Variant;
        child.SoundVariant = Random.Next(2) == 0 ? SoundVariant : ((Wolf)mate).SoundVariant;
        child.SynchronizeMetadata();
        return child;
    }

    private protected override bool TryAbsorbDamage(float amount, CombatDamageKind kind)
    {
        if (GetEquipment(EquipmentSlot.Body) is not { Count: > 0, Holder.Id: ItemIds.WolfArmor } ||
            kind is not (CombatDamageKind.Melee or CombatDamageKind.Projectile or CombatDamageKind.Explosion or
                CombatDamageKind.Fire or CombatDamageKind.FireContact or CombatDamageKind.Fall or CombatDamageKind.SonicBoom))
        {
            return false;
        }

        DamageEquipment(EquipmentSlot.Body, (int)Math.Ceiling(amount));
        PlayMobSound("armor.damage");
        return true;
    }

    public override void Write(INetStreamWriter writer)
    {
        base.Write(writer);
        writer.WriteEntityMetadataType(AgeableMetadataCount, EntityMetadataType.Byte);
        writer.WriteByte((byte)((IsSitting ? 1 : 0) | (Tamed ? 4 : 0)));
        writer.WriteEntityMetadataType(AgeableMetadataCount + 1, EntityMetadataType.OptionalLivingEntityReference);
        writer.WriteOptional(Tamed ? (Guid?)Owner : null);
        writer.WriteEntityMetadataType(AgeableMetadataCount + 2, EntityMetadataType.Boolean);
        writer.WriteBoolean(begging);
        writer.WriteEntityMetadataType(AgeableMetadataCount + 3, EntityMetadataType.VarInt);
        writer.WriteVarInt(CollarColor);
        writer.WriteEntityMetadataType(AgeableMetadataCount + 4, EntityMetadataType.VarLong);
        writer.WriteVarLong(AngerTicks == 0 ? 0 : Level.LevelData.GameTime + AngerTicks);
        writer.WriteEntityMetadataType(AgeableMetadataCount + 5, EntityMetadataType.WolfVariant);
        writer.WriteVarInt(Variant);
        writer.WriteEntityMetadataType(AgeableMetadataCount + 6, EntityMetadataType.WolfSoundVariant);
        writer.WriteVarInt(SoundVariant);
    }
}

internal sealed class WolfSitGoal(Wolf wolf) : Goal
{
    public override GoalControls Controls => GoalControls.Move | GoalControls.Jump;
    public override bool CanStart() =>
        wolf.Tamed && wolf.OrderedToSit && !wolf.InWater && wolf.MovementFlags.HasFlag(MovementFlags.OnGround);

    public override ValueTask StartAsync()
    {
        var navigation = (Navigator)wolf.Navigator!;
        navigation.Stop();
        navigation.IsPaused = true;
        wolf.IsSitting = true;
        wolf.SynchronizeMetadata();
        return default;
    }

    public override void Stop()
    {
        var navigation = (Navigator)wolf.Navigator!;
        navigation.Stop();
        navigation.IsPaused = false;
        wolf.IsSitting = false;
        wolf.SynchronizeMetadata();
    }
}

internal sealed class WolfFollowOwnerGoal(Wolf wolf) : NavigationGoal(wolf, 1)
{
    private IPlayer? owner;
    private long nextPath;
    public override GoalControls Controls => GoalControls.Move | GoalControls.Look;

    public override bool CanStart()
    {
        owner = wolf.Level.Players.Values.FirstOrDefault(player => player.Uuid == wolf.Owner && player.Health > 0 && player.GameMode != GameMode.Spectator);
        return wolf.Tamed && !wolf.OrderedToSit && wolf.AttackTarget == null && owner != null && (owner.Position - wolf.Position).MagnitudeSquared() > 100;
    }

    public override bool CanContinue() => owner != null && owner.Level == wolf.Level && owner.Health > 0 && owner.GameMode != GameMode.Spectator &&
        !wolf.OrderedToSit && wolf.AttackTarget == null && (owner.Position - wolf.Position).MagnitudeSquared() > 4;

    public override ValueTask TickAsync()
    {
        wolf.LookControl.LookAt(owner!);
        if (wolf.AiTick < nextPath)
            return default;
        nextPath = wolf.AiTick + 10;
        if ((owner!.Position - wolf.Position).MagnitudeSquared() > 144 && wolf.Level is AbstractLevel level)
        {
            for (var attempt = 0; attempt < 10; attempt++)
            {
                var point = (Vector)(owner.Position + new VectorD(wolf.Random.Next(-3, 4), wolf.Random.Next(-1, 2), wolf.Random.Next(-3, 4))).Floor();
                var floor = wolf.Terrain.GetBlock(new Vector(point.X, point.Y - 1, point.Z));
                var destination = new VectorD(point.X + 0.5f, point.Y, point.Z + 0.5f);
                if ((destination - owner.Position).MagnitudeSquared() < 4 || floor == null || floor.IsLiquid ||
                    BlockCollisionShapes.Get(floor).Count == 0 || !wolf.Terrain.IsFree(wolf.Dimension.CreateBBFromPosition(destination)) ||
                    !level.TryMoveEntity(wolf, wolf.Position, destination))
                {
                    continue;
                }

                wolf.CompleteTeleport(destination);
                return default;
            }
        }
        MoveTo(owner);
        return default;
    }
}

internal sealed class WolfRetaliateGoal(Wolf wolf) : Goal
{
    private long handledTick = -100;
    private IEntity? candidate;
    public override GoalControls Controls => GoalControls.Target;

    public override bool CanStart()
    {
        candidate = wolf.AlertedTarget ?? (handledTick != wolf.LastHurtTick ? wolf.LastAttacker : null);
        return candidate != null && wolf.CanAttack(candidate);
    }

    public override async ValueTask StartAsync()
    {
        var reason = wolf.AlertedTarget is not null ? TargetReason.AlertedByAlly : TargetReason.HurtBy;
        handledTick = wolf.LastHurtTick;
        wolf.AlertedTarget = null;
        if (!await wolf.ChangeTargetAsync(candidate, reason))
            return;

        if (!wolf.Tamed)
        {
            wolf.AngryAt = candidate!.Uuid;
            if (wolf.AngerTicks == 0)
                wolf.AngerTicks = wolf.Random.Next(400, 800);
            wolf.SynchronizeMetadata();
        }
        wolf.OrderedToSit = false;
        if (!wolf.Tamed)
        {
            foreach (var ally in wolf.GetEntitiesNear(16).OfType<Wolf>().Where(ally => !ally.Tamed && ally.CanAttack(candidate!)))
            {
                ally.AlertedTarget = candidate;
                ally.AngerTicks = wolf.AngerTicks;
                ally.AngryAt = candidate!.Uuid;
    }
        }
    }

    public override bool CanContinue() => wolf.AttackTarget is { } target && wolf.CanAttack(target) &&
        (wolf.Tamed || wolf.AngerTicks > 0) && (target.Position - wolf.Position).MagnitudeSquared() < wolf.FollowRange * wolf.FollowRange;

    public override void Stop() => wolf.ClearTarget();
}
