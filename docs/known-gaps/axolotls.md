# Axolotls

**Status:** open.

The axolotl runs on vanilla's axolotl brain (`AxolotlAi.cs`) instead of goals and a hand-written tick. Its sensors find
living entities, the nearest adult, who hurt it, what it may attack and a player holding a tropical fish bucket. Idle, it
breeds, follows, picks a target, looks for water and wanders; with a target it chases and bites every 20 ticks; playing
dead, it stops where it is and regenerates. Every fight, however it ends, starts a 2400-tick cooldown in which it leaves
prey alone but still attacks drowned and guardians. A hit takes vanilla's play-dead draws before its damage
(`Axolotl.OnHurtAttempted`), attackers drop it while it plays dead, and it breathes 6000 ticks out of water before it
dries out.

`AxolotlBrainReplay` replays 20 captures (`axolotl_ticks.json`) and matches every field of every tick except what its
named exclusions leave out: step sounds ([mob step sounds](mob-step-sounds.md)), sounds beyond vanilla's hearing range
([camels](camels.md)), a dead mob's pose ([zoglins](zoglins.md)), the order of a death's event and sound
([creakings](creakings.md)), and these, which are other mobs' own behaviour:

- **Fish and drowned spawn and start differently.** Vanilla finalizes them from the level's random; Obsidian's draw from
  their own, and take other draws as they're built. The replay takes vanilla's draws for them. It leaves out a drowned's
  motion, which its random knockback resistance scales, and a dead mob's random.
- **Live cod and drowned don't run vanilla's AI.** They differ from tick 1, in motion and position. In
  `axolotl_hunts_swimming_cod` and `axolotl_plays_dead_and_drowned_loses_it` the replay moves them along vanilla's rows,
  leaves out their own sounds and their cries' pitch, and has the drowned bite when vanilla's did. So those two show how
  the axolotl acts, not that Obsidian's cod or drowned do the same; of the drowned it checks only that it may not attack
  an axolotl that plays dead.
- **A drowned in water sounds as it does on land.** Vanilla's makes `ambient_water`, `hurt_water` and `death_water`.
- **A mob a player kills.** Vanilla rolls its loot from the level's random, and plays no death sound when the kill comes
  within 10 ticks of an earlier hit. Obsidian rolls from another random and always plays the sound.
- **A dead target.** Vanilla's `getTarget` gives none once the target died, though the memory keeps it until the brain
  drops it. Obsidian's `IMob.Target` is the memory, so it gives the dead mob for that tick.

These parts are Obsidian's own, or no capture covers them:

- **No capture:** buckets, guardians, rain, the end of the 2400-tick cooldown, and groups that spawn together (vanilla
  gives a group two variants to share and makes some members babies). Buckets don't keep the hunting cooldown; vanilla
  saves it as `HuntingCooldown`.
- **Old saves lose their timers.** The `ObsidianPlayDead`, `ObsidianHuntingCooldown` and `ObsidianDryTicks` tags are no
  longer read; an old save's stay in it, unread. The brain's memories and `Air` are saved as vanilla saves them. An old
  save's `Air` was at most 300 and is now the axolotl's whole air supply, so one saved out of water dries out about 320
  ticks after loading unless it reaches water or rain first, which fills it to 6000.
- **Its goals are gone.** A plugin that looked up, removed or replaced `minecraft:axolotl_play_dead`, or the axolotl's
  `minecraft:melee_attack`, `minecraft:seek_water` or target goals, through `IGoalSet` no longer finds them: the
  brain's activities took their place, and a plugin can't remove or replace the brain's own behaviours.
- **Who is thanked after a death no hit caused.** The player thanked is the one whose hit the dead target last took.
  `/kill` ends a mob without a hit, so a player who hit the target in the 40 ticks before it is thanked; vanilla's
  `/kill` is itself the last damage and thanks nobody.
- **A plugin that keeps its target.** Starting to play dead drops the target through the cancellable target event. If a
  handler cancels that, the axolotl keeps the target and fights on afterwards. A player is thanked only once the target
  was dropped.
- **Rules no scenario tells apart.** With each of these turned off, all 20 scenarios still pass:
  - a second hit doesn't restart playing dead, and a hit that would kill doesn't start it;
  - while it plays dead no other activity takes over;
  - the 20-block range for thanking a player, which a box that only touches it is out of, and that spectators get none;
  - its Regeneration and the helper's show particles and an icon;
  - coming into water fast makes the generic splash rather than the axolotl's own;
  - a hit takes no play-dead draws without AI;
  - whether a hit finds it in water is what its last tick found, not where it is, which differ as it crosses the shore;
  - breeding stops it picking a target, drops the one it has and ends playing dead;
  - it walks to what it looks at only when both are in water or both out of it;
  - its slower chase and follow speed on land;
  - prey must be in water;
  - the wait between searches for water, and the preference for water open to the air;
  - which parent's variant a child takes.
