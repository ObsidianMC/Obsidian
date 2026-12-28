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

Every scenario in the fixture must match. Every tick compares the allay's movement, route,
controls, health, held item, carried stack, note and jukebox state, running behaviours, sensor timers, 18 of its
memories, its random draws and the level's. It also compares the items on the ground, the players' inventories, and the
order of the sounds, entity events, particles and pickups the player is sent. The duplicate is compared from its first
tick. The reloads compare the brain, equipment, inventory, note, cooldown, gravity and pickup flag as saved.

## What the replay leaves out

The test prints three named exclusions on its `Excluded:` line:

- **step sounds** ([mob step sounds](mob-step-sounds.md)). Obsidian's mobs make none, so the replay has no step sound
  draws of its own to compare. The captured allays make none either, and a capture with one would fail.
- **NoGravity saved as false.** Vanilla leaves `NoGravity` out of a save when it's false and Obsidian writes it. The
  replay treats the two as equal. Both reload scenarios cover this.
- **saved keys other than the seven compared.** A reload compares `Brain`, `equipment`, `Inventory`, `listener`,
  `DuplicationCooldown`, `NoGravity` and `CanPickUpLoot`. The capture keeps only these, so no capture covers a wrong or
  missing value under any other key.

What the replay can't show, because of how it or the capture works:

- **The rest of the level's tick.** Each tick runs the scenario's actions, block events, one pass over the allays and
  items in the order they joined, and then block entities. There is no chunk simulation, no scheduled block or fluid
  tick, and no ordinary player tick. So no player picks up what the allay throws, and players move only when a scenario
  places them.
- **A note timer running down.** The capture sets the timer to 3 ticks instead of waiting out all 600.
- **A jukebox used by hand.** The capture puts the disc straight into the jukebox and stops the song with the disc still
  in it.
- **The duplicate's own randomness.** The capture seeds the newborn's yaw and sensors, and the replay does the same. The
  duplicate is shown after that, not as duplication left it. The capture records no UUID for it.
- **The draws a new allay or item makes.** The replay makes the draws for an allay's UUID and yaw, and for a dropped
  item's UUID, yaw and bob, from a random of its own. An item Obsidian spawns gets a fresh random only after it's made.
  So the item births' construction draws and the random they continue from would still match if Obsidian's constructor
  drew too much, too little or in another order.
- **How a sound is sent.** A sound at a position and a sound that follows an entity give the same row. The rows hold the
  sound's name, volume, pitch and seed, but not its category, the entity it comes from or its position.
- **When a queued packet goes out.** The allay's sounds and pickups are queued, and the broadcaster drains its queue
  on a timer of its own, apart from the game tick. The replay's recorder takes each packet as it's queued, so the order
  it compares is the order they were made in. On a live server a packet sent at once can overtake one still waiting in
  the queue, and the replay wouldn't show that.
- **What the client is told.** The entity data for dancing and being able to duplicate isn't compared as packets, and
  neither is an entity's spawn packet, so a wrong starting velocity would pass. A particle's type, position, spread and
  count are compared, but not its speed, where a note's particle is heading or how long it takes.
- **Loading vanilla's own save.** The reload scenarios load what Obsidian saved, after comparing it with vanilla's save.
  They never load the captured vanilla NBT.
- **Fields an allay never fills.** The captured `arrows` are always 0, and `meleePathDelay` and `stillTimeout` always
  null, because no scenario has arrows and an allay has neither a melee goal nor a happy ghast's timer. The other mobs
  and births the capture lists are always empty too. The replay reads them all from Obsidian's level and mob, which
  shows only that Obsidian has none either.

## Differences from vanilla

These differ from vanilla, and no capture covers them:

- **Advancements.** Vanilla fires `thrown_item_picked_up_by_entity` when an allay takes an item a player threw. It fires
  `allay_drop_item_on_block` for the player the allay likes when the allay throws an item, which is how delivering to a
  liked note block counts. Obsidian fires neither.
- **The interaction's game event.** The handler every mob's interaction goes through (`InteractWithEntityAsync` in
  `MainEventHandler.cs`) waits for the interaction, then emits the entity-interact game event in the level the allay is
  in by then. It doesn't check that the player and the allay are still in the level the click was made in.
- **A pickup during a transfer.** The stack on the ground shrinks under the item's own transfer lock. The allay checks
  that it's still in the level before taking that lock, and adds to its carried stack after releasing it. If the allay
  is moved or removed in between, an allay that already left gets the items.
- **The velocity of other spawned items.** An item given a motion and spawned through `AbstractLevel.TrySpawnEntity`
  reaches clients with zero velocity in its spawn packet. The allay's throw sends its motion, but the other callers
  weren't checked.
- **Two ticks of one allay at once.** The level ticks an allay once at a time. `Region.BeginTickAsync` is public and
  takes no part in that, so a caller that runs it while the level ticks can tick an allay twice at once. Only one tick
  can advance a given countdown state. Loading a saved in-flight note makes it eligible for delivery again. Both ticks
  can send its restored particle, and the rest of the allay's tick assumes one caller at a time.
- **A held item with Curse of Vanishing.** Vanilla doesn't drop it when the allay dies. Obsidian drops the held item
  whatever its enchantments.
- **A jukebox saved on its song's last tick.** Vanilla loads it as not playing and forgets the saved song position.
  For an unmodified disc saved at the stop threshold, Obsidian also loads it without playing and keeps
  `ticks_since_song_started` in the jukebox's data. Taking the disc out or breaking the jukebox then sends one
  `jukebox_stop_play` game event and one stop event (level event 1011) more than vanilla does.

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
- dropping the held item and the carried stack on death;
- an allay without AI, which still heals, counts down its duplication cooldown, picks up items and receives a note
  already on its way;
- the throw sound of a silent allay, which is still heard;
- the parent's duplication cooldown, which starts even if its duplicate then fails to spawn;
- the `duplicates_allays` item tag, which decides what makes a dancing allay duplicate, not a fixed amethyst shard;
- not going after a wanted item outside the world border, whose edges stop at the largest world size (29,999,984);
- a jukebox's hearing range, measured between the jukebox's block and the block the allay's eye position is in;
- a dropped item whose move is rejected, which still ages;
- a note played while the allay ticks on another thread, which is heard as if the two had taken turns;
- the throw sound's place among the allay's other sounds in one tick.

One thing looks like a bug but is vanilla's own behaviour. An allay reloaded with no note on its way sends the vibration
particle of its next note twice. Loading sets a flag to send the particle again, and vanilla's `VibrationSystem.Ticker`
only clears it once a vibration is on its way. Ticks 5 to 24 of `allay_jukebox_duplication_and_reload` show the flag
staying set. No capture plays a note after such a reload, so the second particle itself isn't shown.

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

They are no longer written, and a loaded allay's next save has none of them. `AllayLegacySave` loads such a save,
clears what it held and checks that it stays cleared after a save and reload.

## Plugins

- **The goals are gone.** `minecraft:allay_delivery`, `minecraft:random_stroll` and `minecraft:look_at_player` were
  removed from the allay. A plugin that looked one up, removed or replaced it through `IGoalSet` no longer finds it, and
  can't remove or replace the brain's own behaviours.
- **A throw is deferred.** The item spawns after the throwing behaviour returns, before the next behaviour in the same
  pass runs. If it can't be spawned, the allay keeps it.
- **A stack that can't be dropped stays with the allay.** The player who takes the item from the allay's hand
  receives it, and the allay clears its liked-player memory, as in vanilla. Vanilla empties the allay's inventory
  before it drops the stack, so a stack the level refuses is lost. Obsidian keeps it, and the allay can later deliver
  it to a note block it remembers or to the next player who gives it an item.
