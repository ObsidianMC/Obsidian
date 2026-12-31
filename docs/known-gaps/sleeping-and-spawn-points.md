# Sleeping and spawn points


**Status:** mostly done. Players sleep in beds, skip the night by `players_sleeping_percentage`, and respawn at
their bed or charged respawn anchor, saved in vanilla's `respawn` field (see `PlayerBase.Sleeping`).

- Unlike vanilla's, a respawn anchor next to water explodes like any other.
- Waking and respawning at a bed or straw bed stand the player up by vanilla's
  `AbstractBedBlock.findStandUpPosition` (`BedBlocks.StandUpPosition`); a respawn anchor still uses Obsidian's own
  first free spot around it, not vanilla's `RespawnAnchorBlock.findStandUpPosition` order.
- `/spawnpoint` doesn't set a forced respawn point yet.
- A player using a bed a villager sleeps in is told it is occupied; vanilla wakes the villager as well
  ([villagers](villagers.md)).
- **Damage while asleep.** Vanilla's `LivingEntity.hurtServer` wakes a sleeper before checking the hurt cooldown,
  so a hit refused by that cooldown can still wake them. Obsidian's shared player damage path leaves the player
  in bed. Keep the night from skipping with a second player, then capture a nonlethal hit and a cooldown-refused
  hit on a sleeper. Compare the sleep state and the position used for knockback.
