# Mob step sounds


**Status:** open.

As a vanilla entity moves, it adds the distance it walked to `moveDist` (`Entity.applyMovementEmissionAndPlaySound`).
Each time that passes `nextStep`, it plays a step sound from the block it stands on (`vibrationAndSoundEffectsFromBlock`).
A mob plays its own step sound in place of the block's when it has one (`playStepSound`, such as `entity.cow.step`).
A horse plays `entity.horse.step_wood` on wood and gallops when ridden fast. Each sound draws a seed from the level's sound
seed stream. Obsidian's mobs make no step sounds.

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

**Where to start:** keep `moveDist` and `nextStep` on the entity, add each travel's clipped horizontal distance
(the full distance while climbing) times 0.6, and play the supporting block's step sound, or the mob's own, when it
passes `nextStep`. Then remove the `StepSounds` exclusions from `MobAiTickReplay` and `CamelBrainReplay`.
