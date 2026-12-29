using Obsidian.API.AI;
using Obsidian.API.Inventory;
using Obsidian.API.Inventory.DataComponents;
using Obsidian.API.Loot;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.Entities.AI.Brain;
using Obsidian.Nbt;
using Obsidian.Nbt.Interfaces;
using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.WorldData;
using System.Threading;

namespace Obsidian.Entities;

[MinecraftEntity("minecraft:piglin")]
public sealed partial class Piglin : PathfinderMob, IAgeable
{
    private static readonly EntityAttributeModifier BabySpeed = new("minecraft:baby", 0.2f, AttributeOperation.MulBase);
    private volatile bool isBaby;
    private readonly Lock admirationGate = new();

    internal override float GetWalkTargetValue(Vector position) =>
        -WalkLightValue(position);

    public bool IsBaby
    {
        get => isBaby;
        set
        {
            var changed = isBaby != value;
            isBaby = value;
            if (changed)
                BoundingBox = Dimension.CreateBBFromPosition(Position);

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

            if (changed && Grid is not null)
                SynchronizeMetadata();
        }
    }

    public bool IsImmuneToZombification { get; set; }
    internal int TimeInOverworld { get; set; }

    /// <summary>Why it spawned, which <see cref="FinalizeFrom"/> asks.</summary>
    internal PiglinSpawnReason SpawnReason { get; set; }

    /// <summary>Vanilla's <c>cannotHunt</c>, as a bastion's piglins are saved: it leaves hoglins alone.</summary>
    internal bool CannotHunt { get; set; }

    /// <summary>Whether clients see it draw a crossbow, vanilla's <c>isChargingCrossbow</c>.</summary>
    internal bool Charging { get; private set; }

    // What the weapon it held as its tick began adds to its hits.
    private float weaponDamage;

    // The adult's box, vanilla's EntityType.PIGLIN size, and a baby's box and eyes, vanilla's BABY_DIMENSIONS, which
    // aren't the adult's scaled.
    private const float AdultWidth = 0.6f;
    private const float AdultHeight = 1.95f;
    private const float BabyWidth = 0.49f;
    private const float BabyHeight = 0.98f;
    private const float BabyEyeHeight = 0.78f;

    // Vanilla's Piglin.finalizeSpawn chances.
    private const float BabyChance = 0.2f;
    private const float CrossbowChance = 0.5f;
    private const float ArmorChance = 0.1f;

    // Vanilla's AbstractPiglin.CONVERSION_TIME.
    private const int ConversionTicks = 300;

    // How long it admires gold, as vanilla's memory of it counts: it's still there at 0, so that's one tick more.
    private const int AdmireTicks = 119;

    private static readonly (EquipmentSlot Slot, Item Armor)[] SpawnArmor =
    [
        (EquipmentSlot.Helmet, ItemsRegistry.GoldenHelmet),
        (EquipmentSlot.Chestplate, ItemsRegistry.GoldenChestplate),
        (EquipmentSlot.Leggings, ItemsRegistry.GoldenLeggings),
        (EquipmentSlot.Boots, ItemsRegistry.GoldenBoots),
    ];

    /// <summary>
    /// The eight stacks it carries besides what it holds and wears, vanilla's <c>inventory</c>. It drops them as it
    /// turns. Nothing puts items there yet, and they aren't saved (docs/known-gaps/piglins.md).
    /// </summary>
    internal ItemStack?[] Inventory { get; } = new ItemStack?[8];

    internal PiglinArmPose ArmPose
    {
        get
        {
            // Any gold thing in its off hand counts, whether or not it still has the memory of admiring it.
            if (PiglinSensor.IsLoved(GetEquipment(EquipmentSlot.OffHand)))
                return PiglinArmPose.AdmiringItem;

            var weapon = GetEquipment(EquipmentSlot.MainHand);
            if (IsAggressive && CombatItems.IsTool(weapon))
                return PiglinArmPose.AttackingWithMeleeWeapon;

            if (Charging)
                return PiglinArmPose.CrossbowCharge;

            var aims = IsHolding(ItemsRegistry.Crossbow) && !MobCrossbow.LoadOf(weapon).IsEmpty;
            return aims ? PiglinArmPose.CrossbowHold : PiglinArmPose.Default;
        }
    }

    public Piglin()
    {
        Type = EntityType.Piglin;

        // Vanilla's AbstractPiglin constructor lets every piglin pick up items.
        CanPickUpLoot = PicksUpLootByDefault;
    }

    private protected override bool PicksUpLootByDefault => true;

    // It takes gold through its own pickup (TryPickUpGoldAsync) and nothing else yet, so the shared one takes nothing.
    private protected override bool WantsToPickUp(ItemStack item) => false;

    // Vanilla's Piglin.getDefaultDimensions: a baby has its own size, which the scale attribute scales.
    public override EntityDimension Dimension
    {
        get => IsBaby ? ScaleDimensions(BabyWidth, BabyHeight) : ScaleDimensions(AdultWidth, AdultHeight);
        protected set { }
    }

    // The sizes above are the baby's own already.
    protected override float DimensionScale => 1;

    internal override float EyeHeight => IsBaby ? BabyEyeHeight * AttributeScale : base.EyeHeight;

    protected override bool UsesAi => true;
    internal override bool Hostile => true;
    private protected override bool KeepsExactFollowRange => true;
    private protected override bool ShowsFullHitsOnly => true;
    protected override string? SoundName => "piglin";
    protected override SoundCategory MobSoundCategory => SoundCategory.Hostile;
    protected override int GetExperienceReward() => 5;

    // Vanilla applies a held item's modifiers as a living entity ticks (LivingEntity.detectEquipmentUpdates).
    protected internal override float AttackDamage => base.AttackDamage + weaponDamage;

    // Vanilla's AbstractPiglin.playAmbientSound: only while idle, and then the sound of what it notices.
    protected internal override string? AmbientSound => Brain?.IsActive(BrainActivity.Idle) == true
        ? $"minecraft:entity.piglin.{PiglinAi.SoundKind(this)}"
        : null;

    /// <summary>Whether it admires gold: the brain's memory of it is the only clock for that.</summary>
    internal bool Admiring => MemoryStore.Has(VanillaMemories.AdmiringItem);

    /// <summary>Vanilla's <c>isConverting</c>: whether where it stands is turning it into a zombified piglin.</summary>
    internal bool IsConverting => !IsImmuneToZombification
        && AiEnabled
        && !Level.PiglinsSafe((Vector)Position.Floor());

    /// <summary>Vanilla's <c>PiglinAi.isBarterCurrency</c>: a gold ingot.</summary>
    internal static bool IsBarterCurrency(ItemStack item) => item is { Count: > 0, Holder.Id: ItemIds.GoldIngot };

    protected override void FinalizeSpawn()
    {
        if (Level is AbstractLevel level)
            FinalizeFrom(level.GrowthRandom);
    }

    // A spawner's piglin from bare spawn data finalizes from the random the spawner draws from.
    internal override SpawnCompanions FinalizeBareSpawn(AbstractLevel level, IRandomSource random)
    {
        FinalizeFrom(random);
        return default;
    }

    // Vanilla's Piglin.finalizeSpawn. The level's random decides its age, the time until its first hunt, an adult's gold
    // armor, the enchantments and Mob's draws, in that order; only the weapon comes from the mob's own. A structure's
    // piglin has its age and weapon from the structure.
    private void FinalizeFrom(IRandomSource random)
    {
        var fromStructure = SpawnReason == PiglinSpawnReason.Structure;
        var baby = IsBaby;
        int huntCooldown;
        var armor = new List<(EquipmentSlot Slot, Item Armor)>();
        lock (random)
        {
            baby |= !fromStructure && random.NextFloat() < BabyChance;
            huntCooldown = PiglinAnger.DrawHuntCooldown(random);
            if (!baby)
                armor.AddRange(SpawnArmor.Where(_ => random.NextFloat() < ArmorChance));
        }

        if (baby)
            IsBaby = true;
        else if (!fromStructure)
            SetEquipment(EquipmentSlot.MainHand, ItemsRegistry.GetSingleItem(PickSpawnWeapon()));

        MemoryStore.Set(VanillaMemories.HuntedRecently, true, huntCooldown);
        foreach (var (slot, piece) in armor)
            SetEquipment(slot, ItemsRegistry.GetSingleItem(piece));

        (double FollowBonus, bool LeftHanded) draws;
        lock (random)
        {
            PopulateEquipmentEnchantmentsFromLevel(random, SpecialDifficulty);
            draws = DrawMobSpawn(random);
        }

        ApplyMobSpawnDraws(draws);
    }

    // Vanilla's Piglin.createSpawnWeapon, from the mob's own random.
    private Item PickSpawnWeapon()
    {
        if (Random.NextSingle() < CrossbowChance)
            return ItemsRegistry.Crossbow;

        return Random.Next(10) == 0 ? ItemsRegistry.GoldenSpear : ItemsRegistry.GoldenSword;
    }

    // Vanilla's piglin has no goals: its brain runs it.
    protected override void ConfigureAi(IAiBuilder ai)
    {
        // Vanilla's PathNavigation has no speed until its first path.
        NavigationBackend.Speed = 0;
        NavigationBackend.CanOpenDoors = true;
        Brain = PiglinAi.CreateBrain(this);
    }

    private protected override bool AppliesArmorOnTick => true;

    private protected override void OnTickStarted()
    {
        weaponDamage = GetWeaponDamage(GetEquipment(EquipmentSlot.MainHand));
        ApplyWornArmor();
    }

    // Vanilla's Piglin.customServerAiStep: the activity after the brain, then AbstractPiglin's zombification.
    private protected override void UpdateBrainActivity(MobBrain brain)
    {
        PiglinAi.UpdateActivity(this, brain);

        if (!IsConverting)
            TimeInOverworld = 0;
        else if (++TimeInOverworld > ConversionTicks)
            brain.Defer(ZombifyAsync);
    }

    // Vanilla's Piglin.finishConversion: it drops the gold it admires and what it carries, then turns with the rest.
    private async ValueTask ZombifyAsync()
    {
        if (!IsDueToTurn())
            return;

        var zombification = new Zombification(KeepsLootPickup: true, IsDueToTurn);
        await ConvertToAsync(EntityType.ZombifiedPiglin, keepHealth: false, zombification);
    }

    private bool IsDueToTurn() => IsConverting && TimeInOverworld > ConversionTicks;

    // The replacement has been admitted. Keep each stack in its slot until the level accepts its drop.
    internal void DropConversionItems(AbstractLevel level, VectorD position, ItemStack? offHand)
    {
        if (offHand is not null)
        {
            var drop = ItemEntity.CreateDropAt(level, position, offHand);
            ItemEntity.PublishDrop(drop, () => ReleaseConvertedOffHand(offHand));
        }

        for (var slot = 0; slot < Inventory.Length; slot++)
        {
            if (Inventory[slot] is not { Count: > 0 } carried)
                continue;

            var carriedSlot = slot;
            var drop = ItemEntity.CreateDropAt(level, position, carried);
            ItemEntity.PublishDrop(drop, () => Inventory[carriedSlot] = null);
        }
    }

    // Vanilla's Piglin.canUseNonMeleeWeapon: a crossbow or a spear.
    internal override bool CanUseNonMeleeWeapon(ItemStack item) =>
        item.Is(ItemsRegistry.Crossbow) || KineticSpear.Of(item) is not null;

    private protected override ValueTask TickHeldWeaponAsync(ItemUse use) => TickSpearAsync(use);

    internal void SetCharging(bool charging)
    {
        if (Charging == charging)
            return;

        Charging = charging;
        SynchronizeMetadata();
    }

    // The arm swing is the brain's melee behaviour's.
    internal override async ValueTask PerformBrainMeleeAttackAsync(IEntity target) => await HurtTargetAsync(target);

    internal override async ValueTask<bool> InteractAsync(IPlayer player, InteractionHand hand)
    {
        var held = hand == InteractionHand.OffHand ? player.GetOffHandItem() : player.GetHeldItem();
        if (IsBaby
            || Admiring
            || MemoryStore.Has(VanillaMemories.AdmiringDisabled)
            || !Alive
            || IsRemoved
            || player.Level != Level
            || player.Health <= 0
            || player.GameMode == GameMode.Spectator
            || !IsInRange(player, 4)
            || !CanSee(player)
            || Level is not AbstractLevel level
            || held is null
            || !IsBarterCurrency(held))
        {
            return false;
        }

        // Read before the claim: nothing that can throw stands between the claim and the block that releases it.
        var slot = hand == InteractionHand.OffHand ? 45 : player.CurrentHeldItemSlot;
        var version = held.Version;
        var gold = ItemsRegistry.GetSingleItem(ItemsRegistry.GoldIngot);
        if (!TryClaimAdmiration())
            return false;

        try
        {
            var (offHand, drop) = PrepareAdmiringDrop(level);
            if (!player.Inventory.TryLock(out var handLock))
                return false;

            using (handLock)
            using (level.TransferLock.Enter())
            {
                // A hit that landed since the first look can have put it off gold.
                if (player.Level != level || !MatchesInteractionItem(player, hand, slot, held, version)
                    || MemoryStore.Has(VanillaMemories.AdmiringDisabled)
                    || !CanTakeGold(level, drop)
                    || !TrySwapOffHandForGold(level, offHand, gold, drop))
                {
                    return false;
                }

                if (player.GameMode != GameMode.Creative && --held.Count == 0)
                    player.Inventory.SetItem(slot, null);

                MemoryStore.Set(VanillaMemories.AdmiringItem, true, AdmireTicks);
            }

            BeginAdmiring(gold, drop);
        }
        finally
        {
            ReleaseAdmirationClaim();
        }

        if (player.GameMode != GameMode.Creative)
            await player.SendInventorySlotAsync(slot);
        return true;
    }

    // Taking or dropping the gold and changing its memory go together, as in PiglinAi.mobInteract and wasHurtBy. A
    // second taker gives up; a hit waits its turn, so it always sees the gold a taker was given. Nothing awaits
    // between a claim and its release.
    private bool TryClaimAdmiration() => admirationGate.TryEnter();

    private void ReleaseAdmirationClaim() => admirationGate.Exit();

    private (EquipmentRead Hand, ItemEntity? Drop) PrepareAdmiringDrop(AbstractLevel level)
    {
        var hand = new EquipmentRead(EquipmentSlot.OffHand, GetEquipment(EquipmentSlot.OffHand));
        var drop = hand.Item.IsAir || hand.Item.Count <= 0
            ? null
            : ItemEntity.CreateDropAt(level, Position, hand.Item);
        return (hand, drop);
    }

    private bool CanTakeGold(AbstractLevel level, ItemEntity? drop) =>
        Alive && !Admiring && IsTravelResident(level) && (drop is null || drop.Position == Position);

    // The brain drops its target as it starts admiring (PiglinAi.UpdateActivity). The taker has set the memory of it
    // with the gold, under the level's transfer lock: a piglin that turns at that moment drops the gold it admires.
    private void BeginAdmiring(ItemStack gold, ItemEntity? drop)
    {
        // Vanilla's PiglinAi.holdInOffhand: it drops what it held there, and always drops the gold if it's killed.
        drop?.BroadcastDrop();
        FinishEquipmentChange(EquipmentSlot.OffHand, gold, changed: AiTick != 0);
        GuaranteeDrop(EquipmentSlot.OffHand);
        MemoryStore.Erase(VanillaMemories.WalkTarget);
        NavigationBackend.Stop();
        SynchronizeMetadata();
    }

    /// <summary>
    /// Trades the gold it admired for loot, dropped where it stands. The rules are still Obsidian's own: vanilla's
    /// throws the loot at a player and draws it from the table's random sequence.
    /// </summary>
    internal void Barter()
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

        SynchronizeMetadata();
    }

    // Vanilla's Piglin.hurtServer: once a hit from a living attacker lands, its brain reacts.
    protected override ValueTask OnHurtAsync(IEntity source)
    {
        // Obsidian's own rule until vanilla's item handling is built: any hit makes it drop the gold it admires.
        ItemStack? admired = null;
        lock (admirationGate)
        {
            if (Admiring)
            {
                MemoryStore.Erase(VanillaMemories.AdmiringItem);
                admired = GetEquipment(EquipmentSlot.OffHand);
                SetEquipment(EquipmentSlot.OffHand, ItemStack.Air);
            }
        }

        if (admired is not null)
            DropItem(admired);

        // This hit's own attacker: hits overlap, so the last recorded source may be another's.
        var dealer = Incoming is IncomingHit hit ? hit.Attacker : source;
        if (Brain is null || dealer is not ILiving attacker)
            return default;

        return PiglinAi.ReactToHitAsync(this, attacker);
    }

    protected override async ValueTask TickMobAsync()
    {
        var looksForGold = AiEnabled && AttackTarget is null && !Admiring && AiTick % 10 == 0;
        if (looksForGold && (!IsBaby || GetEquipment(EquipmentSlot.OffHand).IsAir))
            await TryPickUpGoldAsync();
    }

    private async ValueTask TryPickUpGoldAsync()
    {
        if (Level is not AbstractLevel level || !CanPickUpLoot || !level.LevelData.GetBooleanRule("mob_griefing"))
            return;

        var source = GetEntitiesNear(1.5f)
            .OfType<ItemEntity>()
            .FirstOrDefault(item => item.CanPickup && IsBarterCurrency(item.Item));
        // The stack it takes is the one checked here: the item can have been given another since the search.
        if (source?.Item is not ItemStack expected || !IsBarterCurrency(expected))
            return;

        var gold = ItemsRegistry.GetSingleItem(ItemsRegistry.GoldIngot);
        ItemEntity.Taken taken;
        if (!TryClaimAdmiration())
            return;

        try
        {
            var (hand, drop) = PrepareAdmiringDrop(level);
            using (level.TransferLock.Enter())
            {
                if (!CanPickUpLoot
                    || !level.LevelData.GetBooleanRule("mob_griefing")
                    || !source.CanTake(level, expected)
                    || !CanTakeGold(level, drop)
                    || !TrySwapOffHandForGold(level, hand, gold, drop))
                {
                    return;
                }

                taken = source.TakeKnownStack(expected, gold);
                MemoryStore.Set(VanillaMemories.AdmiringItem, true, AdmireTicks);
            }

            BeginAdmiring(gold, drop);
        }
        finally
        {
            ReleaseAdmirationClaim();
        }

        PacketBroadcaster.QueuePacketToLevelInRange(level, Position, new TakeItemEntityPacket
        {
            CollectedEntityId = source.EntityId,
            CollectorEntityId = EntityId,
            PickupItemCount = 1
        });
        if (taken.Emptied)
        {
            await source.RemoveAsync();
        }
        else
        {
            PacketBroadcaster.QueuePacketToLevelInRange(
                level,
                source.Position,
                new SetEntityDataPacket { EntityId = source.EntityId, Entity = source });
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
        writer.WriteBool("CannotHunt", CannotHunt);
        writer.WriteBool("IsImmuneToZombification", IsImmuneToZombification);
        writer.WriteInt("TimeInOverworld", TimeInOverworld);
    }

    protected override void ReadAdditionalSave(NbtCompound tag)
    {
        IsBaby = tag.TryGetBool("IsBaby", out var baby) && baby;
        CannotHunt = tag.TryGetBool("CannotHunt", out var cannotHunt) && cannotHunt;
        IsImmuneToZombification = tag.TryGetBool("IsImmuneToZombification", out var immune) && immune;
        TimeInOverworld = Math.Max(0, tag.TryGetNumber<int>("TimeInOverworld", out var ticks) ? ticks : 0);

        // Saves from before it had a brain counted the ticks left, down to 0 as it was done. The memory is still there
        // at 0 and gone the tick after.
        if (tag.TryGetNumber<int>("ObsidianAdmireTicks", out var admires) && admires > 0 && !Admiring)
            MemoryStore.Set(VanillaMemories.AdmiringItem, true, Math.Min(admires - 1, AdmireTicks));
    }
}

/// <summary>Why a piglin spawned, as far as its spawn setup cares.</summary>
internal enum PiglinSpawnReason
{
    /// <summary>Any spawn that rolls its age and weapon.</summary>
    Command,

    /// <summary>Part of a structure, which decides its age and weapon.</summary>
    Structure,
}
