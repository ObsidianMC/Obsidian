using Obsidian.API.AI;
using Obsidian.API.Inventory;
using Obsidian.Entities.Factories;
using Obsidian.WorldData;

namespace Obsidian.Entities;

[MinecraftEntity("minecraft:pig")]
public sealed partial class Pig : Animal, IItemSteerable
{
    public int SoundVariant { get; set; } = 1; // minecraft:classic follows minecraft:big in the 26.3 registry.

    private int boostTicks;
    public Pig() => Type = EntityType.Pig;

    protected override bool UsesAi => true;

    private protected override bool KeepsExactFollowRange => true;

    // An adult's voice is its sound variant's. A baby's has its own sounds in vanilla, which aren't played yet.
    protected override string? SoundName => SoundVariant switch
    {
        0 => "pig_big",
        2 => "pig_mini",
        _ => "pig"
    };

    // Vanilla's Pig.getEquipSound: a saddle goes on with the pig's own sound.
    protected override string? GetEquipSound(EquipmentSlot slot, ItemStack item) =>
        slot == EquipmentSlot.Saddle ? "minecraft:entity.pig.saddle" : base.GetEquipSound(slot, item);

    protected override int GetExperienceReward() => IsBaby ? 0 : Random.Next(1, 4);
    // Vanilla's passenger attachments: 0.86875 up on an adult pig, 0.5 on a baby.
    private protected override VectorD PassengerAttachmentPoint(int index, Entity passenger, int passengerCount) =>
        new(0, (IsBaby ? 0.5f : 0.86875f) * (double)this.AttributeScale, 0);

    // Vanilla gives a baby pig its own eye height and an adult the default, 85% of its 0.9 height.
    internal override float EyeHeight => (IsBaby ? 0.40625f : 0.9f * 0.85f) * this.AttributeScale;
    public int Variant { get; set; } = 1;

    // By registry id: a save holds the name, and metadata the id.
    internal static readonly string[] SoundVariantNames = ["big", "classic", "mini"];

    // Vanilla's Pig.finalizeSpawn draws from the level's random in this order, which later spawns continue from: its
    // coat among the best matches (always one), its sound variant, then what every mob draws.
    protected override void FinalizeSpawn()
    {
        if (Level is AbstractLevel spawnLevel)
        {
            var random = spawnLevel.GrowthRandom;
            (double FollowBonus, bool LeftHanded) draws;
            lock (random)
            {
                random.NextInt(1);
                SoundVariant = random.NextInt(SoundVariantNames.Length);
                draws = DrawMobSpawn(random);
            }

            ApplyMobSpawnDraws(draws);
        }

        var (x, z) = Position.ToChunkCoord();
        if (Level is Obsidian.WorldData.AbstractLevel level && level.GetLoadedChunk(x, z) is { } chunk)
        {
            var biome = chunk.GetBiome((int)Math.Floor(Position.X), (int)Math.Floor(Position.Y), (int)Math.Floor(Position.Z));
            Variant = TagsRegistry.Worldgen.Biome.SpawnsColdVariantFarmAnimals.Entries.Contains(biome.Id) ? 0 :
                TagsRegistry.Worldgen.Biome.SpawnsWarmVariantFarmAnimals.Entries.Contains(biome.Id) ? 2 : 1;
        }
    }

    // Vanilla's Pig.thunderHit: unless the difficulty is peaceful, the pig becomes a zombified piglin that never
    // despawns, holding a golden sword, or a golden spear by a 1 in 20 chance of the pig's own random; on peaceful
    // it's struck like anything living.
    internal override async ValueTask ThunderHitAsync(LightningBolt bolt)
    {
        if (Level.LevelData.Difficulty == Difficulty.Peaceful)
        {
            await base.ThunderHitAsync(bolt);
            return;
        }

        var weapon = Random.Next(20) == 0 ? ItemsRegistry.GoldenSpear : ItemsRegistry.GoldenSword;
        if (await ConvertToAsync(EntityType.ZombifiedPiglin, keepHealth: false) is not Mob piglin)
            return;
        piglin.SetEquipment(EquipmentSlot.MainHand, ItemsRegistry.GetSingleItem(weapon));
        piglin.PersistenceRequired = true;
    }

    // Vanilla's Pig.getBreedOffspring takes a parent's coat and never finalizes the spawn, so a birth draws nothing
    // from the level's random and the piglet keeps the default sound variant.
    protected override IEntity CreateOffspring(Animal mate)
    {
        var child = (Pig)EntitySpawner.Create(EntityType.Pig, Level);
        child.EntityId = Server.GetNextEntityId();
        child.Position = Position;
        child.IsBaby = true;
        child.InitializeAi(false);

        // Vanilla draws a boolean, which is the same draw as a number below two: true takes this parent's coat.
        child.Variant = Random.Next(2) != 0 ? Variant : ((Pig)mate).Variant;
        return Level.SpawnEntity(child);
    }

    protected override ValueTask OnDeathAsync(IEntity source)
    {
        this.DropVanillaLoot(source);
        if (this.HasSaddle)
            this.DropItem(ItemsRegistry.Saddle);

        return default;
    }
    protected override void ConfigureAi(IAiBuilder ai)
    {
        ai.Goals.Add(0, "minecraft:float", new AI.FloatGoal(this));
        ai.Goals.Add(1, "minecraft:panic", new AI.PanicGoal(this, 1.25));
        ai.Goals.Add(3, "minecraft:breed", new AI.BreedGoal(this));
        ai.Goals.Add(
            4, "minecraft:tempt",
            new AI.TemptGoal(this, item => item is { Count: > 0, Holder.Id: ItemIds.CarrotOnAStick }));
        ai.Goals.Add(4, "minecraft:tempt_food", new AI.TemptGoal(this, IsFood));
        ai.Goals.Add(5, "minecraft:follow_parent", new AI.FollowParentGoal(this));
        ai.Goals.Add(6, "minecraft:water_avoiding_random_stroll", new AI.WaterAvoidingRandomStrollGoal(this, 1));
        ai.Goals.Add(7, "minecraft:look_at_player", new AI.LookAtPlayerGoal(this, 6));
        ai.Goals.Add(8, "minecraft:random_look_around", new AI.RandomLookAroundGoal(this));
    }

    internal static bool IsFood(Obsidian.API.Inventory.ItemStack? item) => item is { Count: > 0 } &&
        item.Holder.Id is ItemIds.Carrot or ItemIds.Potato or ItemIds.Beetroot;

    protected override bool CanEat(Obsidian.API.Inventory.ItemStack? item) => IsFood(item);

    internal override ValueTask<bool> InteractWithSecondaryUseAsync(
        IPlayer player, InteractionHand hand, bool secondaryAction) =>
        FeedInteractionAsync(player, hand, secondaryAction);

    internal override ValueTask<bool> FeedAsync(IPlayer player, InteractionHand hand) =>
        FeedAsync(player, hand, player.Sneaking);

    internal override async ValueTask<bool> FeedAsync(IPlayer player, InteractionHand hand, bool secondaryAction)
    {
        if (!Alive || IsRemoved || player.Health <= 0 || player.Level != Level || player.GameMode == GameMode.Spectator ||
            !IsInRange(player, 4) || !CanSee(player))
        {
            return false;
        }

        var slot = hand == InteractionHand.OffHand ? 45 : player.CurrentHeldItemSlot;
        var item = player.Inventory.GetItem(slot);
        if (IsFood(item))
            return await base.FeedAsync(player, hand);
        if (HasSaddle && !secondaryAction)
        {
            Mount(player);
            return true;
        }
        if (IsBaby || HasSaddle || item is not { Count: > 0, Holder.Id: ItemIds.Saddle })
            return false;
        HasSaddle = true;
        if (player.GameMode != GameMode.Creative)
        {
            player.Inventory.RemoveItem(slot, 1);
            await player.SendInventorySlotAsync(slot);
        }

        return true;
    }

    public Item SteeringItem => ItemsRegistry.CarrotOnAStick;

    // Vanilla's wear for a boost with the item, which decides how many boosts it lasts.
    public int BoostItemDamage => 7;

    public bool Boost(IPlayer player)
    {
        if (!ReferenceEquals(Rider, player) || !HasSaddle || TotalTimeBoost > 0)
            return false;
        TotalTimeBoost = Random.Next(841) + 140;
        boostTicks = 0;
        SynchronizeMetadata();
        return true;
    }

    protected override void TickRidden()
    {
        base.TickRidden();
        if (Rider == null || !HasSaddle ||
            !(Rider.GetHeldItem() is { Count: > 0, Holder.Id: ItemIds.CarrotOnAStick } ||
              Rider.GetOffHandItem() is { Count: > 0, Holder.Id: ItemIds.CarrotOnAStick }))
        {
            return;
        }

        Yaw = Rider.Yaw;
        Pitch = Rider.Pitch * 0.5f;
        var boost = 1f;
        if (TotalTimeBoost > 0)
        {
            boostTicks++;
            boost = 1 + 1.15f * MathF.Sin((float)boostTicks / TotalTimeBoost * MathF.PI);
            if (boostTicks > TotalTimeBoost)
            {
                TotalTimeBoost = 0;
                SynchronizeMetadata();
            }
        }
        MoveControl.Ride(MovementSpeed * 0.225f * boost);
    }

    // Like vanilla's Pig.getControllingPassenger: a player holding a carrot on a stick on a saddled pig.
    private protected override IPlayer? SteeringPlayer =>
        HasSaddle
        && Rider is { } rider
        && (rider.GetHeldItem() is { Count: > 0, Holder.Id: ItemIds.CarrotOnAStick }
            || rider.GetOffHandItem() is { Count: > 0, Holder.Id: ItemIds.CarrotOnAStick })
            ? rider
            : null;

    public bool HasSaddle
    {
        get => !GetEquipment(Obsidian.API.Inventory.EquipmentSlot.Saddle).IsAir;
        set => SetEquipment(Obsidian.API.Inventory.EquipmentSlot.Saddle,
            value ? ItemsRegistry.GetSingleItem(ItemsRegistry.Saddle) : Obsidian.API.Inventory.ItemStack.Air);
    }

    public int TotalTimeBoost { get; set; }

    public override void Write(INetStreamWriter writer)
    {
        base.Write(writer);

        writer.WriteEntityMetadataType(AgeableMetadataCount, EntityMetadataType.VarInt);
        writer.WriteVarInt(TotalTimeBoost);
        writer.WriteEntityMetadataType(AgeableMetadataCount + 1, EntityMetadataType.PigVariant);
        writer.WriteVarInt(Variant);
        writer.WriteEntityMetadataType(AgeableMetadataCount + 2, EntityMetadataType.PigSoundVariant);
        writer.WriteVarInt(SoundVariant);
    }
}
