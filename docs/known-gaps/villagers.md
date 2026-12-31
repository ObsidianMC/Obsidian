# Villagers

**Status:** open. Row 17 of the [brain plan](../mob-ai-brains-plan.md) gives villagers a schedule, sensors and
claims on beds, job sites and meeting points. `VillagerPoiReplay` matches all 46 scenarios in
`villager_poi_ticks.json` with the comparisons defined for row 17. Seven scenarios compare only the recorded
REST projection after tick 21. See [POI storage](poi-storage.md) for the index and region files. Row 18 adds sleep,
nights without a home, the baby's bed jump, work and restocking, and matches all 36 scenarios in
`villager_rest_ticks.json`. Row 19a adds the inventory, wanted items, harvesting and planting, bone meal, the farmer's
work at its composter and the stroll to secondary job sites, and matches all 50 scenarios in
`villager_farm_ticks.json`. Row 19b adds trades with players and their prices, showing trades, sharing food and crops
with other villagers, gossip and how it fades, what villagers remember of players, and the meeting at the bell. It
matches all 68 scenarios in `villager_trade_ticks.json`.

## Brain refresh, claims and movement

- **Plugin controls after a brain refresh.** A profession or age change rebuilds the brain. `Villager.RefreshBrain`
  in `Villager.cs` copies plugin memory key registrations into the new memory store and builds the stock graph
  again. Plugin behaviours and sensors disappear. The row 17 replay exercises stock refreshes. Start with a plugin
  that registers a memory key, a behaviour and a sensor, then change the villager's profession and age.
- **A refresh requested by a plugin's stop callback.** `Villager.RefreshBrain` in `Villager.cs` coalesces requests
  made during a rebuild and runs a pending refresh after it. If a plugin's stop callback starts a refresh during
  `MobBrain.TickAsync` in `MobBrain.cs`, the tick continues through the old list of running behaviours. A plugin's
  behaviour the rebuild stopped gets no further call (`PluginBehavior.TickOrStop` in `PluginBrainParts.cs`). A
  stock behaviour later in the list is still ticked by the old brain, as vanilla's brain ticks every behaviour it
  collected. Start with a running plugin behaviour ahead of a stock one and have its stop callback refresh the
  brain.
- **A claim replaced during lightning conversion.** `Villager.ThunderHitAsync` in `Villager.cs` saves the index
  and position of each claim, waits for conversion to a witch, then releases by position. If another villager takes
  a ticket on a replacement POI at that position during conversion, the release gives back that ticket. This takes
  a change during the conversion. Start with a test that replaces the POI and claims it while conversion is pending.
- **Amethyst step chime.** `Villager.OnStep` in `Villager.Body.cs` plays the ordinary block step. Vanilla
  can also play the crystal chime and take its random draws when the step qualifies and the chime cooldown has
  elapsed. The replay leaves that branch out. Start with a recorded step on amethyst after the cooldown.
- **The surface a step sounds of.** `Villager.OnStep` in `Villager.Body.cs` plays the step of the block that holds the
  villager up. Vanilla plays the block 0.2 below the feet in that block's column, which under a carpet or a single
  layer of snow is the block below it. Only a player's step lets the block above replace that sound or join it. The
  sound differs on such thin blocks. "Thin surfaces" below has the event's side of it. Start by passing the surface
  to `OnStep` from `AbstractLevel.EmitMovementGameEvent` in `AbstractLevel.GameEvents.cs`, with a recorded step on
  a carpet.
- **Unused villager goals.** `VillagerAvoidThreatGoal` and `VillagerShelterGoal` in `Villager.cs` have no callers.
  The old classes stay until the 26.3 port ships. Start with those two class definitions when removing them.

## Loading and conversion

- **The order of a loaded baby's brains.** For a baby saved with its brain, vanilla builds the brain for an adult
  in its constructor, again from the saved memories, again when the saved age makes it a baby, and a last time when
  its data is read. `Villager.ReadAdditionalSave` in `Villager.cs` runs after the age is read, so the build from
  the saved memories comes third. Each build draws the same nine sensor delays in the same order, so no draw
  differs. A save without a brain has no such build in either. Start at `Mob.Persistence.cs`, where the saved
  memories are read, if a later row makes the order visible.
- **The biome of a villager at a chunk's edge.** `VillagerBiomes.TypeAt` in `VillagerBiomes.cs` takes the type from
  the biome `AbstractLevel.BiomeAt` gives, which applies vanilla's biome zoom. The zoom can pick a cell of a
  neighbouring chunk. When that chunk isn't loaded, `BiomeAt` answers with the biome of the villager's own chunk,
  where vanilla asks the biome source. Start by giving `BiomeAt` the generator's biome for a cell of a chunk that
  isn't loaded.
- **A finalized zombie villager without villager data.** Vanilla sets such a zombie villager's data up again on
  load and draws a profession. `ZombieVillager.ReadAdditionalSave` in `ZombieVillager.cs` keeps the default
  profession and draws nothing, and a cure carries it to the villager. Only an edited save has the flag without
  the data. Start with that reader and vanilla's `ZombieVillager.readAdditionalSaveData`.
- **The witch lightning makes.** `Villager.ThunderHitAsync` in `Villager.cs` gives the witch the draws every mob
  takes when it spawns. Vanilla's raider finalization also lets it join a raid and takes a patrol roll, one float
  before the others, so the witch's follow range and handedness come from draws one float early. Start with a
  finalizer for raiders in row 20, used by this conversion too.
- **A refresh asked for from another thread.** `Villager.RefreshBrain` in `Villager.cs` changes its two flags
  without a lock. A request from another thread that arrives just as a refresh ends can be lost, which leaves the
  brain of the old age or profession until the next refresh. This takes a plugin changing the villager off the
  level's thread. Start by changing both flags under one short lock, with the stops outside it.
- **A converted mob before its finalization.** The witch of a strike and the villager of a cure are in the level
  before `Villager.ThunderHitAsync` and `ZombieVillager.TickMobAsync` finalize them. A save snapshot between the two
  steps can hold one without its spawn draws or its biome type, and with the old mob's pickup flag
  (`Mob.CanPickUpLoot`). Vanilla finalizes the replacement before it adds it. Start in
  `Mob.ConvertToAsync`, with a setup callback that runs before the replacement is added.

## Behaviour outside the capture

- **A stroll towards a nearer village section.** `VillagerPoiBehaviors.StrollNearVillage` in
  `VillagerPoiBehaviors.cs` looks for a section closer to a village and can pick a walk target towards it. The
  replay leaves out that choice. Start with a villager outside a village and a closer section within search range.
- **The tick's village distance update.** `AbstractLevel.TickLevelAsync` in `AbstractLevel.cs` calls
  `Pois.SettleDistances` after random block ticks. Queries settle pending changes too, so the recorded distance
  reads leave the tick hook untested. Start by capturing when a change reaches the distance graph during a tick.
- **Walking towards a far claim.** `VillagerPoiBehaviors.WalkTo` in `VillagerPoiBehaviors.cs` can call
  `StepTowards` for an intermediate walk target. The replay leaves that branch out. Start with a claim beyond
  the direct walk range and record the chosen target and random draws.
- **Releasing claims on lightning.** `Villager.ThunderHitAsync` in `Villager.cs` releases the saved claims after
  a successful witch conversion. The row 17 capture leaves out that release. Start with a claimed POI and record
  its free ticket count before and after a strike that converts the villager.
- **Brain rebuild after a cure.** `ZombieVillager.TickMobAsync` in `ZombieVillager.cs` restores the cured villager's
  profession and age, finalizes the new villager, then calls `RefreshBrain`. The replay leaves out the cure. Start
  with a zombie villager whose profession and age differ from those of a newly created adult without a profession.
- **Biome type, cure finalization, both lightning outcomes and nested refreshes.** The vanilla captures leave out
  biome type selection for villagers and zombie villagers, the cured villager's finalization, lightning's finalized
  witch and ordinary strike, and a refresh requested during another refresh. Start with `VillagerBiomes.TypeAt` in
  `VillagerBiomes.cs`, `ZombieVillager.TickMobAsync` in `ZombieVillager.cs`, and `Villager.ThunderHitAsync` and
  `RefreshBrain` in `Villager.cs`. Record a spawn in a biome with its own type, a cure, and strikes with and without
  a replacement witch. Exercise the nested refresh with a plugin stop callback.

## Built from vanilla's rules without a capture

The arenas of rows 18 to 19b can't show these. Each reuses code that captured scenarios cover on another path.

- **The 48-block limit of a bed search.** `ReachableBeds` in `VillagerHomelessBehaviors.cs`, which
  `NearestBedSensor` and the walk to the closest home share, looks for beds up to 48 blocks away. The arena ends
  before that distance. Start with a baby 48 and 49 blocks from a bed.
- **Waking when the sleeper can't act on the level.** `Mob.WakeIfUnableToSleep` in `Mob.Sleeping.cs` wakes a sleeper
  that is dead, as it does one whose bed is gone. One that is removed gets no such tick: `Mob.GiveUpBed` frees its bed
  as it goes, and it doesn't stand up. Vanilla wakes a sleeper removed during its own tick, and leaves the bed of one
  removed between ticks occupied. Start with a sleeper killed without damage, and one discarded by a command. A sleeper
  sent to another level leaves its bed there marked occupied, as in vanilla. In the new level
  `Mob.WakeIfUnableToSleep` wakes it on its first tick unless a bed it can lie in stands at the same coordinates
  there; a villager far from those coordinates wakes anyway once its running `SleepInBedBehavior` ticks. Waking
  beside such a bed marks it free, whoever lies in it, and breaks a straw bed whose rule says so, which vanilla's
  waking does too. Start with freeing the bed after the travel is admitted, outside the transfer locks.
- **A bed used by a player, first offers and conversions.** A player's use of an ordinary occupied bed wakes the
  villager in it (`AbstractLevel.UseBedAsync` in `AbstractLevel.Beds.cs`). A bed its dimension destroys on use is
  destroyed first. The player can sleep there on a later use if the bed is still there and usable: a straw bed can
  break as its sleeper leaves. With more than one sleeping villager meeting the head's block, Obsidian wakes the one
  with the lowest entity id, vanilla the first in its entity-section order. A villager's first offers are those of its
  current level alone (`Villager.EnsureTrades` in `Villager.cs`). A sleeper's replacement lies in the same bed
  (`Mob.ConvertToAsync` in `Mob.AI.cs`), as when lightning strikes; a zombie's hit wakes the villager first. Start
  with one case of each, the offers at level three.
- **Doors remembered at sleep that aren't closed.** `InteractWithDoorBehavior.CloseRemembered` forgets every door as
  the villager lies down. It leaves open those that are gone, 3 blocks away or more, in another dimension, or held
  by another villager. It uses the rule the villager's walk uses. The capture has only a door that closes. Start
  with one of each kind in the memory.

- **What a sleeper is spared.** A sleeping mob doesn't suffocate (`Mob.TickSuffocationAsync` in `Mob.Hazards.cs`), and
  a sleeping villager makes no ambient sound (`Villager.cs`). Start with a bed whose head has a block above it, low
  enough to reach the sleeper's eyes.

- **A composter a farmer fills up.** A farmer's seed that brings a composter to level 7 readies it 20 ticks later,
  through the same block write and scheduled tick as a player's (`AbstractLevel.PutInComposterAs` in
  `AbstractLevel.Composters.cs` and `ComposterBlockBehavior`). Start with a farmer holding many spare seeds at a
  composter of level 6, and record 21 more ticks.
- **The sound of a composter getting ready.** `ComposterBlockBehavior.Tick` in `ComposterBlockBehavior.cs` plays it
  without a seed, so `Composters.PlaySound` takes one from `Random.Shared`. Vanilla takes it from the level's sound
  random, which later sounds follow. Start by passing `AbstractLevel.NextSoundSeed`, with the capture above.
- **Offers first made at work.** A villager whose trades were never made makes them at work when a restock is
  allowed: none yet that day, or one and more than 2,400 ticks since it (`Villager.ShouldRestock` in
  `Villager.Restock.cs`). Vanilla makes them when the offers are first read. A list that was set or loaded empty
  stays empty. The farm capture sets its workers up with an empty list of offers, except the one with surplus seeds,
  which has a used offer. Start with a new villager at its job site, and record the draws of its first offers.
- **The rest after a harvest.** `HarvestFarmlandBehavior.Finish` in `VillagerFarmBehaviors.cs` keeps the next run
  waiting for 40 ticks. The replay matches without that wait too, as no captured farmer finds work again so soon.
  Start with a farmer whose run ends beside a ripe crop.
- **Clicks a villager refuses.** A villager without offers shakes its head for the main hand alone, and one clicked with
  its own spawn egg leaves the click to the egg (`Villager.InteractAsync` in `Villager.Trading.cs`). The capture has
  the asleep and the baby refusals. Start with a nitwit, and with a baby from the egg.
- **Offers that change during a trade.** A villager restocks at work while a customer has its menu open, works their
  prices out again and sends the offers (`WorkAtJobSiteBehavior` in `VillagerWorkBehaviors.cs`,
  `Villager.RestockForCustomer` in `Villager.Restock.cs` and `MerchantContainer.ChangeOffersAsync` in
  `MerchantTrading.cs`). The offers of a new level get the customer's prices too (`Villager.CompleteTrade`). A villager
  left without offers closes the menu (`Villager.TickTradeMenuAsync` in `Villager.Trading.cs`). Vanilla sends the
  offers after each step of a restock, Obsidian once at its end. Start with a used offer and a customer at a
  villager's job site, then break the job site.
- **How far a customer may go.** The menu closes once the villager is the player's reach and 4 blocks away
  (`Villager.IsStillTradingIn` in `Villager.Trading.cs`). A show ends past a squared distance of 17
  (`ShowTradesBehavior`). The captured customers go much farther at once. Start with one on each side of both limits.
- **A customer followed in water or after a hit.** `FollowCustomerBehavior` stops while the villager is in water and in
  the tick it was hurt. Vanilla asks for a mark on its velocity, which some hits leave out, such as drowning. Start with
  a hit and with water during a trade.
- **A shown item that can be worn.** Showing it is an `equip` game event, and any other change of the hand is `unequip`
  (`Villager.ShowInHand` in `Villager.Inventory.cs`). The capture shows none that can be worn. Start with an offer
  that gives a shield or a helmet.
- **Gossip after a cure.** `ZombieVillager.TickMobAsync` in `ZombieVillager.cs` has the villager read the gossip the
  zombie villager was saved with, then remember the player who cured it if they're in the level. The capture raises that
  event without a conversion, and `MerchantSaves` checks the save alone. Start with a captured cure.
- **When villagers may gossip.** `Villager.HearGossipOf` in `Villager.Gossip.cs` asks for 1,200 ticks since the last
  talk of each of the two, and lets a clock set back pass. Both stamps are equal in every captured talk. Start with a
  villager that talked to a third one 600 ticks ago.
- **Which gossip is told.** `VillagerGossips.HearFrom` in `VillagerGossips.cs` picks among the entries in the order they
  were learned. Vanilla's order goes by the player's UUID, and between the types about one player it can differ from one
  run to the next. The captured gossip gives the same result in either order. Start with entries about two players,
  learned in the opposite order of their UUIDs.
- **When food is shared.** A villager gives food away from 24 points on, and one that's no farmer only to a partner with
  fewer than 12 (`Villager.HasExcessFood` and `WantsMoreFood` in `Villager.Inventory.cs`). With the captured stacks the
  sizes of the stacks alone would decide the same about the 24. Start with bread and carrots in stacks just over 24.
- **Prices that change during a trade.** A hit by the customer, a killing by them in sight, and gossip heard while they
  trade work their prices out again and send the offers (`Villager.RefreshCustomerPricesAsync` in `Villager.Trading.cs`).
  The capture has a trade and a cure. Start with a customer who hits the villager.
- **Answers to other payments.** A villager says `no` to a payment that isn't enough, and answers one the trade list
  filled in or that was moved in with shift (`MerchantContainer.AnswerPayment` in `MerchantTrading.cs`). The capture
  has only a right payment, put in by hand. Start with one of each.
- **What counts as a turn at the bell.** `SocializeAtBell` in `VillagerMeetBehaviors.cs` takes the turn when the
  villagers it sees are all too far away, and leaves it to the stroll when the bell is. The captured rows match either
  way. Start with a stroll that is due on the row of such a roll.
- **An item wanted only as food.** `Villager.IsWanted` in `Villager.Inventory.cs` takes any item with vanilla's
  `villager_food` component, also one that is in no tag and that no profession asks for. Every captured food is in
  the tag too. Start with an item given that component by a command.

## Work, sleep and restocking

- **Where a trade can start.** `MerchantTrading.OpenAsync` in `MerchantTrading.cs` opens no menu for a player more than
  4 blocks from the merchant. Vanilla has only the reach of every use of an entity, the player's own and 3 blocks. A
  villager clicked from between the two sets its prices and does nothing more. Start by leaving the distance to
  `PlayerBase.InteractAsync`.
- **What a wandering trader's trade leaves out.** `MerchantContainer` in `MerchantTrading.cs` sends its offers after
  every click, splits the experience into several orbs and plays no answer to a payment. Vanilla does as for a villager:
  no offers after a click, one orb, and an answer. Start by dropping the checks for a villager there.
- **The item on the cursor as a menu closes.** Vanilla puts it back into the inventory, or drops it, for every menu.
  Obsidian does so for a villager's menu (`MerchantContainer.ReturnCarried`) and for crafting and enchanting tables. A
  wandering trader's menu, the other workstations and chests leave it on the cursor. Start in
  `MainEventHandler.OnContainerClosed` in `MainEventHandler.cs`.
- **A click and a tick at once.** A customer's click makes the villager draw from its random and restarts its ambient
  sound clock on the customer's thread (`Villager.AnswerPayment` and `CompleteTrade`), while the level's thread may use
  both. A sound can come at another time than in vanilla. Start by running a merchant's clicks on the level's thread.
- **An orb inside a block.** `AbstractLevel.SpawnWholeExperienceOrb` in `AbstractLevel.cs` leaves a trade's orb where it
  starts. Vanilla moves one that starts inside a block to free space nearby. Start with a villager under a low ceiling.
- **The death event of other mobs.** A hit that kills emits `entity_die` before the death sound, in
  `Living.ShowDamageAsync` in `Living.cs`. Vanilla emits it after. Only villagers do so here (`DiesAfterVoice`). Start by giving every mob that
  order, and run the replays of the others.
- **A wandering trader's menu that stays open.** The player's tick closes a villager's menu that is no longer valid
  (`MerchantContainer.IsStillValid` in `MerchantTrading.cs`). A wandering trader's closes only on the next click out of
  range, or as the trader goes. Start by keeping the trading player on the trader as `Villager.TradeMenu` does.
- **Teleports, edits and statistics of a trade.** Vanilla ends the trade of a villager that is teleported, also within
  the level, works its prices out again when a command edits its data, and counts the player's `talked_to_villager` and
  `traded_with_villager`. Obsidian ends it only once the villager is out of reach or in another level, and does neither
  of the others. Start in `Villager.Trading.cs`.
- **A bed used while its sleeper converts.** A player's use of a bed (`AbstractLevel.UseBedAsync` in
  `AbstractLevel.Beds.cs`) and a sleeper's conversion (`Mob.ConvertToAsync` in `Mob.AI.cs`) aren't ordered with each
  other. A click during a lightning conversion can free the bed the replacement lies in, or wake nobody. Start by
  running the lookup of the occupied bed's sleeper and its wake on the level's entity-action path
  (`AbstractLevel.EnqueueEntityAction` in `AbstractLevel.cs`).
- **Indoor steps past entities and the world border.** `InsideBrownianWalkBehavior` in `VillagerHomelessBehaviors.cs`
  asks only whether blocks leave room for the villager's body where it is. Vanilla also takes no step while the body
  overlaps an entity it collides with, such as a shulker, or the world border. Start with `HasRoom` there and a
  homeless villager under a roof that overlaps a shulker.
- **POI debug updates.** Vanilla sends its POI debug stream an update when a homeless villager picks a bed to walk to,
  and when one gives back the ticket of a bed someone else lies in. `VillagerHomelessBehaviors` and
  `VillagerPoiBehaviors.Validate` send none, as Obsidian has no such stream. Start with a debug notification in the POI
  index that both call.
- **Who hears a farmer at the composter.** `AbstractLevel.ShowComposterFilled` in `AbstractLevel.Composters.cs` sends
  level event 1500 to the players who have the chunk. Vanilla sends it to those within 64 blocks. A player farther off with
  a long view distance gets it too. Start at `AbstractLevel.BroadcastLevelEvent` in `AbstractLevel.cs`, which other
  level events share.
- **A bed taken while a mob lies down.** `Mob.StartSleeping` in `Mob.Sleeping.cs` moves the mob before `Mob.OccupyBed`
  claims the bed. If another thread removes the bed or a player takes it in between, the claim fails, and the mob
  tries to go back to where it was, having got off what it rode. The way back isn't guarded either. It fails where
  the place it left is no longer loaded. Where it succeeds, it overwrites a teleport from another thread that landed
  since the claim, and after one to another level it can leave the mob's position and the region that holds it
  apart. Start by checking the bed, moving the mob and marking the bed under the one lock `Mob.OccupyBed` takes, with
  the mob held against travel.
- **A cured villager's trades.** `ZombieVillager.TickMobAsync` in `ZombieVillager.cs` hands the cured villager the
  zombie villager's saved tags, its `Offers` among them, without reading them. The villager has those trades once it
  is saved and loaded, unless it changed profession first. Asked for its trades before that, it draws new ones, and
  the saved ones are lost. Vanilla gives the villager the zombie villager's offers at the cure. Start with
  `Villager.RestoreVillagerOffers` in `Villager.cs`, which nothing calls.
- **Sleepers of species with their own body.** Camels and camel husks keep their own size asleep (`Camel.Dimension` in
  `Camel.cs`). Any other mob loaded asleep has vanilla's sleeping size. Shared sight and the default breathing check
  use the sleeping eye height, through `Mob.EyePosition` in `Mob.AI.cs`; fish check their body instead. Code that
  reads `Mob.EyeHeight` directly, such as the swim behaviour's depth threshold in `AnimalBehaviors.cs`, can still use
  the species' own eye height. A sulfur cube runs no AI, so `Mob.TickAsync` returns before it could wake one that lost
  its bed. Start with `Camel.Dimension`, `Mob.EyeHeight` and that return.
- **A sleeper loaded off the middle of its bed.** `Mob.SettleInBed` in `Mob.Sleeping.cs` moves a loaded sleeper to the
  middle of its bed on its first tick, before the tick takes the position its movement is measured from. A client
  shown the mob where it was saved isn't sent that shift until the mob moves again. `Mob.StartSleeping` takes the
  position first. Start by doing the same in `SettleInBed`.
- **Crowded wake-ups.** The capture's sleepers wake with free floor around. `BedBlocks.StandUpPosition` picks the same
  spots for villagers as for players, whose choice has captures of its own, but with a villager's size and without the
  blocks only players avoid. Like a player, a villager can stand up across the world border
  ([sleeping and spawn points](sleeping-and-spawn-points.md)). Start with a bed walled in at a height between the two
  sizes.

- **A landing at an edge.** A step looks for the block an entity just walked off when nothing is under where it ends
  (`EntityContactPass.SupportUnder` in `EntityContacts.cs`). Vanilla does too, but not once its last look on the
  ground found nothing; `SupportUnder` has no such memory and looks again each time. A landing looks only under
  where it ends (`AbstractLevel.EmitGameEvent` in `AbstractLevel.GameEvents.cs`), so one that also slides off its
  block names what is 0.2 below the feet there. Vanilla names the block the move found. Start by keeping that
  block's position in `BlockLanding`.
- **Thin surfaces.** On something thinner than 0.2 blocks, such as a carpet, the block that holds an entity up isn't the
  one 0.2 below its feet. Vanilla's step event names the first, as Obsidian's does (`EntityContactPass.SteppedBlock`
  in `EntityContacts.cs`), and its step sound is the second's, where a villager's is the first's too
  (`Villager.OnStep` in `Villager.Body.cs`). Over a carpet with air below it, vanilla's villager makes no step sound
  at all, and Obsidian's plays the carpet's. No capture has a step on a thin block. A landing names what holds the
  entity up, but where it finds nothing it reads the block below again after the landing's hook, where vanilla keeps
  the one it read before. Sculk sensors look at the block at the entity's position and the one below it
  (`AbstractLevel.ValidVibration` in `AbstractLevel.GameEvents.cs`), not at the event's block as vanilla does, so they
  and a warden can disagree about an entity standing off the middle of wool. Start with captured steps and landings on
  a carpet over stone and at the edge of wool, with a sensor and a warden near.
- **A seed that can't be composted.** `VillagerComposting.PutSeedsIn` in `VillagerComposting.cs` stops the batch when
  `AbstractLevel.PutInComposterAs` in `AbstractLevel.Composters.cs` refuses a seed. A stack of wheat or beetroot seeds
  whose compostable component a command removed is refused as a full composter's is. Vanilla counts the tries, keeps
  that stack and goes on with the lower slots. Start with such a stack above a slot of ordinary seeds.
- **Items picked up in the tick of a landing.** `Villager.PickUpItemsAsync` in `Villager.Inventory.cs` runs from
  `AfterTravelAsync`, before the move's step event and before the contact pass that lands the villager. Vanilla has
  done both by then. A villager that falls to its death beside an item takes it first, and one that tramples a crop
  can't take the drops in the same tick. Start with a capture of each.
- **A stack above its limit.** A ground stack above its item's stack size can come from a plugin or a loaded save.
  `Villager.PickUpItemsAsync` takes as many as `VillagerInventory.RoomFor` counts, a full stack for each empty slot.
  With one empty slot the excess stays on the ground. With more, `VillagerInventory.Add` puts all it took into one
  empty slot whole. Vanilla moves the whole stack into the first empty slot and cuts it to the stack size, so the
  rest is gone. Start with whether a villager should lose the rest too.
- **An item scaled up.** `Villager.PickUpItemsAsync` finds items by their position within its search radius. An item
  a plugin scaled up can overlap the pickup box from farther off and be missed. Start with a search by box.
- **Who sees a villager pick something up.** `Villager.PickUpItemsAsync` sends the take animation to the players in
  range of the villager. Vanilla sends it to those who track the item, so near the edge of tracking a player can miss
  it, or get it for an item it never saw. Start with a broadcast to an item's trackers.
- **The pickup advancement.** Vanilla fires `thrown_item_picked_up_by_entity` when a villager takes an item a player
  threw. `Villager.PickUpItemsAsync` fires nothing, as with [allays](allays.md). Start with one trigger for both.
- **Drops after the replaced block's reactions.** `AbstractLevel.DestroyCapturedBlockAsync` in
  `AbstractLevel.BlockDestruction.cs` rolls the loot, replaces the block and only then drops the items, for every break
  that goes through it. Vanilla drops them before it replaces the block. A neighbour's reaction that draws from the
  level's random at once takes the draws that place the drops. Start with a captured break beside such a neighbour.
- **Blocks a piston breaks.** `AbstractLevel.DestroyBlockNowAsync` in `AbstractLevel.BlockNotifications.cs` sends the
  break effect: level event 2001, a straw bed's 2014, and none for fire, which still gets the `block_destroy` game
  event. For redstone wire and rails it sends neither the effect nor the event.
  Vanilla's server leaves the effect to the client, which moves the piston too, and emits the event for every block.
  Start by giving the effect and the event a switch each, with a captured piston breaking a torch and a wire.
- **A two-block crop on trampled farmland.** `FarmlandBlockBehavior.TrampleAsync` in `FarmlandBlockBehavior.cs` breaks
  the block on the farmland before the farmland's event and the landing. The upper half of a grown pitcher crop breaks
  because the lower one did, which is queued and comes after both. Vanilla breaks both halves first. Start with a
  captured landing under a grown pitcher crop, and collect the breaks each break causes.
- **A break refused after its effect was sent.** `AbstractLevel.DestroyCapturedBlockAsync` sends the break effect, then
  rolls the loot, then replaces the block if it's still the same. If a plugin's loot code changes the block, or another
  thread does while it waits, players see a break that doesn't happen. Start with a loot function that replaces the
  block.

## Not built in rows 17 to 19b

Each group goes with the gameplay and capture of its row in the [brain plan](../mob-ai-brains-plan.md).


- **Row 19c: breeding and food.** The search for a partner, the make-love lifecycle, eating and the food level, and tag
  between babies. `VillagerAi.SeekPartner`, `MakeLove` and `Playing` in `VillagerAi.cs` register inactive controls.
  Start by recording their starts, stops and target memories with fed adults and free beds, and with several babies.
- **Row 20.** The bell reaction, the raid reset's quiet roll, hiding, celebration, the hero gift and the iron golem
  that gossiping villagers summon, for which `Villager.HearGossipOf` doesn't ask. `VillagerAi.Core`, `BeforeRaid`,
  `InRaid`, `Hiding` and `GiveGiftToHero` in `VillagerAi.cs` register inactive controls. Start by recording a heard
  bell, the reset when a raid is quiet and a villager with an eligible hero nearby.
- **Fleeing.** A villager's brain can enter PANIC, whose walks away from the threat are inactive controls in
  `VillagerAi.Panicking` in `VillagerAi.cs`. Start with the panic walk targets in row 20.
- **Food level.** `ReadAdditionalSave` and `WriteAdditionalSave` in `Villager.cs` carry `FoodLevel` through the save,
  and gameplay leaves it alone. Start with eating and breeding captures in row 19c.
