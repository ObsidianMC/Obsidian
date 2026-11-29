using Obsidian.API;
using Obsidian.API.AI;
using Obsidian.API.Events;
using Obsidian.Entities;
using Obsidian.Tests.Fakes;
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
