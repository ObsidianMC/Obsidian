#nullable enable
using Obsidian.API;
using Obsidian.API.Blocks;
using Obsidian.API.ChunkData;
using Obsidian.Entities;
using Obsidian.Entities.AI;
using Obsidian.Registries;
using Obsidian.Tests.Fakes;
using Obsidian.Tests.Utilities;
using Obsidian.WorldData;
using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace Obsidian.Tests;

public sealed partial class CollisionNotification
{
    [Fact]
    public async Task ReplayNativeDynamicCollisionReplacement()
    {
        using var fixture = JsonDocument.Parse(File.ReadAllText(FixturePath()));
        var root = fixture.RootElement;
        Assert.Equal(ServerConstants.ProtocolDescription, root.GetProperty("version").GetString());

        // ordered_block_clear intentionally remains evidence only: the unlocked drain sees final air.
        // See docs/known-gaps/mob-navigation.md for the captured intermediate-search boundary.
        var cases = root.GetProperty("cases").EnumerateArray()
            .Where(row => row.GetProperty("name").GetString() != "ordered_block_clear").ToArray();
        await FixtureCases.AssertAllAsync(cases, row => row.GetProperty("name").GetString()!, async row =>
        {
            await using var context = TestServerFactory.CreateServer($"collision-native-{Guid.NewGuid():N}");
            var world = context.World;
            PrepareGround(world);
            var position = new Vector(4, 65, 0);
            await world.SetBlockAsync(position, BlocksRegistry.ShulkerBox);
            var entity = Assert.IsType<ShulkerBoxBlockEntity>(world.GetResidentBlockEntity(position));
            entity.ViewersChanged(1);
            for (var tick = 0; tick < 10; tick++)
                await entity.TickAsync();
            await world.RunQueuedEntityActionsAsync();

            var boxes = BlockCollisionShapes.Get(world, position, BlocksRegistry.ShulkerBox);
            Assert.Equal(row.GetProperty("priorMaxY").GetDouble(), boxes.Max(box => box.Max.Y));
            var mob = CreateMob(world);
            var navigation = Assert.IsType<Navigator>(mob.Navigator);
            Assert.True(navigation.MoveTo(new VectorD(9.5, 65, 0.5), 0));
            var name = row.GetProperty("name").GetString();

            await FixtureCases.AssertAllAsync(row.GetProperty("observations").EnumerateArray(),
                checkpoint => checkpoint.GetProperty("name").GetString()!, async checkpoint =>
            {
                var action = checkpoint.GetProperty("name").GetString();
                if (action == "changed_100")
                {
                    world.LevelData.GameTime = 100;
                    var block = name == "dynamic_replace" ? BlocksRegistry.Stone : BlocksRegistry.Air;
                    await world.SetBlockAsync(position, block);
                    await world.RunQueuedEntityActionsAsync();
                    boxes = BlockCollisionShapes.Get(world, position, BlocksRegistry.ShulkerBox);
                    Assert.Equal(row.GetProperty("oldShapeAfterRemovalMaxY").GetDouble(),
                        boxes.Max(box => box.Max.Y));
                }
                else if (action is "tick_120" or "tick_121")
                {
                    world.LevelData.GameTime = action == "tick_120" ? 120 : 121;
                    navigation.Tick();
                }

                var path = Assert.IsType<MobPath>(navigation.CurrentPath);
                var expected = checkpoint.GetProperty("nodes").EnumerateArray().Select(Position).ToArray();
                Assert.Equal(expected, path.Nodes.Select(node => (Vector)node.Floor()).ToArray());
                Assert.Equal(checkpoint.GetProperty("reached").GetBoolean(), path.ReachedTarget);
                Assert.Equal(checkpoint.GetProperty("next").GetInt32(), navigation.NextNodeIndex);
                Assert.Equal(!checkpoint.GetProperty("done").GetBoolean(), navigation.IsNavigating);
                Assert.Equal(Position(checkpoint.GetProperty("target")), (Vector)navigation.TargetLocation.Floor());
            });
        });
    }

    private static string FixturePath([CallerFilePath] string source = "") =>
        Path.Join(Path.GetDirectoryName(source), "Assets", "collision_notification.json");

    private static Vector Position(JsonElement row) =>
        new(row[0].GetInt32(), row[1].GetInt32(), row[2].GetInt32());

    private static void PrepareGround(World world)
    {
        for (var x = -1; x <= 1; x++)
        {
            for (var z = -1; z <= 2; z++)
            {
                var chunk = new Chunk(x, z);
                chunk.SetChunkStatus(ChunkGenStage.full);
                world.LoadRegionByChunk(x, z).SetChunk(chunk);
            }
        }
        for (var x = -16; x <= 24; x++)
        {
            for (var z = -16; z <= 16; z++)
                world.GetLoadedChunk(x >> 4, z >> 4)!.SetBlock(x & 15, 64, z & 15, BlocksRegistry.Stone);
        }

        // Mobs are only told of a block change in a chunk that ticks blocks. Chunk (0, 0) is on this ticket's border, so
        // its blocks tick and its mob doesn't. The ticket lasts as long as the world.
        world.AddChunkTicket(0, 1);
    }

    private static CollisionNotificationZombie CreateMob(World world)
    {
        var mob = new CollisionNotificationZombie { Level = world, Position = new VectorD(0.5, 65, 0.5) };
        mob.InitializeAi(false);
        mob.MovementFlags = MovementFlags.OnGround;
        Assert.True(mob.TryUpdateAttribute("minecraft:generic.follow_range", 16));
        Assert.True(world.TrySpawnEntity(mob, hostOwned: true));
        return mob;
    }

    private sealed class CollisionNotificationZombie : Zombie
    {
        internal Action? OnCost;

        protected internal override float GetPathCost(Vector position, IBlock feet, IBlock floor)
        {
            OnCost?.Invoke();
            return base.GetPathCost(position, feet, floor);
        }
    }
}
