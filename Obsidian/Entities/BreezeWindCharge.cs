using Obsidian.Entities.AI;
using Obsidian.Nbt;
using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.WorldData;

namespace Obsidian.Entities;

internal sealed class BreezeWindCharge : Entity
{
    private IEntity? owner;
    private Guid ownerUuid;
    private int age;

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
    internal BreezeWindCharge(Breeze breeze, VectorD position, VectorD direction) : this(breeze.Level)
    {
        owner = breeze;
        ownerUuid = breeze.Uuid;
        EntityId = Server.GetNextEntityId();
        Position = position;
        Motion = direction.Magnitude > 0.001f ? direction / direction.Magnitude * 0.7f : VectorD.Zero;
        BoundingBox = Dimension.CreateBBFromPosition(Position);
    }

    public override void SpawnEntity(Velocity? velocity = null, int additionalData = 0) =>
        base.SpawnEntity(velocity ?? new Velocity(Motion.X, Motion.Y, Motion.Z), owner?.EntityId ?? 0);

    public override async ValueTask TickAsync()
    {
        if (Level is not AbstractLevel level || !level.IsMobTicking(Position))
            return;
        if (++age >= 200 || Position.Y < -128)
        {
            await RemoveAsync();
            return;
        }
        if (owner == null && ownerUuid != Guid.Empty && (age == 1 || age % 20 == 0))
            owner = Level.FindEntity(ownerUuid);
        var terrain = new MobTerrain(Level);
        var blockHit = ProjectileBlockHits.Find(terrain, Position, Motion);
        var fraction = blockHit?.Fraction ?? 1;
        IEntity? target = null;

        foreach (var entity in Level.GetEntitiesInRange(Position, (float)Motion.Magnitude + 3))
        {
            if (entity is not Living || entity.Health <= 0 || ReferenceEquals(entity, owner) || entity is Breeze ||
                entity is IPlayer { GameMode: GameMode.Creative or GameMode.Spectator })
            {
                continue;
            }

            var bounds = entity.Dimension.CreateBBFromPosition(entity.Position);
            if (MobTerrain.RayIntersection(new BoundingBox(bounds.Min - new VectorD(0.15f), bounds.Max + new VectorD(0.15f)), Position, Motion) is double hit && hit < fraction)
            {
                fraction = hit;
                target = entity;
            }
        }
        var next = Position + Motion * fraction;
        if (!level.TryMoveEntity(this, Position, next))
            return;
        Position = next;
        BoundingBox = Dimension.CreateBBFromPosition(next);
        this.EmitShotOnce(owner);
        if (target != null)
        {
            if (target is Living victim && target is not Wither { Armored: true })
                await victim.DamageCombatAsync(owner ?? this, 1, CombatDamageKind.Projectile, directSource: this);
            await BurstAsync(terrain, Position);
            await RemoveAsync();
            return;
        }

        if (blockHit is { } blockCollision)
        {
            // Vanilla's AbstractWindCharge.onHitBlock: the burst, a quarter of a block out from the face it hit.
            var burst = blockCollision.Location + (VectorD)blockCollision.Face.ToVector() * 0.25;
            if (await ProjectileBlockHits.HitAsync(level, this, owner, blockCollision, () => BurstAsync(terrain, burst)))
                await RemoveAsync();

            return;
        }
        PacketBroadcaster.QueuePacketToLevelInRange(Level, Position, new TeleportEntityPacket
        { EntityId = EntityId, Position = Position, Delta = Motion, Yaw = Yaw, Pitch = Pitch, OnGround = false });
    }

    private async ValueTask BurstAsync(MobTerrain terrain, VectorD burst)
    {
        if (this.Type == EntityType.WindCharge && this.Level is AbstractLevel windLevel)
        {
            await windLevel.BurstWindChargeAsync(this, burst);
            return;
        }

        // What the burst reaches is measured from it. The charge itself stays where it is: moving it would leave its
        // region membership behind, and its removal would look in the wrong region.
        if (Level is AbstractLevel level)
            level.EmitGameEvent(MobGameEvent.Explode, burst, this);

        foreach (var entity in Level.GetEntitiesInRange(burst, 3).OfType<Living>())
        {
            if (!entity.Alive || entity is IPlayer { GameMode: GameMode.Spectator } || entity is Creaking { CanMove: false })
                continue;
            var delta = entity.Position + new VectorD(0, entity.Dimension.Height * 0.5f, 0) - burst;
            var distance = delta.Magnitude;
            if (distance >= 3 || !terrain.HasLineOfSight(burst, entity.Position + new VectorD(0, 0.1f, 0)))
                continue;
            if (distance < 0.001f)
                delta = new VectorD(0, 1, 0);
            else
                delta /= distance;
            var resistance = Math.Clamp(
                entity.GetAttributeValueDouble("minecraft:generic.knockback_resistance"), 0, 1);
            entity.Motion += delta * ((1 - distance / 3) * 1.2f * (1 - resistance));
        }
        if (Level.LevelData.GetBooleanRule("minecraft:mob_griefing", true))
        {
            var center = (Vector)burst.Floor();
            for (var x = -2; x <= 2; x++)
            {
                for (var y = -2; y <= 2; y++)
                {
                    for (var z = -2; z <= 2; z++)
                    {
                        var point = center + new Vector(x, y, z);
                        if (((VectorD)point - burst).MagnitudeSquared() > 9)
                            continue;
                        var block = terrain.GetBlock(point);
                        if (block == null)
                            continue;
                        if (block.RegistryId is BlockIds.Fire or BlockIds.SoulFire)
                        {
                            await Level.SetBlockAsync(point, BlocksRegistry.Air, true);
                            continue;
                        }
                        var open = block.GetProperty("open");
                        if (open != null && block.RegistryId is not BlockIds.IronDoor and not BlockIds.IronTrapdoor)
                        {
                            await Level.SetBlockAsync(point, block.WithProperty("open", open != "true"), true);
                        }
                        else if (Level is AbstractLevel redstoneLevel && await redstoneLevel.TriggerRedstoneAsync(point))
                        {
                            continue;
                        }
                        else if (block.GetProperty("lit") == "true"
                            && (block.RegistryId is BlockIds.Campfire or BlockIds.SoulCampfire
                                || TagsRegistry.Block.Candles.Entries.Contains(block.RegistryId)))
                        {
                            await Level.SetBlockAsync(point, block.WithProperty("lit", false), true);
                        }
                    }
                }
            }
        }
    }

    internal override void WriteNbt(NbtCompound tag)
    {
        base.WriteNbt(tag);
        tag.Set(new NbtTag<int>("ObsidianLife", age));
        if (ownerUuid != Guid.Empty)
            tag.Set(new NbtArray<int>("Owner", EntityNbt.UuidToInts(ownerUuid)));
    }

    internal override void ReadNbt(NbtCompound tag)
    {
        base.ReadNbt(tag);
        age = tag.TryGetNumber<int>("ObsidianLife", out var ticks) ? Math.Clamp(ticks, 0, 200) : 0;
        if (tag.TryGetTag<NbtArray<int>>("Owner", out var uuid) && uuid.Count == 4)
            ownerUuid = EntityNbt.UuidFromInts(uuid.GetArray());
        BoundingBox = Dimension.CreateBBFromPosition(Position);
    }
}
