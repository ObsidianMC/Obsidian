using Obsidian.API.AI;
using Obsidian.API.Inventory;
using Obsidian.API.Inventory.DataComponents;
using Obsidian.Entities.AI;
using Obsidian.Entities.AI.Brain;
using Obsidian.Nbt;
using Obsidian.Nbt.Interfaces;
using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.WorldData;

namespace Obsidian.Entities;

[MinecraftEntity("minecraft:allay")]
public sealed partial class Allay : PathfinderMob
{
    // The tags of Obsidian's own that saves from before the allay had a brain used.
    private static readonly string[] legacyTags =
    [
        "ObsidianLikedPlayer",
        "ObsidianCollected",
        "ObsidianThrowCooldown",
        "ObsidianNoteBlock",
        "ObsidianNoteBlockTicks",
    ];

    private long duplicationCooldown;
    private bool dancing;
    private Vector? jukebox;

    // Who gave it an item before its first tick built the brain, remembered once the brain is there.
    private Guid? pendingLikedPlayer;

    /// <summary>The stack it carries, apart from the item it holds: vanilla's one-slot inventory.</summary>
    internal ItemStack Carried { get; private set; } = ItemStack.Air;

    internal long DuplicationCooldown => duplicationCooldown;

    internal bool Dancing => dancing;

    internal Vector? Jukebox => jukebox;

    internal AllayNoteListener Notes { get; } = new();

    /// <summary>Whether it picks items up: with an item in hand and no throw in the last three seconds.</summary>
    internal bool CarrierPicksUp =>
        !this.MemoryStore.Has(VanillaMemories.ItemPickupCooldownTicks) && !GetEquipment(EquipmentSlot.MainHand).IsAir;

    internal bool AcceptsNoteAt(Vector point)
    {
        if (!AiEnabled || !Alive || IsRemoved || this.Notes.InFlight is not null)
            return false;

        // One added to the level hears notes before its first tick builds the brain, when it remembers no note block.
        return !MemoryStore.IsRegistered(VanillaMemories.LikedNoteblock)
            || !MemoryStore.TryGet(VanillaMemories.LikedNoteblock, out var liked)
            || liked.Pos == point && AllayAi.IsNearRememberedNote(this, liked);
    }

    internal void ReceiveJukeboxEvent(Vector point, bool playing)
    {
        if (playing)
        {
            if (!dancing)
            {
                jukebox = point;
                this.SetDancing(true);
            }
        }
        else if (jukebox is null || jukebox == point)
        {
            jukebox = null;
            this.SetDancing(false);
        }
    }

    private void SetDancing(bool value)
    {
        if (dancing == value || !AiEnabled || value && MemoryStore.Has(VanillaMemories.IsPanicking))
            return;

        dancing = value;
        SynchronizeMetadata();
    }

    public Allay()
    {
        Type = EntityType.Allay;

        // Vanilla's createNavigation: a flier that doesn't open doors but floats, searching up to 48 blocks.
        var navigation = NavigationBackend;
        navigation.Kind = AI.NavigationKind.Flying;
        navigation.CanOpenDoors = false;
        navigation.CanFloat = true;
        navigation.RequiredPathLength = 48;
        navigation.Speed = 0;
    }

    protected override bool UsesAi => true;
    internal override bool FlyingNavigation => true;
    internal override bool LevelsFlyingPitch => false;
    internal override bool MayBePushed => true;
    internal override bool IsPushable => Alive && !IsRemoved
        && Level is AbstractLevel level && level.IsMobTicking(Position);
    protected override bool CanDespawn => false;
    protected override bool TakesFallDamage => false;
    protected override string? SoundName => "allay";
    protected internal override string AmbientSound => GetEquipment(EquipmentSlot.MainHand).IsAir
        ? "minecraft:entity.allay.ambient_without_item"
        : "minecraft:entity.allay.ambient_with_item";
    protected override VectorD Travel() => VolumeMovement.Travel(this, true);

    protected override void ConfigureAi(IAiBuilder ai)
    {
        MoveControl = new AllayMoveControl(this);
        Brain = AllayAi.CreateBrain(this);
        if (pendingLikedPlayer is Guid giver)
        {
            MemoryStore.Set(VanillaMemories.LikedPlayer, giver);
            pendingLikedPlayer = null;
        }
    }

    private protected override void UpdateBrainActivity(MobBrain brain) => AllayAi.UpdateActivity(brain);

    protected override void FinalizeSpawn()
    {
        if (Level is not AbstractLevel level)
            return;

        var random = level.GrowthRandom;
        (double FollowBonus, bool LeftHanded) draws;
        lock (random)
        {
            draws = DrawMobSpawn(random);
        }

        ApplyMobSpawnDraws(draws);
    }

    public override ValueTask DamageAsync(IEntity source, float amount = 1) =>
        this.LikesPlayer(source.Uuid) ? default : base.DamageAsync(source, amount);

    internal override bool IsValidTarget(IEntity entity) =>
        !this.LikesPlayer(entity.Uuid) && base.IsValidTarget(entity);

    private bool LikesPlayer(Guid uuid) =>
        this.MemoryStore.Peek(VanillaMemories.LikedPlayer) is Guid liked && uuid == liked;

    /// <summary>Whether a stack is one it fetches: its held item, with the same potion, that it has room for.</summary>
    internal bool WantsToPickUp(ItemStack stack) => this.RoomToPickUp(stack) > 0;

    // How many of a stack it would take, or none of one it doesn't want. One call compares the stacks once, and a
    // component a plugin wrote can take part in that.
    private int RoomToPickUp(ItemStack stack)
    {
        var held = GetEquipment(EquipmentSlot.MainHand);
        return !held.IsAir
            && Level.LevelData.GetBooleanRule("mob_griefing")
            && held.Holder.Id == stack.Holder.Id
            && SamePotion(held, stack)
            ? RoomFor(stack)
            : 0;
    }

    private static bool SamePotion(ItemStack first, ItemStack second) => Equals(
        first.GetComponent<PotionContentsDataComponent>(DataComponentType.PotionContents),
        second.GetComponent<PotionContentsDataComponent>(DataComponentType.PotionContents));

    private int RoomFor(ItemStack stack)
    {
        if (Carried.IsAir)
            return stack.MaxStackSize;
        return Carried == stack ? Carried.MaxStackSize - Carried.Count : 0;
    }

    /// <summary>Throws up to a count of what it carries from just below its eyes toward a position.</summary>
    internal bool TryThrowCarried(int count, VectorD target)
    {
        var direction = target - Position;
        var length = direction.Magnitude;
        var unit = length < 1.0E-5F ? VectorD.Zero : direction / length;
        var motion = new VectorD(unit.X * 0.2F, unit.Y * 0.3F, unit.Z * 0.2F);
        return this.TryLaunchCarried(count, motion, 0.2F);
    }

    private bool TryLaunchCarried(int count, VectorD motion, float eyeOffset)
    {
        if (Carried.IsAir || Level is not AbstractLevel level)
            return false;

        var stack = new ItemStack(Carried, Math.Min(count, Carried.Count));
        var thrown = new ItemEntity
        {
            Level = level,
            EntityId = Server.GetNextEntityId(),
            Position = new VectorD(Position.X, EyePosition.Y - eyeOffset, Position.Z),
            Item = stack,
            Motion = motion,
            CanPickup = false,
            Thrower = Uuid,
        };
        if (!level.TryAddEntity(thrown, hostOwned: true))
            return false;

        // The spawn packet carries the throw, so clients see the item fly from its first tick.
        thrown.SpawnEntity(new Velocity(motion.X, motion.Y, motion.Z));

        Carried.Count -= stack.Count;
        if (Carried.Count == 0)
            Carried = ItemStack.Air;
        return true;
    }

    public override async ValueTask TickAsync()
    {
        var level = Level;
        await base.TickAsync();
        if (!this.IsStillIn(level))
            return;

        // Vanilla's carrier pickup, healing, duplication cooldown and note listener follow the mob's travel. None of
        // them asks for AI, so they run for an allay without it too.
        await this.PickUpCarriedAsync();
        if (!this.IsStillIn(level))
            return;

        if (AiTick % 10 == 0)
            Health = Math.Min(GetAttributeValue("minecraft:generic.max_health"), Health + 1);
        if (dancing && AiTick % 20 == 0 && this.ShouldStopDancing())
        {
            this.SetDancing(false);
            jukebox = null;
        }

        if (duplicationCooldown > 0 && --duplicationCooldown == 0)
            SynchronizeMetadata();

        if (level is AbstractLevel concrete)
            this.Notes.Tick(this, concrete);

        if (MemoryStore.Has(VanillaMemories.IsPanicking))
            this.SetDancing(false);
    }

    // Whether it's alive and still in the level a step began in, after work a plugin may have run in. Unlike
    // CanGoOnIn, it doesn't ask for AI.
    private bool IsStillIn(ILevel level) => Alive
        && !IsRemoved
        && ReferenceEquals(Level, level)
        && level is AbstractLevel resident
        && ReferenceEquals(resident.FindEntity(Uuid), this);

    private async ValueTask PickUpCarriedAsync()
    {
        if (!CarrierPicksUp)
            return;

        var bounds = BoundingBox;
        var level = Level;
        var reach = new BoundingBox(bounds.Min - VectorD.One, bounds.Max + VectorD.One);
        var touched = GetEntitiesNear(4)
            .OfType<ItemEntity>()
            .Where(item => item.CanPickup && MobTerrain.Overlaps(reach, item.BoundingBox))
            .ToArray();
        foreach (var item in touched)
        {
            var stack = item.Item;
            var room = this.RoomToPickUp(stack);
            if (room <= 0)
                continue;

            // Component copies can call plugins. Prepare the stack before the take locks the item.
            var transfer = new ItemStack(stack, room);
            if (!this.IsStillIn(level))
                return;
            if (item.TryTake(level, stack, transfer) is not { } taken)
                continue;

            var amount = taken.Stack.Count;
            if (Carried.IsAir)
                Carried = taken.Stack;
            else
                Carried.Count += amount;

            PacketBroadcaster.QueuePacketToLevelInRange(Level, Position, new TakeItemEntityPacket
            {
                CollectedEntityId = item.EntityId,
                CollectorEntityId = EntityId,
                PickupItemCount = amount,
            });
            if (taken.Emptied)
            {
                await item.RemoveAsync();
                if (!this.IsStillIn(level))
                    return;
            }
            else
                item.SendItemUpdate();
        }
    }

    internal override async ValueTask<bool> InteractAsync(IPlayer player, InteractionHand hand)
    {
        var level = Level;
        if (!Alive
            || IsRemoved
            || player.Level != level
            || player.GameMode == GameMode.Spectator)
        {
            return false;
        }

        var item = hand == InteractionHand.OffHand ? player.GetOffHandItem() : player.GetHeldItem();
        var template = GetEquipment(EquipmentSlot.MainHand);
        if (dancing
            && duplicationCooldown == 0
            && item is { Count: > 0 }
            && TagsRegistry.Item.DuplicatesAllays.Entries.Contains(item.Holder.Id))
        {
            if (level is AbstractLevel world)
                this.SpawnDuplicate(world);

            SendEntityEvent(18);
            PlayInteractionSound("minecraft:block.amethyst_block.chime", player);
            await ConsumeInteractionItemAsync(player, hand);
        }
        else if (template.IsAir && item is { Count: > 0 })
        {
            SetEquipment(EquipmentSlot.MainHand, new ItemStack(item, 1));
            if (MemoryStore.IsRegistered(VanillaMemories.LikedPlayer))
                MemoryStore.Set(VanillaMemories.LikedPlayer, player.Uuid);
            else
                pendingLikedPlayer = player.Uuid;
            PersistenceRequired = true;
            await ConsumeInteractionItemAsync(player, hand);
            if (this.IsStillIn(level)
                && player.Level == level
                && ReferenceEquals(level.FindEntity(player.Uuid), player))
            {
                PlayInteractionSound("minecraft:entity.allay.item_given", player);
            }
        }
        else if (hand == InteractionHand.MainHand && !template.IsAir && item.IsNullOrAir())
        {
            SetEquipment(EquipmentSlot.MainHand, ItemStack.Air);
            PlayInteractionSound("minecraft:entity.allay.item_taken", player);
            this.SwingForUse(hand, template, includeSelf: false);

            // Returning the template tosses the collected stack straight down from the generic throw height.
            this.TryLaunchCarried(Carried.Count, VectorD.Zero, 0.3F);
            MemoryStore.Erase(VanillaMemories.LikedPlayer);
            pendingLikedPlayer = null;
            var slots = PlayerBase.AddToInventory(player.Inventory, player.CurrentHeldItemSlot, template,
                player.GameMode == GameMode.Creative);
            foreach (var slot in slots)
            {
                await player.SendInventorySlotAsync(slot);
            }

            // The hand was empty when the use began. If it filled since and nothing else has room, the item drops.
            if (template.Count > 0)
                ItemEntity.DropUncounted(player, new ItemStack(template, template.Count));
        }
        else
        {
            return false;
        }

        return true;
    }

    private void PlayInteractionSound(string sound, IPlayer player)
    {
        if (Level is not AbstractLevel level)
            return;

        var position = Position;
        PacketBroadcaster.QueuePacketToLevelInRange(level, position, new SoundPacket
        {
            SoundLocation = sound,
            SoundPosition = new SoundPosition(position.X, position.Y, position.Z),
            Category = SoundCategory.Neutral,
            Volume = 2,
            Pitch = 1,
            Seed = level.NextSoundSeed(),
        }, player.EntityId);
    }

    private void SpawnDuplicate(AbstractLevel level)
    {
        var child = new Allay
        {
            Level = level,
            EntityId = Server.GetNextEntityId(),
            Position = Position,
            PersistenceRequired = true,
            duplicationCooldown = 6000,
        };
        child.Yaw = child.Random.NextSingle() * MathF.Tau;
        child.LookControl.HeadYaw = child.Yaw;

        // Breeding creates the child at the parent's feet without spawn finalization or level-random draws.
        child.InitializeAi(finalizeSpawn: false);

        // Vanilla starts the parent's cooldown before it adds the child, so a child that can't spawn costs it too.
        duplicationCooldown = 6000;
        SynchronizeMetadata();
        level.TrySpawnEntity(child, hostOwned: true);
    }

    private bool ShouldStopDancing()
    {
        if (jukebox is not Vector music)
            return true;

        var center = (VectorD)music + new VectorD(0.5, 0.5, 0.5);
        return (center - Position).MagnitudeSquared() >= 100
            || Terrain.GetBlock(music)?.RegistryId != BlockIds.Jukebox;
    }

    protected override ValueTask OnDeathAsync(IEntity source)
    {
        if (!GetEquipment(EquipmentSlot.MainHand).IsAir)
            DropItem(GetEquipment(EquipmentSlot.MainHand));
        if (!Carried.IsAir)
            DropItem(Carried);
        return default;
    }

    public override void Write(INetStreamWriter writer)
    {
        base.Write(writer);
        writer.WriteEntityMetadataType(16, EntityMetadataType.Boolean);
        writer.WriteBoolean(dancing);
        writer.WriteEntityMetadataType(17, EntityMetadataType.Boolean);
        writer.WriteBoolean(duplicationCooldown == 0);
    }

    internal override void WriteNbt(NbtCompound tag)
    {
        base.WriteNbt(tag);
        tag.Set(new NbtTag<bool>("CanPickUpLoot", CarrierPicksUp));

        // Like vanilla, one holding nothing saves no equipment, so the tag it was loaded with isn't carried over.
        if (this.SavedEquipment().Count == 0)
            tag.Remove("equipment");
    }

    protected override void WriteAdditionalSave(INbtWriter writer)
    {
        writer.WriteLong("DuplicationCooldown", duplicationCooldown);

        var inventory = new NbtList(Carried.IsAir ? NbtTagType.End : NbtTagType.Compound, "Inventory");
        if (!Carried.IsAir)
            inventory.Add(Carried.ToNbt());

        writer.WriteTag(inventory);
        writer.WriteTag(this.Notes.Save());

        var equipment = this.SavedEquipment();
        if (equipment.Count > 0)
            writer.WriteTag(equipment);
    }

    private NbtCompound SavedEquipment()
    {
        var equipment = new NbtCompound("equipment");
        foreach (var (slot, name) in SavedEquipmentSlots)
        {
            var stack = GetEquipment(slot);
            if (!stack.IsAir)
                equipment.Add(stack.ToNbt(name));
        }

        return equipment;
    }

    protected override void ReadAdditionalSave(NbtCompound tag)
    {
        // The saved flag describes carrier pickup. The generic mob equipment pickup path stays disabled.
        CanPickUpLoot = false;
        duplicationCooldown = Math.Max(0, tag.TryGetNumber<int>("DuplicationCooldown", out var ticks) ? ticks : 0);

        if (tag.TryGetTag<NbtList>("Inventory", out var inventory))
        {
            if (inventory.Count > 0 && inventory[0] is NbtCompound stack)
                Carried = stack.ItemFromNbt() ?? ItemStack.Air;
        }
        else if (!tag.HasTag("Inventory") && tag.TryGetTag<NbtCompound>("ObsidianCollected", out var item))
        {
            Carried = item.ItemFromNbt() ?? ItemStack.Air;
        }

        if (tag.TryGetTag<NbtCompound>("listener", out var listener))
            this.Notes.Load(listener);

        var memories = tag.TryGetTag<NbtCompound>("Brain", out var brain)
            && brain.TryGetTag<NbtCompound>("memories", out var savedMemories)
            ? savedMemories
            : null;
        if (memories?.HasTag(VanillaMemories.LikedPlayer.Identifier) != true
            && tag.TryGetTag<NbtArray<int>>("ObsidianLikedPlayer", out var owner)
            && owner.Count == 4)
        {
            ReadLegacyPlayer(EntityNbt.UuidFromInts(owner.GetArray()));
        }

        ReadLegacyCooldowns(tag, memories);

        // Those tags are consumed, so a later save doesn't bring them back: dropped from the tags the entity save
        // carries over, and known to Mob.Persistence's saveFields, so its unknown-tag copy skips them too.
        foreach (var name in legacyTags)
            UnmodeledData.Remove(name);
    }

    // Saves from before the allay had a brain kept these in tags of their own. The brain's saved memories win.
    private void ReadLegacyPlayer(Guid player)
    {
        if (player != Guid.Empty && !MemoryStore.Has(VanillaMemories.LikedPlayer))
            MemoryStore.Set(VanillaMemories.LikedPlayer, player);
    }

    private void ReadLegacyCooldowns(NbtCompound tag, NbtCompound? memories)
    {
        if (tag.TryGetNumber<int>("ObsidianThrowCooldown", out var throwing)
            && throwing > 0
            && memories?.HasTag(VanillaMemories.ItemPickupCooldownTicks.Identifier) != true)
        {
            MemoryStore.Set(VanillaMemories.ItemPickupCooldownTicks, Math.Min(throwing, 60));
        }

        if (tag.TryGetNumber<int>("ObsidianNoteBlockTicks", out var ticks)
            && ticks > 0
            && tag.TryGetTag<NbtArray<int>>("ObsidianNoteBlock", out var note)
            && note.Count == 3)
        {
            if (memories?.HasTag(VanillaMemories.LikedNoteblock.Identifier) != true)
            {
                var point = note.GetArray();
                var position = new Vector(point[0], point[1], point[2]);
                MemoryStore.Set(
                    VanillaMemories.LikedNoteblock,
                    new GlobalPos { Dimension = Level.DimensionName, Pos = position });
            }

            if (memories?.HasTag(VanillaMemories.LikedNoteblockCooldownTicks.Identifier) != true)
                MemoryStore.Set(VanillaMemories.LikedNoteblockCooldownTicks, Math.Min(ticks, 600));
        }
    }
}
