# Piglins

**Status:** open.

The ordinary piglin runs on vanilla's brain (`PiglinAi.cs`) instead of goals. `PiglinBrainReplay` replays the captured
scenarios in `piglin_ticks.json`. All fourteen match, apart from what [Replay exclusions](#replay-exclusions) lists: the
four spawns, idling, the sword chase, the choice of target, retaliation with the piglins it tells, universal anger, the
two ways of fleeing, the hoglin retreat, the loss and death of a target, and the repellent with the door.

## What differs from vanilla

- **Hunting, dancing and riding.** The piglin doesn't hunt hoglins, dance after a hunt or ride. Its brain has the
  memories, and the priorities vanilla gives those behaviours are free. After a kill it celebrates without dancing.
- **Items.** It takes gold ingots within 1.5 blocks, every tenth tick, and nothing else: no gold items to keep, no
  food, no better weapon or armor. It doesn't walk to gold. Any hit makes it drop the ingot it admires, where in
  vanilla the ingot of an adult hit by anything but a piglin is lost. A baby keeps an ingot it picked up in its off
  hand, where vanilla's moves it to its main hand once it's done admiring.
- **Barter.** The loot drops where the piglin stands. Vanilla throws it at a player and draws it from the loot table's
  own random sequence.
- **Crossbow.** `PiglinCrossbowBehavior` keeps the timings and the shot the piglin had before its brain: it stands
  within 8 blocks, charges for 25 ticks, waits 20 to 39 and shoots. Vanilla's item use, its charge states, backing away
  from a close target and a crossbow in the off hand aren't built.
- **Golden spear.** One adult in ten that would get a sword spawns with a golden spear, as in vanilla, but fights with
  it as with a sword. Vanilla charges with it.
- **Zombification.** The exposure is counted in the brain's step as in vanilla. What the zombified piglin takes over is
  still what `Mob.ConvertToAsync` gives every mob, not vanilla's full list.
- **Death drops.** The piglin rolls each slot's drop chance with its own random. Vanilla's order and enchantment
  bonuses aren't checked by any capture here.
- **Fire.** Vanilla's piglins never path through fire and avoid the blocks beside it more than other mobs do (path
  costs of -1 and 16). Obsidian's keep the default costs, as the [piglin brute](piglin-brutes.md) does.
- **Fleeing and plugins.** A piglin drops its target as it flees with its herd. A plugin that cancels that target change
  keeps the piglin fighting, so it doesn't flee.
- **Targeting range.** Until a mob scans again, it targets within the follow range of whichever mob scanned last.
  Vanilla keeps that range in the static fields of `Sensor`, for the whole server. Obsidian keeps one per level
  (`AbstractLevel.SensorTargetingRange`), because levels tick in parallel, so a scan in one level doesn't change the
  range in another. A mob that has a brain in vanilla but still runs on goals in Obsidian doesn't set it.
- **Called zombies.** A zombie that calls another loses 0.05 of its chance to call more. Vanilla saves that as a modifier
  of `spawn_reinforcements`, Obsidian as a lower base value. The chance is the same.

## Replay exclusions

### Inert wither skeleton navigation speed

The wither skeleton has no navigation path at spawn or on any tick of `piglin_target_priority` (actor 2010, ticks 1 to
125) and `piglin_baby_hurt_and_nemesis_fear` (actor 2012, ticks 1 to 195). Vanilla initializes its unused navigation
speed to 0 and Obsidian initializes it to 1. The replay leaves out only that actor's `spawnState.navigationSpeed` and
`navigationSpeed`, when both paths are absent and the two speeds are 0 and 1. This is the same initial speed gap described for the wither skeleton in [Piglin brutes](piglin-brutes.md).

### Player cooldown tail

Vanilla counts a player's damage cooldown from 20 and lets a hit through when it reaches 10. Obsidian counts the
10 ticks that protect the player. The replay compares the protected portion of `players[].damageCooldown` in these
windows where the discrepancy appeared. This is the same cooldown gap described in [Piglin brutes](piglin-brutes.md)
and [Hoglins](hoglins.md).

| Scenario | Player | Ticks |
| --- | --- | --- |
| `piglin_sword_chase_and_melee` | 2001 | 57 to 105 |
| `piglin_target_loss_and_death` | 2001 | 14 to 115 |
| `piglin_target_loss_and_death` | 2002 | 32 to 115 |
| `piglin_retaliation_and_alerts` | 2001 | 26 to 45 and 47 to 85 |
| `piglin_retaliation_and_alerts` | 2002 | 107 to 110 |
| `piglin_universal_anger` | 2002 | 16 to 75 |
| `piglin_avoid_zombified_and_zoglin` | 2001 | 50 to 69 and 109 to 128 |
| `piglin_hoglin_outnumbered_retreat` | 2001 | 34 to 115 |

### Step sounds

Obsidian plays no step sounds. In every scenario the replay leaves out the sounds the capture names `*.step`, their
places in the broadcast order, and the seed draws the capture labels as theirs (`soundStepDraws`). It takes those draws
from the seed stream where vanilla made them, so the seeds of all other sounds are still compared. This is the same gap
described in [Piglin brutes](piglin-brutes.md).

### Sound address

Vanilla plays a mob's voice at a place. Obsidian sends a sound that follows the mob. In every scenario the replay leaves
out how such a sound is addressed, but only when the mob is within a block of the place vanilla gave. The sound, its
seed, volume, pitch and category are compared. This is "Sound packets" in [Piglin brutes](piglin-brutes.md).

### Sound range

Vanilla sends a sound to players within 16 blocks, more for a louder one. Obsidian sends it to every player in entity
broadcast range. In every scenario the replay leaves out sounds sent to the watching player from further than vanilla's
range, another player's hurt sound included. This is the same gap described in [Piglin brutes](piglin-brutes.md).

### Saved default attributes

Obsidian saves every attribute a mob has. Vanilla saves only those something has asked for. The replay leaves out
entries of `spawnNbt.attributes` alone, for the piglin and every actor of every scenario, and only an entry that meets
both conditions: vanilla's list has no attribute with that ID, and the entry equals the one a new mob of that type saves,
base and modifiers included. An attribute vanilla did save is always compared, and so is one with a changed base or a
modifier.

### Zoglin follow range

Obsidian adds the zoglin's random spawn bonus to the base of its follow range, a float. Vanilla keeps it as a modifier,
with a double's precision (see [Zoglins](zoglins.md)). In `piglin_avoid_zombified_and_zoglin` the replay leaves out the
zoglin's (actor 2011) `followRange`, at spawn and on ticks 1 to 195, and its saved `follow_range`, but only when
Obsidian's value is exactly vanilla's rounded to a float.

### Player push

Vanilla's server adds a mob's push to a player's motion. Obsidian leaves the player's motion alone. In
`piglin_avoid_zombified_and_zoglin` the fleeing piglin runs through player 2001 on ticks 132 to 136 and no hit lands
after that, so the push stays in the recorded motion to the end. The replay leaves out that player's sideways motion on
ticks 132 to 195. This is "Pushed players" in [Piglin brutes](piglin-brutes.md).

## What the replay sets up itself

- **Worn armor.** The capture never runs a player's own tick, where vanilla applies what the player wears, so there a
  golden helmet protects nobody. Obsidian applies armor as a hit lands. The replay's players wear armor without its
  attribute modifiers, and the mark that leaves on the item isn't compared.
- **Constructor draws.** Vanilla draws a mob's UUID and starting yaw from its random. Obsidian doesn't, so the replay
  takes those draws itself, as for the brute.
