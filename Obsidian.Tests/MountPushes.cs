#nullable enable

using System;
using System.Reflection;
using System.Threading.Tasks;
using Obsidian.API;
using Obsidian.API.ChunkData;
using Obsidian.Entities;
using Obsidian.Entities.Factories;
using Obsidian.Tests.Fakes;
using Obsidian.WorldData;
using Xunit;

namespace Obsidian.Tests;

/// <summary>
/// Vanilla's push step (<c>LivingEntity.pushEntities</c>) for a horse no one rides, which is pushable: who it pushes
/// apart from, by <c>EntitySelector.pushableBy</c> and <c>LivingEntity.push</c>.
/// </summary>
public sealed class MountPushes
{
    private static readonly MethodInfo PushEntities =
        typeof(Mob).GetMethod("PushEntities", BindingFlags.Instance | BindingFlags.NonPublic)!;

    // A sleeping player ignores the push, though an older horse sorts ahead of it among what the horse touches.
    [Fact(Timeout = TestServerFactory.TestTimeout)]
    public async Task SleepingPlayerIsNotPushedApart()
    {
        await using var context = TestServerFactory.CreateServer($"mount-pushes-{Guid.NewGuid():N}");
        var world = Prepare(context.World);
        var older = Spawn(world, 10, new VectorD(0.5, 61, 1.1));
        var horse = Spawn(world, 11, new VectorD(0.5, 61, 0.5));
        var player = TestServerFactory.CreateConnectedPlayer(
            context.Server, world, "sleeper", new VectorD(1.1, 61, 0.5));
        player.EntityId = 20;
        player.GameMode = GameMode.Survival;
        player.Health = 20;
        Assert.True(context.Server.AddPlayer(player));
        Assert.True(world.TryAddPlayer(player));
        player.Sleeping = true;

        PushEntities.Invoke(horse, null);

        // The older horse, along z, pushes it apart; the sleeping player, along x, doesn't.
        Assert.Equal(0, horse.Motion.X);
        Assert.True(horse.Motion.Z < 0, $"horse motion {horse.Motion}");
        Assert.True(older.Motion.Z > 0, $"older horse motion {older.Motion}");
    }

    // Teammates on a team whose collision rule is never don't push each other apart; without the team they do.
    [Theory(Timeout = TestServerFactory.TestTimeout)]
    [InlineData(null, true)]
    [InlineData(CollisionRule.Always, true)]
    [InlineData(CollisionRule.Never, false)]
    [InlineData(CollisionRule.PushOwnTeam, false)]
    [InlineData(CollisionRule.PushOtherTeams, true)]
    public async Task TeamCollisionRuleDecidesThePush(CollisionRule? rule, bool pushed)
    {
        await using var context = TestServerFactory.CreateServer($"mount-pushes-{Guid.NewGuid():N}");
        var world = Prepare(context.World);
        var other = Spawn(world, 10, new VectorD(0.5, 61, 1.1));
        var horse = Spawn(world, 11, new VectorD(0.5, 61, 0.5));
        if (rule is CollisionRule collisionRule)
        {
            context.Server.ScoreboardManager.DefaultScoreboard.CreateTeam(
                "herd", ChatMessage.Simple("Herd"), NameTagVisibility.Always, collisionRule, TeamColor.White,
                ScoreHolderArgument.NameOf(horse), ScoreHolderArgument.NameOf(other));
        }

        PushEntities.Invoke(horse, null);

        Assert.Equal(pushed, horse.Motion.Z < 0);
        Assert.Equal(pushed, other.Motion.Z > 0);
    }

    private static World Prepare(World world)
    {
        var chunk = new Chunk(0, 0);
        chunk.SetChunkStatus(ChunkGenStage.full);
        world.LoadRegionByChunk(0, 0).SetChunk(chunk);
        return world;
    }

    private static Horse Spawn(World world, int id, VectorD position)
    {
        var horse = Assert.IsType<Horse>(EntitySpawner.CreateMob(world, EntityType.Horse));
        horse.EntityId = id;
        horse.Position = position;
        Assert.True(world.TrySpawnEntity(horse));
        horse.Motion = VectorD.Zero;
        return horse;
    }
}
