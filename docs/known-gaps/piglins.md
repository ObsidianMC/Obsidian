# Piglins

**Status:** open.

The ordinary piglin runs on vanilla's brain (`PiglinAi.cs`) instead of goals. `PiglinBrainReplay` replays the captured
scenarios in `piglin_ticks.json` and `piglin_weapon_ticks.json`. These match: the four spawns, idling, the sword chase,
the choice of target, universal anger, the crossbow's charge and shot, and a reload while the piglin readies a loaded
crossbow. The others don't yet. The golden spear isn't built. The rest differ because of a system the piglin shares with
other mobs or players (see [Scenarios that differ](#scenarios-that-differ)).

## What differs from vanilla

- **Hunting, dancing and riding.** The piglin doesn't hunt hoglins, dance after a hunt or ride. Its brain has the
  memories, and the priorities vanilla gives those behaviours are free. After a kill it celebrates without dancing.
- **Items.** It takes gold ingots within 1.5 blocks, every tenth tick, and nothing else: no gold items to keep, no
  food, no better weapon or armor. It doesn't walk to gold. Any hit makes it drop the ingot it admires, where in
  vanilla the ingot of an adult hit by anything but a piglin is lost. A baby keeps an ingot it picked up in its off
  hand, where vanilla's moves it to its main hand once it's done admiring.
- **Barter.** The loot drops where the piglin stands. Vanilla throws it at a player and draws it from the loot table's
  own random sequence.
- **Crossbow.** The charge, the wait, the shot and backing away follow vanilla. Multishot, firework rockets and a
  crossbow in the off hand are built from vanilla's code, but no capture covers them.
- **Arrow hits.** When an arrow's path crosses several entities, Obsidian hits the one it reaches first. Vanilla hits
  the one whose position is nearest to the arrow.
- **Inventory.** The piglin has vanilla's eight slots and drops what is in them as it turns. Nothing puts items there
  yet, they aren't saved, and it doesn't drop them when it dies.
- **Golden spear.** One adult in ten that would get a sword spawns with a golden spear, as in vanilla, but fights with
  it as with a sword. Vanilla charges with it.
- **Death drops.** The piglin rolls each slot's drop chance with its own random. Vanilla's order and enchantment
  bonuses aren't checked by any capture here.
- **Fire.** Vanilla's piglins never path through fire and avoid the blocks beside it more than other mobs do (path
  costs of -1 and 16). Obsidian's keep the default costs, as the [piglin brute](piglin-brutes.md) does.
- **Fleeing and plugins.** A piglin drops its target as it flees with its herd. A plugin that cancels that target change
  keeps the piglin fighting, so it doesn't flee.

## Scenarios that differ

Except for the golden spear, each cause below is outside the piglin's own code and changes other mobs or players too.

- **`piglin_golden_spear`.** It differs from tick 22, where vanilla's piglin starts its approach.
- **`piglin_crossbow_interruption_and_recovery`.** An arrow knocks a player away from the one who shot it
  (`PlayerBase.Combat.cs`). Vanilla knocks them along the arrow's flight. Only the player's motion differs, from tick
  120.
- **`piglin_zombification`.** A zombified piglin's navigation speed starts at 1 instead of 0. An adult's eyes are at 1.74
  instead of 1.79, and a baby is 0.3 by 0.975 instead of 0.49 by 0.98 (`ZombifiedPiglin.cs`, `Zombie.cs`). What it takes
  over from the piglin matches.

- **`piglin_target_loss_and_death`.** The zombie's navigation speed starts at 1 instead of 0, its reinforcement chance
  is a field and not the `spawn_reinforcements` attribute, and a stronger hit in its damage cooldown plays a death sound
  vanilla doesn't. A player who dies tosses each item with two draws from their own random in vanilla
  (`Inventory.dropAll`); Obsidian's don't come from the player's random. Obsidian sends a player's death event before
  the death sound, vanilla after it.
- **`piglin_retaliation_and_alerts` and `piglin_hoglin_outnumbered_retreat`.** A stronger hit during a player's damage
  cooldown knocks the player back again in Obsidian. Vanilla's `LivingEntity.hurtServer` knocks back only for a full
  hit. Worn armor also wears by the whole hit, where vanilla wears it by the part that goes through
  (`PlayerBase.Combat.cs`).
- **`piglin_avoid_zombified_and_zoglin`.** The zombified piglin draws its spawn attributes as floats where vanilla draws
  doubles, so its random runs differently from its spawn on. See "Follow range of zombies and wither skeletons" in
  [Piglin brutes](piglin-brutes.md).
- **`piglin_baby_hurt_and_nemesis_fear`.** Vanilla keeps one targeting range for the whole server (the static fields of
  `Sensor`), which each mob's scan sets to its own follow range. Until a mob scans again it targets within the range of
  whichever mob scanned last. Obsidian always uses the mob's own range, so here a piglin attacks a player four ticks
  early. Two entities at the same place are also sensed in another order: players first, where vanilla has them in the
  order they came into the section.
- **`piglin_repellent_and_door`.** Vanilla's `Entity.move` leaves an entity where it is when a collision cuts its move
  to almost nothing. Obsidian does that for items only (`EntityMovement.cs`), so a piglin pressed against a door creeps
  sideways. Later, once the piglin has closed the door behind it, vanilla keeps an empty `doors_to_close` memory and
  Obsidian none.

## Replay exclusions

### Inert wither skeleton navigation speed

In `piglin_target_priority`, the wither skeleton (actor 2010) has no navigation path at spawn or on ticks 1 to 125.
Vanilla initializes its unused navigation speed to 0 and Obsidian initializes it to 1. The replay leaves out only
`actors[0].spawnState.navigationSpeed` and `actors[0].navigationSpeed` when both paths are absent and the two speeds
are 0 and 1. This is the same initial speed gap described for the wither skeleton in [Piglin brutes](piglin-brutes.md).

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

Obsidian saves every attribute a mob has. Vanilla saves only those something has asked for. In the spawn data of every
scenario the replay leaves out an attribute that vanilla didn't save, when it's exactly what a new mob of that type
saves. A changed base or a modifier still shows as a difference.

## What the replay sets up itself

- **Worn armor.** The capture never runs a player's own tick, where vanilla applies what the player wears, so there a
  golden helmet protects nobody. Obsidian applies armor as a hit lands. The replay's players wear armor without its
  attribute modifiers, and the mark that leaves on the item isn't compared.
- **Constructor draws.** Vanilla draws a mob's UUID and starting yaw from its random. Obsidian doesn't, so the replay
  takes those draws itself, as for the brute.
