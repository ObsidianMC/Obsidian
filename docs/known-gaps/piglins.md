# Piglins

**Status:** open. The piglin fights, flees and turns as vanilla's does. Its items, barter, hunting, dancing and riding
come with PR 13b of the [brain plan](../mob-ai-brains-plan.md).

The ordinary piglin runs on vanilla's brain (`PiglinAi.cs`) instead of goals. `PiglinBrainReplay` replays 19 captured
scenarios and compares every recorded field, apart from what [Replay exclusions](#replay-exclusions) lists.

- `piglin_ticks.json`: all 14 match. They cover four spawns, idling, the sword chase, the choice of target, retaliation
  with the piglins it tells, universal anger, the two ways of fleeing, the hoglin retreat, the loss and death of a
  target, and the repellent with the door.
- `piglin_weapon_ticks.json`: all five match. They cover the crossbow's charge and shot, its interruption and recovery,
  a reload while the piglin readies a loaded crossbow, an adult and a baby that zombify, and a fight with the golden
  spear.

## Left for PR 13b

- **Hunting, dancing and riding.** The piglin doesn't hunt hoglins, dance after a hunt or ride. Its brain has the
  memories, and the priorities vanilla gives those behaviours are free. After a kill it celebrates without dancing.
- **Items.** It takes gold ingots within 1.5 blocks, every tenth tick, and nothing else: no gold items to keep, no
  food, no better weapon or armor. It doesn't walk to gold. Any hit makes it drop the ingot it admires, where in
  vanilla the ingot of an adult hit by anything but a piglin is lost. A baby keeps an ingot it picked up in its off
  hand, where vanilla's moves it to its main hand once it's done admiring.
- **Barter.** The loot drops where the piglin stands. Vanilla throws it at a player and draws it from the loot table's
  own random sequence.
- **Inventory.** The piglin has vanilla's eight slots and drops what is in them as it turns. Nothing puts items there
  yet, they aren't saved, and it doesn't drop them when it dies.

## What else differs from vanilla

- **Crossbow.** The charge, the wait, the shot and backing away follow vanilla. Multishot, firework rockets and a
  crossbow in the off hand are built from vanilla's code, but no capture covers them.
- **Arrow hits.** When an arrow's path crosses several entities, Obsidian hits the one it reaches first. Vanilla hits
  the one whose position is nearest to the arrow.
- **Arrow knockback on mobs.** An arrow knocks a player along its flight, as in vanilla. It knocks a mob away from the
  one who shot it (`Mob.ApplyDamageAsync`), and Punch halves the motion the mob had before it adds its own
  (`Arrow.ApplyHitEffectsAsync`). Vanilla knocks a mob along the flight too, and Punch keeps all of its motion. No brain
  replay covers an arrow's hit on a mob, or Punch on a player or a mob.
- **Golden spear.** The approach, the charge with its hits, going back for another run and the retreat follow vanilla.
  The spear only hits living entities, where vanilla's also hits boats, end crystals and the like. No capture covers a
  mounted piglin, throwing a rider off its mount, or a target that isn't a player.
- **Death drops.** The piglin rolls each slot's drop chance with its own random. Vanilla's order and enchantment
  bonuses aren't checked by any capture here.
- **A dead player's items.** An item a player dies with on the cursor or in a crafting grid draws twice from the
  player's random as it drops, as every other item does. Vanilla draws four times for those.
- **Armor wear.** Hits wear no mob's armor except the body armor of a horse or a wolf (`Mob.BodyArmorWears`). That
  follows vanilla's source, but a capture covers it for the piglin only.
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
`navigationSpeed`, when both paths are absent and the two speeds are 0 and 1. This is "Navigation speed" in [Piglin brutes](piglin-brutes.md).

### Discarded piglin's last move

Vanilla finishes the tick of a piglin that zombified, so the discarded piglin falls once more and keeps its path.
Obsidian ends a mob's tick once it has left the level (`Mob.CanGoOnIn`) and clears its path as it's removed
(`Mob.RemoveAsync`). No player sees either. In `piglin_zombification` the replay leaves out the motion of the discarded
adult from tick 5 and of the discarded baby (actor 2010) from tick 9, and the path the baby's navigation follows from
tick 9 while Obsidian's has none. The path in the baby's memories is still compared. This is "The discarded brute's
last move" in [Piglin brutes](piglin-brutes.md).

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
| `piglin_crossbow_interruption_and_recovery` | 2001 | 120 to 139 |
| `piglin_golden_spear` | 2001 | the 20 ticks from each hit: 60, 126, 185, 251, 310, 356 and 406 |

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
