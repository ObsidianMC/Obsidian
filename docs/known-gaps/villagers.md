# Villagers

**Status:** open. Row 17 of the [brain plan](../mob-ai-brains-plan.md) gives villagers a schedule, sensors and
claims on beds, job sites and meeting points. `VillagerPoiReplay` matches all 46 scenarios in
`villager_poi_ticks.json` with the comparisons defined for row 17. Seven scenarios compare only the recorded
REST projection after tick 21. See [POI storage](poi-storage.md) for the index and region files.

## Brain refresh, claims and movement

- **Plugin controls after a brain refresh.** A profession or age change rebuilds the brain. `Villager.RefreshBrain`
  in `Villager.cs` copies plugin memory key registrations into the new memory store and builds the stock graph
  again. Plugin behaviours and sensors disappear. The row 17 replay exercises stock refreshes. Start with a plugin
  that registers a memory key, a behaviour and a sensor, then change the villager's profession and age.
- **A refresh requested by a plugin's stop callback.** `Villager.RefreshBrain` in `Villager.cs` coalesces requests
  made during a rebuild and runs a pending refresh after it. If a plugin's stop callback starts a refresh during
  `MobBrain.TickAsync` in `MobBrain.cs`, the tick continues through the old list of running behaviours. A later
  behaviour can get `Stop` during the rebuild and again when the old tick reaches it. Start with two running plugin
  behaviours and have the first one's stop callback refresh the brain.
- **Claims from an older Obsidian save.** `Villager.TakeOldClaims` in `Villager.Claims.cs` waits until the claim's
  chunk has been compared with its POIs. It then consumes the old `ObsidianHome` or `ObsidianJobSite` claim and
  remembers the position only if it takes a ticket on a matching POI. Pending claims stay in the save while they
  wait for their chunk. An unskilled villager can lose its profession on its first tick if the old job site's chunk
  is still pending. Start with `TakeOldClaims` and `VillagerPoiBehaviors.ResetProfession` in `VillagerPoiBehaviors.cs`,
  using a saved job site in a chunk that becomes ready after the first tick.
- **A claim replaced during lightning conversion.** `Villager.ThunderHitAsync` in `Villager.cs` saves the index
  and position of each claim, waits for conversion to a witch, then releases by position. If another villager takes
  a ticket on a replacement POI at that position during conversion, the release gives back that ticket. This takes
  a change during the conversion. Start with a test that replaces the POI and claims it while conversion is pending.
- **Amethyst step chime.** `Villager.PlayStepSound` in `Villager.Body.cs` plays the ordinary block step. Vanilla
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

## Not built in row 17

Each group goes with the gameplay and capture of its row in the [brain plan](../mob-ai-brains-plan.md).

- **Row 18.** Wake-up, the sleeping box in bed validation and the baby's bed jump. `VillagerAi.Core` and
  `VillagerAi.JumpOnBed` in `VillagerAi.cs` register inactive controls. `Villager.Dimension` in `Villager.Body.cs`
  uses the standing dimensions even in the sleeping pose, so `VillagerPoiBehaviors.Validate` in
  `VillagerPoiBehaviors.cs` can count a sleeper whose sleeping box would miss the bed block. Start with a sleeper
  leaving REST, bed validation at the edge of the sleeping box and a baby near a bed.
- **Row 19.** Following the trading player, trading with another villager, showing trades, the make-love
  lifecycle and walking to a wanted item. `VillagerAi.Core`, `TradeWithVillager`, `ShowTrades` and `MakeLove`
  in `VillagerAi.cs` register inactive controls. Start by recording the starts, stops and target memories with
  the corresponding interactions, inventories and breeding in place.
- **Row 20.** The bell reaction, the raid reset's quiet roll and the hero gift. `VillagerAi.Core`, `BeforeRaid`,
  `InRaid` and `GiveGiftToHero` in `VillagerAi.cs` register inactive controls. Start by recording a heard bell,
  the reset when a raid is quiet and a villager with an eligible hero nearby.
- **Sleeping and fleeing.** A villager can claim a bed and its brain can enter PANIC. Sleeping in the bed and
  fleeing in panic are inactive controls in `VillagerAi.Resting` and `VillagerAi.Panicking` in `VillagerAi.cs`.
  Start with the sleep transition in row 18 and the panic walk targets in row 20. Restocking and facing the
  trading player run through the interim method below.
- **Interim restocking and customer facing.** `Villager.TickTradingUntilBuilt` in `Villager.cs` keeps the
  villager still and facing a nearby player who has its trade menu open. Outside that interaction, it replenishes
  used offers during work hours within 10 blocks of the claimed job site, up to twice a day with at least 2,000
  ticks between restocks. The method carries over the pre-brain gameplay and takes no random draws. Start with
  this method when replacing its restocking in row 18 and its customer facing with the trading-player follow
  control in row 19.
- **Gossip decay and food level.** `Villager.TickGossipClock` in `Villager.cs` advances the saved decay timestamp
  without changing gossip. `ReadAdditionalSave` and `WriteAdditionalSave` carry `FoodLevel` through the save,
  and gameplay leaves it alone. Start with decay, eating and breeding captures in row 19.
