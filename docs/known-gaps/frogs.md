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
- **What a tadpole hands its frog.** A frog a tadpole turns into keeps its rotation, motion, name, flags and equipment,
  but not its potion effects, absorption, fall distance or leash, which vanilla's conversion carries over. Every mob
  conversion shares this (`Mob.ConvertToAsync`). The frog also joins the level where the tadpole was and is set up and
  moved to where it fits right after, so clients see it appear there and get its position in a second packet; vanilla
  adds it once it is set up.
- **A tadpole's spawn draws.** Vanilla draws a spawned or bucketed tadpole's follow range bonus and left-handedness from
  the level's random. Here it gets neither and draws nothing. `tadpole_conversion_frog_spawn` differs only in these
  draws and in what the shifted random gives later. Hatching frogspawn must not make them: vanilla's doesn't, and
  `VanillaFrogspawn` checks it.
