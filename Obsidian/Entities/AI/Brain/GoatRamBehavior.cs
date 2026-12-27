using Obsidian.API.AI;

namespace Obsidian.Entities.AI.Brain;

internal sealed class GoatRamBehavior() : TimedBehavior(
    "goat_ram",
    [
        (VanillaMemories.RamTarget, MemoryState.Present),
        (VanillaMemories.RamCooldownTicks, MemoryState.Absent),
    ],
    200,
    200)
{
    protected override bool CanStart(in BrainContext context) => false;
}
