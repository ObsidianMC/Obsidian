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
    private long duplicationCooldown;
    private bool dancing;
    private Vector? jukebox;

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

        return !MemoryStore.TryGet(VanillaMemories.LikedNoteblock, out var liked)
            || liked.Pos == point && AllayAi.IsNearRememberedNote(this, liked);
    }

    internal void ReceiveJukeboxEvent(Vector point, bool playing)
    {
        if (playing && (jukebox == null || jukebox == point))
            jukebox = point;
        else if (!playing && jukebox == point)
            jukebox = null;
        var next = jukebox != null;
        if (dancing != next)
        {
            dancing = next;
            SynchronizeMetadata();
    }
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
    internal bool WantsToPickUp(ItemStack stack)
    {
        var held = GetEquipment(EquipmentSlot.MainHand);
        return !held.IsAir
            && Level.LevelData.GetBooleanRule("mob_griefing")
            && held.Holder.Id == stack.Holder.Id
            && SamePotion(held, stack)
            && RoomFor(stack) > 0;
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
        if (Carried.IsAir || Level is not AbstractLevel level)
            return false;

        var stack = new ItemStack(Carried, Math.Min(count, Carried.Count));
        var direction = target - Position;
        var length = direction.Magnitude;
        var unit = length < 1.0E-5F ? VectorD.Zero : direction / length;
        var thrown = new ItemEntity
        {
            Level = level,
            EntityId = Server.GetNextEntityId(),
            Position = new VectorD(Position.X, EyePosition.Y - 0.2F, Position.Z),
            Item = stack,
            Motion = new VectorD(unit.X * 0.2F, unit.Y * 0.3F, unit.Z * 0.2F),
            CanPickup = false,
            Thrower = Uuid,
        };
        if (!level.TrySpawnEntity(thrown, hostOwned: true))
            return false;

        Carried.Count -= stack.Count;
        if (Carried.Count == 0)
            Carried = ItemStack.Air;
        return true;
    }

    public override async ValueTask TickAsync()
    {
        var level = Level;
        await base.TickAsync();
        if (!CanGoOnIn(level))
            return;

        // Vanilla's carrier pickup, healing and duplication cooldown follow the mob's travel.
        await this.PickUpCarriedAsync();
        if (!CanGoOnIn(level))
            return;

        if (AiTick % 10 == 0)
            Health = Math.Min(GetAttributeValue("minecraft:generic.max_health"), Health + 1);
        if (duplicationCooldown > 0 && --duplicationCooldown == 0)
            SynchronizeMetadata();
        if (level is AbstractLevel concrete)
            this.Notes.Tick(this, concrete);
    }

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
            if (!WantsToPickUp(stack))
                continue;

            // Component copies can call plugins. Prepare the stack before the take locks the item.
            var transfer = new ItemStack(stack, RoomFor(stack));
            if (!CanGoOnIn(level))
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
                if (!CanGoOnIn(level))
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
        if (dancing && duplicationCooldown == 0 && item is { Count: > 0, Holder.Id: ItemIds.AmethystShard })
        {
            await ConsumeInteractionItemAsync(player, hand);
            var child = (Allay)Level.GetNewEntitySpawner().WithEntityType(Type!.Value).AtPosition(Position).Spawn();
            duplicationCooldown = child.duplicationCooldown = 6000;
            SendEntityEvent(18);
            SynchronizeMetadata();
            child.SynchronizeMetadata();
        }
        else if (GetEquipment(EquipmentSlot.MainHand).IsAir && item is { Count: > 0 })
        {
            SetEquipment(EquipmentSlot.MainHand, new ItemStack(item, 1));
            MemoryStore.Set(VanillaMemories.LikedPlayer, player.Uuid);
            PersistenceRequired = true;
            await ConsumeInteractionItemAsync(player, hand);
            if (CanGoOnIn(level) && player.Level == level && ReferenceEquals(level.FindEntity(player.Uuid), player))
                PlayInteractionSound("minecraft:entity.allay.item_given", player);
        }
        else if (!GetEquipment(EquipmentSlot.MainHand).IsAir && (item == null || item.IsAir))
        {
            DropItem(GetEquipment(EquipmentSlot.MainHand));
            if (!Carried.IsAir)
                DropItem(Carried);
            SetEquipment(EquipmentSlot.MainHand, ItemStack.Air);
            Carried = ItemStack.Air;
            MemoryStore.Erase(VanillaMemories.LikedPlayer);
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

    protected override ValueTask TickMobAsync()
    {
        if (AiTick % 20 == 0 && jukebox is { } music)
        {
            var center = (VectorD)music + new VectorD(0.5, 0.5, 0.5);
            if ((center - Position).MagnitudeSquared() > 100 || Terrain.GetBlock(music)?.RegistryId != BlockIds.Jukebox)
                ReceiveJukeboxEvent(music, false);
        }
        return default;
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

    protected override void WriteAdditionalSave(INbtWriter writer)
    {
        writer.WriteLong("DuplicationCooldown", duplicationCooldown);
        if (!Carried.IsAir)
            writer.WriteTag(Carried.ToNbt("ObsidianCollected"));
    }

    protected override void ReadAdditionalSave(NbtCompound tag)
    {
        duplicationCooldown = Math.Max(0, tag.TryGetNumber<long>("DuplicationCooldown", out var ticks) ? ticks : 0);
        if (tag.TryGetTag<NbtArray<int>>("ObsidianLikedPlayer", out var owner) && owner.Count == 4)
            ReadLegacyPlayer(EntityNbt.UuidFromInts(owner.GetArray()));
        if (tag.TryGetTag<NbtCompound>("ObsidianCollected", out var item))
            Carried = item.ItemFromNbt() ?? ItemStack.Air;
        ReadLegacyCooldowns(tag);
    }

    // Saves from before the allay had a brain kept these in tags of their own. The brain's saved memories win.
    private void ReadLegacyPlayer(Guid player)
    {
        if (player != Guid.Empty && !MemoryStore.Has(VanillaMemories.LikedPlayer))
            MemoryStore.Set(VanillaMemories.LikedPlayer, player);
    }

    private void ReadLegacyCooldowns(NbtCompound tag)
    {
        if (tag.TryGetNumber<int>("ObsidianThrowCooldown", out var throwing)
            && throwing > 0
            && !MemoryStore.Has(VanillaMemories.ItemPickupCooldownTicks))
        {
            MemoryStore.Set(VanillaMemories.ItemPickupCooldownTicks, Math.Min(throwing, 60));
        }

        if (tag.TryGetNumber<int>("ObsidianNoteBlockTicks", out var ticks)
            && ticks > 0
            && !MemoryStore.Has(VanillaMemories.LikedNoteblock)
            && tag.TryGetTag<NbtArray<int>>("ObsidianNoteBlock", out var note)
            && note.Count == 3)
        {
            var point = note.GetArray();
            var position = new Vector(point[0], point[1], point[2]);
            MemoryStore.Set(
                VanillaMemories.LikedNoteblock,
                new GlobalPos { Dimension = Level.DimensionName, Pos = position });
            MemoryStore.Set(VanillaMemories.LikedNoteblockCooldownTicks, Math.Min(ticks, 600));
        }
    }
}
