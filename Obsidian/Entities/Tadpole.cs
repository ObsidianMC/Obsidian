using Obsidian.API.AI;
using Obsidian.API.Inventory;
using Obsidian.Entities.AI;
using Obsidian.Entities.AI.Brain;
using Obsidian.Nbt;
using Obsidian.Nbt.Interfaces;
using Obsidian.Net.Packets.Play.Clientbound;
using Obsidian.WorldData;

namespace Obsidian.Entities;

[MinecraftEntity("minecraft:tadpole")]
public sealed partial class Tadpole : Fish, IAgeLockable
{
    // Vanilla's Tadpole.getAmbientSound: no ambient sound.
    protected internal override string? AmbientSound => null;

    internal const int MaturationTicks = 24000;
    public Tadpole()
    {
        Type = EntityType.Tadpole;
    }
    public int Age { get; internal set; }

    /// <summary>
    /// Whether a golden dandelion paused the tadpole's growing into a frog (vanilla's <c>AgeLocked</c>).
    /// </summary>
    public bool AgeLocked { get; internal set; }

    bool IAgeLockable.CanLockAge => true;

    int IAgeLockable.AgeLockTimer { get; set; }

    // Vanilla's Tadpole.setAgeLockedData: the lock toggles and the tadpole starts growing from the start again.
    void IAgeLockable.ToggleAgeLock()
    {
        AgeLocked = !AgeLocked;
        Age = 0;
        ((IAgeLockable)this).AgeLockTimer = AgeLocks.ParticleTicks;
        SynchronizeMetadata();
    }

    protected override string? SoundName => "tadpole";
    protected override Item BucketItem => ItemsRegistry.TadpoleBucket;

    // Vanilla's tadpole has no loot and drops no experience.
    protected override Item? FishItem => null;
    protected override int GetExperienceReward() => 0;

    // Vanilla's tadpole keeps the fish's goals (panic, avoiding players, swimming about) and runs its brain beside
    // them in the same tick. It swims with vanilla's smooth swimming control: pitches of up to 85 degrees, turns of up
    // to 10, and a fiftieth of its speed stored in water, a tenth out of it.
    protected override void ConfigureAi(IAiBuilder ai)
    {
        MoveControl = new SmoothSwimmingMoveControl(this, 85, 10, 0.02f, 0.1f, buoyant: true);
        base.ConfigureAi(ai);
        Brain = TadpoleAi.CreateBrain(this);
    }

    protected override VectorD Travel() => InWater ? SwimInWater() : base.Travel();

    private protected override void UpdateBrainActivity(MobBrain brain) => TadpoleAi.UpdateActivity(brain);

    // Vanilla's SmoothSwimmingLookControl, which turns the head at most 10 degrees from the body.
    private protected override void TickLook() => LookControl.TickSmoothSwimming(10);

    protected override void FinalizeSpawn()
    {
        if (Level is not AbstractLevel level)
            return;

        var random = level.GrowthRandom;
        (double FollowBonus, bool LeftHanded) draws;
        lock (random)
        {
            draws = DrawMobSpawn(random);
        }

        ApplyMobSpawnDraws(draws);
    }

    // Vanilla's Tadpole.aiStep ages the tadpole once its AI and its move are done, also when it has no AI. An
    // age-locked one doesn't age or turn into a frog.
    private protected override async ValueTask AfterTravelAsync()
    {
        await base.AfterTravelAsync();

        if (!AgeLocked && ++Age >= MaturationTicks)
        {
            await TurnIntoFrogAsync();
            if (IsRemoved)
                return;
        }

        AgeLocks.Tick(this, this);
    }

    // Vanilla's Tadpole.ageUp: a new frog with its own brain and spawn draws, at full health and never despawning.
    private async ValueTask TurnIntoFrogAsync()
    {
        if (await ConvertToAsync(EntityType.Frog, keepHealth: false) is not Frog frog)
            return;

        frog.FinalizeConversion(Dimension);
        frog.SynchronizeMetadata();
        PlayGrowUpSound();
    }

    // At the tadpole's position, as vanilla plays it: clients can't place a sound on the tadpole once it is removed.
    private void PlayGrowUpSound()
    {
        if (Silent || Level is not AbstractLevel level)
            return;

        var packet = new SoundPacket
        {
            SoundLocation = "minecraft:entity.tadpole.grow_up",
            SoundPosition = new SoundPosition(Position.X, Position.Y, Position.Z),
            Category = MobSoundCategory,
            Volume = 0.15f,
            Pitch = 1,
            Seed = level.NextSoundSeed()
        };
        level.PacketBroadcaster.QueuePacketToLevelInRange(level, Position, packet);
    }

    internal override async ValueTask<bool> InteractAsync(IPlayer player, InteractionHand hand)
    {
        if (await TryCaptureInBucketAsync(player, hand, ItemsRegistry.TadpoleBucket))
            return true;
        if (!Alive || player.Level != Level || player.GameMode == GameMode.Spectator || !IsInRange(player, 4))
            return false;
        var item = hand == InteractionHand.OffHand ? player.GetOffHandItem() : player.GetHeldItem();
        // Vanilla's Tadpole.mobInteract: a locked tadpole doesn't eat.
        if (item is { Count: > 0, Holder.Id: ItemIds.SlimeBall } && !AgeLocked)
        {
            Age += Math.Max(1, (MaturationTicks - Age) / 10);
            await ConsumeInteractionItemAsync(player, hand);
            SendEntityEvent(18);
            return true;
        }

        return false;
    }

    public override void Write(INetStreamWriter writer)
    {
        base.Write(writer);
        writer.WriteEntityMetadataType(17, EntityMetadataType.Boolean);
        writer.WriteBoolean(AgeLocked);
    }

    protected override void WriteAdditionalSave(INbtWriter writer)
    {
        base.WriteAdditionalSave(writer);
        writer.WriteInt("Age", Age);
        writer.WriteBool("AgeLocked", AgeLocked);
    }

    protected override void ReadAdditionalSave(NbtCompound tag)
    {
        base.ReadAdditionalSave(tag);
        Age = Math.Clamp((tag.TryGetNumber<int>("Age", out var savedAge) ? savedAge : 0), 0, MaturationTicks);
        AgeLocked = tag.TryGetBool("AgeLocked", out var locked) && locked;
        PersistenceRequired |= FromBucket;
    }
}

internal sealed class SeekWaterGoal(PathfinderMob mob, bool onlyDuringDay = false) : NavigationGoal(mob, 1)
{
    private VectorD destination;

    public override bool CanStart()
    {
        if (mob.InWater || onlyDuringDay && (mob.Level.DayTime is < 0 or >= 12000) || mob.Random.Next(20) != 0)
            return false;
        var origin = (Vector)mob.Position.Floor();
        for (var y = -2; y <= 2; y++)
        {
            for (var x = -8; x <= 8; x++)
            {
                for (var z = -8; z <= 8; z++)
                {
                    var point = new Vector(origin.X + x, origin.Y + y, origin.Z + z);
                    if (mob.Terrain.GetBlock(point)?.RegistryId == BlockIds.Water &&
                        mob.Terrain.IsFree(mob.Dimension.CreateBBFromPosition((VectorD)point + new VectorD(0.5f, 0, 0.5f))))
                    {
                        destination = (VectorD)point + new VectorD(0.5f, 0, 0.5f);
                        return true;
                    }
                }
            }
        }
        return false;
    }

    public override ValueTask StartAsync()
    {
        MoveTo(destination);
        return default;
    }
    public override bool CanContinue() => !mob.InWater && Navigation.IsNavigating;
}
