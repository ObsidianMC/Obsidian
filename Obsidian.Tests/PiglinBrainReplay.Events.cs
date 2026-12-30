#nullable enable

using System.Text.Json.Nodes;
using Obsidian.API;
using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.Tests.Fakes;
using Obsidian.Utilities;
using Obsidian.WorldData;
using Xunit;

namespace Obsidian.Tests;

public sealed partial class PiglinBrainReplay
{
    private sealed partial class ScenarioRun
    {
        private int seenPackets;
        private JsonArray sounds = [];
        private JsonArray soundOrigins = [];
        private JsonArray entityEvents = [];
        private JsonArray doorEvents = [];
        private JsonArray broadcasts = [];

        private void StartEvents()
        {
            this.seenPackets = 0;
            this.sounds = [];
            this.soundOrigins = [];
            this.entityEvents = [];
            this.doorEvents = [];
            this.broadcasts = [];
        }

        private void ObserveDoorEvent(MobVibration vibration)
        {
            if (vibration.Kind is not (MobGameEvent.BlockOpen or MobGameEvent.BlockClose))
                return;

            var listener = (VectorD)this.doorPosition!.Value + 0.5;
            if ((vibration.Position - listener).MagnitudeSquared() > 16 * 16)
                return;

            // Drain the packets delivered before the game event to preserve their order within the actor step.
            this.ObservePackets();
            var id = vibration.Kind.Identifier();
            this.doorEvents.Add(new JsonObject
            {
                ["event"] = id,
                ["source"] = vibration.Source?.EntityId,
                ["position"] = Vector(vibration.Position),
            });

            this.broadcasts.Add($"gameEvent:{id}");
        }

        private void AddEvents(JsonObject row)
        {
            this.ObservePackets();
            row["sounds"] = this.sounds;
            row["soundOrigins"] = this.soundOrigins;
            row["events"] = this.entityEvents;
            row["broadcastOrder"] = this.broadcasts;
            row["soundRandomDraws"] = Draws(this.soundRandom);

            if (this.doorPosition is not null)
                row["doorEvents"] = this.doorEvents;
        }

        private void ObservePackets()
        {
            var packets = Assert.IsType<TestClient>(this.Player.Client).SentPackets;
            for (; this.seenPackets < packets.Count; this.seenPackets++)
            {
                if (this.ItemTrace)
                    this.ObserveItemPacket(packets[this.seenPackets]);

                if (this.HuntTrace)
                    this.ObserveHuntPacket(packets[this.seenPackets]);

                switch (packets[this.seenPackets])
                {
                    case SoundEntityPacket sound:
                        if (!this.IsHeardInVanilla(sound))
                            break;

                        this.sounds.Add(Sound(sound.SoundLocation, sound.Volume, sound.Pitch, sound.Seed));
                        this.soundOrigins.Add(new JsonObject
                        {
                            ["entity"] = sound.EntityId,
                            ["category"] = Category(sound.Category),
                        });

                        this.broadcasts.Add($"sound:{sound.SoundLocation}");
                        break;
                    case SoundPacket sound:
                        var at = sound.SoundPosition;
                        if (!this.IsInHearingRange(new VectorD(at.X / 8.0, at.Y / 8.0, at.Z / 8.0), sound.Volume))
                            break;

                        this.sounds.Add(Sound(sound.SoundLocation, sound.Volume, sound.Pitch, sound.Seed));
                        this.soundOrigins.Add(new JsonObject
                        {
                            ["position"] = new JsonArray(at.X / 8.0, at.Y / 8.0, at.Z / 8.0),
                            ["category"] = Category(sound.Category),
                        });

                        this.broadcasts.Add($"sound:{sound.SoundLocation}");
                        break;
                    case EntityEventPacket sent:
                        if (this.TakeUnseen(sent.EntityId, $"event {(int)sent.Event}"))
                            break;

                        this.entityEvents.Add(new JsonArray(sent.EntityId, (int)sent.Event));
                        this.broadcasts.Add($"event:{(int)sent.Event}");
                        break;
                }
            }
        }

        private static string Category(SoundCategory category) => category switch
        {
            SoundCategory.Blocks => "block",
            SoundCategory.Players => "player",
            SoundCategory.Records => "record",
            _ => category.ToString().ToLowerInvariant(),
        };
    }
}
