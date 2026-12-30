using Obsidian.API.World.Generator.RandomSources;
using Obsidian.Entities.AI;
using Obsidian.Nbt;
using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.WorldData;
using Obsidian.WorldData.Portals;
using JavaMath = Obsidian.Entities.AI.JavaMath;

namespace Obsidian.Entities;

/// <summary>
/// A wind charge: a breeze's, or as <see cref="EntityType.WindCharge"/> a player's or an ominous spawner's, which
/// differ only in how they burst. It flies straight at one speed until it hits something.
/// </summary>
internal sealed class BreezeWindCharge : Entity
{
    private const float BreezeShotSpeed = 0.7f;

    // How far below the charge's position its box starts.
    private const float BoxDrop = 0.15f;

    // A charge this far above the level's top block bursts by itself.
    private const int BurstHeight = 30;

    private IEntity? owner;
    private Guid ownerUuid;
    private int age;

    // The charge's own random, which one not made by a shooter asks the level for as it first draws.
    private IRandomSource? random;

    // Whether it touched water when it last checked, which decides its splash.
    private bool touchingWater;

    internal static BreezeWindCharge FromOminous(OminousItemSpawner spawner, VectorD motion) => new(spawner.Level)
    {
        EntityId = Server.GetNextEntityId(),
        Type = EntityType.WindCharge,
        Position = spawner.Position,
        Motion = motion,
        owner = spawner,
        ownerUuid = spawner.Uuid
    };

    [System.Diagnostics.CodeAnalysis.SetsRequiredMembers]
    internal BreezeWindCharge(ILevel level)
    {
        Level = level;
        Type = EntityType.BreezeWindCharge;
        NoGravity = true;
        Dimension = new EntityDimension { Width = 0.3125f, Height = 0.3125f };
    }

    [System.Diagnostics.CodeAnalysis.SetsRequiredMembers]
    internal BreezeWindCharge(Breeze breeze, VectorD position, VectorD direction)
        : this(breeze, position, direction, BreezeShotSpeed)
    {
    }

    /// <summary>
    /// A charge shot by <paramref name="shooter"/>: a breeze's own kind, or a player's from anyone else. It isn't in
    /// the level yet.
    /// </summary>
    /// <param name="shooter">Who shoots it, and owns it.</param>
    /// <param name="position">Where it starts.</param>
    /// <param name="direction">The way it goes, of any length.</param>
    /// <param name="speed">How far it goes in a tick.</param>
    /// <param name="uncertainty">How far off the direction it may go, as vanilla counts it.</param>
    [System.Diagnostics.CodeAnalysis.SetsRequiredMembers]
    internal BreezeWindCharge(
        Entity shooter,
        VectorD position,
        VectorD direction,
        float speed,
        float uncertainty = 0) : this(shooter.Level)
    {
        owner = shooter;
        ownerUuid = shooter.Uuid;
        EntityId = Server.GetNextEntityId();
        Position = position;

        // The level is told the kind of charge it makes a random for.
        if (shooter is not Breeze)
            Type = EntityType.WindCharge;

        random = Level is AbstractLevel level
            ? level.CreateEntityRandom(this)
            : new LegacyRandomSource(System.Random.Shared.NextInt64());
        Shoot(random, direction, speed, uncertainty);
        BoundingBox = CurrentBox;
    }

    /// <summary>
    /// Who shot the charge. One that left its level, such as a breeze whose chunk unloaded or a player who
    /// disconnected, can come back as another entity, so it's looked up again by its UUID each time it's asked for.
    /// </summary>
    internal IEntity? Owner
    {
        get
        {
            if (owner is { Level: AbstractLevel home } && !ReferenceEquals(home.FindEntity(owner.Uuid), owner))
                owner = null;

            if (owner is null && ownerUuid != Guid.Empty)
                owner = (Level as AbstractLevel)?.FindEntity(ownerUuid);

            return owner;
        }
    }

    internal int TicksExisted => age;

    internal override BoundingBox CurrentBox =>
        Dimension.CreateBBFromPosition(Position - new VectorD(0, BoxDrop, 0));

    public override void SpawnEntity(Velocity? velocity = null, int additionalData = 0) =>
        base.SpawnEntity(velocity ?? new Velocity(Motion.X, Motion.Y, Motion.Z), Owner?.EntityId ?? 0);

    public override async ValueTask TickAsync()
    {
        if (Level is not AbstractLevel level)
            return;

        // Vanilla discards a charge that flew into a chunk that isn't loaded, without a burst. One in a loaded chunk
        // that doesn't tick waits there.
        if (!IsLoaded(level, Position))
        {
            await RemoveAsync();
            return;
        }

        if (!level.IsMobTicking(Position))
            return;

        age++;
        if (Position.Y < level.MinY - 64)
        {
            await RemoveAsync();
            return;
        }

        var terrain = new MobTerrain(level);
        var top = level.MinY + level.Height - 1;
        if (Math.Floor(Position.Y) > top + BurstHeight)
        {
            await BurstAsync(terrain, Position);
            await RemoveAsync();
            return;
        }

        var blockHit = FindBlockHit(terrain);
        var end = blockHit?.Location ?? Position + Motion;
        var (target, next) = FindEntityHit(level, end);
        TurnTowardMotion();
        if (!level.TryMoveEntity(this, Position, next))
        {
            // There is no region to move to where nothing is loaded, so it goes now and not on its next tick.
            if (!IsLoaded(level, next))
                await RemoveAsync();

            return;
        }

        Position = next;
        BoundingBox = CurrentBox;
        this.EmitShotOnce(Owner);
        CheckLeftOwner(Owner);
        UpdateWaterContact(level, terrain);

        if (target is not null)
        {
            await HitEntityAsync(level, terrain, target);
            return;
        }

        if (blockHit is { } blockCollision)
        {
            // A quarter of a block out from the face it hit.
            var burst = blockCollision.Location + (VectorD)blockCollision.Face.ToVector() * 0.25;
            if (await ProjectileBlockHits.HitAsync(level, this, Owner, blockCollision, () => BurstAsync(terrain, burst)))
                await RemoveAsync();

            return;
        }

        PacketBroadcaster.QueuePacketToLevelInRange(Level, Position, new TeleportEntityPacket
        {
            EntityId = EntityId,
            Position = Position,
            Delta = Motion,
            Yaw = Yaw,
            Pitch = Pitch,
            OnGround = false
        });
    }

    private static bool IsLoaded(AbstractLevel level, VectorD position)
    {
        var (x, z) = Region.ChunkOf(position);
        return level.GetLoadedChunk(x, z) is not null;
    }

    // A charge that comes into water splashes, but not on its first tick. The water doesn't slow it.
    private void UpdateWaterContact(AbstractLevel level, MobTerrain terrain)
    {
        var inWater = terrain.FluidHeight(CurrentBox, water: true) is not null;
        if (inWater && !touchingWater && age > 1)
            Splash(level);

        touchingWater = inWater;
    }

    // Vanilla's Entity.doWaterSplashEffect, with its draws from the charge's random: two floats for the pitch, and then
    // three doubles a bubble and two a drop, which clients draw themselves.
    private void Splash(AbstractLevel level)
    {
        random ??= level.CreateEntityRandom(this);
        var sideways = Motion.X * Motion.X * 0.2f + Motion.Z * Motion.Z * 0.2f;
        var speed = (float)Math.Sqrt(sideways + Motion.Y * Motion.Y);
        var volume = Math.Min(1, speed * 0.2f);
        var pitch = 1 + (random.NextFloat() - random.NextFloat()) * 0.4f;
        if (!Silent)
            ProjectileBlockHits.PlaySound(level, Position, "minecraft:entity.generic.splash", volume, pitch);

        var particles = (int)Math.Ceiling(1 + Dimension.Width * 20);
        for (var draw = 0; draw < particles * 5; draw++)
        {
            random.NextDouble();
        }

        level.EmitGameEvent(MobGameEvent.Splash, Position, this);
    }

    // The block the charge's move runs into, or the world border where it comes first.
    private ProjectileBlockHit? FindBlockHit(MobTerrain terrain)
    {
        var hit = ProjectileBlockHits.Find(terrain, Position, Motion);
        var end = hit?.Location ?? Position + Motion;

        const int limit = LevelPortals.WorldBorderLimit;
        var border = Level.LevelData;
        var half = border.BorderSize / 2;
        var minX = Math.Clamp(border.BorderCenterX - half, -limit, limit);
        var maxX = Math.Clamp(border.BorderCenterX + half, -limit, limit);
        var minZ = Math.Clamp(border.BorderCenterZ - half, -limit, limit);
        var maxZ = Math.Clamp(border.BorderCenterZ + half, -limit, limit);
        if (!IsInside(Position) || IsInside(end))
            return hit;

        var location = new VectorD(
            Math.Clamp(end.X, minX, maxX - 1e-5f),
            end.Y,
            Math.Clamp(end.Z, minZ, maxZ - 1e-5f));
        var fraction = (location - Position).Magnitude / Motion.Magnitude;
        return new ProjectileBlockHit((Vector)location.Floor(), NearestFace(end - Position), location, fraction);

        bool IsInside(VectorD point) =>
            point.X >= minX && point.X < maxX && point.Z >= minZ && point.Z < maxZ;
    }

    private static BlockFace NearestFace(VectorD direction)
    {
        var x = Math.Abs(direction.X);
        var y = Math.Abs(direction.Y);
        var z = Math.Abs(direction.Z);
        if (y >= x && y >= z)
            return direction.Y > 0 ? BlockFace.Up : BlockFace.Down;

        if (z >= x)
            return direction.Z > 0 ? BlockFace.South : BlockFace.North;

        return direction.X > 0 ? BlockFace.East : BlockFace.West;
    }

    /// <summary>
    /// The entity the charge reaches first on its way to <paramref name="end"/>, and where it stops: there, or at
    /// <paramref name="end"/> when it reaches none.
    /// </summary>
    private (IEntity? Target, VectorD Stop) FindEntityHit(AbstractLevel level, VectorD end)
    {
        IEntity? target = null;
        var nearest = double.PositiveInfinity;
        var move = end - Position;
        var shooter = Owner;

        // Vanilla's ProjectileUtil.computeMargin: it reaches further around itself the longer it flies.
        var margin = new VectorD(Math.Clamp((age - 2) / 20f, 0, 0.3f));
        foreach (var candidate in level.GetEntitiesInRange(Position, (float)move.Magnitude + 20))
        {
            if (!CanHit(candidate, shooter))
                continue;

            var bounds = candidate.Dimension.CreateBBFromPosition(candidate.Position);
            var widened = new BoundingBox(bounds.Min - margin, bounds.Max + margin);
            if (MobTerrain.RayIntersection(widened, Position, move) is double hit && hit < nearest)
            {
                nearest = hit;
                target = candidate;
            }
        }

        return (target, target is null ? end : Position + move * nearest);
    }

    private bool CanHit(IEntity candidate, IEntity? shooter) =>
        candidate is Living or VehicleEntity { IsRemoved: false }
        && candidate is not IPlayer { GameMode: GameMode.Spectator }
        && candidate.Health > 0
        && !IsStillWithOwner(shooter, candidate);

    // Like vanilla's ProjectileUtil.rotateTowardsMovement, whose angles round differently from the ones it's shot with.
    private void TurnTowardMotion()
    {
        if (Motion.MagnitudeSquared() == 0)
            return;

        var horizontal = Math.Sqrt(Motion.X * Motion.X + Motion.Z * Motion.Z);
        var yaw = (float)(JavaMath.Atan2(Motion.Z, Motion.X) * DegreesPerRadian) + 90;
        var pitch = (float)(JavaMath.Atan2(horizontal, Motion.Y) * DegreesPerRadian) - 90;
        Yaw = TurnAngle(Yaw, yaw);
        Pitch = TurnAngle(Pitch, pitch);
    }

    private async ValueTask HitEntityAsync(AbstractLevel level, MobTerrain terrain, IEntity target)
    {
        if (target is Living victim)
        {
            if (target is not Wither { Armored: true })
                await victim.DamageCombatAsync(Owner ?? this, 1, CombatDamageKind.Projectile, directSource: this);
        }
        else if (target is VehicleEntity vehicle)
        {
            await vehicle.HurtAsync(Owner ?? this, 1, VehicleDamage.Projectile, Motion);
        }

        await BurstAsync(terrain, Position);
        level.EmitGameEvent(MobGameEvent.ProjectileLand, Position, this, Owner);
        await RemoveAsync();
    }

    // What the burst reaches is measured from its own point. The charge itself stays where it is: moving it would
    // leave its region membership behind, and its removal would look in the wrong region.
    private ValueTask BurstAsync(MobTerrain terrain, VectorD burst) =>
        Level is AbstractLevel level ? level.BurstWindChargeAsync(this, terrain, burst) : ValueTask.CompletedTask;

    internal override void WriteNbt(NbtCompound tag)
    {
        base.WriteNbt(tag);
        WriteProjectileState(tag);
        if (ownerUuid != Guid.Empty)
            tag.Set(new NbtArray<int>("Owner", EntityNbt.UuidToInts(ownerUuid)));
    }

    internal override void ReadNbt(NbtCompound tag)
    {
        base.ReadNbt(tag);
        ReadProjectileState(tag);
        if (tag.TryGetTag<NbtArray<int>>("Owner", out var uuid) && uuid.Count == 4)
            ownerUuid = EntityNbt.UuidFromInts(uuid.GetArray());
        BoundingBox = CurrentBox;
    }
}
