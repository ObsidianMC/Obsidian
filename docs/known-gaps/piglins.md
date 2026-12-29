# Piglins

**Status:** open. The piglin fights, flees, turns, takes items, barters, hunts, dances and guards its gold and chests as
vanilla's does, and its babies ride hoglins. [Left to build](#left-to-build) lists what riding still lacks; see also the
[brain plan](../mob-ai-brains-plan.md).

The ordinary piglin runs on vanilla's brain (`PiglinAi.cs`) instead of goals. `PiglinBrainReplay` replays 45 captured
scenarios and compares every recorded field, apart from what [Replay exclusions](#replay-exclusions) lists.

- `piglin_ticks.json`: all 14 match. They cover four spawns, idling, the sword chase, the choice of target, retaliation
  with the piglins it tells, universal anger, the two ways of fleeing, the hoglin retreat, the loss and death of a
  target, and the repellent with the door.
- `piglin_weapon_ticks.json`: all five match. They cover the crossbow's charge and shot, its interruption and recovery,
  a reload while the piglin readies a loaded crossbow, an adult and a baby that zombify, and a fight with the golden
  spear.
- `piglin_item_ticks.json`: all 14 match. They cover walking to an ingot and giving up on one, the hand-over, barter with
  and without a player in sight, gold worn and stored, nuggets and a full inventory, food, better weapons and armor, a
  baby's ingots, hits while admiring, the pickup switches, death drops and a reload.
- `piglin_hunt_ticks.json`: all 12 match. They cover who starts and joins a hunt and what blocks one, the kill, the
  celebration and the dance, a killed wither skeleton, a baby that rides a hoglin, loses its mount or stacks on other
  babies, and guarded blocks and containers. The capture's chunks are loaded but don't tick blocks, so no piglin there
  makes a new path when a block breaks near it. The replay sets only that for navigation (`NavigationChunksOnlyLoaded`);
  whether a mob ticks goes by the normal range check. On a server, piglins near players do make a new path.

## Left to build

- **Riding.** A baby piglin seeks, boards and leaves baby hoglins and the babies on them as captured. No capture has a baby
  within reach of a mount while its boarding cooldown runs: the countdown is compared, but not that it keeps the baby
  from boarding. What every riding mob still lacks, piglins included, is in [Mob riders](mob-riders.md).

## What else differs from vanilla

- **Guarded blocks and containers without a capture.** Piglins mind every block of the `guarded_by_piglins` tag and
  every container vanilla names (`PiglinAnger.QueueTheft`). The captures break a gold block and a barrel, and open a
  chest, trapped chest, barrel, ender chest, shulker box and copper chest. Built from vanilla's code alone: the tag's
  other blocks, a double chest, opening a chest boat or chest minecart, and breaking one or a hopper minecart by hand.
- **When guarded anger lands.** Vanilla angers the piglins as the block breaks or the container opens. Obsidian does it
  the next time the level runs its queue, so for a chest boat or cart it's a tick after the click or the hit. It goes by
  the player's place and game mode at the theft, and nobody gets angry if the player left the level by then. A save
  between a break and that turn can keep the broken block without the anger.
- **What guarded anger reads late.** The piglins asked are those near where the theft happened, and one that considers
  the thief measures its distance to that place. Where the piglins stand by then, and the player's team and how well
  they're seen, are read only when the queue runs. With `universal_anger` the nearest player is the one each piglin's
  last scan found.
- **A chest boat or cart that changes level as it opens.** `VehicleInventory.OpenGuardedAsync` notes the vehicle's level
  and place before the menu opens, for the vibration and the anger. A plugin on another thread that moves the vehicle
  and the player to another level in that instant gets the menu there, and both effects in the level they left, where
  the anger then finds no thief.
- **An ender chest gone before it opens.** A plugin's handler of the click can remove the ender chest before the server's
  handler opens its menu. No menu opens then (`AbstractLevel.IsContainerWindowValid`), but the player still gets the
  statistic and the piglins' anger. Vanilla asks for the chest's block entity first (`EnderChestBlock.java:79`).
- **A hunter that leaves mid-hunt.** Piglins skip an ally that left the level (`PiglinAnger.StillWith`). A plugin on
  another thread can still move one away between that check and the write of its hunting cooldown, which then changes a
  mob of another level.
- **Sneaking at a chest boat.** A click on a chest boat waits for the level's queue and then asks whether the player
  sneaks at that moment (`ChestBoat.InteractAsync`). Vanilla uses what the click said. A player who lets go of sneak
  right after the click can board the boat instead of opening its chest.
- **A chest boat's rider.** Vanilla opens the chest, and angers piglins, when a player riding the boat presses the
  inventory key. Obsidian opens nothing then (`PlayerCommandPacket`).
- **When clients see a dance.** The dancing flag goes out in the next level tick, as in vanilla. Vanilla sends every
  other changed flag then too, and Obsidian sends those at once. It goes to every player in range, also one whose client
  hasn't loaded the piglin's chunk, where vanilla tells the players tracking it. Changed gear has the same gap; see
  [Equipment and removal packets](equipment-and-removal-packets.md).
- **A dance across levels.** A piglin that changes level between starting or ending a dance and the next tick sends the
  changed flag from its new level's queue (`Piglin.ShowDancing`). A client that was told of it in the new level before
  that shows the old one until that queue runs.
- **A wither skeleton's gear.** `piglin_kill_wither_skeleton` covers only a piglin's kill of one that holds a plain
  sword. For a player's kill Obsidian draws for a worn slot even if its chance is zero, and drops gear that a curse
  should destroy (`WitherSkeleton.OnDeathAsync`). It also leaves out Looting and the random wear of what drops, and
  the slot isn't emptied (`Mob.dropCustomDeathLoot`). Each species rolls its own gear here, with no shared step to fix.
- **Crossbow.** For a plain crossbow the charge, the wait, the shot and backing away follow vanilla, and the captures
  cover them. Multishot, firework rockets, Quick Charge and a crossbow in the off hand are built from vanilla's code
  with no capture; the bullets below say where they differ.
- **Multishot.** Vanilla marks the two extra rounds intangible, and their arrows can only be picked up in creative.
  Obsidian keeps plain copies of the rounds, and no piglin's arrow can be picked up. For a shot almost straight up or
  down, vanilla spreads the side arrows around the shooter's up vector and Obsidian around the world's Z axis.
- **Crossbow enchantments and tipped arrows.** Vanilla runs the enchantment effects of the projectile and the weapon
  as the arrow spawns and as it hits, and takes a tipped arrow's color from its potion. Obsidian handles part of those
  effects and takes the color from a short list of effects.
- **Firework rockets.** Vanilla turns the rocket the way it flies and sends its speed as it spawns. Obsidian's starts
  unturned and is sent with no speed, and its lifetime is drawn from the global random.
- **Charging sounds.** Vanilla's crossbow keeps one pair of "start" and "middle" sound flags for all its users, and
  takes the sounds and the charge time from enchantment effects. Obsidian keeps the flags per use and has fixed Quick
  Charge rules, so piglins that charge together can sound different.
- **A crossbow that breaks.** Obsidian empties the hand. Vanilla also sends the item's break event.
- **Using an item.** Vanilla sends what the mob holds before it marks the hand as used, and Obsidian sends the mark
  alone. Vanilla emits the vibrations an item asks for as its use starts and stops, and Obsidian emits none. A piglin
  killed while it charges keeps the use and the mark until it's removed, where vanilla clears both as it dies.
- **Arrow hits.** See [Arrows](arrows.md): which of several entities an arrow hits, piercing, water and the rest
  hold for a piglin's arrows as for any other.
- **Arrow knockback on mobs.** An arrow knocks a player along its flight, as in vanilla. It knocks a mob away from the
  one who shot it (`Mob.ApplyDamageAsync`), and Punch halves the motion the mob had before it adds its own
  (`Arrow.ApplyHitEffectsAsync`). Vanilla knocks a mob along the flight too, and Punch keeps all of its motion. No brain
  replay covers an arrow's hit on a mob, or Punch on a player or a mob.
- **Golden spear.** The approach, the charge with its hits, going back for another run and the retreat follow vanilla.
  The spear only hits living entities, where vanilla's also hits boats, end crystals and the like. No capture covers a
  mounted piglin, throwing a rider off its mount, or a target that isn't a player.
- **A mounted piglin's spear.** Vanilla steers the mount: the charge and the retreat go to the navigation of the mob
  the piglin rides, and its reach counts the mount's width. Obsidian sends them to the piglin's own navigation and
  measures from the piglin alone, so a mounted piglin doesn't charge.
- **What a spear reaches.** Obsidian looks for targets by where their feet are, so it can miss a very large mob whose
  box the spear crosses, and its ray stops at blocks but not at the world border. A stack a plugin took `attack_range`
  from has no spear reach at all, where vanilla's falls back to the mob's own reach. The targets of a tick are found
  once: if one hit's handler moves a later target elsewhere in the same level, the spear still touches it.
- **Death drops.** The order and the rolls follow vanilla. Looting doesn't raise a slot's drop chance, which it does in
  vanilla, and no capture covers a player's kill.
- **Whose kill it is.** Vanilla credits a tame wolf's hit to its owner, and the credit is gone 100 ticks after the hit.
  Obsidian credits a player's own hits alone and still counts the 100th tick (`Mob.RecentPlayerAttacker`). A piglin
  that only a player's wolves hit drops none of the gear it spawned with, and its loot table sees no player.
- **A deadly hit and its off hand.** Vanilla's piglin reacts to a hit after it died of it, and equips, stores or loses
  what its off hand still holds. Obsidian's leaves that in the hand. It shows with `mob_drops` off: vanilla's dying
  piglin puts on a golden helmet it was admiring.
- **Which item it goes for.** Of wanted items at the same distance, the piglin walks to the one with the lowest entity
  ID, and of several in reach it takes that one first. Vanilla goes through them in the order its entity sections hold
  them.
- **Who sees a pickup.** Obsidian sends the pickup animation to the players near the piglin, and vanilla to those that
  track the item. At the edge of the view distance a client can be told of an item it never saw, or miss the animation.
- **Distracting a piglin.** Vanilla grants "Oh Shiny" to a player without `piglin_safe_armor` (the four pieces of golden
  armor) when an adult piglin picks up a `piglin_loved` item they threw, or when they hand an adult a gold ingot. A baby
  doesn't count. In Obsidian a player's drop doesn't record who threw it, and neither the pickup nor the hand-over
  triggers an advancement.
- **Barter luck.** Vanilla draws every barter from one saved random sequence for the whole server. Obsidian has one per
  level and doesn't save it (`BlockLoot.SequencesFor`), so another dimension or a restart starts the same results over.
- **Changed barter tables.** For a table a plugin replaced, the roll doesn't know what the piglin wears or whether it's
  a baby, so conditions on those can come out wrong. A result with a count of 0 isn't thrown, where vanilla throws an
  empty item. A stack whose `max_stack_size` the table lowers is split by the item's own limit. A table that names no
  random sequence draws from a fresh seed, not from the level's random. Vanilla's own table does none of this.
- **Commands and its inventory.** Vanilla's `/item` reads and changes the eight stacks a piglin carries as `inventory.0`
  to `inventory.7`. Obsidian's finds no such slot (`CommandSlots`).
- **Handing it an ingot.** The piglin refuses a player more than four blocks away (`Piglin.InteractAsync`). Vanilla leaves
  that to the player's own reach.
- **Better armor and weapons.** They are compared by the item's modifiers alone. Vanilla starts from the piglin's own base
  values, which matters only for modifiers that multiply. An item that names who may wear it is worn by any piglin.
- **A swing after a hit.** Vanilla counts a swing on in each of the entity's ticks, and Obsidian from the game time it
  began (`Living.Swing`). A swing that a hit starts before the piglin's tick can hold off the next one a tick longer.
- **Armor wear.** Hits wear no mob's armor except the body armor of a horse or a wolf (`Mob.BodyArmorWears`). That
  follows vanilla's source, but a capture covers it for the piglin only.
- **Armor attributes.** Vanilla applies an item's modifiers by slot, after the item use, on every living mob, and also
  for armor modifiers on items that aren't armor. Obsidian's piglin takes its armor from the material of what it wore
  as the tick began (`Mob.AppliesArmorOnTick`), and other mobs from what they wear now. Changed or removed armor
  modifiers, and the tick a swap takes effect, can differ. Making the piglin's rule the general one broke the brute
  and hoglin replays, so it stays the piglin's.
- **Turning into a zombified piglin.** The shared handover leaves out the mount and riders, the leash, the fall
  distance, the body's turn, the player-hit timer, the sleeping position, fire, invulnerability, tags and custom
  entity data, as in [Piglin brutes](piglin-brutes.md). A drop the level refuses as the piglin turns is tried again
  while the server runs, but it isn't saved, so a shutdown before then loses it. The drops join the level just after
  the swap, so a save taken in that instant has neither the old piglin nor its drops.
- **IDs of a turning piglin's drops.** Vanilla makes the drops before the zombified piglin, and Obsidian after it, so
  they get other entity IDs. An item on the ground moves every fourth tick, on a tick its ID picks, so those drops can
  settle a few ticks earlier or later.
- **Bastion piglins.** Vanilla finalizes the mobs a structure places, so a Bastion's piglins start with their hunt
  memory and spawn state and keep the template's age and weapon. Obsidian's structure placement finalizes no mob.
- **Players at the same distance.** Vanilla sorts them by when they entered the section. Obsidian stamps an entry
  before it commits it, so when two players enter a section at once a piglin can prefer the other one.
- **Anger while a plugin decides.** While a piglin waits for a plugin's target hook, a retreat that resumes can erase
  anger that came later, and a memory read or expiry at that moment can see or clear part of a newer write. A second
  hit in that wait still tells the adults nearby, and they stay angry after the piglin itself flees. Vanilla does all
  of it on the level's thread.
- **A click that waits.** A player's use of an entity waits for the level's queue, and the piglin takes the ingot the
  hand holds when its turn comes. A player who clicks and switches to another ingot at once can hand over that one. If
  the piglin and the player both changed level in between, the old level's queue still runs the use. This holds for
  every mob's interaction, not only the piglin's (`MainEventHandler.OnEntityInteract`).
- **Gold taken as admiring runs out.** Attacks, uses and the piglin's tick normally take turns on the level's queue. A
  use still waiting on the old level's queue after the piglin and the player both travelled doesn't, and neither does a
  use or a hit from a plugin's own thread, or the damage of `/effect`. The stacks move under a lock
  (`Piglin.carriedGate`), but a mob's memories aren't locked. If one thread is clearing the admiring memory in the
  instant another hands over gold, the new memory can lose its time, and the piglin admires that ingot until it's hit.
  If the gold comes just after the tick saw that nothing is admired, the piglin barters it at once. The same holds for
  any memory such a call writes on any mob with a brain. Vanilla does all of it on the level's thread.
- **Items moved from two threads.** If a plugin's thread or `/item` changes what a piglin carries just as it puts
  something away, it throws that item instead, or leaves it on the ground if it was picking it up. A drop is spawned
  just after it left its slot, so a save taken in that instant has it nowhere.
- **A save in the middle of a pickup.** A piglin that takes a whole stack of nuggets has it before the item entity is
  removed from the level (`Piglin.PickUpAsync`). A save that catches both the still full ground stack and what the
  piglin already stored or equipped records those items twice. The next save after the removal replaces it, so it only
  shows if the server stops before one. Vanilla saves between ticks.
- **A piglin killed from another thread.** A plugin can kill or remove a piglin outside the level's queue, and so does
  `/kill` typed in chat or the console. Two moves can lose an item to that. A pickup checks that the piglin is alive and
  in its level just before it takes the stack (`Piglin.PickUpAsync`). If the piglin is killed in between with
  `mob_drops` off, or removed directly, the stack is gone with it. A dispenser puts armor on a piglin first and makes
  its drop certain after (`DispenseBehaviors.TryEquip`). If the piglin is killed in between, that armor drops only by
  the slot's usual chance, and not at all without a player's part in the kill. Vanilla does all of it on the level's
  thread.
- **A plugin's tighter reach.** A plugin that sends a piglin, or any mob, to a block and then asks again with a smaller
  reach gets a new search. If the new route has the same nodes, the mob keeps the old one, as vanilla's `moveTo` does,
  and with it the old route's answer to whether it reaches the target.
- **Fire.** Vanilla's piglins never path through fire and avoid the blocks beside it more than other mobs do (path
  costs of -1 and 16). Obsidian's keep the default costs, as the [piglin brute](piglin-brutes.md) does.
- **Fleeing and plugins.** A piglin drops its target as it flees with its herd. A plugin that cancels that target change
  keeps the piglin fighting, so it doesn't flee.
- **Targeting range.** Until a mob scans again, it targets within the follow range of whichever mob scanned last.
  Vanilla keeps that range in the static fields of `Sensor`, for the whole server. Obsidian keeps one per level
  (`AbstractLevel.SensorTargetingRange`), because levels tick in parallel, so a scan in one level doesn't change the
  range in another. A mob that has a brain in vanilla but still runs on goals in Obsidian doesn't set it.

## Shared rules this work touched

Fixing the piglin's fights changed rules other mobs and players share. These differences were there before and are
still open.

- **Called zombies.** A zombie that calls another loses 0.05 of its chance to call more. Vanilla saves that as a modifier
  of `spawn_reinforcements`, Obsidian as a lower base value. The chance is the same.
- **Who calls reinforcements.** On Hard, any mob of vanilla's zombie family with enough chance calls its own kind, a
  leader zombified piglin included. Obsidian's zombified piglin never calls, and its husk and drowned call zombies.
- **Leader zombies.** Vanilla adds a max-health modifier and doesn't refill health when a leader converts, loads or
  changes dimension. Obsidian sets a rounded base and refills each time the leader setup runs.
- **Baby zombies' eyes.** Vanilla has them at 0.775 for the zombie and drowned, 0.825 for the husk and 0.67 for the
  zombie villager. Obsidian has 0.93 for all four. The zombified piglin's is right.
- **Armor wear from hits that overlap.** Vanilla wears a player's armor only for damage the hurt cooldown lets through.
  Obsidian checks the cooldown before the inventory work and again as health changes, so two hits at once can wear the
  armor twice.
- **Hurt packets.** Vanilla sends a player's hurt animation to that player, and for a fresh hit on a mob a damage event
  that names the source. Obsidian sends the player's animation to the level and a hurt animation for the mob.
- **Body armor of horses and wolves.** Vanilla wears it only if the item is equippable, can take damage, wears on
  hurt and isn't immune to the damage. Obsidian wears it without those checks.
- **A dead player's cursor and crafting items.** Vanilla throws them the way the player faces, with four draws each,
  after the inventory's own drops. Obsidian drops them first and tosses them as it does the rest, with two draws.
- **Spear pushes.** A mob's spear hit is dealt as a melee hit, and the push that comes with it is taken back
  (`Mob.DealSpearDamageAsync`), since vanilla's spear damage pushes nobody. The push stays if a plugin's damage
  handler moves the target during the hit, or if the target stands right on the piglin, where the push's direction is
  rolled. A player's spear still pushes twice.

## Replay exclusions

### Inert wither skeleton navigation speed

The wither skeleton has no navigation path at spawn or on any tick of `piglin_target_priority` (actor 2010, ticks 1 to
125) and `piglin_baby_hurt_and_nemesis_fear` (actor 2012, ticks 1 to 195). Vanilla initializes its unused navigation
speed to 0 and Obsidian initializes it to 1. The same holds for the skeleton of `piglin_kill_wither_skeleton` on ticks 1
to 105. The replay leaves out only that actor's `spawnState.navigationSpeed` and
`navigationSpeed`, when both paths are absent and the two speeds are 0 and 1. This is "Navigation speed" in [Piglin brutes](piglin-brutes.md).

### Discarded piglin's last move

Vanilla finishes the tick of a piglin that zombified, so the discarded piglin falls once more and keeps its path.
Obsidian ends a mob's tick once it has left the level (`Mob.CanGoOnIn`) and clears its path as it's removed
(`Mob.RemoveAsync`). No player sees either. In `piglin_zombification` the replay leaves out the motion of the discarded
adult from tick 5 and of the discarded baby (actor 2010) from tick 9. From tick 9, while the baby is removed and
Obsidian's has no path, it also leaves out the baby's `navigationPath` and `control.navigation.nodes`, `next`,
`reached`, `done` and `target`. The path in the baby's memories is still compared. This is "The discarded brute's
last move" in [Piglin brutes](piglin-brutes.md).

A hoglin the hunt killed keeps its path in vanilla too once it's removed. For the hoglin of `piglin_hunt_celebrate` (from
tick 66) and `piglin_hunt_dance` (from tick 94) the replay leaves out `navigationPath` and `control.navigation`, while it's
removed and Obsidian's has no path. Before that the dying hoglin's movement, target and path are compared. The path in
its memories is always compared.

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
| `piglin_guarded_block_break` | 2001 | 52 to 70 |
| `piglin_guarded_container_kinds` | 2001 | 86 to 105 and 110 to 121 |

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
entries of `spawnNbt.attributes` and `constructedNbt.attributes` alone, for the piglin and every actor of every
scenario, and in both only an entry that meets both conditions: vanilla's list has no attribute with that ID, and the
entry equals the one a new mob of that type saves, base and modifiers included. An attribute vanilla did save is always
compared, and so is one with a changed base or a modifier.

### Player push

Vanilla's server adds a mob's push to a player's motion. Obsidian leaves the player's motion alone. In
`piglin_avoid_zombified_and_zoglin` the fleeing piglin runs through player 2001 on ticks 132 to 136 and no hit lands
after that, so the push stays in the recorded motion to the end. The replay leaves out that player's sideways motion on
ticks 132 to 195. In `piglin_guarded_container_kinds` the angry piglin overlaps player 2001 from tick 80, and the
replay leaves out the same motion on ticks 80 to 121. That includes the sideways knockback of the hits at 86 and 110.
This is "Pushed players" in [Piglin brutes](piglin-brutes.md).

### Worn armor marker

The capture never runs a player's own tick, where vanilla applies what the player wears, so there a golden helmet
protects nobody. Obsidian applies armor as a hit lands. The replay's players wear armor without its attribute modifiers
instead, and the replay leaves the mark of that removal (`!minecraft:attribute_modifiers`) out of the `equipment` it
reads from a player. Everything else about those items is compared.

### Gear at a reload

A client that starts to see a mob is told its gear. The capture doesn't record that packet. In the item scenario with a
reload, the replay leaves out one equipment packet of the reloaded piglin's spawn: one that comes after the packet that
adds the piglin and lists exactly what it wears, each slot once. It fails if there's none. Any other equipment packet is
compared.

### Early swings

Obsidian keeps only when a swing began, and vanilla counts it on in each of the entity's ticks. In every scenario the
replay counts a swing that an action began before the entity's tick one step further than Obsidian's own state
(`PiglinBrainReplay.Swing`). So it doesn't show that such a swing can hold off the next one a tick longer, which is
"A swing after a hit" above.

The capture uses a block below vanilla's packet handler, which is what swings the arm. The replay sends the whole click,
so its player swings. In `piglin_guarded_container_sight` and `piglin_guarded_container_kinds` it counts the swing of a
block use as none, until that player's next swing (`PiglinBrainReplay.MarkUseSwing`). So it doesn't show how long that
swing lasts or that it resets the attack strength. It knows the swing by its game tick, so a second swing in the same
tick would be left out too.

### Loose item packets

The capture records when items appear and what each loose item is like after a tick, but not the packets that add an item
to a client or remove it. The replay of the item scenarios doesn't compare those packets or their place among the sounds
and events, so a drop sent after its owner's death event passes. For a broken guarded block it does check that the
packet that adds the drop has the motion the drop is born with. Both sides look for new items after the actions and
after each mob's tick, so an item that appears and is gone in between isn't seen.

### Item removal reason

Vanilla records why an entity was removed, and Obsidian doesn't. In the item scenarios the replay gives every removed
item the reason `DISCARDED`, so it compares that an item is gone but not why.

### Entity tick order

Vanilla ticks entities in the order they joined the level. Obsidian's level ticks them by entity ID, which differs for an
entity that joins after one with a higher ID. The replay ticks the entities itself, in the item and hunt scenarios in
the order they joined, whatever their IDs, so the level's own order isn't compared. In the hunt scenarios each tick goes
through `AbstractLevel.TickWithRidersAsync`, which does check that the mob is where mobs tick; in the others it doesn't.

The comparison shows that the same riders ticked in the same tick. It lists the riders a mount had before its tick, in seat
order, and keeps those whose tick count rose. So it can't show the real order among riders of one mount, a rider that
boarded during the mount's tick, or one that ticked twice.

### Passenger packets

Obsidian tells clients who rides whom at once (`Entity.SynchronizePassengers`). Vanilla's tracker does at the start of the
next level tick, one packet for each vehicle whose riders changed. Travel and plugin unloading count on the packet going
out with the spawn or before the removal, so Obsidian keeps sending at once. In the hunt scenarios the replay compares each
packet in the tick after its own.

It fails on a second packet for a vehicle in one tick, and on one that names the riders the last one did. One tick really
has a second: at tick 282 of `piglin_baby_stack` one baby gets off actor 2011 and another takes its seat. Obsidian sends an
empty seat and then the new rider, vanilla only the new rider. The replay expects exactly those two and compares the last.

The shift can't check where a passenger packet comes among the spawn, movement and removal packets of its tick.

### Unseen hoglin

In `piglin_baby_ride_lost_mount` the second hoglin (actor 2011) starts far from the player and is put next to them at tick
60. The capture sends what changes about its mobs but doesn't run vanilla's check of who sees them, so its player is never
told of this hoglin. Obsidian sends three packets about it to every player in range, and the replay's client receives
them: its rider at tick 115, and its death event and empty seat at tick 155. The replay takes these out and checks for
exactly these three and no others. Nothing shows that the packet that adds the hoglin reached that client, so the replay
can't tell whether the three come after it.

## What the replay sets up itself

Besides what [Worn armor marker](#worn-armor-marker), [Early swings](#early-swings) and
[Entity tick order](#entity-tick-order) describe:

- **Constructor draws.** Vanilla draws a mob's UUID and starting yaw from its random. Obsidian doesn't, so the replay
  takes those draws itself, as for the brute.

## What the replay can miss

- **Damage packets.** Vanilla sends the damage event that names the source before a player's death sound and entity
  event 3. The replay sees the sounds and the event, so a missing or late damage packet passes.
- **Sound range at its edge.** Vanilla measures hearing range from where the sound was made. The replay measures a
  mob's sound from where the mob is after its tick, and a placed sound from the packet's rounded place.
- **A converted piglin's birth.** The replay seeds the zombified piglin and gives it its UUID and head yaw once it's
  registered, as for the brute and the hoglin, so a changed draw at its construction can pass.
- **Impacts and parents.** The replay takes an arrow's hit on an entity from the damage that landed, a hit on a block
  from a raycast afterwards, and the parent of a drop or a converted mob from the first mob step that sees it.
