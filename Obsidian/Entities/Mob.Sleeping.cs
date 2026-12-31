using Obsidian.API.Blocks;
using Obsidian.Nbt;
using Obsidian.Nbt.Interfaces;
using Obsidian.WorldData;
using Obsidian.WorldData.Generators.Biomes;

namespace Obsidian.Entities;

// Sleeping in a bed, as vanilla's LivingEntity does it. PlayerBase.Sleeping.cs has the players' own way in and out.
public partial class Mob
{
    // Vanilla's LivingEntity.SLEEPING_DIMENSIONS: how wide, high and high-eyed anyone asleep is, whatever their scale.
    private protected const float SleepingSize = 0.2f;

    /// <summary>Whether the mob lies in a bed, or did as it was saved, whatever its pose.</summary>
    internal bool IsAsleep => BedBlockPosition is not null;

    /// <summary>
    /// The size the mob needs room for beside its bed: the registered size of its type, whatever the mob's age, scale
    /// and pose, or its present size if the type has none.
    /// </summary>
    private protected virtual EntityDimension StandUpDimension =>
        GenerationPopulation.TryTypeSize(EntityNbt.TypeId(this), out var width, out var height)
            ? new EntityDimension { Width = width, Height = height }
            : Dimension;

    /// <summary>How high the mob's eyes are in its present pose. Anyone asleep has them at the same height.</summary>
    private float CurrentEyeHeight => Pose == Pose.Sleeping ? SleepingSize : EyeHeight;

    // Species give their size through this, so a sleeper of any has vanilla's fixed one.
    protected override EntityDimension ScaleDimensions(float width, float height) => Pose == Pose.Sleeping
        ? new EntityDimension { Width = SleepingSize, Height = SleepingSize }
        : base.ScaleDimensions(width, height);

    /// <summary>
    /// Puts the mob to sleep in the bed whose head is at <paramref name="head"/>, like vanilla's
    /// <c>LivingEntity.startSleeping</c>: it gets off what it rides, lies in the middle of the bed and has it
    /// occupied. It doesn't ask whether the mob may sleep there.
    /// </summary>
    /// <returns>Whether the mob lies in the bed; not without a bed to lie in.</returns>
    internal bool StartSleeping(Vector head)
    {
        if (Level is not AbstractLevel level || RestingPlace(level, head) is not VectorD place)
            return false;

        // A mob that has sent no movement yet was shown to its clients where it is now, so its way into the bed is
        // measured from here.
        if (!hasSentPosition)
        {
            lastSentPosition = Position;
            hasSentPosition = true;
        }

        LeaveVehicle();
        var from = Position;
        if (!MoveInstantly(level, place))
            return false;

        // The bed was taken or removed meanwhile, so the mob goes back to where it was.
        if (!OccupyBed(level, head))
        {
            MoveInstantly(level, from);
            return false;
        }

        Motion = VectorD.Zero;
        BedBlockPosition = head;
        Pose = Pose.Sleeping;
        BoundingBox = Dimension.CreateBBFromPosition(Position);
        SynchronizeMetadata();

        // The clients get its place in the bed this tick, not only at the next interval.
        needsMovementSync = true;
        return true;
    }

    /// <summary>
    /// Wakes the mob, like vanilla's <c>LivingEntity.stopSleeping</c>: its bed is free again and it stands beside it,
    /// facing it, or on top where there's no room around. Without its bed it stands up where it is.
    /// </summary>
    internal virtual void StopSleeping()
    {
        if (BedBlockPosition is Vector head && Level is AbstractLevel level)
            LeaveBed(level, head);

        Pose = Pose.Standing;
        BedBlockPosition = null;
        BoundingBox = Dimension.CreateBBFromPosition(Position);
        SynchronizeMetadata();
    }

    // On its first tick, vanilla's sleeper goes back to the middle of its bed, where a save may not have had it.
    private void SettleInBed()
    {
        if (BedBlockPosition is not Vector head || Level is not AbstractLevel level)
            return;

        if (RestingPlace(level, head) is not VectorD place || !MoveInstantly(level, place))
            StopSleeping();
    }

    // Vanilla's LivingEntity.tick: a sleeper wakes once it's dead or its bed is gone.
    private void WakeIfUnableToSleep()
    {
        if (BedBlockPosition is not Vector head || Level is not AbstractLevel level)
            return;

        if (!Alive || IsRemoved || RestingPlace(level, head) is null)
            StopSleeping();
    }

    // A mob that's removed asleep has no later tick to wake in, so its bed is freed as it goes. A chunk that unloads
    // or saves takes its mobs without RemoveAsync, so they stay asleep in theirs.
    private void GiveUpBed()
    {
        if (BedBlockPosition is Vector head && Level is AbstractLevel level)
            level.VacateBed(head);

        BedBlockPosition = null;
    }

    private void LeaveBed(AbstractLevel level, Vector head)
    {
        if (level.VacateBed(head) is not IBlock bed)
            return;

        var beside = BedBlocks.StandUpPosition(level, head, BedBlocks.Facing(bed), Yaw, StandUpDimension);
        var position = beside ?? (VectorD)(head + Vector.Up) + new VectorD(0.5, 0.1, 0.5);
        if (!MoveInstantly(level, position))
            return;

        Yaw = BedBlocks.YawTowards(head, position);
        Pitch = 0;
    }

    // Where someone lies in the bed at the position, or null if no one can.
    private static VectorD? RestingPlace(AbstractLevel level, Vector head)
    {
        var isBed = level.GetLoadedBlock(head) is IBlock block && BedBlocks.IsBed(block);
        if (!isBed)
            return null;

        var height = BedBlocks.SleepHeight(level.BlockUpdates.GetBlock, head, level.BlockUpdates.GetBlock(head));
        return height is double lift ? (VectorD)head + new VectorD(0.5, lift, 0.5) : null;
    }

    // Read and written under the lock other block changes hold, so that it never brings back a bed that's gone. Only
    // the one half is written; the other follows through its shape update. A bed someone else has taken stays theirs.
    private static bool OccupyBed(AbstractLevel level, Vector head)
    {
        lock (level.Fluids.TickLock)
        {
            if (level.GetLoadedBlock(head) is not IBlock bed || !BedBlocks.IsBed(bed))
                return false;

            if (bed.GetProperty("occupied") == "true")
                return false;

            level.BlockUpdates.SetBlock(head, bed.WithProperty("occupied", "true"), BlockUpdateFlags.All);
            return true;
        }
    }

    /// <summary>Puts the mob, box and all, somewhere else in the level; not where nothing is loaded.</summary>
    internal bool MoveInstantly(AbstractLevel level, VectorD position)
    {
        if (!level.TryMoveEntity(this, Position, position))
            return false;

        Position = position;
        BoundingBox = Dimension.CreateBBFromPosition(position);
        return true;
    }

    private void WriteSleepSave(INbtWriter writer)
    {
        if (BedBlockPosition is Vector head)
            writer.WriteArray("sleeping_pos", new[] { head.X, head.Y, head.Z });
    }

    // It's only saved while the mob sleeps, so it goes from what the mob was loaded with, or a mob woken since would be
    // saved asleep.
    private void ReadSleepSave(NbtCompound tag)
    {
        BedBlockPosition = null;
        UnmodeledData.Remove("sleeping_pos");

        if (!tag.TryGetTag<NbtArray<int>>("sleeping_pos", out var saved) || saved.Count != 3)
            return;

        var head = saved.GetArray();
        BedBlockPosition = new Vector(head[0], head[1], head[2]);
        Pose = Pose.Sleeping;
    }
}
