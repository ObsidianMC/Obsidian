using Obsidian.API.AI;
using Obsidian.API.Inventory;
using Obsidian.Entities.AI;
using Obsidian.Nbt;
using Obsidian.Nbt.Interfaces;
using Obsidian.WorldData;
using Obsidian.WorldData.Generators;

namespace Obsidian.Entities;

[MinecraftEntity("minecraft:turtle")]
public sealed partial class Turtle : FarmAnimal
{
    internal bool GoingHome { get; set; }
    internal Vector? TravelPosition { get; set; }

    internal override float GetWalkTargetValue(Vector position)
    {
        if (!GoingHome && AI.RandomPosition.IsWater(this, position))
            return 10;
        var sand = Terrain.GetBlock(position - Vector.Up)?.RegistryId is BlockIds.Sand or BlockIds.RedSand;
        return sand ? 10 : WalkLightValue(position);
    }

    // Vanilla's Turtle.thunderHit: lightning kills it outright, without setting it on fire.
    internal override ValueTask ThunderHitAsync(LightningBolt bolt) =>
        DamageCombatAsync(this, float.MaxValue, CombatDamageKind.Lightning);

    internal Vector Home { get; private set; }
    internal bool HasEgg { get; set; }
    internal bool Laying { get; set; }
    public Turtle()
    {
        Type = EntityType.Turtle;
        SetPathfindingMalus(AI.PathType.WATER, 0);
        SetPathfindingMalus(AI.PathType.DOOR_IRON_CLOSED, -1);
        SetPathfindingMalus(AI.PathType.DOOR_WOOD_CLOSED, -1);
        SetPathfindingMalus(AI.PathType.DOOR_OPEN, -1);

        // Vanilla's TurtlePathNavigation: amphibious navigation.
        NavigationBackend.Kind = AI.NavigationKind.Amphibious;
    }
    internal void SetHome(Vector point) => Home = point;
    internal override bool SwimmingNavigation => true;
    protected override bool UsesFloatGoal => false;
    protected override string? SoundName => "turtle";
    protected override float DimensionScale => IsBaby ? 0.3f : 1;
    protected override bool CanEat(ItemStack? item) => item is { Count: > 0, Holder.Id: ItemIds.Seagrass };
    internal override bool CanBreed => !HasEgg && base.CanBreed;
    protected override VectorD Travel() => VolumeMovement.Travel(this, InWater);

    protected override ValueTask TickAirSupplyAsync()
    {
        Air = 300;
        return default;
    }

    protected override void FinalizeSpawn() => Home = (Vector)Position.Floor();

    // Vanilla's Turtle.registerGoals. Its TurtleGoToWaterGoal is Obsidian's water search, and its TurtleBreedGoal is
    // the breed goal, as breeding gives a turtle its egg (see CreateOffspring).
    protected override void ConfigureAi(IAiBuilder ai)
    {
        ai.Goals.Add(0, "minecraft:panic", new PanicGoal(this, 1.2f) { AlwaysSeeksWaterWithin = 7 });
        ai.Goals.Add(1, "minecraft:breed", new BreedGoal(this));
        ai.Goals.Add(1, "minecraft:turtle_lay_egg", new TurtleLayEggGoal(this));
        ai.Goals.Add(2, "minecraft:tempt", new TemptGoal(this, CanEat, 1.1f));
        ai.Goals.Add(3, "minecraft:seek_water", new SeekWaterGoal(this));
        ai.Goals.Add(4, "minecraft:turtle_go_home", new TurtleGoHomeGoal(this));
        ai.Goals.Add(7, "minecraft:turtle_travel", new TurtleTravelGoal(this));
        ai.Goals.Add(8, "minecraft:look_at_player", new LookAtPlayerGoal(this, 8));
        ai.Goals.Add(9, "minecraft:turtle_random_stroll", new TurtleRandomStrollGoal(this));
    }

    // Vanilla's homePos.closerToCenterThan: within a distance of the home block's centre.
    internal bool IsHomeWithin(double distance)
    {
        var center = new VectorD(Home.X + 0.5, Home.Y + 0.5, Home.Z + 0.5);
        return (Position - center).MagnitudeSquared() < distance * distance;
    }

    // Vanilla's Level.getSeaLevel: the generator's, -63 for a superflat level, or the overworld's.
    internal int SeaLevel => (Level as AbstractLevel)?.Generator switch
    {
        MojangGenerator generator => generator.SeaLevel,
        SuperflatGenerator => -63,
        _ => 63
    };

    protected override IEntity CreateOffspring(Animal mate)
    {
        HasEgg = true;
        SynchronizeMetadata();
        return this;
    }

    protected override async ValueTask TickMobAsync()
    {
        var baby = IsBaby;
        await base.TickMobAsync();
        if (baby && !IsBaby)
            DropItem(ItemsRegistry.TurtleScute);
    }

    internal async ValueTask LayEggAsync(Vector point)
    {
        if (Terrain.GetBlock(point)?.IsAir != true
            || Terrain.GetBlock(point - new Vector(0, 1, 0))?.RegistryId is not (BlockIds.Sand or BlockIds.RedSand))
        {
            return;
        }

        await Level.SetBlockAsync(point, BlocksRegistry.TurtleEgg.WithProperty("eggs", Random.Next(1, 5)), true);
        HasEgg = false;
        Laying = false;
        LoveTicks = 0;
        SynchronizeMetadata();
    }

    protected override ValueTask OnDeathAsync(IEntity source)
    {
        if (!IsBaby)
            DropItem(ItemsRegistry.Seagrass, Random.Next(3));
        return default;
    }

    public override void Write(INetStreamWriter writer)
    {
        base.Write(writer);
        writer.WriteEntityMetadataType(AgeableMetadataCount, EntityMetadataType.Boolean);
        writer.WriteBoolean(HasEgg);
        writer.WriteEntityMetadataType(AgeableMetadataCount + 1, EntityMetadataType.Boolean);
        writer.WriteBoolean(Laying);
    }

    protected override void WriteAdditionalSave(INbtWriter writer)
    {
        writer.WriteBool("has_egg", HasEgg);
        writer.WriteArray("home_pos", new[] { Home.X, Home.Y, Home.Z });
    }

    protected override void ReadAdditionalSave(NbtCompound tag)
    {
        HasEgg = tag.TryGetBool("has_egg", out var egg) && egg;
        Home = (Vector)Position.Floor();
        if (tag.TryGetTag<NbtArray<int>>("home_pos", out var home) && home.Count == 3)
        {
            var coordinates = home.GetArray();
            Home = new Vector(coordinates[0], coordinates[1], coordinates[2]);
    }
}
}

internal sealed class TurtleLayEggGoal(Turtle turtle) : NavigationGoal(turtle, 1)
{
    private Vector point;
    private int ticks;
    public override bool TickEveryTick => true;

    public override bool CanStart()
    {
        if (!turtle.HasEgg)
            return false;
        for (var attempt = 0; attempt < 30; attempt++)
        {
            point = turtle.Home + new Vector(turtle.Random.Next(-8, 9), turtle.Random.Next(-2, 3), turtle.Random.Next(-8, 9));
            if (turtle.Terrain.GetBlock(point)?.IsAir == true
                && turtle.Terrain.GetBlock(point - new Vector(0, 1, 0))?.RegistryId
                    is BlockIds.Sand or BlockIds.RedSand)
            {
                return true;
            }
        }
        return false;
    }

    public override ValueTask StartAsync()
    {
        ticks = 0;
        MoveTo(new VectorD(point.X + 0.5, point.Y, point.Z + 0.5));
        return default;
    }

    public override bool CanContinue() => turtle.HasEgg && turtle.AiTick - turtle.LastHurtTick > 100 && ticks < 1000;

    public override async ValueTask TickAsync()
    {
        ticks++;
        var target = new VectorD(point.X + 0.5, point.Y, point.Z + 0.5);
        if ((target - turtle.Position).MagnitudeSquared() > 2)
        {
            MoveTo(target);
            return;
    }
        if (turtle.InWater || turtle.Terrain.GetBlock(point)?.IsAir != true)
            return;
        Navigation.Stop();
        turtle.MoveControl.Stop();
        if (!turtle.Laying)
        {
            turtle.Laying = true;
            ticks = 0;
            turtle.SynchronizeMetadata();
}
        if (ticks >= 200)
            await turtle.LayEggAsync(point);
    }

    public override void Stop()
    {
        base.Stop();
        turtle.Laying = false;
        turtle.SynchronizeMetadata();
    }
}

internal sealed class TurtleRandomStrollGoal(Turtle turtle) : RandomStrollGoal(turtle, 1, 100)
{
    public override bool CanStart() => !turtle.InWater && !turtle.GoingHome && !turtle.HasEgg && base.CanStart();
}

// Vanilla's TurtleGoHomeGoal: a grown turtle with an egg, or now and then one more than 64 blocks from home, heads
// home in legs of up to 16 blocks, keeping to water while it's far off, until it's within 7 blocks, stuck, or has
// spent 300 of its goal ticks within 16 blocks.
internal sealed class TurtleGoHomeGoal(Turtle turtle) : NavigationGoal(turtle, 1)
{
    private bool stuck;
    private int closeToHomeTryTicks;

    // Vanilla's goal sets no control flags, so it runs alongside the goals that move the turtle.
    public override GoalControls Controls => GoalControls.None;

    internal bool Stuck => stuck;

    /// <summary>Where the last leg headed, or null before the first.</summary>
    internal VectorD? Destination { get; private set; }

    public override bool CanStart()
    {
        if (turtle.IsBaby)
            return false;
        if (turtle.HasEgg)
            return true;
        return turtle.Random.Next(350) == 0 && !turtle.IsHomeWithin(64);
    }

    public override ValueTask StartAsync()
    {
        turtle.GoingHome = true;
        stuck = false;
        closeToHomeTryTicks = 0;
        return default;
    }

    public override bool CanContinue() => !turtle.IsHomeWithin(7) && !stuck && closeToHomeTryTicks <= 300;

    public override ValueTask TickAsync()
    {
        var closeToHome = turtle.IsHomeWithin(16);
        if (closeToHome)
            closeToHomeTryTicks++;

        if (Navigation.IsNavigating)
            return default;

        var home = new VectorD(turtle.Home.X + 0.5, turtle.Home.Y, turtle.Home.Z + 0.5);
        var next = RandomPosition.FindTowards(turtle, 16, 3, home, (float)(Math.PI / 10))
            ?? RandomPosition.FindTowards(turtle, 8, 7, home, (float)(Math.PI / 2));
        if (next is VectorD point && !closeToHome
            && turtle.Terrain.GetBlock((Vector)point.Floor())?.RegistryId != BlockIds.Water)
        {
            next = RandomPosition.FindTowards(turtle, 16, 5, home, (float)(Math.PI / 2));
        }

        if (next is not VectorD destination)
        {
            stuck = true;
            return default;
        }

        Destination = destination;
        MoveTo(destination);
        return default;
    }

    // Vanilla's stop leaves the path to whatever goal moves the turtle next.
    public override void Stop() => turtle.GoingHome = false;
}

// Vanilla's TurtleTravelGoal: a turtle in water, not heading home and without an egg, picks a far point within 512
// blocks across and 4 up or down (kept level when that would rise above the sea) and swims toward it in legs of up to
// 16 blocks, while the chunks around each leg's end are loaded.
internal sealed class TurtleTravelGoal(Turtle turtle) : NavigationGoal(turtle, 1)
{
    private bool stuck;

    // Vanilla's goal sets no control flags, so it runs alongside the goals that move the turtle.
    public override GoalControls Controls => GoalControls.None;

    internal bool Stuck => stuck;

    /// <summary>Where the last leg headed, or null before the first.</summary>
    internal VectorD? Destination { get; private set; }

    public override bool CanStart() => !turtle.GoingHome && !turtle.HasEgg && turtle.InWater;

    public override ValueTask StartAsync()
    {
        var x = turtle.Random.Next(1025) - 512;
        var y = turtle.Random.Next(9) - 4;
        var z = turtle.Random.Next(1025) - 512;
        if (y + turtle.Position.Y > turtle.SeaLevel - 1)
            y = 0;

        turtle.TravelPosition = (Vector)(turtle.Position + new VectorD(x, y, z)).Floor();
        stuck = false;
        return default;
    }

    public override ValueTask TickAsync()
    {
        if (turtle.TravelPosition is not Vector travel)
        {
            stuck = true;
            return default;
        }

        if (Navigation.IsNavigating)
            return default;

        var target = new VectorD(travel.X + 0.5, travel.Y, travel.Z + 0.5);
        var next = RandomPosition.FindTowards(turtle, 16, 3, target, (float)(Math.PI / 10))
            ?? RandomPosition.FindTowards(turtle, 8, 7, target, (float)(Math.PI / 2));
        if (next is VectorD point && !ChunksLoadedAround((int)Math.Floor(point.X), (int)Math.Floor(point.Z)))
            next = null;

        if (next is not VectorD destination)
        {
            stuck = true;
            return default;
        }

        Destination = destination;
        MoveTo(destination);
        return default;
    }

    // Level.hasChunksAt over the 34 blocks around the leg's end.
    private bool ChunksLoadedAround(int x, int z)
    {
        if (turtle.Level is not AbstractLevel level)
            return false;

        for (var chunkX = (x - 34) >> 4; chunkX <= (x + 34) >> 4; chunkX++)
        {
            for (var chunkZ = (z - 34) >> 4; chunkZ <= (z + 34) >> 4; chunkZ++)
            {
                if (level.GetLoadedChunk(chunkX, chunkZ) is null)
                    return false;
            }
        }
        return true;
    }

    public override bool CanContinue() =>
        Navigation.IsNavigating && !stuck && !turtle.GoingHome && turtle.LoveTicks <= 0 && !turtle.HasEgg;

    // Vanilla's stop forgets the travel position only: the path is left to whatever goal moves the turtle next.
    public override void Stop() => turtle.TravelPosition = null;
}
