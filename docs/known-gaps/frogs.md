# Frogs

- **Follow range precision.** The random follow range bonus a mob gets when it spawns is stored as a float, so a
  frog's follow range matches vanilla's only to a float's precision.
- **What eaten prey drops.** A slime a frog eats drops zero to two slime balls instead of one, and a magma cube drops no
  froglight. Both still use their own hard-coded drops: vanilla's tables ask who dealt the damage, which variant of frog
  it was and how big the cube is, and the loot code supports none of these conditions (see
  [plugin entities](plugin-entities.md)). The drop also starts half a block above the prey, where vanilla puts it at
  its feet, and a dying mob isn't shown in the dying pose. The captured `tongue_reach_slime` and
  `tongue_magma_and_survivor` scenarios differ only in these.
- **Slimes landing after a reload.** Vanilla saves whether a slime or magma cube was on the ground (`wasOnGround`).
  Here it isn't saved, so one standing on the ground squishes once when its chunk loads.
- **Keys every mob's save has.** A frog's own keys match vanilla's, but the ones all mobs share don't. Missing are
  `DeathTime`, `FallFlying`, `HurtTime`, `Invulnerable`, `current_impulse_context_reset_grace_time` and `fall_distance`
  (saved as `FallDistance`). `CustomNameVisible`, `Glowing`, `NoAI`, `NoGravity`, `Silent` and `TicksFrozen` are saved
  even at their defaults, where vanilla leaves them out, and equipment, effects and attachments have keys of their own.
  The captured `shore_search_and_lay_spawn` and `pregnant_reload_then_lay` scenarios differ only in these.
