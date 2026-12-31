#nullable enable

using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Obsidian.API;
using Obsidian.Entities;
using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.Utilities;
using Obsidian.WorldData;
using Xunit;

namespace Obsidian.Tests;

public sealed partial class HoglinBrainReplay
{
    private sealed partial class ScenarioRun
    {
        private Dictionary<int, VectorD> heardFrom = [];
        private VectorD listener;
        private int seenPackets;
        private JsonArray sounds = [];
        private JsonArray origins = [];
        private JsonArray events = [];
        private JsonArray broadcast = [];

        private void StartEvents()
        {
            this.Client.ClearPackets();
            this.seenPackets = 0;
            this.sounds = [];
            this.origins = [];
            this.events = [];
            this.broadcast = [];
        }

        // The positioned sound comparison uses the start of each scripted action or mob step.
        private void RecordSoundPositions()
        {
            this.heardFrom = this.order.ToDictionary(mob => mob.EntityId, mob => mob.Position);
            this.listener = this.player.Position;
        }

        // Use the phase-start position in eighths of a block. A source absent from the tick list keeps its entity ID.
        private static JsonObject MobSoundOrigin(SoundEntityPacket sound, Dictionary<int, VectorD> heardFrom)
        {
            var row = new JsonObject { ["category"] = sound.Category.ToString().ToLowerInvariant() };
            if (heardFrom.TryGetValue(sound.EntityId, out var from))
            {
                var at = new SoundPosition(from.X, from.Y, from.Z);
                row["position"] = new JsonArray(at.X / 8.0, at.Y / 8.0, at.Z / 8.0);
            }
            else
            {
                row["entity"] = sound.EntityId;
            }

            return row;
        }

        // The sounds and entity events the player received this tick, less the sounds the sound range exclusion names.
        private void ObservePackets()
        {
            var packets = this.Client.SentPackets;
            for (; this.seenPackets < packets.Count; this.seenPackets++)
            {
                switch (packets[this.seenPackets])
                {
                    case SoundEntityPacket sound when !IsHeard(sound, this.heardFrom, this.listener):
                        this.Report.SoundsOutOfRange++;
                        break;
                    case SoundEntityPacket sound:
                        this.sounds.Add(Sound(sound.SoundLocation, sound.Volume, sound.Pitch, sound.Seed));
                        this.origins.Add(MobSoundOrigin(sound, this.heardFrom));
                        this.broadcast.Add($"sound:{sound.SoundLocation}");
                        break;
                    case SoundPacket sound when IsUnheardZombification(sound, this.listener):
                        this.Report.SoundsOutOfRange++;
                        break;
                    case SoundPacket sound:
                        var at = sound.SoundPosition;
                        this.sounds.Add(Sound(sound.SoundLocation, sound.Volume, sound.Pitch, sound.Seed));
                        this.origins.Add(new JsonObject
                        {
                            // The packet holds eighths of a block.
                            ["position"] = new JsonArray(at.X / 8.0, at.Y / 8.0, at.Z / 8.0),
                            ["category"] = sound.Category.ToString().ToLowerInvariant()
                        });

                        this.broadcast.Add($"sound:{sound.SoundLocation}");
                        break;
                    case EntityEventPacket sent:
                        this.events.Add(new JsonArray(sent.EntityId, (int)sent.Event));
                        this.broadcast.Add($"event:{(int)sent.Event}");
                        break;
                }
            }
        }

        // The sound of zombifying is sent by position. The sound range exclusion covers it as it does a mob's others.
        private static bool IsUnheardZombification(SoundPacket sound, VectorD listener)
        {
            if (!sound.SoundLocation.EndsWith(".converted_to_zombified", System.StringComparison.Ordinal))
                return false;

            var at = sound.SoundPosition;
            var from = new VectorD(at.X / 8.0, at.Y / 8.0, at.Z / 8.0);
            var range = sound.Volume > 1 ? 16.0 * sound.Volume : 16.0;
            return (listener - from).MagnitudeSquared() >= range * range;
        }

        private void CheckNewMobSpawn(Mob mob)
        {
            Assert.True(mob.EntityId > 0);
            Assert.NotEqual(System.Guid.Empty, mob.Uuid);
            Assert.NotEqual(this.player.EntityId, mob.EntityId);
            Assert.NotEqual(this.player.Uuid, mob.Uuid);
            Assert.DoesNotContain(this.order,
                previous => previous.EntityId == mob.EntityId || previous.Uuid == mob.Uuid);
            Assert.Same(mob, this.world.FindEntity(mob.Uuid));
            var (chunkX, chunkZ) = mob.Position.ToChunkCoord();
            var region = Assert.IsType<Region>(this.world.GetRegionForChunk(chunkX, chunkZ));
            Assert.Same(mob, region.Entities[mob.EntityId]);

            var packets = this.Client.SentPackets;
            var bundles = packets.OfType<BundledPacket>().SelectMany(bundle => bundle.Packets);
            var spawns = packets.Concat(bundles).OfType<AddEntityPacket>();
            var spawn = Assert.Single(spawns, sent => sent.EntityId == mob.EntityId || sent.Uuid == mob.Uuid);
            Assert.Equal(mob.EntityId, spawn.EntityId);
            Assert.Equal(mob.Uuid, spawn.Uuid);
            Assert.Equal(mob.TypeId, spawn.Type);
            Assert.Equal(mob.Position, spawn.Position);
        }

        private void AddEvents(JsonObject row)
        {
            row["sounds"] = this.sounds;
            row["soundOrigins"] = this.origins;
            row["events"] = this.events;
            row["broadcastOrder"] = this.broadcast;
        }
    }
}
