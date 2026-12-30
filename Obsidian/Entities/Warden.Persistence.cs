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

    protected override void WriteAdditionalSave(INbtWriter writer)
    {
        writer.WriteTag(Anger.Save());
        writer.WriteTag(Vibrations.Save());

        writer.WriteInt("ObsidianWardenIdle", idleTicks);
        writer.WriteInt("ObsidianWardenSniffCooldown", sniffCooldown);
        writer.WriteInt("ObsidianWardenMeleeCooldown", meleeCooldown);
        writer.WriteInt("ObsidianWardenTouchCooldown", touchCooldown);
        writer.WriteInt("ObsidianWardenPoseTicks", poseTicks);
        writer.WriteInt("ObsidianWardenPose", (int)Pose);
        writer.WriteInt("ObsidianWardenSonicCooldown", sonicCooldown);
        writer.WriteInt("ObsidianWardenSonicTicks", sonicTicks);
    }

    protected override void ReadAdditionalSave(NbtCompound tag)
    {
        if (tag.TryGetTag<NbtCompound>("anger", out var anger))
            Anger.Load(anger);
        else if (tag.TryGetTag<NbtList>(LegacyAnger, out var legacyAnger))
            Anger.LoadLegacy(legacyAnger);

        UnmodeledData.Remove(LegacyAnger);
        clientAnger = ActiveAnger;
        if (tag.TryGetTag<NbtCompound>("listener", out var listener))
            Vibrations.Load(listener);

        ReadLegacyCooldown(tag, LegacyVibrationCooldown, VanillaMemories.VibrationCooldown, VibrationCooldownTicks);
        ReadLegacyCooldown(tag, LegacyProjectileMemory, VanillaMemories.RecentProjectile, RecentProjectileTicks);

        idleTicks = ReadTimer(tag, "ObsidianWardenIdle", 1200);
        sniffCooldown = ReadTimer(tag, "ObsidianWardenSniffCooldown", 200, 100);
        meleeCooldown = ReadTimer(tag, "ObsidianWardenMeleeCooldown", 18);
        touchCooldown = ReadTimer(tag, "ObsidianWardenTouchCooldown", 20);
        poseTicks = ReadTimer(tag, "ObsidianWardenPoseTicks", 134);
        sonicCooldown = ReadTimer(tag, "ObsidianWardenSonicCooldown", 200, 200);
        sonicTicks = ReadTimer(tag, "ObsidianWardenSonicTicks", 60);
        if (tag.TryGetNumber<int>("ObsidianWardenPose", out var pose)
            && (Pose)pose is Pose.Standing or Pose.Roaring or Pose.Sniffing or Pose.Digging or Pose.Emerging)
        {
            Pose = (Pose)pose;
        }

        // An expired or missing pose timer must not leave the warden permanently digging or emerging.
        if (poseTicks == 0)
            Pose = Pose.Standing;
    }

    // A saved memory wins over the tag it replaced.
    private void ReadLegacyCooldown(NbtCompound tag, string name, MemoryKey<MemoryFlag> key, long maximum)
    {
        if (tag.TryGetNumber<int>(name, out var ticks) && ticks > 0 && !MemoryStore.Has(key))
            MemoryStore.Set(key, MemoryFlag.Value, Math.Min(ticks, maximum));

        // It's consumed, so a later save doesn't bring it back once the memory has run out.
        UnmodeledData.Remove(name);
    }

    private static int ReadTimer(NbtCompound tag, string name, int maximum, int defaultValue = 0) =>
        tag.TryGetNumber<int>(name, out var value) ? Math.Clamp(value, 0, maximum) : defaultValue;
}