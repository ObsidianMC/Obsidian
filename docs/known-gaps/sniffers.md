# Sniffers

**Status:** open. Sniffers run the CORE, IDLE, SNIFF and DIG activities in `SnifferAi`. They search for soil, dig up
seeds, rise and remember explored sites, follow food and breed an egg item. `SnifferBrainReplay` replays the 19
scenarios in `sniffer_ticks.json`. See the [brain plan](../mob-ai-brains-plan.md).

## Sniffer behavior

- **Paths through water.** `Sniffer.Sniffer` sets the water path cost to −1. Vanilla's `Sniffer.onPathfindingStart`
  uses zero while the sniffer is burning or in water, and `onPathfindingDone` restores −1. Ground path searches,
  including `Sniffer.CanDigAt`'s accuracy-1 probe, need that cost for the duration of the search.
- **Jumping from rest.** `EntityMovement.Move` applies the ground jump without a sniffer-specific kick. Vanilla's
  `Sniffer.jumpFromGround` also adds a forward impulse of 0.1 when the move control's speed is positive and the
  squared horizontal motion after the jump is below 0.01. The captures have no jump from rest over an obstacle.
- **The block remembered after rising.** `Sniffer.SupportCell` calls `EntityContactPass.MovementCellAt`, which
  finds support again and uses the feet's Y except on a wall or fence gate. Vanilla's `Sniffer.onDiggingComplete`
  uses `Entity.getOnPos`, which keeps the recorded support cell, including a fence or support found under an earlier
  footprint. A rise at an edge can save a different site.
- **The block under its head.** `Sniffer.HeadCell` multiplies `Entity.GetLookDirection` by 2.25. Vanilla's
  `Sniffer.getHeadBlock` uses `Entity.getForward`, which works the same direction out in floats in another order. A
  head right on the line between two blocks can land in the other one.
- **Rising at the world border.** `Sniffer.ChangeState` asks `FreePositions.FitAfterGrowing` for room, which counts
  block shapes outside the border. Vanilla's `Entity.fudgePositionAfterSizeChange` leaves those out, so beside a
  tight border a floor that straddles the edge can keep Obsidian's sniffer from settling where vanilla's does.
- **A dig requested twice.** `Sniffer.TransitionTo` returns when already digging. Vanilla's `Sniffer.transitionTo`
  runs `onDiggingStart` again, which sets the drop tick 120 ticks ahead and sends event 63 again. The captured dig
  starts enter from another state.
- **An orb in a block.** `Sniffer.DropBreedingExperience` tries to spawn the orb at the parent's position.
  Vanilla's `ExperienceOrb` constructor looks for room to move its box out of blocks before it is added. The
  breeding capture has room for the orb.
- **Gift table overrides.** `Sniffer.RollDigging` gives the loot table the sniffer, its position and the level's
  biome and block checks there. An override without a named sequence gets a newly seeded random source from
  `LootTable.CreateRandom`. Vanilla's `LootContext.Builder.create` uses the level's random source for an unnamed
  table. See also
  [Loot random sequences](loot-random-sequences.md) for the lifetime of named streams.
- **Death.** `Sniffer.OnDeathAsync` resets the state after `Mob.DieAsync` handles player kill credit and sculk
  catalysts. The base death hook is empty, so a data pack's override of the sniffer death table has no effect.
  Vanilla's `Sniffer.die` resets the state before `LivingEntity.die` emits `entity_die` and processes death loot.
  The stock entity death table is empty.
- **Rope and seat attachments.** `Mob.TickLeash` uses a generic pull and `Entity.PassengerAttachmentPoint` seats
  a rider at the top of the sniffer's current box. Vanilla's `Sniffer` and `Leashable` use four attachment points
  with a compatible holder, and `EntityTypes.SNIFFER` sets the adult passenger attachment to 2.09375 blocks up.
  The riding capture puts the sniffer on a pig.

## Shared animal, lead and sound gaps

- **Water first in a fire.** `SnifferPanicBehavior.Start` clears sniff work before shared panic starts.
  `AnimalPanicBehavior.Tick` always samples land when it needs a destination. Vanilla's `AnimalPanic` first
  looks for water when burning, unless the starting cell has collision. It searches in Manhattan order within
  five blocks across and one up or down, checking a 2-by-2 patch for the adult sniffer. Finding water skips the
  land draws.
- **Feeding order and breeding credit.** `Animal.FeedInReachAsync` changes age or love and plays the first eat sound
  before consuming the food. Vanilla's `Animal.mobInteract` consumes first. `Animal.FinishBreeding` sets the parents'
  age and love and emits hearts and optional XP. The shared path keeps the feeder's UUID in memory and has no
  `LoveCause` field in `Mob.WriteSpeciesSave` and `ReadSpeciesSave`, `animals_bred` award or `bred_animals` trigger.
  Vanilla's `Animal.finalizeSpawnChildFromBreeding` credits the first resolved feeder, checking the initiator before
  the partner, before updating either parent.
  `Sniffer.spawnChildFromBreeding` passes no offspring to the criterion because the sniffer lays an egg item.
- **Creation draws.** `Entity` assigns a GUID separately from the mob stream. `Mob.InitializeAi` sets up the
  sniffer's sensors without first drawing a native UUID and initial yaw from that stream. `ItemEntity.CreateDropAt`
  and `Sniffer.DropBreedingExperience` likewise ask for their launch stream after the UUID. The orb's default
  initialization in `ExperienceOrb` also takes three shared floats for motion that is then replaced. Vanilla's
  `Entity` draws the UUID first, followed by yaw in `LivingEntity` before the brain draws sensor delays. Vanilla's
  `ItemEntity` and `ExperienceOrb` use their own UUID stream for bob or yaw and launch motion. The replay supplies
  the missing seeded prefix itself.
- **Grouped spawns and pig coats.** `MobSpawner.SpawnGroup` initializes the pig's or sniffer's AI and spawn
  attributes before the later-member baby roll and final collision check. It uses a strict chance check on the
  spawner stream. Vanilla's `NaturalSpawner` checks placement before `AgeableMob.finalizeSpawn`, which uses group
  data and a level draw with an inclusive boundary before range and handedness. `Pig.FinalizeSpawn` also draws
  with a bound of one even without a loaded biome and gives the cold coat priority when both tags match.
  Vanilla's `Pig.finalizeSpawn` and `VariantUtils` sample the eligible coats at the highest priority. Overlapping
  warm and cold biome tags can therefore yield either coat.
- **Slack, pull and break distances.** `Mob.TickLeash` measures between feet, pulls past 6 blocks with a single
  fixed-strength pull and breaks past 10. Vanilla's `Leashable.tickLeash` measures between box centres, snaps
  past 12 by default and tries attachment springs past 6 minus both widths. If the springs produce no pull,
  it still runs the close-range behavior. A successful pull can also make a horse stop grazing or a camel stand
  (`AbstractHorse.onElasticLeashPull`, `Camel.onElasticLeashPull`).
- **First tick of a restored lead and the MOVE control.** `Mob.TickLeash` returns after restoring a knot or resolving
  the holder's UUID, so following begins on a later tick. `Leashable.tickLeash` checks distance and can follow on
  the same tick. `Mob.WalkToLeashHolder` requests the close path without clearing the riding restriction on MOVE.
  Vanilla's `PathfinderMob.closeRangeLeashBehaviour` enables MOVE and `Mob.leashTooFarBehaviour` disables it on a snap.
- **Splash and lava sounds move with the mob.** `WaterMovementSounds.Play` calls `Mob.PlaySound` and
  `Mob.BurnInLavaAsync` calls `Mob.QueueSound`. Both send a sound attached to the entity.
  Vanilla's `Entity.doWaterSplashEffect` and `Entity.lavaHurt` send a positional sound.
  A client can hear the sound at the mob's tracked position, which
  can differ from where it hit the fluid. The splash helper is also used by frogs, axolotls and nautiluses.
- **How loud a sniffer's splash is.** `Sniffer.AfterTravelAsync` gives `WaterMovementSounds.UpdateContact` the
  motion left after the move's drag and gravity. Vanilla's `LivingEntity.checkFallDamage` reads the motion the move
  was made with, so the volume, and with it the choice between the slow and the fast splash, can differ. The draws
  are the same. `Frog.Travel` keeps the earlier motion for this; the shared travel doesn't hand it out. No capture
  has a splash a player hears.
- **A baby pig's voice.** `Pig.SoundName` gives a baby its variant's adult sounds. Vanilla's `PigSoundVariant` has
  a second set for babies.

See [Mob step sounds](mob-step-sounds.md) for shared movement emission,
[Stepped and fallen-on contacts](stepped-and-fallen-on-contacts.md) for landing and lava contact, and
[Mob riders](mob-riders.md) for dismount events.

### Changes from another thread

- `Sniffer.FeedInReachAsync` plays the second eat sound after `Animal.FeedInReachAsync` awaits the inventory
  update. A tick or teleport during that wait can separate the two sounds (`Sniffer.mobInteract` in vanilla).
- In `Sniffer.PlayEatingSound` another caller can take a pitch or a sound seed between the pitch draw and the
  separate seed draw. A transfer after the level is read can also change the position used to queue the sound
  (`Sniffer.playEatingSound` in vanilla).
- In `Sniffer.SpawnChildFromBreeding` a transfer or removal between constructing the egg and finishing breeding,
  or between finishing and playing the plop, can split the egg, XP and sound between levels. `DropBreedingExperience`
  and the sound call each read the parent's current level and position (`Sniffer.spawnChildFromBreeding` and
  `Animal.finalizeSpawnChildFromBreeding` in vanilla).
- In `Sniffer.DropSeed` a move between reading `HeadCell` and `RollDigging` reading `Position` can put the gift
  and loot origin at different places. A further move before `Sniffer.PlayStillSound` can put the sound somewhere else
  (`Sniffer.dropSeed` and `LivingEntity.dropFromGiftLootTable` in vanilla).
- In `Entity.StepOff` moving or transferring the vehicle after the detach releases its lock and before
  `Entity.EmitDismount` reads the level and position can move or suppress the event (`Entity.removeVehicle` in vanilla).
- In `Mob.BurnInLavaAsync` a transfer after the damage commits and before `Mob.QueueSound` reads the level and
  position can send the sound in the new level (`Entity.lavaHurt` in vanilla).
- `Mob.RunTickAsync` notes whether the mob is in lava before its move and `Mob.BurnInLavaAsync` uses that after it.
  A plugin or another thread that teleports the mob out between the two makes the old place count as contact for a
  move that never touched it (`Entity.applyEffectsFromBlocks` works on the move's own segments in vanilla).
- `Mob.BurnInLavaAsync` marks its hit as lava's with a flag on the mob while the hit is applied. A plugin that
  ticks the mob itself while that hit waits on a hurt callback can have a second fire hit read the flag, or clear it
  early (`Entity.lavaHurt` passes the damage source with each hit in vanilla).
- `AbstractLevel` emits a held step for a mob whose contacts it skips after checking the mob is still in its grid.
  A `DestroyEntityAsync` from another thread between the check and the event still lets the step out
  (`Entity.move` checks removal before it emits in vanilla).
- `Mob.WalkToLeashHolder` sets speed before requesting its path. During `Navigator.MoveTo`, a plugin's path-cost
  callback can start a different request between `PrepareMove` and applying the path. The close-lead call supplies
  no request version to prevent the earlier search from replacing that request (`PathfinderMob.closeRangeLeashBehaviour`
  and `PathNavigation.moveTo` in vanilla).

## What the captures cover

- **Setup actions.** `MobAiTickFixtures` forces grounded and persistent flags, uses isolated COMMAND finalization
  and applies the requested baby age afterwards. `SnifferBrainReplay.ScenarioRun.SpawnMob` uses the same forced setup.
  Feeding calls the mob interaction directly (`Sniffer.FeedInReachAsync` in the replay), so the love interruption
  feeds from out of reach and the player's `entity_interact` is outside the sample. Hits apply direct damage and
  block changes quietly replace the block and invalidate the path-type cache. The loop skips scheduled fluid work.
  Leash attach and release bypass item use, drops and normal interaction sounds. The forced mount bypasses ride
  checks and `entity_mount`. Dismount uses the ordinary stop-riding call (`Player.interactOn`, `Leashable` and
  `Entity.startRiding` in vanilla).
- **Soil and memory.** `Sniffer.FindSoil` checks only the winner of each ten-sample land search, with an accuracy-1
  path probe that can update navigation. The traces cover no soil and an already explored cell. They lack a
  tracked empty-memory run of the same single-site arena and a valid but unreachable first winner followed by a
  reachable winner. They also leave narrow border geometry, a deliberately pitched drop, off-centre support,
  a matching coordinate from another dimension, duplicate insertion and oversized loaded lists to source.
  `Sniffer.CanDigAt` matches both the soil and dimension. `Sniffer.RememberExplored` prepends even a duplicate and
  keeps 20 old entries. The 21-entry eviction in the trace starts with a preloaded list (`Sniffer.calculateDigPosition`,
  `getHeadBlock` and `storeExploredPosition` in vanilla).
- **Phase boundaries.** The captures exercise interruptions by panic, food, water, lava, leads and riding.
  They leave mismatched walk cells, the 600-tick search timeout, a failed search-to-dig handoff, and soil changes
  between dig start and continuation or mid-dig to source (`SnifferSearchingBehavior.Finish`,
  `SnifferDiggingBehavior.CanStart` and `CanContinue`, vanilla's `SnifferAi`). The dig tick runs before AI
  (`Sniffer.TickDig`, vanilla's `Sniffer.tick`), but no action cancels on the seed deadline and the panic trace
  ends on row 136 with its old deadline still at 248. No case interrupts a rise before or on its timeout.
  `SnifferRisingBehavior.Finish` sets happy when a rise ends and saves a site only after timeout, as vanilla's
  `FinishedDigging` does. Timing
  also leaves activity retention when nothing qualifies, and the gate's behavior when a stroll finds no position,
  to source (`MobBrain.SetFirstValidActivity`, `TimedBehavior.TickOrStop`, `GateBehavior.TryStart` and
  `AnimalBehaviors.LandStroll`, vanilla's `Brain`, `GateBehavior` and `RandomStroll`).
- **Reload.** `SnifferBrainReplay.ScenarioRun.ReloadAsync` saves the entity and loads a replacement with the same
  runtime ID and prior mob stream, reseeds its gate and puts it last in the manual order. The Brain compounds
  are compared across the reload. The cases reload at rest, while searching and while digging. Panic and temptation
  counter reloads, transient rise and happy, and a second actor's order across reload are outside the traces.
  The tested 9600-tick sniff cooldown is shortened to check expiry. It is never run to its natural end
  (`MobBrain` and `SnifferDiggingBehavior.Finish`, vanilla's `Brain` and `SnifferAi`).
- **Temptation and breeding.** Sustained adult temptation follows past 60 ticks, while adult and baby approach
  use separate thresholds. No case uses exact equality at the stop distance, offhand food, two competing players,
  a wall, sensor-range or visibility boundaries, a spectator or a passenger holding food (`TemptingSensor.Scan` and
  `FollowTemptationBehavior.Tick`, vanilla's `TemptingSensor` and `FollowTemptation`). In `AnimalMakeLoveBehavior.Tick`
  the parents must be strictly less than three blocks apart on the sampled breeding tick. The egg case has the pair
  already close. It leaves missed deadlines, a loss of visibility or panic mid-mate, a reset of sniff work at
  mate start and the `mob_drops`-off branch to source (`AnimalMakeLoveBehavior.CanContinue` and `Animal.FinishBreeding`,
  vanilla's `AnimalMakeLove` and `Animal.finalizeSpawnChildFromBreeding`).
- **Other uncaptured branches.** No case separates the damage tag from the panic response, tests a lead on an
  ongoing dig, has an untempted baby try to start sniffing, loses ground out of fluid, or kills a digging sniffer.
  The baby feeding sample ends during the growth particle timer. Group age rolls and egg block placement and
  hatching also lie outside the isolated mob ticks (`HurtBySensor.Scan`, `Sniffer.CanSniff` and `CanDig`,
  `AgeableMob.Grow` and `TickGrowthParticles`, vanilla's `AnimalPanic`, `Sniffer`, `AgeableMob` and `SnifferEggBlock`).
- **Rules taken from source.** These came from reading vanilla, with no capture behind them: a sniffer's food is
  the `minecraft:sniffer_food` tag (`Sniffer.CanEat`); its dig is probed before its love is checked
  (`SnifferDiggingBehavior.CanContinue`); its box changes size as a dig starts and ends (`Sniffer.ChangeState`); its
  soil search stays inside the level's border (`Sniffer.FindSoil`); a mob that leaves lava in its move still burns
  and a silent one draws no burn pitch (`Mob.BurnInLavaAsync`); a llama follows a slack lead at twice the speed
  (`Mob.LeashFollowSpeed`); a piglet takes no spawn draws and gets a parent's coat on vanilla's draw
  (`Pig.CreateOffspring`); a pig's voice follows its saved sound variant (`Pig.SoundName`); passengers and flying
  players add nothing to the step distance (`AbstractLevel.EmitMovementGameEventsAsync`); and a held step goes out
  when the level skips a mob's contacts (`EntityContactPass.HeldMovementEvent`).
- **Observation points.** Scenting starts on row 14 of the idle-look case with navigation active. Horizontal motion
  follows on row 15. The visible-mob row shows candidates (`SnifferBrainReplay.ObserveBrain` and vanilla's
  `NearestVisibleLivingEntities`). The filter and cache's later answers sit outside that field. The observer sees
  delivered packets and its separate 24-block game-event sample. The egg case's drop and XP arrays establish
  construction order. Registration order comes from `Sniffer.dropSeed` and `spawnChildFromBreeding` in vanilla.
  The dig gift
  uses the integer head-cell corner and the digging event uses the centre. The stock table rolls once, with entry 0
  for torchflower seeds and 1 for a pitcher pod. The head and soil can differ from the stored support. The loop
  leaves post-spawn item and orb ticks, pickup, merge, and client animation, debris and local sounds out.

## Replay exclusions

`SnifferBrainReplay.Exclusions` describes the fields the comparison leaves out. `DropMovementSteps` removes heard
steps by sound ID and volume, without tying a packet to the skipped sound-seed pair. `HeardSound` uses the mob's
position before the tick, or after it for a swim, so the range filter can hide a sound made at another position.
The replay samples sniffer game events when enqueued within the capture radius. Actual delivery to a listener is
outside the comparison. The manual loop calls the contact pass after each mob tick and the traces don't exercise
the level's contact eligibility checks or its recursive rider scheduling.

The replay supplies the lead's UUID and yaw draws, sets placement flags before reading construction, and supplies
the item and orb UUID draws during the mob loop. It normalizes entity IDs to the fixture counter, so allocation
gaps disappear. Its tick-end birth arrays miss entities that vanish within their first tick. It ignores the
unused melee and happy ghast fields, the seed of the player which never ticks, and the descriptive spawn and
JSON formatting fields.

**Where to start:** add a tagged but unreachable first soil winner and a dig interrupted on its seed deadline.
Those traces give `Sniffer.CanDigAt` and `Sniffer.TickDig` a check at each boundary before changing the path
or tick order. For a named loot stream that survives a restart, start at `BlockLoot.SequencesFor`.
