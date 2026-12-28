# Hoglins

**Status:** open.

The hoglin runs vanilla's brain (`HoglinAi`): its sensors, its core, idle, fight and avoid activities, and how it calms
down near a repellent and walks away from it. These parts are missing:

- **Reacting to a hit.** A hit hoglin doesn't turn on its attacker, a hit baby doesn't flee, and neither forgets that
  it's pacified or breeding.
- **The herd.** An attacking hoglin doesn't call the hoglins it sees to its target, and doesn't retreat with them from
  piglins that outnumber them. So unless a plugin gives it something to avoid, its avoid activity never runs.
- **Blocked attacks.** An adult's attack that a shield blocks doesn't throw the defender.
- **Breeding while pacified.** Vanilla doesn't let a pacified hoglin fall in love.
- **Who fed it.** Vanilla saves the player who last made an animal ready to breed (`LoveCause`). Obsidian keeps it only
  while the animal is loaded.
- **A baby's experience.** Vanilla's baby drops 3 experience, Obsidian's none.

`HoglinBrainReplay` compares the hoglin with three of the ten captured scenarios (`hoglin_ticks.json`). This page lists
what the replay leaves out.

## What the replay leaves out

- **Step sounds.** Obsidian doesn't play a mob's step sounds, so they and their seed draws aren't compared.
- **Sound range.** Vanilla sends a mob's sound to players within 16 blocks, more for a louder one. Obsidian sends it to
  every player in entity broadcast range. Sounds vanilla wouldn't send are counted, not compared.
- **Constructor draws.** Vanilla draws a mob's UUID and starting yaw from its random. Obsidian doesn't, so the replay
  takes those five draws itself.
- **Player tick count.** Obsidian's players have none; the capture's is always 0.
- **Velocity mark.** Vanilla marks an entity whose velocity a hit or throw changed (`syncVelocity`) and sends it with
  the entity's next update. Obsidian sends the velocity at once and keeps no mark. The replay leaves the mark out where
  vanilla's is false, as it is throughout the three scenarios. A true one would still show as a difference.
- **Sound packets.** Vanilla plays a mob's voice at the spot the mob is at. Obsidian sends every mob's sounds from the
  mob, so they follow it. The replay compares where the mob was with where vanilla's sound was.
