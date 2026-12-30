using Obsidian.WorldData;

namespace Obsidian.Entities;

public partial class Mob
{
    private int ambientSoundTime;

    /// <summary>Counts up each tick towards the next ambient sound, from minus the interval after one.</summary>
    internal int AmbientSoundTime
    {
        get => ambientSoundTime;
        set => ambientSoundTime = value;
    }

    protected virtual string? SoundName => null;
    protected virtual SoundCategory MobSoundCategory => SoundCategory.Neutral;

    /// <summary>Vanilla's <c>getSoundSource</c>: the category of the sounds the mob makes.</summary>
    internal SoundCategory SoundSource => MobSoundCategory;

    /// <summary>
    /// Vanilla's <c>getAmbientSoundInterval</c>: how long the mob waits, at least, after an ambient sound before it
    /// may make another.
    /// </summary>
    protected internal virtual int AmbientSoundInterval => this switch
    {
        Ocelot => 900,
        Turtle => 200,
        Guardian => 160,
        Animal or Squid or Dolphin or Fish or Tadpole or IronGolem or SnowGolem or CopperGolem or Shulker => 120,
        _ => 80
    };

    /// <summary>
    /// Vanilla's <c>getSoundVolume</c>: the volume of the mob's voice, its ambient, hurt and death sounds.
    /// </summary>
    protected internal virtual float SoundVolume => this switch
    {
        Bat => 0.1f,
        Cow or Squid or Wolf or Bee or Allay => 0.4f,
        CubeMob cube => 0.4f * cube.Size,
        Ghast or EnderDragon => 5,
        Warden => 4,
        _ => 1
    };
    protected internal float EffectiveDifficulty
    {
        get
        {
            var (x, z) = Position.ToChunkCoord();
            var inhabited = Level is Obsidian.WorldData.AbstractLevel level && level.GetLoadedChunk(x, z) is Obsidian.WorldData.Chunk chunk
                ? chunk.InhabitedTime : 0;
            ReadOnlySpan<float> moon = [1, 0.75f, 0.5f, 0.25f, 0, 0.25f, 0.5f, 0.75f];
            var phase = (int)((Level.LevelData.Time / 24000 % 8 + 8) % 8);
            return CalculateDifficulty(Level.LevelData.Difficulty, Level.LevelData.GameTime, inhabited, moon[phase]);
        }
    }
    protected float SpecialDifficulty => Math.Clamp((EffectiveDifficulty - 2) / 2, 0, 1);

    internal static float CalculateDifficulty(Difficulty difficulty, long time, long inhabitedTime, float moonBrightness)
    {
        if (difficulty == Difficulty.Peaceful)
            return 0;
        var elapsed = Math.Clamp((time - 72000) / 1440000f, 0, 1) * 0.25f;
        var local = Math.Clamp(inhabitedTime / 3600000f, 0, 1) * (difficulty == Difficulty.Hard ? 1 : 0.75f) +
            Math.Clamp(moonBrightness * 0.25f, 0, elapsed);
        if (difficulty == Difficulty.Easy)
            local *= 0.5f;
        return (int)difficulty * (0.75f + elapsed + local);
    }
    private double fallDistance;
    private int jumpDelay;

    internal bool TryJump()
    {
        if (jumpDelay > 0)
            return false;
        jumpDelay = 10;
        return true;
    }

    // Vanilla's Mob.baseTick: a living mob makes its ambient sound at a chance that grows each tick it doesn't.
    private void TickAmbientSound()
    {
        if (!Alive || Random.Next(1000) >= ambientSoundTime++)
            return;

        ambientSoundTime = -AmbientSoundInterval;
        PlayMobSound("ambient");
    }

    /// <summary>
    /// Vanilla's <c>getAmbientSound</c>: the sound the mob makes now and then, or null for a mob that makes none now,
    /// as a bee never does. Read once each time the mob would make it; a mob whose choice draws from its random (the
    /// bat's) draws here.
    /// </summary>
    protected internal virtual string? AmbientSound =>
        SoundName is null ? null : $"minecraft:entity.{SoundName}.ambient";

    // Vanilla's Mob.playAmbientSound through LivingEntity.makeSound: no sound, no draws; otherwise the voice pitch is
    // drawn even for a silent mob, which then plays nothing.
    private void PlayAmbientSound()
    {
        if (AmbientSound is not string sound)
            return;

        var pitch = VoicePitch;
        if (!Silent)
            QueueSound(sound, SoundVolume, pitch);
    }

    // Whether BurnInLavaAsync's hit is being applied: lava's damage, though the move took the mob out of the lava.
    private protected bool lavaHit;

    // Vanilla's lava burns what is inside it once the tick's move is made (LivingEntity.aiStep's
    // applyEffectsFromBlocks), so the mob's AI doesn't know of the hit until its next tick. A mob that was in lava
    // before the move burns too, though the move took it out. Lava it only passes through on the way doesn't count.
    private async ValueTask BurnInLavaAsync(bool movedFromLava)
    {
        if (IsFireImmune || (!movedFromLava && !InLava))
            return;

        Ignite(15);
        var hit = new HitResult();
        this.lavaHit = true;
        try
        {
            await DamageCombatAsync(this, 4, CombatDamageKind.FireContact, result: hit);
        }
        finally
        {
            this.lavaHit = false;
        }

        // Vanilla's Entity.lavaHurt draws the pitch only for a mob that isn't silent.
        if (hit.Accepted && !Silent)
            QueueSound("minecraft:entity.generic.burn", 0.4F, 2 + Random.NextSingle() * 0.4F);
    }

    private async ValueTask TickEnvironmentAsync()
    {
        if (jumpDelay > 0)
            jumpDelay--;
        await TickAirSupplyAsync();
        if (WaterSensitive && (InWater || Terrain.IsRainingAt((Vector)Position.Floor())))
            await DamageEnvironmentAsync(1);

        var minimumY = Level is Obsidian.WorldData.AbstractLevel level ? level.MinY : -64;
        if (Position.Y < minimumY - 64)
            await DamageCombatAsync(this, 4, CombatDamageKind.Void);
        if (InWater || InLava || HasPotionEffect((int)PotionEffect.Levitation - 1))
        {
            fallDistance = 0;
        }

        var feet = Terrain.GetBlock((Vector)Position.Floor());
        if (feet?.RegistryId is BlockIds.Fire or BlockIds.SoulFire && !IsFireImmune)
        {
            Ignite(8);
            await DamageCombatAsync(this, 1, CombatDamageKind.FireContact);
        }

        await TickBlockHazardsAsync(feet);
    }

    protected virtual async ValueTask TickAirSupplyAsync()
    {
        if (Terrain.IsInFluid(EyePosition, water: true)
            && !TagsRegistry.EntityType.CanBreatheUnderWater.Entries.Contains(TypeId)
            && !HasPotionEffect((int)PotionEffect.WaterBreathing - 1)
            && !HasPotionEffect((int)PotionEffect.BreathOfTheNautilus - 1))
        {
            Air--;
            if (Air == -20)
            {
                Air = 0;
                await DamageEnvironmentAsync(2);
            }
        }
        else
        {
            Air = (short)Math.Min(300, Air + 4);
        }
    }

    /// <summary>Vanilla's <c>getVoicePitch</c>: drawn from the mob's random, higher for a baby.</summary>
    protected internal virtual float VoicePitch =>
        (Random.NextSingle() - Random.NextSingle()) * 0.2f + (this is IAgeable { IsBaby: true } ? 1.5f : 1);

    /// <summary>
    /// The kind of sound a hurt mob plays, vanilla's <c>getHurtSound</c>: <c>hurt</c> unless a species picks another.
    /// </summary>
    private protected virtual string HurtSoundKind => "hurt";

    /// <summary>The sound a hurt mob plays: its own of <see cref="HurtSoundKind"/> unless a species has another's.</summary>
    private protected virtual string HurtSound => $"minecraft:entity.{SoundName}.{HurtSoundKind}";

    protected internal virtual void PlayMobSound(string kind)
    {
        // Vanilla's Mob.playHurtSound puts the ambient sound off for its interval, even for a silent mob.
        if (kind == "hurt")
            ambientSoundTime = -AmbientSoundInterval;
        if (kind == "ambient")
        {
            PlayAmbientSound();
            return;
        }

        if (Silent || SoundName == null)
            return;
        var baby = this is IAgeable { IsBaby: true };
        // Only a hurt sound reads the hit: the others are played far more often.
        var blockDamage = kind == "hurt"
            && IncomingDamageKind is CombatDamageKind.Fall or CombatDamageKind.HotFloor
                or CombatDamageKind.SweetBerryBush or CombatDamageKind.Cactus or CombatDamageKind.Campfire;
        if (blockDamage && Level is AbstractLevel world)
        {
            var pitch = (Random.NextSingle() - Random.NextSingle()) * 0.2f + (baby ? 1.5f : 1);
            LevelSounds.Play(
                world,
                Position,
                HurtSound,
                MobSoundCategory,
                SoundVolume,
                pitch);
            return;
        }

        var name = this is Wolf && kind == "shake" ? "wolf" : SoundName;
        var small = this is Slime { Size: 1 } && (this is not MagmaCube || kind != "jump") ? "_small" : "";
        // Vanilla's makeSound and playHurtSound play the voice at the mob's own volume; its other sounds at full.
        var voice = kind is "hurt" or "death";
        var voicePitch = VoicePitch;
        var sound = kind == "hurt" ? HurtSound : $"minecraft:entity.{name}.{kind}";
        QueueSound($"{sound}{small}", voice ? SoundVolume : 1, voicePitch);
    }

    /// <summary>
    /// Vanilla's <c>Entity.playSound(sound, volume, pitch)</c>: a sound from the mob at a set volume and pitch, unless
    /// it is silent.
    /// </summary>
    protected internal void PlaySound(string location, float volume = 1, float pitch = 1)
    {
        if (!Silent)
            QueueSound(location, volume, pitch);
    }

    /// <summary>
    /// Plays a sound at where the mob is now, at full volume, unless it is silent. Unlike <see cref="PlaySound"/>'s it
    /// doesn't follow the mob, and players whose client doesn't have the mob hear it too.
    /// </summary>
    private protected void PlaySoundInPlace(string location)
    {
        if (Silent || Level is not AbstractLevel level)
            return;

        // Read once: the mob may move meanwhile, and the players in range are those near where the sound plays.
        var position = Position;
        var packet = new Obsidian.Net.Packets.Play.Clientbound.SoundPacket
        {
            SoundLocation = location,
            SoundPosition = new SoundPosition(position.X, position.Y, position.Z),
            Category = MobSoundCategory,
            Volume = 1,
            Pitch = 1,
            Seed = level.NextSoundSeed()
        };

        QueueSoundInRange(level, packet, volume: 1, position);
    }

    private void QueueSound(string location, float volume, float pitch)
    {
        // Vanilla's Level.playSound seeds the packet from the level's sound seed generator, not the mob's random.
        // A sound nobody is near enough to hear takes its seed all the same.
        if (Level is not AbstractLevel level)
            return;

        var packet = new Obsidian.Net.Packets.Play.Clientbound.SoundEntityPacket
        {
            EntityId = EntityId,
            SoundLocation = location,
            Category = MobSoundCategory,
            Volume = volume,
            Pitch = pitch,
            Seed = level.NextSoundSeed()
        };

        QueueSoundInRange(level, packet, volume, Position);
    }

    // Vanilla's SoundEvent.getRange, measured in 3D: 16 blocks, and further for a sound louder than 1. The players past
    // it are left out of the level's own broadcast, which still drops whoever leaves the level before it's sent.
    private void QueueSoundInRange(AbstractLevel level, IClientboundPacket packet, float volume, VectorD position)
    {
        // Vanilla's range is a float, and its square a double.
        double range = 16 * Math.Max(volume, 1);
        var tooFar = level.GetPlayersInRange(position, level.Configuration.EntityBroadcastRangePercentage)
            .Where(player => (player.Position - position).MagnitudeSquared() >= range * range)
            .Select(player => player.EntityId)
            .Append(EntityId)
            .ToArray();
        PacketBroadcaster.QueuePacketToLevelInRange(level, position, packet, tooFar);
    }
}
