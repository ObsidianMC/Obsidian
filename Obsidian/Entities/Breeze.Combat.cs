using Obsidian.API.World.Generator.RandomSources;
using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.WorldData;

namespace Obsidian.Entities;

public sealed partial class Breeze
{
    /// <summary>
    /// Turns back a projectile that reached the breeze, which then neither hits nor hurts it: it leaves at half its
    /// speed, facing about the other way, and stays its owner's. The projectile the breeze turned last passes without
    /// being turned again. Wind charges aren't turned back: they hit.
    /// </summary>
    /// <param name="projectile">The projectile, already moved to where it reached the breeze.</param>
    /// <param name="projectileRandom">The projectile's own random, which vanilla draws the turn from.</param>
    internal void TurnBack(Entity projectile, IRandomSource projectileRandom)
    {
        if (ReferenceEquals(projectile.LastDeflectedBy, this))
            return;

        this.PlaySoundEvenSilent("minecraft:entity.breeze.deflect");
        projectile.Motion *= -0.5;
        projectile.Yaw += 170 + projectileRandom.NextFloat() * 20;
        projectile.LastDeflectedBy = this;
    }

    private protected override bool ShowsFullHitsOnly => true;

    /// <summary>
    /// Plays a sound that follows the breeze, even a silent one: vanilla's charge and deflect sounds go through the
    /// level, which doesn't ask whether the breeze is silent. The breeze's other sounds do
    /// (<see cref="Mob.PlaySound"/>).
    /// </summary>
    internal void PlaySoundEvenSilent(string sound)
    {
        if (this.Level is not AbstractLevel level)
            return;

        var packet = new SoundEntityPacket
        {
            EntityId = this.EntityId,
            SoundLocation = sound,
            Category = this.MobSoundCategory,
            Volume = 1,
            Pitch = 1,
            Seed = level.NextSoundSeed()
        };

        // Heard within 16 blocks in 3D, as the breeze's other sounds are.
        var position = this.Position;
        var tooFar = level.GetPlayersInRange(position, level.Configuration.EntityBroadcastRangePercentage)
            .Where(player => (player.Position - position).MagnitudeSquared() >= 16 * 16)
            .Select(player => player.EntityId)
            .ToArray();
        level.PacketBroadcaster.QueuePacketToLevelInRange(level, position, packet, tooFar);
    }
}
