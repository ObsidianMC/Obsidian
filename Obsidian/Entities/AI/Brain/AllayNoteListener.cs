using Obsidian.API.AI;
using Obsidian.Nbt;
using Obsidian.WorldData;
using System.Threading;

namespace Obsidian.Entities.AI.Brain;

/// <summary>
/// The allay's pending note and any note already travelling to it. Notes are offered from whichever thread plays them
/// while the allay ticks on its own, so changes to this state happen under one lock, which nothing is called out from.
/// </summary>
internal sealed class AllayNoteListener
{
    internal const int Range = 16;
    private const float EyeOffset = 0.36F;

    private readonly Lock stateLock = new();

    // Counts loads and finished note ticks, so a tick can tell that one came in between its two locked steps.
    private int revision;

    internal readonly record struct Note(VectorD Origin, float Distance, Guid? Source, Guid? ProjectileOwner);

    internal Note? Candidate { get; private set; }

    internal long CandidateTick { get; private set; } = -1;

    internal Note? InFlight { get; private set; }

    internal int RemainingTicks { get; private set; }

    /// <summary>
    /// Whether the next note in flight has its particle sent again. Like vanilla's, loading sets it even with no note
    /// in flight, and it stays set until a particle is sent.
    /// </summary>
    internal bool ReloadVibrationParticle { get; private set; }

    internal static VectorD PositionOf(Allay allay) => allay.Position + new VectorD(0, EyeOffset, 0);

    internal void Offer(MobVibration vibration, long gameTime, float distance)
    {
        var offered = new Note(vibration.Position, distance, vibration.Source?.Uuid, vibration.Owner?.Uuid);
        lock (this.stateLock)
        {
            if (this.InFlight is not null)
                return;

            // All candidates are note plays, so ties in distance also tie in frequency.
            if (this.Candidate is Note previous && (this.CandidateTick != gameTime || distance >= previous.Distance))
                return;

            this.Candidate = offered;
            this.CandidateTick = gameTime;
        }
    }

    internal void Tick(Allay allay, AbstractLevel level)
    {
        var gameTime = level.LevelData.GameTime;
        var launched = false;
        Note note;
        int remaining;
        bool resuming;
        int revisionSeen;
        lock (this.stateLock)
        {
            if (this.InFlight is null && this.Candidate is Note selected && this.CandidateTick < gameTime)
            {
                this.InFlight = selected;
                this.RemainingTicks = (int)MathF.Floor(selected.Distance);
                this.Candidate = null;
                this.CandidateTick = -1;
                launched = true;
            }

            if (this.InFlight is not Note current)
                return;

            note = current;
            remaining = this.RemainingTicks;
            resuming = this.ReloadVibrationParticle;
            revisionSeen = this.revision;
        }

        if (launched)
            level.SpawnParticles(new NoteParticle(allay.EntityId, remaining), note.Origin);

        var resumed = resuming && ResumeParticle(allay, level, note, remaining);

        // Offers leave a note in flight alone. A load in between replaces it, and what it loaded keeps its own count.
        // Another tick in between has counted this one down already.
        lock (this.stateLock)
        {
            if (this.revision != revisionSeen)
                return;

            this.revision++;

            if (resumed)
                this.ReloadVibrationParticle = false;

            this.RemainingTicks = Math.Max(0, remaining - 1);
            if (this.RemainingTicks != 0)
                return;

            this.InFlight = null;
        }

        AllayAi.HearNoteBlock(allay, new GlobalPos
        {
            Dimension = level.DimensionName,
            Pos = (Vector)note.Origin.Floor(),
        });
    }

    /// <summary>Sends the particle of a note already in flight to the players near it.</summary>
    /// <returns>Whether any player was near enough to be sent it.</returns>
    private static bool ResumeParticle(Allay allay, AbstractLevel level, Note note, int remaining)
    {
        var duration = (int)MathF.Floor(note.Distance);
        if (duration <= 0)
            return false;

        // Start the restored particle at the fraction of the flight already elapsed, using the current listener
        // position.
        var progress = 1.0 - (double)remaining / duration;
        var at = note.Origin + (PositionOf(allay) - note.Origin) * progress;
        if (!level.Players.Values.Any(player => AbstractLevel.IsInParticleRange(player.Position, at, 32)))
            return false;

        level.SpawnParticles(new NoteParticle(allay.EntityId, remaining), at);
        return true;
    }

    internal NbtCompound Save()
    {
        Note? pending;
        long pendingTick;
        Note? inFlight;
        int remaining;
        lock (this.stateLock)
        {
            pending = this.Candidate;
            pendingTick = this.CandidateTick;
            inFlight = this.InFlight;
            remaining = this.RemainingTicks;
        }

        var selector = new NbtCompound("selector") { new NbtTag<long>("tick", pendingTick) };
        if (pending is Note candidate)
            selector.Add(SaveNote(candidate));

        var listener = new NbtCompound("listener")
        {
            selector,
            new NbtTag<int>("event_delay", remaining),
        };
        if (inFlight is Note active)
            listener.Add(SaveNote(active));

        return listener;
    }

    internal void Load(NbtCompound listener)
    {
        if (!listener.TryGetTag<NbtCompound>("selector", out var selector))
            return;

        var pending = ReadNote(selector);
        var pendingTick = selector.TryGetNumber<long>("tick", out var tick) ? tick : -1;
        var inFlight = ReadNote(listener);
        var remaining = listener.TryGetNumber<int>("event_delay", out var delay) ? Math.Max(0, delay) : 0;

        lock (this.stateLock)
        {
            this.Candidate = pending;
            this.CandidateTick = pendingTick;
            this.InFlight = inFlight;
            this.RemainingTicks = remaining;
            this.ReloadVibrationParticle = true;
            this.revision++;
        }
    }

    private static NbtCompound SaveNote(Note note)
    {
        var tag = new NbtCompound("event")
        {
            new NbtTag<string>("game_event", MobGameEvent.NoteBlockPlay.Identifier()),
            new NbtTag<float>("distance", note.Distance),
            EntityNbt.DoubleList("pos", note.Origin),
        };
        if (note.Source is Guid source)
            tag.Add(new NbtArray<int>("source", EntityNbt.UuidToInts(source)));

        if (note.ProjectileOwner is Guid owner)
            tag.Add(new NbtArray<int>("projectile_owner", EntityNbt.UuidToInts(owner)));

        return tag;
    }

    private static Note? ReadNote(NbtCompound container)
    {
        if (!container.TryGetTag<NbtCompound>("event", out var note)
            || !note.TryGetTagValue<string>("game_event", out var id)
            || id != MobGameEvent.NoteBlockPlay.Identifier()
            || !note.TryGetNumber<float>("distance", out var distance)
            || !float.IsFinite(distance)
            || distance < 0
            || !EntityNbt.TryReadVector(note, "pos", out var origin))
        {
            return null;
        }

        return new Note(origin, distance, ReadUuid(note, "source"), ReadUuid(note, "projectile_owner"));
    }

    private static Guid? ReadUuid(NbtCompound tag, string name) =>
        tag.TryGetTag<NbtArray<int>>(name, out var uuid) && uuid.Count == 4
            ? EntityNbt.UuidFromInts(uuid.GetArray())
            : null;

    private sealed class NoteParticle(int target, int ticks) : ParticleData
    {
        public override ParticleType ParticleType => ParticleType.Vibration;

        public override void Write(INetStreamWriter writer)
        {
            writer.WriteVarInt(1); // minecraft:entity in the position source registry.
            writer.WriteVarInt(target);
            writer.WriteSingle(EyeOffset);
            writer.WriteVarInt(ticks);
        }
    }
}
