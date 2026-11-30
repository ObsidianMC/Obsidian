# Zombie village goal

**Status:** open.

Vanilla's zombies, husks and zombie villagers register `MoveThroughVillageGoal` at priority 6: at night, near a village,
a zombie walks to a village point of interest it hasn't visited yet, through doors when it can break them. Obsidian
leaves the goal out. It has no village points of interest to find, so the goal could never start.

Leaving it out changes nothing until a zombie is near a village. Vanilla's `canUse` returns before its first random
draw unless `isCloseToVillage` finds a village section within 6 sections, so the goal takes no draws and no turns
elsewhere. `MobAiTickReplay` needs no exclusion for it: no capture has a village.

**Where to start:** once the point-of-interest manager records villages, add the goal at 6 in `Zombie.AddBehaviourGoals`
with vanilla's speed 1, night-only, a distance of 4 and the zombie's `CanBreakDoors`, keeping the last 15 points it
visited.
