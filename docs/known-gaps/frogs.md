# Frogs

- **Follow range precision.** The random follow range bonus a mob gets when it spawns is stored as a float, so a
  frog's follow range matches vanilla's only to a float's precision.
- **Slimes landing after a reload.** Vanilla saves whether a slime or magma cube was on the ground (`wasOnGround`).
  Here it isn't saved, so one standing on the ground squishes once when its chunk loads.
- **What a tadpole hands its frog.** A frog a tadpole turns into keeps its rotation, motion, name, flags and equipment,
  but not its potion effects, absorption, fall distance or leash, which vanilla's conversion carries over. Every mob
  conversion shares this (`Mob.ConvertToAsync`). The frog also joins the level where the tadpole was and is set up and
  moved to where it fits right after, so clients see it appear there and get its position in a second packet; vanilla
  adds it once it is set up.
- **Keys every mob's save has.** A frog's own keys match vanilla's, but the ones all mobs share don't. Missing are
  `DeathTime`, `FallFlying`, `HurtTime`, `Invulnerable`, `current_impulse_context_reset_grace_time` and `fall_distance`
  (saved as `FallDistance`), and for a mob that was hurt `last_hurt_by_mob`, `last_hurt_by_player`,
  `last_hurt_by_player_memory_time` and `ticks_since_last_hurt_by_mob`, which aren't saved at all.
  `CustomNameVisible`, `Glowing`, `NoAI`, `NoGravity`, `Silent` and `TicksFrozen` are saved even at their defaults,
  where vanilla leaves them out, and equipment, effects and attachments have keys of their own. `FrogBrainReplay`
  leaves these keys out of the lists of a saved frog's keys and compares every other key.
