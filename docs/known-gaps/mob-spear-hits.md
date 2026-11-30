# Mob spear hits

**Status:** open.

A mob holding a spear, an item with a `kinetic_weapon` component, fights with vanilla's `SpearUseGoal`: it closes in,
lowers the spear for the weapon's damage window, backs off and charges again. While the spear is lowered, vanilla's
`KineticWeapon` checks each tick for entities in reach and damages, knocks back or dismounts them by the mob's speed.
Obsidian has the goal (`Obsidian/Entities/AI/SpearUseGoal.cs`) but no kinetic hits from a mob, so a mob's lowered
spear does nothing.

That matters because the goal runs ahead of the melee goal and takes the same movement and look controls. A zombie,
husk, drowned or zombie villager that spawns with an iron spear (one in six armed ones) charges at its target and never
hurts it. Zombified piglins hold a golden spear one time in 20, so their spear goal is left out until the hits work,
and they still attack with a sword's melee.

**Where to start:** run the kinetic weapon's per-tick hit check for any living entity using a spear, the same as for
a player, then add the zombified piglin's `SpearUseGoal` at priority 1 with vanilla's 1, 1, 10 and 2.
