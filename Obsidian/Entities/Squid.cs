using Obsidian.Entities.AI;
using Obsidian.Net.Packets.Play.Clientbound;

namespace Obsidian.Entities;

[MinecraftEntity("minecraft:squid")]
public partial class Squid : AgeableMob
{
    private VectorD swimming;
    private int changeDirection;
    // Vanilla's water creatures path through water at no cost.
    public Squid()
    {
        Type = EntityType.Squid;
        SetPathfindingMalus(AI.PathType.WATER, 0);
    }
    protected override bool UsesAi => true;
    protected override bool TakesFallDamage => false;
    protected override string? SoundName => "squid";
    protected virtual ParticleType InkParticleType => ParticleType.SquidInk;
    protected override int GetExperienceReward() => Random.Next(1, 4);
    protected override async ValueTask TickMobAsync()
    {
        await base.TickMobAsync();
        if (MobBitMask.HasFlag(MobBitmask.NoAi))
            return;
        if (--changeDirection <= 0 || MovementFlags.HasFlag(MovementFlags.HorizontalCollision))
        {
            changeDirection = Random.Next(20, 70);
            var angle = Random.NextSingle() * MathF.Tau;
            swimming = new VectorD(MathF.Cos(angle) * 0.2f, Random.NextSingle() * 0.2f - 0.1f, MathF.Sin(angle) * 0.2f);
        }
        if (InWater)
        {
            if (Terrain.GetBlock((Vector)(Position + swimming * 4).Floor())?.RegistryId != BlockIds.Water)
                swimming = new VectorD(swimming.X, -0.1f, swimming.Z);
            Motion = swimming;
            if (AiTick % 5 == 0)
            {
                PacketBroadcaster.QueuePacketToLevelInRange(Level, Position, new SetEntityMotionPacket
                { EntityId = EntityId, Velocity = new Velocity(Motion.X, Motion.Y, Motion.Z) });
            }

            Yaw = (float)(Math.Atan2(-Motion.X, Motion.Z) * 180 / Math.PI);
            Pitch = (float)(-Math.Atan2(Motion.Y, Math.Sqrt(Motion.X * Motion.X + Motion.Z * Motion.Z)) * 180 / Math.PI);
        }
    }
    protected override VectorD Travel()
    {
        const double gravity = 0.08;
        var position = EntityMovement.Displace(this, Terrain, Motion, gravity);
        if (InWater)
        {
            Motion *= 0.8f;
            return position;
        }

        // The squid's animation step applies its fixed gravity outside water, including in lava.
        var motionY = Motion.Y;
        if (ActivePotionEffects.TryGetValue((int)PotionEffect.Levitation - 1, out var levitation))
            motionY = 0.05 * (levitation.EffectData.Amplifier + 1);
        else if (!NoGravity)
            motionY -= gravity;

        Motion = new VectorD(0, motionY * 0.98f, 0);
        return position;
    }
    protected override async ValueTask TickAirSupplyAsync()
    {
        if (InWater)
        {
            Air = 300;
        }
        else if (--Air <= -20)
        {
            Air = 0;
            await DamageEnvironmentAsync(2);
        }
    }
    protected override ValueTask OnHurtAsync(IEntity source)
    {
        if (InWater && !ReferenceEquals(source, this))
        {
            var direction = Position - source.Position;
            if (direction.Magnitude > 0.001f)
                swimming = direction / direction.Magnitude * 0.3f;
            changeDirection = 100;
            PlayMobSound("squirt");
            PacketBroadcaster.QueuePacketToLevelInRange(Level, Position, new LevelParticlesPacket
            { Position = Position, ParticleCount = 30, Offset = new VectorF(0.3f), Data = new InkParticle(InkParticleType) });
        }
        return default;
    }
    protected override ValueTask OnDeathAsync(IEntity source)
    {
        if (!IsBaby) DropItem(ItemsRegistry.InkSac, Random.Next(1, 4));
        return default;
    }
    private sealed class InkParticle(ParticleType type) : ParticleData
    {
        public override ParticleType ParticleType => type;
    }
}
