# Mob spear hits

**Status:** open.

A mob holding a spear, an item with a `kinetic_weapon` component, fights with vanilla's `SpearUseGoal`: it closes in,
lowers the spear for the weapon's damage window, backs off and charges again. While the spear is lowered, vanilla's
`KineticWeapon` checks each tick for entities in reach and damages, knocks back or dismounts them by the mob's speed.
Obsidian has the goal (`Obsidian/Entities/AI/SpearUseGoal.cs`) and the hits (`Obsidian/Entities/Mob.Spear.cs`), but only
the [piglin](piglins.md), which charges through its brain, uses them. The goal doesn't lower the spear as a real item use.

The goal runs ahead of the melee goal and takes the same movement and look controls, so a spear-holding zombie, husk,
drowned or zombie villager (one in six armed ones) would charge and never hurt anything. Until the goal uses the hits, it
stays registered at vanilla's priority 2, in vanilla's order, but `SpearUseGoal.SpearHitsImplemented` is false,
so it never starts and those mobs fight with their melee goal as before. Its checks take no random draws, so the
other goals' draws are unchanged. Zombified piglins, which hold a golden spear one time in 20, don't register the goal.

**Where to start:** have the goal call `Mob.StartUsingItem` and `Mob.StopUsingItem`, have those mobs run
`Mob.TickSpearAsync` from `TickHeldWeaponAsync` as the piglin does, then set `SpearHitsImplemented` to true and add the
zombified piglin's `SpearUseGoal` at priority 1 with vanilla's 1, 1, 10 and 2. `Mob.IsWithinMeleeRange` then has to use
the spear's reach for them too.
