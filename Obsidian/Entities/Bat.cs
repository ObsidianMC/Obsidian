namespace Obsidian.Entities;

[MinecraftEntity("minecraft:bat")]
public sealed partial class Bat : Ambient
{
    // Vanilla's Bat.getAmbientSound: a hanging bat stays quiet three times in four, a draw from its random.
    protected internal override string? AmbientSound => IsHanging && Random.Next(4) != 0 ? null : base.AmbientSound;

    private VectorD? flightTarget;
    public Bat() => Type = EntityType.Bat;
    public bool IsHanging { get; internal set; } = true;
    protected override bool UsesAi => true;
    protected override bool TakesFallDamage => false;
    protected override string? SoundName => "bat";
    protected override int GetExperienceReward() => 0;
    protected override VectorD Travel() => AI.VolumeMovement.Travel(this, true);
    protected override ValueTask TickMobAsync()
    {
        if (MobBitMask.HasFlag(MobBitmask.NoAi))
            return default;
        var ceiling = new Vector((int)Math.Floor(Position.X), (int)Math.Floor(Position.Y + Dimension.Height), (int)Math.Floor(Position.Z));
        var supported = Terrain.GetBlock(ceiling) is { } block && AI.BlockCollisionShapes.Get(block).Count > 0;
        if (IsHanging)
        {
            Motion = VectorD.Zero;
            if (!supported || Level.GetPlayersInRange(Position, 4).Any(player => player.GameMode != GameMode.Spectator))
            {
                IsHanging = false;
                SynchronizeMetadata();
                PlayMobSound("takeoff");
            }
        }
        else
        {
            if (flightTarget is not VectorD target || (target - Position).MagnitudeSquared() < 4 ||
                Random.Next(30) == 0 || !Terrain.IsFree(Dimension.CreateBBFromPosition(target)))
            {
                flightTarget = Position + new VectorD(Random.Next(7) - Random.Next(7), Random.Next(-2, 4), Random.Next(7) - Random.Next(7));
            }

            var delta = flightTarget.Value - Position;
            Motion += (new VectorD(Math.Sign(delta.X) * 0.5f, Math.Sign(delta.Y) * 0.7f, Math.Sign(delta.Z) * 0.5f) - Motion) * 0.1f;
            Yaw = (float)(Math.Atan2(-Motion.X, Motion.Z) * 180 / Math.PI);
            if (supported && Random.Next(100) == 0)
            {
                IsHanging = true;
                Motion = VectorD.Zero;
                SynchronizeMetadata();
            }
        }
        return default;
    }
    protected override ValueTask OnHurtAsync(IEntity source)
    {
        IsHanging = false;
        SynchronizeMetadata();
        return default;
    }
    public override void Write(INetStreamWriter writer)
    {
        base.Write(writer);
        writer.WriteEntityMetadataType(16, EntityMetadataType.Byte);
        writer.WriteByte(IsHanging ? (byte)1 : (byte)0);
    }
    protected override void WriteAdditionalSave(Obsidian.Nbt.Interfaces.INbtWriter writer) => writer.WriteByte("BatFlags", IsHanging ? (byte)1 : (byte)0);
    protected override void ReadAdditionalSave(Obsidian.Nbt.NbtCompound tag) => IsHanging = tag.TryGetNumber<byte>("BatFlags", out var flags) && (flags & 1) != 0;
}
