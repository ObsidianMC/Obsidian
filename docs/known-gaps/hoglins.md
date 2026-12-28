# Hoglins

**Status:** open.

`HoglinBrainReplay` compares the hoglin with three of the ten captured scenarios (`hoglin_ticks.json`). This page lists
what the replay leaves out.

## What the replay leaves out

- **Step sounds.** Obsidian doesn't play a mob's step sounds, so they and their seed draws aren't compared.
- **Sound range.** Vanilla sends a mob's sound to players within 16 blocks, more for a louder one. Obsidian sends it to
  every player in entity broadcast range. Sounds vanilla wouldn't send are counted, not compared.
- **Constructor draws.** Vanilla draws a mob's UUID and starting yaw from its random. Obsidian doesn't, so the replay
  takes those five draws itself.
- **Player tick count.** Obsidian's players have none; the capture's is always 0.
