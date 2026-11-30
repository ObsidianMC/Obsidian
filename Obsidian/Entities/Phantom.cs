using Obsidian.API.AI;
using Obsidian.Entities.AI;
using Obsidian.Nbt;
using Obsidian.Nbt.Interfaces;
using Obsidian.WorldData;

namespace Obsidian.Entities;

[MinecraftEntity("minecraft:phantom")]
public sealed partial class Phantom : PathfinderMob
{
    private int size;
    internal Vector Anchor { get; set; }
    // Vanilla gives the phantom a ground navigation, which it never uses: its goals steer its move control directly.
    public Phantom()
    {
        Type = EntityType.Phantom;
        NavigationBackend.Kind = AI.NavigationKind.Ground;
    }

    public int Size
    {
        get => size;
        set
        {
            size = Math.Clamp(value, 0, 64);
            TryUpdateAttribute("minecraft:generic.attack_damage", 6 + size);
    }
    }

    protected override float DimensionScale => 1 + 0.15f * Size;
    protected override bool UsesAi => true;
    internal override bool Hostile => true;
    internal override bool FlyingNavigation => true;
    internal override float MovementSpeed => 1;
    protected override bool TakesFallDamage => false;
    protected override string? SoundName => "phantom";
    protected override SoundCategory MobSoundCategory => SoundCategory.Hostile;
    protected override int GetExperienceReward() => 5;
    protected override VectorD Travel() => VolumeMovement.Travel(this, true);

    protected override void FinalizeSpawn()
    {
        Size = 0;
        Anchor = (Vector)Position.Floor() + new Vector(0, 5, 0);
    }

    protected override void ConfigureAi(IAiBuilder ai)
    {
        ai.Goals.Add(1, "minecraft:phantom_flight", new PhantomFlightGoal(this));
        ai.TargetGoals.Add(1, "minecraft:phantom_attack_player_target", new PhantomTargetPlayerGoal(this));
    }

    protected override ValueTask TickMobAsync()
    {
        if (Level.MonstersBurn((Vector)Position.Floor()) &&
            !Level.LevelData.Raining && !InWater && Terrain.GetSkyLight((Vector)EyePosition.Floor()) == 15)
        {
            Ignite(8);
        }

        return default;
    }

    protected override ValueTask OnDeathAsync(IEntity source)
    {
        if (source is IPlayer)
            DropItem(ItemsRegistry.PhantomMembrane, Random.Next(2));
        return default;
    }

    public override void Write(INetStreamWriter writer)
    {
        base.Write(writer);
        writer.WriteEntityMetadataType(16, EntityMetadataType.VarInt);
        writer.WriteVarInt(Size);
    }

    protected override void WriteAdditionalSave(INbtWriter writer)
    {
        writer.WriteInt("size", Size);
        writer.WriteArray("anchor_pos", new[] { Anchor.X, Anchor.Y, Anchor.Z });
    }

    protected override void ReadAdditionalSave(NbtCompound tag)
    {
        Size = tag.TryGetNumber<int>("size", out var saved) ? saved : 0;
        if (tag.TryGetTag<NbtArray<int>>("anchor_pos", out var anchor) && anchor.Count == 3)
        {
            var coordinates = anchor.GetArray();
            Anchor = new Vector(coordinates[0], coordinates[1], coordinates[2]);
        }
        else
        {
            Anchor = (Vector)Position.Floor() + new Vector(0, 5, 0);
        }
    }
}

/// <summary>
/// Vanilla's <c>PhantomAttackPlayerTargetGoal</c>, the only way a phantom gets a target: its spawner gives it none.
/// It holds no controls and its stop keeps the target, as vanilla's does.
/// </summary>
internal sealed class PhantomTargetPlayerGoal(Phantom phantom) : Goal
{
    public override GoalControls Controls => GoalControls.None;

    // Vanilla scans first after reducedTickDelay(20) selector updates, then every reducedTickDelay(60).
    private int scanDelay = 10;
    private IPlayer? candidate;

    internal override bool ForgetEvictedEntities(HashSet<IEntity> removed)
    {
        if (candidate is null || !removed.Contains(candidate))
            return false;

        candidate = null;
        return true;
    }

    public override bool CanStart()
    {
        if (scanDelay > 0)
        {
            scanDelay--;
            return false;
        }

        scanDelay = 30;

        // The players within the phantom's box grown 16 across and 64 up and down, and 64 blocks of it, that it can
        // see and attack, highest first, as vanilla's getNearbyPlayers and sort by Y pick them.
        var box = phantom.Dimension.CreateBBFromPosition(phantom.Position);
        candidate = phantom.Level.Players.Values
            .Where(player => InBox(box, player.Position)
                && phantom.IsValidTarget(player)
                && InTargetingRange(player)
                && phantom.CanSee(player))
            .OrderByDescending(player => player.Position.Y)
            .FirstOrDefault();
        return candidate is not null;
    }

    private bool InTargetingRange(IPlayer player)
    {
        // TargetingConditions.range uses LivingEntity's visibility: sneaking reduces it, and invisibility
        // scales it by the fraction of occupied humanoid armor slots, with a minimum coverage of 0.1.
        var visibility = player.Sneaking ? 0.8 : 1;
        if (player.Invisible)
        {
            var armor = Enumerable.Range(5, 4).Count(slot => player.Inventory.GetItem(slot) is { Count: > 0 });
            visibility *= 0.7 * Math.Max(0.1f, armor / 4f);
        }

        var range = Math.Max(2, 64 * visibility);
        return (player.Position - phantom.Position).MagnitudeSquared() <= range * range;
    }

    private static bool InBox(BoundingBox box, VectorD position) =>
        position.X >= box.Min.X - 16 && position.X < box.Max.X + 16
        && position.Y >= box.Min.Y - 64 && position.Y < box.Max.Y + 64
        && position.Z >= box.Min.Z - 16 && position.Z < box.Max.Z + 16;

    public override async ValueTask StartAsync()
    {
        await phantom.ChangeTargetAsync(candidate, TargetReason.NearestTarget);
        candidate = null;
    }

    public override bool CanContinue() => phantom.AttackTarget is IEntity target && phantom.IsValidTarget(target);
}

internal sealed class PhantomFlightGoal(Phantom phantom) : Goal
{
    private bool swooping;
    private long nextSwoop;
    private float angle;
    private float radius;
    private float height;
    private int direction;
    private int swoopTicks;
    public override GoalControls Controls => GoalControls.Move | GoalControls.Look;
    public override bool TickEveryTick => true;
    public override bool CanStart() => true;

    public override ValueTask StartAsync()
    {
        nextSwoop = phantom.AiTick + 200;
        radius = phantom.Random.Next(5, 16);
        height = phantom.Random.Next(-4, 6);
        direction = phantom.Random.Next(2) == 0 ? -1 : 1;
        angle = phantom.Random.NextSingle() * MathF.PI * 2;
        return default;
    }

    public override async ValueTask TickAsync()
    {
        var target = phantom.AttackTarget;
        if (target == null || !phantom.IsValidTarget(target))
            swooping = false;
        if (phantom.AiTick % 20 == 0 && phantom.GetEntitiesNear(16).Any(entity => entity.Type == EntityType.Cat))
        {
            swooping = false;
            nextSwoop = phantom.AiTick + 200;
        }
        if (!swooping && target != null && phantom.AiTick >= nextSwoop)
        {
            swooping = true;
            swoopTicks = 200;
            phantom.PlayMobSound("swoop");
        }
        if (swooping && target != null)
        {
            phantom.LookControl.LookAt(target);
            phantom.MoveControl.MoveTo(target.Position + new VectorD(0, target.Dimension.Height / 2, 0), 2);
            if (phantom.IsWithinMeleeRange(target))
            {
                await phantom.PerformMeleeAttackAsync(target);
                swoopTicks = 0;
            }
            if (--swoopTicks <= 0 || phantom.AiTick - phantom.LastHurtTick < 20)
            {
                swooping = false;
                nextSwoop = phantom.AiTick + phantom.Random.Next(160, 241);
                phantom.Anchor = (Vector)target.Position.Floor() + new Vector(0, phantom.Random.Next(20, 40), 0);
            }
            return;
        }
        angle += direction * 0.03f;
        var destination = new VectorD(phantom.Anchor.X + Math.Cos(angle) * radius, phantom.Anchor.Y + height,
            phantom.Anchor.Z + Math.Sin(angle) * radius);
        if (!phantom.Terrain.IsFree(phantom.Dimension.CreateBBFromPosition(destination)))
        {
            height += 1;
            direction = -direction;
        }
        phantom.MoveControl.MoveTo(destination, 1);
        phantom.LookControl.LookAt(destination);
    }

    public override void Stop() => phantom.MoveControl.Stop();
}
