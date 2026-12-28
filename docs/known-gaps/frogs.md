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
- **The draws a mob's constructor makes.** The replay gives a mob the captured random only after making it. It then
  draws the bits of vanilla's UUID and starting yaw itself and sets that UUID, so it would still pass if the
  constructor drew too much, too little or in another order.
- **What a conversion leaves in the frog's memories.** The capture reseeds a converted frog's sensors, so the replay
  gives the frog a new brain and copies only the jump cooldown into it. It would still pass if the conversion set
  another memory too.
- **Most saved values.** The reload scenarios compare the names of the saved keys, but the values of only `Brain`,
  `variant`, `Age`, `ForcedAge`, `AgeLocked`, `InLove` and `LoveCause`. A wrong value under another key shows only if it
  changes something the loaded frog's ticks compare. The capture saves the frog with `saveWithoutId`, so Obsidian's
  `id` key has nothing to be compared with.

These differ from vanilla:

- **Follow range precision.** The random follow range bonus a mob gets when it spawns is stored as a float, so its
  follow range matches vanilla's only to a float's precision. The replay rounds vanilla's follow range to a float for
  every mob in a row, not only for the frog.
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
- **Experience from prey a player wounded.** Vanilla drops a mob's experience inside `LivingEntity.dropAllDeathLoot`, at
  the moment it dies. Obsidian awards it when the corpse finishes its death ticks (`Mob.RunTickAsync`), a rule every mob
  shares. The tongue removes its prey at once, so a slime that a player wounded and a frog then eats gives no
  experience here. No capture covers it.
- **Slimes and magma cubes splitting.** Vanilla splits a dead cube when it is removed, spaces the children by half the
  parent's width and draws a yaw for each. Obsidian splits it as it dies (`Slime.OnDeathAsync`), spaces the children by
  `Size / 4` and draws no yaw. No capture covers it: the frog scenarios kill only cubes of size one, and they set a
  spawned cube's size themselves, so they don't check how a spawn chooses it either.
- **Pitch during a tongue chase.** Vanilla keeps the frog's pitch as long as its synced tongue target is in the level.
  Obsidian keeps it while the frog holds its tongue pose (`Frog.ResetsPitchOnTick`), so the pitch can reset while the
  frog still walks up to its prey, and stay after the prey is gone. No capture shows it, because the captured chases
  update the look every tick.
- **Laying beside a low block.** Vanilla lays spawn beside a block whose collision shape has an empty top face, such as
  a waterlogged bottom slab. Obsidian wants no collision at all in that cell (`FrogBehaviors.LaySpawn`), so its frog
  passes the slab over. No capture covers it.

These follow vanilla's source, but no capture shows whether they match:

- landing in a trapdoor's own cell (landing in the air above one is captured);
- playing the laying sound in the blocks category;
- setting the pregnancy last, after the parents' ages, love, hearts and experience;
- clearing a converted tadpole's left-handedness before the frog draws its own;
- the exact end of the path a frog tries before it gives up on prey it can't reach;
- a swim stroll at speed 0.75 that finds somewhere to go (the captured one falls back to a land stroll at speed 1);
- dropping an existing look target when a jump search fails;
- playing the tongue, eating and laying sounds of a silent frog (no captured frog is silent);
- looking for a shore from flowing water (no captured frog swims in any);
- leaving prey at the frog's exact position without motion when the tongue catches it.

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
- **A bite a plugin holds up.** Vanilla bites and removes the prey in one step, and only removes prey that was alive
  before the bite and dead after it. Obsidian's frog also bites only living prey, but a plugin can hold the bite, and
  once it returns the frog removes prey that is dead and still in the level, whatever killed it. If a player kills the
  prey while the bite is held, the frog removes a corpse its bite didn't kill, before the corpse has given its
  experience. No capture covers it.
- **A target the frog can't eat.** A plugin can replace the frog's target with a mob it can't eat, or grow the slime
  past size one before the tongue starts. The frog then keeps its tongue activity but never uses the tongue, until the
  target dies, leaves the level, may no longer be attacked or can't be reached by a path. This is vanilla's behaviour
  for an input vanilla never produces: `ShootTongue` doesn't start on such a target but forgets only one it has no path
  to, and `StopAttackingIfTargetInvalid` doesn't ask whether the frog can eat it. Its limit of 200 ticks for a walk
  target out of reach doesn't help, because the tongue activity sets no walk target until the tongue starts. No capture
  covers it.

**Where to start:** save the shared keys as vanilla does (`Mob.Persistence.cs`), then drop that exclusion from the
replay; set a converted mob up before it joins the level; then capture two slimes at the same distance in one section
and a jump into a trapdoor's cell.
