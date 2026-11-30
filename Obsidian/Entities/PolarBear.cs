using Obsidian.API.AI;
using Obsidian.Entities.AI;

namespace Obsidian.Entities;

[MinecraftEntity("minecraft:polar_bear")]
public sealed partial class PolarBear : Animal
{
    private bool standing;
    private long nextWarning;
    internal int AngerTicks { get; set; }
    internal Guid AngryAt { get; set; }
    public PolarBear() => Type = EntityType.PolarBear;
    protected override bool UsesAi => true;
    protected override string? SoundName => "polar_bear";
    internal override bool CanBreed => false;
    internal override bool PanicsWhenHurt => IsBaby;
    protected override int GetExperienceReward() => IsBaby ? 0 : Random.Next(1, 4);

    protected override void ConfigureAi(IAiBuilder ai)
    {
        ai.Goals.Add(0, "minecraft:float", new FloatGoal(this));
        ai.Goals.Add(1, "minecraft:polar_bear_melee", new PolarBearMeleeGoal(this));
        // Vanilla's PolarBear panics at any panic cause as a cub, and only at environmental ones once grown.
        ai.Goals.Add(1, "minecraft:panic", new PanicGoal(
            this, 2, () => IsBaby ? PanicGoal.PanicCauses : PanicGoal.EnvironmentalCauses));
        ai.Goals.Add(4, "minecraft:follow_parent", new FollowParentGoal(this));
        ai.Goals.Add(5, "minecraft:random_stroll", new RandomStrollGoal(this, 1));
        ai.Goals.Add(6, "minecraft:look_at_player", new LookAtPlayerGoal(this, 6));
        ai.Goals.Add(7, "minecraft:random_look_around", new RandomLookAroundGoal(this));
        ai.TargetGoals.Add(
            1,
            "minecraft:nearest_attackable_target",
            new NearestAttackableTargetGoal(this, entity => !IsBaby && AngerTicks > 0 && entity.Uuid == AngryAt));
        ai.TargetGoals.Add(
            2,
            "minecraft:nearest_attackable_target_player",
            new NearestAttackableTargetGoal(this, entity => !IsBaby && entity is IPlayer &&
                Level.LevelData.Difficulty != Difficulty.Peaceful && IsInRange(entity, FollowRange / 2) &&
                GetEntitiesNear(8).OfType<PolarBear>().Any(bear => bear.IsBaby && Math.Abs(bear.Position.Y - Position.Y) <= 4)));
        ai.TargetGoals.Add(
            3,
            "minecraft:nearest_attackable_target_fox",
            new NearestAttackableTargetGoal(this, entity => !IsBaby && entity.Type == EntityType.Fox));
    }

    protected override async ValueTask OnHurtAsync(IEntity source)
    {
        if (IsValidTarget(source))
        {
            var bears = GetEntitiesNear(FollowRange).OfType<PolarBear>().Append(this).ToArray();
            foreach (var bear in bears)
            {
                // Checked as each bear's turn comes, as an earlier bear's target event may have changed it.
                if (bear.IsBaby)
                    continue;

                // Drawn before the event, so a handler cancelling one bear's leaves the others' anger as it was.
                var anger = Random.Next(400, 800);
                var reason = ReferenceEquals(bear, this) ? TargetReason.HurtBy : TargetReason.AlertedByAlly;
                if (!await bear.ChangeTargetAsync(source, reason))
                    continue;

                bear.AngryAt = source.Uuid;
                bear.AngerTicks = anger;
            }
        }

        await base.OnHurtAsync(source);
    }

    protected override async ValueTask TickMobAsync()
    {
        await base.TickMobAsync();
        // A handler cancelling the forgetting keeps the bear after its target.
        if (AngerTicks > 0 && AttackTarget is not IPlayer && --AngerTicks == 0
            && await ChangeTargetAsync(null, TargetReason.Forgotten))
        {
            AngryAt = Guid.Empty;
        }
        if (Level.LevelData.Difficulty == Difficulty.Peaceful && AttackTarget is IPlayer)
        {
            AttackTarget = null;
            AngryAt = Guid.Empty;
            AngerTicks = 0;
            SetStanding(false);
        }
    }

    internal void SetStanding(bool value)
    {
        if (standing != value)
        {
            standing = value;
            SynchronizeMetadata();
        }
        if (value && AiTick >= nextWarning)
        {
            nextWarning = AiTick + 40;
            PlayMobSound("warning");
        }
    }

    protected override ValueTask OnDeathAsync(IEntity source)
    {
        if (!IsBaby)
        {
            var cod = Random.Next(4) != 0;
            var fish = cod ? ItemsRegistry.Cod : ItemsRegistry.Salmon;
            if (Burning)
                fish = cod ? ItemsRegistry.CookedCod : ItemsRegistry.CookedSalmon;
            DropItem(fish, Random.Next(3));
        }
        return default;
    }

    public override void Write(INetStreamWriter writer)
    {
        base.Write(writer);
        writer.WriteEntityMetadataType(AgeableMetadataCount, EntityMetadataType.Boolean);
        writer.WriteBoolean(standing);
    }
}

internal sealed class PolarBearMeleeGoal(PolarBear bear) : MeleeAttackGoal(bear, 1.25f)
{
    public override bool CanStart() => !bear.IsBaby && base.CanStart();
    public override bool CanContinue() => !bear.IsBaby && base.CanContinue();

    public override async ValueTask TickAsync()
    {
        await base.TickAsync();
        bear.SetStanding(bear.AttackTarget is { } target && !bear.IsWithinMeleeRange(target) &&
            (target.Position - bear.Position).MagnitudeSquared() < Math.Pow(target.Dimension.Width + 3, 2) && AttackCooldown <= 10);
    }

    public override void Stop()
    {
        bear.SetStanding(false);
        base.Stop();
}
}
