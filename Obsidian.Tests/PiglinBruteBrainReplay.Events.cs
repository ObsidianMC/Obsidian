#nullable enable

using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Obsidian.API;
using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.Tests.Fakes;
using Obsidian.WorldData;
using Xunit;

namespace Obsidian.Tests;

public sealed partial class PiglinBruteBrainReplay
{
    private sealed partial class ScenarioRun
    {
        private int seenPackets;
        private Dictionary<int, VectorD> heardFrom = [];
        private VectorD listenerPosition;
        private JsonArray sounds = [];
        private JsonArray soundOrigins = [];
        private JsonArray entityEvents = [];
        private JsonArray doorEvents = [];
        private JsonArray broadcastOrder = [];

        private void StartEvents()
        {
            this.seenPackets = 0;
            this.sounds = [];
            this.soundOrigins = [];
            this.entityEvents = [];
            this.doorEvents = [];
            this.broadcastOrder = [];
            this.RecordSoundPositions();
        }

        private void RecordSoundPositions()
        {
            this.heardFrom = this.order.ToDictionary(mob => mob.EntityId, mob => mob.Position);
            this.listenerPosition = this.Player.Position;
        }

        private void ObserveDoorEvent(MobVibration vibration)
        {
            if (vibration.Kind is not (MobGameEvent.BlockOpen or MobGameEvent.BlockClose))
                return;

            // Vanilla registers the door listener at the first door, with a radius of 16 blocks.
            var listener = (VectorD)this.doorPositions[0] + 0.5;
            if ((vibration.Position - listener).MagnitudeSquared() > 16 * 16)
                return;

            // Read the packets sent before this dispatch before appending the game event to the same sequence.
            this.ObservePackets();
            var id = vibration.Kind.Identifier();
            this.doorEvents.Add(new JsonObject
            {
                ["event"] = id,
                ["source"] = vibration.Source?.EntityId,
                ["position"] = Vector(vibration.Position)
            });
            this.broadcastOrder.Add($"gameEvent:{id}");
        }

        private void AddEvents(JsonObject row)
        {
            this.ObservePackets();
            row["sounds"] = this.sounds;
            row["soundOrigins"] = this.soundOrigins;
            row["events"] = this.entityEvents;
            row["broadcastOrder"] = this.broadcastOrder;
            if (this.doorPositions.Count > 0)
            {
                row["doors"] = this.ObserveDoors();
                row["doorEvents"] = this.doorEvents;
            }
        }

        // The capture records packets received by the primary player, even when that player is a spectator.
        private void ObservePackets()
        {
            var packets = Assert.IsType<TestClient>(this.Player.Client).SentPackets;
            for (; this.seenPackets < packets.Count; this.seenPackets++)
            {
                switch (packets[this.seenPackets])
                {
                    case SoundEntityPacket sound when !IsHeard(sound, this.heardFrom, this.listenerPosition):
                        this.Report.SoundsOutOfRange++;
                        break;
                    case SoundEntityPacket sound:
                        this.sounds.Add(Sound(sound.SoundLocation, sound.Volume, sound.Pitch, sound.Seed));
                        this.soundOrigins.Add(new JsonObject
                        {
                            ["entity"] = sound.EntityId,
                            ["category"] = Category(sound.Category)
                        });
                        this.broadcastOrder.Add($"sound:{sound.SoundLocation}");
                        break;
                    case SoundPacket sound:
                        // The packet holds eighths of a block.
                        var at = sound.SoundPosition;
                        this.sounds.Add(Sound(sound.SoundLocation, sound.Volume, sound.Pitch, sound.Seed));
                        this.soundOrigins.Add(new JsonObject
                        {
                            ["position"] = new JsonArray(at.X / 8.0, at.Y / 8.0, at.Z / 8.0),
                            ["category"] = Category(sound.Category)
                        });
                        this.broadcastOrder.Add($"sound:{sound.SoundLocation}");
                        break;
                    case EntityEventPacket sent:
                        this.entityEvents.Add(new JsonArray(sent.EntityId, (int)sent.Event));
                        this.broadcastOrder.Add($"event:{(int)sent.Event}");
                        break;
                }
            }
        }

        // Vanilla's SoundSource names, which are singular where Obsidian's enum isn't. The packet holds the number.
        private static string Category(SoundCategory category) => category switch
        {
            SoundCategory.Blocks => "block",
            SoundCategory.Players => "player",
            SoundCategory.Records => "record",
            _ => category.ToString().ToLowerInvariant()
        };
    }
}
