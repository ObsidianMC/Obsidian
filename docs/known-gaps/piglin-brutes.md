# Piglin brutes

**Status:** open.

The piglin brute runs on vanilla's brain (`PiglinBruteAi.cs`) instead of goals. `PiglinBruteBrainReplay` replays three
of the ten captured scenarios (`piglin_brute_ticks.json`): the spawn and idling, the stroll back home and the stroll
around home. The other seven (doors, fighting, reloading and conversion) aren't replayed yet.

## What differs from vanilla

- **Retaliation.** A brute that's hit doesn't get angry at its attacker or tell the piglins near it. It fights the
  players, withers and wither skeletons it sees, but not, say, an iron golem that hits it. The brain already reads the
  `angry_at` memory; nothing writes it yet.
- **Doors.** The brain uses the copper golem's door behaviour, which knows wooden doors only and doesn't keep a door
  open for another brute on its way through.
- **Fighting.** The fight activity is built from the shared combat behaviours, but no captured fight checks it yet.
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
