using Obsidian.API;
using Obsidian.API.AI;
using Obsidian.API.Events;
using Obsidian.API.Registries;
using Obsidian.Entities;
using Obsidian.Nbt;
using Obsidian.Tests.Fakes;
using Obsidian.WorldData;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Xunit;

namespace Obsidian.Tests;

/// <summary>
/// Mobs' own targeting outside the target goals raises <see cref="MobTargetEventArgs"/>: a handler cancelling it
/// leaves the target as it was, and the same path sets the target when no handler cancels.
/// </summary>
public sealed class MobTargetEvents
{
    private static readonly VectorD position = new(8, 70, 8);

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task CancellingAnEndermansRetaliationKeepsItCalm()
    {
        await using var context = TestServerFactory.CreateServer($"mob-target-enderman-{Guid.NewGuid():N}");
        var enderman = (Enderman)context.World.SpawnEntity(position, EntityType.Enderman);
        var attacker = (Mob)context.World.SpawnEntity(position + new VectorD(2, 0, 0), EntityType.Pig);
        var cancel = true;
        var seen = Record(context, _ => cancel);

        // Cancelled, the enderman neither targets its attacker nor gets angry.
        await enderman.DamageAsync(attacker, 1);
        Assert.Null(enderman.AttackTarget);
        Assert.Equal(0, enderman.AngerTicks);

        // Not cancelled, a harder hit through the same path sets both.
        cancel = false;
        await enderman.DamageAsync(attacker, 2);
        Assert.Same(attacker, enderman.AttackTarget);
        Assert.True(enderman.AngerTicks > 0);
        Assert.Equal(Events((enderman, TargetReason.HurtBy), (enderman, TargetReason.HurtBy)), seen);
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task CancellingOnePolarBearsAlertLeavesThatBearAlone()
    {
        await using var context = TestServerFactory.CreateServer($"mob-target-bear-{Guid.NewGuid():N}");
        var hurt = (PolarBear)context.World.SpawnEntity(position, EntityType.PolarBear);
        var ally = (PolarBear)context.World.SpawnEntity(position + new VectorD(2, 0, 0), EntityType.PolarBear);
        hurt.IsBaby = false;
        ally.IsBaby = false;
        var attacker = (Mob)context.World.SpawnEntity(position + new VectorD(-2, 0, 0), EntityType.Pig);
        var seen = Record(context, targeting => ReferenceEquals(targeting.Mob, ally));

        await hurt.DamageAsync(attacker, 1);

        // The ally's alert was cancelled, so it stays calm; the hurt bear still turns on its attacker.
        Assert.Null(ally.AttackTarget);
        Assert.Equal(0, ally.AngerTicks);
        Assert.Same(attacker, hurt.AttackTarget);
        Assert.True(hurt.AngerTicks > 0);
        Assert.Equal(Events((ally, TargetReason.AlertedByAlly), (hurt, TargetReason.HurtBy)), seen);
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task CancellingABeeForgettingKeepsItsTarget()
    {
        await using var context = TestServerFactory.CreateServer($"mob-target-bee-{Guid.NewGuid():N}");
        var bee = (Bee)context.World.SpawnEntity(position, EntityType.Bee);
        var prey = (Mob)context.World.SpawnEntity(position + new VectorD(2, 0, 0), EntityType.Pig);
        var cancel = true;
        var seen = Record(context, _ => cancel);

        // Cancelled, the bee whose anger runs out keeps its target.
        bee.AttackTarget = prey;
        bee.AngerTicks = 1;
        await bee.TickAsync();
        Assert.Same(prey, bee.AttackTarget);

        // Not cancelled, the same tick clears it.
        cancel = false;
        bee.AngerTicks = 1;
        await bee.TickAsync();
        Assert.Null(bee.AttackTarget);
        Assert.Equal(Events((bee, TargetReason.Forgotten), (bee, TargetReason.Forgotten)), seen);
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task ADragonKilledDuringItsTargetEventKeepsDying()
    {
        await using var context = TestServerFactory.CreateServer($"mob-target-dragon-{Guid.NewGuid():N}");
        var dragon = Holding((EnderDragon)context.World.SpawnEntity(position, EntityType.EnderDragon), context);
        var player = TestServerFactory.CreateConnectedPlayer(context.Server, context.World, "Slayer", position);
        context.EventDispatcher.RegisterEvent(null, (Func<MobTargetEventArgs, ValueTask>)(async targeting =>
        {
            // A handler that doesn't cancel, but deals the dragon a fatal blow: it starts dying.
            if (ReferenceEquals(targeting.Mob, dragon))
                await dragon.DamageAsync(player, 1000);
        }));

        // A player destroying a crystal provokes the holding dragon, whose strafe would end its dying.
        await dragon.OnCrystalDestroyedAsync(new EndCrystal { Level = context.World, Position = position }, player);

        Assert.Equal(DyingPhase, PhaseOf(dragon));
    }

    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task AGhastWhoseReplacementIsCancelledDropsItsInvalidTarget()
    {
        await using var context = TestServerFactory.CreateServer($"mob-target-ghast-{Guid.NewGuid():N}");
        LoadEmptyChunk(context);
        context.World.LevelData.Difficulty = Difficulty.Normal;
        var air = new VectorD(8, 120, 8);
        var ghast = (Ghast)context.World.SpawnEntity(air, EntityType.Ghast);
        var dead = (Mob)context.World.SpawnEntity(air + new VectorD(4, 0, 0), EntityType.Pig);
        var player = await context.Server.AddServerPlayerAsync(Guid.NewGuid(), "Bystander", context.World);
        await player.SetGamemodeAsync(GameMode.Survival);
        await player.TeleportAsync(air + new VectorD(-4, 0, 0));
        var seen = Record(context, _ => true);

        // The ghast's target dies while a player it could pick instead is in sight; a handler cancels that pick.
        ghast.AttackTarget = dead;
        dead.Health = 0;
        await ghast.TickAsync();

        // The dead target is dropped all the same, so the ghast has nothing left to fire at.
        Assert.Equal(Events((ghast, TargetReason.NearestTarget)), seen);
        Assert.Null(ghast.AttackTarget);
    }

    // An empty, complete plains chunk at the origin, for mobs to see across.
    private static void LoadEmptyChunk(RealServerContext context)
    {
        var chunk = new Chunk(0, 0);
        for (var x = 0; x < 16; x += 4)
        {
            for (var z = 0; z < 16; z += 4)
            {
                for (var y = -64; y < 320; y += 4)
                    chunk.SetBiome(x, y, z, CodecRegistry.Biomes.Plains);
            }
        }

        chunk.SetChunkStatus(ChunkGenStage.full);
        context.World.LoadRegionByChunk(0, 0).SetChunk(chunk);
    }

    private const int HoldingPhase = 0;
    private const int DyingPhase = 9;

    // The dragon reloaded from its save in the holding phase, the one it circles the arena in.
    private static EnderDragon Holding(EnderDragon dragon, RealServerContext context)
    {
        var saved = EntityNbt.Save(dragon)!;
        saved.Set(new NbtTag<int>("DragonPhase", HoldingPhase));
        var holding = (EnderDragon)EntityNbt.Load(saved, context.World)!;
        Assert.Equal(HoldingPhase, PhaseOf(holding));
        return holding;
    }

    private static int PhaseOf(EnderDragon dragon) => EntityNbt.Save(dragon)!.GetInt("DragonPhase");

    private static (IMob Mob, TargetReason Reason)[] Events(params (IMob Mob, TargetReason Reason)[] events) => events;

    // Records every target event's mob and reason, cancelling those the filter picks.
    private static List<(IMob Mob, TargetReason Reason)> Record(
        RealServerContext context,
        Func<MobTargetEventArgs, bool> cancel)
    {
        var seen = new List<(IMob Mob, TargetReason Reason)>();
        context.EventDispatcher.RegisterEvent(null, (Func<MobTargetEventArgs, ValueTask>)(targeting =>
        {
            seen.Add((targeting.Mob, targeting.Reason));
            if (cancel(targeting))
                targeting.Cancel();

            return ValueTask.CompletedTask;
        }));

        return seen;
    }
}
