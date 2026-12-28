# Copper golems

**Status:** open.

The copper golem runs on vanilla's brain (`CopperGolemAi.cs`) instead of goals and a hand-written tick. With an empty
hand it walks to the nearest copper chest within 32 blocks sideways and 8 up or down, stands at it for 60 ticks and
takes up to 16 of the first stack. It carries that to the nearest chest or trapped chest and puts it in if the chest is
empty or holds the same item. It remembers the chests it visited or couldn't reach for 6000 ticks. When no chest is left
to try, it forgets them and waits 140 ticks. It queues at a chest someone else has open. While it waits it strolls or
stands still, and it panics when hurt. It weathers with age, can be waxed and scraped, hands its stack to a player who
clicks it with an empty hand, and becomes a statue once oxidized.

`CopperGolemBrainReplay` replays seven scenarios from `copper_golem_ticks.json` for a total of 530 ticks.

| Scenario | What it shows |
|---|---|
| `copper_golem_source_to_trapped_destination` | 16 iron taken from the nearer of two copper chests, then split over two slots of a trapped chest, whose signal rises and falls with the lid |
| `copper_golem_full_match_then_partial_deposit` | A named stack that finds its first chest full, puts two items in the second and keeps 14, then the wait once both chests are visited |
| `copper_golem_blocked_unreachable_and_changed_chest_retry` | A chest under a block passed over, one behind glass remembered as unreachable, an open one blocked halfway through, and a retry once the first is clear |
| `copper_golem_held_stack_and_loose_items_survive_reload` | A chest broken after the golem took from it, a save and load of the golem, a chest and the loose stack, then a player who takes the held stack |
| `copper_golem_open_double_chest_queues_and_closes_by_recheck` | Queueing while a player has a double chest open, taking from its right half first, and both lids closing on their next recheck |
| `copper_golem_idle_gate_and_panic_interrupt_transport` | Strolling and standing still between searches, then a hit that stops it at an open chest and starts its panic |
| `copper_golem_weather_deadline_wax_scrape_and_statue` | Weathering by a stage, waxing, unwaxing, scraping, and a named oxidized golem turning into a statue on its third try |

Every scenario in the fixture must match. Every tick compares:

- the golem's movement, route, controls, health, held stack and its drop chance, weathering, chest target, progress at
  the chest, running behaviours, sensor timers and 14 of its memories;
- the watched chests' slots, opener counts, last lid event and trapped chest signals, the block ticks that ran and the
  block events still queued;
- the items on the ground, the player's inventory and open menu, and the statue;
- the random draws of the golem, its idle choice, the level and the sound seeds;
- the game events, and their order among the sounds, entity events, block events and level events the player is sent.

## What the replay leaves out

The test prints two named exclusions on its `Excluded:` line:

- **movement step sounds and events** ([mob step sounds](mob-step-sounds.md)). The replay drops vanilla's two heard step
  sounds, the draws of their seeds and the step game events. It drops Obsidian's step events too.
- **hurt sound packet origin**, described next.

### Hurt sound packet origin

Vanilla sends the golem's hurt sound at a fixed position. Obsidian sends it through the path all its mobs share
(`Mob.PlayMobSound`), as a sound that follows the golem's entity ID. The replay leaves out vanilla's position and
Obsidian's entity ID for this one sound. It still compares the sound's ID, category, volume, pitch and seed, and its
place in the tick's order. One captured sound is affected, at tick 17 of
`copper_golem_idle_gate_and_panic_interrupt_transport`. The death sound takes the same path, and no scenario has one.

### What the replay can't show

These follow from how the replay or the capture works:

- **The rest of the level's tick.** Each tick runs the scenario's actions, scheduled block ticks, block events, one pass
  over the golem and items in the order they joined, and then block entities. There is no chunk simulation, no random or
  fluid tick, and no ordinary player tick. The player moves only when a scenario places them.
- **When a player's action lands in a live tick.** The capture runs a scenario's actions before the tick's scheduled
  block ticks. To match it, the replay moves the block-tick clock, runs the actions, runs the level's queued entity
  actions right after a player opens, closes or breaks a chest, and then runs the due block ticks. A live level moves
  the clock and runs the due ticks in one step, and only then runs the entity actions players queued. So the replay
  doesn't show where a live player's click falls among a chest's rechecks.
- **The order block ticks ran in.** The level keeps no record of it. The replay compares the due ticks that left the
  queues, in the order each chunk held them. Two rechecks ran in one tick only for the two halves of the double chest.
- **The result of a hit or a click.** The replay takes a hit as applied when the golem's health went down. It takes a
  click on the golem as used when the golem's interaction game event followed. It reads neither from what the call
  returned.
- **A player's head yaw.** An Obsidian player has one yaw, for body and head. The replay compares it with both of
  vanilla's, and every captured player faces straight ahead.
- **The path memory's position on its path.** Vanilla's `path` memory and its navigation share one path. Obsidian's
  memory holds a copy of the nodes, with no position on them, so the replay compares the navigation's position with
  both.
- **Fields a golem never fills.** The captured `arrows` are always 0, and `meleePathDelay` and `stillTimeout` always
  null. The replay reads them from Obsidian's level and mob, which shows only that Obsidian has none either.
- **Long waits.** Scenarios set the wait between searches to 2 ticks, and set the weathering stage and its deadline. No
  scenario waits out the 140 ticks, the whole panic or a weathering interval.
- **The draws a new golem makes for its UUID and yaw.** The replay makes these draws itself, for the first golem and for
  the loaded one. It would still pass if Obsidian's constructor drew too much, too little or in another order there. The
  draws after them, for the first wait and the sensors, are compared. The replay also seeds the idle choice's random.
- **The entity IDs and draws of dropped items.** The replay numbers new items itself. An item in Obsidian has no random
  of its own, so the replay compares the captured item's draws, of which there are none, with a random nothing uses.
- **Most saved values.** The golem's reload compares `Brain`, `equipment`, `drop_chances`, `weather_state` and
  `next_weather_age` with vanilla's save, and the loaded golem's position, motion and rotation, but no other key.
  The chest's saved tag is compared with vanilla's too, except for `keepPacked`. The loose item's isn't: the replay
  checks its stack, position, motion, age and pickup delay, and that its tag is the same after loading.
- **Loading vanilla's own save.** The reload loads what Obsidian saved. Obsidian also saves the held stack in
  `ObsidianEquipment` and reads that instead of `equipment` when both are there, so reading `equipment` isn't shown.
- **What the client is told beyond sounds and events.** Entity data, such as the weathering stage and the animation, is
  read from the server's golem and not from packets. Spawn, movement and equipment packets aren't compared.
- **When a queued packet goes out.** The recorder takes a queued packet at once. On a live server the hurt sound is
  queued and sent later, so the other sounds of its tick can reach a client first.
- **Other item components.** Stacks are compared by item, count, custom name and damage.

## Differences from vanilla

These differ from vanilla, and no capture covers them:

- **Shears.** Vanilla lets a player shear a poppy off the golem's antenna (its saddle slot). Obsidian's golem has no
  such interaction.
- **Death drops.** Vanilla rolls the golem's loot table, where Looting adds ingots, and drops equipment by its drop
  chance, the antenna's item included. Obsidian drops one to three copper ingots from the golem's own random, ignores
  Looting, always drops the held stack and never drops the antenna's item.
- **Reach.** A click counts only within 4 blocks and in sight (`CopperGolem.InteractAsync`). Vanilla's golem has no such
  check of its own.
- **The item in a click.** Vanilla uses the stack the player held when the click arrived. Obsidian queues the click and
  reads the hand when the golem's level runs it. A player who clicks with honeycomb or an axe and switches slots at once
  can wax or scrape with the new slot's item, or do nothing. If the hand changes while the click is being handled, the
  golem and the item both stay as they were. The selected slot can still change between that last check and the change.
  Then the item the click began with is the one used up or worn, though the player already holds another.
- **A refused scrape.** Vanilla rolls Unbreaking once the axe has scraped. Obsidian works out the axe's wear first, and
  then checks the golem and the hand again. A scrape refused by that check leaves the axe as it was, but may have taken
  an Unbreaking roll from the server's shared random.
- **`/item` during a transfer.** Vanilla runs commands and golems on one thread. Obsidian's `/item replace entity`
  doesn't wait for a golem that is moving items. If it sets the golem's hand between the transfer's last look at the
  hand and its change, the transfer overwrites the new item, and the item is lost.
- **A held stack over its item's limit.** Vanilla puts the remainder into the first empty slot and the chest discards
  anything above the slot limit, while Obsidian spreads the remainder across available slots.
- **Queueing on an old count.** Vanilla looks for whoever has the chest open each time. Obsidian reads the last opener
  count. After a golem takes from a double chest or leaves an open one, that count stays up until the chest's next
  recheck, up to 5 ticks later, and another golem keeps queueing until then.
- **Who a recheck counts.** Vanilla looks for openers whose hitbox touches a box around the chest's block. The box
  reaches 7 blocks out for a golem, and further while a player has the chest open. A player counts if their menu shows
  that very chest, and a golem if the chest it opened is at that position or joined to it. Obsidian keeps a golem while
  its position is within 7 blocks of the chest's center. It counts every player in the level whose window shows that
  very chest, however far away. Vanilla also closes the window of a player who walks out of reach. Obsidian doesn't for
  a chest, so its lid stays open.
- **A chest replaced while its viewers are counted.** Obsidian counts the viewers of each position and then looks up
  the chest standing there (`ReconcileContainerLids`). If another thread replaces a trapped chest between those two
  steps, the new chest takes the old one's count. It can then emit an open event and power its neighbours until its
  next count. Vanilla counts on the thread that changes blocks, so it can't.
- **A copper chest waxed or scraped while its lid is open.** The pending recheck is for the old block, and both servers
  drop it. Vanilla doesn't schedule another, so a lid whose golem left without closing it can stay open. Obsidian starts
  a new recheck 5 ticks from the change (`RearmChestRecheck`), which closes it.
- **Who closed an ordinary or trapped chest.** While a golem's recheck is scheduled for such a chest, a player can close
  it just before the recheck is due. The recheck then sees the closed window first, and the chest's close game event
  names nobody. Vanilla names the player. For a copper chest, Obsidian counts the windows closed so far just before each
  tick's block ticks, and names the player. If a player closes one after that and before the recheck runs in the same
  tick, the event names nobody there too.
- **Two chests at the same distance.** Both servers take the first one they find. Inside a chunk that order comes from
  each server's own map of block entities, so they can choose differently.
- **Building and reviving a golem.** A carved pumpkin doesn't build one
  ([dispenser behaviours](dispenser-behaviours.md)), and an axe doesn't turn a statue back into one
  ([waxing](waxing-bells-and-redstone-ore.md)).

These follow vanilla's rules as we read them, but no capture shows whether they match:

- a leash that stops the golem carrying items, and a search only one block out while it rides something;
- giving up and waiting after ten visited or fifty unreachable chests;
- passing over a locked chest, and one with a cat sitting on it;
- rolling a chest's loot table when the golem looks inside;
- a double chest whose other half is broken or replaced after the golem chose it;
- looking at a player within 6 blocks, every 40 to 80 ticks;
- a chest broken or unloaded while a golem has it open, whose count, lid and signal go with it, so that a new chest at
  the position starts closed;
- a player closing a copper chest before the tick that runs its recheck counts windows, who is counted first;
- `/setblock` and `/fill` replacing a container, which spills nothing and draws nothing from the level's random;
- keeping away from fire and other damaging blocks;
- the weathered and oxidized golems' own sounds, and a silent golem;
- a click with the off hand;
- dropping the held stack and the leash as it becomes a statue.

## Doors

The golem opens wooden and copper doors on its route and closes them behind it, unless another golem is coming through.
Iron doors stay shut to it. As in vanilla, the door behaviour is at priority 3 of its core activity, and the golem looks
for a route as a mob that can open doors. The behaviour (`InteractWithDoorBehavior.cs`) is the one the
[piglin brute](piglin-brutes.md) uses.

No golem scenario has a door, so no capture shows a golem using one. The golem replay checks only that its core activity
has a behaviour at priority 3 and that its memory of doors to close stays empty. The behaviour itself is checked with the
brute, in two scenarios with an oak and a copper door (`PiglinBruteBrainReplay`). These are still not covered for the
golem:

- a route through a closed door to a chest, and the ticks at which the door opens and closes;
- a door held open for another golem;
- a golem that panics or strolls through a door.

## Shared changes

Four changes made for the golem reach other blocks:

- **Broken containers** (`AbstractLevel.BlockEntities.cs`). When one of vanilla's containers breaks, every slot draws a
  scatter position from the level's random, empty slots included, and what it spills can be picked up at once. Campfires
  and crafters do the same. A lectern and a plugin's container draw only for the stacks they hold, and those keep the
  pickup delay of 10 ticks. Only the chest broken in the reload scenario is captured. Vanilla's lectern has the same
  delay but doesn't scatter its book: it drops it above the block, a quarter block toward its front, with no draw from
  the level's random.
- **Containers replaced by a command** (`PlaceBlockAsync` in `WorldCommandModule.cs`). `/setblock` and `/fill` delete
  what a container they replace holds, as vanilla's do, and close its windows. Their `destroy` modes still break the old
  block and spill it. Like `/clone`, and as before this change, they also write into a chunk that is loaded but not
  yet fully generated and report success; generation can then overwrite the block. Vanilla's `/setblock` passes its
  target to `getLoadedBlockPos`, and `/fill` passes both corners to that check before iterating the region.
- **Chest lids** (`AbstractLevel.ContainerLids.cs`). Golems count as openers beside players. A copper chest rechecks its
  openers from a scheduled block tick every 5 ticks. It takes its lid sound's pitch from the level's random and the seed
  from the level's sound seeds. An ordinary or trapped chest does the same when a golem opens it and while that recheck
  is scheduled. Otherwise it keeps a timer of its own and sounds drawn from `Globals.Random`.
- **Block ticks** (`BlockTickScheduler.cs`, `LevelBlockTicks.cs`). Moving the clock and running the due ticks can be
  called apart. Only the replay does that; the server still does both in one call, in the same order.

**Where to start:** `CopperGolemAi.cs` for the brain, `CopperTransportBehavior.cs` for the chests, and `CopperGolem.cs`
for weathering, clicks and saves. Add a scenario to `copper_golem_ticks.json` as
[scenario captures](../scenario-captures.md#copper-golem-brain-oracle) describes; the replay runs every scenario in the
file.

## Old saves

An older Obsidian golem saved its weathering in `weather_state` and `next_weather_age`, and its held stack in
`ObsidianEquipment`. All three are still read and written under the same names. It saved no tag for its chest target or
its search timer, so there is nothing else to carry over. Its `Brain` tag holds no memories, so once loaded it looks for
a chest without the wait of 60 to 99 ticks a new golem starts with.

An older golem didn't mark the stack it took as a sure drop, so turning into a statue would lose it. A save that has
`ObsidianEquipment` but neither `equipment` nor `drop_chances` is taken as an older one, and the stack in its hand
becomes a sure drop. `CopperGolemLegacySave` loads such a save, saves and loads it again, and checks that the stack
drops when the golem turns into a statue.

## Plugins

- **The goals are gone.** `minecraft:copper_sort`, `minecraft:random_stroll` and `minecraft:look_at_player` were removed
  from the copper golem. A plugin that looked one up, removed or replaced it through `IGoalSet` no longer finds it, and
  can't remove or replace the brain's own behaviours.
- **A plugin's own chest.** A golem uses only chests with the server's own chest block entity, and passes over one whose
  block entity is a plugin's type. If only the other half of a double chest has a plugin's container, the golem still
  walks to the server's half. It acts there as if the chest were empty, and moves nothing.
- **`OnRemoved` after a command.** `/setblock` and `/fill` don't call `OnRemoved` on a plugin's block entity they
  replace, except in their `destroy` modes. Neither does structure placement, when it's strict or when the new block
  brings block entity data.
- **A window without its container.** A lid moves only for a window that shows the container of the block entity at its
  position. The menu a block opens when it has no block entity, or a container a plugin opens with only a position set,
  no longer moves a lid there. An ender chest's window still does, as it shows the player's own inventory.
- **A plugin window that throws.** After a scrape, if the open window's `Revision` throws while Obsidian prepares the
  worn axe update, the player still gets the inventory slot packet. If `Revision` throws during the queued check,
  neither the inventory slot packet nor any open-window slot packet is sent, and the client can show the old axe until
  a later update refreshes the slot. The scrape, its sound and the axe's break event still happen. Ordinary item wear
  shares the queued check. If its initial `Revision` read throws, the wear has already been applied, and the exception
  skips both the slot update and any break event.
- **A missed close event.** A container that was just removed can still be closing its windows when the level updates
  chest lids, before the tick's block events. If any container's lid has to be updated then, the level closes the window
  first. The player gets the close packet, but plugins don't get `ContainerClosedEventArgs`.
