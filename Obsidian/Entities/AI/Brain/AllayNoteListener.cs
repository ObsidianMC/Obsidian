using Obsidian.API.AI;
using Obsidian.Nbt;
using Obsidian.WorldData;

namespace Obsidian.Entities.AI.Brain;

/// <summary>The allay's pending note and any note already travelling to it.</summary>
internal sealed class AllayNoteListener
{
    internal const int Range = 16;
    private const float EyeOffset = 0.36F;

    internal readonly record struct Note(VectorD Origin, float Distance, Guid? Source, Guid? ProjectileOwner);

    internal Note? Candidate { get; private set; }

    internal long CandidateTick { get; private set; } = -1;

    internal Note? InFlight { get; private set; }

    internal int RemainingTicks { get; private set; }

    internal bool ReloadVibrationParticle { get; private set; }

    internal static VectorD PositionOf(Allay allay) => allay.Position + new VectorD(0, EyeOffset, 0);

    internal void Offer(MobVibration vibration, long gameTime, float distance)
    {
        if (this.InFlight is not null)
            return;

        // All candidates are note plays, so ties in distance also tie in frequency.
        if (this.Candidate is Note previous && (this.CandidateTick != gameTime || distance >= previous.Distance))
            return;

        this.Candidate = new Note(vibration.Position, distance, vibration.Source?.Uuid, vibration.Owner?.Uuid);
        this.CandidateTick = gameTime;
    }

    internal void Tick(Allay allay, AbstractLevel level)
    {
        if (this.InFlight is null && this.Candidate is Note selected && this.CandidateTick < level.LevelData.GameTime)
        {
            this.InFlight = selected;
            this.RemainingTicks = (int)MathF.Floor(selected.Distance);
            this.Candidate = null;
            this.CandidateTick = -1;
            level.SpawnParticles(new NoteParticle(allay.EntityId, this.RemainingTicks), selected.Origin);
        }

        if (this.InFlight is not Note note)
            return;

        if (this.ReloadVibrationParticle)
            this.ResumeParticle(allay, level, note);

        this.RemainingTicks = Math.Max(0, this.RemainingTicks - 1);
        if (this.RemainingTicks != 0)
            return;

        this.InFlight = null;
        AllayAi.HearNoteBlock(allay, new GlobalPos
        {
            Dimension = level.DimensionName,
            Pos = (Vector)note.Origin.Floor(),
        });
    }

    private void ResumeParticle(Allay allay, AbstractLevel level, Note note)
    {
        var duration = (int)MathF.Floor(note.Distance);
        if (duration <= 0)
            return;

        // Start the restored particle at the fraction of the flight already elapsed, using the current listener position.
        var progress = 1.0 - (double)this.RemainingTicks / duration;
        var at = note.Origin + (PositionOf(allay) - note.Origin) * progress;
        if (!level.Players.Values.Any(player => AbstractLevel.IsInParticleRange(player.Position, at, 32)))
            return;

        level.SpawnParticles(new NoteParticle(allay.EntityId, this.RemainingTicks), at);
        this.ReloadVibrationParticle = false;
    }

    internal NbtCompound Save()
    {
        var selector = new NbtCompound("selector") { new NbtTag<long>("tick", this.CandidateTick) };
        if (this.Candidate is Note candidate)
            selector.Add(SaveNote(candidate));

        var listener = new NbtCompound("listener")
        {
            selector,
            new NbtTag<int>("event_delay", this.RemainingTicks),
        };
        if (this.InFlight is Note active)
            listener.Add(SaveNote(active));

        return listener;
    }

    internal void Load(NbtCompound listener)
    {
        if (!listener.TryGetTag<NbtCompound>("selector", out var selector))
            return;

        this.Candidate = ReadNote(selector);
        this.CandidateTick = selector.TryGetNumber<long>("tick", out var tick) ? tick : -1;

        this.InFlight = ReadNote(listener);
        this.RemainingTicks = listener.TryGetNumber<int>("event_delay", out var delay) ? Math.Max(0, delay) : 0;
        this.ReloadVibrationParticle = true;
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
