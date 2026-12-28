#nullable enable

using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Obsidian.API;
using Obsidian.Net.Packets.Play.Clientbound;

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

        private void RecordSoundPositions()
        {
            this.heardFrom = this.order.ToDictionary(mob => mob.EntityId, mob => mob.Position);
            this.listener = this.player.Position;
        }

        // The sound packet exclusion: a mob's sound as one at the spot it began the action or mob step at, in the eighths of a block
        // a positioned sound's packet holds. A sound of an entity that isn't in the tick list keeps its ID, which no
        // capture holds.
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

        private void AddEvents(JsonObject row)
        {
            row["sounds"] = this.sounds;
            row["soundOrigins"] = this.origins;
            row["events"] = this.events;
            row["broadcastOrder"] = this.broadcast;
        }
    }
}
