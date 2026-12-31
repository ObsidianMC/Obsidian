using Microsoft.Extensions.Logging;
using Obsidian.API.Inventory;
using Obsidian.API.Inventory.DataComponents;
using Obsidian.API.Events;
using Obsidian.Entities.AI;
using Obsidian.Net.Packets;
using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.WorldData;
using System.Text.Json;

namespace Obsidian.Entities;

public partial class PlayerBase
{
    // How far a sound at full volume is heard, in blocks.
    private const double SoundRange = 16;

    private int damageCooldown;

    /// <summary>The ticks left in which only a stronger hit hurts the player, which each player tick counts down.</summary>
    internal int DamageCooldown
    {
        get => damageCooldown;
        set => damageCooldown = value;
    }

    private float lastIncomingDamage;
    private int attackTicks = 1000;
    private Item? lastAttackItem;
    private VectorD? combatPosition;
    internal VectorD CombatMotion { get; private set; }
    private int shieldCooldown;
    private readonly Dictionary<string, int> itemCooldowns = [];
    private readonly ItemStack?[] sentEquipment = new ItemStack?[6];

    internal static (string Group, int Ticks)? GetUseCooldown(ItemStack? item)
    {
        if (item == null || item.RemoveComponents.Contains(DataComponentType.UseCooldown))
            return null;

        if (item.GetComponent<UseCooldownDataComponent>(DataComponentType.UseCooldown) is { } custom)
        {
            var customTicks = float.IsFinite(custom.Seconds) ? Math.Max(0, (int)Math.Floor(custom.Seconds * 20f)) : 0;
            return (string.IsNullOrEmpty(custom.CooldownGroup) ? item.Holder.UnlocalizedName : custom.CooldownGroup, customTicks);
        }

        var defaults = CombatItems.Component(item, "use_cooldown");
        if (defaults.ValueKind != JsonValueKind.Object)
            return null;

        var seconds = CombatItems.Number(defaults, "seconds");
        var ticks = float.IsFinite(seconds) ? Math.Max(0, (int)Math.Floor(seconds * 20f)) : 0;
        var group = defaults.TryGetProperty("cooldown_group", out var prop) && prop.GetString() is { Length: > 0 } name
            ? name
            : item.Holder.UnlocalizedName;
        return (group, ticks);
    }

    internal bool IsOnCooldown(ItemStack? item) =>
        GetUseCooldown(item) is (var group, _) && this.itemCooldowns.TryGetValue(group, out var remaining) && remaining > 0;

    internal async ValueTask StartItemCooldownAsync(ItemStack? item)
    {
        if (GetUseCooldown(item) is not (var group, var ticks) || ticks <= 0)
            return;

        this.itemCooldowns[group] = ticks;
        await this.QueuePacketAsync(new CooldownPacket
        {
            CooldownGroup = group,
            CooldownTicks = ticks
        });
    }

    private protected override bool IsDamageImmune =>
        Respawning
        || GameMode is GameMode.Creative or GameMode.Spectator
        || Abilities.HasFlag(PlayerAbility.Invulnerable);

    public override ValueTask DamageAsync(IEntity source, float amount = 1)
        => DamageCombatAsync(source, amount, ReferenceEquals(source, this) ? CombatDamageKind.Magic : CombatDamageKind.Melee);

    internal override async ValueTask DamageCombatAsync(
        IEntity? source,
        float amount,
        CombatDamageKind kind,
        ItemStack? weapon = null,
        IEntity? directSource = null,
        VectorD? sourcePosition = null,
        HitResult? result = null)
    {
        source ??= this;

        // The level the hit is dealt in: it lands there or nowhere, as the player may travel while the hit awaits.
        var level = Level;
        if (!float.IsFinite(amount) || amount <= 0 || !Alive || source.Level != level || IsDamageImmune)
            return;

        var fire = kind is CombatDamageKind.Fire or CombatDamageKind.FireContact
            or CombatDamageKind.Campfire or CombatDamageKind.HotFloor;
        if (fire && HasPotionEffect((int)PotionEffect.FireResistance - 1))
            return;

        var incomingFrom = sourcePosition ?? (directSource ?? source).Position;
        if (await TryBlockDamageAsync(source, amount, kind, weapon, incomingFrom) is ItemStack shield)
        {
            if (!TryCommitBlockedHit(level, source))
                return;

            // A shield the hit broke makes no block sound: clients are told of the damage instead.
            if (shield.Count > 0)
                PlayShieldBlockSound(level);
            else
                QueueDamageEvent(source, directSource, kind, sourcePosition);

            PlayHurtSounds(level, kind, dying: false);
            return;
        }

        // A hit the player travelled away from while it was being blocked changes nothing.
        if (!IsStillHitIn(level, source))
            return;

        var incoming = amount;
        if (PastHurtCooldown(incoming) is not float gettingThrough)
            return;

        var armored = kind is CombatDamageKind.Melee or CombatDamageKind.Projectile or CombatDamageKind.Explosion
            or CombatDamageKind.FireContact or CombatDamageKind.Campfire or CombatDamageKind.HotFloor
            or CombatDamageKind.Cactus or CombatDamageKind.SweetBerryBush
            or CombatDamageKind.Lightning or CombatDamageKind.Thorns or CombatDamageKind.FallingStalactite;
        var armor = 0f;
        var toughness = 0f;
        if (armored)
        {
            // Worn items' armour is in the attributes' modifiers. Like vanilla, the armour wears before protection
            // reduces the hit, so the wear comes before the commit; the rest of the hit follows it. It wears by what
            // the cooldown lets through (LivingEntity.hurtServer calls actuallyHurt with damage - lastHurt).
            UpdateEquipmentAttributes();
            armor = (float)Math.Floor(GetAttributeValueDouble("minecraft:armor"));
            toughness = GetAttributeValue("minecraft:armor_toughness");
            for (var slot = 5; slot <= 8; slot++)
                await DamageInventoryItemAsync(slot, Math.Max(1, (int)(gettingThrough / 4)), true);
        }

        // The hit as it commits: another hit may have landed while the armour wore, or beside it on another thread,
        // which the cooldown then counts first, and the player may have taken Fire Resistance meanwhile.
        var freshHit = false;
        var absorbed = 0f;
        float? Settle()
        {
            if (fire && HasPotionEffect((int)PotionEffect.FireResistance - 1))
                return null;

            freshHit = damageCooldown <= 0;
            if (PastHurtCooldown(incoming) is not float cooled)
                return null;

            var taken = cooled;
            if (armored)
            {
                taken = CombatItems.ReduceArmor(taken, armor, toughness,
                    1 - 0.15f * CombatItems.EnchantmentLevel(weapon, EnchantmentsRegistry.Breach));
            }
            taken = CombatEffects.Protect(this, taken, kind);
            absorbed = Math.Min(Absorption, taken);
            if (freshHit)
            {
                damageCooldown = 10;
                HurtTime = 10;
            }
            lastIncomingDamage = incoming;
            Absorption -= absorbed;
            amount = taken - absorbed;
            return amount;
        }

        var previousHealth = Health;
        if (!TryCommitDamage(level, source, Settle, out var healthTaken, out var dying))
            return;

        AcceptedDamageCount++;
        if (result is not null)
            result.Accepted = true;
        LastDamageKind = kind;
        if (absorbed > 0)
            SyncFoodMetadata();

        // Player.actuallyHurt publishes the damage vibration with the health change, before the hit's effects.
        if (healthTaken)
        {
            if (level is AbstractLevel events)
                events.EmitGameEvent(MobGameEvent.EntityDamage, Position, this);

            if (!ReferenceEquals(source, this))
                Wolf.AlertOwnedWolves(this, source);

            // Vanilla's sonic_boom damage type has no exhaustion.
            if (kind != CombatDamageKind.SonicBoom)
                AddExhaustion(0.1f);

            await QueuePacketAsync(new SetHealthPacket(Math.Max(0, Health), FoodLevel, FoodSaturationLevel));
        }

        if (freshHit)
            this.QueueDamageEvent(source, directSource, kind, sourcePosition);

        // Vanilla's hurtServer knocks back only for a hit that took full damage, not for a stronger one that adds the
        // difference inside the cooldown. A player's own projectile, turned back at them, knocks like any other.
        var selfInflicted = ReferenceEquals(directSource ?? source, this);
        var knocksBack = kind is CombatDamageKind.Melee or CombatDamageKind.Projectile or CombatDamageKind.SonicBoom;
        if (freshHit && knocksBack && !selfInflicted)
        {
            // Vanilla's LivingEntity.dealDefaultKnockback: a projectile knocks along its own flight
            // (Projectile.calculateHorizontalHurtKnockbackDirection), anything else away from where it is. Straight
            // down or from the same spot, LivingEntity.knockback rolls a direction from the player's random.
            var projectile = kind == CombatDamageKind.Projectile ? directSource as Entity : null;
            var direction = projectile?.Motion ?? Position - source.Position;
            CombatEffects.Knockback(this, direction, 0.4f, this.ContactRandom);
        }

        this.RecordProgressDamage(source, amount, previousHealth);

        // LivingEntity.hurtServer gates the hurt animation and sound on the fresh hit as well.
        if (freshHit)
        {
            if (healthTaken)
                SendHurtAnimation(level, source);

            PlayHurtSounds(level, kind, dying);
        }

        // ServerPlayer.die publishes the death vibration and drops only after the death sound.
        if (dying)
        {
            if (level is AbstractLevel events)
                events.EmitGameEvent(MobGameEvent.EntityDie, Position, this);

            await KillAsync(source, ChatMessage.Simple("You died xd"));
        }
    }

    // Vanilla's hurtServer goes on with a hit a shield took all of as a hit of no damage: a fresh one starts the hurt
    // cooldown, and one inside the cooldown is dropped there. Returns whether it was a fresh one.
    private bool TryCommitBlockedHit(ILevel level, IEntity source)
    {
        float? Settle()
        {
            if (damageCooldown > 0)
                return null;

            damageCooldown = 10;
            HurtTime = 10;
            lastIncomingDamage = 0;
            return 0;
        }

        return TryCommitDamage(level, source, Settle, out _);
    }

    // Vanilla's hurt sounds for a fresh hit: the player's death sound for a hit that kills them, its hurt sound
    // otherwise, then the thorns sound for a thorns hit.
    private void PlayHurtSounds(ILevel level, CombatDamageKind kind, bool dying)
    {
        var voice = dying ? "minecraft:entity.player.death" : HurtSound(kind);
        PlayPlayerSound(level, voice, EntityId);

        // LivingEntity.playSecondaryHurtSound plays it with no player left out, so the victim hears it too.
        if (kind == CombatDamageKind.Thorns)
            PlayPlayerSound(level, "minecraft:enchant.thorns.hit", excludedId: null);
    }

    // A sound at the player for those nearer than 16 blocks, vanilla's SoundEvent.getRange at full volume, seeded from
    // the level's stream whoever hears it. The player's voice leaves the player out, like Player.playSound: their own
    // client plays it. Player.getVoicePitch is fixed at 1, so nothing is drawn for the pitch.
    private void PlayPlayerSound(ILevel level, string sound, int? excludedId)
    {
        if (level is not AbstractLevel sounds)
            return;

        var packet = new SoundPacket
        {
            SoundLocation = sound,
            SoundPosition = new SoundPosition(Position.X, Position.Y, Position.Z),
            Category = SoundCategory.Players,
            Volume = 1,
            Pitch = 1,
            Seed = sounds.NextSoundSeed()
        };

        var position = Position;
        var unhearing = level.GetPlayersInRange(position, sounds.Configuration.EntityBroadcastRangePercentage)
            .Where(player => player.EntityId == excludedId
                || (player.Position - position).MagnitudeSquared() >= SoundRange * SoundRange)
            .Select(player => player.EntityId)
            .ToArray();
        PacketBroadcaster.QueuePacketToLevelInRange(level, position, packet, unhearing);
    }

    // The sound of each damage type's effects, as Player.getHurtSound reads it: thorns hurts like any other hit.
    private static string HurtSound(CombatDamageKind kind) => kind switch
    {
        CombatDamageKind.Fire or CombatDamageKind.FireContact or CombatDamageKind.HotFloor or CombatDamageKind.Campfire
            => "minecraft:entity.player.hurt_on_fire",
        CombatDamageKind.Drowning => "minecraft:entity.player.hurt_drown",
        CombatDamageKind.SweetBerryBush => "minecraft:entity.player.hurt_sweet_berry_bush",
        CombatDamageKind.Freezing => "minecraft:entity.player.hurt_freeze",
        _ => "minecraft:entity.player.hurt"
    };

    // What's left of a hit of incoming damage after the hurt cooldown, or null when the cooldown takes all of it.
    private float? PastHurtCooldown(float incoming)
    {
        if (damageCooldown <= 0)
            return incoming;

        return incoming > lastIncomingDamage ? incoming - lastIncomingDamage : null;
    }

    // Vanilla's damage types for each kind, so clients play the hurt sound of the damage the player took.
    private static readonly IReadOnlyDictionary<CombatDamageKind, string> DamageTypeNames = new Dictionary<CombatDamageKind, string>
    {
        [CombatDamageKind.Melee] = "minecraft:player_attack",
        [CombatDamageKind.Projectile] = "minecraft:arrow",
        [CombatDamageKind.Fall] = "minecraft:fall",
        [CombatDamageKind.Fire] = "minecraft:on_fire",
        [CombatDamageKind.FireContact] = "minecraft:in_fire",
        [CombatDamageKind.HotFloor] = "minecraft:hot_floor",
        [CombatDamageKind.Campfire] = "minecraft:campfire",
        [CombatDamageKind.Cactus] = "minecraft:cactus",
        [CombatDamageKind.Explosion] = "minecraft:explosion",
        [CombatDamageKind.Magic] = "minecraft:magic",
        [CombatDamageKind.Starvation] = "minecraft:starve",
        [CombatDamageKind.Void] = "minecraft:out_of_world",
        [CombatDamageKind.SonicBoom] = "minecraft:sonic_boom",
        [CombatDamageKind.Suffocation] = "minecraft:in_wall",
        [CombatDamageKind.Freezing] = "minecraft:freeze",
        [CombatDamageKind.Thorns] = "minecraft:thorns",
        [CombatDamageKind.Drowning] = "minecraft:drown",
        [CombatDamageKind.FallingStalactite] = "minecraft:falling_stalactite",
        [CombatDamageKind.SweetBerryBush] = "minecraft:sweet_berry_bush",
        [CombatDamageKind.Lightning] = "minecraft:lightning_bolt",
    };

    private void QueueDamageEvent(IEntity source, IEntity? directSource, CombatDamageKind kind, VectorD? sourcePosition)
    {
        // Like vanilla's sources without an entity (falls), a player hurting themselves names no cause. One hit by
        // their own projectile is named as its cause. An attacker who strikes with nothing between is also what hit.
        var hitter = directSource ?? source;
        var harmsSelf = ReferenceEquals(hitter, this);
        var cause = harmsSelf ? (int?)null : source.EntityId;
        var direct = harmsSelf ? (int?)null : hitter.EntityId;
        var type = kind switch
        {
            CombatDamageKind.Projectile => "minecraft:" + Mob.ProjectileDamageType(source, directSource),
            CombatDamageKind.Melee when source is Bee => "minecraft:sting",
            CombatDamageKind.Melee when source is not IPlayer => "minecraft:mob_attack",
            _ => DamageTypeNames[kind]
        };
        PacketBroadcaster.QueuePacketToLevelInRange(Level, Position, new DamageEventPacket(
            EntityId, type, cause, direct, sourcePosition));
    }

    /// <summary>
    /// Damages a slot under the click lock. Delayed operations supply the original stack as <paramref name="expected"/>
    /// so replacing it cannot damage another item; packets are captured under the lock and sent after it.
    /// </summary>
    /// <remarks>
    /// Asked for while plugins' code holds the lock, like an item's inventory tick hurting its holder, it waits until
    /// the lock is let go (see <see cref="DeferredInventoryWork"/>). Either way it wears the stack the slot holds as
    /// it's asked for, not one put there meanwhile.
    /// </remarks>
    ValueTask IPlayer.DamageInventoryItemAsync(int slot, int amount, bool armor, ItemStack? expected) =>
        this.DamageInventoryItemAsync(slot, amount, armor, expected);

    internal ValueTask DamageInventoryItemAsync(int slot, int amount, bool armor = false, ItemStack? expected = null)
    {
        if ((expected ?? this.Inventory.GetItem(slot)) is not ItemStack stack)
            return ValueTask.CompletedTask;

        return DeferredInventoryWork.RunOrDeferAsync(() => this.WearInventoryItemAsync(slot, amount, armor, stack));
    }

    private async ValueTask WearInventoryItemAsync(int slot, int amount, bool armor, ItemStack expected)
    {
        List<ClientboundPacket> updates = [];
        ClickWindowState state;
        bool broke;
        string brokenIdentifier;
        using (await this.Inventory.LockAsync())
        {
            if (this.GameMode == GameMode.Creative
                || this.Inventory.GetItem(slot) is not { Count: > 0 } item
                || !ReferenceEquals(item, expected))
            {
                return;
            }

            brokenIdentifier = item.Holder.UnlocalizedName;
            var previous = item.Damage;
            broke = CombatItems.HurtItem(item, amount, armor);
            if (broke && item.Count == 0)
                this.Inventory.RemoveItem(slot);

            if (!broke && item.Damage == previous)
                return;

            state = ClickWindowState.Of(this);
            this.CaptureInventorySlot(slot, updates);
        }

        await this.WindowSnapshots.SendChangeAsync(this, state, updates);
        if (broke)
            this.PublishBrokenItem(slot, brokenIdentifier);
    }

    /// <summary>
    /// Sends a slot whose item an interaction already wore, and the break of an item it broke. Call it holding no
    /// lock: it reads the open window, which can be a plugin's. A window that throws loses only its own update.
    /// </summary>
    internal async ValueTask PublishInteractionToolWearAsync(int slot, string? brokenIdentifier)
    {
        try
        {
            // The state comes first, so that a change made while the slot is read leaves it behind, and isn't
            // overwritten on the client (see ClickWindowState).
            var state = ClickWindowState.Of(this);
            List<ClientboundPacket> updates = [];
            this.CaptureInventorySlot(slot, updates);
            await this.WindowSnapshots.SendChangeAsync(this, state, updates);
        }
        catch (Exception exception)
        {
            this.Logger.LogWarning(exception, "Could not show a worn item in the open window");
            await this.SyncInventorySlotAsync(slot);
        }

        if (brokenIdentifier is not null)
            this.PublishBrokenItem(slot, brokenIdentifier);
    }

    private void PublishBrokenItem(int slot, string brokenIdentifier)
    {
        this.Statistics.Increment(brokenIdentifier, type: "minecraft:broken");
        var breakEvent = slot switch { 5 => 49, 6 => 50, 7 => 51, 8 => 52, 45 => 48, _ => 47 };
        PacketBroadcaster.QueuePacketToLevel(Level, new EntityEventPacket
        {
            EntityId = EntityId,
            Event = (byte)breakEvent,
        });
    }

    internal ValueTask SyncInventorySlotAsync(int slot) => this.QueuePacketAsync(new ContainerSetSlotPacket
    { ContainerId = 0, Slot = (short)slot, SlotData = Inventory.GetItem(slot), StateId = Inventory.StateId++ });

    // The held item's attack speed is in the attribute's modifiers, brought up to date first.
    internal float AttackCharge
    {
        get
        {
            UpdateEquipmentAttributes();

            var delay = (float)(1 / GetAttributeValueDouble("minecraft:attack_speed") * 20);
            return Math.Clamp((attackTicks + 0.5f) / delay, 0, 1);
        }
    }

    internal bool CanAttack(IEntity target, ItemStack? item = null)
    {
        if (!Alive || Respawning || GameMode == GameMode.Spectator || target.Level != Level || ReferenceEquals(target, this))
            return false;
        var eye = EyePosition(this);
        var range = CombatItems.Component(item ?? GetHeldItem(), "attack_range");
        var reach = range.ValueKind == System.Text.Json.JsonValueKind.Object
            ? CombatItems.Number(range, GameMode == GameMode.Creative ? "max_creative_reach" : "max_reach", 4.5f)
            // Vanilla's AttackRange.defaultFor casts the interaction range to float.
            : GetAttributeValue("minecraft:entity_interaction_range") + (GameMode == GameMode.Creative ? 2 : 0);
        var minimum = CombatItems.Number(range, GameMode == GameMode.Creative ? "min_creative_reach" : "min_reach");
        var bounds = target.Dimension.CreateBBFromPosition(target.Position);
        var nearest = new VectorD(Math.Clamp(eye.X, bounds.Min.X, bounds.Max.X),
            Math.Clamp(eye.Y, bounds.Min.Y, bounds.Max.Y), Math.Clamp(eye.Z, bounds.Min.Z, bounds.Max.Z));
        var distance = (nearest - eye).Magnitude;
        return distance <= reach + 0.3f && distance >= minimum && new MobTerrain(Level).HasLineOfSight(eye, nearest);
    }

    /// <summary>
    /// Starts the attack charge over, as vanilla's <c>resetAttackStrengthTicker</c> does after a hit.
    /// </summary>
    internal void ResetAttackStrength() => attackTicks = 0;

    internal (float Damage, bool Critical) GetAttackDamage(IEntity target)
    {
        var item = GetHeldItem();
        var charge = AttackCharge;
        UpdateEquipmentAttributes();
        var damage = GetAttributeValue("minecraft:attack_damage");
        if (ActivePotionEffects.TryGetValue((int)PotionEffect.Strength - 1, out var strength))
            damage += 3 * (strength.EffectData.Amplifier + 1);
        if (ActivePotionEffects.TryGetValue((int)PotionEffect.Weakness - 1, out var weakness))
            damage -= 4 * (weakness.EffectData.Amplifier + 1);
        damage = Math.Max(0, damage) * (0.2f + charge * charge * 0.8f);
        var critical = charge > 0.9f && FallDistance > 0 && !MovementFlags.HasFlag(MovementFlags.OnGround) &&
            !Sprinting && !Swimming && Vehicle == null && !HasPotionEffect((int)PotionEffect.Blindness - 1) &&
            new MobTerrain(Level).GetBlock((Vector)Position.Floor()) is { } feet && !TagsRegistry.Block.Climbable.Entries.Contains(feet.RegistryId);
        if (critical)
            damage *= 1.5f;
        damage += CombatEffects.DamageBonus(item, target) * charge;
        if (item?.Is(ItemsRegistry.Mace) == true && FallDistance > 1.5f && !FlyingWithElytra)
            damage += CombatItems.SmashBonus(FallDistance) + 0.5f * CombatItems.EnchantmentLevel(item, EnchantmentsRegistry.Density) * FallDistance;
        return (damage, critical);
    }

    public async ValueTask<bool> AttackAsync(IEntity target, bool sneaking = false)
    {
        if (!CanAttack(target))
            return false;
        var attack = new PlayerAttackEntityEventArgs(this, target, Server, sneaking);
        (attack.Damage, attack.IsCrit) = GetAttackDamage(target);
        await Server.EventDispatcher.ExecuteEventAsync(attack);
        return !attack.IsCancelled;
    }

    public ValueTask<bool> InteractAsync(IEntity target, InteractionHand hand = InteractionHand.MainHand,
        bool sneaking = false) => InteractAsync(target, hand, null, sneaking);

    // Resolve the packet's entity or dragon part by id. InteractAsync checks reach against its actual hitbox.
    internal IEntity? FindInteractionTarget(int entityId)
    {
        if (entityId == EntityId)
            return null;

        var level = Level;
        if (level is AbstractLevel host && this is Player viewer
            && viewer.TrackedEntities.TryGetValue(entityId, out var uuid))
        {
            // Removal updates regional membership and the UUID index under the transfer lock.
            using var ownership = host.TransferLock.Enter();
            if (ReferenceEquals(Level, host) && host.FindEntity(uuid) is IEntity tracked
                && tracked.EntityId == entityId && ReferenceEquals(tracked.Level, host))
            {
                return tracked;
            }
        }

        UpdateEquipmentAttributes();
        var reach = BufferedInteractionRange();
        var eye = EyePosition(this);
        // A player scaled to 16 has a horizontal hitbox diagonal of under 14 blocks.
        var player = level.GetPlayersInRange(eye, (float)(reach + 7))
            .FirstOrDefault(candidate => candidate.EntityId == entityId);
        if (player is not null)
            return player;

        // Even a size-127 slime at the maximum scale has a half-width under 136. This also covers
        // the offset from a dragon's registered position to any of its parts.
        var radius = reach + 136;
        if (level is not AbstractLevel concrete)
            return level.GetEntitiesInRange(eye, (float)radius).FirstOrDefault(entity => entity.EntityId == entityId);

        // Probe only regions whose entity centers could reach this click. Their dictionaries also hold plugin IEntities.
        var margin = new VectorD(radius, 0, radius);
        var (minX, minZ) = Region.ChunkOf(eye - margin);
        var (maxX, maxZ) = Region.ChunkOf(eye + margin);
        for (var x = minX >> Region.CubicRegionSizeShift; x <= maxX >> Region.CubicRegionSizeShift; x++)
        {
            for (var z = minZ >> Region.CubicRegionSizeShift; z <= maxZ >> Region.CubicRegionSizeShift; z++)
            {
                var region = concrete.GetRegionForChunk(x << Region.CubicRegionSizeShift, z << Region.CubicRegionSizeShift);
                if (region is null)
                    continue;
                if (region.Entities.TryGetValue(entityId, out var entity))
                    return entity;

                // Dragon parts occupy the eight IDs after their parent.
                for (var offset = 1; offset <= 8; offset++)
                {
                    if (region.Entities.TryGetValue(entityId - offset, out var parent) && parent is EnderDragon dragon)
                        return dragon.Parts.FirstOrDefault(part => part.EntityId == entityId);
                }
            }
        }

        return null;
    }

    /// <param name="location">Where on <paramref name="target"/> the client clicked, relative to its position.</param>
    internal async ValueTask<bool> InteractAsync(IEntity target, InteractionHand hand, VectorF? location, bool sneaking)
    {
        if (!Alive || Respawning || target.Level != Level)
            return false;

        UpdateEquipmentAttributes();
        var bounds = target is Entity entity ? entity.CurrentBox : target.BoundingBox;
        if (!CanPick(bounds, BufferedInteractionRange()))
            return false;

        // Vanilla's ArmorStand.interact emits only its equip and unequip events (armor_stand_use.json), and a mob's
        // interaction emits its event once it used the click (see MainEventHandler.InteractWithEntityAsync).
        if (Level is AbstractLevel events && target is not ArmorStand and not Mob { HasAi: true })
            events.EmitGameEvent(MobGameEvent.EntityInteract, target.Position, this);
        var interaction = location is { } at
            ? new EntityInteractEventArgs(this, target, Server, hand, at, sneaking)
            : new EntityInteractEventArgs(this, target, Server, hand, sneaking);
        await Server.EventDispatcher.ExecuteEventAsync(interaction);
        return !interaction.IsCancelled;
    }

    /// <summary>
    /// Vanilla's <c>isWithinEntityInteractionRange</c>: whether the entity is less than the player's reach and
    /// <paramref name="buffer"/> from their eyes.
    /// </summary>
    internal bool CanReach(Entity entity, double buffer) =>
        CanPick(entity.CurrentBox, BufferedInteractionRange(buffer));

    private double BufferedInteractionRange(double buffer = 3)
    {
        // Creative adds to the attribute before any multiplying modifiers are applied.
        var reach = GameMode == GameMode.Creative
            ? GetInteractionRange("minecraft:entity_interaction_range", 2, 3)
            : GetAttributeValueDouble("minecraft:entity_interaction_range");
        return reach + buffer;
    }

    internal async ValueTask ResolveAttackAsync(PlayerAttackEntityEventArgs attack)
    {
        var target = attack.Entity;
        var damage = attack.Damage;
        var critical = attack.IsCrit;
        var item = attack.Weapon ?? GetHeldItem();
        if (!attack.ChargeAttack && !attack.PiercingAttack)
            (damage, critical) = GetAttackDamage(target);
        var slot = attack.WeaponSlot >= 0 ? attack.WeaponSlot : CurrentHeldItemSlot;
        if (!CanAttack(target, item) || !ReferenceEquals(Inventory.GetItem(slot), item) ||
            !attack.ChargeAttack && (damage <= 0 || !attack.PiercingAttack && item?.Holder.UnlocalizedName.EndsWith("_spear", StringComparison.Ordinal) == true && AttackCharge < 1))
        {
            return;
        }

        if (attack.ChargeAttack && target is Living chargedTarget)
        {
            if (attack.ChargeKnockback)
                CombatEffects.Knockback(chargedTarget, chargedTarget.Position - Position, 0.4f);
            if (attack.ChargeDismount && chargedTarget is IPlayer)
                chargedTarget.LeaveVehicle();
            if (attack.ChargeDismount && chargedTarget is Mob mob)
                mob.EjectPassengers();
        }
        if (damage <= 0)
            return;
        var charged = AttackCharge > 0.9f;
        var smashDistance = item?.Is(ItemsRegistry.Mace) == true && FallDistance > 1.5f && !FlyingWithElytra
            ? FallDistance
            : 0;
        if (!attack.PiercingAttack && !attack.ChargeAttack)
            attackTicks = 0;
        var health = target.Health;
        var accepted = (target as Living)?.AcceptedDamageCount;
        if (target is Living living)
            await living.DamageCombatAsync(this, damage, CombatDamageKind.Melee, item);
        else
            await target.DamageAsync(this, damage);
        if (target.Health >= health && (target is not Living hit || hit.AcceptedDamageCount == accepted))
            return;
        AddExhaustion(0.1f);
        if (target is Living victim)
        {
            var knockback = CombatItems.EnchantmentLevel(item, EnchantmentsRegistry.Knockback) + (charged && Sprinting ? 1 : 0);
            if (knockback > 0)
                CombatEffects.Knockback(victim, target.Position - Position, knockback * 0.5f);
            await CombatEffects.PostAttackAsync(this, victim, item);
            Wolf.AlertOwnedWolves(this, target);
            if (smashDistance > 0)
            {
                FallDistance = 0;
                foreach (var neighbor in Level.GetEntitiesInRange(target.Position, 3.5f).OfType<Living>())
                {
                    if (!ReferenceEquals(neighbor, this) && !ReferenceEquals(neighbor, target))
                    {
                        CombatEffects.Knockback(neighbor, neighbor.Position - target.Position,
                            (float)(3.5 - (neighbor.Position - target.Position).Magnitude) * (smashDistance > 5 ? 5 : 1));
                    }
                }

                var wind = CombatItems.EnchantmentLevel(item, EnchantmentsRegistry.WindBurst);
                if (wind > 0)
                    ApplyImpulse(new VectorD(0, wind switch { 1 => 1.2, 2 => 1.75, _ => 2.2 }, 0));
            }
            else if (charged && !critical && !Sprinting && MovementFlags.HasFlag(MovementFlags.OnGround) &&
                CombatMotion.Magnitude < GetAttributeValue("minecraft:movement_speed") && item?.Holder.UnlocalizedName.EndsWith("_sword", StringComparison.Ordinal) == true)
            {
                var sweeping = CombatItems.EnchantmentLevel(item, EnchantmentsRegistry.SweepingEdge);
                var sweepDamage = 1 + damage * (sweeping / (sweeping + 1f));
                foreach (var neighbor in Level.GetEntitiesInRange(target.Position, 1.5f).OfType<Living>())
                {
                    if (!ReferenceEquals(neighbor, target) && !ReferenceEquals(neighbor, this) && CanAttack(neighbor))
                    {
                        await neighbor.DamageCombatAsync(this, sweepDamage, CombatDamageKind.Melee, item);
                        CombatEffects.Knockback(neighbor, neighbor.Position - Position, 0.4f);
                    }
                }
            }
        }
        var lightWear = attack.ChargeAttack
            || attack.PiercingAttack
            || item?.Holder.UnlocalizedName.EndsWith("_sword", StringComparison.Ordinal) == true
            || item?.Holder.Id is ItemIds.Trident or ItemIds.Mace;
        await DamageInventoryItemAsync(slot, lightWear ? 1 : 2);
    }

    internal void ApplyImpulse(VectorD impulse)
    {
        Motion += impulse;
        PacketBroadcaster.QueuePacketToLevel(Level, new SetEntityMotionPacket { EntityId = EntityId, Velocity = new(Motion.X, Motion.Y, Motion.Z) });
    }

    private async ValueTask UpdateFallAsync(VectorD previous, MovementFlags flags)
    {
        var terrain = new MobTerrain(Level);
        var bounds = Dimension.CreateBBFromPosition(Position);
        // Read before TrackMovementAbilities may end the glide on this landing, as vanilla's updateFallFlying runs first.
        var gliding = FlyingWithElytra;
        var supported = flags.HasFlag(MovementFlags.OnGround)
            && terrain.GetCollisions(new BoundingBox(bounds.Min - new VectorD(0, 0.05, 0), bounds.Max))
                .Any(shape => shape.Max.Y <= Position.Y + 0.001 && shape.Max.Y >= Position.Y - 0.05
                    && shape.Max.X > bounds.Min.X && shape.Min.X < bounds.Max.X
                    && shape.Max.Z > bounds.Min.Z && shape.Min.Z < bounds.Max.Z);

        this.TrackMovementAbilities(flags, supported);

        var feet = terrain.GetBlock((Vector)Position.Floor());
        if (Vehicle != null || Abilities.HasFlag(PlayerAbility.Flying) || GameMode is GameMode.Creative or GameMode.Spectator ||
            HasPotionEffect((int)PotionEffect.Levitation - 1) || HasPotionEffect((int)PotionEffect.SlowFalling - 1) ||
            feet?.RegistryId is BlockIds.Water or BlockIds.Lava or BlockIds.Cobweb or BlockIds.PowderSnow ||
            feet != null && TagsRegistry.Block.Climbable.Entries.Contains(feet.RegistryId))
        {
            FallDistance = 0;
            return;
        }

        // Like vanilla's LivingEntity.updateFallFlying calling Entity.cQ, a glide that isn't descending fast
        // (vertical movement above -0.5 a tick) keeps the fall distance at most 1, so only a real dive counts.
        if (gliding && Position.Y - previous.Y > -0.5 && FallDistance > 1) FallDistance = 1;
        if (previous.Y > Position.Y) FallDistance += (float)(previous.Y - Position.Y);
        if (!supported) return;
        var distance = FallDistance;
        this.RecordLanding(distance);
        if (distance >= 2)
            this.Statistics.Increment("minecraft:fall_one_cm", Centimetres(distance));

        FallDistance = 0;
    }

    private async ValueTask TickCombatAsync()
    {
        if (attackTicks < 1000)
            attackTicks++;
        if (lastAttackItem != GetHeldItem()?.Holder)
        {
            attackTicks = 0;
            lastAttackItem = GetHeldItem()?.Holder;
        }
        TickItemCooldowns();
        CombatMotion = combatPosition is VectorD previous ? Position - previous : VectorD.Zero;
        combatPosition = Position;
        await TickWeaponUseAsync();
        var slots = new[] { (int)CurrentHeldItemSlot, 45, 8, 7, 6, 5 };
        var equipment = new List<Equipment>();
        for (var index = 0; index < slots.Length; index++)
        {
            var item = Inventory.GetItem(slots[index]) ?? ItemStack.Air;
            if (sentEquipment[index] == item && sentEquipment[index]?.Count == item.Count)
                continue;
            sentEquipment[index] = new ItemStack(item, item.Count);
            equipment.Add(new() { Slot = (EquipmentSlot)index, Item = item });
        }
        if (equipment.Count > 0)
            PacketBroadcaster.QueuePacketToLevelInRange(Level, Position, new SetEquipmentPacket { EntityId = EntityId, Equipment = equipment }, EntityId);
    }

    // Counts down the disabled shield and the used items.
    internal void TickItemCooldowns()
    {
        if (shieldCooldown > 0)
            shieldCooldown--;
        if (this.itemCooldowns.Count > 0)
        {
            foreach (var group in this.itemCooldowns.Keys.ToArray())
            {
                if (--this.itemCooldowns[group] <= 0)
                    this.itemCooldowns.Remove(group);
            }
        }
    }

    // Takes an experience orb's experience, at most every other tick, mending items with it first.
    internal async ValueTask<bool> PickUpExperienceAsync(int experience)
    {
        if (Level.LevelData.GameTime - LastExperiencePickupTick < 2)
            return false;

        LastExperiencePickupTick = Level.LevelData.GameTime;
        await GiveExperienceAsync(await RepairWithMendingAsync(experience));
        return true;
    }

    internal async ValueTask<int> RepairWithMendingAsync(int experience)
    {
        while (experience > 0)
        {
            var slots = new[] { (int)CurrentHeldItemSlot, 45, 5, 6, 7, 8 }.Where(slot =>
                Inventory.GetItem(slot) is { Damage: > 0 } item && CombatItems.EnchantmentLevel(item, EnchantmentsRegistry.Mending) > 0).ToArray();
            if (slots.Length == 0)
                break;
            var slot = slots[Globals.Random.Next(slots.Length)];
            var item = Inventory.GetItem(slot)!;
            var repaired = Math.Min(item.Damage, experience * 2);
            item[DataComponentType.Damage] = Obsidian.API.Inventory.DataComponents.ComponentBuilder.Damage with { Value = item.Damage - repaired };
            experience -= repaired / 2;
            await SyncInventorySlotAsync(slot);
        }
        return experience;
    }
}
