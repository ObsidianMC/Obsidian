using Obsidian.Nbt;
using Obsidian.WorldData;
using System.Threading;

namespace Obsidian.Entities;

/// <summary>
/// What a warden hears: the best vibration offered in a tick, which the next tick sends on its way, and the one on its
/// way, which the warden takes no others during.
/// </summary>
/// <remarks>
/// The level offers events as they happen, from whichever thread they happen on, while the warden ticks on its own. So
/// changes happen under one lock, which nothing is called out from.
/// </remarks>
internal sealed class WardenVibrations(Warden warden)
{
    /// <summary>How far the warden hears, in blocks, measured between the event's block and the listener's.</summary>
    internal const int Range = 16;

    // The eye height of a standing warden. Vanilla takes it once, so the listener stays there in every pose. It's
    // computed in floats because clients and saved distances get the rounded value.
    private const float HeightAboveFeet = 2.9F * 0.85F;

    // How far from a vibration's particle players are sent it.
    private const double ParticleRange = 32;

    /// <summary>
    /// A vibration as it was when offered. <paramref name="Source"/> and <paramref name="Owner"/>, the owner of a
    /// projectile that's the source, are only known until the warden is saved; the ids are kept.
    /// </summary>
    internal sealed record Vibration(
        string EventId,
        int Frequency,
        VectorD Origin,
        float Distance,
        Guid? SourceId,
        Guid? OwnerId,
        IEntity? Source = null,
        IEntity? Owner = null);

    private readonly Lock stateLock = new();

    /// <summary>The vibration that leaves for the warden at its first tick after <see cref="CandidateTime"/>.</summary>
    internal Vibration? Candidate { get; private set; }

    /// <summary>The game time <see cref="Candidate"/> was offered at, or -1 without one.</summary>
    internal long CandidateTime { get; private set; } = -1;

    /// <summary>The vibration on its way to the warden.</summary>
    internal Vibration? InFlight { get; private set; }

    /// <summary>The ticks <see cref="InFlight"/> still has to travel.</summary>
    internal int TravelTicks { get; private set; }

    /// <summary>
    /// Whether the particle of the next vibration in flight is sent again. Loading sets it, even with none in flight,
    /// and it stays set until a player is sent the particle.
    /// </summary>
    internal bool ResendsParticle { get; private set; }

    /// <summary>Where the warden hears from.</summary>
    internal VectorD Position => warden.Position + new VectorD(0, HeightAboveFeet, 0);

    /// <summary>
    /// Offers an event that the warden can hear. With one in flight it's ignored. Otherwise it replaces the candidate of
    /// the same game time when it's nearer, or as near with a higher frequency. A candidate from another time stays.
    /// </summary>
    internal void Offer(MobVibration vibration, long gameTime)
    {
        var offered = new Vibration(
            vibration.Kind.Identifier(),
            AbstractLevel.GameEventFrequency(vibration.Kind),
            vibration.Position,
            (float)(this.Position - vibration.Position).Magnitude,
            vibration.Source?.Uuid,
            vibration.Owner?.Uuid,
            vibration.Source,
            vibration.Owner);

        lock (this.stateLock)
        {
            if (this.InFlight is not null)
                return;

            if (this.Candidate is Vibration current
                && (this.CandidateTime != gameTime || !IsBetter(offered, current)))
            {
                return;
            }

            this.Candidate = offered;
            this.CandidateTime = gameTime;
        }
    }

    /// <summary>
    /// Sends the candidate on its way if it's from before this tick, then moves the vibration in flight a tick on, the
    /// tick it leaves included, and hands it to the warden once it arrives. It stays in flight while the warden reacts,
    /// so the warden doesn't hear what its own reaction causes.
    /// </summary>
    internal async ValueTask TickAsync(AbstractLevel level)
    {
        if (this.TryLaunch(level.LevelData.GameTime) is Vibration launched)
            level.SpawnParticles(this.ParticleFor(this.TravelTicks), launched.Origin);

        if (this.InFlight is not Vibration arriving)
            return;

        var resent = this.ResendsParticle && this.TryResendParticle(level, arriving);
        lock (this.stateLock)
        {
            if (resent)
                this.ResendsParticle = false;

            this.TravelTicks = Math.Max(0, this.TravelTicks - 1);
            if (this.TravelTicks > 0)
                return;
        }

        try
        {
            var origin = (Vector)arriving.Origin.Floor();
            await warden.ReceiveVibrationAsync(origin, SourceOf(arriving, level), OwnerOf(arriving, level));
        }
        finally
        {
            lock (this.stateLock)
                this.InFlight = null;
        }
    }

    /// <summary>Gets vanilla's <c>listener</c> compound.</summary>
    internal NbtCompound Save()
    {
        Vibration? candidate;
        long candidateTime;
        Vibration? inFlight;
        int travelTicks;
        lock (this.stateLock)
        {
            candidate = this.Candidate;
            candidateTime = this.CandidateTime;
            inFlight = this.InFlight;
            travelTicks = this.TravelTicks;
        }

        var selector = new NbtCompound("selector") { new NbtTag<long>("tick", candidateTime) };
        if (candidate is not null)
            selector.Add(SaveVibration(candidate));

        var listener = new NbtCompound("listener")
        {
            selector,
            new NbtTag<int>("event_delay", travelTicks),
        };
        if (inFlight is not null)
            listener.Add(SaveVibration(inFlight));

        return listener;
    }

    /// <summary>
    /// Loads a save's <c>listener</c> compound. One without a readable selector or with a negative delay is ignored
    /// whole, as vanilla does.
    /// </summary>
    internal void Load(NbtCompound listener)
    {
        if (!listener.TryGetTag<NbtCompound>("selector", out var selector)
            || !selector.TryGetNumber<long>("tick", out var candidateTime))
        {
            return;
        }

        var travelTicks = listener.TryGetNumber<int>("event_delay", out var delay) ? delay : 0;
        if (travelTicks < 0)
            return;

        var candidate = ReadVibration(selector);
        var inFlight = ReadVibration(listener);
        lock (this.stateLock)
        {
            this.Candidate = candidate;
            this.CandidateTime = candidate is null ? -1 : candidateTime;
            this.InFlight = inFlight;
            this.TravelTicks = travelTicks;
            this.ResendsParticle = true;
        }
    }

    private static bool IsBetter(Vibration offered, Vibration current) =>
        offered.Distance < current.Distance
        || offered.Distance == current.Distance && offered.Frequency > current.Frequency;

    private Vibration? TryLaunch(long gameTime)
    {
        lock (this.stateLock)
        {
            if (this.InFlight is not null || this.Candidate is not Vibration candidate || this.CandidateTime >= gameTime)
                return null;

            this.InFlight = candidate;
            this.TravelTicks = (int)MathF.Floor(candidate.Distance);
            this.Candidate = null;
            this.CandidateTime = -1;
            return candidate;
        }
    }

    // Sends the particle again from where it would be by now, for the ticks it has left. Returns whether a player is
    // near enough to be sent it. A vibration that never had ticks to travel has no such place, and isn't sent again.
    private bool TryResendParticle(AbstractLevel level, Vibration vibration)
    {
        var fullTicks = (int)MathF.Floor(vibration.Distance);
        if (fullTicks == 0)
            return false;

        var travelled = 1.0 - (double)this.TravelTicks / fullTicks;
        var position = vibration.Origin + (this.Position - vibration.Origin) * travelled;
        var isSeen = level.Players.Values
            .Any(player => AbstractLevel.IsInParticleRange(player.Position, position, ParticleRange));
        if (isSeen)
            level.SpawnParticles(this.ParticleFor(this.TravelTicks), position);

        return isSeen;
    }

    private VibrationParticle ParticleFor(int ticks) => new(warden, HeightAboveFeet, ticks);

    // A source that has left the level since, such as a projectile that hit, still counts. Only one from a save has to
    // be in the level.
    private static IEntity? SourceOf(Vibration vibration, AbstractLevel level) =>
        vibration.Source ?? FindIn(level, vibration.SourceId);

    // The projectile's owner may be in another dimension, but not gone. One from a save has to be in the level.
    private static IEntity? OwnerOf(Vibration vibration, AbstractLevel level)
    {
        if (vibration.Owner is { Level: AbstractLevel home } owner && ReferenceEquals(home.FindEntity(owner.Uuid), owner))
            return owner;

        return FindIn(level, vibration.OwnerId);
    }

    private static IEntity? FindIn(AbstractLevel level, Guid? id) => id is Guid uuid ? level.FindEntity(uuid) : null;

    private static NbtCompound SaveVibration(Vibration vibration)
    {
        var tag = new NbtCompound("event")
        {
            new NbtTag<string>("game_event", vibration.EventId),
            new NbtTag<float>("distance", vibration.Distance),
            EntityNbt.DoubleList("pos", vibration.Origin),
        };
        if (vibration.SourceId is Guid source)
            tag.Add(new NbtArray<int>("source", EntityNbt.UuidToInts(source)));

        if (vibration.OwnerId is Guid owner)
            tag.Add(new NbtArray<int>("projectile_owner", EntityNbt.UuidToInts(owner)));

        return tag;
    }

    private static Vibration? ReadVibration(NbtCompound container)
    {
        if (!container.TryGetTag<NbtCompound>("event", out var tag)
            || !tag.TryGetTagValue<string>("game_event", out var id)
            || string.IsNullOrEmpty(id)
            || !tag.TryGetNumber<float>("distance", out var distance)
            || !float.IsFinite(distance)
            || distance < 0
            || !EntityNbt.TryReadVector(tag, "pos", out var origin))
        {
            return null;
        }

        return new Vibration(
            id,
            MobGameEvents.FrequencyOf(id),
            origin,
            distance,
            ReadUuid(tag, "source"),
            ReadUuid(tag, "projectile_owner"));
    }

    private static Guid? ReadUuid(NbtCompound tag, string name) =>
        tag.TryGetTag<NbtArray<int>>(name, out var uuid) && uuid.Count == 4
            ? EntityNbt.UuidFromInts(uuid.GetArray())
            : null;
}