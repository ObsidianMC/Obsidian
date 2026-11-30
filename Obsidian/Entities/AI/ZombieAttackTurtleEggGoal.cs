using Obsidian.API.AI;
using Obsidian.API.Inventory;
using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.WorldData;

namespace Obsidian.Entities.AI;

/// <summary>
/// Vanilla's <c>ZombieAttackTurtleEggGoal</c>: while mob griefing is on, a zombie now and then looks for a turtle egg
/// with room above it, up to 24 blocks across and 3 up or down, walks onto it and stamps on it for three seconds until
/// the clutch breaks. Its searches, waits and stamping draw from the zombie's random in vanilla's order, and the goal
/// keeps vanilla's class name, which the tick replay compares.
/// </summary>
internal sealed class ZombieAttackTurtleEggGoal(Zombie zombie) : NavigationGoal(zombie, 1)
{
    private const int SearchRange = 24;
    private const int VerticalSearchRange = 3;
    private const int GiveUpTicks = 1200;

    // How close the zombie's position must come to the centre of the block above the egg.
    private const double AcceptedDistance = 1.14;

    private static readonly ParticleData EggCrumbs = new ItemCrumbs(ItemsRegistry.GetSingleItem(ItemsRegistry.Egg));
    private static readonly ParticleData Poof = new ParticleDefinition((int)ParticleType.Poof, "minecraft:poof");

    // The blocks RemoveBlockGoal.getPosWithBlock checks for an egg after the zombie's own: below, west, east, north,
    // south and two below.
    private static readonly Vector[] Neighbours =
    [
        new(0, -1, 0),
        new(-1, 0, 0),
        new(1, 0, 0),
        new(0, 0, -1),
        new(0, 0, 1),
        new(0, -2, 0)
    ];

    // The selection checks to skip before searching again.
    private int nextStartTick;

    // Ticks spent walking to the egg, less those spent on it; the goal gives up past either limit.
    private int tryTicks;
    private int maxStayTicks;

    private Vector egg;
    private bool reachedTarget;
    private int ticksOnEgg;

    public override GoalControls Controls => GoalControls.Move | GoalControls.Jump;

    public override bool TickEveryTick => true;

    public override bool CanStart()
    {
        if (!zombie.Level.LevelData.GetBooleanRule("mob_griefing"))
            return false;

        if (nextStartTick > 0)
        {
            nextStartTick--;
            return false;
        }

        if (FindNearestEgg())
        {
            nextStartTick = ReducedTickDelay(20);
            return true;
        }

        nextStartTick = ReducedTickDelay(200 + zombie.Random.Next(200));
        return false;
    }

    public override bool CanContinue() => tryTicks >= -maxStayTicks && tryTicks <= GiveUpTicks && IsValidTarget(egg);

    public override ValueTask StartAsync()
    {
        MoveTo(new VectorD(egg.X + 0.5, egg.Y + 1, egg.Z + 0.5));
        tryTicks = 0;

        var stayBound = zombie.Random.Next(1200) + 1200;
        maxStayTicks = zombie.Random.Next(stayBound) + 1200;
        ticksOnEgg = 0;
        return default;
    }

    // Vanilla leaves the path to whichever goal moves next, and leaves the zombie as if it had fallen a block.
    public override void Stop() => zombie.ContactFallDistance = 1;

    public override async ValueTask TickAsync()
    {
        WalkToEgg();

        var stampedOn = EggUnder((Vector)zombie.Position.Floor());
        if (!reachedTarget || stampedOn is not Vector stamped || zombie.Level is not AbstractLevel level)
            return;

        if (ticksOnEgg > 0)
        {
            SetVerticalMotion(0.3);
            var spread = new VectorF(
                (zombie.Random.NextSingle() - 0.5f) * 0.08f,
                (zombie.Random.NextSingle() - 0.5f) * 0.08f,
                (zombie.Random.NextSingle() - 0.5f) * 0.08f);
            level.SpawnParticles(EggCrumbs, new VectorD(stamped.X + 0.5, stamped.Y + 0.7, stamped.Z + 0.5), 3, spread, 0.15f);
        }

        if (ticksOnEgg % 2 == 0)
        {
            SetVerticalMotion(-0.3);
            if (ticksOnEgg % 6 == 0)
            {
                var pitch = 0.9f + zombie.Random.NextSingle() * 0.2f;
                PlaySound(level, egg, "minecraft:entity.zombie.destroy_egg", SoundCategory.Hostile, 0.5f, pitch);
            }
        }

        if (ticksOnEgg > 60)
        {
            await BreakAsync(level, stamped);
        }

        ticksOnEgg++;
    }

    // MoveToBlockGoal.tick: walks to the block above the egg, and counts the ticks it takes or spends there.
    private void WalkToEgg()
    {
        var above = egg + Vector.Up;
        var center = new VectorD(above.X + 0.5, above.Y + 0.5, above.Z + 0.5);
        if ((zombie.Position - center).MagnitudeSquared() < AcceptedDistance * AcceptedDistance)
        {
            reachedTarget = true;
            tryTicks--;
            return;
        }

        reachedTarget = false;
        tryTicks++;
        if (tryTicks % 40 == 0)
            MoveTo(new VectorD(above.X + 0.5, above.Y, above.Z + 0.5));
    }

    private async ValueTask BreakAsync(AbstractLevel level, Vector stamped)
    {
        await level.SetBlockAsync(stamped, BlocksRegistry.Air, true);

        // Every mob's random is a MobRandom, the only one with Java's Gaussian draws.
        var random = (MobRandom)zombie.Random;
        var position = new VectorD(stamped.X + 0.5, stamped.Y, stamped.Z + 0.5);
        for (var puff = 0; puff < 20; puff++)
        {
            var spread = new VectorF(
                (float)(random.NextGaussian() * 0.02),
                (float)(random.NextGaussian() * 0.02),
                (float)(random.NextGaussian() * 0.02));
            level.SpawnParticles(Poof, position, 1, spread, 0.15f);
        }

        // The breaking sound's pitch comes from the level's random, not the zombie's.
        var pitch = 0.9f + level.GrowthRandom.NextFloat() * 0.2f;
        PlaySound(level, stamped, "minecraft:block.turtle_egg.break", SoundCategory.Blocks, 0.7f, pitch);
    }

    private void SetVerticalMotion(double y) => zombie.Motion = new VectorD(zombie.Motion.X, y, zombie.Motion.Z);

    // MoveToBlockGoal.findNearestBlock's order: layers 0, 1, -1, 2, -2... below the zombie's feet, each in rings of
    // growing size, every ring from its middle outwards, positive offsets before negative ones.
    private bool FindNearestEgg()
    {
        var origin = (Vector)zombie.Position.Floor();
        for (var y = 0; y <= VerticalSearchRange; y = y > 0 ? -y : 1 - y)
        {
            for (var ring = 0; ring < SearchRange; ring++)
            {
                for (var x = 0; x <= ring; x = x > 0 ? -x : 1 - x)
                {
                    var edge = x < ring && x > -ring;
                    for (var z = edge ? ring : 0; z <= ring; z = z > 0 ? -z : 1 - z)
                    {
                        var candidate = origin + new Vector(x, y - 1, z);
                        if (zombie.IsWithinHome(candidate) && IsValidTarget(candidate))
                        {
                            egg = candidate;
                            return true;
                        }
                    }
                }
            }
        }

        return false;
    }

    // RemoveBlockGoal.isValidTarget: a loaded turtle egg with two blocks of air above it.
    private bool IsValidTarget(Vector position) =>
        zombie.Terrain.GetBlock(position) is { RegistryId: BlockIds.TurtleEgg }
        && zombie.Terrain.GetBlock(position + Vector.Up) is { IsAir: true }
        && zombie.Terrain.GetBlock(position + new Vector(0, 2, 0)) is { IsAir: true };

    // RemoveBlockGoal.getPosWithBlock: the egg the zombie stands in, or beside, or one or two blocks under.
    private Vector? EggUnder(Vector position)
    {
        if (IsEgg(position))
            return position;

        foreach (var offset in Neighbours)
        {
            if (IsEgg(position + offset))
                return position + offset;
        }

        return null;
    }

    private bool IsEgg(Vector position) => zombie.Terrain.GetBlock(position) is { RegistryId: BlockIds.TurtleEgg };

    // Vanilla's Level.playSound at a block: from its centre, seeded from the level's sound stream.
    private static void PlaySound(
        AbstractLevel level,
        Vector block,
        string sound,
        SoundCategory category,
        float volume,
        float pitch)
    {
        var position = (VectorD)block + 0.5;
        var packet = new SoundPacket
        {
            SoundLocation = sound,
            SoundPosition = new SoundPosition(position.X, position.Y, position.Z),
            Category = category,
            Volume = volume,
            Pitch = pitch,
            Seed = level.NextSoundSeed()
        };
        level.PacketBroadcaster.BroadcastToLevelInRange(level, position, packet);
    }

    // An item particle, which shows the item's texture.
    private sealed class ItemCrumbs(ItemStack item) : ParticleData
    {
        public override ParticleType ParticleType => ParticleType.Item;

        public override void Write(INetStreamWriter writer) => writer.WriteItemStackTemplate(item);
    }
}
