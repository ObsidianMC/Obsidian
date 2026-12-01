using Obsidian.API.AI;
using Obsidian.API.Inventory;
using Obsidian.API.World.Generator.RandomSources;
using Obsidian.Entities.AI;
using Obsidian.Entities.AI.Brain;
using Obsidian.Entities.Factories;
using Obsidian.Nbt;
using Obsidian.Nbt.Interfaces;
using Obsidian.WorldData;

namespace Obsidian.Entities;

/// <summary>
/// Vanilla's <c>Armadillo.ArmadilloState</c>: idle, rolling up, scared (rolled up) and unrolling, in the order of
/// their network ids.
/// </summary>
internal enum ArmadilloState
{
    Idle,
    Rolling,
    Scared,
    Unrolling,
}

internal static class ArmadilloStates
{
    private static readonly string[] Names = ["idle", "rolling", "scared", "unrolling"];

    /// <summary>The state's name in a save.</summary>
    public static string SaveName(this ArmadilloState state) => Names[(int)state];

    /// <summary>The state a save names, or idle for a name vanilla doesn't know.</summary>
    public static ArmadilloState FromSaveName(string? name)
    {
        var index = Array.IndexOf(Names, name);
        return index < 0 ? ArmadilloState.Idle : (ArmadilloState)index;
    }

    /// <summary>How long the state's animation runs, in ticks.</summary>
    public static int AnimationTicks(this ArmadilloState state) => state switch
    {
        ArmadilloState.Rolling => 10,
        ArmadilloState.Scared => 50,
        ArmadilloState.Unrolling => 30,
        _ => 0,
    };
}

[MinecraftEntity("minecraft:armadillo")]
public sealed partial class Armadillo : FarmAnimal
{
    /// <summary>The entity event that makes clients play a scared armadillo's peek.</summary>
    internal const byte PeekEvent = 64;

    // Vanilla's Armadillo.getAmbientSound: none while scared.
    protected internal override string? AmbientSound => IsScared ? null : base.AmbientSound;

    // Vanilla's Armadillo.getMaxHeadYRot: a scared armadillo keeps its head still.
    internal override int MaxHeadYawOffset => IsScared ? 0 : 32;

    // Vanilla's body rotation control skips its turn while the armadillo is scared.
    private protected override bool TurnsBody => !IsScared;

    private int scuteTime;

    // Whether the armadillo is being loaded from a save, which gives it its scute time.
    private bool restoring;

    public Armadillo()
    {
        Type = EntityType.Armadillo;
    }

    protected override string? SoundName => "armadillo";

    /// <summary>Vanilla's <c>scuteTime</c>: ticks until the armadillo next sheds a scute.</summary>
    internal int ScuteTime => scuteTime;

    internal ArmadilloState State { get; private set; }

    /// <summary>Vanilla's <c>inStateTicks</c>: ticks since the state last changed, counted at the end of each tick.</summary>
    internal long StateTicks { get; private set; }

    /// <summary>Vanilla's <c>isScared</c>: in any state but idle.</summary>
    internal bool IsScared => State != ArmadilloState.Idle;

    /// <summary>Vanilla's <c>shouldSwitchToScaredState</c>: it has finished rolling up.</summary>
    internal bool ShouldSwitchToScaredState =>
        State == ArmadilloState.Rolling && StateTicks > ArmadilloState.Rolling.AnimationTicks();

    /// <summary>Vanilla's <c>isInLiquid</c>.</summary>
    internal bool InLiquid => InWater || InLava;

    /// <summary>
    /// Vanilla's <c>canStayRolledUp</c>: not panicking, out of liquid, unleashed, and neither riding nor ridden.
    /// </summary>
    internal bool CanStayRolledUp =>
        !AnimalBehaviors.IsPanicking(this)
        && !InLiquid
        && LeashHolder is null
        && Vehicle is null
        && Passengers.Count == 0;

    protected override bool CanEat(ItemStack? item) =>
        item is { Count: > 0 } && TagsRegistry.Contains("item", "minecraft:armadillo_food", item.Holder.Id);

    /// <summary>Vanilla's <c>isFood</c>: what tempts the armadillo and what it eats.</summary>
    internal bool IsFood(ItemStack? item) => CanEat(item);

    protected override float DimensionScale => IsBaby ? 0.6f : 1;

    // A summoned or naturally spawned armadillo finalizes from its level's random, as vanilla's finalizeSpawn does:
    // Mob's spawn draws. The first of a spawn group, which every armadillo Obsidian spawns is, draws nothing for
    // AgeableMob's baby chance.
    protected override void FinalizeSpawn()
    {
        if (Level is AbstractLevel level)
            FinalizeMobSpawnFromLevel(level.GrowthRandom);
    }

    // A spawner's armadillo from bare spawn data finalizes from the random the spawner draws from.
    internal override SpawnCompanions FinalizeBareSpawn(AbstractLevel level, IRandomSource random)
    {
        FinalizeMobSpawnFromLevel(random);
        return default;
    }

    // Vanilla's armadillo has no goals: its brain (ArmadilloAi) runs it, and its navigation floats. Vanilla's
    // constructor draws the first scute time from the mob's random after the brain's sensor delays; a loaded armadillo
    // reads its own instead.
    protected override void ConfigureAi(IAiBuilder ai)
    {
        NavigationBackend.CanFloat = true;
        Brain = ArmadilloAi.CreateBrain(this);
        if (!restoring)
            scuteTime = PickNextScuteDropTime();
    }

    internal override void ReadNbt(NbtCompound tag)
    {
        restoring = true;
        try
        {
            base.ReadNbt(tag);
        }
        finally
        {
            restoring = false;
        }
    }

    // Vanilla's Armadillo.customServerAiStep: the brain and its activity, then the scute countdown, which drops a scute
    // when it runs out for an adult with mob drops on.
    private protected override void UpdateBrainActivity(MobBrain brain)
    {
        ArmadilloAi.UpdateActivity(brain);
        if (!Alive || --scuteTime > 0 || IsBaby || !Level.LevelData.GetBooleanRule("mob_drops"))
            return;

        DropItem(ItemsRegistry.ArmadilloScute);
        PlayMobSound("scute_drop");
        if (Level is AbstractLevel level)
            level.EmitGameEvent(MobGameEvent.EntityPlace, Position, this);

        scuteTime = PickNextScuteDropTime();
    }

    // Vanilla's Armadillo.tick, after the rest of the mob's tick: a scared armadillo's head is held to its body, and the
    // time in the current state counts up.
    private protected override async ValueTask AfterTravelAsync()
    {
        await base.AfterTravelAsync();
        if (IsScared)
            ClampHeadToBody();
        StateTicks++;
    }

    // Vanilla's Mob.clampHeadRotationToBody, with the scared armadillo's limit of 0.
    private void ClampHeadToBody()
    {
        var limit = (float)MaxHeadYawOffset;
        var head = LookControl.HeadYaw;
        var delta = LookControl.WrapDegrees(LookControl.BodyYaw - head);
        var clamped = Math.Clamp(delta, -limit, limit);
        LookControl.HeadYaw = head + delta - clamped;
    }

    // Five to ten minutes, from the mob's random.
    private int PickNextScuteDropTime() => Random.Next(6000) + 6000;

    /// <summary>
    /// Vanilla's <c>switchToState</c>: a new state restarts the time in it and reaches clients.
    /// </summary>
    internal void SwitchToState(ArmadilloState state)
    {
        if (State == state)
            return;

        State = state;
        StateTicks = 0;
        SynchronizeMetadata();
    }

    /// <summary>
    /// Vanilla's <c>rollUp</c>: an armadillo that isn't scared stops where it is, falls out of love and starts rolling
    /// up, with its roll sound.
    /// </summary>
    internal void RollUp()
    {
        if (IsScared)
            return;

        NavigationBackend.Stop();
        MoveControl.ClearInput();
        Motion = VectorD.Zero;
        LoveTicks = 0;
        PlayMobSound("roll");
        SwitchToState(ArmadilloState.Rolling);
    }

    /// <summary>Vanilla's <c>rollOut</c>: a scared armadillo is idle again at once, with its unroll sound.</summary>
    internal void RollOut()
    {
        if (!IsScared)
            return;

        PlayMobSound("unroll_finish");
        SwitchToState(ArmadilloState.Idle);
    }

    /// <summary>
    /// Vanilla's <c>isScaredBy</c>: a living entity within 7 blocks across and 2 up or down of its box that's undead,
    /// hurt it last, or is a player (not spectating) who sprints or rides.
    /// </summary>
    internal bool IsScaredBy(ILiving entity)
    {
        var bounds = BoundingBox;
        var reach = new VectorD(7, 2, 7);
        var area = new BoundingBox(bounds.Min - reach, bounds.Max + reach);
        if (!MobTerrain.Overlaps(area, entity.Dimension.CreateBBFromPosition(entity.Position)))
            return false;

        if (CombatEffects.IsUndead(entity.Type))
            return true;

        // Vanilla forgets an attacker that has died (LivingEntity.baseTick), so only a living one still scares it.
        if (ReferenceEquals(LastAttacker, entity) && entity.Alive && AiTick - LastHurtTick <= 100)
            return true;

        return entity is IPlayer player
            && player.GameMode != GameMode.Spectator
            && (player.Sprinting || player.Vehicle is not null);
    }

    // Vanilla's Armadillo.hurtServer: a scared armadillo takes (damage - 1) / 2, so a 1-point hit takes nothing.
    private protected override float ReduceIncomingDamage(float amount) => IsScared ? (amount - 1) / 2 : amount;

    // Vanilla's Armadillo.getHurtSound: a quieter hurt while scared.
    private protected override string HurtSoundKind => IsScared ? "hurt_reduced" : "hurt";

    // Vanilla's Armadillo.actuallyHurt, before the hit's knockback: a hit from a living entity is danger for 80 ticks
    // and rolls the armadillo up if it can stay rolled up; environmental damage rolls it out.
    private protected override void OnActuallyHurt(IEntity? attacker, string damageType)
    {
        if (!AiEnabled || !Alive)
            return;

        if (attacker is ILiving && !ReferenceEquals(attacker, this))
        {
            MemoryStore.Set(VanillaMemories.DangerDetectedRecently, true, 80);
            if (CanStayRolledUp)
                RollUp();
        }
        else if (IsEnvironmentalPanicCause(damageType))
        {
            RollOut();
        }
    }

    private static bool IsEnvironmentalPanicCause(string damageType) =>
        CodecRegistry.DamageType.All.TryGetValue(damageType, out var damage)
        && TagsRegistry.Contains("damage_type", PanicGoal.EnvironmentalCauses, damage.Id);

    // Vanilla's Armadillo.mobInteract: a brush takes a scute off an adult; a scared armadillo takes nothing else.
    internal override async ValueTask<bool> FeedAsync(IPlayer player, InteractionHand hand)
    {
        if (!Alive
            || IsRemoved
            || player.Level != Level
            || player.GameMode == GameMode.Spectator
            || !IsInRange(player, 4)
            || !CanSee(player))
        {
            return false;
        }

        var item = hand == InteractionHand.OffHand ? player.GetOffHandItem() : player.GetHeldItem();
        if (!IsBaby && item is { Count: > 0, Holder.Id: ItemIds.Brush })
        {
            // Vanilla's brushOffScute plays the brush at pitch 1, drawing nothing from the mob's random.
            DropItem(ItemsRegistry.ArmadilloScute);
            PlaySound("minecraft:entity.armadillo.brush");
            if (Level is AbstractLevel level)
                level.EmitGameEvent(MobGameEvent.EntityInteract, Position, this);

            await DamageInteractionToolAsync(player, hand, 16);
            return true;
        }

        if (IsScared)
            return false;

        return await base.FeedAsync(player, hand);
    }

    public override void Write(INetStreamWriter writer)
    {
        base.Write(writer);
        writer.WriteEntityMetadataType(AgeableMetadataCount, EntityMetadataType.ArmadilloState);
        writer.WriteVarInt((int)State);
    }

    protected override void WriteAdditionalSave(INbtWriter writer)
    {
        writer.WriteString("state", State.SaveName());
        writer.WriteInt("scute_time", scuteTime);
    }

    protected override void ReadAdditionalSave(NbtCompound tag)
    {
        SwitchToState(ArmadilloStates.FromSaveName(tag.TryGetTagValue<string>("state", out var state) ? state : null));

        // A save without one keeps a newly drawn time, as vanilla's constructor drew one.
        scuteTime = tag.TryGetNumber<int>("scute_time", out var ticks) ? ticks : PickNextScuteDropTime();

        // An older Obsidian save kept the danger as its own timer; it becomes the brain's danger memory, once. That tag
        // and its state timer are consumed, so a later save doesn't bring them back: dropped from the tags the entity
        // save carries over, and known to Mob.Persistence's saveFields, so its unknown-tag copy skips them too.
        UnmodeledData.Remove("ObsidianScaredTicks");
        UnmodeledData.Remove("ObsidianStateTicks");
        if (tag.TryGetNumber<long>("ObsidianScaredTicks", out var scared)
            && scared > 0
            && !MemoryStore.Has(VanillaMemories.DangerDetectedRecently))
        {
            MemoryStore.Set(VanillaMemories.DangerDetectedRecently, true, Math.Min(scared, 80));
        }
    }
}
