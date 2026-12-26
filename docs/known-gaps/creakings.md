# Creakings

**Status:** open.

The creaking runs on vanilla's creaking brain (`CreakingAi.cs`) instead of goals: the nearest-living and nearest-player
sensors; a core activity that swims while it can move, looks at its look target and walks to its walk target; an idle
activity that, once active, picks the nearest player it may attack, glances at any entity within 8 blocks, and strolls,
walks to what it looks at or waits; and a fight activity, while it has a target and can move, that walks to the target
until it's in reach, hits it every 40 ticks and drops it once the last scan no longer has it. Before each AI step it
goes through the players of its last scan (`Creaking.CheckCanMoveAsync`): one it may attack who looks at it, with
nothing that blocks sight between them, wakes it within 12 blocks and freezes it while it's active; with none it may
attack left, it goes dormant. Frozen, its navigation and controls don't tick and nothing knocks it back.

`CreakingBrainReplay` replays 15 whole-creaking captures (`creaking_ticks.json`) and matches every field of every tick
except what its five named exclusions leave out: step sounds ([mob step sounds](mob-step-sounds.md)), sounds beyond
vanilla's hearing range ([camels](camels.md)), a dead creaking's movement, path, target and, once removed, memories
([camels](camels.md), "A dying horse stops its AI step"), and the two below. These parts are still Obsidian's own, or
not covered by those captures:

- **A player's motion after the first hit isn't compared.** A vanilla mob pushes a player it touches, which Obsidian's
  doesn't ([camels](camels.md), "Only horses are pushed"), and the capture's players aren't ticked, so each push stays
  in their motion. The replay compares it through the first hit's knockback, so the knockback later hits give the
  player isn't compared.
- **The death event comes before the death sound.** Vanilla's `LivingEntity.hurtServer` plays the death sound, then
  `die` sends entity event 3. `Mob.DieAsync` sends the event first, for every mob. The replay compares the two in
  Obsidian's order.
- **A creaking bound to a heart keeps Obsidian's own rules.** No capture has one. A creaking with a home position
  shrugs off every hit but a creative player's (`CanTakeDamage`), walks straight home from over 32 blocks away, tears
  down for 45 ticks and is removed once its heart is gone. Vanilla's `Creaking.hurtServer` lets damage that bypasses
  invulnerability through, shows the invulnerable animation at most every 8 ticks and tells the heart; its
  `HomeNodeEvaluator` keeps paths within 32 blocks of home, and its path costs change; it dies once the heart no longer
  protects it, and its `tearDown` shows particles and plays the death sound. A player stuck in it
  (`playerIsStuckInYou`) isn't noticed. A creative player's hit that gets through to a heart-bound creaking plays the
  sway sound (`Creaking.HurtSound`), where vanilla wouldn't let that hit through at all.
- **Every creaking is immune to fire.** Vanilla's `Creaking.fireImmune` is true only for one bound to a heart, or if
  its entity type is.
- **A disguised player freezes it.** Vanilla's `checkCanMove` ignores the look of a player wearing a gaze disguise (a
  carved pumpkin) once the creaking is active. Obsidian's doesn't read the helmet.
- **A teammate's look counts.** Vanilla's `checkCanMove` skips a player allied to the creaking. Obsidian's look check
  doesn't read teams, so a teammate wakes and freezes it, though its brain doesn't attack them.
- **A dead creaking stops watching.** Vanilla's `aiStep` checks the players' looks until it's removed, so one that dies
  can still freeze, unfreeze or wake. Obsidian's keeps the state it died in.
- **A look from the player it already has as its target raises no `Provoked`.** When a plugin has set a dormant
  creaking's target to a player who then looks at it, it wakes without the event, since the target path raises none for
  a change to the same target (`Mob.ChangeTargetAsync`). Setting the target raised one for the plugin's own reason.
- **A handler that cancels the `Forgotten` of a creaking going dormant keeps it awake.** It asks again each tick until
  one goes through, and its fight activity may ask a second time the same tick ([mob brains](mob-brains.md)).
- **Freezing and unfreezing override a plugin's own pause of its goals.** The creaking pauses the goals plugins gave it
  while it's frozen and resumes them once it can move, as it did before it had a brain, so goals a plugin paused itself
  resume on the next tick it can move.
- **It makes no game events as it wakes, goes dormant, freezes or unfreezes.** Vanilla sends `entity_action` each time,
  which sculk hears. `MobGameEvent` has no such event.
- **No other mob splashes.** Vanilla's `Entity.doWaterSplashEffect` runs for any entity that comes into water, and
  draws from its random. `Creaking.Splash` does it for the creaking; Obsidian's other mobs make no splash. Its volume
  comes from how far the creaking moved, where vanilla's comes from its velocity, which differs when a block stops it.
  Water that flows onto a creaking splashes after its ambient sound draws, where vanilla's comes before.
- **Other mobs' swimming measures the water 0.001 too low.** Vanilla's `EntityFluidInteraction` measures depth from
  the feet; `MobTerrain.FluidHeight` starts 0.001 above them, so a mob within that of its 0.4 threshold doesn't swim.
  The creaking's `SwimBehavior` makes up for it (`fromFeet`), which `creaking_swims_only_when_unfrozen` needs at tick
  132; the camel, armadillo and ghastling don't.
- **Melee reach** has the differences [zoglins](zoglins.md) lists.
- **Rules no capture tells apart.** Taking any of these out leaves every scenario matching: keeping a jump request made
  while frozen for when it can move, zeroing the walking speed while frozen, refusing a hit's knockback before the
  random draws that pick a direction for an attacker almost on top of it, not hitting on the tick it freezes, and
  dropping a target the last scan no longer has before the creaking itself goes dormant.
- **Uncaptured paths.** Reloads, two players it could attack at different distances once it's active, and a creaking
  with a plugin's goals or a plugin's target have no capture. A dormant creaking given a target fights it, as vanilla's
  would: vanilla's fight activity needs only the attack-target memory, and `Creaking.doHurtTarget` doesn't check that
  it's active. `CreakingMobTargetEvents` checks the target events, that a plugin's goals pause while it's frozen, and
  that an attack swings its arm once, from a plugin's melee goal or its brain.
