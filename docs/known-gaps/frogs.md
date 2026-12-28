# Frogs

- **Follow range precision.** The random follow range bonus a mob gets when it spawns is stored as a float, so a
  frog's follow range matches vanilla's only to a float's precision.
- **Slimes landing after a reload.** Vanilla saves whether a slime or magma cube was on the ground (`wasOnGround`).
  Here it isn't saved, so one standing on the ground squishes once when its chunk loads.
