using Obsidian.API.AI;
using Obsidian.API.Inventory;
using Obsidian.Entities.AI;
using Obsidian.Nbt;
using Obsidian.Nbt.Interfaces;
using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.WorldData;

namespace Obsidian.Entities;

[MinecraftEntity("minecraft:wither")]
public sealed partial class Wither : BossMob
{
    internal override float GetWalkTargetValue(Vector position) =>
        -WalkLightValue(position);

    private const int SpawnCharge = 220;
    private readonly int[] headTargets = new int[3];
    private readonly long[] nextShot = new long[3];
    private readonly int[] idleShots = new int[2];
    private int invulnerableTicks;
    private int breakBlocksTicks;
    public Wither()
    {
        Type = EntityType.Wither;

        // Vanilla's createNavigation: a flier that doesn't open doors but floats.
        var navigation = NavigationBackend;
        navigation.Kind = NavigationKind.Flying;
        navigation.CanOpenDoors = false;
        navigation.CanFloat = true;
    }

    protected override bool UsesAi => true;
    internal override bool Hostile => true;
    internal override bool FlyingNavigation => true;
    protected override bool TakesFallDamage => false;
    protected override string? SoundName => "wither";
    protected override SoundCategory MobSoundCategory => SoundCategory.Hostile;
    protected override int GetExperienceReward() => 50;
    protected override bool CanUpdateTargetGoals => invulnerableTicks == 0;
    internal bool Armored => Health <= GetAttributeValue("minecraft:generic.max_health") / 2;
    protected override VectorD Travel() => EntityMovement.Move(this);

    protected override ValueTask TickAirSupplyAsync()
    {
        Air = 300;
        return default;
    }

    internal void BeginSpawnCharge()
    {
        invulnerableTicks = SpawnCharge;
        Health = GetAttributeValue("minecraft:generic.max_health") / 3;
        AttackTarget = null;
        TargetGoals.Cancel();
        (Navigator as Navigator)?.Stop();
        for (var head = 0; head < headTargets.Length; head++)
            SetHeadTarget(head, 0);
        SynchronizeMetadata();
    }

    protected override void ConfigureAi(IAiBuilder ai)
    {
        ai.Goals.Add(0, "minecraft:wither_flight", new WitherFlightGoal(this));
        ai.Goals.Add(5, "minecraft:random_stroll", new RandomStrollGoal(this, 1));
        // Vanilla's WitherBoss.registerGoals: HurtByTargetGoal, alerting no one.
        ai.TargetGoals.Add(1, "minecraft:hurt_by_target", new HurtByTargetGoal(this));
        ai.TargetGoals.Add(2, "minecraft:nearest_attackable_target", new NearestAttackableTargetGoal(this, CanAttack));
    }

    private bool CanAttack(IEntity target) => target is Living && IsValidTarget(target) &&
        !IsIn(target, TagsRegistry.EntityType.WitherFriends);

    protected override async ValueTask TickMobAsync()
    {
        if (MobBitMask.HasFlag(MobBitmask.NoAi))
            return;
        Motion = new VectorD(Motion.X, Motion.Y * 0.6, Motion.Z);
        if (invulnerableTicks > 0)
        {
            if (--invulnerableTicks == 0 && Level is AbstractLevel level)
            {
                await level.ExplodeAsync(this, 7);
                PacketBroadcaster.QueuePacketToLevel(Level, new LevelEventPacket(1023, (Vector)Position.Floor(), 0, true));
            }
            if (AiTick % 10 == 0)
                Health = Math.Min(GetAttributeValue("minecraft:generic.max_health"), Health + 10);
            SynchronizeMetadata();
            return;
        }
        var maxHealth = GetAttributeValue("minecraft:generic.max_health");
        if (AiTick % 20 == 0 && Health < maxHealth)
        {
            Health = Math.Min(maxHealth, Health + 1);
            SynchronizeMetadata();
        }

        if (AttackTarget != null && (!CanAttack(AttackTarget) || !CanSee(AttackTarget)))
            AttackTarget = null;
        if (headTargets[0] != (AttackTarget?.EntityId ?? 0))
            nextShot[0] = AiTick + 40;
        SetHeadTarget(0, AttackTarget?.EntityId ?? 0);
        if (AttackTarget is { } main && AiTick >= nextShot[0] && IsInRange(main, 20))
        {
            Shoot(0, main.Position + new VectorD(0, main.Dimension.Height / 2, 0), Random.NextSingle() < 0.001f);
            nextShot[0] = AiTick + 40;
        }
        for (var head = 1; head < 3; head++)
        {
            if (AiTick < nextShot[head])
                continue;
            nextShot[head] = AiTick + Random.Next(10, 20);
            if (Level.LevelData.Difficulty is Difficulty.Normal or Difficulty.Hard && ++idleShots[head - 1] > 15)
            {
                Shoot(head, Position + new VectorD(Random.Next(-10, 11), Random.Next(-5, 6), Random.Next(-10, 11)), true);
                idleShots[head - 1] = 0;
            }
            var target = Level.GetEntitiesInRange(Position, 30).FirstOrDefault(entity => entity.EntityId == headTargets[head]);
            if (target != null && CanAttack(target) && CanSee(target))
            {
                Shoot(head, target.Position + new VectorD(0, target.Dimension.Height / 2, 0), false);
                nextShot[head] = AiTick + Random.Next(40, 60);
                idleShots[head - 1] = 0;
            }
            else
            {
                var choices = Level.GetEntitiesInRange(Position, 20).Where(entity => CanAttack(entity) && CanSee(entity)).ToArray();
                SetHeadTarget(head, choices.Length == 0 ? 0 : choices[Random.Next(choices.Length)].EntityId);
            }
        }
        if (breakBlocksTicks > 0 && --breakBlocksTicks == 0)
            BreakBlocks();
    }

    private void SetHeadTarget(int head, int id)
    {
        if (headTargets[head] == id)
            return;
        headTargets[head] = id;
        SynchronizeMetadata();
    }

    private void Shoot(int head, VectorD target, bool dangerous)
    {
        var angle = (Yaw + (head == 1 ? 0 : 180)) * Math.PI / 180;
        var origin = head == 0 ? Position + new VectorD(0, 3, 0) :
            Position + new VectorD(Math.Cos(angle) * 1.3, 2.2, Math.Sin(angle) * 1.3);
        Level.SpawnEntity(new WitherSkull(this, origin, target - origin, dangerous));
        PlayMobSound("shoot");
    }

    private void BreakBlocks()
    {
        if (!Level.LevelData.GetBooleanRule("mob_griefing"))
            return;
        var position = (Vector)Position.Floor();
        var broken = false;
        for (var x = -1; x <= 1; x++)
        {
            for (var z = -1; z <= 1; z++)
            {
                for (var y = 0; y <= 3; y++)
                {
                    var point = position + new Vector(x, y, z);
                    var block = Terrain.GetBlock(point);
                    if (block == null || block.IsAir || TagsRegistry.Block.WitherImmune.Entries.Contains(block.RegistryId))
                        continue;
                    // Vanilla destroyBlock(pos, true, this): the block's loot drops.
                    Level.DestroyBlock(point, dropItems: true, this);
                    broken = true;
                }
            }
        }
        if (broken)
            PacketBroadcaster.QueuePacketToLevelInRange(Level, Position, new LevelEventPacket(1022, position, 0));
    }

    protected override bool CanTakeDamage(IEntity? source) =>
        invulnerableTicks == 0
        && source?.Type != EntityType.Wither
        && (source is null || !IsIn(source, TagsRegistry.EntityType.WitherFriends))
        && (!Armored || (IncomingDirectSource ?? source)?.Type is not
            (EntityType.Arrow or EntityType.SpectralArrow or EntityType.Trident
                or EntityType.WindCharge or EntityType.BreezeWindCharge));

    protected override ValueTask OnHurtAsync(IEntity source)
    {
        if (breakBlocksTicks == 0)
            breakBlocksTicks = 20;
        for (var head = 0; head < 2; head++)
            idleShots[head] += 3;
        return default;
    }

    protected override ValueTask OnDeathAsync(IEntity source)
    {
        if (Level.LevelData.GetBooleanRule("mob_drops"))
        {
            var star = new ItemEntity
            {
                Level = Level,
                EntityId = Server.GetNextEntityId(),
                Position = Position,
                Item = ItemsRegistry.GetSingleItem(ItemsRegistry.NetherStar)
            };
            star.SetExtendedLifetime();
            Level.SpawnEntity(star);
        }
        return default;
    }

    public override void Write(INetStreamWriter writer)
    {
        base.Write(writer);
        for (byte head = 0; head < 3; head++)
        {
            writer.WriteEntityMetadataType((byte)(16 + head), EntityMetadataType.VarInt);
            writer.WriteVarInt(headTargets[head]);
        }
        writer.WriteEntityMetadataType(19, EntityMetadataType.VarInt);
        writer.WriteVarInt(invulnerableTicks);
    }

    protected override void WriteAdditionalSave(INbtWriter writer)
    {
        writer.WriteInt("Invul", invulnerableTicks);
        writer.WriteInt("ObsidianWitherBreakTicks", breakBlocksTicks);
        writer.WriteArray("ObsidianWitherHeadTimers", nextShot.Select(tick => (int)Math.Clamp(tick - AiTick, 0, int.MaxValue)).ToArray());
        writer.WriteArray("ObsidianWitherIdleShots", idleShots);
    }

    protected override void ReadAdditionalSave(NbtCompound tag)
    {
        invulnerableTicks = Math.Clamp(tag.TryGetNumber<int>("Invul", out var ticks) ? ticks : 0, 0, SpawnCharge);
        breakBlocksTicks = Math.Clamp(tag.GetInt("ObsidianWitherBreakTicks"), 0, 20);
        if (tag.TryGetTag<NbtArray<int>>("ObsidianWitherHeadTimers", out var timers))
        {
            for (var index = 0; index < Math.Min(nextShot.Length, timers.Count); index++)
                nextShot[index] = Math.Max(0, timers[index]);
        }

        if (tag.TryGetTag<NbtArray<int>>("ObsidianWitherIdleShots", out var shots))
        {
            for (var index = 0; index < Math.Min(idleShots.Length, shots.Count); index++)
                idleShots[index] = Math.Max(0, shots[index]);
        }
    }

    private sealed class WitherFlightGoal(Wither mob) : Goal
    {
        public override GoalControls Controls => GoalControls.Move | GoalControls.Look;
        public override bool CanStart() => mob.invulnerableTicks > 0 || mob.AttackTarget != null;
        public override bool TickEveryTick => true;
        public override ValueTask StartAsync()
        {
            ((Navigator)mob.Navigator!).Stop();
            return default;
        }
        public override void Stop() => mob.MoveControl.Stop();

        public override ValueTask TickAsync()
        {
            if (mob.invulnerableTicks > 0)
            {
                mob.MoveControl.Stop();
                return default;
            }
            if (mob.AttackTarget is { } target)
            {
                var delta = target.Position - mob.Position;
                var horizontal = Math.Sqrt(delta.X * delta.X + delta.Z * delta.Z);
                var motion = mob.Motion;
                if (mob.Position.Y < target.Position.Y || !mob.Armored && mob.Position.Y < target.Position.Y + 5)
                {
                    motion.Y = Math.Max(0, motion.Y);
                    motion.Y += 0.3 - motion.Y * 0.6;
                }
                if (horizontal > 3)
                {
                    motion.X += delta.X / horizontal * 0.3 - motion.X * 0.6;
                    motion.Z += delta.Z / horizontal * 0.3 - motion.Z * 0.6;
                }
                mob.Motion = motion;
                mob.MoveControl.Stop();
                mob.LookControl.LookAt(target);
            }
            return default;
        }
    }
}
