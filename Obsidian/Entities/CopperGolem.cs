using Obsidian.API.AI;
using Obsidian.API.Blocks;
using Obsidian.Entities.AI.Brain;
using Obsidian.API.Inventory;
using Obsidian.Entities.AI;
using Obsidian.Nbt;
using Obsidian.Nbt.Interfaces;
using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.WorldData;

namespace Obsidian.Entities;

[MinecraftEntity("minecraft:copper_golem")]
public sealed partial class CopperGolem : PathfinderMob
{
    // Vanilla's AbstractGolem.getAmbientSound: no ambient sound.
    protected internal override string? AmbientSound => null;
    internal override float EyeHeight => 0.8125f;

    private static readonly string[] WeatherStates = ["unaffected", "exposed", "weathered", "oxidized"];
    private static readonly string[] StatueFacings = ["south", "west", "north", "east"];

    private int weather;

    /// <summary>How weathered the golem is, from 0 (unaffected) to 3 (oxidized).</summary>
    internal int Weather
    {
        get => weather;
        set => weather = Math.Clamp(value, 0, WeatherStates.Length - 1);
    }
    private long nextWeather = -1;
    private int interactionState;

    // The bolt that last cleaned it, which cleans it only once however many ticks it strikes.
    private Guid lastLightningBolt;

    public CopperGolem()
    {
        Type = EntityType.CopperGolem;
        // Vanilla's CopperGolem constructor sets these fire and damage pathfinding costs.
        SetPathfindingMalus(PathType.FIRE_IN_NEIGHBOR, 16);
        SetPathfindingMalus(PathType.DAMAGING_IN_NEIGHBOR, 16);
        SetPathfindingMalus(PathType.FIRE, -1);
    }

    internal long WeatherDeadline
    {
        get => nextWeather;
        set => nextWeather = value;
    }

    internal int InteractionState => interactionState;

    internal Vector? OpenedChest { get; set; }

    internal ItemStack Carried => GetEquipment(EquipmentSlot.MainHand);

    internal void SetCarried(ItemStack item)
    {
        var changed = SetEquipmentAndReportChange(EquipmentSlot.MainHand, item);
        EmitCarriedChange(item, changed);
    }

    internal void StoreCarriedTransfer(ItemStack item, bool pickedUp)
    {
        StoreEquipment(EquipmentSlot.MainHand, item);
        if (pickedUp)
            GuaranteeDrop(EquipmentSlot.MainHand);
    }

    internal void FinishCarriedTransfer(ItemStack item, bool changed)
    {
        var notify = changed && AiTick != 0;
        FinishEquipmentChange(EquipmentSlot.MainHand, item, notify);
        EmitCarriedChange(item, notify);
    }

    private void EmitCarriedChange(ItemStack item, bool changed)
    {
        if (changed && Level is AbstractLevel level)
        {
            // LivingEntity.onEquipItem chooses the event from the incoming stack's component.
            var gameEvent = EquippableSlot(item) is null ? MobGameEvent.Unequip : MobGameEvent.Equip;
            level.EmitGameEvent(gameEvent, Position, this);
        }
    }

    internal void PlayGolemSound(string sound)
    {
        if (Silent || Level is not AbstractLevel level)
            return;

        PlaySoundAt(level, Position, sound, MobSoundCategory, EntityId);
    }

    private static void PlaySoundAt(
        AbstractLevel level, VectorD position, string sound, SoundCategory category, params int[] excluded)
    {
        level.PacketBroadcaster.BroadcastToLevelInRange(level, position, new SoundPacket
        {
            SoundLocation = sound,
            SoundPosition = new SoundPosition(position.X, position.Y, position.Z),
            Category = category,
            Volume = 1,
            Pitch = 1,
            Seed = level.NextSoundSeed(),
        }, excluded);
    }

    internal void SetInteractionState(int state)
    {
        if (interactionState == state)
            return;

        interactionState = state;
        SynchronizeMetadata();
    }

    // Vanilla's CopperGolem.thunderHit: struck like anything living, and the first time a bolt strikes it, it loses a
    // stage of weathering and starts weathering afresh.
    internal override async ValueTask ThunderHitAsync(LightningBolt bolt)
    {
        await base.ThunderHitAsync(bolt);
        if (bolt.Uuid == lastLightningBolt)
            return;

        lastLightningBolt = bolt.Uuid;
        if (weather == 0)
            return;

        weather--;
        // Lightning invalidates the deadline; the next server tick draws its replacement from the level random.
        nextWeather = -1;
        SynchronizeMetadata();
    }

    protected override bool UsesAi => true;
    protected override bool CanDespawn => false;
    // Vanilla's CopperGolemOxidationLevels: exposed golems sound like unaffected ones; weathered and oxidized ones have
    // sounds of their own.
    protected override string? SoundName => weather switch
    {
        2 => "copper_golem_weathered",
        3 => "copper_golem_oxidized",
        _ => "copper_golem"
    };
    protected override void FinalizeSpawn()
    {
        PersistenceRequired = true;
        if (Level is not AbstractLevel level)
            return;

        PlayGolemSound("minecraft:entity.copper_golem.spawn");
        var random = level.GrowthRandom;
        (double FollowBonus, bool LeftHanded) draws;
        lock (random)
        {
            draws = DrawMobSpawn(random);
        }

        ApplyMobSpawnDraws(draws);
    }

    protected override void ConfigureAi(IAiBuilder ai)
    {
        NavigationBackend.CanOpenDoors = false;
        NavigationBackend.RequiredPathLength = 48;
        Brain = CopperGolemAi.CreateBrain(this);
        // Vanilla's CopperGolem constructor draws the initial transport cooldown from [60, 100).
        MemoryStore.Set(VanillaMemories.TransportItemsCooldownTicks, 60 + Random.Next(40));
    }

    private protected override void UpdateBrainActivity(MobBrain brain) => CopperGolemAi.UpdateActivity(brain);

    private protected override void OnHurtAttempted(IEntity? attacker, float amount) => SetInteractionState(0);

    public override async ValueTask TickAsync()
    {
        await base.TickAsync();
        if (IsRemoved || !Alive || Level is not AbstractLevel level)
            return;

        await TickWeatheringAsync(level);
    }

    private async ValueTask TickWeatheringAsync(AbstractLevel level)
    {
        if (nextWeather == -2)
            return;

        var now = Level.LevelData.GameTime;
        if (nextWeather == -1)
        {
            nextWeather = now + WeatheringInterval(level);
            return;
        }

        // The statue trial is only available to a golem that was oxidized when this update began.
        if (weather == 3)
        {
            var position = (Vector)Position.Floor();
            if (CanBecomeStatue(level, position))
                await BecomeStatueAsync(level, position);

            return;
        }

        if (now < nextWeather)
            return;

        weather++;
        nextWeather = weather == 3 ? 0 : nextWeather + WeatheringInterval(level);
        SynchronizeMetadata();
    }

    private static int WeatheringInterval(AbstractLevel level)
    {
        var random = level.GrowthRandom;
        lock (random)
        {
            // Vanilla's CopperGolem.updateWeathering draws uniformly from 504000 through 552000 ticks.
            return 504000 + random.NextInt(48001);
        }
    }

    private static bool CanBecomeStatue(AbstractLevel level, Vector position)
    {
        if (level.GetLoadedBlock(position)?.IsAir != true)
            return false;

        var random = level.GrowthRandom;
        lock (random)
        {
            // Vanilla's CopperGolem.canTurnToStatue tests an inclusive 0.0058 chance.
            return random.NextFloat() <= 0.0058f;
        }
    }

    private async ValueTask BecomeStatueAsync(AbstractLevel level, Vector position)
    {
        var quarter = ((int)Math.Floor(Yaw / 90 + 0.5) % 4 + 4) % 4;
        var facing = StatueFacings[quarter];
        var statue = BlocksRegistry.OxidizedCopperGolemStatue.WithProperty("facing", facing);
        string[] poses = ["standing", "sitting", "running", "star"];
        statue = statue.WithProperty("copper_golem_pose", poses[Random.Next(poses.Length)]);
        if (!await level.TrySetBlockAsync(position, statue, BlockUpdateFlags.All, state => state.IsAir)
            || level.GetResidentBlockEntity(position) is not DataBlockEntity data
            || data.Id != "minecraft:copper_golem_statue")
        {
            return;
        }

        if (CustomName is ChatMessage name)
        {
            var components = data.SnapshotTag<NbtCompound>("components") ?? new NbtCompound("components");
            components.Set(name.TextToNbt("minecraft:custom_name"));
            data.Set(components);
            data.SetChanged();
        }

        DropPreservedEquipment();
        await RemoveAsync();
        PlayGolemSound("minecraft:entity.copper_golem_become_statue");
        DropLeash(level.LevelData.GetBooleanRule("entity_drops"));
    }

    public override async ValueTask RemoveAsync()
    {
        await base.RemoveAsync();
        foreach (var key in MemoryStore.Keys)
        {
            if (key != VanillaMemories.AttackTarget)
                MemoryStore.Erase(key);
        }
    }

    internal override async ValueTask<bool> InteractAsync(IPlayer player, InteractionHand hand)
    {
        if (!Alive
            || IsRemoved
            || player.Level != Level
            || player.GameMode == GameMode.Spectator
            || !IsInRange(player, 4)
            || !CanSee(player)
            || Level is not AbstractLevel level)
        {
            return false;
        }

        var item = hand == InteractionHand.OffHand ? player.GetOffHandItem() : player.GetHeldItem();
        if ((item is null || item.IsAir || item.Count <= 0) && !Carried.IsAir)
        {
            var direction = player.Position - Position;
            var length = direction.Magnitude;
            var thrown = new ItemEntity
            {
                Level = level,
                EntityId = Server.GetNextEntityId(),
                Position = new VectorD(Position.X, EyePosition.Y - 0.3f, Position.Z),
                Item = Carried,
                Motion = length < 1.0e-5 ? VectorD.Zero : direction / length * 0.3f,
                Thrower = Uuid,
            };
            if (!level.TrySpawnEntity(thrown, hostOwned: true))
                return false;

            SetCarried(ItemStack.Air);
        }
        else if (item is { Count: > 0, Holder.Id: ItemIds.Honeycomb } && nextWeather != -2)
        {
            var position = (Vector)Position.Floor();
            level.BroadcastLevelEvent(3003, position, 0);
            PlaySoundAt(level, (VectorD)position + 0.5, "minecraft:item.honeycomb.wax_on", SoundCategory.Blocks);
            nextWeather = -2;
            await ConsumeInteractionItemAsync(player, hand);
        }
        else if (item is { Count: > 0 }
            && TagsRegistry.Item.Axes.Entries.Contains(item.Holder.Id)
            && (weather > 0 || nextWeather == -2))
        {
            level.PacketBroadcaster.BroadcastToLevelInRange(level, Position, new SoundEntityPacket
            {
                SoundLocation = "minecraft:item.axe.scrape",
                EntityId = EntityId,
                Category = MobSoundCategory,
                Volume = 1,
                Pitch = 1,
                Seed = level.NextSoundSeed(),
            });
            var unwax = nextWeather == -2;
            level.BroadcastLevelEvent(unwax ? 3004 : 3005, (Vector)Position.Floor(), 0);
            nextWeather = -1;
            if (!unwax)
            {
                weather--;
                SynchronizeMetadata();
            }

            if (player is PlayerBase actor)
            {
                var slot = hand == InteractionHand.OffHand ? 45 : player.CurrentHeldItemSlot;
                await actor.DamageInventoryItemAsync(slot, 1, expected: item);
            }
            else
            {
                await DamageInteractionToolAsync(player, hand);
            }
        }
        else
        {
            return false;
        }

        return true;
    }

    protected override ValueTask OnDeathAsync(IEntity source)
    {
        DropItem(ItemsRegistry.CopperIngot, Random.Next(1, 4));
        if (!GetEquipment(EquipmentSlot.MainHand).IsAir)
            DropItem(GetEquipment(EquipmentSlot.MainHand));

        return default;
    }

    public override void Write(INetStreamWriter writer)
    {
        base.Write(writer);
        writer.WriteEntityMetadataType(16, EntityMetadataType.WeatheringCopperState);
        writer.WriteVarInt(weather);
        writer.WriteEntityMetadataType(17, EntityMetadataType.CopperGolemState);
        writer.WriteVarInt(interactionState);
    }

    internal override void WriteNbt(NbtCompound tag)
    {
        base.WriteNbt(tag);
        var equipment = new NbtCompound("equipment");
        var chances = new NbtCompound("drop_chances");
        foreach (var (slot, name) in SavedEquipmentSlots)
        {
            var item = GetEquipment(slot);
            if (!item.IsAir)
                equipment.Add(item.ToNbt(name));

            var chance = GetEquipmentDropChance(slot);
            if (chance != 0.085f)
                chances.Add(new NbtTag<float>(name, chance));
        }

        tag.SetOrRemove("equipment", equipment.Count == 0 ? null : equipment);
        tag.SetOrRemove("drop_chances", chances.Count == 0 ? null : chances);
    }

    internal override void ReadNbt(NbtCompound tag)
    {
        InitializeAi(false);
        if (tag.TryGetTag<NbtCompound>("Brain", out var packed) && packed.HasTag("memories"))
        {
            // The loaded brain starts fresh, including its sensor delays and its transient transport cooldown.
            MemoryStore = new MobMemories(this);
            Brain = CopperGolemAi.CreateBrain(this);
        }

        base.ReadNbt(tag);

        // Old Obsidian pickups used the default chance. The current save also writes vanilla equipment for an
        // occupied hand. Vanilla's TransportItemsBetweenContainers.pickUpItems guarantees the carried stack.
        if (tag.TryGetTag<NbtList>("ObsidianEquipment", out _)
            && !tag.HasTag("equipment")
            && !tag.HasTag("drop_chances")
            && Carried is { IsAir: false, Count: > 0 }
            && GetEquipmentDropChance(EquipmentSlot.MainHand) == 0.085f)
        {
            GuaranteeDrop(EquipmentSlot.MainHand);
        }
    }

    protected override void WriteAdditionalSave(INbtWriter writer)
    {
        writer.WriteString("weather_state", WeatherStates[weather]);
        writer.WriteLong("next_weather_age", nextWeather);
    }

    protected override void ReadAdditionalSave(NbtCompound tag)
    {
        weather = tag.TryGetTagValue<string>("weather_state", out var state)
            ? Math.Max(0, Array.IndexOf(WeatherStates, state))
            : 0;
        if (tag.TryGetNumber<long>("next_weather_age", out var ticks))
            nextWeather = ticks;
        else
            nextWeather = -1;
    }
}
