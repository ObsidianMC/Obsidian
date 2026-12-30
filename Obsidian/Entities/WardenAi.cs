using Obsidian.API.AI;
using Obsidian.Entities.AI.Brain;

namespace Obsidian.Entities;

/// <summary>What the warden's brain is made of: so far, the memories it has slots for.</summary>
internal static class WardenAi
{
    private static readonly MemoryKey[] memories =
    [
        VanillaMemories.NearestPlayers,
        VanillaMemories.NearestVisiblePlayer,
        VanillaMemories.NearestVisibleTargetablePlayer,
        VanillaMemories.NearestVisibleTargetablePlayers,
        VanillaMemories.Mobs,
        VanillaMemories.VisibleMobs,
        VanillaMemories.NearestVisibleNemesis,
        VanillaMemories.NearestAttackable,
        VanillaMemories.RoarTarget,
        VanillaMemories.AttackTarget,
        VanillaMemories.AttackCoolingDown,
        VanillaMemories.WalkTarget,
        VanillaMemories.LookTarget,
        VanillaMemories.Path,
        VanillaMemories.CantReachWalkTargetSince,
        VanillaMemories.DisturbanceLocation,
        VanillaMemories.IsEmerging,
        VanillaMemories.IsSniffing,
        VanillaMemories.DigCooldown,
        VanillaMemories.SniffCooldown,
        VanillaMemories.TouchCooldown,
        VanillaMemories.VibrationCooldown,
        VanillaMemories.RecentProjectile,
        VanillaMemories.RoarSoundDelay,
        VanillaMemories.RoarSoundCooldown,
        VanillaMemories.SonicBoomCooldown,
        VanillaMemories.SonicBoomSoundDelay,
        VanillaMemories.SonicBoomSoundCooldown,
    ];

    /// <summary>Registers every memory vanilla's warden has. Those vanilla saves load and save with the warden.</summary>
    internal static void RegisterMemories(Warden warden)
    {
        foreach (var key in memories)
        {
            warden.MemoryStore.Register(key);
        }
    }
}