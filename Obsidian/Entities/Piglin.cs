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

    /// <summary>
    /// Whether it dances, vanilla's <c>isDancing</c>. It follows the memory at the end of each brain tick, and clients
    /// see it from the level's next tick.
    /// </summary>
    internal bool Dancing { get; private set; }

    /// <summary>
    /// The ticks left until a baby that sees a baby hoglin sets out to ride it, or 0 before the wait is drawn. It counts
    /// only while the piglin is idle, and vanilla doesn't save it.
    /// </summary>
    internal int RideTicker { get; set; }

    // What clients are told of Dancing.
    private volatile bool showsDancing;

    /// <summary>
    /// Makes the random that decides whether it dances after a kill, from the level's game time. Replays set their own.
    /// </summary>
    internal Func<long, IRandomSource> CreateDanceRandom { get; set; } = gameTime => new LegacyRandomSource(gameTime);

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

    private static readonly (EquipmentSlot Slot, Item Armor)[] SpawnArmor =
    [
        (EquipmentSlot.Helmet, ItemsRegistry.GoldenHelmet),
        (EquipmentSlot.Chestplate, ItemsRegistry.GoldenChestplate),
        (EquipmentSlot.Leggings, ItemsRegistry.GoldenLeggings),
        (EquipmentSlot.Boots, ItemsRegistry.GoldenBoots),
    ];

    internal PiglinArmPose ArmPose
    {
        get
        {
            if (Dancing)
                return PiglinArmPose.Dancing;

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

    /// <summary>
    /// Makes the sound for what it does now, as vanilla's does when its activity changes. Unlike the sound it makes now
    /// and then, the ambient one also comes with an activity other than idling, such as riding.
    /// </summary>
    internal void PlayActivitySound()
    {
        // The voice's pitch is drawn even for a silent mob.
        var pitch = VoicePitch;
        PlaySound($"minecraft:entity.piglin.{PiglinAi.SoundKind(this)}", SoundVolume, pitch);
    }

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
        var brain = PiglinAi.CreateBrain(this);
        Brain = brain;
        brainMemories = [.. HappyGhastAi.Memories(brain), .. PiglinAi.OtherMemories];
    }

    // The memories vanilla's brain has, which plugin keys and the attack target, the target path's own, aren't among.
    private MemoryKey[] brainMemories = [];

    // Vanilla's LivingEntity.remove clears the brain's memories.
    public override async ValueTask RemoveAsync()
    {
        await base.RemoveAsync();
        foreach (var key in brainMemories)
            MemoryStore.Erase(key);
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

    // The replacement has been admitted and this piglin has left the level, so it receives nothing more. Its stacks
    // leave their slots before they're spawned.
    internal void DropConversionItems(AbstractLevel level, VectorD position, ItemStack? offHand)
    {
        ItemStack?[] carried;
        lock (carriedGate)
        {
            if (offHand is not null)
                ReleaseConvertedOffHand(offHand);

            carried = TakeInventory();
        }

        foreach (var item in carried.Prepend(offHand))
        {
            if (item is { Count: > 0 })
                ItemEntity.PublishDrop(ItemEntity.CreateDropAt(level, position, item));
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

    // Vanilla's Piglin.getTopPassenger: how many riders up from the hoglin a baby may sit.
    private const int MaxRidersBelow = 2;

    /// <summary>
    /// Boards <paramref name="vehicle"/>. A baby that boards a hoglin sits on the topmost of its first riders instead,
    /// up to the second one.
    /// </summary>
    internal override bool TryBoard(Entity vehicle, bool ignoreCooldown = false)
    {
        if (!IsBaby || vehicle is not Hoglin hoglin)
            return base.TryBoard(vehicle, ignoreCooldown);

        Entity seat = hoglin;
        for (var step = 0; step < MaxRidersBelow && seat.Passengers is [var rider, ..]; step++)
            seat = rider;

        return base.TryBoard(seat, ignoreCooldown);
    }

    internal void SetDancing(bool dancing)
    {
        if (Dancing == dancing)
            return;

        Dancing = dancing;
        if (Level is AbstractLevel level)
            level.EnqueueEntityAction(() => ShowDancing(level));
    }

    // Vanilla's entity tracker sends a changed flag in the next level tick, before the entities tick.
    private ValueTask ShowDancing(AbstractLevel level)
    {
        if (showsDancing == Dancing)
            return default;

        // One that changed levels meanwhile may have been shown there with the old flag, so that level's queue shows it.
        if (Level is AbstractLevel current && current != level)
        {
            current.EnqueueEntityAction(() => ShowDancing(current));
            return default;
        }

        showsDancing = Dancing;
        if (!IsRemoved)
            SynchronizeMetadata();

        return default;
    }

    // The arm swing is the brain's melee behaviour's.
    internal override async ValueTask PerformBrainMeleeAttackAsync(IEntity target) => await HurtTargetAsync(target);

    internal override async ValueTask<bool> InteractAsync(IPlayer player, InteractionHand hand)
    {
        if (IsBaby
            || Admiring
            || MemoryStore.Has(VanillaMemories.AdmiringDisabled)
            || !Alive
            || IsRemoved
            || Level is not AbstractLevel level)
        {
            return false;
        }

        // A plugin may implement the player, so all that's asked of them is asked here, once, before any lock.
        var gameMode = player.GameMode;
        if (player.Level != level || player.Health <= 0 || gameMode == GameMode.Spectator || !IsInRange(player, 4))
            return false;

        var inventory = player.Inventory;
        var slot = hand == InteractionHand.OffHand ? 45 : player.CurrentHeldItemSlot;
        if (inventory.GetItem(slot) is not ItemStack held)
            return false;

        var version = held.Version;
        if (!IsBarterCurrency(held))
            return false;

        var gold = new ItemStack(held, 1);
        var (offHand, drop) = PrepareAdmiringDrop(level);
        if (!inventory.TryLock(out var handLock))
            return false;

        using (handLock)
        using (level.TransferLock.Enter())
        {
            lock (carriedGate)
            {
                var isSameStack = ReferenceEquals(inventory.GetItem(slot), held)
                    && held.Count > 0
                    && held.Version == version;
                var hasMovedOn = player is PlayerBase host
                    && (host.Level != level || hand == InteractionHand.MainHand && host.CurrentHeldItemSlot != slot);

                // A hit that landed since the first look can have put it off gold.
                if (!isSameStack
                    || hasMovedOn
                    || MemoryStore.Has(VanillaMemories.AdmiringDisabled)
                    || !CanTakeGold(level, drop)
                    || !TrySwapOffHandForGold(level, offHand, gold, drop))
                {
                    return false;
                }

                // Vanilla's PiglinAi.holdInOffhand: it always drops the gold if it's killed.
                GuaranteeDrop(EquipmentSlot.OffHand);
                if (gameMode != GameMode.Creative && --held.Count == 0)
                    inventory.SetItem(slot, null);

                MemoryStore.Set(VanillaMemories.AdmiringItem, true, AdmireTicks);
            }
        }

        BeginAdmiring(offHand, gold, drop);
        if (gameMode != GameMode.Creative)
            await player.SendInventorySlotAsync(slot);

        return true;
    }

    private (EquipmentRead Hand, ItemEntity? Drop) PrepareAdmiringDrop(AbstractLevel level)
    {
        var hand = new EquipmentRead(EquipmentSlot.OffHand, GetEquipment(EquipmentSlot.OffHand));
        var drop = hand.Item.IsAir || hand.Item.Count <= 0
            ? null
            : ItemEntity.CreateDropAt(level, Position, hand.Item);
        return (hand, drop);
    }

    private bool CanTakeGold(AbstractLevel level, ItemEntity? drop) =>
        CanReceive(level) && !Admiring && (drop is null || drop.Position == Position);

    // What clients see of a hand-over, once the gold is the piglin's. The brain drops its target as it starts admiring
    // (PiglinAi.UpdateActivity). The memory of it came with the gold, under the level's transfer lock: a piglin that
    // turns at that moment drops the gold it admires.
    private void BeginAdmiring(EquipmentRead replaced, ItemStack gold, ItemEntity? drop)
    {
        drop?.BroadcastDrop();
        FinishEquipmentChange(replaced.Slot, gold, changed: AiTick != 0);
        MemoryStore.Erase(VanillaMemories.WalkTarget);
        NavigationBackend.Stop();
        SynchronizeMetadata();
    }

    // Vanilla's Piglin.hurtServer: once a hit from a living attacker lands, its brain reacts.
    protected override ValueTask OnHurtAsync(IEntity source)
    {
        // This hit's own attacker: hits overlap, so the last recorded source may be another's.
        var dealer = Incoming is IncomingHit hit ? hit.Attacker : source;
        if (Brain is null || dealer is not ILiving attacker)
            return default;

        return PiglinAi.ReactToHitAsync(this, attacker);
    }

    protected override ValueTask OnDeathAsync(IEntity source)
    {
        if (IsRemoved || Level is not AbstractLevel level || !level.LevelData.GetBooleanRule("mob_drops"))
            return default;

        // A death nothing dealt names the piglin itself as its source.
        var attacker = ReferenceEquals(source, this) ? null : source;

        // Vanilla's LivingEntity.dropAllDeathLoot: its loot table comes first, which is empty unless it's replaced. A
        // plugin's table or player can throw, and what the piglin carries drops all the same: it dies only once.
        try
        {
            DropEntityTable(attacker, IncomingDirectSource ?? attacker);
        }
        finally
        {
            DropCarriedItems(level);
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
        writer.WriteBoolean(showsDancing);
    }

    protected override void WriteAdditionalSave(INbtWriter writer)
    {
        writer.WriteBool("IsBaby", IsBaby);
        writer.WriteBool("CannotHunt", CannotHunt);
        writer.WriteBool("IsImmuneToZombification", IsImmuneToZombification);
        writer.WriteInt("TimeInOverworld", TimeInOverworld);
        SaveInventory(writer);
    }

    protected override void ReadAdditionalSave(NbtCompound tag)
    {
        IsBaby = tag.TryGetBool("IsBaby", out var baby) && baby;
        CannotHunt = tag.TryGetBool("CannotHunt", out var cannotHunt) && cannotHunt;
        IsImmuneToZombification = tag.TryGetBool("IsImmuneToZombification", out var immune) && immune;
        TimeInOverworld = Math.Max(0, tag.TryGetNumber<int>("TimeInOverworld", out var ticks) ? ticks : 0);

        LoadInventory(tag);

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
