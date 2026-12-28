# Goats

**Status:** open.

The goat runs on vanilla's brain (`GoatAi.cs`) instead of goals and a hand-written tick. Idle, it looks at players,
breeds, follows a player holding wheat, follows an adult as a baby, and strolls. Two saved cooldowns count down
meanwhile. When the long jump's runs out it looks for a landing it can't walk to, waits 40 ticks and jumps. When the
ram's runs out it picks the nearest mob or player it may ram, walks to a run-up of 4 to 7 blocks, lowers its head for
20 ticks and charges. A charge ends on the first living thing it touches, on a block that snaps horns, or on a miss. A
baby rams too, for 1 damage instead of 2.

`GoatBrainReplay` replays 14 scenarios from `goat_ticks.json` for a total of 826 ticks.

| Scenario | What it shows |
|---|---|
| `goat_spawn_cooldowns_and_unihorn` | The spawn's random draws: both cooldowns, the voice and a missing left horn |
| `goat_long_jumps_onto_a_ledge` | Picking a ledge it can't walk to, a steep arc blocked by glass, the flight and the landing |
| `goat_long_jump_exhausts_its_candidates` | A search that tries all 1330 cells, finds none and takes half a cooldown |
| `goat_long_jump_rejects_honey` | A goat standing in honey, which doesn't search and takes half a cooldown |
| `goat_wheat_temptation_then_breeding` | Temptation and its cooldown, then breeding and the newborn |
| `goat_baby_follows_adult_then_reloads` | A baby following an adult, and a save and load that keep both cooldowns |
| `goat_ram_fails_without_runup` | A cow with no run-up around it, and the fixed 600-tick cooldown |
| `goat_ram_prepares_and_hits` | A whole ram: run-up, lowered head, charge, damage and knockback |
| `goat_ram_uses_four_block_runup` | A cow with exactly one four-block run-up, which the goat uses to land a hit |
| `goat_baby_ram_damage` | A baby's ram, with its lower damage and knockback |
| `goat_screaming_ram_cooldown` | A screaming goat's sounds and its 100 to 300 tick cooldown |
| `goat_ram_replans_then_misses` | A cow that moves during the run-up, then steps aside from the charge |
| `goat_ram_snaps_a_horn` | A charge into stone: the horn that breaks, its instrument and its motion |
| `goat_panic_during_ram_preparation` | A player's hit during the run-up: the goat panics and still rams |

Every tick compares the goat's movement, route, controls, pose, health, running behaviours, 17 of its memories, its
random draws and the level's, and the sounds and entity events the player gets. The scenarios with a ram, breeding
or a baby also compare the goat's attack damage and love, the other mobs' health and motion, and the order of sounds
and events. The reload compares the saved brain, voice and horns. Two named exclusions leave something out, and both
are gaps every mob shares:

- **Step sounds** and their draws ([mob step sounds](mob-step-sounds.md)). The landing's own step sound, at volume 2,
  is compared.
- **Sounds beyond vanilla's hearing range** ([camels](camels.md)). Obsidian sends a mob's sound further than vanilla,
  so the replay drops the ones vanilla's player was too far away to get.

What the replay can't show, because of how it or the capture works:

- **The order of jump angles.** Vanilla tries the angles 65, 70, 75 and 80 in an order from Java's
  `Collections.shuffle`, which has a random of its own that nothing seeds. The capture seeds it and records each
  calculation's swaps (`longJumpShuffleDraws`), and the replay feeds those to `LongJumpSearchBehavior.NextAngleSwap`.
  On a live server Obsidian draws the swaps from `Random.Shared`. Every order is as likely as in vanilla, but no two
  servers agree on one jump.
- **The wait for a cooldown.** The jump and ram scenarios clear the cooldown themselves. None waits for one to run out.
- **A player's clicks.** The capture puts wheat in the player's off hand, sets both goats in love and hits the goat
  directly. No scenario feeds or milks a goat.
- **The newborn.** The capture rebuilds a newborn's brain to seed its sensors, keeping its two cooldowns, and the
  replay does the same. So the child is shown after that, not as breeding left it.
- **A moving target.** The cows have no AI. A scenario places them where it needs them.
- **Level ticks.** The replay ticks only the mobs, so the dropped horn is seen as it spawns and never falls.
- **What the client is told.** The entity data for the horns, voice and pose isn't compared as packets, nor is the
  motion packet for a rammed victim. The server's values are.
- **Fields the capture never fills.** `arrows`, `meleePathDelay` and `stillTimeout` are written as fixed values.

These differ from vanilla, and no capture covers them:

- **The kind of damage.** Vanilla's ram deals `mob_attack_no_aggro`. Obsidian's deals ordinary `mob_attack`, so anything
  that tells the two apart, such as a damage type tag, treats a ram as any other mob's hit.
- **A ram into a shield.** Vanilla halves the ram's extra knockback when the victim's shield blocks some of the damage.
  Obsidian always gives the whole of it.
- **Fall damage.** Vanilla works out the damage as for any mob, then takes 10 off. Obsidian raises the safe distance
  from 3 to 10 blocks instead. On an ordinary block vanilla's goat is first hurt by a fall of 14 blocks, Obsidian's by
  one of 11.
- **Milking and eating sounds.** Vanilla plays the goat's milking sound, or the screaming goat's, and its eating sound
  when it's fed. Obsidian plays none.
- **Feeding from afar.** Wheat must come from within 4 blocks and in sight (`Animal.FeedAsync`). Vanilla has no such
  check. Milking needs the player within 4 blocks too.
- **Babies in a group.** Vanilla may make a later goat of a group a baby, on a draw from the level's random as it
  finalizes the spawn. Obsidian's spawner makes the draw afterwards, from its own random.
- **Simultaneous ram hits.** Obsidian takes players first and then the lowest entity ID. Vanilla takes the first
  eligible victim in the order returned by its bounds query.
- **Long jump clearance.** Vanilla checks blocks, collidable entities and the world border along the arc.
  Obsidian checks blocks.
- **Levitation during a long jump.** Vanilla applies Levitation before discarding friction. Obsidian's long jump
  travel omits Levitation.

These follow vanilla's rules as we read them, but no capture shows whether they match:

- ramming a player or an armor stand (with `mob_griefing` on);
- leaving out teammates, other goats and victims whose current hitbox extends beyond the world border;
- abandoning a run-up when a victim dies, is removed or leaves the level;
- rejecting a walking route to a long-jump landing at the eight-block path search limit;
- a goat with `NoGravity` set, whose long jump has no launch speed: it plays the jump and its sounds but keeps the
  velocity it had;
- an arc clearance check where multiplying the stride in double precision changes the result;
- picking a cow's coat where the level's block-position biome differs from the raw quart cell;
- a ram that reaches its victim on the first tick of the charge, one that times out after 200 ticks, or one stopped by
  a block that doesn't snap horns;
- Speed and Slowness changing a ram's knockback, and Jump Boost and Slow Falling changing a jump;
- the second horn breaking, a screaming goat's horn, and a hornless goat or a baby hitting a horn-snapping block;
- a screaming goat's long jump, and screaming passed on by a parent;
- a goat in water when its jump is due, one that lands in water, or one still in the air after 100 ticks;
- a save and load during a jump or a ram.

## Old saves

Vanilla keeps both cooldowns in the brain's memories, and so does Obsidian now. A goat an older version saved has them
in `ObsidianRamCooldown` and `ObsidianLongJumpCooldown`, which are still read when the memory is missing, up to 6000 and
1200 ticks. They are no longer written. No test loads such a save.

## Plugins

- **The goals are gone.** `minecraft:goat_ram` was removed, and so were the goals the goat shared with other farm
  animals: `minecraft:float`, `panic`, `breed`, `tempt`, `follow_parent`, `look_at_player`, `random_look_around` and its
  stroll. A plugin that looked one up, removed or replaced it through `IGoalSet` no longer finds it, and can't remove
  or replace the brain's own behaviours.
- **A ram raises no target event.** The goat keeps its victim inside the behaviour and never sets `Target`, as before.
- **Removing a player during the hit.** `Entity.RemoveAsync()` leaves the player in the level's player list, so the ram
  still pushes them. Removing them from the level with `TryRemovePlayer` prevents the push.
