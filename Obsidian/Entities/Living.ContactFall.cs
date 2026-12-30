using Obsidian.WorldData;

namespace Obsidian.Entities;

public partial class Living
{
    internal override async ValueTask CauseContactFallAsync(
        double distance, float multiplier = 1, VectorD? impact = null)
    {
        if (this is Mob mob && !mob.ContactFallDamage)
            return;

        // Armor stands ignore the fall damage source in vanilla.
        if (this is ArmorStand)
            return;

        var damage = this.ContactFallDamageAmount(distance, multiplier);
        if (damage <= 0)
            return;

        if (this.Level is AbstractLevel world)
        {
            var at = impact ?? this.Position;
            var category = this is Mob withSound ? withSound.ContactSoundCategory : SoundCategory.Players;
            var sound = damage > 4 ? "big_fall" : "small_fall";
            LevelSounds.Play(world, at, $"minecraft:entity.generic.{sound}", category);
            var below = (Vector)(at - new VectorD(0, 0.2, 0)).Floor();
            var block = world.BlockUpdates.GetBlock(below);
            if (!block.IsAir)
            {
                var sounds = BlockSoundsRegistry.Get(block.GetHashCode());
                LevelSounds.Play(world, at, sounds.Fall.ResourceLocation, category,
                    sounds.Volume * 0.5f, sounds.Pitch * 0.75f);
            }
        }

        await this.DamageCombatAsync(this, (float)damage, CombatDamageKind.Fall);
    }

    internal double ContactFallDamageAmount(double distance, float multiplier)
    {
        var damageMultiplier = this.GetAttributeValueDouble("minecraft:fall_damage_multiplier");
        // 26.3 floors after both multipliers.
        return Math.Floor(this.FallPower(distance) * multiplier * damageMultiplier);
    }

    // How far past its safe distance a fall went: 26.3 adds the tolerance before subtracting the safe distance.
    private double FallPower(double distance)
    {
        var safe = this.GetAttributeValueDouble("minecraft:safe_fall_distance");
        if (this is Mob mob && !this.HasAttribute("minecraft:safe_fall_distance"))
            safe = mob.ContactSafeFallDistance;

        return distance + 1e-6 - safe;
    }

    /// <summary>
    /// Shows the dust of a landing at <paramref name="position"/> on <paramref name="block"/>, more of it the further
    /// <see cref="Entity.ContactFallDistance"/> is past the safe distance, whether or not the fall hurts. Call before
    /// the landing's own move is added to the fall: vanilla's particle count leaves it out.
    /// </summary>
    internal void RaiseLandingDust(VectorD position, IBlock block)
    {
        // Vanilla's fliers, and striders on lava, don't check their falls.
        if (this is Allay or Bat or Bee or Ghast or HappyGhast or Parrot or Phantom or Strider { InLava: true })
            return;

        var power = Math.Floor(this.FallPower(this.ContactFallDistance));
        if (power <= 0 || block.IsAir || this.Level is not AbstractLevel world)
            return;

        // Vanilla's count, with its float 0.2.
        var scale = Math.Min(0.2f + power / 15.0, 2.5);
        world.SpawnParticles(new BlockDust(block), position, (int)(150.0 * scale), speed: 0.15f);
    }

    private sealed class BlockDust(IBlock block) : ParticleData
    {
        public override ParticleType ParticleType => ParticleType.Block;

        public override void Write(INetStreamWriter writer) => writer.WriteVarInt(block.GetHashCode());
    }
}

public partial class Mob
{
    internal SoundCategory ContactSoundCategory => this.MobSoundCategory;

    internal bool ContactFallDamage => this.TakesFallDamage;

    internal float ContactSafeFallDistance => this.SafeFallDistance;

    internal override ValueTask CauseContactFallAsync(
        double distance, float multiplier = 1, VectorD? impact = null)
    {
        if (this is Creeper creeper && distance > 0)
        {
            var increase = (int)(distance * 1.5);
            creeper.FuseTicks = Math.Max(0, Math.Min(creeper.Fuse - 5, creeper.FuseTicks + increase));
        }

        return base.CauseContactFallAsync(distance, multiplier, impact);
    }

    internal override double ContactFallDistance
    {
        get => this.fallDistance;
        set => this.fallDistance = value;
    }
}

public partial class PlayerBase
{
    internal override double ContactFallDistance
    {
        get => this.FallDistance;
        set => this.FallDistance = (float)value;
    }
}
