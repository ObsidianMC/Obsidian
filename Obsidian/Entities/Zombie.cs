using Obsidian.API.AI;
using Obsidian.API.Inventory;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.Entities.AI;
using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.WorldData;

namespace Obsidian.Entities;

[MinecraftEntity("minecraft:zombie")]
public partial class Zombie : PathfinderMob, IAgeable
{
    private static readonly EntityAttributeModifier BabySpeed = new("minecraft:baby", 0.5, AttributeOperation.MulBase);
    private volatile bool isBaby;

    internal override float GetWalkTargetValue(Vector position) =>
        -WalkLightValue(position);

    public Zombie() => Type = EntityType.Zombie;

    protected override bool UsesAi => true;

    private protected override bool KeepsExactFollowRange => true;

    // Vanilla's LivingEntity.hurtServer: a stronger hit during the damage cooldown is silent, even one that kills.
    private protected override bool ShowsFullHitsOnly => true;

    // Vanilla's BABY_DIMENSIONS, which aren't the adult's scaled: the zombie, husk, drowned, zombie villager and
    // zombified piglin each have their own, all of this size.
    private const float BabyWidth = 0.49f;
    private const float BabyHeight = 0.98f;

    // Vanilla's Zombie.getDefaultDimensions: a baby has its own box in place of its type's.
    protected override EntityDimension ScaleDimensions(float width, float height) =>
        IsBaby ? base.ScaleDimensions(BabyWidth, BabyHeight) : base.ScaleDimensions(width, height);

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

    private bool canBreakDoors;
    public bool CanBreakDoors
    {
        get => canBreakDoors;
        set
        {
            canBreakDoors = value;
            if (Navigator is Navigator navigation)
                navigation.CanOpenDoors = value;
        }
    }

    private const string ReinforcementsAttribute = "minecraft:spawn_reinforcements";

    /// <summary>
    /// The chance to call another zombie when hurt on hard, vanilla's <c>spawn_reinforcements</c> attribute.
    /// </summary>
    public float ReinforcementChance
    {
        get => GetAttributeValue(ReinforcementsAttribute);
        internal set
        {
            // A save holds the chance rounded to float beside the attribute, which is exact.
            if (value == ReinforcementChance)
                return;

            SetReinforcementsBase(value);
        }
    }

    private void SetReinforcementsBase(double chance)
    {
        Attributes[ReinforcementsAttribute] = chance;
        OnAttributeChanged(ReinforcementsAttribute);
    }

    internal int DrowningWaterTicks { get; set; } = -1;
    internal int DrowningConversionTicks { get; set; } = -1;
    protected override string? SoundName => "zombie";
    protected override SoundCategory MobSoundCategory => SoundCategory.Hostile;
    protected override int GetExperienceReward() => (IsBaby ? 12 : 5) +
        Enum.GetValues<Obsidian.API.Inventory.EquipmentSlot>().Sum(slot => GetEquipment(slot).IsAir || GetEquipmentDropChance(slot) > 1 ? 0 : Random.Next(1, 4));
    protected internal override float AttackDamage => base.AttackDamage + GetWeaponDamage(GetEquipment(Obsidian.API.Inventory.EquipmentSlot.MainHand));
    internal override float EyeHeight => (IsBaby ? 0.93f : 1.74f) * this.AttributeScale;

    // The types a zombie-family mob's hurt-by goal alerts (see ConfigureAi): vanilla's Zombie class and its
    // subclasses but zombified piglins for a zombie; null, its own type, for a husk or zombie villager.
    private static IReadOnlySet<EntityType>? AlertedByHurt(EntityType? type) => type == EntityType.Zombie
        ? new HashSet<EntityType> { EntityType.Zombie, EntityType.Husk, EntityType.ZombieVillager, EntityType.Drowned }
        : null;

    // Vanilla's Zombie.registerGoals, in its order, which the selector keeps: stamping on turtle eggs and looking
    // around come before the behaviour goals every zombie-family mob adds after them.
    protected override void ConfigureAi(IAiBuilder ai)
    {
        // Vanilla's PathNavigation has no speed until its first path.
        NavigationBackend.Speed = 0;
        ai.Goals.Add(4, "minecraft:zombie_attack_turtle_egg", new ZombieAttackTurtleEggGoal(this));
        ai.Goals.Add(8, "minecraft:look_at_player", new LookAtPlayerGoal(this, 8));
        ai.Goals.Add(8, "minecraft:random_look_around", new RandomLookAroundGoal(this));
        AddBehaviourGoals(ai);
    }

    /// <summary>
    /// Vanilla's <c>Zombie.addBehaviourGoals</c>: the goals and target goals a zombie-family mob adds after the ones
    /// every zombie has. The zombie's own move through villages (vanilla's <c>MoveThroughVillageGoal</c>) is left
    /// out, as Obsidian has no villages (see docs/known-gaps/zombie-village-goal.md).
    /// </summary>
    private protected virtual void AddBehaviourGoals(IAiBuilder ai)
    {
        ((Navigator)Navigator!).CanOpenDoors = CanBreakDoors;
        ai.Goals.Add(2, "minecraft:spear_use", new SpearUseGoal(this, 1, 1, 10, 2));
        ai.Goals.Add(3, "minecraft:zombie_attack", new ZombieAttackGoal(this));
        ai.Goals.Add(7, "minecraft:water_avoiding_random_stroll", new WaterAvoidingRandomStrollGoal(this, 1));

        // Vanilla adds the door goal when spawning makes the zombie a door breaker, after the goals above.
        ai.Goals.Add(1, "minecraft:break_door", new BreakDoorGoal(this));

        // Vanilla's HurtByTargetGoal with setAlertOthers(ZombifiedPiglin.class), which alerts the mob's class and its
        // subclasses: a zombie alerts husks, zombie villagers and drowned too, but a husk or zombie villager, whose
        // classes have no subclass, alerts only its own type.
        ai.TargetGoals.Add(
            1,
            "minecraft:hurt_by_target",
            new HurtByTargetGoal(this) { AlertsOthers = true, AlertedTypes = AlertedByHurt(Type) });
        ai.TargetGoals.Add(
            2,
            "minecraft:nearest_attackable_target",
            new NearestAttackableTargetGoal(this, entity => entity is IPlayer));
        ai.TargetGoals.Add(
            3,
            "minecraft:nearest_attackable_target_villager",
            new NearestAttackableTargetGoal(this, entity => entity.Type == EntityType.Villager, mustSee: false));
        ai.TargetGoals.Add(
            3,
            "minecraft:nearest_attackable_target_iron_golem",
            new NearestAttackableTargetGoal(this, entity => entity.Type == EntityType.IronGolem));
        ai.TargetGoals.Add(
            5,
            "minecraft:nearest_attackable_target_turtle",
            new NearestAttackableTargetGoal(this, entity => entity.Type == EntityType.Turtle &&
                entity is IAgeable { IsBaby: true } && entity.MovementFlags.HasFlag(MovementFlags.OnGround)));
    }

    protected override async ValueTask TickMobAsync()
    {
        if (Level.LevelData.Difficulty == Difficulty.Peaceful)
        {
            await RemoveAsync();
            return;
        }
        if (Type == EntityType.Zombie && !MobBitMask.HasFlag(MobBitmask.NoAi))
        {
            if (DrowningConversionTicks >= 0)
            {
                if (--DrowningConversionTicks < 0)
                {
                    await ConvertToAsync(EntityType.Drowned);
                    return;
                }
            }
            else if (Terrain.GetBlock((Vector)EyePosition.Floor())?.RegistryId == BlockIds.Water)
            {
                if (++DrowningWaterTicks >= 600)
                {
                    DrowningConversionTicks = 300;
                    SynchronizeMetadata();
                }
            }
            else
            {
                DrowningWaterTicks = -1;
            }
        }
        if (!Level.MonstersBurn((Vector)Position.Floor()) ||
            Level.LevelData.Raining || Level.LevelData.Thundering || InWater || Random.NextSingle() * 30 >= 1.2f)
        {
            return;
        }

        var position = (Vector)EyePosition.Floor();
        if (Terrain.GetSkyLight(position) < 15)
            return;
        var helmet = GetEquipment(Obsidian.API.Inventory.EquipmentSlot.Helmet);
        if (!helmet.IsAir)
        {
            DamageEquipment(Obsidian.API.Inventory.EquipmentSlot.Helmet, Random.Next(2));
            return;
        }
        Ignite(8);
    }

    protected override void FinalizeSpawn()
    {
        CanPickUpLoot = Random.NextSingle() < 0.55f * SpecialDifficulty;
        PopulateDefaultArmor();
        if (!IsBaby)
            IsBaby = Random.NextSingle() < 0.05f;
        CanBreakDoors = Random.NextSingle() < SpecialDifficulty * 0.1f;
        HandleSpawnAttributes(SpecialDifficulty);
        PopulateDefaultWeapon(Random.NextSingle, Random.Next);
    }

    /// <summary>
    /// Vanilla's <c>Zombie.finalizeSpawn</c> for a spawn that isn't a conversion, drawing from the level's random
    /// (<paramref name="random"/>) rather than the mob's own, in vanilla's order: <c>Mob</c>'s spawn draws, picking up
    /// loot, being a baby (and then riding a chicken nearby, or a new chicken jockey), breaking doors, the default
    /// equipment, its enchantments and, on Halloween, a pumpkin. The draws and their order are part of the level's
    /// random sequence; the attribute bonuses after them come from the mob's own random, as vanilla's
    /// <c>handleAttributes</c> does.
    /// </summary>
    /// <returns>A new chicken the zombie rides, which the caller adds to the level before the zombie.</returns>
    internal Chicken? FinalizeSpawnFromLevel(AbstractLevel level, IRandomSource random)
    {
        var special = SpecialDifficulty;

        FinalizeMobSpawnFromLevel(random);
        CanPickUpLoot = random.NextFloat() < 0.55f * special;
        Chicken? jockey = null;
        if (random.NextFloat() < 0.05f)
        {
            IsBaby = true;
            if (random.NextFloat() < 0.05f)
                RideChickenNearby(level);
            else if (random.NextFloat() < 0.05f)
                jockey = NewChickenJockey(level, random);
        }

        CanBreakDoors = random.NextFloat() < special * 0.1f;
        PopulateDefaultEquipmentFromLevel(random, special);
        PopulateEquipmentEnchantmentsFromLevel(random, special);
        PutOnHalloweenHeadFromLevel(level, random);
        HandleSpawnAttributes(special);
        return jockey;
    }

    /// <summary>A spawner's bare zombie, set up as vanilla's <c>Zombie.finalizeSpawn</c> does.</summary>
    internal override SpawnCompanions FinalizeBareSpawn(AbstractLevel level, IRandomSource random) =>
        new(Vehicle: FinalizeSpawnFromLevel(level, random), Passenger: null);

    /// <summary>
    /// Vanilla's <c>Zombie.populateDefaultEquipmentSlots</c> from the level's random: <c>Mob</c>'s armour, then the
    /// weapon.
    /// </summary>
    private protected virtual void PopulateDefaultEquipmentFromLevel(IRandomSource random, float special)
    {
        PopulateDefaultArmor(random.NextFloat, random.NextInt, special);
        PopulateDefaultWeapon(random.NextFloat, random.NextInt);
    }

    // Vanilla's zombie weapon: one time in 20 on hard, one in 100 otherwise, an iron sword, an iron spear or (four
    // times in six) an iron shovel.
    private void PopulateDefaultWeapon(Func<float> nextFloat, Func<int, int> nextInt)
    {
        if (nextFloat() >= (Level.LevelData.Difficulty == Difficulty.Hard ? 0.05f : 0.01f))
            return;

        var weapon = nextInt(6) switch
        {
            0 => ItemsRegistry.IronSword,
            1 => ItemsRegistry.IronSpear,
            _ => ItemsRegistry.IronShovel
        };
        var item = ItemsRegistry.GetSingleItem(weapon);
        var durability = Obsidian.API.Inventory.DataComponents.ComponentBuilder.MaxDamage with { Value = 250 };
        item[DataComponentType.MaxDamage] = durability;
        SetEquipment(Obsidian.API.Inventory.EquipmentSlot.MainHand, item);
    }

    /// <summary>
    /// Vanilla's <c>Zombie.handleAttributes</c>, from the mob's own random: its chance to call reinforcements, a
    /// little knockback resistance, perhaps a longer follow range and, rarely, a leader's bonuses.
    /// The resistance, the range and the leader's chance are modifiers, as in vanilla, which keeps their exact doubles.
    /// </summary>
    private void HandleSpawnAttributes(float special)
    {
        SetReinforcementsBase(DrawReinforcementChance());
        SetAttributeModifier(
            "minecraft:generic.knockback_resistance",
            "minecraft:random_spawn_bonus",
            Random.NextDouble() * 0.05f,
            AttributeOperation.Add);
        var rangeBonus = Random.NextDouble() * 1.5 * special;
        if (rangeBonus > 1)
        {
            SetAttributeModifier(
                "minecraft:generic.follow_range",
                "minecraft:zombie_random_spawn_bonus",
                rangeBonus,
                AttributeOperation.MulTotal);
        }

        if (Random.NextSingle() < special * 0.05f)
        {
            SetAttributeModifier(
                ReinforcementsAttribute,
                "minecraft:leader_zombie_bonus",
                Random.NextDouble() * 0.25 + 0.5,
                AttributeOperation.Add);
            var health = GetAttributeValue("minecraft:generic.max_health") * (float)(Random.NextDouble() * 3 + 2);
            TryUpdateAttribute("minecraft:generic.max_health", health);
            Health = health;
            CanBreakDoors = true;
        }
    }

    /// <summary>
    /// Vanilla's <c>Zombie.randomizeReinforcementsChance</c>: the base of the chance to call reinforcements.
    /// </summary>
    private protected virtual double DrawReinforcementChance() => Random.NextDouble() * 0.1f;

    // Vanilla takes the first eligible chicken in the entity query, without a draw or nearest-distance sort:
    // alive, carrying nobody and riding nothing, within 5 blocks across and 3 up or down of the zombie's box.
    // A successful first jockey roll with no eligible chicken does not try the second roll.
    private void RideChickenNearby(AbstractLevel level)
    {
        var box = Dimension.CreateBBFromPosition(Position);
        var reach = new BoundingBox(box.Min - new VectorD(5, 3, 5), box.Max + new VectorD(5, 3, 5));
        var chicken = level.GetNonPlayerEntitiesInRange(Position, 16)
            .OfType<Chicken>()
            .FirstOrDefault(chicken => chicken.Alive && !chicken.IsRemoved
                && chicken.Passengers.Count == 0 && chicken.Vehicle is null
                && reach.Intersects(chicken.Dimension.CreateBBFromPosition(chicken.Position)));
        if (chicken is null)
            return;

        chicken.IsChickenJockey = true;
        StartRiding(chicken);
    }

    // Vanilla's second jockey chance: a new chicken where the zombie stands, turned its way, finalized from the
    // level's random, which the zombie rides.
    private Chicken NewChickenJockey(AbstractLevel level, IRandomSource random)
    {
        var chicken = (Chicken)Factories.EntitySpawner.CreateMob(level, EntityType.Chicken)!;
        chicken.EntityId = Server.GetNextEntityId();
        chicken.Position = Position;
        chicken.Yaw = Yaw;
        chicken.Pitch = 0;
        chicken.InitializeAi(finalizeSpawn: false);
        chicken.FinalizeJockeySpawnFromLevel(random);
        chicken.IsChickenJockey = true;
        return chicken;
    }

    protected override ValueTask OnHurtAsync(IEntity source)
    {
        var target = AttackTarget ?? (IsValidTarget(source) ? source : null);
        if (target == null || Level.LevelData.Difficulty != Difficulty.Hard || Random.NextSingle() >= ReinforcementChance)
            return default;
        for (var attempt = 0; attempt < 50; attempt++)
        {
            var point = new VectorD(Math.Floor(Position.X) + Random.Next(7, 41) * Random.Next(-1, 2) + 0.5f,
                Math.Floor(Position.Y) + Random.Next(7, 41) * Random.Next(-1, 2),
                Math.Floor(Position.Z) + Random.Next(7, 41) * Random.Next(-1, 2) + 0.5f);
            var blockPosition = (Vector)point.Floor();
            var floor = Terrain.GetBlock(blockPosition - new Vector(0, 1, 0));
            var feet = Terrain.GetBlock(blockPosition);
            var bounds = new EntityDimension { Width = 0.6f, Height = 1.95f }.CreateBBFromPosition(point);
            if (floor == null || feet == null || feet.IsLiquid || floor.IsLiquid ||
                BlockCollisionShapes.Get(floor).Count == 0 || !Terrain.IsFree(bounds) ||
                Level.GetPlayersInRange(point, 7).Any() || Level.GetEntitiesInRange(point, 2)
                    .Any(entity => MobTerrain.Overlaps(bounds, entity.Dimension.CreateBBFromPosition(entity.Position))))
            {
                continue;
            }

            if (Level is not Obsidian.WorldData.AbstractLevel level ||
                level.GetLoadedChunk(blockPosition.X >> 4, blockPosition.Z >> 4) is not { } chunk ||
                chunk.GetLightLevel(blockPosition.X, blockPosition.Y, blockPosition.Z, LightType.Block) != 0)
            {
                continue;
            }

            var reinforcement = (Zombie)Level.GetNewEntitySpawner().WithEntityType(EntityType.Zombie).AtPosition(point).Spawn();
            reinforcement.AlertedTarget = target;
            reinforcement.SetAttributeModifier(
                ReinforcementsAttribute,
                "minecraft:reinforcement_callee_charge",
                -0.05f,
                AttributeOperation.Add);

            // Vanilla sums the caller's charges in one modifier; taken off the base they come to the same chance.
            SetReinforcementsBase(Attributes[ReinforcementsAttribute] - 0.05);
            break;
        }
        return default;
    }

    protected override ValueTask OnDeathAsync(IEntity source)
    {
        this.DropVanillaLoot(source);
        foreach (var slot in Enum.GetValues<Obsidian.API.Inventory.EquipmentSlot>())
        {
            var item = this.GetEquipment(slot);
            if (!item.IsAir && this.Random.NextSingle() < this.GetEquipmentDropChance(slot))
                this.DropItem(item);
        }

        return default;
    }

    protected internal override async ValueTask PerformMeleeAttackAsync(IEntity target)
    {
        var health = target.Health;
        await base.PerformMeleeAttackAsync(target);
        if (target.Health < health && target is Living living && Burning &&
            GetEquipment(Obsidian.API.Inventory.EquipmentSlot.MainHand).IsAir && Random.NextSingle() < EffectiveDifficulty * 0.3f)
        {
            living.Ignite(2 * (int)EffectiveDifficulty);
        }
    }
    public override void Write(INetStreamWriter writer)
    {
        base.Write(writer);
        writer.WriteEntityMetadataType(16, EntityMetadataType.Boolean);
        writer.WriteBoolean(IsBaby);
        writer.WriteEntityMetadataType(17, EntityMetadataType.VarInt);
        writer.WriteVarInt(0);
        writer.WriteEntityMetadataType(18, EntityMetadataType.Boolean);
        writer.WriteBoolean(DrowningConversionTicks >= 0 || this is Husk { ConversionTicks: >= 0 });
    }
}
