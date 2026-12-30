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
is doing. The piglin brute plays its ambient sound only while idle, and the piglin, also only while idle, the sound of
what it notices (angry, retreating and so on). Still left: a trading villager doesn't play its trade sound.

A spawn egg still spawns its mob silently, so `VanillaBlockUse` leaves the ambient sound out of its spawn egg case
(`spawn_egg_on_stone` in `block_use.json`), which records `minecraft:entity.sheep.ambient`.

**Where to start:** play the mob's ambient sound from `UseItemOnPacket.UseSpawnEggAsync`, and drop the exception from
`VanillaBlockUse`. For the trade sound, override `AmbientSound` in `Villager.cs` once it tracks the trades
vanilla's reads.

## Sound delivery

- **Range.** `Mob.QueueSound` filters by vanilla's sound range for these sounds, 16 blocks or 16 times the volume
  when volume exceeds 1. `PacketBroadcaster.QueuePacketToLevelInRange` still limits those recipients to the entity
  broadcast range, so a loud sound can stop there. Sounds that send a packet directly through that broadcaster,
  such as the one in `AllayAi.Throw`, use the entity broadcast range alone. `BreezeWindCharge.Splash` also uses
  `ProjectileBlockHits.PlaySound`, whose recipient range is horizontal from the floored position. Vanilla hears
  that splash within 16 blocks in 3D from the charge. The capture has a near listener. Add listeners at different
  heights and at the edges of both ranges.
  Vanilla's `ServerLevel.playSeededSound` passes the event's radius directly to `PlayerList.broadcast`.
  Obsidian's `PlayerBase.PlayPlayerSound` also applies the horizontal entity broadcast cap to the player's hurt,
  death and thorns sounds. Set the cap to 10 blocks and record a same-level observer 12 blocks from the player
  and one 20 blocks from the warden during its volume-3 charge and boom, whose sound radius is 48 blocks.
  See [Breezes](breezes.md#summoning-and-iron-golems) for the iron golem's crack cue under the same cap.
- **Packet type.** `Mob.QueueSound` sends a `SoundEntityPacket`, which follows the tracked mob. Vanilla sends
  some of these sounds at the position where they were played. `BreezeBrainReplay` names this exclusion
  `the packet type of a sound the breeze makes at its own position`. It accepts an entity sound for a vanilla
  positioned sound only when the recorded position matches the breeze's position at the start or end of the
  tick. Start at the sound call site so it can pass the position at playback time.

## Sound checks requiring a plugin or a second thread

- **Recipients moving during a sound.** `Mob.QueueSound` builds a list of players to exclude, then the broadcaster
  selects recipients in a second pass. A player crossing the sound boundary between the passes can receive or
  miss the sound based on the first sample. Vanilla checks each player's distance once. Start with a sound range
  parameter on `IPacketBroadcaster` so one pass can choose recipients and preserve the later level check.
  The same applies to `PlayerBase.PlayPlayerSound`. Vanilla's `PlayerList.broadcast` checks each listener's range
  as it sends. With an entity broadcast cap above 17 blocks, move a same-level observer from 15 to 17 blocks
  between Obsidian's passes and check for an out-of-range hurt sound. Reverse the move and check for a missed sound.
  Also check an observer who starts outside the entity broadcast range and enters it for the second pass.
