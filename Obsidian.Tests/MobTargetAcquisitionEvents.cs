using Obsidian.API;
using Obsidian.API.AI;
using Obsidian.API.Blocks;
using Obsidian.API.Events;
using Obsidian.API.Inventory;
using Obsidian.API.Registries;
using Obsidian.Entities;
using Obsidian.Entities.AI;
using Obsidian.Nbt;
using Obsidian.Registries;
using Obsidian.Tests.Fakes;
using Obsidian.WorldData;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace Obsidian.Tests;

/// <summary>
/// The target changes that used to bypass <see cref="MobTargetEventArgs"/> now raise it: a goal's stop clearing the
/// target, and a hive harvest angering its bees. Plus the plugin factory's hurt-by options.
/// </summary>
public sealed class MobTargetAcquisitionEvents
{
    private static readonly Vector origin = new(8, 64, 8);
    private const BlockUpdateFlags Quiet = BlockUpdateFlags.KnownShape | BlockUpdateFlags.SkipOnPlace;

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task AGoalStoppingAsksBeforeDroppingItsTarget()
    {
        await using var context = CreateServer("goal-stop");
        var pillager = (Mob)context.World.SpawnEntity(Center(0, 0), EntityType.Pillager);
        var pig = (Mob)context.World.SpawnEntity(Center(3, 0), EntityType.Pig);
        var cancel = true;
        var seen = Record(context, targeting => cancel && targeting.Reason == TargetReason.Forgotten);

        // The hurt-by goal targets the pig, then stops once the pig is out of range: cancelled, the target stays.
        await pillager.DamageAsync(pig, 1);
        await TickAsync(pillager, 2);
        Assert.Same(pig, pillager.AttackTarget);
        pig.Position = Center(60, 0);
        await TickAsync(pillager, 2);
        Assert.Same(pig, pillager.AttackTarget);

        // Hurt again once the hit's invulnerability ends, the goal starts on the target it kept and stops again:
        // not cancelled, the target goes.
        await TickAsync(pillager, 10);
        cancel = false;
        await pillager.DamageAsync(pig, 1);
        await TickAsync(pillager, 4);
        Assert.Null(pillager.AttackTarget);

        TargetReason[] expected = [TargetReason.HurtBy, TargetReason.Forgotten, TargetReason.Forgotten];
        Assert.Equal(expected, seen.Select(targeting => targeting.Reason));
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task CancellingAHarvestsProvocationLeavesThatBeeCalm()
    {
        await using var context = CreateServer("hive");
        PrepareHive(context.World);
        var calm = (Bee)context.World.SpawnEntity(Center(3, 1), EntityType.Bee);
        var angry = (Bee)context.World.SpawnEntity(Center(-3, 1), EntityType.Bee);
        var player = Player(context, Center(6, 0));
        var seen = Record(context, targeting => ReferenceEquals(targeting.Mob, calm));

        // The harvest angers both bees; each turns on the player on its next tick, where one is cancelled.
        await HarvestAsync(context, player);
        Assert.Null(calm.AttackTarget);
        await calm.TickAsync();
        await angry.TickAsync();

        Assert.Null(calm.AttackTarget);
        Assert.Equal(0, calm.AngerTicks);
        Assert.Same(player, angry.AttackTarget);
        Assert.True(angry.AngerTicks > 0);
        var expected = new (IMob, TargetReason)[] { (calm, TargetReason.Provoked), (angry, TargetReason.Provoked) };
        Assert.Equal(expected, seen.Select(targeting => (targeting.Mob, targeting.Reason)));
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task ThePluginHurtByFactoryTakesAlertsAndExceptions()
    {
        await using var context = CreateServer("factory");
        var zombie = (Mob)context.World.SpawnEntity(Center(0, 0), EntityType.Zombie);
        var ally = (Mob)context.World.SpawnEntity(Center(4, 0), EntityType.Zombie);
        var husk = (Mob)context.World.SpawnEntity(Center(-4, 0), EntityType.Husk);
        var pig = (Mob)context.World.SpawnEntity(Center(0, 3), EntityType.Pig);
        var vanilla = new AiBuilder(zombie).Vanilla;

        // An ignored attacker isn't targeted.
        await zombie.DamageAsync(pig, 1);
        Assert.False(vanilla.HurtByTarget(alertOthers: true, ignoreDamageFrom: [EntityType.Pig]).CanStart());

        // Without alerts, no one else turns on the pig.
        await StartAsync(vanilla.HurtByTarget(alertOthers: false));
        Assert.Same(pig, zombie.AttackTarget);
        Assert.Null(ally.AttackTarget);
        Assert.Null(husk.AttackTarget);

        // Alerting only husks, the husk does and the zombie beside it doesn't.
        zombie.AttackTarget = null;
        await zombie.DamageAsync(pig, 1);
        await StartAsync(vanilla.HurtByTarget(alertOthers: true, alerted: [EntityType.Husk]));
        Assert.Null(ally.AttackTarget);
        Assert.Same(pig, husk.AttackTarget);

        // The parameterless factory still alerts the mob's own type.
        zombie.AttackTarget = null;
        husk.AttackTarget = null;
        await zombie.DamageAsync(pig, 1);
        await StartAsync(vanilla.HurtByTarget());
        Assert.Same(pig, ally.AttackTarget);
        Assert.Null(husk.AttackTarget);
    }

    private static async Task StartAsync(MobGoal goal)
    {
        Assert.True(goal.CanStart());
        await goal.StartAsync();
    }

    private static async Task TickAsync(Mob mob, int ticks)
    {
        for (var tick = 0; tick < ticks; tick++)
            await mob.TickAsync();
    }

    private static void PrepareHive(World world)
    {
        var block = BlocksRegistry.Beehive.WithProperty("facing", "south").WithProperty("honey_level", 5);
        world.BlockUpdates.SetBlock(origin, block, Quiet);
        var hive = Assert.IsType<DataBlockEntity>(world.GetResidentBlockEntity(origin));
        hive.Set(new NbtList(NbtTagType.Compound, "bees")
        {
            new NbtCompound
            {
                new NbtCompound("entity_data") { new NbtTag<string>("id", "minecraft:bee") },
                new NbtTag<int>("ticks_in_hive", 0),
                new NbtTag<int>("min_ticks_in_hive", 600)
            }
        });
    }

    private static async Task HarvestAsync(RealServerContext context, Entities.Player player)
    {
        var world = context.World;
        player.Inventory.SetItem(36, new ItemStack(ItemsRegistry.Shears, 1));
        var use = new BlockUse
        {
            Server = context.Server,
            Level = world,
            Player = player,
            Position = origin,
            Block = world.BlockUpdates.GetBlock(origin),
            BlockEntity = world.GetResidentBlockEntity(origin),
            Face = BlockFace.South,
            Cursor = new VectorD(0.5, 0.5, 0.5),
            Hand = InteractionHand.MainHand,
            HandSlot = player.CurrentHeldItemSlot,
            Item = player.GetHeldItem(),
            UsedItem = player.GetHeldItem() is ItemStack item ? new ItemStack(item, item.Count) : null,
            Sequence = 1
        };

        var behavior = BlocksRegistry.GetUseItemOnBehavior(use.Block.RegistryId);
        Assert.NotNull(behavior);
        Assert.Equal(UseResult.Success, await behavior.UseItemOnAsync(use));
        await world.RunQueuedEntityActionsAsync();
    }

    private static Entities.Player Player(RealServerContext context, VectorD position)
    {
        var player = TestServerFactory.CreateConnectedPlayer(context.Server, context.World, "Harvester", position);
        context.World.TryAddPlayer(player);
        player.GameMode = GameMode.Survival;
        return player;
    }

    private static VectorD Center(int x, int y) => new(origin.X + x + 0.5, origin.Y + y, origin.Z + 0.5);

    private static RealServerContext CreateServer(string name)
    {
        var context = TestServerFactory.CreateServer($"target-events-{name}-{Guid.NewGuid():N}");
        var world = context.World;
        for (var x = -1; x <= 5; x++)
        {
            for (var z = -1; z <= 1; z++)
                world.LoadRegionByChunk(x, z).SetChunk(new Chunk(x, z, world.MinY, world.Height, ChunkGenStage.full));
        }

        return context;
    }

    // Records every target event, cancelling those the filter picks.
    private static List<MobTargetEventArgs> Record(RealServerContext context, Func<MobTargetEventArgs, bool> cancel)
    {
        var seen = new List<MobTargetEventArgs>();
        context.EventDispatcher.RegisterEvent(null, (Func<MobTargetEventArgs, ValueTask>)(targeting =>
        {
            seen.Add(targeting);
            if (cancel(targeting))
                targeting.Cancel();

            return ValueTask.CompletedTask;
        }));

        return seen;
    }
}
