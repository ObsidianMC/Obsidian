# Mob ambient sounds


**Status:** partly done.

Vanilla mobs make their ambient sound now and then (`Mob.playAmbientSound`, from `getAmbientSound` per mob class),
and once as a spawn egg spawns them (`EntityType.spawn`). Obsidian's mobs now keep vanilla's `ambientSoundTime`
countdown with each type's `getAmbientSoundInterval`, `getSoundVolume` and voice pitch, put it off when hurt, and
draw the sound's seed from the level's sound seed stream. `MobAiTickReplay` checks this against vanilla's ticks.

A spawn egg still spawns its mob silently, so `VanillaBlockUse` leaves the ambient sound out of its spawn egg case
(`spawn_egg_on_stone` in `block_use.json`), which records `minecraft:entity.sheep.ambient`.

**Where to start:** play the mob's ambient sound from `UseItemOnPacket.UseSpawnEggAsync`, and drop the exception from
`VanillaBlockUse`.
