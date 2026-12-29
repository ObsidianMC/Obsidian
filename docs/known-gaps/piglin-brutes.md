# Piglin brutes

**Status:** open.

The piglin brute runs on vanilla's brain (`PiglinBruteAi.cs`) instead of goals. `PiglinBruteBrainReplay` replays all
ten captured scenarios (`piglin_brute_ticks.json`): the spawn and idling, the stroll back home, the stroll around home,
the choice of target with its melee, two chases through doors, retaliation with the brutes it tells, the
`universal_anger` and `forgive_dead_players` rules, a save and load while angry, and zombification.

## What differs from vanilla

- **Telling piglins.** A brute that's hit gets angry at its attacker and tells the brutes near it. Vanilla's brute tells
  the adult piglins near it too, but Obsidian's piglins still run on goals and have no memory for it.
- **Being told by piglins.** A piglin that's hit angers the brutes near it with vanilla's checks
  (`PiglinBruteAi.AlertFromPiglin`), but it finds them by distance: every brute within 16 blocks. Vanilla's piglin tells
  those its sensor last saw in the box its follow range reaches. An adult that is fleeing tells nobody in vanilla, and
  Obsidian doesn't check that. No captured scenario covers this alert.
- **Picking up weapons.** The brute takes a better axe, but `Mob.PickupEquipmentAsync` settles ties its own way. Between
  two of equal damage, vanilla prefers the one with more enchantments, then the less worn one, then the one with a
  custom name. Obsidian compares the wear only. It also looks for items within 1.5 blocks of the brute's position, where
  vanilla uses the brute's box grown by a block to each side.
- **Follow range of zombies and wither skeletons.** Vanilla gives every spawned mob a small random follow range bonus,
  drawn from the level's random. Obsidian's zombies and wither skeletons get it from `FinalizeBareSpawn`, which the
  replay calls, but not from an ordinary spawn (`FinalizeSpawn`). Vanilla's zombified piglin also gets the zombie's own
  larger bonus as a permanent modifier. Obsidian's rounds it into the base value, and draws floats for its knockback
  resistance and leader's health where vanilla draws doubles (`ZombifiedPiglin.HandleSpawnAttributes`).
- **Fire.** Vanilla's piglins never path through fire and avoid the blocks beside it more than other mobs do
  (path costs of -1 and 16). The brute keeps the default costs.
- **Despawning.** Every brute is persistent from its spawn. Vanilla's may despawn far from players unless something else
  made it persistent.
- **Zombification.** The zombified piglin takes over the brute's place, motion, name, equipment, hurt time, effects,
  silence, lack of gravity, portal cooldown and team, but not its riders, vehicle or leash, nor its fire, fall distance,
  entity tags or custom data, which vanilla hands over too. The effects are copied and the brute's
  immunity checked just before the swap, outside the level's lock, so a change in that instant is missed: an effect a
  command gives or takes then isn't carried over, and a brute made immune then still turns. There is a second
  gap after the swap: a plugin that removes the zombified piglin once it has joined the level, but before its spawn is
  sent, can have its removal reach players first.
- **Other mobs.** Two things vanilla does for every mob, Obsidian does for some only. A stronger hit during the damage
  cooldown is neither heard nor animated for the brute, even when it kills (`Mob.ShowsFullHitsOnly`). Whether a death is
  heard is settled just before the hit's health write, so a plugin that writes the brute's health from another thread
  between the two can make a silent death heard, or a heard one silent. A conversion hands
  over hurt time, effects and the rest above for the brute and the [hoglin](hoglins.md) (`Mob.Zombification`).

## What the replay leaves out

- **Step sounds.** Obsidian doesn't play a mob's step sounds, so they and their seed draws aren't compared.
- **Sound range.** Vanilla sends a mob's sound to players within 16 blocks, more for a louder one. Obsidian sends it to
  every player in entity broadcast range. Sounds vanilla wouldn't send are counted, not compared. For the sound of
  zombifying the replay measures from the packet's position, which is cut to an eighth of a block, so a listener that
  close to the edge of the range could be counted on the wrong side. No captured listener is.
- **Constructor draws.** Vanilla draws a mob's UUID and starting yaw from its random. Obsidian doesn't, so the replay
  takes those five draws itself.
- **Player tick count.** Obsidian's players have none; the capture's is always 0.
- **Sound packets.** Vanilla plays a mob's voice at its position. Obsidian sends a sound that follows the mob
  (`Mob.QueueSound`). It sends by position only the sound of zombifying and the hurt sound of a fall or a damaging
  block. For a sound sent from the mob, the replay checks that the mob is within a block of vanilla's position.
- **Player damage cooldown.** Vanilla counts it from 20 and lets a hit through again at 10. Obsidian counts only the 10
  ticks that protect, so the replay compares those.
- **Pushed players.** Vanilla's server adds a mob's push to a player's motion. Obsidian's pushes other mobs only and
  leaves the player's motion alone. In `piglin_brute_target_priority_and_melee` the replay leaves out the second
  player's sideways motion on ticks 52 to 65, where only the push moves them. Knockback from the brute's hits is
  compared in full.
- **Death order.** Vanilla plays a mob's death sound, then sends the death event. Obsidian sends the event first
  (`Mob.DieAsync`), so the replay takes the two in either order.
- **Navigation speed.** Vanilla's navigation has a speed of 0 until its first path. Obsidian's starts at 1 for every mob
  but the brute, hoglin, zoglin and allay. The replay leaves it out for the zombie and wither skeleton while they have
  no path.
- **Saved equipment.** Vanilla saves a mob's equipment as `equipment` and `drop_chances`. Obsidian saves both in
  `ObsidianEquipment`, a format of its own (`Mob.Persistence.cs`). The replay compares the item, count and drop chance
  in each slot, but not an item's components, which Obsidian saves as bytes.
- **The discarded brute's last move.** Vanilla finishes the tick of a brute that zombified, so the discarded brute moves
  once more. No player sees it. Obsidian ends a mob's tick once it has left the level (`Mob.CanGoOnIn`). The replay
  leaves out that brute's position and motion while Obsidian's stays where the zombified piglin was born.
