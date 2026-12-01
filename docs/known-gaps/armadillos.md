# Armadillos

**Status:** open.

The armadillo runs on vanilla's armadillo brain (`ArmadilloAi.cs`): swimming, environmental panic, looking and
walking (not while scared), the temptation and gaze cooldowns, rolling out once danger is gone, glancing at players,
breeding, following temptation or an adult, looking around, strolling or waiting, and the panic activity's roll up,
peek and unroll. The scare sensor checks, every 5 ticks, the living entities the 20-tick nearest-living scan last
found, and a scare or a hit from a living entity is danger for 80 ticks; an attacker that has died since no longer
scares it. A scared armadillo's reduced damage is taken in `Mob`'s shared damage path, so a hit it reduces to nothing
still goes through the hurt cooldown and refreshes the danger or, from fire and the like, rolls it out. A danger
memory with no time to live (from a save) never runs out. Its spawn finalization draws Mob's spawn draws from the
level's random, and the first scute time is drawn from its own random right after the brain's sensor delays.
`ArmadilloBrainReplay` replays eight whole-armadillo captures (`armadillo_ticks.json`) and matches every field of
every tick except what its two named exclusions leave out (step sounds, [mob step sounds](mob-step-sounds.md), and
sounds beyond vanilla's hearing range, [camels](camels.md)). These parts are still Obsidian's own, or not covered by
those captures:

- **The last attacker isn't saved.** Vanilla saves `last_hurt_by_mob` and `ticks_since_last_hurt_by_mob`, so a
  reloaded armadillo is still scared by whoever hurt it in the last 100 ticks (`Armadillo.isScaredBy`). Obsidian's
  `Mob.LastAttacker` isn't saved, so after a reload that attacker scares it only if it sprints, rides or is undead.
  The capture's reloads come after the attacker has lapsed.
- **No `entity_action` game event.** Vanilla's `rollUp` and `rollOut` emit `GameEvent.ENTITY_ACTION`, which sculk
  sensors and wardens hear. `MobGameEvent` has no such event, so Obsidian emits none.
- **Undead are Obsidian's list, not the tag.** `Armadillo.IsScaredBy` reads `CombatEffects.IsUndead`, not the
  `minecraft:undead` entity type tag vanilla reads, and no capture has an undead mob near an armadillo.
- **A burning armadillo doesn't look for water.** Vanilla's `AnimalPanic` sends a burning animal to water within
  reach before any random spot. Obsidian's `AnimalPanicBehavior`, which the camel shares, always picks a random spot.
  The fire case (`armadillo_zero_damage_hits`) has no water near.
- **Damage doesn't end love.** As for the camel ([camels](camels.md), "Breeding's ending isn't vanilla's order"),
  vanilla's `Animal.hurtServer` ends an animal's love and Obsidian's doesn't; a hit that rolls the armadillo up ends
  it through `RollUp`, as vanilla's `rollUp` does.
- **The scute drops from Obsidian's shared helper.** `Mob.DropItem` spawns the scute half a block above the
  armadillo with no horizontal scatter, where vanilla's `spawnAtLocation` spawns it at the armadillo's feet with a
  small random push, and neither the brushed scute nor the shed one comes from the `armadillo_brush` and
  `armadillo_shed` loot tables. Rows don't record dropped items.
- **Uncaptured paths.** Shedding a scute on its own (the capture's scenarios are shorter than the 6000 ticks it
  takes), the `entity_interact` and `entity_place` game events that brushing and shedding emit (rows don't record
  game events), drowning and dragon-breath damage on a scared armadillo (they take the same reduction as a hit, which
  `armadillo_zero_damage_hits` covers), swimming, leashes and riding (which keep it from staying rolled up), a bred
  baby, and a baby following an adult follow vanilla's code but no capture covers them. Two armadillos that overlap
  aren't pushed apart in Obsidian ([camels](camels.md), "Only horses are pushed").
- **One capture run found no entities.** Of six runs of the capture tool while the first fixture was made, one
  recorded every armadillo with an empty nearest-living memory from the start. The capture now fails, without writing
  the fixture, unless the level's entity query finds the player and every mob before the first tick and after the
  last. Re-record twice and compare before trusting a new run.
