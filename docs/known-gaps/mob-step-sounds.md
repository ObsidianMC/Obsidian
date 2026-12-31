# Mob step sounds


**Status:** open.

As a vanilla entity moves, it adds the distance it walked to `moveDist` (`Entity.applyMovementEmissionAndPlaySound`).
Each time that passes `nextStep`, it plays a step sound from the block it stands on (`vibrationAndSoundEffectsFromBlock`).
A mob plays its own step sound in place of the block's when it has one (`playStepSound`, such as `entity.cow.step`).
A horse plays `entity.horse.step_wood` on wood and gallops when ridden fast. Each sound draws a seed from the level's sound
seed stream. Obsidian's shared mob movement emitter plays no step sounds. The warden has its own
movement path in `Warden.Movement.cs`. It plays `entity.warden.step` at volume 10 when the grounded
step-distance threshold is crossed outside of swimming. In water the path can emit a swim vibration
without a swim sound. See [Wardens](wardens.md#movement-and-summoning).

`MobAiTickReplay` leaves these sounds out of its comparison through its `StepSounds` exclusion. It drops every
`.step`, `.step_wood` and `.gallop` sound from vanilla's ticks along with the two sound-seed draws its seed is made
of, then skips those two draws at the same point in Obsidian's sound stream, so the sounds before and after them
still line up. The capture doesn't record which draws each sound took. The replay finds them by value instead: a
sound's seed is two consecutive 32-bit draws combined as `nextLong` combines them. A step sound whose seed matches no
such pair of the tick's draws (one seeded from some other random) fails the replay, naming the tick, rather than
dropping draws that belong to another sound. The captured `mob_ai_ticks.json` has step sounds in these scenarios:

- `cow_competing_goals`: 14, the first at tick 43.
- `skeleton_ranged_and_look`: 11, the first at tick 33.
- `cow_ambient`: 5, the first at tick 122.
- `zombie_chase_attack_failed_path`: 2, at ticks 17 and 135.
- `pig_player_controls`: 2, at ticks 139 and 148.
- `horse_player_controls`: 1, at tick 102.

`CamelBrainReplay` has the same `StepSounds` exclusion for camels, which play `entity.camel.step` and, on the sand
floor of their captures, `entity.camel.step_sand`. Its capture, `camel_ticks.json`, names the step sounds' draws
itself: each row's `soundStepDraws` lists the indices of the tick's sound seed draws made within a step sound, heard
by the player or not. The replay drops those draws and the heard step sounds from vanilla's row, and skips the same
draws at the same points in Obsidian's sound stream.

`SnifferBrainReplay` also leaves out the sniffer's step sounds. Vanilla's `Sniffer.playStepSound` plays
`entity.sniffer.step` at volume 0.15 and pitch 1. `AbstractLevel.EmitMovementGameEventsAsync` can emit a step or
swim vibration, but plays neither sound. The sniffer uses `WaterMovementSounds.UpdateContact` for splashes only.
Vanilla's swim fallback also plays a swim sound, drawing two mob floats for pitch and a level sound seed
(`Entity.applyMovementEmissionAndPlaySound` and `waterSwimSound`).

The shared vibration path still differs from `Entity.applyMovementEmissionAndPlaySound`:

- `AbstractLevel.EmitMovementGameEventsAsync` gives STEP priority if the entity is grounded and not swimming. The
  captures have no row that distinguishes it from SWIM. Vanilla also sends neither STEP nor the SWIM fallback when
  the block at the entity's on-position is air; Obsidian has no such check. The legacy lookup, a fifth of a block
  down, can't serve for one: it reads air under a trapdoor or another thin block. Mobs use fluid contact for the SWIM
  fallback, while other entities still test the raw water block at the feet. Vanilla uses fluid contact, which
  can include a waterlogged block or water at the edge of the box.
- Vanilla counts vertical motion on climbable support and uses climbable, rail and crouching-with-zero-Y checks to
  qualify a step. It suppresses steps while swimming and sends the support block state with STEP. The Obsidian
  emitter uses horizontal distance, checks grounded for a dry step and names the supporting block where it finds
  one, the legacy support state otherwise. See
  [Landing dust and event blocks](stepped-and-fallen-on-contacts.md#landing-dust-and-event-blocks) for thin surfaces.
  `AbstractLevel.ValidVibration` samples beneath the source's centre, so a wide mob supported off-centre can have
  its step dampened by the wrong block (`Entity.vibrationAndSoundEffectsFromBlock` and `VibrationSystem` in vanilla).
- The emitter counts net movement from its caller and skips distances at most 0.00001 or above 8 blocks.
  Vanilla counts each clipped move with emission enabled in `Entity.move`. Two moves in one tick that cancel each
  other can advance vanilla's threshold while the net displacement advances nothing. Vanilla also skips this
  accounting for a grounded player moving discreetly (`Player.getMovementEmission`). In Obsidian,
  `PlayerBase.ApplyPlayerMovementAsync` counts the distance before `AbstractLevel.ValidVibration` filters the
  sneaking player's vibration.

**Where to start:** keep `moveDist` and `nextStep` on the entity, add each travel's clipped horizontal distance
(the full distance while climbing) times 0.6, and play the supporting block's step sound, or the mob's own, when it
passes `nextStep`. Then remove the `StepSounds` exclusions from `MobAiTickReplay` and `CamelBrainReplay`.
