# Hoglins

**Status:** open.

The hoglin runs vanilla's brain (`HoglinAi`): its sensors, its core, idle, fight and avoid activities, how it calms
down near a repellent and walks away from it, how it reacts to a hit, and how it calls the hoglins it sees to attack or
to retreat. These parts are missing:

- **Blocked attacks.** An adult's attack that a shield blocks doesn't throw the defender.
- **Who fed it.** Vanilla saves the player who last made an animal ready to breed (`LoveCause`). Obsidian keeps it only
  while the animal is loaded.
- **Breeding experience.** Vanilla drops it as one orb. Obsidian splits it into orbs of the usual sizes, as for most
  animals, so 2, 4, 5 or 6 experience drops as more than one.
- **A baby's experience.** Vanilla's baby drops 3 experience, Obsidian's none.

`HoglinBrainReplay` compares the hoglin with the ten captured scenarios (`hoglin_ticks.json`). This page lists
what the replay leaves out.

Vanilla applies a held weapon's attack damage to every mob as its tick begins. In Obsidian the hoglin and the zoglin do
the same, but each species that counts its weapon does so on its own, and the others hit without it.

## What the replay leaves out

- **Step sounds.** Obsidian doesn't play a mob's step sounds, so they and their seed draws aren't compared.
- **Sound range.** Vanilla sends a mob's sound to players within 16 blocks, more for a louder one. Obsidian sends it to
  every player in entity broadcast range. Sounds vanilla wouldn't send are counted, not compared.
- **Constructor draws.** Vanilla draws a mob's UUID and starting yaw from its random. Obsidian doesn't, so the replay
  takes those five draws itself.
- **Player tick count.** Obsidian's players have none; the capture's is always 0.
- **Player pushes.** Vanilla's server moves a player a mob touches. Obsidian leaves that push to the player's client, so
  the player's motion isn't compared from the first touch on.
- **Player damage cooldown.** Vanilla counts it from 20 and lets a hit through at 10. Obsidian counts only those first
  10 ticks, so the last 10 aren't compared.
- **Ordinary piglins.** Obsidian's piglin still runs on goals and spawns with its own draws and gear. The replay leaves
  out its spawn draws, equipment, loot pickup, follow range, attack damage and navigation speed, and its age and size at
  the spawn. It then gives the piglin its captured age, moves its random and the level's to where vanilla's spawn left
  them, and takes the level draw vanilla's piglin makes for its hunting cooldown when a hoglin hurts it. It prints each
  of these steps. The piglin's position, motion, health, hurt state, sounds and other draws are compared.
- **Navigation speed.** Vanilla's navigation has a speed of 0 until its first path. Obsidian's starts at 1 for the
  zombie, as for most mobs. The replay leaves it out for the zombie while it has no path. The hoglin's and the zoglin's
  start at 0.
- **The discarded hoglin's last move.** Vanilla finishes the tick of a hoglin that turned into a zoglin, so the discarded
  hoglin moves once more. No player sees it. Obsidian ends a mob's tick once it has left the level (`Mob.CanGoOnIn`). The
  replay leaves out that hoglin's position and motion while Obsidian's stays where the zoglin was born.
- **Sound packets.** Vanilla plays a mob's voice at the spot the mob is at. Obsidian sends every mob's sounds from the
  mob, so they follow it. The replay compares where the mob was with where vanilla's sound was.
