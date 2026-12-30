using Obsidian.API.Entities;
using Obsidian.API.World;
using Obsidian.WorldData;

namespace Obsidian.Entities.Factories;

internal class EntitySpawner(ILevel level) : IEntitySpawner
{
    private readonly ILevel level = level;

    private EntityType? entityType;

    private VectorD position = VectorD.Zero;
    private bool isBaby;
    private string? customName;
    private bool customNameVisible;
    private bool ambientPotionEffect;
    private int absorbedArrows;
    private int absorbedStingers;
    private bool burning;
    private bool glowing;

    public IEntitySpawner WithEntityType(EntityType type)
    {
        entityType = type;
        return this;
    }

    public IEntitySpawner AsBaby()
    {
        isBaby = true;
        return this;
    }

    public IEntitySpawner AtPosition(VectorD position)
    {
        this.position = position;
        return this;
    }

    public IEntitySpawner WithCustomName(string name, bool visible = true)
    {
        customName = name;
        customNameVisible = visible;
        return this;
    }

    public IEntitySpawner WithAmbientPotionEffect(bool ambient)
    {
        ambientPotionEffect = ambient;
        return this;
    }

    public IEntitySpawner WithAbsorbedArrows(int arrows)
    {
        absorbedArrows = arrows;
        return this;
    }

    public IEntitySpawner WithAbsorbedStingers(int stingers)
    {
        absorbedStingers = stingers;
        return this;
    }

    public IEntitySpawner IsBurning()
    {
        this.burning = true;
        return this;
    }

    public IEntitySpawner IsGlowing()
    {
        this.glowing = true;
        return this;
    }

    public IEntity Spawn() => this.Spawn(bareSummon: false);

    internal IEntity Spawn(bool bareSummon)
    {
        if (entityType is null)
            throw new InvalidOperationException("Entity type must be set");

        var entity = Create(entityType.Value, level);

        entity.Type = entityType.Value;
        entity.EntityId = Server.GetNextEntityId();
        entity.Position = position;

        if (entity is Living living && customName is not null)
        {
            living.CustomName = customName;
            living.CustomNameVisible = customNameVisible;
            living.AmbientPotionEffect = ambientPotionEffect;
            living.AbsorbedArrows = absorbedArrows;
            living.AbsorbedStingers = absorbedStingers;
        }

        if (entity is IAgeable ageable && isBaby)
            ageable.IsBaby = true;

        entity.Burning = burning;
        entity.Glowing = glowing;

        return bareSummon && level is AbstractLevel world && entity is Mob mob
            ? SpawnBareSummon(world, mob)
            : level.SpawnEntity(entity);
    }

    internal static Mob SpawnBareSummon(AbstractLevel level, Mob mob)
    {
        mob.InitializeAi(finalizeSpawn: false);
        var companions = mob.FinalizeBareSpawn(level, level.GrowthRandom);

        var vehicle = companions.Vehicle;
        if (vehicle is not null && !level.TrySpawnEntity(vehicle, hostOwned: true))
            vehicle = null;

        level.SpawnEntity(mob);
        if (vehicle is not null)
            mob.TryBoard(vehicle);

        if (companions.Passenger is Mob passenger && level.TrySpawnEntity(passenger, hostOwned: true))
            passenger.TryBoard(mob);

        return mob;
    }

    internal static Entity Create(EntityType type, ILevel level) => CreateMob(level, type) ?? (type switch
    {
        EntityType.Fireball or EntityType.SmallFireball or EntityType.Snowball or EntityType.LlamaSpit
            or EntityType.SplashPotion or EntityType.LingeringPotion => new MobProjectile(level, type),
        EntityType.ExperienceOrb => new ExperienceOrb { Level = level, Value = 1 },
        EntityType.Arrow => new Arrow { Level = level },
        EntityType.SpectralArrow => new SpectralArrow { Level = level },
        EntityType.Trident => new Trident { Level = level },
        EntityType.EvokerFangs => new EvokerFangs { Level = level },
        EntityType.ShulkerBullet => new ShulkerBullet { Level = level },
        EntityType.BreezeWindCharge => new BreezeWindCharge(level),
        EntityType.WindCharge => new BreezeWindCharge(level) { Type = EntityType.WindCharge },
        EntityType.WitherSkull => new WitherSkull { Level = level },
        EntityType.EndCrystal => new EndCrystal { Level = level },
        EntityType.LightningBolt => new LightningBolt { Level = level },
        EntityType.EyeOfEnder => new EyeOfEnder { Level = level },
        EntityType.EnderPearl => new EnderPearl { Level = level },
        EntityType.Tnt => new PrimedTnt { Level = level },
        EntityType.ItemFrame => new ItemFrame { Level = level },
        EntityType.GlowItemFrame => new GlowItemFrame { Level = level },
        EntityType.TextDisplay => new TextDisplay { Level = level },
        EntityType.BlockDisplay or EntityType.ItemDisplay => new DisplayEntity { Level = level, Type = type },
        EntityType.Cushion => new Cushion { Level = level },
        EntityType.Interaction => new Interaction { Level = level },
        EntityType.OminousItemSpawner => new OminousItemSpawner { Level = level },
        EntityType.Marker => new Entity { Level = level, Type = type },
        EntityType.Painting => new Painting { Level = level },
        EntityType.ArmorStand => new ArmorStand { Level = level },
        EntityType.LeashKnot => new LeashKnot { Level = level },
        EntityType.ExperienceBottle => new ThrownExperienceBottle { Level = level },
        EntityType.DragonFireball => new DragonFireball(level),
        EntityType.Horse => new Horse { Level = level },
        EntityType.Llama => new Llama { Level = level },
        EntityType.Donkey => new Donkey { Level = level },
        EntityType.SkeletonHorse => new SkeletonHorse { Level = level },
        EntityType.ZombieHorse => new ZombieHorse { Level = level },
        EntityType.Minecart => new Minecart { Level = level },
        EntityType.ChestMinecart => new ChestMinecart { Level = level },
        EntityType.FurnaceMinecart => new FurnaceMinecart { Level = level },
        EntityType.HopperMinecart => new HopperMinecart { Level = level },
        EntityType.TntMinecart => new TntMinecart { Level = level },
        EntityType.SpawnerMinecart => new SpawnerMinecart { Level = level },
        EntityType.CommandBlockMinecart => new CommandBlockMinecart { Level = level },
        _ when Boat.IsBoat(type) => Boat.Create(type, level),
        _ => type.IsNonLiving() ? new Entity { Level = level } : new Living { Level = level }
    });

    internal static Mob? CreateMob(ILevel level, EntityType? type) => type switch
    {
        EntityType.Breeze => new Breeze { Level = level },
        EntityType.SulfurCube => new SulfurCube { Level = level, Type = type },
        EntityType.CamelHusk => new CamelHusk { Level = level },
        EntityType.Creaking => new Creaking { Level = level },
        EntityType.Giant => new Giant { Level = level },
        EntityType.TraderLlama => new TraderLlama { Level = level },
        EntityType.WanderingTrader => new WanderingTrader { Level = level },
        EntityType.ZombieNautilus => new ZombieNautilus { Level = level },
        EntityType.ZombieVillager => new ZombieVillager { Level = level },
        EntityType.Wither => new Wither { Level = level },
        EntityType.EnderDragon => new EnderDragon { Level = level },
        EntityType.Warden => new Warden { Level = level },
        EntityType.Allay => new Allay { Level = level },
        EntityType.Armadillo => new Armadillo { Level = level },
        EntityType.CopperGolem => new CopperGolem { Level = level },
        EntityType.HappyGhast => new HappyGhast { Level = level },
        EntityType.Nautilus => new Nautilus { Level = level },
        EntityType.Sniffer => new Sniffer { Level = level },
        EntityType.Strider => new Strider { Level = level },
        EntityType.Turtle => new Turtle { Level = level },
        EntityType.Pig => new Pig { Level = level },
        EntityType.Rabbit => new Rabbit { Level = level },
        EntityType.PolarBear => new PolarBear { Level = level },
        EntityType.Cow => new Cow { Level = level },
        EntityType.Mooshroom => new Mooshroom { Level = level },
        EntityType.Chicken => new Chicken { Level = level },
        EntityType.Sheep => new Sheep { Level = level },
        EntityType.Zombie => new Zombie { Level = level },
        EntityType.Husk => new Husk { Level = level },
        EntityType.Skeleton => new Skeleton { Level = level },
        EntityType.Stray => new Stray { Level = level },
        EntityType.Bogged => new Bogged { Level = level },
        EntityType.Parched => new Parched { Level = level },
        EntityType.Creeper => new Creeper { Level = level },
        EntityType.Slime => new Slime { Level = level },
        EntityType.Horse => new Horse { Level = level },
        EntityType.ZombieHorse => new ZombieHorse { Level = level },
        EntityType.Villager => new Villager { Level = level },
        EntityType.IronGolem => new IronGolem { Level = level },
        EntityType.Ocelot => new Ocelot { Level = level },
        EntityType.Cat => new Cat { Level = level },
        EntityType.Camel => new Camel { Level = level },
        EntityType.Blaze => new Blaze { Level = level },
        EntityType.CaveSpider => new CaveSpider { Level = level },
        EntityType.Spider => new Spider { Level = level },
        EntityType.Enderman => new Enderman { Level = level },
        EntityType.Ghast => new Ghast { Level = level },
        EntityType.MagmaCube => new MagmaCube { Level = level },
        EntityType.Silverfish => new Silverfish { Level = level },
        EntityType.SnowGolem => new SnowGolem { Level = level },
        EntityType.Squid => new Squid { Level = level },
        EntityType.Bat => new Bat { Level = level },
        EntityType.Bee => new Bee { Level = level },
        EntityType.Fox => new Fox { Level = level },
        EntityType.Frog => new Frog { Level = level },
        EntityType.Llama => new Llama { Level = level },
        EntityType.SkeletonHorse => new SkeletonHorse { Level = level },
        EntityType.Tadpole => new Tadpole { Level = level },
        EntityType.GlowSquid => new GlowSquid { Level = level },
        EntityType.Dolphin => new Dolphin { Level = level },
        EntityType.Donkey => new Donkey { Level = level },
        EntityType.Axolotl => new Axolotl { Level = level },
        EntityType.Goat => new Goat { Level = level },
        EntityType.Panda => new Panda { Level = level },
        EntityType.Parrot => new Parrot { Level = level },
        EntityType.Wolf => new Wolf { Level = level },
        EntityType.WitherSkeleton => new WitherSkeleton { Level = level },
        EntityType.Endermite => new Endermite { Level = level },
        EntityType.Mule => new Mule { Level = level },
        EntityType.Vindicator => new Vindicator { Level = level },
        EntityType.Cod => new Cod { Level = level },
        EntityType.Salmon => new Salmon { Level = level },
        EntityType.TropicalFish => new TropicalFish { Level = level },
        EntityType.Pufferfish => new Pufferfish { Level = level },
        EntityType.Drowned => new Drowned { Level = level },
        EntityType.ZombifiedPiglin => new ZombifiedPiglin { Level = level },
        EntityType.Guardian => new Guardian { Level = level },
        EntityType.ElderGuardian => new ElderGuardian { Level = level },
        EntityType.Hoglin => new Hoglin { Level = level },
        EntityType.Zoglin => new Zoglin { Level = level },
        EntityType.Pillager => new Pillager { Level = level },
        EntityType.PiglinBrute => new PiglinBrute { Level = level },
        EntityType.Vex => new Vex { Level = level },
        EntityType.Ravager => new Ravager { Level = level },
        EntityType.Evoker => new Evoker { Level = level },
        EntityType.Phantom => new Phantom { Level = level },
        EntityType.Illusioner => new Illusioner { Level = level },
        EntityType.Witch => new Witch { Level = level },
        EntityType.Piglin => new Piglin { Level = level },
        EntityType.Shulker => new Shulker { Level = level },
        _ => null
    };
}
