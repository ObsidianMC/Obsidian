using System;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Obsidian.API;
using Obsidian.Entities;
using Obsidian.Entities.AI;
using Obsidian.Entities.Factories;
using Obsidian.Registries;
using Obsidian.API.Registries;
using Obsidian.Tests.Fakes;
using Obsidian.Tests.Utilities;
using Obsidian.WorldData;
using Xunit;

namespace Obsidian.Tests;

/// <summary>
/// Plugins' damage-type tag files, which a panic goal built from a tag reads the mob's last hit against.
/// </summary>
/// <remarks>Tags are shared by every test, so these run with the other tests that change them.</remarks>
[Collection(nameof(PluginTagFiles))]
public sealed class PluginTagsDamageTypes
{
    private const string Tag = "tagtests:frightening";

    [Fact(DisplayName = "A plugin's damage-type tag decides which hits a tagged panic goal flees")]
    public async Task PanicFollowsAPluginDamageTypeTag()
    {
        await using var context = TestServerFactory.CreateServer($"damage-tag-{Guid.NewGuid():N}");
        var chunk = new Chunk(0, 0);
        chunk.SetChunkStatus(ChunkGenStage.full);
        context.World.LoadRegionByChunk(0, 0).SetChunk(chunk);
        for (var x = 0; x < 16; x++)
        {
            for (var z = 0; z < 16; z++)
            {
                chunk.SetBlock(x, 63, z, BlocksRegistry.GrassBlock);
            }
        }

        var cow = Assert.IsType<Cow>(EntitySpawner.CreateMob(context.World, EntityType.Cow));
        cow.Position = new VectorD(8.5, 64, 8.5);
        cow.InitializeAi(false);
        cow.EntityId = Server.GetNextEntityId();
        Assert.True(context.World.TryAddEntity(cow));
        await cow.DamageCombatAsync(cow, 1, CombatDamageKind.Freezing);
        var builder = new AiBuilder(cow);

        try
        {
            // The plugin's file, found by its path and parsed as a data pack tag file.
            var (_, registry, identifier) = Assert.Single(
                PluginTags.FindFiles(["data/tagtests/tags/damage_type/frightening.json"]));
            var file = PluginTags.Parse(registry, identifier, "tests", """{ "values": ["minecraft:freeze"] }"""u8);
            PluginTags.Apply([file], NullLogger.Instance);

            var freeze = CodecRegistry.DamageType.All["minecraft:freeze"].Id;
            Assert.True(TagsRegistry.Contains(PluginTags.DamageType, Tag, freeze));
            // A seed whose third sample is a stable grass top, so the goal finds somewhere to run.
            Assert.IsType<MobRandom>(cow.Random).SetSeed(54321);
            var tagged = Assert.IsType<PanicGoal>(builder.Vanilla.Panic(1.25f, Tag));
            Assert.Equal(Tag, tagged.DamageTag);
            Assert.True(tagged.CanStart());

            // A tag the hit isn't in doesn't panic the mob.
            var other = Assert.IsType<PanicGoal>(builder.Vanilla.Panic(1.25f, "minecraft:is_player_attack"));
            Assert.False(other.CanStart());
        }
        finally
        {
            PluginTags.Apply([], NullLogger.Instance);
        }

        // Without the plugin's file the tag is gone, and a goal built from it panics for nothing.
        Assert.False(TagsRegistry.TryGet(PluginTags.DamageType, Tag, out _));
        Assert.False(Assert.IsType<PanicGoal>(builder.Vanilla.Panic(1.25f, Tag)).CanStart());
        Assert.Throws<ArgumentException>(() => builder.Vanilla.Panic(1.25f, " "));
        context.World.RemoveEntity(cow, transferring: false);
    }
}
