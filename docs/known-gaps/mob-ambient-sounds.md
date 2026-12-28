# Mob ambient sounds


**Status:** partly done.

Vanilla mobs make their ambient sound now and then (`Mob.playAmbientSound`, from `getAmbientSound` per mob class),
and once as a spawn egg spawns them (`EntityType.spawn`). Obsidian's mobs now keep vanilla's `ambientSoundTime`
countdown with each type's `getAmbientSoundInterval`, `getSoundVolume` and voice pitch, put it off when hurt, and
draw the sound's seed from the level's sound seed stream. `MobAiTickReplay` checks this against vanilla's ticks.

Each mob's `Mob.AmbientSound` follows its `getAmbientSound`: none for the bee, creeper, slimes, iron and copper
golems, pufferfish and tadpole, and none at times for the armadillo, bat, creaking, sniffer, strider, turtle, villager
and warden. With none, the mob draws no voice pitch and plays nothing, as vanilla's `makeSound` does; a silent mob
still draws the pitch. The sniffer's idle, the turtle's land and the warden's anger-level sounds are played by their
own names. The zoglin plays its angry sound while it has a target. The hoglin plays the sound of what its brain
is doing, and the piglin brute plays its ambient sound only while idle. Still left: the piglin plays its plain ambient
sound in place of the one for its current activity (angry, retreating and so on), and a trading villager doesn't play
its trade sound.

A spawn egg still spawns its mob silently, so `VanillaBlockUse` leaves the ambient sound out of its spawn egg case
(`spawn_egg_on_stone` in `block_use.json`), which records `minecraft:entity.sheep.ambient`.

**Where to start:** play the mob's ambient sound from `UseItemOnPacket.UseSpawnEggAsync`, and drop the exception from
`VanillaBlockUse`. For the activity sounds, override `AmbientSound` in `Piglin.cs` and `Villager.cs`
once those mobs track the activities and trades vanilla's read.
