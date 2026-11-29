using Obsidian.API.AI;
using Obsidian.Entities.AI;
using Obsidian.WorldData;

namespace Obsidian.Entities;

[MinecraftEntity("minecraft:enderman")]
public sealed partial class Enderman : PathfinderMob
{
    internal override float GetWalkTargetValue(Vector position) =>
        0;

    public IBlock? CarriedBlock { get; set; }
    internal long AngerTicks { get; set; }
    internal Guid AngryAt { get; set; }
    private Guid staringAt;
    private int stareTicks;
    private int chaseTicks;
    private bool staring;
    public Enderman() => Type = EntityType.Enderman;
    protected override bool UsesAi => true;
    internal override bool Hostile => true;
    protected override bool WaterSensitive => true;
    protected override string? SoundName => "enderman";
    protected override SoundCategory MobSoundCategory => SoundCategory.Hostile;
    protected override int GetExperienceReward() => 5;

    protected override void ConfigureAi(IAiBuilder ai)
    {
        ai.Goals.Add(1, "minecraft:enderman_stare", new EndermanStareGoal(this));
        ai.Goals.Add(2, "minecraft:melee_attack", new MeleeAttackGoal(this));
        ai.Goals.Add(7, "minecraft:water_avoiding_random_stroll", new WaterAvoidingRandomStrollGoal(this, 1, 0));
        ai.Goals.Add(8, "minecraft:look_at_player", new LookAtPlayerGoal(this, 8));
        ai.Goals.Add(9, "minecraft:random_look_around", new RandomLookAroundGoal(this));
        ai.TargetGoals.Add(
            3,
            "minecraft:nearest_attackable_target",
            new NearestAttackableTargetGoal(this, target => target.Type == EntityType.Endermite));
    }

    internal bool IsStaring(IPlayer player)
    {
        if (player.Inventory.GetItem(5)?.Is(ItemsRegistry.CarvedPumpkin) == true || !IsValidTarget(player))
            return false;
        var direction = EyePosition - (player.Position + new VectorD(0, (float)(player.HeadY - player.Position.Y), 0));
        var distance = direction.Magnitude;
        if (distance < 0.001f)
            return false;
        direction /= distance;
        var look = player.GetLookDirection();
        return look.X * direction.X + look.Y * direction.Y + look.Z * direction.Z > 1 - 0.025f / distance && CanSee(player);
    }

    protected override async ValueTask TickMobAsync()
    {
        if (MobBitMask.HasFlag(MobBitmask.NoAi))
            return;

        var level = Level;
        if (InWater || Terrain.IsRainingAt((Vector)Position.Floor()))
            TryTeleport();
        if (AttackTarget is { } invalid && !IsValidTarget(invalid))
            AttackTarget = null;

        // A handler cancelling the forgetting keeps the enderman after its target, still aggressive.
        if (AngerTicks > 0 && --AngerTicks == 0 && await ChangeTargetAsync(null, TargetReason.Forgotten))
        {
            AngryAt = Guid.Empty;
            staringAt = Guid.Empty;
            SetAggressive(false);
        }

        if (AttackTarget == null && AngerTicks > 0)
        {
            var angryAt = Level.GetPlayersInRange(Position, FollowRange)
                .FirstOrDefault(player => player.Uuid == AngryAt && IsValidTarget(player));
            if (angryAt is not null)
                await ChangeTargetAsync(angryAt, TargetReason.Provoked);
        }

        if (AttackTarget == null)
        {
            var player = Level.GetPlayersInRange(Position, FollowRange).Where(IsStaring)
                .MinBy(player => (player.Position - Position).MagnitudeSquared());
            if (player == null)
            {
                stareTicks = 0;
                staringAt = Guid.Empty;
            }
            else
            {
                if (staringAt != player.Uuid)
                {
                    staringAt = player.Uuid;
                    stareTicks = 0;
                }
                LookControl.LookAt(player);
                if (++stareTicks >= 5)
                {
                    // Drawn before the event, so a handler leaves the enderman's random as it was. Cancelled, the
                    // enderman doesn't get angry, and a player still staring provokes it again next tick.
                    var anger = Random.Next(400, 800);
                    if (await ChangeTargetAsync(player, TargetReason.Provoked))
                    {
                        AngryAt = player.Uuid;
                        AngerTicks = anger;
                        SetAggressive(true);
                        PlayMobSound("stare");
                    }
                }
            }
        }

        // A handler of a target event above may have killed the enderman or moved it; then it doesn't teleport or
        // move blocks here.
        if (!Alive || IsRemoved || !ReferenceEquals(Level, level))
            return;

        var nowStaring = AttackTarget is IPlayer target && IsStaring(target);
        if (nowStaring != staring)
        {
            staring = nowStaring;
            SynchronizeMetadata();
        }
        if (AttackTarget is { } enemy)
        {
            if (staring && (enemy.Position - Position).MagnitudeSquared() < 16)
            {
                TryTeleport();
            }
            else if (!staring && (enemy.Position - Position).MagnitudeSquared() > 256 && ++chaseTicks >= 30)
            {
                chaseTicks = 0;
                TryTeleport(enemy.Position);
            }
        }
        if (!Level.LevelData.GetBooleanRule("mob_griefing"))
            return;
        if (CarriedBlock == null && Random.Next(20) == 0)
        {
            var point = (Vector)(Position + new VectorD(Random.Next(-2, 3), Random.Next(2), Random.Next(-2, 3))).Floor();
            var block = Terrain.GetBlock(point);
            if (block != null && TagsRegistry.Block.EndermanHoldable.Entries.Contains(block.RegistryId) &&
                Terrain.HasLineOfSight(EyePosition, (VectorD)point + 0.5f))
            {
                CarriedBlock = block;
                await Level.SetBlockAsync(point, BlocksRegistry.Air, true);
                SynchronizeMetadata();
            }
        }
        else if (CarriedBlock is { } carried && Random.Next(2000) == 0)
        {
            var point = (Vector)(Position + new VectorD(Random.Next(-1, 2), Random.Next(2), Random.Next(-1, 2))).Floor();
            if (Terrain.GetBlock(point)?.IsAir == true && Terrain.GetBlock(new Vector(point.X, point.Y - 1, point.Z)) is { } floor &&
                BlockCollisionShapes.Get(floor).Count > 0 && !Level.GetEntitiesInRange((VectorD)point + 0.5f, 2)
                    .Any(entity => MobTerrain.Overlaps(entity.Dimension.CreateBBFromPosition(entity.Position),
                        new BoundingBox((VectorD)point, (VectorD)point + 1))))
            {
                await Level.SetBlockAsync(point, carried, true);
                CarriedBlock = null;
                SynchronizeMetadata();
            }
        }
    }

    internal bool TryAvoidProjectile()
    {
        for (var attempt = 0; attempt < 64; attempt++)
        {
            if (TryTeleport())
                return true;
        }

        return false;
    }

    internal bool TryTeleport(VectorD? towards = null)
    {
        if (Level is not AbstractLevel level || !Alive)
            return false;
        var destination = towards is { } target ? target + new VectorD(Random.Next(-8, 9), Random.Next(-8, 9), Random.Next(-8, 9)) :
            Position + new VectorD(Random.Next(-32, 33), Random.Next(-32, 33), Random.Next(-32, 33));
        var point = (Vector)destination.Floor();
        if (point.Y < level.MinY || point.Y >= level.MinY + level.Height)
            return false;
        while (point.Y > level.MinY && Terrain.GetBlock(new Vector(point.X, point.Y - 1, point.Z)) is { } floor &&
            BlockCollisionShapes.Get(floor).Count == 0 && !floor.IsLiquid)
        {
            point.Y--;
        }

        var support = Terrain.GetBlock(new Vector(point.X, point.Y - 1, point.Z));
        destination = new VectorD(point.X + 0.5f, point.Y, point.Z + 0.5f);
        if (support == null || support.IsLiquid || BlockCollisionShapes.Get(support).Count == 0 ||
            Terrain.GetBlock(point) is not { IsLiquid: false } ||
            Enumerable.Range(0, (int)MathF.Ceiling(Dimension.Height)).Any(height =>
                Terrain.GetBlock(new Vector(point.X, point.Y + height, point.Z)) is not { IsLiquid: false }) || !Terrain.IsFree(Dimension.CreateBBFromPosition(destination)) ||
            !level.TryMoveEntity(this, Position, destination))
        {
            return false;
        }

        PlayMobSound("teleport");
        CompleteTeleport(destination);
        PlayMobSound("teleport");
        return true;
    }

    protected override async ValueTask OnHurtAsync(IEntity source)
    {
        if (ReferenceEquals(source, this))
        {
            TryTeleport();
            return;
        }

        if (!IsValidTarget(source))
            return;

        // Drawn before the event, so a handler cancelling it leaves the enderman's random as it was.
        var anger = Random.Next(400, 800);
        if (!await ChangeTargetAsync(source, TargetReason.HurtBy))
            return;

        AngryAt = source.Uuid;
        AngerTicks = anger;
        SetAggressive(true);
    }

    protected override ValueTask OnDeathAsync(IEntity source)
    {
        this.DropVanillaLoot(source);

        // The carried block drops as its item, a plugin block's too if it has one.
        if (CarriedBlock is { } carried && BlocksRegistry.TryGetItem(carried, out var item))
        {
            DropItem(item, 1);
        }

        return default;
    }

    public override void Write(INetStreamWriter writer)
    {
        base.Write(writer);
        writer.WriteEntityMetadataType(16, EntityMetadataType.OptionalBlockState);
        writer.WriteVarInt(CarriedBlock == null ? 0 : CarriedBlock.GetHashCode() + 1);
        writer.WriteEntityMetadataType(17, EntityMetadataType.Boolean);
        writer.WriteBoolean(AngerTicks > 0);
        writer.WriteEntityMetadataType(18, EntityMetadataType.Boolean);
        writer.WriteBoolean(staring);
    }
}

internal sealed class EndermanStareGoal(Enderman enderman) : Goal
{
    public override GoalControls Controls => GoalControls.Move | GoalControls.Jump;
    public override bool CanStart() => enderman.AttackTarget is IPlayer player && enderman.IsStaring(player);

    public override ValueTask StartAsync()
    {
        ((Navigator)enderman.Navigator!).Stop();
        enderman.MoveControl.Stop();
        return default;
}
}
