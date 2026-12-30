using Obsidian.API.AI;
using Obsidian.Nbt;
using Obsidian.Nbt.Interfaces;

namespace Obsidian.Entities;

public sealed partial class Warden
{
    // Tags of earlier Obsidian saves whose state is in the anger, or in a memory, now.
    private const string LegacyAnger = "ObsidianWardenAnger";
    private const string LegacyVibrationCooldown = "ObsidianWardenVibrationCooldown";
    private const string LegacyProjectileMemory = "ObsidianWardenProjectileMemory";
    private const string LegacyIdle = "ObsidianWardenIdle";
    private const string LegacySniffCooldown = "ObsidianWardenSniffCooldown";
    private const string LegacySonicCooldown = "ObsidianWardenSonicCooldown";
    private const string LegacySonicTicks = "ObsidianWardenSonicTicks";
    private const string LegacyTouchCooldown = "ObsidianWardenTouchCooldown";

    protected override void WriteAdditionalSave(INbtWriter writer)
    {
        writer.WriteTag(Anger.Save());
        writer.WriteTag(Vibrations.Save());
    }

    protected override void ReadAdditionalSave(NbtCompound tag)
    {
        if (tag.TryGetTag<NbtCompound>("anger", out var anger))
        {
            Anger.Load(anger);
        }
        else if (tag.TryGetTag<NbtList>(LegacyAnger, out var legacyAnger))
        {
            Anger.LoadLegacy(legacyAnger);
        }
        else
        {
            Anger.Load(null);
        }

        UnmodeledData.Remove(LegacyAnger);
        clientAnger = ActiveAnger;
        tag.TryGetTag<NbtCompound>("listener", out var listener);
        Vibrations.Load(listener);

        ReadLegacyCooldown(tag, LegacyVibrationCooldown, VanillaMemories.VibrationCooldown, VibrationCooldownTicks);
        ReadLegacyCooldown(tag, LegacyProjectileMemory, VanillaMemories.RecentProjectile, RecentProjectileTicks);
        ReadLegacyCooldown(tag, LegacySniffCooldown, VanillaMemories.SniffCooldown, 200);
        ReadLegacyCooldown(tag, LegacyTouchCooldown, VanillaMemories.TouchCooldown, TouchCooldownTicks);
        ReadLegacyIdle(tag);

        ReadLegacyCooldown(
            tag,
            LegacySonicCooldown,
            VanillaMemories.SonicBoomCooldown,
            NewTargetSonicCooldownTicks);

        // As in vanilla, a sonic boom doesn't go on after a load.
        UnmodeledData.Remove(LegacySonicTicks);

        // The brain takes a pose up again from its memories, and roars anew at whom it's angry at.
        Pose = Pose.Standing;

        // Earlier saves timed the emergence by the pose alone, without the memory.
        var poseTicks = ReadTimer(tag, "ObsidianWardenPoseTicks", 134);
        if (poseTicks > 0
            && tag.TryGetNumber<int>("ObsidianWardenPose", out var pose)
            && (Pose)pose == Pose.Emerging
            && !MemoryStore.Has(VanillaMemories.IsEmerging))
        {
            MemoryStore.Set(VanillaMemories.IsEmerging, MemoryFlag.Value, poseTicks);
        }

        // They're consumed, so a later save doesn't have the warden emerge again on every load.
        UnmodeledData.Remove("ObsidianWardenPose");
        UnmodeledData.Remove("ObsidianWardenPoseTicks");

        // The attributes are loaded by now, unlike when the brain was built.
        FightLookRange = FollowRange;
    }

    // Those saves counted how long the warden had been idle, where the memory counts down to its digging.
    private void ReadLegacyIdle(NbtCompound tag)
    {
        if (tag.TryGetNumber<int>(LegacyIdle, out var idle) && !MemoryStore.Has(VanillaMemories.DigCooldown))
        {
            var remaining = Math.Clamp(DigCooldownTicks - idle, 1, DigCooldownTicks);
            MemoryStore.Set(VanillaMemories.DigCooldown, MemoryFlag.Value, remaining);
        }

        UnmodeledData.Remove(LegacyIdle);
    }

    // A saved memory wins over the tag it replaced.
    private void ReadLegacyCooldown(NbtCompound tag, string name, MemoryKey<MemoryFlag> key, long maximum)
    {
        if (tag.TryGetNumber<int>(name, out var ticks) && ticks > 0 && !MemoryStore.Has(key))
            MemoryStore.Set(key, MemoryFlag.Value, Math.Min(ticks, maximum));

        // It's consumed, so a later save doesn't bring it back once the memory has run out.
        UnmodeledData.Remove(name);
    }

    private static int ReadTimer(NbtCompound tag, string name, int maximum) =>
        tag.TryGetNumber<int>(name, out var value) ? Math.Clamp(value, 0, maximum) : 0;
}
