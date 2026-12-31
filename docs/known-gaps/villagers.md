# Villagers

**Status:** open. Row 17 of the [brain plan](../mob-ai-brains-plan.md) gives villagers a schedule, sensors and
claims on beds, job sites and meeting points. `VillagerPoiReplay` matches all 46 scenarios in
`villager_poi_ticks.json` with the comparisons defined for row 17. Seven scenarios compare only the recorded
REST projection after tick 21. See [POI storage](poi-storage.md) for the index and region files. Row 18 adds sleep,
nights without a home, the baby's bed jump, work and restocking, and matches all 36 scenarios in
`villager_rest_ticks.json`.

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
  steps can hold one without its spawn draws or its biome type. Vanilla finalizes the replacement before it adds
  it. Start in `Mob.ConvertToAsync`, with a setup callback that runs before the replacement is added.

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

The row 18 arena can't show these. Each reuses code that captured scenarios cover on another path.

- **The 48-block limit of a bed search.** `ReachableBeds` in `VillagerHomelessBehaviors.cs`, which
  `NearestBedSensor` and the walk to the closest home share, looks for beds up to 48 blocks away. The arena ends
  before that distance. Start with a baby 48 and 49 blocks from a bed.
- **Waking when the sleeper can't act on the level.** `Mob.WakeIfUnableToSleep` in `Mob.Sleeping.cs` wakes a sleeper
  that is dead or removed, as it does one whose bed is gone. Start with a sleeper killed without damage.
- **Doors remembered at sleep that aren't closed.** `InteractWithDoorBehavior.CloseRemembered` forgets every door as
  the villager lies down. It leaves open those that are gone, 3 blocks away or more, in another dimension, or held
  by another villager. It uses the rule the villager's walk uses. The capture has only a door that closes. Start
  with one of each kind in the memory.

- **What a sleeper is spared.** A sleeping mob doesn't suffocate (`Mob.TickSuffocationAsync` in `Mob.Hazards.cs`), and
  a sleeping villager is silent and takes no interaction (`Villager.cs`). Start with a bed whose head has a block
  above it, low enough to reach the sleeper's eyes.

## Work, sleep and restocking

- **An open trade menu during a restock.** `Villager.Restock` in `Villager.Restock.cs` fills the offers up while a
  customer may have the menu open. Vanilla then works out the customer's prices again and sends the offers. Obsidian
  has no prices per customer yet, and the client shows the old uses until its next click. Start with the trading
  player of row 19 and `MerchantContainer.SyncAsync` in `MerchantTrading.cs`.
- **The first offers above level one.** When a villager without offers is first asked for them, vanilla draws those of
  its current level alone. `Villager.EnsureTrades` in `Villager.cs` draws every level's up to it. Only a villager
  whose level was set without trading differs. Both captured first draws are at level one. Start with a level three
  villager working for the first time.
- **A sleeper that converts.** Vanilla's replacement mob keeps the bed position, so a villager infected or struck in
  its bed leaves a zombie villager or witch asleep in it. `Mob.ConvertToAsync` doesn't carry it over, and the bed
  stays occupied. Start by copying the position there and recording the replacement's first tick.
- **A player using a villager's bed.** Vanilla wakes the villager. Obsidian tells the player the bed is occupied. Start
  at the bed use in `PlayerBase.Sleeping.cs` with `Mob.StopSleeping`.
- **Crowded wake-ups.** The capture's sleepers wake with free floor around. `BedBlocks.StandUpPosition` picks the same
  spots for villagers as for players, whose choice has captures of its own, but with a villager's size and without the
  blocks only players avoid. Start with a bed walled in at a height between the two sizes.

## Not built in rows 17 and 18

Each group goes with the gameplay and capture of its row in the [brain plan](../mob-ai-brains-plan.md).

- **Row 19: trading and breeding.** Following the trading player, showing trades, trading with another villager, the
  make-love lifecycle with its search for a partner, tag between babies, and strolling or socializing at the bell.
  `VillagerAi.Core`, `Playing`, `Meeting`, `TradeWithVillager`, `ShowTrades`, `MakeLove` and `SeekPartner` in
  `VillagerAi.cs` register inactive controls. Start by recording the starts, stops and target memories with the
  corresponding interactions, inventories and breeding in place.
- **Row 19: farming and items.** Walking to a wanted item, the stroll to secondary job sites, harvesting, bone meal,
  and the farmer's bread, composting and taking of bone meal. `VillagerAi.Core` and `Working` in `VillagerAi.cs`
  register inactive controls, and `WorkAtJobSiteBehavior` in `VillagerWorkBehaviors.cs` works as a farmer with an
  empty inventory. The stroll draws a site before it checks the dimension and the distance. Start with a farmer that
  holds seeds beside farmland and a composter.
- **Row 20.** The bell reaction, the raid reset's quiet roll, hiding, celebration and the hero gift. `VillagerAi.Core`,
  `BeforeRaid`, `InRaid`, `Hiding` and `GiveGiftToHero` in `VillagerAi.cs` register inactive controls. Start by
  recording a heard bell, the reset when a raid is quiet and a villager with an eligible hero nearby.
- **Fleeing.** A villager's brain can enter PANIC, whose walks away from the threat are inactive controls in
  `VillagerAi.Panicking` in `VillagerAi.cs`. Start with the panic walk targets in row 20.
- **Interim customer facing.** `Villager.TickTradingUntilBuilt` in `Villager.cs` keeps the villager still and facing a
  nearby player who has its trade menu open. It carries over the pre-brain gameplay and takes no random draws. Start
  with this method when building the trading-player follow control in row 19.
- **Gossip decay and food level.** `Villager.TickGossipClock` in `Villager.cs` advances the saved decay timestamp
  without changing gossip. `ReadAdditionalSave` and `WriteAdditionalSave` carry `FoodLevel` through the save,
  and gameplay leaves it alone. Start with decay, eating and breeding captures in row 19.
