using Obsidian.API.AI;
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
        SetPathfindingMalus(PathType.FIRE_IN_NEIGHBOR, 16);
        SetPathfindingMalus(PathType.DAMAGING_IN_NEIGHBOR, 16);
        SetPathfindingMalus(PathType.FIRE, -1);
    }

    internal long WeatherDeadline => nextWeather;

    internal int InteractionState => interactionState;

    internal Vector? OpenedChest { get; set; }

    internal ItemStack Carried => GetEquipment(EquipmentSlot.MainHand);

    internal void SetCarried(ItemStack item)
    {
        var changed = !SameItem(Carried, item);
        SetEquipment(EquipmentSlot.MainHand, item);
        if (changed && AiTick != 0 && Level is AbstractLevel level)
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

        var position = Position;
        level.PacketBroadcaster.BroadcastToLevelInRange(level, position, new SoundPacket
        {
            SoundLocation = sound,
            SoundPosition = new SoundPosition(position.X, position.Y, position.Z),
            Category = MobSoundCategory,
            Volume = 1,
            Pitch = 1,
            Seed = level.NextSoundSeed(),
        }, EntityId);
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
        NavigationBackend.CanOpenDoors = true;
        NavigationBackend.RequiredPathLength = 48;
        Brain = CopperGolemAi.CreateBrain(this);
        MemoryStore.Set(VanillaMemories.TransportItemsCooldownTicks, 60 + Random.Next(40));
    }

    private protected override void UpdateBrainActivity(MobBrain brain) => CopperGolemAi.UpdateActivity(brain);

    internal bool Sorting => Brain?.Behaviors().OfType<CopperTransportBehavior>().Any(behavior => behavior.HasTarget)
        == true;

    private protected override void OnHurtAttempted(IEntity? attacker, float amount) => SetInteractionState(0);

    public override async ValueTask TickAsync()
    {
        await base.TickAsync();
        if (IsRemoved || !Alive || Level is not AbstractLevel level)
            return;

        TickWeathering(level);
        if (CanBecomeStatue(level))
            await BecomeStatueAsync();
    }

    private void TickWeathering(AbstractLevel level)
    {
        var now = Level.LevelData.GameTime;
        if (nextWeather == -1)
        {
            nextWeather = now + WeatheringInterval(level);
            return;
        }

        if (nextWeather < 0 || weather == 3 || now < nextWeather)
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
            return 504000 + random.NextInt(48001);
        }
    }

    private bool CanBecomeStatue(AbstractLevel level)
    {
        if (weather != 3 || nextWeather != 0 || Terrain.GetBlock((Vector)Position.Floor())?.IsAir != true)
            return false;

        var random = level.GrowthRandom;
        lock (random)
        {
            return random.NextFloat() <= 0.0058f;
        }
    }

    private async ValueTask BecomeStatueAsync()
    {
        if (!GetEquipment(EquipmentSlot.MainHand).IsAir)
            DropItem(GetEquipment(EquipmentSlot.MainHand));

        var quarter = ((int)Math.Floor(Yaw / 90 + 0.5) % 4 + 4) % 4;
        var facing = StatueFacings[quarter];
        var statue = BlocksRegistry.OxidizedCopperGolemStatue.WithProperty("facing", facing);
        string[] poses = ["standing", "sitting", "running", "star"];
        statue = statue.WithProperty("copper_golem_pose", poses[Random.Next(poses.Length)]);
        await Level.SetBlockAsync((Vector)Position.Floor(), statue, true);
        await RemoveAsync();
    }

    internal override async ValueTask<bool> InteractAsync(IPlayer player, InteractionHand hand)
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

        var item = hand == InteractionHand.OffHand ? player.GetOffHandItem() : player.GetHeldItem();
        if ((item is null || item.IsAir || item.Count <= 0) && !Carried.IsAir && Level is AbstractLevel level)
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
            nextWeather = -2;
            await ConsumeInteractionItemAsync(player, hand);
        }
        else if (item is { Count: > 0 }
            && item.Holder.UnlocalizedName.EndsWith("_axe", StringComparison.Ordinal)
            && (weather > 0 || nextWeather == -2))
        {
            if (nextWeather != -2)
                weather--;

            nextWeather = -1;
            await DamageInteractionToolAsync(player, hand, 1);
            SynchronizeMetadata();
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

internal sealed class CopperSortGoal(CopperGolem golem) : Goal
{
    public override GoalControls Controls => GoalControls.Move;

    public override bool CanStart() => golem.Sorting;
}
