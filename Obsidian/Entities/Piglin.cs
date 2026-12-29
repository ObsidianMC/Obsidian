using Obsidian.API.AI;
using Obsidian.API.Inventory;
using Obsidian.API.Inventory.DataComponents;
using Obsidian.API.Loot;
using Obsidian.Entities.AI;
using Obsidian.Nbt;
using Obsidian.Nbt.Interfaces;
using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.WorldData;

namespace Obsidian.Entities;

[MinecraftEntity("minecraft:piglin")]
public sealed partial class Piglin : PathfinderMob, IAgeable
{
    private static readonly EntityAttributeModifier BabySpeed = new("minecraft:baby", 0.2f, AttributeOperation.MulBase);
    private volatile bool isBaby;

    internal override float GetWalkTargetValue(Vector position) =>
        -WalkLightValue(position);

    public bool IsBaby
    {
        get => isBaby;
        set
        {
            isBaby = value;
            // A modifier change can call plugins. Recheck the flag after the change without locking the callback.
            var current = value;
            bool applied;
            do
            {
                applied = current;
                if (applied)
                {
                    SetModifier(MovementSpeedAttributeKey, BabySpeed);
                }
                else
                {
                    RemoveModifier(MovementSpeedAttributeKey, BabySpeed.Id);
                }
                current = isBaby;
            }
            while (current != applied);
        }
    }

    public bool IsImmuneToZombification { get; set; }
    internal int TimeInOverworld { get; set; }
    internal PiglinSpawnReason SpawnReason { get; set; }
    internal bool CannotHunt { get; set; }
    private int admireTicks;
    internal bool Charging { get; set; }

    internal ActiveWeaponUse? WeaponUse { get; set; }

    internal CrossbowPhase CrossbowState { get; set; }

    internal int CrossbowAttackDelay { get; set; }

    internal bool CrossbowRunning { get; set; }

    internal ItemStack?[] Inventory { get; } = new ItemStack?[8];

    internal Dictionary<ILiving, long>? RecentSpearContacts { get; set; }

    // Supplies a newborn's stream before launch or conversion initialization.
    internal Action<Entity>? InitializeOffspringRandom { get; set; }

    internal sealed record ActiveWeaponUse(InteractionHand Hand, ItemStack Item, int Ticks, int RemainingTicks);

    internal enum CrossbowPhase
    {
        Uncharged,
        Charging,
        Charged,
        ReadyToAttack,
    }

    internal PiglinArmPose ArmPose
    {
        get
        {
            if (Admiring)
                return PiglinArmPose.AdmiringItem;

            var weapon = GetEquipment(EquipmentSlot.MainHand);
            if (IsAggressive && CombatItems.IsTool(weapon))
                return PiglinArmPose.AttackingWithMeleeWeapon;

            if (Charging)
                return PiglinArmPose.CrossbowCharge;

            var charged = weapon.GetComponent<SimpleDataComponent<System.Collections.Immutable.ImmutableArray<ItemStack>>>(
                DataComponentType.ChargedProjectiles);
            if (charged is not null && !charged.Value.IsDefaultOrEmpty)
                return PiglinArmPose.CrossbowHold;

            return PiglinArmPose.Default;
        }
    }

    public Piglin() => Type = EntityType.Piglin;
    protected override bool UsesAi => true;
    internal override bool Hostile => true;
    protected override float DimensionScale => IsBaby ? 0.5f : 1;
    protected override string? SoundName => "piglin";
    protected override SoundCategory MobSoundCategory => SoundCategory.Hostile;
    protected override int GetExperienceReward() => IsBaby ? 0 : 5;
    protected internal override float AttackDamage => base.AttackDamage + GetWeaponDamage(GetEquipment(EquipmentSlot.MainHand));
    internal bool CanFight => !IsBaby && admireTicks == 0;

    protected override void FinalizeSpawn()
    {
        IsBaby |= Random.NextSingle() < 0.2f;
        if (!IsBaby)
        {
            var weapon = Random.Next(2) == 0 ? ItemsRegistry.GoldenSword : ItemsRegistry.Crossbow;
            SetEquipment(EquipmentSlot.MainHand, ItemsRegistry.GetSingleItem(weapon));
        }

        (EquipmentSlot Slot, Item Armor)[] armor =
        [
            (EquipmentSlot.Helmet, ItemsRegistry.GoldenHelmet),
            (EquipmentSlot.Chestplate, ItemsRegistry.GoldenChestplate),
            (EquipmentSlot.Leggings, ItemsRegistry.GoldenLeggings),
            (EquipmentSlot.Boots, ItemsRegistry.GoldenBoots)
        ];
        foreach (var (slot, piece) in armor)
        {
            if (!IsBaby && Random.NextSingle() < 0.1f)
                SetEquipment(slot, ItemsRegistry.GetSingleItem(piece));
        }
    }

    protected override void ConfigureAi(IAiBuilder ai)
    {
        ((Navigator)Navigator!).CanOpenDoors = true;
        ai.Goals.Add(0, "minecraft:float", new FloatGoal(this));
        ai.Goals.Add(1, "minecraft:piglin_admire", new PiglinAdmireGoal(this));
        ai.Goals.Add(
            2,
            "minecraft:avoid_entity",
            new AvoidEntityGoal(this, target => target.Type is EntityType.ZombifiedPiglin or EntityType.Zoglin, 6, 1));
        ai.Goals.Add(
            2,
            "minecraft:avoid_entity_attacker",
            new AvoidEntityGoal(this, target => IsBaby && ReferenceEquals(target, LastAttacker), 8, 1.4));
        ai.Goals.Add(3, "minecraft:piglin_crossbow", new PiglinCrossbowGoal(this));
        ai.Goals.Add(3, "minecraft:piglin_melee", new PiglinMeleeGoal(this));
        ai.Goals.Add(5, "minecraft:random_stroll", new RandomStrollGoal(this, 0.6));
        ai.Goals.Add(6, "minecraft:look_at_player", new LookAtPlayerGoal(this, 8));
        ai.Goals.Add(7, "minecraft:random_look_around", new RandomLookAroundGoal(this));
        // Vanilla's Piglin has no HurtByTargetGoal; Obsidian's stands in for its own targeting and
        // alerts its type, as it always has.
        ai.TargetGoals.Add(
            1,
            "minecraft:hurt_by_target",
            new HurtByTargetGoal(this) { AlertsOthers = true });
        ai.TargetGoals.Add(
            2,
            "minecraft:nearest_attackable_target",
            new NearestAttackableTargetGoal(
                this,
                target => CanFight && target is IPlayer player && !WearsGold(player)));
        ai.TargetGoals.Add(
            3,
            "minecraft:nearest_attackable_target_wither_skeleton",
            new NearestAttackableTargetGoal(
                this,
                target => CanFight && (target.Type is EntityType.WitherSkeleton or EntityType.Wither)));
    }

    private static bool WearsGold(IPlayer player) => Enumerable.Range(5, 4).Any(slot =>
        player.Inventory.GetItem(slot)?.Holder.Id is ItemIds.GoldenHelmet
            or ItemIds.GoldenChestplate
            or ItemIds.GoldenLeggings
            or ItemIds.GoldenBoots);

    internal override async ValueTask<bool> InteractAsync(IPlayer player, InteractionHand hand)
    {
        var held = hand == InteractionHand.OffHand ? player.GetOffHandItem() : player.GetHeldItem();
        if (!CanFight
            || !Alive
            || IsRemoved
            || player.Level != Level
            || player.Health <= 0
            || player.GameMode == GameMode.Spectator
            || !IsInRange(player, 4)
            || !CanSee(player)
            || held is not { Count: > 0, Holder.Id: ItemIds.GoldIngot })
        {
            return false;
        }

        await ConsumeInteractionItemAsync(player, hand);
        BeginAdmiring();
        return true;
    }

    private void BeginAdmiring()
    {
        admireTicks = 120;
        SetEquipment(EquipmentSlot.OffHand, ItemsRegistry.GetSingleItem(ItemsRegistry.GoldIngot));
        AttackTarget = null;
        SynchronizeMetadata();
    }

    protected override ValueTask OnHurtAsync(IEntity source)
    {
        if (admireTicks > 0)
        {
            admireTicks = 0;
            DropItem(GetEquipment(EquipmentSlot.OffHand));
            SetEquipment(EquipmentSlot.OffHand, ItemStack.Air);
        }

        foreach (var ally in GetEntitiesNear(16).OfType<Piglin>().Where(ally => !ally.IsBaby))
        {
            if (ally.IsValidTarget(source))
                ally.AlertedTarget = source;
        }

        if (source is ILiving attacker)
            PiglinBruteAi.AlertFromPiglin(this, attacker, GetEntitiesNear(16).OfType<PiglinBrute>());

        return default;
    }

    protected override async ValueTask TickMobAsync()
    {
        if (MobBitMask.HasFlag(MobBitmask.NoAi))
            return;
        var safe = Level.PiglinsSafe((Vector)Position.Floor());
        if (safe || IsImmuneToZombification)
        {
            TimeInOverworld = 0;
        }
        else if (++TimeInOverworld > 300)
        {
            PlayMobSound("converted_to_zombified");
            if (await ConvertToAsync(EntityType.ZombifiedPiglin) is not ZombifiedPiglin zombie)
                return;
            zombie.AddPotionEffect((int)PotionEffect.Nausea - 1, 200);
            return;
        }
        if (admireTicks > 0)
        {
            if (--admireTicks == 0)
            {
                if (!IsBaby)
                {
                    SetEquipment(EquipmentSlot.OffHand, ItemStack.Air);
                    var table = LootTables.All["minecraft:gameplay/piglin_bartering"];
                    var context = new LootContext
                    {
                        Random = table.CreateRandom(Random.NextInt64()),
                        Origin = Position,
                        ThisEntity = this,
                        EntityVillagerVariant = LootEntityComponents.VillagerVariant
                    };
                    foreach (var stack in table.GetRandomItems(context))
                        DropItem(stack);
                }
                SynchronizeMetadata();
            }
            return;
        }
        if (AttackTarget == null && AiTick % 10 == 0 && (!IsBaby || GetEquipment(EquipmentSlot.OffHand).IsAir))
        {
            var gold = GetEntitiesNear(1.5f)
                .OfType<ItemEntity>()
                .FirstOrDefault(item => item.CanPickup && item.Item is { Count: > 0, Holder.Id: ItemIds.GoldIngot });
            // Taken as a player's pickup takes it, so gold something else took meanwhile isn't admired as well.
            if (gold?.TryTake(Level, 1, stack => stack.Holder.Id == ItemIds.GoldIngot) is { } taken)
            {
                PacketBroadcaster.QueuePacketToLevelInRange(Level, Position, new TakeItemEntityPacket { CollectedEntityId = gold.EntityId, CollectorEntityId = EntityId, PickupItemCount = 1 });
                if (taken.Emptied)
                    await gold.RemoveAsync();
                else
                    PacketBroadcaster.QueuePacketToLevelInRange(Level, gold.Position, new SetEntityDataPacket { EntityId = gold.EntityId, Entity = gold });
                BeginAdmiring();
            }
        }
    }

    internal void LoadCrossbow(bool loaded)
    {
        var weapon = GetEquipment(EquipmentSlot.MainHand);
        if (!weapon.Is(ItemsRegistry.Crossbow))
            return;
        var copy = new ItemStack(weapon, weapon.Count);
        copy[DataComponentType.ChargedProjectiles] = ComponentBuilder.ChargedProjectiles with
        {
            Value = loaded ? [ItemsRegistry.GetSingleItem(ItemsRegistry.Arrow)] : []
        };
        SetEquipment(EquipmentSlot.MainHand, copy);
    }

    internal void Shoot(IEntity target)
    {
        var origin = EyePosition - new VectorD(0, 0.1, 0);
        var delta = target.Position + new VectorD(0, target.Dimension.Height / 3, 0) - origin;
        delta.Y += Math.Sqrt(delta.X * delta.X + delta.Z * delta.Z) * 0.2;
        if (delta.Magnitude < 0.0001)
            return;
        var arrow = new Arrow
        {
            Level = Level,
            EntityId = Server.GetNextEntityId(),
            Position = origin,
            Type = EntityType.Arrow,
            Owner = this,
        };
        InitializeOffspringRandom?.Invoke(arrow);
        var deviation = 0.0172275f * (14 - 4 * (int)Level.LevelData.Difficulty);
        var direction = delta / delta.Magnitude + new VectorD(Random.NextSingle() - Random.NextSingle(), Random.NextSingle() - Random.NextSingle(), Random.NextSingle() - Random.NextSingle()) * deviation;
        arrow.Motion = direction * 1.6;
        Level.SpawnEntity(arrow);
        if (!Silent)
        {
            PacketBroadcaster.QueuePacketToLevelInRange(Level, Position, new SoundEntityPacket
            {
                EntityId = EntityId,
                SoundLocation = "minecraft:item.crossbow.shoot",
                Category = SoundCategory.Hostile,
                Volume = 1,
                Pitch = 1,
                Seed = Random.NextInt64()
            });
        }
    }

    protected override ValueTask OnDeathAsync(IEntity source)
    {
        foreach (var slot in Enum.GetValues<EquipmentSlot>())
        {
            if (!GetEquipment(slot).IsAir && Random.NextSingle() < GetEquipmentDropChance(slot))
                DropItem(GetEquipment(slot));
        }

        return default;
    }

    public override void Write(INetStreamWriter writer)
    {
        base.Write(writer);
        writer.WriteEntityMetadataType(16, EntityMetadataType.Boolean);
        writer.WriteBoolean(IsImmuneToZombification);
        writer.WriteEntityMetadataType(17, EntityMetadataType.Boolean);
        writer.WriteBoolean(IsBaby);
        writer.WriteEntityMetadataType(18, EntityMetadataType.Boolean);
        writer.WriteBoolean(Charging);
        writer.WriteEntityMetadataType(19, EntityMetadataType.Boolean);
        writer.WriteBoolean(false);
    }

    protected override void WriteAdditionalSave(INbtWriter writer)
    {
        writer.WriteBool("IsBaby", IsBaby);
        writer.WriteBool("IsImmuneToZombification", IsImmuneToZombification);
        writer.WriteInt("TimeInOverworld", TimeInOverworld);
        writer.WriteInt("ObsidianAdmireTicks", admireTicks);
    }

    protected override void ReadAdditionalSave(NbtCompound tag)
    {
        IsBaby = tag.TryGetBool("IsBaby", out var baby) && baby;
        IsImmuneToZombification = tag.TryGetBool("IsImmuneToZombification", out var immune) && immune;
        TimeInOverworld = Math.Max(0, tag.TryGetNumber<int>("TimeInOverworld", out var ticks) ? ticks : 0);
        admireTicks = Math.Clamp(tag.TryGetNumber<int>("ObsidianAdmireTicks", out var admire) ? admire : 0, 0, 120);
    }

    internal bool Admiring => admireTicks > 0;
}

internal enum PiglinSpawnReason
{
    Command,
    Structure,
}

internal sealed class PiglinAdmireGoal(Piglin piglin) : Goal
{
    public override GoalControls Controls => GoalControls.Move;
    public override bool CanStart() => piglin.Admiring;

    public override ValueTask StartAsync()
    {
        ((Navigator)piglin.Navigator!).Stop();
        piglin.MoveControl.Stop();
        return default;
}
}

internal sealed class PiglinMeleeGoal(Piglin piglin) : MeleeAttackGoal(piglin)
{
    public override bool CanStart() =>
        piglin.CanFight && !piglin.GetEquipment(EquipmentSlot.MainHand).Is(ItemsRegistry.Crossbow) && base.CanStart();

    public override bool CanContinue() =>
        piglin.CanFight
        && !piglin.GetEquipment(EquipmentSlot.MainHand).Is(ItemsRegistry.Crossbow)
        && base.CanContinue();
}

internal sealed class PiglinCrossbowGoal(Piglin piglin) : NavigationGoal(piglin, 1)
{
    private int chargeTicks;
    private long shootAt;
    private bool loaded;
    public override GoalControls Controls => GoalControls.Move | GoalControls.Look;
    public override bool TickEveryTick => true;

    public override bool CanStart() =>
        piglin.CanFight
        && piglin.GetEquipment(EquipmentSlot.MainHand).Is(ItemsRegistry.Crossbow)
        && piglin.AttackTarget is { } target
        && piglin.IsValidTarget(target);

    public override ValueTask StartAsync()
    {
        piglin.SetAggressive(true);
        return default;
    }

    public override ValueTask TickAsync()
    {
        var target = piglin.AttackTarget!;
        piglin.LookControl.LookAt(target);
        var visible = piglin.CanSee(target);
        if (!visible || !piglin.IsInRange(target, 8))
            MoveTo(target);
        else
            Navigation.Stop();
        if (loaded)
        {
            if (piglin.AiTick >= shootAt && visible)
            {
                piglin.Shoot(target);
                loaded = false;
                piglin.LoadCrossbow(false);
            }
        }
        else if (piglin.Charging)
        {
            if (++chargeTicks >= 25)
            {
                SetCharging(false);
                loaded = true;
                piglin.LoadCrossbow(true);
                shootAt = piglin.AiTick + piglin.Random.Next(20, 40);
        }
        }
        else if (visible && piglin.IsInRange(target, 8))
        {
            chargeTicks = 0;
            SetCharging(true);
        }
        return default;
    }

    private void SetCharging(bool value)
    {
        piglin.Charging = value;
        if (value)
            piglin.LivingBitMask |= LivingBitMask.HandActive;
        else
            piglin.LivingBitMask &= ~LivingBitMask.HandActive;
        piglin.SynchronizeMetadata();
    }

    public override void Stop()
    {
        base.Stop();
        loaded = false;
        SetCharging(false);
        piglin.LoadCrossbow(false);
        piglin.SetAggressive(false);
}
}
