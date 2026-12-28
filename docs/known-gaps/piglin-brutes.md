# Piglin brutes

**Status:** open.

The piglin brute runs on vanilla's brain (`PiglinBruteAi.cs`) instead of goals. `PiglinBruteBrainReplay` replays all
ten captured scenarios (`piglin_brute_ticks.json`): the spawn and idling, the stroll back home, the stroll around home,
the choice of target with its melee, two chases through doors, retaliation with the brutes it tells, the
`universal_anger` and `forgive_dead_players` rules, a save and load while angry, and zombification.

## What differs from vanilla

- **Telling piglins.** A brute that's hit gets angry at its attacker and tells the brutes near it. Vanilla's brute tells
  the adult piglins near it too, but Obsidian's piglins still run on goals and have no memory for it.
- **Fire.** Vanilla's piglins never path through fire and avoid the blocks beside it more than other mobs do
  (path costs of -1 and 16). The brute keeps the default costs.
- **Despawning.** Every brute is persistent from its spawn. Vanilla's may despawn far from players unless something else
  made it persistent.
- **Zombification.** The zombified piglin takes over the brute's place, motion, name, equipment, hurt time and effects,
  but not its riders, vehicle, leash, fire, fall distance, silence, entity tags or team, which vanilla hands over too.
- **Other mobs.** Two things vanilla does for every mob, Obsidian does for some only: a stronger hit during the damage
  cooldown plays no second hurt sound for the brute (`Mob.PlaysFollowUpHurtSound`), and a conversion hands over hurt
  time and effects for the brute and the [hoglin](hoglins.md) (`handsOver` of `Mob.ConvertToAsync`).

## What the replay leaves out

- **Step sounds.** Obsidian doesn't play a mob's step sounds, so they and their seed draws aren't compared.
- **Sound range.** Vanilla sends a mob's sound to players within 16 blocks, more for a louder one. Obsidian sends it to
  every player in entity broadcast range. Sounds vanilla wouldn't send are counted, not compared.
- **Constructor draws.** Vanilla draws a mob's UUID and starting yaw from its random. Obsidian doesn't, so the replay
  takes those five draws itself.
- **Player tick count.** Obsidian's players have none; the capture's is always 0.
- **Sound packets.** Vanilla plays a mob's voice at its position. Obsidian sends a sound that follows the mob
  (`Mob.QueueSound`). The replay checks that the mob is within a block of vanilla's position.
- **Player damage cooldown.** Vanilla counts it from 20 and lets a hit through again at 10. Obsidian counts only the 10
  ticks that protect, so the replay compares those.
- **Pushed players.** Vanilla's server adds a mob's push to a player's motion. Obsidian's pushes other mobs only and
  leaves the player's motion alone. The replay leaves out that motion from the first tick a mob's box meets theirs.
- **Death order.** Vanilla plays a mob's death sound, then sends the death event. Obsidian sends the event first
  (`Mob.DieAsync`), so the replay takes the two in either order.
- **Navigation speed.** Vanilla's navigation has a speed of 0 until its first path. Obsidian's starts at 1 for every mob
  but the brute. The replay leaves it out for the zombie and wither skeleton while they have no path.
- **Saved equipment.** Vanilla saves a mob's equipment as `equipment` and `drop_chances`. Obsidian saves both in
  `ObsidianEquipment`, a format of its own (`Mob.Persistence.cs`). The replay compares the item, count and drop chance
  in each slot, but not an item's components, which Obsidian saves as bytes.
- **The discarded brute's last move.** Vanilla finishes the tick of a brute that zombified, so the discarded brute moves
  once more. No player sees it. Obsidian ends a mob's tick once it has left the level (`Mob.CanGoOnIn`). The replay
  leaves out that brute's position and motion while Obsidian's stays where the zombified piglin was born.
