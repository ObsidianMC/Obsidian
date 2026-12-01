# Armadillos

**Status:** open.

The armadillo runs on vanilla's armadillo brain (`ArmadilloAi.cs`): swimming, environmental panic, looking and
walking (not while scared), the temptation and gaze cooldowns, rolling out once danger is gone, glancing at players,
breeding, following temptation or an adult, looking around, strolling or waiting, and the panic activity's roll up,
peek and unroll. The scare sensor checks, every 5 ticks, the living entities the 20-tick nearest-living scan last
found, and a scare or a hit from a living entity is danger for 80 ticks. Its spawn finalization draws Mob's spawn
draws from the level's random, and its constructor draws the first scute time from its own. `ArmadilloBrainReplay`
replays four whole-armadillo captures (`armadillo_ticks.json`) and matches every field of every tick except what its
two named exclusions leave out (step sounds, [mob step sounds](mob-step-sounds.md), and sounds beyond vanilla's
hearing range, [camels](camels.md)). These parts are still Obsidian's own, or not covered by those captures:

- **The last attacker isn't saved.** Vanilla saves `last_hurt_by_mob` and `ticks_since_last_hurt_by_mob`, so a
  reloaded armadillo is still scared by whoever hurt it in the last 100 ticks (`Armadillo.isScaredBy`). Obsidian's
  `Mob.LastAttacker` isn't saved, so after a reload that attacker scares it only if it sprints, rides or is undead.
  The capture's reloads come after the attacker has lapsed.
- **No `entity_action` game event.** Vanilla's `rollUp` and `rollOut` emit `GameEvent.ENTITY_ACTION`, which sculk
  sensors and wardens hear. `MobGameEvent` has no such event, so Obsidian emits none.
- **Undead are Obsidian's list, not the tag.** `Armadillo.IsScaredBy` reads `CombatEffects.IsUndead`, not the
  `minecraft:undead` entity type tag vanilla reads, and no capture has an undead mob near an armadillo.
- **Uncaptured paths.** Environmental damage (the panic and the roll out it causes), a scared armadillo's halved
  damage, swimming, leashes and riding (which keep it from staying rolled up), breeding, a baby following an adult,
  brushing and the scute drop follow vanilla's code but no capture covers them. The scute time is drawn in the
  constructor from the armadillo's own random before the capture seeds it, so the capture doesn't record it. Two
  armadillos that overlap aren't pushed apart in Obsidian ([camels](camels.md), "Only horses are pushed").
- **One capture run found no entities.** Of six runs of the capture tool while this fixture was made, one recorded
  every armadillo with an empty nearest-living memory from the start; each of the other five matched another run of
  the same input byte for byte. Re-record twice and compare before trusting a new run.
