using Obsidian.API.AI;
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
