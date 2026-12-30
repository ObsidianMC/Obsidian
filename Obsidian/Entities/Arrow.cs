namespace Obsidian.Entities;

using Obsidian.Entities.AI;
using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.WorldData;
using Obsidian.Nbt;
using Obsidian.API.Inventory;
using Obsidian.API.Inventory.DataComponents;
using Obsidian.API.Blocks;
using Obsidian.API.World.Generator.RandomSources;

[MinecraftEntity("minecraft:arrow")]
public partial class Arrow : Entity
{
    public bool Crit { get; internal set; }
    public bool NoClip { get; protected set; }
    internal IEntity? Owner { get; set; }
    internal float Damage { get; set; } = 2;
    internal int Effect { get; set; } = -1;
    internal int EffectDuration { get; set; }
    internal int FireSeconds { get; set; }
    internal ItemStack? Weapon { get; set; }
    internal ItemStack? PickupItem { get; set; }
    internal ArrowPickup Pickup { get; set; }
    internal int PiercingLevel { get; set; }
    internal int KnockbackLevel { get; set; }
    private readonly HashSet<int> piercedEntities = [];
    private Guid ownerUuid;
    protected int age;
    private int inGroundLife;

    private IRandomSource? random;

    /// <summary>The arrow's own random, made by its level when it first draws, as it's shot.</summary>
    internal IRandomSource ReleaseRandom
    {
        get => random ??= Level is AbstractLevel level
            ? level.CreateEntityRandom(this)
            : new LegacyRandomSource(System.Random.Shared.NextInt64());
        set => random = value;
    }

    internal const string DefaultHitSound = "minecraft:entity.arrow.hit";
    internal const string CrossbowHitSound = "minecraft:item.crossbow.hit";

    /// <summary>
    /// What it sounds like as it hits, vanilla's <c>soundEvent</c>: a crossbow's arrow has its own until it's stuck.
    /// </summary>
    internal string HitSound { get; set; } = DefaultHitSound;

    internal int TicksExisted => age;

    internal bool InGround => embedded;

    /// <summary>
    /// Puts the arrow where it's shot from, before it's in a level, so that its box is right before it first moves.
    /// </summary>
    internal void PlaceAt(VectorD position)
    {
        this.Position = position;
        this.BoundingBox = this.Dimension.CreateBBFromPosition(position);
    }

    /// <summary>
    /// The block an arrow entered when it stopped at <paramref name="stop"/> (on a block boundary, moving by
    /// <paramref name="motion"/>), and the face it came through.
    /// </summary>
    internal static (Vector Block, BlockFace Face) EnteredBlockFace(VectorD stop, VectorD motion)
    {
        double[] coordinates = [stop.X, stop.Y, stop.Z];
        double[] moves = [motion.X, motion.Y, motion.Z];

        // The stopping axis is the one moving whose coordinate sits on a block boundary.
        var axis = -1;
        var nearest = double.MaxValue;
        for (var i = 0; i < 3; i++)
        {
            if (moves[i] == 0)
                continue;

            var distance = Math.Abs(coordinates[i] - Math.Round(coordinates[i]));
            if (distance < nearest)
            {
                nearest = distance;
                axis = i;
            }
        }

        var block = new int[3];
        for (var i = 0; i < 3; i++)
            block[i] = (int)Math.Floor(coordinates[i]);

        if (axis < 0)
            return (new Vector(block[0], block[1], block[2]), BlockFace.Up);

        // Moving positive, the arrow entered the block starting at the boundary, through its negative face; moving
        // negative, the block ending at it, through its positive face.
        var boundary = (int)Math.Round(coordinates[axis]);
        var positive = moves[axis] > 0;
        block[axis] = positive ? boundary : boundary - 1;
        var face = axis switch
        {
            0 => positive ? BlockFace.West : BlockFace.East,
            1 => positive ? BlockFace.Down : BlockFace.Up,
            _ => positive ? BlockFace.North : BlockFace.South,
        };

        return (new Vector(block[0], block[1], block[2]), face);
    }

    protected bool embedded;
    private IBlock? embeddedBlockState;

    public override void Write(INetStreamWriter writer)
    {
        base.Write(writer);
        if (Type is EntityType.ShulkerBullet or EntityType.WitherSkull)
            return;

        writer.WriteEntityMetadataType(8, EntityMetadataType.Byte);
        writer.WriteByte((byte)((Crit ? 1 : 0) | (NoClip ? 2 : 0)));
        writer.WriteEntityMetadataType(9, EntityMetadataType.Byte);
        writer.WriteByte((byte)PiercingLevel);
        writer.WriteEntityMetadataType(10, EntityMetadataType.Boolean);
        writer.WriteBoolean(embedded);
        if (Type == EntityType.Arrow)
        {
            var color = Effect switch
            {
                1 => 0x5A6C81,
                18 => 0x4E9331,
                17 => 0x484D48,
                _ => -1,
            };

            writer.WriteEntityMetadataType(11, EntityMetadataType.VarInt);
            writer.WriteVarInt(color);
        }
    }

    internal override IClientboundPacket CreateSpawnPacket(Velocity? velocity = null, int additionalData = 0)
    {
        var initialVelocity = velocity ?? new Velocity(Motion.X, Motion.Y, Motion.Z);
        if (this.age == 0)
            UpdateShotRotation(new VectorD(initialVelocity.X, initialVelocity.Y, initialVelocity.Z));

        return base.CreateSpawnPacket(initialVelocity, Owner?.EntityId ?? additionalData);
    }

    private void UpdateShotRotation(VectorD direction)
    {
        if (direction.Magnitude == 0)
            return;

        (Yaw, Pitch) = FlightRotation(direction);
    }

    public override async ValueTask TickAsync()
    {
        if (Level is not AbstractLevel level || !level.IsMobTicking(Position))
            return;

        ++age;
        if (Position.Y < -128)
        {
            await RemoveAsync();
            return;
        }

        if (Owner == null && ownerUuid != Guid.Empty && age % 20 == 1)
            Owner = level.FindEntity(ownerUuid);

        if (embedded)
        {
            // Vanilla compares the saved hit state with the arrow's current cell, then checks nearby collisions.
            var clearance = new BoundingBox(this.Position - new VectorD(0.06), this.Position + new VectorD(0.06));
            var current = level.BlockUpdates.GetBlock((Vector)this.Position.Floor());
            var anchored = this.embeddedBlockState?.IsSameState(current) == true
                || new MobTerrain(level).GetCollisions(clearance).Any(shape =>
                    shape.Max.X > clearance.Min.X && shape.Min.X < clearance.Max.X
                    && shape.Max.Y > clearance.Min.Y && shape.Min.Y < clearance.Max.Y
                    && shape.Max.Z > clearance.Min.Z && shape.Min.Z < clearance.Max.Z);
            if (anchored)
            {
                if (++this.inGroundLife >= 1200)
                {
                    await this.RemoveAsync();
                }
                else
                {
                    await PickupAsync();
                }

                return;
            }

            // Vanilla startFalling consumes one float per axis, resets ground life and ends this tick.
            this.embedded = false;
            this.Motion = new VectorD(
                this.Motion.X * (this.ReleaseRandom.NextFloat() * 0.2f),
                this.Motion.Y * (this.ReleaseRandom.NextFloat() * 0.2f),
                this.Motion.Z * (this.ReleaseRandom.NextFloat() * 0.2f));
            this.inGroundLife = 0;
            this.PacketBroadcaster.QueuePacketToLevelInRange(this.Level, this.Position,
                new SetEntityDataPacket { EntityId = this.EntityId, Entity = this });
            return;
        }

        // Shulker bullets and wither skulls, not AbstractArrows to vanilla, are shot before they hit; arrows after.
        var shotBeforeHit = Type is EntityType.ShulkerBullet or EntityType.WitherSkull;
        if (!shotBeforeHit)
            CheckLeftOwner(Owner);

        var terrain = new MobTerrain(Level);
        var blockHit = ProjectileBlockHits.Find(terrain, this.Position, this.Motion);
        var blockFraction = blockHit?.Fraction ?? 1;
        var (target, fraction) = FindEntityHit(blockFraction);
        var next = target is null && blockHit is { } stop
            ? stop.Location
            : Position + Motion * fraction;
        if (!level.TryMoveEntity(this, Position, next))
            return;

        Position = next;
        BoundingBox = Dimension.CreateBBFromPosition(Position);
        if (shotBeforeHit)
        {
            UpdateShotRotation(Motion);
        }
        else
        {
            var (yaw, pitch) = FlightRotation(Motion);
            Yaw = TurnAngle(Yaw, yaw);
            Pitch = TurnAngle(Pitch, pitch);
        }

        // A breeze's turn is sent once it's made, at the end of the tick, as vanilla's tracker sends it.
        var turner = target as Breeze;
        if (turner is null)
            BroadcastFlight();

        if (shotBeforeHit)
        {
            this.EmitShotOnce(Owner);
            CheckLeftOwner(Owner);
        }

        if (target != null)
        {
            if (turner is not null)
                turner.TurnBack(this, this.ReleaseRandom);
            else
                await HitEntityAsync(level, target);

            this.EmitShotOnce(Owner);

            // Vanilla's AbstractArrow slows and falls on after a hit, even one that ends it.
            if (!shotBeforeHit)
                this.SlowAndFall(terrain);

            if (turner is not null)
                BroadcastFlight();

            return;
        }

        if (blockHit is { } collision)
        {
            await this.HitBlockAsync(level, collision);
            this.EmitShotOnce(Owner);
            return;
        }

        this.SlowAndFall(terrain);
        this.EmitShotOnce(Owner);
    }

    // Vanilla flight applies float inertia before double-precision gravity.
    private void SlowAndFall(MobTerrain terrain)
    {
        var water = terrain.GetBlock((Vector)Position.Floor())?.RegistryId == BlockIds.Water;
        Motion *= GetDrag(water);
        if (!NoGravity)
            Motion -= new VectorD(0, 0.05, 0);
    }

    /// <summary>
    /// The nearest entity the arrow hits before <paramref name="fraction"/> of its motion, and the fraction it hits at
    /// (unchanged when it hits none).
    /// </summary>
    private (IEntity? Target, double Fraction) FindEntityHit(double fraction)
    {
        IEntity? target = null;
        var blockLimit = fraction;
        var range = (float)Motion.Magnitude + 20;

        // Vanilla's ProjectileUtil.computeMargin: a projectile hits only what it touches at first, and further around
        // the longer it flies.
        var margin = Math.Clamp((age - 2) / 20.0f, 0, 0.3f);
        foreach (var candidate in Level.GetEntitiesInRange(Position, range))
        {
            if (IsIgnoredTarget(candidate))
                continue;

            if (candidate is EnderDragon dragon)
            {
                FindDragonPartHit(dragon, ref target, ref fraction);
                continue;
            }

            var targetBounds = candidate.Dimension.CreateBBFromPosition(candidate.Position);
            if (FindHit(targetBounds, margin, blockLimit) is double hit && hit < fraction)
            {
                if (candidate is Enderman enderman)
                {
                    enderman.TryAvoidProjectile();
                    continue;
                }

                fraction = hit;
                target = candidate;
            }
        }

        return (target, fraction);
    }

    /// <summary>
    /// The fraction of its motion at which the projectile hits <paramref name="bounds"/> or passes within
    /// <paramref name="margin"/> of it, or null when it does neither. Its flight ends at <paramref name="blockLimit"/>,
    /// where a block stops it.
    /// </summary>
    private double? FindHit(BoundingBox bounds, float margin, double blockLimit)
    {
        var around = new VectorD(margin);
        var widened = new BoundingBox(bounds.Min - around, bounds.Max + around);
        if (Type is EntityType.ShulkerBullet or EntityType.WitherSkull)
            return MobTerrain.RayIntersection(widened, Position, Motion);

        // Vanilla's ProjectileUtil.getManyEntityHitResult: an arrow hits the box itself where it can. One that only comes
        // near hits there, if no block stands between it and the box. Both look only as far as the block that stops
        // the flight, so a box it would reach behind that block can still be grazed before it.
        if (MobTerrain.RayIntersection(bounds, Position, Motion) is double direct && direct < blockLimit)
            return direct;

        if (margin <= 0 || MobTerrain.RayIntersection(widened, Position, Motion) is not double near)
            return null;

        var nearby = Position + Motion * near;
        var inward = (bounds.Min + bounds.Max) / 2 - nearby;
        if (ProjectileBlockHits.Find(new MobTerrain(Level), nearby, inward) is { } obstacle)
            inward = obstacle.Location - nearby;

        return MobTerrain.RayIntersection(bounds, nearby, inward) is < 1 ? near : null;
    }

    private bool IsIgnoredTarget(IEntity candidate) =>
        candidate is not Living
            and not EndCrystal
            and not MobProjectile { Type: EntityType.Fireball }
            and not VehicleEntity { IsRemoved: false }
        || IsStillWithOwner(Owner, candidate)
        || candidate.Health <= 0
        || piercedEntities.Contains(candidate.EntityId)
        || candidate is IPlayer player && player.GameMode is GameMode.Creative or GameMode.Spectator;

    private void FindDragonPartHit(EnderDragon dragon, ref IEntity? target, ref double fraction)
    {
        foreach (var part in dragon.Parts)
        {
            // Pierced parts are recorded by their own id, so the dragon's other parts can still be hit.
            if (piercedEntities.Contains(part.EntityId))
                continue;

            if (MobTerrain.RayIntersection(part.BoundingBox, Position, Motion) is double partHit && partHit < fraction)
            {
                fraction = partHit;
                target = part;
            }
        }
    }

    private void BroadcastFlight()
    {
        var packet = new TeleportEntityPacket
        {
            EntityId = EntityId,
            Position = Position,
            Delta = Motion,
            Yaw = Yaw,
            Pitch = Pitch,
            OnGround = false,
        };

        PacketBroadcaster.QueuePacketToLevelInRange(Level, Position, packet);
    }

    /// <summary>Damages and affects the entity the arrow hit, then pierces it, bounces off it or ends on it.</summary>
    private async ValueTask HitEntityAsync(AbstractLevel level, IEntity target)
    {
        // Vanilla's Projectile.onHit: the landing is heard after all the hit did, from where it hit.
        var location = Position;
        await StrikeAsync(level, target);
        level.EmitGameEvent(MobGameEvent.ProjectileLand, location, this, Owner);
    }

    private async ValueTask StrikeAsync(AbstractLevel level, IEntity target)
    {
        var damageTarget = target is EnderDragonPart part ? part.Parent : target;
        var health = damageTarget.Health;
        var accepted = (damageTarget as Living)?.AcceptedDamageCount;
        var vehicleHit = await DamageTargetAsync(target);
        var damaged = vehicleHit
            || damageTarget.Health < health
            || damageTarget is Living hitLiving && hitLiving.AcceptedDamageCount != accepted;

        await ApplyHitEffectsAsync(target, damaged);
        if (damaged && Type is EntityType.Arrow or EntityType.SpectralArrow)
            this.PlayHitSound(level, this.HitSound);

        if (PiercingLevel > 0 && damaged && Type is EntityType.Arrow or EntityType.SpectralArrow)
        {
            piercedEntities.Add(target.EntityId);
            if (piercedEntities.Count <= PiercingLevel)
            {
                Position += Motion * 0.001;
                BoundingBox = Dimension.CreateBBFromPosition(Position);
                return;
            }
        }

        if (!damaged && Type is EntityType.Arrow or EntityType.SpectralArrow)
        {
            await BounceOffAsync();
            return;
        }

        await OnImpactAsync(target, damaged);
    }

    /// <summary>Deals the arrow's damage to <paramref name="target"/>, returning whether it hit a vehicle.</summary>
    private async ValueTask<bool> DamageTargetAsync(IEntity target)
    {
        if (target is MobProjectile fireball)
        {
            fireball.Deflect(Owner ?? this, Motion);
            return false;
        }

        var passesShulker = target is not Shulker { Closed: true } || Type != EntityType.Arrow;
        var passesWither = target is not Wither { Armored: true }
            || Type is not (EntityType.Arrow or EntityType.Trident or EntityType.SpectralArrow);
        if (!passesShulker || !passesWither)
            return false;

        var damage = GetHitDamage(target);
        if (target is EnderDragonPart part)
        {
            await part.Parent.DamagePartAsync(Owner ?? this, damage, part.Index, projectile: true);
        }
        else if (target is Living victim)
        {
            await victim.DamageCombatAsync(Owner ?? this, damage, CombatDamageKind.Projectile, Weapon, this);
        }
        // Like vanilla's VehicleEntity.hurtServer, a boat or minecart always takes the hit, and a burning
        // arrow sets off a TNT minecart.
        else if (target is VehicleEntity vehicle)
        {
            var kind = FireSeconds > 0 || Burning ? VehicleDamage.BurningProjectile : VehicleDamage.Projectile;
            await vehicle.HurtAsync(Owner ?? this, damage, kind, Motion);
            return true;
        }
        else
        {
            await target.DamageAsync(Owner ?? this, damage);
        }

        return false;
    }

    private float GetHitDamage(IEntity target)
    {
        float damage = Type switch
        {
            EntityType.ShulkerBullet => 4,
            EntityType.WitherSkull => Owner is Living ? 8 : 5,
            EntityType.Trident => 8,
            _ => (float)Math.Ceiling(Motion.Magnitude * Damage),
        };

        if (Type == EntityType.Trident)
            damage += CombatEffects.DamageBonus(Weapon, target);
        else if (Crit && Type is EntityType.Arrow or EntityType.SpectralArrow)
            damage += Globals.Random.Next((int)(damage / 2) + 2);

        return damage;
    }

    /// <summary>The effect, fire, knockback, tipped potion and post-attack effects of a hit that did damage.</summary>
    private async ValueTask ApplyHitEffectsAsync(IEntity target, bool damaged)
    {
        if (!damaged || target is not Living living)
            return;

        if (Effect >= 0)
            living.AddPotionEffect(Effect, EffectDuration, 0);

        if (FireSeconds > 0)
            living.Ignite(FireSeconds);

        if (KnockbackLevel > 0)
        {
            if (living is IPlayer)
                this.PunchPlayer(living);
            else
                CombatEffects.Knockback(living, Motion, KnockbackLevel * 0.6f);
        }

        if (PickupItem?.GetComponent<PotionContentsDataComponent>(DataComponentType.PotionContents) is not null)
            this.ApplyPotionHitEffects(living);

        if (Owner is Living attacker)
            await CombatEffects.PostAttackAsync(attacker, living, Type == EntityType.Trident ? Weapon : null);
    }

    /// <summary>
    /// The Punch of the arrow's bow, vanilla's <c>AbstractArrow.doKnockback</c>: a push along the arrow's flight on top
    /// of the knockback every hit deals first, which unlike that one keeps all of the motion the player has.
    /// </summary>
    private void PunchPlayer(Living player)
    {
        var horizontal = Math.Sqrt(Motion.X * Motion.X + Motion.Z * Motion.Z);
        var resistance = player.GetAttributeValueDouble("minecraft:knockback_resistance");
        var strength = KnockbackLevel * 0.6 * Math.Max(0, 1 - resistance);
        if (horizontal < 0.00001 || strength <= 0)
            return;

        player.Motion += new VectorD(Motion.X / horizontal * strength, 0.1, Motion.Z / horizontal * strength);
        var packet = new SetEntityMotionPacket
        {
            EntityId = player.EntityId,
            Velocity = new Velocity(player.Motion.X, player.Motion.Y, player.Motion.Z),
        };

        PacketBroadcaster.QueuePacketToLevelInRange(player.Level, player.Position, packet);
    }

    private async ValueTask BounceOffAsync()
    {
        // Vanilla AbstractArrow.onHitEntity: Projectile.deflect(ProjectileDeflection.REVERSE) reverses the
        // motion (x -0.5) and turns the arrow 170-190 degrees, then the motion is scaled by 0.2 (net -0.1).
        // A player's arrow left with no speed is dropped for pickup and discarded.
        Motion *= -0.5;
        var turn = 170f + Globals.Random.NextSingle() * 20f;
        Yaw += turn;
        Motion *= 0.2;
        Crit = false;
        if (Owner is IPlayer && Motion.Magnitude * Motion.Magnitude < 1e-7)
        {
            if (Pickup == ArrowPickup.Allowed && PickupItem is { Count: > 0 })
                DropBlockedArrowItem();

            await RemoveAsync();
        }
    }

    // Vanilla's AbstractArrow.onHitBlock through the shared hit path. Shulker bullets and wither skulls aren't
    // AbstractArrows to vanilla: they react in their own way (OnBlockHitAsync) and end as on any hit.
    private async ValueTask HitBlockAsync(AbstractLevel level, ProjectileBlockHit hit)
    {
        if (Type is EntityType.ShulkerBullet or EntityType.WitherSkull)
        {
            if (await ProjectileBlockHits.HitAsync(level, this, Owner, hit, () => this.OnBlockHitAsync(level)))
                await OnImpactAsync(null, false);

            return;
        }

        // The state the arrow hit, kept before the block reacts, so that the arrow notices it change.
        this.embeddedBlockState = level.BlockUpdates.GetBlock(hit.Block);
        await ProjectileBlockHits.HitAsync(level, this, Owner, hit, () => this.EmbedAsync(level, hit));
    }

    /// <summary>
    /// The block reaction of a projectile Obsidian runs as an arrow but vanilla doesn't (shulker bullets), after the
    /// block's own and before <c>projectile_land</c>.
    /// </summary>
    protected virtual ValueTask OnBlockHitAsync(AbstractLevel level) => ValueTask.CompletedTask;

    // The rest of vanilla's AbstractArrow.onHitBlock once the block reacted: the weapon's hit_block enchantment
    // effects (a trident's Channeling), then the arrow sticks where it hit, with its sound.
    private async ValueTask EmbedAsync(AbstractLevel level, ProjectileBlockHit hit)
    {
        if (Type == EntityType.Trident)
            await this.ChannelAsync(level, hit);

        embedded = true;
        // Vanilla retreats by 0.05 along each moving axis before applying its nearby collision release check.
        var embeddedPosition = this.Position
            - new VectorD(Math.Sign(Motion.X), Math.Sign(Motion.Y), Math.Sign(Motion.Z)) * 0.05f;
        if (level.TryMoveEntity(this, this.Position, embeddedPosition))
        {
            this.Position = embeddedPosition;
        }

        // Kept with the position: a wooden button looks for the arrows whose boxes are in it.
        this.BoundingBox = this.Dimension.CreateBBFromPosition(this.Position);

        Motion = VectorD.Zero;
        var sound = Type == EntityType.Trident ? "minecraft:item.trident.hit_ground" : this.HitSound;
        this.PlayHitSound(level, sound);
        this.HitSound = DefaultHitSound;
        Crit = false;
        var packet = new SetEntityDataPacket { EntityId = EntityId, Entity = this };
        PacketBroadcaster.QueuePacketToLevelInRange(Level, Position, packet);
    }

    // Vanilla's playSound draws the pitch either way and sends nothing for a silent arrow.
    private void PlayHitSound(AbstractLevel level, string sound)
    {
        var pitch = 1.2f / (this.ReleaseRandom.NextFloat() * 0.2f + 0.9f);
        if (!this.Silent)
            ProjectileBlockHits.PlaySound(level, Position, sound, 1, pitch);
    }

    // Channeling's hit_block effect: in a thunderstorm, a trident hitting a lightning rod under open sky calls
    // lightning down where it hit, with the thunder of the enchantment's sound.
    private ValueTask ChannelAsync(AbstractLevel level, ProjectileBlockHit hit)
    {
        if (CombatItems.EnchantmentLevel(Weapon, EnchantmentsRegistry.Channeling) <= 0 || !level.IsThundering())
            return ValueTask.CompletedTask;

        var block = level.BlockUpdates.GetBlock(hit.Block);
        if (!TagsRegistry.Block.LightningRods.Entries.Contains(block.RegistryId))
            return ValueTask.CompletedTask;

        if (new MobTerrain(level).GetSkyLight(hit.Block) != 15)
            return ValueTask.CompletedTask;

        // Vanilla clamps the hit inside the block it struck (BlockPos.clampLocationWithin).
        this.CallLightning(level, Clamp(hit.Location, hit.Block));
        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// Channeling's effects, as vanilla's <c>summon_entity</c> and <c>play_sound</c> run them: a lightning bolt at
    /// <paramref name="position"/>, whose cause is the thrower when that's a player, then the trident's thunder there.
    /// </summary>
    /// <remarks>
    /// Vanilla spawns the bolt at the bottom centre of the position's block and moves it to the position itself before
    /// it first ticks, so it strikes from the position.
    /// </remarks>
    protected void CallLightning(AbstractLevel level, VectorD position)
    {
        var bolt = new LightningBolt
        {
            Level = level,
            EntityId = Server.GetNextEntityId(),
            Position = position,
            Cause = this.Owner as PlayerBase
        };
        level.SpawnEntity(bolt);
        ProjectileBlockHits.PlaySound(level, position, "minecraft:item.trident.thunder", 5, 1);
    }

    private static VectorD Clamp(VectorD location, Vector block)
    {
        const double Inside = 1.0E-5;
        var min = (VectorD)block;
        var max = min + new VectorD(1 - Inside);
        return VectorD.Min(VectorD.Max(location, min), max);
    }

    protected virtual ValueTask OnImpactAsync(IEntity? target, bool damaged) => RemoveAsync();

    protected virtual double GetDrag(bool water) => water ? 0.6f : 0.99f;

    private void DropBlockedArrowItem()
    {
        var entity = new ItemEntity
        {
            Level = Level,
            EntityId = Server.GetNextEntityId(),
            Position = Position,
            Item = PickupItem!,
        };

        if (Level.TryAddEntity(entity))
            entity.SpawnEntity(new Velocity(0, 0, 0));
    }

    protected async ValueTask PickupAsync()
    {
        if (Pickup == ArrowPickup.Disallowed || PickupItem is not { Count: > 0 })
            return;

        foreach (var player in Level.GetPlayersInRange(Position, 1.5f))
        {
            var mayCollect = Owner is not IPlayer
                || this is not Trident { LoyaltyLevel: > 0 }
                || Owner.Uuid == player.Uuid;
            if (mayCollect && await player.ReceiveProjectileAsync(PickupItem, Pickup == ArrowPickup.CreativeOnly))
            {
                var packet = new TakeItemEntityPacket
                {
                    CollectedEntityId = EntityId,
                    CollectorEntityId = player.EntityId,
                    PickupItemCount = 1,
                };

                PacketBroadcaster.QueuePacketToLevel(Level, packet);
                await RemoveAsync();
                break;
            }
        }
    }

    private void ApplyPotionHitEffects(Living target)
    {
        var contents = PickupItem?.GetComponent<PotionContentsDataComponent>(DataComponentType.PotionContents);
        var scale = 1f;
        if (this.PickupItem is ItemStack stack
            && !stack.RemoveComponents.Contains(DataComponentType.PotionDurationScale))
        {
            var defaults = CombatItems.Component(stack, "potion_duration_scale");
            scale = stack.GetComponent<SimpleDataComponent<float>>(DataComponentType.PotionDurationScale)?.Value
                ?? (defaults.ValueKind == System.Text.Json.JsonValueKind.Number ? defaults.GetSingle() : 1f);
        }

        foreach (var effect in ArrowPotionEffects.Get(contents))
        {
            var duration = effect.Duration == -1 ? -1 : Math.Max(1, (int)(effect.Duration * scale));
            target.AddPotionEffect(effect.Id, duration, effect.Amplifier,
                EntityEffectFlags.ShowParticles | EntityEffectFlags.ShowIcon);
        }
    }

    internal override void WriteNbt(NbtCompound tag)
    {
        base.WriteNbt(tag);
        var uuid = Owner?.Uuid ?? ownerUuid;
        var ownerTag = uuid == Guid.Empty ? null : new NbtArray<int>("Owner", EntityNbt.UuidToInts(uuid));
        tag.SetOrRemove("Owner", ownerTag);
        this.WriteProjectileState(tag);
        tag.Set(new NbtTag<int>("ObsidianLife", age));
        tag.Set(new NbtTag<short>("life", (short)this.inGroundLife));
        tag.Set(new NbtTag<bool>("inGround", embedded));
        tag.Remove("ObsidianEmbeddedBlock");
        tag.SetOrRemove("inBlockState", this.embeddedBlockState is { } state
            ? BlockStateNbt.Write(state, "inBlockState") : null);
        tag.Set(new NbtTag<double>("damage", Damage));
        tag.Set(new NbtTag<int>("ObsidianEffect", Effect));
        tag.Set(new NbtTag<int>("ObsidianEffectDuration", EffectDuration));
        tag.Set(new NbtTag<int>("ObsidianFireSeconds", FireSeconds));
        tag.Set(new NbtTag<bool>("crit", Crit));
        tag.Set(new NbtTag<byte>("PierceLevel", (byte)PiercingLevel));
        tag.Set(new NbtTag<byte>("pickup", (byte)Pickup));
        tag.Set(new NbtTag<int>("ObsidianPunch", KnockbackLevel));
        tag.Set(new NbtTag<string>("SoundEvent", this.HitSound));
        tag.SetOrRemove("item", PickupItem?.ToNbt("item"));
        tag.SetOrRemove("weapon", Weapon?.ToNbt("weapon"));
    }

    internal override void ReadNbt(NbtCompound tag)
    {
        base.ReadNbt(tag);
        if (tag.TryGetTag<NbtArray<int>>("Owner", out var owner) && owner.Count == 4)
            ownerUuid = EntityNbt.UuidFromInts(owner.GetArray());

        this.ReadProjectileState(tag);
        if (tag.TryGetNumber<int>("ObsidianLife", out var life))
            age = Math.Clamp(life, 0, 1200);

        embedded = tag.TryGetBool("inGround", out var ground) && ground;
        this.embeddedBlockState = tag.TryGetTag("inBlockState", out var state)
            && BlockStateNbt.TryRead(state, out var decoded) ? decoded : null;
        this.inGroundLife = tag.TryGetNumber<short>("life", out var groundLife) ? groundLife : 0;

        if (tag.TryGetNumber<double>("damage", out var damage) && double.IsFinite(damage))
            Damage = (float)Math.Clamp(damage, 0, float.MaxValue);

        if (tag.TryGetNumber<int>("ObsidianEffect", out var effect))
            Effect = effect;

        if (tag.TryGetNumber<int>("ObsidianEffectDuration", out var duration))
            EffectDuration = Math.Max(0, duration);

        if (tag.TryGetNumber<int>("ObsidianFireSeconds", out var fire))
            FireSeconds = Math.Clamp(fire, 0, int.MaxValue / 20);

        Crit = tag.TryGetBool("crit", out var crit) && crit;
        PiercingLevel = tag.TryGetNumber<byte>("PierceLevel", out var pierce) ? pierce : 0;
        var knownPickup = tag.TryGetNumber<byte>("pickup", out var pickup) && pickup <= 2;
        Pickup = knownPickup ? (ArrowPickup)pickup : ArrowPickup.Disallowed;
        HitSound = tag.TryGetTag<NbtTag<string>>("SoundEvent", out var hitSound) ? hitSound.Value : DefaultHitSound;
        KnockbackLevel = tag.TryGetNumber<int>("ObsidianPunch", out var punch) ? Math.Clamp(punch, 0, 255) : 0;
        PickupItem = tag.TryGetTag<NbtCompound>("item", out var item) ? item.ItemFromNbt() : null;
        Weapon = tag.TryGetTag<NbtCompound>("weapon", out var weapon) ? weapon.ItemFromNbt() : null;
        BoundingBox = Dimension.CreateBBFromPosition(Position);
    }
}

internal enum ArrowPickup : byte { Disallowed, Allowed, CreativeOnly }

[MinecraftEntity("minecraft:spectral_arrow")]
public sealed partial class SpectralArrow : Arrow
{
    public SpectralArrow()
    {
        Type = EntityType.SpectralArrow;
        Effect = (int)PotionEffect.Glowing - 1;
        EffectDuration = 200;
    }
}
