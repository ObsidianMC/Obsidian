using Obsidian.API.AI;
using Obsidian.API.Inventory;
using Obsidian.API.Loot;
using Obsidian.Entities.AI;
using Obsidian.Entities.AI.Brain;
using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.Registries;
using Obsidian.WorldData;

namespace Obsidian.Entities;

/// <summary>What a sniffer is doing, by the ids its metadata sends.</summary>
internal enum SnifferState
{
    Idling,
    FeelingHappy,
    Scenting,
    Sniffing,
    Searching,
    Digging,
    Rising,
}

[MinecraftEntity("minecraft:sniffer")]
public sealed partial class Sniffer : FarmAnimal
{
    private const string DiggingTable = "minecraft:gameplay/sniffer_digging";
    private const byte DigEntityEvent = 63;
    private const int DropSeedDelay = 120;

    // Vanilla keeps this many of the places it explored before, and adds the new one ahead of them.
    private const int KeptExploredPositions = 20;

    // Only the splash is used so far: the sniffer's swim sound isn't played.
    private readonly WaterMovementSounds waterSounds;

    public Sniffer()
    {
        Type = EntityType.Sniffer;
        waterSounds = new WaterMovementSounds(
            this,
            "minecraft:entity.generic.swim",
            "minecraft:entity.generic.splash");

        // Vanilla's Sniffer constructor keeps its paths out of these.
        SetPathfindingMalus(PathType.WATER, -1);
        SetPathfindingMalus(PathType.ON_TOP_OF_POWDER_SNOW, -1);
        SetPathfindingMalus(PathType.DAMAGE_CAUTIOUS, -1);
    }

    // Vanilla's Sniffer.getAmbientSound: its idle sound, none while searching or digging.
    protected internal override string? AmbientSound =>
        State is SnifferState.Searching or SnifferState.Digging ? null : "minecraft:entity.sniffer.idle";

    // Vanilla's Sniffer.getMaxHeadYRot.
    internal override int MaxHeadYawOffset => 50;

    // Vanilla gives the sniffer type an eye height of 1.05 and its digging size one of 0.81, and scales either with its
    // size.
    internal override float EyeHeight =>
        (State == SnifferState.Digging ? 0.81f : 1.05f) * DimensionScale * AttributeScale;

    // Vanilla's Sniffer.getDefaultDimensions: a digging sniffer is 0.4 lower.
    public override EntityDimension Dimension
    {
        get => ScaleDimensions(1.9f, State == SnifferState.Digging ? 1.75f - 0.4f : 1.75f);
        protected set => base.Dimension = value;
    }

    internal SnifferState State { get; private set; }

    /// <summary>The entity tick a dig drops its seed at. It keeps its last value when the dig ends.</summary>
    internal int DropSeedAt { get; private set; }

    /// <summary>Whether nothing keeps it from sniffing, or from walking to what it sniffed out.</summary>
    internal bool CanSniff =>
        !IsTempted
        && !AnimalBehaviors.IsPanicking(this)
        && !InWater
        && LoveTicks <= 0
        && MovementFlags.HasFlag(MovementFlags.OnGround)
        && Vehicle is null
        && LeashHolder is null;

    private bool IsTempted => MemoryStore.Has(VanillaMemories.TemptingPlayer);

    // Vanilla's Sniffer.getHeadBlock: 2.25 blocks along where it looks, pitch included, but at the height of its feet.
    private Vector HeadCell
    {
        get
        {
            var look = GetLookDirection();
            return new Vector(
                (int)Math.Floor(Position.X + look.X * 2.25),
                (int)Math.Floor(Position.Y + 0.2f),
                (int)Math.Floor(Position.Z + look.Z * 2.25));
        }
    }

    protected override int StartingBabyAge => -48000;

    protected override string? SoundName => "sniffer";

    private protected override bool KeepsExactFollowRange => true;

    protected override bool CanEat(ItemStack? item) =>
        item is { Count: > 0 } && TagsRegistry.Item.SnifferFood.Entries.Contains(item.Holder.Id);

    internal bool IsFood(ItemStack? stack) => CanEat(stack);

    protected override void ConfigureAi(IAiBuilder ai)
    {
        NavigationBackend.CanFloat = true;
        Brain = SnifferAi.CreateBrain(this);
    }

    private protected override void UpdateBrainActivity(MobBrain brain) => SnifferAi.UpdateActivity(brain);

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

    // Vanilla's Sniffer.canMate: neither of the pair may be busy with a scent or a dig.
    internal override bool CanMateWith(Animal mate) =>
        mate is Sniffer partner && IsFreeToMate(State) && IsFreeToMate(partner.State) && base.CanMateWith(mate);

    private static bool IsFreeToMate(SnifferState state) =>
        state is SnifferState.Idling or SnifferState.Scenting or SnifferState.FeelingHappy;

    // Vanilla's Animal.mobInteract makes the eating sound, and Sniffer.mobInteract makes it again.
    internal override async ValueTask<bool> FeedInReachAsync(IPlayer player, InteractionHand hand)
    {
        var fed = await base.FeedInReachAsync(player, hand);
        if (fed)
            PlayEatingSound();

        return fed;
    }

    // Vanilla draws the pitch from the level's random, then the sound's seed.
    private protected override void PlayEatingSound()
    {
        if (Level is not AbstractLevel level)
            return;

        var random = level.GrowthRandom;
        float roll;
        lock (random)
        {
            roll = random.NextFloat();
        }

        var packet = new SoundEntityPacket
        {
            EntityId = EntityId,
            SoundLocation = "minecraft:entity.sniffer.eat",
            Category = SoundCategory.Neutral,
            Volume = 1,
            Pitch = roll * (1.2f - 0.8f) + 0.8f,
            Seed = level.NextSoundSeed()
        };
        level.PacketBroadcaster.QueuePacketToLevelInRange(level, Position, packet);
    }

    // Vanilla's Sniffer.spawnChildFromBreeding: an egg to pick up instead of a baby. It's made before the experience
    // and joins the level after it and the plop, which decides the entity ids and the draws' order.
    internal override void SpawnChildFromBreeding(Animal mate)
    {
        if (Level is not AbstractLevel level)
            return;

        var egg = ItemEntity.CreateDropAt(level, Position, ItemsRegistry.GetSingleItem(ItemsRegistry.SnifferEgg));
        FinishBreeding(mate);

        var pitch = (Random.NextSingle() - Random.NextSingle()) * 0.2f + 0.5f;
        PlayStillSound("minecraft:block.sniffer_egg.plop", pitch);
        ItemEntity.PublishDrop(egg);
    }

    // Vanilla drops breeding experience as one orb of the whole value, pushed as its own random draws.
    private protected override void DropBreedingExperience(int value)
    {
        if (Level is not AbstractLevel level)
            return;

        var orb = new ExperienceOrb
        {
            Level = level,
            EntityId = Server.GetNextEntityId(),
            Position = Position,
            Value = value
        };

        var random = level.CreateEntityRandom(orb);
        orb.Yaw = random.NextFloat() * 360;
        var x = (random.NextDouble() * 0.2 - 0.1) * 2;
        var y = random.NextDouble() * 0.2 * 2;
        var z = (random.NextDouble() * 0.2 - 0.1) * 2;
        orb.Motion = new VectorD(x, y, z);
        level.TrySpawnEntity(orb, hostOwned: true);
    }

    // Vanilla's Entity.playSound: the sound stays where the sniffer was when it started. It is queued with the
    // sniffer's other packets, so a client gets it after the hearts or the seed that came before it.
    private void PlayStillSound(string sound, float pitch = 1)
    {
        if (Silent || Level is not AbstractLevel level)
            return;

        var at = Position;
        var packet = new SoundPacket
        {
            SoundLocation = sound,
            SoundPosition = new SoundPosition(at.X, at.Y, at.Z),
            Category = MobSoundCategory,
            Volume = 1,
            Pitch = pitch,
            Seed = level.NextSoundSeed()
        };
        PacketBroadcaster.QueuePacketToLevelInRange(level, at, packet);
    }

    /// <summary>
    /// Changes what the sniffer is doing, with the sound that starts it. A dig also sets the tick its seed drops at and
    /// tells clients to start its animation.
    /// </summary>
    /// <remarks>
    /// Clients get these in vanilla's order: a scent changes the state before its sound and the other moods after
    /// theirs, and the metadata goes out last, as vanilla's tracker sends it once the mob has ticked.
    /// </remarks>
    internal void TransitionTo(SnifferState state)
    {
        if (MoodSound(state) is string sound)
            PlayStillSound(sound);

        var changed = State != state;
        if (changed)
            ChangeState(state);

        if (state == SnifferState.Scenting)
            PlayStillSound("minecraft:entity.sniffer.scenting", IsBaby ? 1.3f : 1);

        if (!changed)
            return;

        if (state == SnifferState.Digging)
        {
            DropSeedAt = (int)AiTick + DropSeedDelay;
            SendEntityEvent(DigEntityEvent);
        }

        SynchronizeMetadata();
    }

    // Vanilla's Entity.refreshDimensions: the box takes the new size at once. One that grew, as a dig's does when it
    // ends, first moves to the nearest place it fits, except on the entity's first tick.
    private void ChangeState(SnifferState state)
    {
        var previous = Dimension;
        State = state;
        if (Dimension.Height == previous.Height)
            return;

        // The fitted spot may be in another region, which the entity's entry moves to first, as any move's does.
        if (Dimension.Height > previous.Height
            && AiTick > 0
            && Level is AbstractLevel level
            && FreePositions.FitAfterGrowing(this, previous) is VectorD fitted
            && level.TryMoveEntity(this, Position, fitted))
        {
            Position = fitted;
        }

        BoundingBox = Dimension.CreateBBFromPosition(Position);
    }

    // The sound that comes before the change to a state, if it has one.
    private static string? MoodSound(SnifferState state) => state switch
    {
        SnifferState.FeelingHappy => "minecraft:entity.sniffer.happy",
        SnifferState.Sniffing => "minecraft:entity.sniffer.sniffing",
        SnifferState.Rising => "minecraft:entity.sniffer.digging_stop",
        _ => null
    };

    private protected override void OnTickStarted() => waterSounds.UpdateContact(Motion);

    // Vanilla's LivingEntity.checkFallDamage: a mob that moved while out of the water checks for it again.
    private protected override ValueTask AfterTravelAsync()
    {
        if (!waterSounds.TouchingWater)
            waterSounds.UpdateContact(Motion);

        return base.AfterTravelAsync();
    }

    public override async ValueTask TickAsync()
    {
        if (State == SnifferState.Digging && UsesAi && Level is AbstractLevel level)
            TickDig(level);

        await base.TickAsync();
    }

    // Vanilla digs before the rest of its tick, whose number it already has: the event and the drop come from where the
    // last tick left the sniffer. The soil's particles and hit sounds are drawn by clients.
    private void TickDig(AbstractLevel level)
    {
        var tick = AiTick + 1;
        if (tick % 10 == 0)
            level.EmitGameEvent(MobGameEvent.EntityAction, HeadCell + new VectorD(0.5, 0.5, 0.5), this);

        if (tick == DropSeedAt)
            DropSeed(level);
    }

    // The item lies at the cell's corner and joins the world before the sound plays, as in vanilla, unless the level
    // can't take it yet: PublishDrop then adds it later.
    private void DropSeed(AbstractLevel level)
    {
        var cell = (VectorD)HeadCell;
        foreach (var stack in RollDigging(level))
        {
            var seed = ItemEntity.CreateDropAt(level, cell, stack);
            ItemEntity.PublishDrop(seed);
        }

        PlayStillSound("minecraft:entity.sniffer.drop_seed");
    }

    // From the table's own random sequence, as vanilla rolls it, so a dig draws nothing from the mob or the level.
    private List<ItemStack> RollDigging(AbstractLevel level)
    {
        var resolve = PluginLootTables.CaptureResolver();
        if (resolve(DiggingTable) is not LootTable table)
            return [];

        var random = table.CreateRandom(0, BlockLoot.SequencesFor(level));
        var origin = Position;
        var cell = (Vector)origin.Floor();
        lock (random)
        {
            var context = new LootContext
            {
                Random = random,
                Origin = origin,
                ThisEntity = this,
                OriginBiome = level.LootOriginBiome,
                TestLocation = condition => BlockLoot.TestLocation(level, cell, condition),
                ResolveTable = resolve
            };

            var rolled = table.GetRandomItems(context);
            return [.. rolled.Where(stack => stack is { Count: > 0 })];
        }
    }

    /// <summary>
    /// Looks for soil to dig, as vanilla's <c>Sniffer.calculateDigPosition</c> does: up to five searches, each wider,
    /// take ten blocks from the mob's random, and only the best of each ten is checked for soil.
    /// </summary>
    internal Vector? FindSoil()
    {
        if (Level is not AbstractLevel level)
            return null;

        for (var search = 0; search < 5; search++)
        {
            if (RandomPosition.Find(this, 10 + 2 * search, 3, land: true) is not VectorD found)
                continue;

            var cell = (Vector)found.Floor();
            var soil = cell + Vector.Down;
            if (DragonEggs.InsideBorder(level, cell) && CanDigAt(soil))
                return soil;
        }

        return null;
    }

    /// <summary>
    /// Whether it can dig the soil under its head. Like vanilla, that probes a path there, which can change where its
    /// navigation is headed.
    /// </summary>
    internal bool CanDig()
    {
        var distracted = AnimalBehaviors.IsPanicking(this) || IsTempted;
        var standing = MovementFlags.HasFlag(MovementFlags.OnGround) && !InWater && Vehicle is null;
        if (distracted || IsBaby || !standing)
            return false;

        return CanDigAt(HeadCell + Vector.Down);
    }

    // Vanilla looks for the path last, only to soil it hasn't explored.
    private bool CanDigAt(Vector soil)
    {
        var diggable = Terrain.GetBlock(soil) is IBlock block
            && TagsRegistry.Block.SnifferDiggableBlock.Entries.Contains(block.RegistryId);
        if (!diggable)
            return false;

        var explored = ExploredPositions.Any(site => site.Pos == soil && site.Dimension == Level.DimensionName);
        if (explored)
            return false;

        return NavigationBackend.ProbePath(soil, 1) is { ReachedTarget: true };
    }

    private IReadOnlyList<GlobalPos> ExploredPositions =>
        MemoryStore.TryGet(VanillaMemories.SnifferExploredPositions, out var sites) ? sites : [];

    /// <summary>Remembers the block it stands on as explored, ahead of the others, even if it's among them.</summary>
    internal void RememberExplored()
    {
        var site = new GlobalPos
        {
            Dimension = Level.DimensionName,
            Pos = SupportCell()
        };
        MemoryStore.Set(
            VanillaMemories.SnifferExploredPositions,
            [site, .. ExploredPositions.Take(KeptExploredPositions)]);
    }

    // Vanilla's getOnPos: the block holding it up, which a sniffer over an edge doesn't have under its middle.
    private Vector SupportCell()
    {
        var y = (int)Math.Floor(Position.Y - 1e-5f);
        return Level is IContactLevel level
            ? EntityContactPass.MovementCellAt(level, this, Position, y)
            : new Vector((int)Math.Floor(Position.X), y, (int)Math.Floor(Position.Z));
    }

    // Vanilla's Sniffer.die: a sniffer that dies stops what it was doing, so it doesn't drop a seed.
    protected override ValueTask OnDeathAsync(IEntity source)
    {
        TransitionTo(SnifferState.Idling);
        return base.OnDeathAsync(source);
    }

    public override void Write(INetStreamWriter writer)
    {
        base.Write(writer);
        writer.WriteEntityMetadataType(AgeableMetadataCount, EntityMetadataType.SnifferState);
        writer.WriteVarInt((int)State);
        writer.WriteEntityMetadataType(AgeableMetadataCount + 1, EntityMetadataType.VarInt);
        writer.WriteVarInt(DropSeedAt);
    }
}
