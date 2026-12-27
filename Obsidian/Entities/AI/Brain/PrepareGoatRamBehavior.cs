using Obsidian.API.AI;

namespace Obsidian.Entities.AI.Brain;

internal sealed class PrepareGoatRamBehavior() : TimedBehavior(
    "prepare_goat_ram",
    [
        (VanillaMemories.VisibleMobs, MemoryState.Present),
        (VanillaMemories.LookTarget, MemoryState.Registered),
        (VanillaMemories.RamCooldownTicks, MemoryState.Absent),
        (VanillaMemories.RamTarget, MemoryState.Absent),
    ],
    160,
    160)
{
    protected override bool CanStart(in BrainContext context) => false;
}
