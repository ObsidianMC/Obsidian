# Allays

**Status:** open.

The allay runs on vanilla's brain (`AllayAi.cs`) instead of goals and a hand-written tick. A player gives it an item,
and it likes that player from then on. It flies to dropped items of the same kind within 32 blocks, takes as many as
its one inventory slot has room for, and throws them one at a time at its target. The target is the space above a note
block it heard in the last 600 ticks, or else the player it likes, within 64 blocks. After a throw it picks nothing up
for 60 ticks. With nothing to carry it stays within 16 blocks of the target, looks at entities near it and strolls
through the air. It panics when hurt and dances to a jukebox within 10 blocks. An amethyst shard makes a dancing allay
duplicate, and then neither allay can duplicate for 6000 ticks.

`AllayBrainReplay` replays six scenarios from `allay_ticks.json` for a total of 164 ticks.

| Scenario | What it shows |
|---|---|
| `allay_match_pursue_and_throw_to_owner` | Flying past bread to cookies that match its renamed one, waiting out their pickup delay, and three throws to its player rather than the nearest one |
| `allay_fill_slot_and_leave_remainder` | A slot that fills to 64 and leaves three cookies behind, a renamed cookie that doesn't stack, a spectator it won't deliver to, and no pickup during the cooldown |
| `allay_idle_flight_then_panic` | A stroll through the air, the ambient sound, then fire damage, panic and healing |
| `allay_note_priority_refresh_and_expiry` | A note block chosen over its player, refreshed by a second note, kept when another block plays, and forgotten when its timer runs out |
| `allay_reload_with_inventory_and_vibration` | A save and load with four cookies carried and a note on its way, then a player who takes the held item back |
| `allay_jukebox_duplication_and_reload` | Dancing, one duplicate for one shard, a second try that's refused, a reload that keeps the cooldown but not the dance, and the song stopping |

Every scenario in the fixture must match, and no field is excluded. Every tick compares the allay's movement, route,
controls, health, held item, carried stack, note and jukebox state, running behaviours, sensor timers, 18 of its
memories, its random draws and the level's. It also compares the items on the ground, the players' inventories, and the
order of the sounds, entity events, particles and pickups the player is sent. The duplicate is compared from its first
tick. The reloads compare the brain, equipment, inventory, note, cooldown and gravity as saved. Vanilla leaves
`NoGravity` out of a save when it's false and Obsidian writes it, so the replay treats the two as equal.

What the replay can't show, because of how it or the capture works:

- **The rest of the level's tick.** Each tick runs the scenario's actions, block events, one pass over the allays and
  items in the order they joined, and then block entities. There is no chunk simulation, no scheduled block or fluid
  tick, and no ordinary player tick. So no player picks up what the allay throws, and players move only when a scenario
  places them.
- **A note timer running down.** The capture sets the timer to 3 ticks instead of waiting out all 600.
- **A jukebox used by hand.** The capture puts the disc straight into the jukebox and stops the song with the disc still
  in it.
- **The duplicate's own randomness.** The capture seeds the newborn's yaw and sensors, and the replay does the same. The
  duplicate is shown after that, not as duplication left it.
- **What the client is told.** The entity data for dancing and being able to duplicate isn't compared as packets. A
  particle's type, position, spread and count are compared, but not where a note's particle is heading or how long it
  takes.
- **Fields the capture never fills.** `arrows`, `meleePathDelay` and `stillTimeout` are written as fixed values.

This differs from vanilla, and no capture covers it:

- **A held item with Curse of Vanishing.** Vanilla doesn't drop it when the allay dies. Obsidian drops the held item
  whatever its enchantments.

These follow vanilla's rules as we read them, but no capture shows whether they match:

- matching potions by their contents;
- giving or taking an item with the off hand or in creative mode, and taking one back with a full inventory;
- the exact edges of the 10, 16, 32, 64 and 1024 block ranges;
- wool between a note block and the allay, and the nearest of several notes played in one tick;
- forgetting a note block that was broken or is in another dimension;
- a save made after a note is played but before it sets off toward the allay;
- swimming up in water or lava;
- picking nothing up while `mob_griefing` is off;
- ignoring damage from the player it likes;
- a song that plays to its end, a disc taken out, a jukebox broken, or an allay that leaves its range while dancing;
- panic that stops a dance;
- a duplication cooldown that runs out;
- dropping the held item and the carried stack on death.

**Where to start:** `AllayAi.cs` for the brain, `Allay.cs` for the inventory, dancing and duplication, and
`AllayNoteListener.cs` for notes. Add a scenario to `allay_ticks.json` as
[scenario captures](../scenario-captures.md#allay-brain-oracle) describes; the replay runs every scenario in the file.

## Old saves

Vanilla keeps the liked player, the note block and both timers in the brain's memories, and the carried stack in
`Inventory`. So does Obsidian now. A save from an older version has them in tags of its own, which are still read when
vanilla's are missing:

- `ObsidianLikedPlayer`, the player it likes;
- `ObsidianCollected`, the carried stack;
- `ObsidianThrowCooldown`, up to 60 ticks;
- `ObsidianNoteBlock` and `ObsidianNoteBlockTicks`, up to 600 ticks. The block is taken to be in the allay's dimension.

They are no longer written. No test loads such a save.

## Plugins

- **The goals are gone.** `minecraft:allay_delivery`, `minecraft:random_stroll` and `minecraft:look_at_player` were
  removed from the allay. A plugin that looked one up, removed or replaced it through `IGoalSet` no longer finds it, and
  can't remove or replace the brain's own behaviours.
- **A throw waits for the brain.** The item spawns once the brain's pass has ended. If it can't be spawned, the allay
  keeps it.
