using Obsidian.API.World.Generator.RandomSources;
using Obsidian.Net.Packets.Play.Clientbound;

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

        this.PlaySound("minecraft:entity.breeze.deflect");
        projectile.Motion *= -0.5;
        projectile.Yaw += 170 + projectileRandom.NextFloat() * 20;
        projectile.LastDeflectedBy = this;
    }

    private protected override bool ShowsFullHitsOnly => true;

    /// <summary>
    /// Vanilla's <c>hurtServer</c> tells clients what hurt an entity just before the hit's sound, and neither for a hit
    /// the hurt cooldown cut short.
    /// </summary>
    protected internal override void PlayMobSound(string kind)
    {
        if (kind == "hurt" && this.RecentDamageSource is { } source)
        {
            this.PacketBroadcaster.QueuePacketToLevelInRange(this.Level, this.Position, new DamageEventPacket(
                this.EntityId,
                source.Type,
                source.Attacker?.EntityId,
                source.DirectEntity?.EntityId,
                sourcePosition: null));
        }

        base.PlayMobSound(kind);
    }
}
