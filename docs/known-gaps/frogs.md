# Frogs

**Status:** open.

The frog runs on vanilla's brain (`FrogAi.cs`) instead of goals. On land it looks at players, breeds, follows a player
holding a slime ball, strolls, croaks and long-jumps, half the time looking for a lily pad or big dripleaf to land on
first. In water it swims and looks for a shore. It walks up to small slimes and magma cubes and eats them with its
tongue. Breeding leaves one parent pregnant, and that one lays frogspawn on water beside land.

`FrogBrainReplay` replays 14 scenarios from `frog_ticks.json` for a total of 873 ticks. They show the spawn's random
draws and cold, temperate and warm variants, idling and croaking, temptation, a hit and the panic after it, two jump
searches, swimming and finding the shore, and prey that is eaten, survives the tongue or can't be reached. They also
show feeding, breeding, laying, saving and loading a pregnant frog and a panicking one, and a tadpole turning into a
frog.

Every tick compares the frog's movement, route, controls, pose, health, running behaviours, 19 of its memories, its
random draws and the level's, and the sounds and entity events the player gets. Where a scenario has them, it also
compares the other mobs, the drops, the experience, the frogspawn with its hatch delay, and what a reload saves and
loads. Five named exclusions leave something out:

- **Step sounds** and their draws ([mob step sounds](mob-step-sounds.md)).
- **Sounds beyond vanilla's hearing range** ([camels](camels.md)).
- **A target that has just died**, which vanilla's `getTarget` leaves out ([axolotls](axolotls.md)).
- **Follow range beyond a float's precision** and **the save keys every mob shares**, both described below.

What the replay can't show, because of how it or the capture works:

- **The order of jump angles.** The capture seeds the shuffle vanilla leaves unseeded, and the replay feeds its swaps to
  the search. A live server draws them from `Random.Shared` ([goats](goats.md)).
- **Frogspawn hatching.** The delay is compared, but no scenario waits for it to run out.
- **How drops fly.** Drops are compared by stack and position and experience by value and position, not by motion.
- **Sound categories.** The capture doesn't record them.
- **A newly made frog.** The capture also records a frog before it joins a level. Only its random draws are compared,
  because Obsidian's has no terrain or move control yet.

These differ from vanilla:

- **Follow range precision.** The random follow range bonus a mob gets when it spawns is stored as a float, so a
  frog's follow range matches vanilla's only to a float's precision.
- **Slimes landing after a reload.** Vanilla saves whether a slime or magma cube was on the ground (`wasOnGround`).
  Here it isn't saved, so one standing on the ground squishes once when its chunk loads.
- **What a tadpole hands its frog.** A frog a tadpole turns into keeps its rotation, motion, name, flags and equipment,
  but not its potion effects, absorption, fall distance or leash, which vanilla's conversion carries over. Every mob
  conversion shares this (`Mob.ConvertToAsync`).
- **A converted frog joins the level early.** It joins where the tadpole was and is set up and moved to where it fits
  right after, so clients see it appear there and get its position in a second packet. Vanilla adds it once it is set
  up. No capture records these packets.
- **Keys every mob's save has.** A frog's own keys match vanilla's, but the ones all mobs share don't. Missing are
  `DeathTime`, `FallFlying`, `HurtTime`, `Invulnerable`, `current_impulse_context_reset_grace_time` and `fall_distance`
  (saved as `FallDistance`), and for a mob that was hurt `last_hurt_by_mob`, `last_hurt_by_player`,
  `last_hurt_by_player_memory_time` and `ticks_since_last_hurt_by_mob`, which aren't saved at all.
  `CustomNameVisible`, `Glowing`, `NoAI`, `NoGravity`, `Silent` and `TicksFrozen` are saved even at their defaults,
  where vanilla leaves them out, and equipment, effects and attachments have keys of their own. `FrogBrainReplay`
  leaves these keys out of the lists of a saved frog's keys and compares every other key.
- **Breeding in other animals.** Vanilla drops breeding experience as one orb and saves the player who fed an animal
  (`LoveCause`) for every animal. Obsidian does both only for the frog. The others split the experience into orbs of the
  usual sizes and don't save the player.
- **Breeding statistics.** Breeding frogs gives the player neither vanilla's statistic nor its advancement criterion.
- **Feeding from afar.** A slime ball must come from within 4 blocks and in sight (`Animal.FeedAsync`). Vanilla has no
  such check.

These follow vanilla's source, but no capture shows whether they match:

- landing in a trapdoor's own cell (landing in the air above one is captured);
- playing the laying sound in the blocks category;
- setting the pregnancy last, after the parents' ages, love, hearts and experience;
- clearing a converted tadpole's left-handedness before the frog draws its own;
- the exact end of the path a frog tries before it gives up on prey it can't reach;
- a swim stroll at speed 0.75 that finds somewhere to go (the captured one falls back to a land stroll at speed 1);
- dropping an existing look target when a jump search fails.

Two mobs at the same distance from a frog are ordered by entity section, as in vanilla. Inside one section vanilla keeps
the order they were added in, while Obsidian takes players first and then the lowest entity ID. No capture has such a
tie.

## Old saves

Vanilla keeps the pregnancy in the brain's memories, and so does Obsidian now. A frog an older version saved has it in
`ObsidianPregnant`, which is still read when the memory is missing and no longer written. No test loads such a save.

## Plugins

- **The goals are gone.** The frog no longer has `minecraft:melee_attack`, `seek_water` and `nearest_attackable_target`,
  nor the goals it shared with farm animals: `minecraft:panic`, `breed`, `tempt`, `follow_parent`, `look_at_player`,
  `random_look_around` and its stroll. A plugin that looked one up, removed or replaced it through `IGoalSet` no longer
  finds it, and can't remove or replace the brain's own behaviours.

**Where to start:** save the shared keys as vanilla does (`Mob.Persistence.cs`), then drop that exclusion from the
replay; set a converted mob up before it joins the level; then capture two slimes at the same distance in one section
and a jump into a trapdoor's cell.
