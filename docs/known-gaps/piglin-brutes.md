# Piglin brutes

**Status:** open.

The piglin brute runs on vanilla's brain (`PiglinBruteAi.cs`) instead of goals. `PiglinBruteBrainReplay` replays six
of the ten captured scenarios (`piglin_brute_ticks.json`): the spawn and idling, the stroll back home, the stroll
around home, the choice of target with its melee, and two chases through doors. The other four aren't replayed yet.

## What differs from vanilla

- **Telling piglins.** A brute that's hit gets angry at its attacker and tells the brutes near it. Vanilla's tells the
  adult piglins near it too, but Obsidian's piglins still run on goals and have no memory for it.
- **Telling brutes and universal anger.** What a brute tells the others, and what the `universal_anger` rule changes,
  follow vanilla's rules, but no replayed capture checks them yet.
- **Fire.** Vanilla's piglins never path through fire and avoid the blocks beside it more than other mobs do
  (path costs of -1 and 16). The brute keeps the default costs.
- **Despawning.** Every brute is persistent from its spawn. Vanilla's may despawn far from players unless something else
  made it persistent.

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
