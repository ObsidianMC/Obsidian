# Tadpoles

**Status:** open.

The tadpole runs on vanilla's brain beside its inherited fish goals, swims with vanilla's smooth swimming control and
`AbstractFish`'s water travel, and plays the fish swim sound as its moves add up. `TadpoleBrainReplay` replays four
whole-tadpole captures (`tadpole_ticks.json`) and matches every field of every tick. These parts of the tadpole are
still Obsidian's own, or not covered by those captures:

- **A burning tadpole doesn't look for water when it panics.** Vanilla's `AnimalPanic`, for a mob on fire, first looks
  for water within a Manhattan distance of 5 across and 1 up or down (none if the mob's own block has a collision
  shape; a mob two blocks wide needs a 2 by 2 patch) and runs to the bottom centre of the first water block it finds.
  `AnimalPanicBehavior` in `Obsidian/Entities/AI/Brain/AnimalBehaviors.cs` always runs to a random position instead.
  No capture case sets the tadpole on fire.
- **The fish flop draws an extra yaw.** On land, `Fish.TickMobAsync` draws two floats for the flop's sideways push,
  as vanilla's `AbstractFish.aiStep` does, then a third for a new yaw, which vanilla doesn't draw. Every draw from the
  mob's random after a flop is one behind vanilla's. Vanilla also flops only after a vertical collision and works the
  push out as `(r * 2 - 1) * 0.05` rather than `(r - 0.5) * 0.1`, which can round differently. No capture case
  leaves the water.
- **A wild tadpole can despawn.** Vanilla's `Tadpole.fromBucket()` is always true and its `setFromBucket` does nothing,
  so a tadpole never despawns when far from players, always needs custom persistence and saves `FromBucket` as true,
  while the synched `FromBucket` flag it sends clients stays false. Obsidian's tadpole keeps the fish's own
  `FromBucket`: false for a wild tadpole, which can then despawn, and true for one released from a bucket, which it
  sends and saves. The capture makes its tadpole persistent, so it never checks despawning.
- **Feeding just before it grows up.** Vanilla works out a slime ball's growth in whole seconds, so feeding a tadpole
  with fewer than 200 ticks left, ten for example, adds no age. It still goes through the age setter, which turns the
  tadpole into a frog once it is old enough. Obsidian always adds at least one tick (`Tadpole.InteractAsync`) and leaves
  the conversion to the tadpole's own tick. No capture covers it.
- **What the captures don't reach.** The four cases keep the tadpole in a pool: idle swimming, temptation by a held
  slime ball and its cooldown, a hit, panic and recovery, and two brain reloads. Nothing checks it out of water (the
  smooth swimming control's out-of-water branch and air travel), feeding, age locking, bucket capture or burning.
  `TadpoleBrainReplay` excludes no field or draw from the cases it has. Growing into a frog is checked by
  `FrogBrainReplay` ([frogs](frogs.md)).
- **Walking to the look target isn't reached.** The idle gate's `SetWalkTargetFromLookTarget` runs only when the swim
  stroll finds no position or the tadpole is out of water, which no case reaches, so the walk to an entity look target
  (its block taken at the feet, as vanilla's `EntityTracker` gives it) is unchecked. Each case's lists of nearby
  entities hold the player alone, so their order isn't checked either.
- **The reload rows' saves are narrow.** The saved `Brain` compounds hold only vanilla's own memories, none with a
  time to live and no unknown keys, so loading a ttl and writing back an unknown key aren't checked against vanilla.
- **Other fish don't share the tadpole's travel.** Vanilla gives every fish `AbstractFish`'s water travel and swim
  sound. Only the tadpole uses them (`Fish.SwimInWater`); cod, salmon, pufferfish and tropical fish keep
  `VolumeMovement.Travel` and Obsidian's approximation of `FishMoveControl` in `VolumeMoveControl`, and play no swim
  sound, until a whole-fish capture checks them.

**Where to start:** capture a tadpole on fire beside water and one stranded on land, then match the panic's water
search and the flop's draws; make the tadpole's `FromBucket` always true for despawning and saving, false in its
metadata; then capture a cod and move the other fish onto `Fish.SwimInWater`.
