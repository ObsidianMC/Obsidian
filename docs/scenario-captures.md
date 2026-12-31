# Vanilla scenario captures

The redstone, fluid, daylight detector and sulfur parity tests replay scenarios recorded on a headless vanilla
server. Each fixture in `Obsidian.Tests/Assets` is its own input: it holds every scenario's definition, and a capture
replaces only what vanilla produced.

- `redstone_scenarios.json` (`VanillaRedstone`) defines each scenario's box, setup, actions, reloads, entity contacts
  and arrows; the capture records a checkpoint per tick and each reload's `ticks`. A setup placement's `items` (slot,
  id and count) go into its block entity, as the `/setblock`'s `Items` data. Scenarios marked `level` need block
  entities (containers and hoppers), so the replay runs them on one shared test server and reuses loaded chunks,
  with a player beside each disjoint box, instead of on the redstone test world; they can't use reloads, entities
  or arrows. `observer_watches_state_changes` also uses the whole level, where the fluid level's updater delivers
  shape work and the notification pipeline the neighbour reactions; its recorded pulses guard scheduled-tick
  deduplication. The chest obstruction cases
  retain vanilla's stale comparator output when a solid block is placed
  above the chest and removed, including above either half of a double chest, without moving items.
  The `piston_*observer` / `piston_observer_*` and `sticky_piston_pull_idle_observer` cases record pulses after a
  pushed or pulled observer finishes moving, both watching unchanged air and ending beside pre-existing stone.
  Movement finishes at tick 10 and the pulse runs at ticks 12–13; sticky retraction finishes at 22 and pulses at
  24–25. `piston_fence_derives_connections` records a moved fence deriving its destination connections at tick 10,
  so the pre-placement derivation is shared by all moved states, rather than special-casing observers. Its setup
  gives the fence `west=true`, the connection vanilla's `/setblock` derives beside the piston, because Obsidian's
  commands don't derive placed states; recording again with the property given left every checkpoint unchanged.
  `piston_pushes_carpet_off_support` pushes a carpet over air: the finished move breaks it at tick 6 and one carpet
  drops. `hopper_fills_chiseled_bookshelf`, `hopper_drains_chiseled_bookshelf`,
  `dropper_fills_chiseled_bookshelf_from_behind`, `hopper_fills_decorated_pot` and `hopper_drains_decorated_pot`
  move items into and out of the blocks that hold them, each read by a comparator into a dust: the shelf's slots
  and the last slot used, and how full the pot is. A scenario naming an `item` also records in each checkpoint the total count of that item lying as item
  entities within two blocks of its box, and the replay counts Obsidian's the same way, so it must be `level`.
  Consumers and sources with no other capture each have one: `doors_open_from_power` (an oak and an iron door,
  powered beside either half), `tnt_primed_by_power` (beside a new redstone block, and placed beside one),
  `rails_powered_along_a_line` (ten powered and ten activator rails, the last of each out of reach),
  `crafter_crafts_into_chest`, `dropper_pushes_into_chest` and `hopper_pushes_into_chest` (each read through a
  comparator into a dust), `copper_bulb_toggles_comparator`, `bell_powered_by_redstone`,
  `sculk_sensor_reads_note_frequency` (a note block's vibration, whose frequency a comparator reads while the sensor
  is active) and `calibrated_sculk_sensor_filters_frequency` (only the sensor whose back signal matches the note's
  frequency activates). The capture kills TNT a scenario primed when it ends, so it can't explode during a later one.
- `fluid_scenarios.json` (`VanillaFluids`) defines the box, setup fills, actions, dimension and checkpoint ticks; the
  capture records the checkpoints.
- `daylight_detector.json` (`DaylightDetectorTests`) defines the clock times to sample; the capture records the
  readings.
- `sulfur_scenarios.json` (`VanillaSulfurBlocks`) defines setup, actions, watched positions and sampling intervals.
  It records full block states and potent sulfur countdowns at absolute game times, including elapsed ticks across
  save/restart actions. Its world seed is `test-seed`. Cases with `recordEntities` also sample live falling blocks,
  damaging falling blocks and total item counts (`item` selects the item; sulfur spikes by default).
  Extra `sampleTicks` check the interval before landing
  as well as the completed fall, so immediate disappearance, missing drops and endlessly falling entities fail.
  `recordProjectile` samples embedded projectiles; projectile actions exercise collision handling through the live
  entity tick. RCON samples do not record sound effects.
  Projectile actions can supply `inBlockState` to load an embedded projectile in vanilla's format. The `*_release_*`
  references cover release into short grass, retention near a solid replacement, and the saved-state equality guard
  when the current block has no collision. Each case covers arrows, spectral arrows and tridents.
  `noGravity: false` enables gravity for a projectile action. With `recordProjectileMotion`, checkpoints record all
  three position and velocity components plus the saved `life` counter. The `*_release_gravity` references compare
  these values exactly on the release tick and subsequent flight ticks.
  `spawnFalling` supplies a block, position and motion; `recordFallingMotion` records its height, vertical velocity
  and grounded flag. The sand references cover a full floor, a partial floor and waiting for a moving piston to
  clear. `withoutBlockEntity` validates the absence of a block entity after vanilla's bare moving-piston placement;
  the replay removes Obsidian's automatically created default entity to reproduce that fixture's block view.
  The dripstone column references cover shape changes on adding and removing tips in both vertical directions.
- `sulfur_fixtures.json` (also `VanillaSulfurBlocks`) holds bounded Java probes for sulfur placement, growth and
  subsequent random draws, gas source/visibility, geyser force and fall-distance handling, trident thresholds and
  raw falling-spike damage. `Java/SulfurFixtures.java`, registered in `FixtureDumper.cs`, invokes vanilla's routines
  against each case's block view. Growth writes are recorded without neighbor notifications; the RCON scenarios
  separately cover the live update path. The impact target records the raw damage passed by vanilla's falling
  entity, before armor and other victim-specific mitigation.
  The `review_landing_*` probes instead supply a resolved ground contact and invoke vanilla's falling entity tick;
  they record removal, item drops and level events for every combination of `entity_drops`, `DropItem`, `CancelDrop`
  and `Silent`. The replay checks both item totals and the clients' landing-effect packets.
  The `shape_*` probes record vanilla's returned shape and scheduled water ticks for wet and dry panes, bars,
  leaves, sulfur spikes and pointed dripstone. Each reference is replayed through both the notification pipeline
  and the fluid shape-update path, including cases where a registered behavior returns an unchanged state.
  The `arrow_saved_state_*` probes record the `BlockState.CODEC` NBT representation used by vanilla's arrow saves.
  `ProjectilePersistence.VanillaBlockStateSurvivesRoundTripAndReleases` checks that the captured `inBlockState`
  survives loading and saving before the block changes. Default states are strings in 26.3; non-default states are
  `id`/`properties` compounds. These checks require the saved field, independently of collision-based release.
  The `arrow_release_*` Java probes load through vanilla's `TagValueInput` and run `AbstractArrow.tick` with gravity
  enabled in an empty block view. They record decoded states (including decode failure versus valid air), position,
  velocity, embedded state and `life`. The entity's random is seeded after construction/loading; its first three
  floats and next integer are captured. `ProjectilePersistence.ReplayVanillaReleaseTransition` supplies the same
  seed and checks exact vectors and the next draw for all three projectile types. The probe suppresses weather and
  unrelated block-inside effects; it retains vanilla's release transition and nearby collision query.

- `copper_weathering.json` (`VanillaCopperWeathering.ReplayWeatheringReference`) records bounded random ticks from
  `Java/CopperWeatheringFixtures.java`. Capture it with `-p:CaptureFixtures=copper_weathering`. All 13 weathering
  owners and 15 block families cover fresh, exposed, weathered, oxidized and waxed states, exact seeded draws and
  the next integer, neighborhood age effects, Manhattan scan boundaries, and connected doors/chests. The view runs
  native shape updates for connected halves and records block entity types and their native state compatibility;
  chunk lifecycle side effects are outside the probe. The replay uses the generated owner dispatch and live block
  mutation path, checking states, random consumption and resident block entity identity in one test.

- `more_blocks.json` (`VanillaMoreBlocks.ReplayConstructionAndMusicReference`) holds bounded 26.3 construction
  and music probes from `Java/MoreBlockFixtures.java`. Placement runs the chosen block's placement routine and
  survival check; signs are already a standing or ceiling variant. It records full states for every wool/concrete
  stair/slab color and poplar construction families, including powered placement, waterlogging and stair corners.
  Shape cases record scheduled fluid/block ticks and replay twice: through the fluid level's shape update, which a
  live level runs, and through the notification pipeline, which runs them where it's the only engine; where
  vanilla's shape update breaks the block, the replay runs one level tick, which is when Obsidian removes it. Each
  shape case also runs through the shared shape pass as generation reads it, wherever that pass has a rule for the
  block, so the fence, stair and survival cases cover generation's rules too. The grindstone, wall button and nether
  wart cases check blocks that gained a shape rule when rules were bound by declaring class. Leaf-distance ticks and
  axe providers also capture the next random draw; stripping checks state, sound ID and durability cost. Door,
  trapdoor and gate uses check state and sound ID (their captured pitch is not asserted by this replay); door
  placement checks the upper half. Note cases invoke vanilla's note and block-event routines, capture trigger
  success, sound ID/volume/pitch/seed and the next random draw, and replay sound and block-event packets. A single
  test uses `FixtureCases.AssertAllAsync` over the entire file and reports all case-labelled failures once.
  Review lifecycle cases call the real `ServerLevel.blockEvent` and `runBlockEvents` routines. They record pending
  event counts, pre-phase silence, final playback and packets, exact seeds and the next draw: duplicate activation,
  cancellation on replacement, restoration, state/instrument changes, distinct positions and later-phase playback.
  Their replay advances the real Obsidian world tick, checking the block-event phase is connected. The use-item
  cases call `ServerPlayerGameMode.useItemOn` with all seven top-instrument heads and stone controls on upward and
  side faces, plus a sneaking control; they check note counters, target block states/rotations and consumption
  through Obsidian's `UseItemOnPacket`. The `shared_*` block-event cases use the native insertion-ordered event
  set and drain with piston movement and note playback together. They record pre/post queue sizes, ordered sound
  and event packets (including block types), and watched block states. Opt-in piston notifications invoke native
  note neighbor reactions, so a note queued during the drain must run in that phase. They cover both note/piston
  orders, duplicates, every key component, replacement, inactive-chunk retry, lids (including copper chests and
  colored shulkers), bells, gateways, spawners and geysers. Gateway cooldown and spawner delay-reset cases also
  invoke their native producers. Mixed cases check sound IDs/order and movement; exact piston pitch/random draws
  are outside this queue change, while the existing note cases retain their exact seed/pitch assertions. The bounded
  level suppresses advancement/stat delivery and unrelated neighbor updates. These are native routine captures,
  rather than an RCON interaction or sleep lifecycle capture.

  The `review_block_event_ticking_ranges` case records `SimulationChunkTracker` and `ChunkLevel` results for player,
  ticking-ticket and loaded-only sources, including the block/entity boundary and diagonal corners. Player ticket
  levels come from `DistanceManager.getPlayerTicketLevel`. Its replay checks the predicate outside the tick and
  dispatches real events through the tick's player snapshot. `review_piston_block_ticking_fringe` and
  `review_piston_outside_block_ticking` run the native event drain against that tracker: the first extends a piston
  in chunk (6,0) powered from (5,0), while (7,0) retains its pending event. All three remain in the same reference
  and `VanillaMoreBlocks.ReplayConstructionAndMusicReference` test. The same range replay now schedules block ticks
  with all eight neighbors ready and checks their dispatch against the captured block-ticking results.
  `review_container_periodic_opener_recheck` invokes the native chest's `ContainerOpenersCounter.recheckOpeners`
  with a stale count and no viewers, recording its closing event and five-tick interval. The replay loses a viewer
  without notifying the window lifecycle, then checks silence before the per-container deadline and repair at it.
  The two `observer_player_faces_*` cases instead run `PlacementFixtures.java` on a real dedicated server's level
  through `ServerPlayerGameMode.useItemOn`. Both facing air and facing stone, placement consumes one item and
  schedules no observer tick. Their replay drives `UseItemOnPacket` and checks the state, scheduled tick and hand.
  Command placement's initial pulse remains covered by `redstone_scenarios.json`. Vanilla command inputs derive
  their state from all six neighbours before placement, unlike block items. Obsidian's `/setblock` and `/fill`
  only give a placed observer its shape reaction; they do not generally derive command inputs' states.

- `structure_pieces.json` (`VanillaStructureSaves.StartsSaveLikeVanilla`) holds what vanilla 26.3 saves of
  structure starts (`StructureStart.createTag`), from `Java/StructurePieceFixtures.java`, which runs a dedicated
  server of its own in a new world (the file's `seed`, structures on) under the scratch directory. A case names a
  start of the worldgen `structures` capture (structure, dimension, start chunk) and records `fresh`, its save as
  generated, and with `place`, `placed`, its save once every chunk its box reaches is decorated, in x then z order:
  what placing moved and flagged (heights, chests, spawners, a spider's spawner). When vanilla loading its last save
  and saving it again changes it (it recomputes igloo and terrain matching jigsaw boxes), that is `reloaded`. Each
  save is compact SNBT, the start without `Children`, then one string per piece. The replay generates each start
  through the 26.3 pipeline and checks that Obsidian saves it as vanilla did, accepts each of vanilla's saves of it,
  and restores vanilla's last save and saves that back. For placed starts it also decorates every chunk the start
  reaches in the capture's order, in one world, and checks that Obsidian then saves what vanilla saved.
  The cases are one start of each structure type, 28 in all, which reach every piece type Obsidian generates except
  the ocean monument's rooms, which vanilla doesn't save (it saves the building and regenerates its rooms).

- `heightmaps.json` (`RuntimeHeightmaps.ReplayVanillaRuntimeHeightmapReference`) records native 26.3
  `LevelChunk.setBlockState` edits on empty chunks, with overworld and nether dimension types from a dedicated
  server. Each checkpoint records the edited column's first free Y (`getHeight + 1`) and all packed longs for
  the four runtime maps. Cases place, replace and remove solids, plants, snow, fluids and wet/dry leaves, cross
  section and packed-word boundaries, and touch both build-height limits. The same reference calls every
  `Heightmap.Types.isOpaque` predicate on every vanilla block state, including the two generation types.
  The replay checks heights, exact packed storage and the chunk packet's client subset in one test through
  `FixtureCases.AssertAll`. Separate Obsidian tests cover persistence, restoring absent maps from older saves,
  and concurrent column writes and snapshots. The probe edits isolated native chunks on the server thread;
  neighboring-block notifications and world generation do not alter these inputs.

- `mining_progress.json` (`VanillaMining.ReplayDestroyProgressReference`) records vanilla's
  `BlockState.getDestroyProgress` for a survival player, from `Java/MiningFixtures.java` (`CaptureFixtures=mining`).
  Each case names a block's default state, the held item and helmet with their enchantments, effect amplifiers,
  whether the player stands on the ground and whether their eyes are in water. The probe applies the equipment's
  enchantment attribute modifiers the way vanilla does (`EnchantmentHelper.forEachModifier`), so Efficiency and Aqua
  Affinity come out of vanilla's own data. The replay checks Obsidian's progress exactly, then starts mining the
  block through `PlayerActionPacket` and checks that it breaks at once exactly when the progress is 1 or more:
  clients break those blocks themselves and never send a finish. Infinite progress (no hardness) is the string
  `"Infinity"`, which JSON numbers can't hold.

- `block_placement.json` (`VanillaBlockPlacement.ReplayBlockItemPlacementReference`) records what every vanilla
  block item places, from `Java/PlacementFixtures.java`. The probe runs a dedicated server of its own in a flat world of
  air and uses each item (registry order, those enabled by default) through `ServerPlayerGameMode.useItemOn`, the
  routine behind a use-item-on packet, with a connectionless survival player whose head turns with it. The file's
  `contexts` are its input: blocks set around a target without updates, the clicked block, face and cursor, and the
  player's yaw, pitch and sneaking. They cover floors of stone, grass and farmland at three yaws and pitches, a wall
  clicked high, low and from the east, a ceiling with and without sneaking, and a water source. A context with `items`
  runs only for those (a bell between two walls; chests beside an oxidized copper chest) and records `null` for the
  rest. Each item records one result per context: every block within two of the target that changed, so doors' upper halves, beds' heads and tall
  plants are included. A state lists only the properties that differ from its default, which keeps the 10,276 results
  to about 500 KB. The replay shares one world and player, clears the area between cases and drives
  `UseItemOnPacket`. It compares kelp and vines without their random age (see
  [block item placement](known-gaps/block-item-placement.md)).

- `fire_ticks.json` (`VanillaFire.ReplayFireReference`) records vanilla's fire from `Java/FireFixtures.java`
  (`CaptureFixtures=fire`): `FireBlock.tick` on the block at the origin, or a block set there with `Level.setBlock`
  so that its `onPlace` runs, on a bounded block view that runs what `LevelChunk.setBlockState` and `Level.setBlock`
  run (block entity removal, `onPlace`, neighbour and shape updates). A case lists blocks relative to the origin, the
  rain, difficulty, dimension type and biome, and the seeds to run it with; each run records every draw from the
  level's random in order, the next int, the final state of each block it touched, the block ticks scheduled and the
  entities added. The cases cover ageing, burning out with and without a sturdy floor or fuel, fire that can't
  survive (vanilla carries on with the tick after putting it out, and ageing it places it again), spreading to wool
  in every direction and into the floor, igniting the air around hay, rain with and without a roof, netherrack,
  magma and the End's bedrock, jungle's faster burnout, soul fire spreading over soul soil, TNT and a lectern with a
  book burning, placing fire and soul fire, and placing fire in a nether portal frame: in the lower and the upper
  interior cell, along either axis, in an incomplete frame, and in the nether and the End (vanilla lights portals
  from fire in the overworld and the nether only, before checking that the fire survives). The replay runs each
  seed at its own spot in a level of the case's dimension (the overworld, or a nether or End dimension of the test
  world), with a level random that records its draws, and places fire through `AbstractLevel.SetBlockAsync`, the
  path fireballs, explosions and end crystals use. It compares blocks and dropped items once the levels have
  ticked, as Obsidian removes fire a shape update destroys, drops a removed block entity's items, and lights a
  portal around new fire later in that tick.
- `ticking_blocks.json` (`VanillaTickingBlocks.ReplayTickingBlockReference`) records single block routines from
  `Java/TickingBlockFixtures.java`, against a bounded block view of the case's setup with a seeded, recording random
  as both the routine's and the level's: a random tick (only of a state that random-ticks), a scheduled tick, a
  `Level.setBlock` with its on-place and neighbour shape updates (not neighbour notifications), a falling block's
  landing, a sculk catalyst taking mobs' deaths and spreading their charge (`catalyst`), or chunk completion of a
  marked position (`postProcess`: `LevelChunk.postProcessGeneration`'s fluid tick, then `updateFromNeighbourShapes`
  with the level's ticks). Each case records the draws, block writes, scheduled block and fluid ticks with their delays, level events,
  game events, the entities added (a falling block's state and stalactite damage) and the blocks destroyed. The cases
  cover pointed dripstone growing (the block and water source above, column length, stalagmite search), dripping
  water and lava into each kind of cauldron or drying mud into clay, a waterlogged block counting as water (above
  the column, ahead of the tip and as a floor), falling and breaking when the support goes,
  thickness along a column, landing, and cauldrons taking the drip; budding amethyst starting a bud on each face and
  growing each stage, into air, water sources and falling water, and the faces it skips; lit redstone ore going dark;
  nylium under blocks that do and don't let light down; dirt paths turning to dirt, and which new blocks above or
  beside them schedule that; coral blocks, plants, fans and wall fans dying dry or staying by water, scheduling their
  death when placed or when a neighbour changes, and breaking when their support goes; chorus plants staying, breaking
  and connecting as their support and neighbours change; an oak door whose stone floor becomes soul sand (it stays)
  or oak leaves (both halves break); and a sculk catalyst taking deaths (with and without experience, two that merge,
  one in the air, one beside water, and more than a cursor holds) and ticking its block entity until the charge is
  spent or mid-spread, recording its charge cursors afterwards (`cursors`). Two `listenerRange` cases use the native
  Euclidean listener registry to capture the floored-position range boundary (`taken` per death), including a death
  outside the exact center radius that reaches it and the reverse. Two `catalystCredit` cases invoke the native
  catalyst advancement gate after setting its last living attacker to a player, or a player then a wolf; `playerCredit`
  records whether the gate reaches its advancement damage-source read. This isolates eligibility without a vanilla
  advancement manager. The catalyst probe hands its listener each
  death as `handleGameEvent` takes a mob's (charge, then the bloom), and the replay offers it through
  `AbstractLevel.OfferDeathToSculkCatalysts`. Its charge particles' level events follow vanilla's hash map order.
  The `completion_*` cases complete a stalactite, stalagmite, column, sulfur spike, kelp, kelp stem and vines with and
  without support; their replay runs Obsidian's completion (`BiomeTerrain.PostProcess`) over nine empty chunks and
  compares the blocks and the ticks saved in the chunk. The replay runs each case through Obsidian's generated
  owners, or a live block change, in its own world, and compares everything but the game events. Obsidian destroys
  blocks in the tick's entity phase, so a case that destroys one runs the world tick before comparing, keeping the
  recording random active. Ordered writes compare every flag bit; destruction compares state and drops intent;
  falling entities compare type, position, state, damage enablement, damage per distance and maximum damage. The
  replay rejects unexpected entities and writes outside the case and scans the loaded chunks for unexpected blocks.
  Explicit expected differences pin the resource-spawn draws of the two stalagmite cases and the door on leaves (the
  bounded probe suppresses loot), and the door's upper half breaking in the next entity phase, where vanilla breaks
  the chain at once (the replay runs that phase alone, without block ticks); each fails when it disappears. The
  `review_*` cases also cover mud in the nether, mixed sulfur/dripstone columns (growth and native `findTip`,
  including opposite-direction tips), and independent drops/silence landings.
- `eyeblossom_ghast_portal_ticks.json` (`VanillaEyeblossomGhastPortalTicks.ReplayEyeblossomGhastPortalReference`)
  records eyeblossoms, potted eyeblossoms, dried ghasts and nether portals from
  `Java/EyeblossomGhastPortalFixtures.java` (`CaptureFixtures=eyeblossom_ghast_portal`): a random tick, a scheduled
  tick or a `Level.setBlock` against a bounded block view of the case's setup, with a seeded, recording random as both
  the routine's and the level's. A case can also give block ticks already `pending`, the `dimension` (whose attributes
  and timelines the view samples with every clock at `dayTime`), the `difficulty`, the `spawnMobs` and `spawnMonsters`
  rules and whether a player is near (`playerNear`). Each case records the draws, the ordered writes with their flags,
  scheduled block and fluid ticks with their delays, level events, game events, sounds (position or followed entity,
  source, volume and pitch, which is null where a mob's own random draws it), particles (a trail's target, colour and
  duration) and the entities added (type, position, rotations, portal cooldown, age, and a mob's baby flag, main hand,
  enchantment, handedness, loot pickup and vehicle). The view reads the eyeblossom's neighbour scan through chunk
  sections, so it keeps vanilla's section order. The cases cover eyeblossoms turning by night and by day on random and
  scheduled ticks, at the keyframes either side of dusk and dawn, on a later day, never in the nether or the End, and
  the wave of neighbours they schedule across chunk and section borders (out of range, other states and pots skipped);
  potted eyeblossoms turning, staying, and other potted plants not ticking; dried ghasts asking for their tick (wet,
  drying, already pending, pending elsewhere), hydrating, drying, becoming a ghastling in each facing and beside other
  blocks, and placed dry or in water; portals spawning a zombified piglin on each difficulty (draws 0, 1 and 2 against
  easy, normal and hard), not drawing at all when peaceful, in the nether or the End or without either spawning rule,
  drawing but not spawning without a player near or over air, glowstone, glass or a bottom slab, spawning over magma,
  as a baby, as a baby looking for a chicken to ride, on a new chicken jockey, with a golden spear, with an enchanted
  weapon, left-handed and from the portal's bottom block, and on Halloween (with a carved pumpkin, a jack o'lantern or
  neither) and the days either side of it. Eyeblossom waves also cross a section border with flowers on both sides, at
  y 63/64 and at -17/-16. The level holds vanilla's registries with their tags and is plains everywhere. A case's
  `date` is the local date vanilla sees (the fixture's `capturedOn` otherwise): the probe can't set the JVM's clock,
  so it moves vanilla's `SpecialDates.HALLOWEEN` constant by as many days as the date is from the real one, and
  vanilla's own comparison runs unchanged; the replay gives the level a clock on that date. The replay runs each case
  through Obsidian's generated owners, or a live block change, in its own world with a listener beside the origin (or,
  without `playerNear`, more than 128 blocks away), and compares all of it: draws, writes with every flag bit, blocks
  (and none outside the case), pending ticks, level events, the sound and particle packets the listener gets, game
  events, entities in any order (rotations as clients get them, in 256ths of a turn), their add order when more than
  one is spawned (through the listener's add packets), and destroyed blocks. Optional `chickens` supplies existing
  chickens in query order, each with `pos` and optional `alive: false`, `riding: true` (in an oak boat) or
  `passenger: true` (an armor stand). `chickensAfter` records their jockey flags, portal cooldowns and passengers;
  setup entities are excluded from the spawned-entity comparison. Six cases cover riding an eligible chicken,
  each exclusion, skipping an ineligible first candidate and choosing the first eligible rather than the nearest,
  and a failed first jockey roll followed by a successful second roll. A successful first roll with no eligible
  chicken never tries the second roll. Equipment drop chances are not captured. Where
  vanilla records a mob voice's pitch as null, Obsidian's must lie in the voice's range, and where it records a jockey
  chicken's head turn as null, Obsidian's must lie in vanilla's 0 to 2pi degrees. Three cases are pinned as expected
  differences, each failing when it disappears: over glowstone, glass and a bottom slab Obsidian's spawner floor rule
  lets the piglin spawn, so they must match the obsidian-floor case with the same seed (see [the known
  gaps](known-gaps/eyeblossoms-dried-ghasts-and-portal-piglins.md)).
  An optional `dimension` supplies that dimension type's environment attributes; optional `actions` are subsequent
  `UPDATE_ALL` writes. `findTip` takes `maxLength` and `includeMerged` and records the returned position or null.

- `lightning_bolts.json` (`VanillaLightning.ReplayLightningReference`) records lightning bolts from
  `Java/LightningFixtures.java` (`CaptureFixtures=lightning`), on a dedicated server of its own in a flat world of air
  (plains, seed `test-seed`, the replay world's), frozen, whose level ticks the probe runs itself between the server's
  own. Each case runs in a chunk of its own, forced, at origin (32i + 8, 64, 8). RCON can't seed a bolt's random or
  hear sounds, level events and game events, so this is a Java probe rather than an RCON scenario. A `strike` case
  sets its blocks without updates and adds its mobs without AI, seeds the level's random, adds a bolt whose own random
  is seeded (its seed and flashes drawn again, as its constructor draws them), optionally visual only or with the
  listener as its cause, and records after each tick the blocks the level stored in the area (in order, with every
  flag, through the block use probe's observed jar), the blocks that changed, the entities (type, position, remaining
  fire ticks, health, persistence and what lightning changes), the sounds and level events a spectator received and
  the game events within 16 blocks, then the lightning advancements the spectator was granted. The spectator stands
  where the bolt can't strike it, and spectators don't count for natural spawning, so no chunk is shuffled with the
  level's random between the strike's draws. Mobs' own randoms aren't seeded, so their ambient sounds, a witch's
  drinking and whether a pig's zombified piglin holds a golden sword or spear aren't recorded. A `natural` case runs
  `ServerLevel.tickThunder` once on its chunk in a thunderstorm, with the level's random seeded and `randValue` set,
  and records the entities it added, `randValue` afterwards and the level random's next `nextInt()`.
  `inhabitedChunks` sets neighbouring chunks' relative `offset` and inhabited `time`; their entities are included
  when recording a redirected strike. The copper golem case's `recordWeathering` also records the saved deadline
  relative to game time and the level random's next integer after each tick, including the strike's -1 deadline
  and the following tick's reschedule. The cases cover
  rods (up, sideways, weathered, waxed) powering lamps on their side and beside their support, copper cleared around a
  rod and under a bolt, fire on grass and planks with the fire spread rule on and off (26.3 has no `do_fire_tick`;
  `fire_spread_radius_around_player` is 0 or -1), easy (fire only on flashes) and peaceful (no conversions), a charged
  creeper, a zombified piglin, a witch, mooshrooms changing colour, a turtle (with mob drops off), items, a copper
  golem, a Breeze, an armor stand, a channeled bolt and the advancements, a visual-only bolt, and storms striking open ground, a
  rod (and not a covered one), a mob under the sky, a skeleton trap (none above a rod or without mob spawning), a
  redirected trap in a neighbouring chunk with a different inhabited time, a missed chance, no thunder and an empty
  column. The replay runs every case in one world, through the level's ticks
  with a ticking chunk ticket for each, and compares all of it; its pinned differences are listed in [the known
  gaps](known-gaps/lightning.md).

- `vaults.json` (`VanillaTrialSpawners.ReplayVaultReference`) records vaults independently through
  `Java/TrialSpawnerFixtures.java` (`CaptureFixtures=vaults`), using the same dedicated server, block-write observer,
  frozen level ticks and packet listener as the trial-spawner probe. Each case supplies a `vault` state and saved
  data, players and timed movement, game-mode or item-use events. Item uses call `ServerPlayerGameMode.useItemOn`
  and record whether the action was consumed and the remaining hand stack. Checkpoints include saved data, the
  shared-only update tag, every block-entity packet in order, block writes, entities, exact item motion, full dropped
  stacks (including components in `itemStacks`), sounds including pitch and seed, level events, particles and
  gameplay random state. The independent sound-seed random
  is seeded with the case's seed so packet seeds are reproducible without changing gameplay randomness. Item ID
  phases are supplied as in the trial-spawner replay because entity IDs differ between servers.
  Cases cover default and custom ranges, strict block-distance boundaries and hysteresis, no line-of-sight check,
  creative and spectator detection, normal and ominous loot, display overrides, key item/components/count matching,
  final-key consumption, creative preservation, adventure use, repeat claims, failure-sound throttling, multiple
  players, the 128-player eviction cap, empty loot, missing keys and loaded reward queues. Root `lootTables` are
  installed as a data pack before vanilla starts and through the host loot registry for the replay; the replay runs
  alone while that process-wide registry is changed. World-context cases check plains versus desert, an offset
  stone floor versus gold, and a combined biome/block-state predicate for both displays and claims. A loaded ominous
  queue contains an enchanted sword with custom data, so loss of dropped components is observable independently of
  the random reward selection. The trial-spawner capture retains its original item comparison. A loaded queue keeps
  vanilla's zero ejection-total counter, including the resulting pitch progression. An unlock's state update is
  sent before the next block-entity tick, then dirty shared data is sent at that tick's end; both are compared.
  Capture the whole file in one run: its reward tables' random sequences are shared across cases, so selecting an
  isolated case that rolls rewards changes the sequence inputs. No trial-spawner capture is changed by this run.

- `ominous_trials.json` (`VanillaTrialSpawners.ReplayOminousTrialReference`) records ominous trials independently
  through `Java/TrialSpawnerFixtures.java` (`CaptureFixtures=ominous_trials`). It retains the trial replay's complete
  tick observations, adds Bad Omen and Trial Omen durations, amplifiers and display flags, full equipment stacks and
  drop chances, and ominous item spawners' saved items and delays. Sound observations include pitch bits, category
  and seed. Cases cover conversion and effect priority, creative players and walls, cooldown activation, mob removal
  and preserved equipment, empty ominous spawn potentials, position-seeded weighted item loot, player and mob targets,
  ceilings and collisions, unavailable targets, each projectile from the native loot table, ordinary and empty item
  releases, and all three ominous ranged configs' equipment. The rooms have roofs and make observed mobs silent:
  sunlight damage and ambient sounds use unrelated unseeded mob randoms. Released entities are observed at birth,
  then discarded before flight for the same reason. Four separately seeded native `Projectile.getMovementToShoot`
  probes check exact release motion and the following random draw. Forty-one `impacts` probes instead tick an actual
  item-spawner release through flight and impact (`ReplayOminousReleaseImpactReference`): lingering potion entity
  and block hits, ordinary arrows carrying poison and strong slowness, tipped-arrow duration scaling, splash and
  lingering potion reloads, and the player wind charge's burst. They check full saved stacks, health, effects, fire,
  motion, level events and explosion packets. Twenty-four burst scenes add powered/unpowered doors, trapdoors, fence
  gates, buttons, levers and bells, including upper-only door hits and iron controls; they compare block states,
  exact sounds, bell block events and the level random. Nine potion scenes check the four ominous potion colors
  without custom colors, visible-effect weighting, hidden/empty defaults, and base versus custom-only instant
  effects. Custom effect probes specify icon flags and byte amplifiers explicitly, keeping this capture independent
  of existing default-flag and numeric-tag serialization differences. `OminousTrialInstrumentation.java` seeds the
  projectile's private random immediately before native `shoot`, without replacing the release or flight code. Each
  trial case starts at a fixed game time; final saved mob UUIDs use the same symbolic names as checkpoints, removing
  unsaved UUID randomness.
  The persistence test also checks that loading restarts an item spawner's unsaved age and preserves its potion
  components in item metadata. No expected values are pinned; existing trial-spawner and vault reward sequences are
  untouched. Lingering cloud creation remains a [known gap](known-gaps/trial-spawners.md).

- `trial_spawners.json` (`VanillaTrialSpawners`) records trial spawners from `Java/TrialSpawnerFixtures.java`
  (`CaptureFixtures=trial_spawners`), on a dedicated server of its own in a flat world of air (plains, seed `test-seed`,
  the replay world's, whose random sequences the rewards roll from), frozen, whose level ticks the probe runs itself. A
  `trial` case runs at origin (32i + 8, 64, 8) in a forced chunk of its own: it sets its blocks without updates, places
  the spawner with its state and saved data (as a structure loads it), sends what that left to send, then stands its
  players (survival unless the case says otherwise, with vanilla's offline UUIDs, which it records) and a spectator that
  hears the area and tracks its chunk. It seeds the level's random and records the game time it starts from. Vanilla's
  `SpecialDates` take today to be 2026-06-01 (the probe moves its Halloween constant, as the eyeblossom probe does), and
  the replay's clock reads the same day: a bare skeleton or zombie draws for a pumpkin on Halloween, so a capture or
  replay on the real date would differ that day. Each tick is one task on the server thread: the case's mob actions
  (each mob the spawner spawned is killed, as `/kill` does, discarded, or moved 60 blocks down, under the floor and out
  of the 47 blocks a spawner tracks its mobs to, a number of ticks after it appeared; a mob with its AI never ticks in
  the area that way), the level's tick, then the chunk's changes sent. A frozen server still sends chunks' changes from
  its own loop, so splitting a tick across tasks made a block entity's update land in one tick or the next by chance;
  vanilla sends a tick's changes at the start of the next tick, the probe at its end, as Obsidian does. After each tick
  it records the blocks the level stored (in order, with every flag, through the block use probe's observed jar), the
  changed blocks, the spawner's saved data, the block entity data the spectator got for it, the entities (type,
  position, a mob's yaw, which the spawner draws, and its name, what it holds and wears, health, persistence, an item's
  stack), the sounds, level events and particles the spectator received, the game events within 16 blocks, the level
  random's 48-bit state, and each item's id modulo 4. The saved data's UUID sets are written in a fixed order (vanilla
  saves them from a hash set whose order changes from run to run), and its tracked mobs as `mob N` by the order they
  spawned in (their UUIDs come from their own unseeded randoms). Natural spawning stays off, as it shuffles chunks with
  the level's random every tick; spawners use vanilla's own test override (`overridePeacefulAndMobSpawnRule`) to spawn
  anyway, except in the cases that test the rules. Most cases spawn from spawn data with `NoAI` and `NoGravity`, so
  their mobs stay where they appear and get no spawn setup; the bare cases spawn from spawn data that only names the
  mob, which gets vanilla's spawn setup from the level's random. Each case ends by recording the spawner's raw saved
  data (`finalSaved`). The cases cover one player's wave with a mob leaving and one dying, the rewards, the cooldown and
  the next trial; a second player behind a wall joining once the first is seen and scaling the wave and the rewards;
  weighted mobs and loot tables; players out of sight, out of range and in creative; nothing to spawn; the `spawn_mobs`
  and `spawner_blocks_work` rules; peaceful, where monsters never spawn; bare skeletons from the trial chambers' own
  `trial_chamber/ranged/skeleton` config, each holding the bow its spawn setup gives it; bare zombies and husks from
  their `trial_chamber/melee` configs, and 31 more bare zombies; bare spiders from theirs and 30 more, on hard (where a
  spider may get an effect); bare silverfish, cave spiders and breezes; a reward ejected into a block of water walled in
  with glass, rising, splashing back in and sinking; and inline configs with fields that don't read, a list entry that
  doesn't read, values out of their ranges, an unknown registry id, and loot tables named without a namespace (which
  vanilla reads as `minecraft:` and saves with it). Vanilla reads each config field on its own: one that doesn't read
  takes its default, and a list drops its entries that don't. A case's `obsidianKeeps` names the saved fields Obsidian
  keeps where vanilla drops them (a registry id it doesn't have, which may be a data pack's): the replay expects them as
  the case's data had them and compares the rest with vanilla's. A `chamber` case forces the chunks around one far away,
  places `minecraft:trial_chambers` there as `/place structure` does, and records each trial spawner's and vault's id,
  state and saved data as placed, then after three ticks with the spawners' rules overridden, so that they pick their
  spawn data from their registry configs. `ReplayTrialSpawnerReference` runs every trial case in one world, at its own
  chunk, with the probe's players and seeds, the game time it started from and a ticking chunk ticket, and compares
  everything above each tick, giving each item vanilla's id modulo 4 (it picks the ticks a resting item moves on, and
  ids can't match between servers). `TrialChamberDataRoundTrips` loads each chamber block entity, as placed and ticked,
  and each case's `finalSaved` into Obsidian's typed block entity, saves it as a chunk would, and expects vanilla's
  saved data back exactly; each ticked spawner's spawn data must be one its registry config, as Obsidian reads it, can
  pick. What still differs is listed in [the known gaps](known-gaps/trial-spawners.md).

- `block_use.json` (`VanillaBlockUse.ReplayBlockUseReference`) records what using a block does, from
  `Java/BlockUseFixtures.java`. Like the placement probe it runs a dedicated server of its own in a flat world of air,
  and each case uses its main hand's item through `ServerPlayerGameMode.useItemOn`; optional `rayUse` also runs
  `ServerPlayerGameMode.useItem` when use-on passes. The area's chunks are forced, so
  block events run as a tick runs them. A case names its blocks, the clicked face, the item and count, the off hand,
  the game mode and sneaking. It records the result (which decides the swing), the blocks that changed, the hand,
  the entities that appeared, the sounds, level events and block events a second player beside the target received,
  the game events within 16 blocks (with their source), the statistics awarded and the menu opened, and when a menu
  opened, what closing it changed and played. The replay drives `UseItemOnPacket` in one world, with full sky light
  as the capture's open sky has, runs the queued entity actions and the tick's block events, and checks swings from
  the result. The original 92 cases retain their captured bytes. Another 285 cases cover buckets (72), chest
  obstructions (73), lighting (63) and the blocks that hold items (77: flower pots, chiseled bookshelves, decorated
  pots, including ones still waiting for their loot table, lodestone compasses and jukeboxes), including ordered block writes with every flag bit and successful block
  destructions. Fourteen redstone cases do too: opening a single and a double trapped chest powers the dust beside
  it and, through the block below, the dust beside that; clicking a comparator into subtract mode reads a chest
  under a sitting and a standing cat, a command block's `SuccessCount`, an active, a cooling and a calibrated sculk
  sensor's last frequency, a lit copper bulb and a copper golem statue's pose; and a lever rings a bell, flips a
  copper bulb, and extends and retracts a piston, with their sounds and game events. Their ordered writes now
  compare every flag bit directly with vanilla. These cases observe all writes, including positions absent from
  their setup; an unexpected position fails the replay. The older 92 cases compare final block states only. Extending ordered-write checks to those
  cases remains an open follow-up. The replay uses the capture's absolute coordinates: translating plant
  outlines changes their position-dependent offsets and can change a bucket ray hit. It also checks whether
  closing effects exist, rather than comparing them only when both sides happened to open a menu.
  `SpawnEggAmbientSoundMissing` explicitly asserts the sheep spawn egg's missing ambient sound; it fails if the
  sound starts working (see [mob ambient sounds](known-gaps/mob-ambient-sounds.md)). The expected differences of
  the newer cases are named, each pinned to its exact cases, and fail when they disappear (see below).

- `special_blocks.json` (`VanillaSpecialBlocks.ReplaySpecialBlocksReference`) records the special blocks of the
  block interactions plan's phase 6, from `Java/SpecialBlockFixtures.java` (`CaptureFixtures=special_blocks`). Like
  the waxing probe it has a fixture of its own and runs on `BlockUseFixtures.java`'s server, players, recorders and
  write observer by reflection, through `FixtureDumper.RunObservedProbeAsync`. A case without `ticks` is a use,
  recorded as a `block_use` case with `checkWrites` and `checkEffects` plus `userEffects`; with `attack` it is a
  survival player starting to hit the block (`ServerPlayerGameMode.handleBlockBreakAction`), and `randomSeed` seeds
  the level's random first. The 31 use cases open ender chests under stone, glass, slabs, a sitting cat, waterlogged,
  sneaking and as a spectator; open shulker boxes facing each way with stone, slabs, glass, a torch or a sitting cat
  where the lid goes and elsewhere (the lid needs room the way the box faces, and glass blocks it); and teleport the
  dragon egg by a use, a use with an item and an attack in each game mode, each with its own seed. A case with `ticks`
  freezes the game and steps that many whole level ticks; the user is one of the level's players for the case, flying
  so that the server doesn't simulate its fall, reset as a player who just joined, and ticked after the level as its
  connection would be. `use` and `close` open and close a menu. Each tick that did something keeps a checkpoint: the
  writes with their flags, the bystander's sounds (with their block), level events, block events and particles, the
  game events, the effects the user was given, the user's position when it moved, the target's block entity client
  data when it changed (an entity's UUID written as its type) and the entities within 16 blocks with their positions
  and health. The 18 tick cases cover shulker lids pushing an armor stand up and sideways, primed TNT bouncing on the
  open lid's grown collision box, an observer seeing the lid start and stop, an ender chest's opener rechecks;
  conduits with the 16-block ring and the whole 42-block frame built of every kind of frame block, giving Conduit Power and
  hurting a silent drowned, ignoring a dry zombie and staying off without water; and End gateways flashing their beam
  at age 2400, sending armor stands and players to an exact exit and to the safe exit with and without blocks around
  it, doing nothing without an exit, and holding a second armor stand for the cooldown. The replay drives the
  use-item-on and player action packets and whole world ticks in one world of empty chunks and compares every field
  of every tick from the start: a tick the capture left out must have done nothing. Its pinned differences are listed
  in [the known gaps](known-gaps/special-blocks.md).

- `brushing.json` (`VanillaBrushing.ReplayBrushingReference`) records a player brushing, from
  `Java/BrushingFixtures.java` (`CaptureFixtures=brushing`). The probe runs a dedicated server of its own in a flat
  world of air, in a temporary folder it deletes. A case sets up suspicious sand or gravel (or another block) with its
  `lootTable` and `seed` or a `storedItem`, stands the user at `player` (head and last rotation the same) holding a
  brush (`damage`, `handUsed`, `gameMode`), clicks a `face` through `ServerPlayerGameMode.useItemOn` at tick 0, then
  steps `ticks` ticks as a server tick reaches the area: the game time, the due block ticks, the area's entities, then
  the user's held use (`LivingEntity.updatingUsingItem`). `actions` between ticks look or move elsewhere, release the
  use, set a block, choose another hotbar slot or click again. The probe wraps the level's neighbour updater to record
  each write with its flags (`UPDATE_NEIGHBORS` from its neighbour update, the rest from its shape updates; a change
  neither saw has null flags), tracks the user's entity so a bystander three blocks above sees it, and keeps each tick
  that did something: the click's result, the writes, the bystander's sounds (with source, volume and pitch), level
  events and particles, the user's entity events, game events, statistics, advancement criteria
  (`player_generates_container_loot`), the used hand, whether the use goes on, the block entity's saved data when it
  changed, its client update tag when its state was written, and the entities that appeared (items with position and
  motion, falling blocks with their state) or went. The 16 cases cover a full brush of sand from the top and of gravel
  from the north, a stored item, nothing inside, the off hand, releasing then decaying, looking away, moving out of
  reach, the block replaced, a block that isn't brushable, the brush breaking, creative, adventure, a second click
  inside the cooldown, another hotbar slot, and a block that falls after a stroke and breaks where it lands. The
  replay drives the use-item-on packet and the same tick order in a world of nine chunks, and compares every field of
  every kept tick. Two `hit_ground` events Obsidian doesn't send are pinned by case and tick (see [brushing and armor
  stands](known-gaps/brushing-and-armor-stands.md)). Item entities' yaw and sound seeds aren't recorded; dust
  particles are spawned by clients, so the server sends none, which the replay checks.

- `armor_stand_use.json` (`VanillaArmorStandUse.ReplayArmorStandUseReference`) records a player using an armor stand,
  from `Java/ArmorStandFixtures.java` (`CaptureFixtures=armor_stand_use`), on a dedicated server of its own in a
  temporary folder. A case gives the stand's flags (`showArms`, `small`, `marker`, `noBasePlate`, `disabledSlots`) and
  what it is `wearing`, the point `clicked` relative to the stand, and the user's `item`, `count`, `itemName`,
  `handUsed` and `gameMode`; the probe runs what `handleInteract` does once the target is in reach
  (`Player.interactOn`, then the trigger and the swing for a success) and ticks the stand once, which sends its
  equipment. It records the result, the hand, the stand's equipment and saved fields, the bystander's sounds, swings
  and equipment packets, the user's swings, game events, statistics and `completedCriteria`. The 41 cases cover each
  slot picked by height on a normal and a small stand, items going to their own slot, stacks giving one, swaps,
  disabled, removal-locked and placement-locked slots, hands without arms, markers, spectators, creative, adventure,
  the off hand, a named item and a name tag. The replay sends the interact packet and compares everything but the
  result itself, which decides the swing and trigger it compares.

- `waxing_bells_redstone_ore.json` (`VanillaWaxingBellsOre.ReplayWaxingBellsAndRedstoneOreReference`) records
  honeycomb waxing, bell ringing and redstone ore lighting by a use, from `Java/WaxingBellsOreFixtures.java`
  (`CaptureFixtures=waxing_bells_ore`). Its cases take `block_use.json`'s inputs, and the probe runs on
  `BlockUseFixtures.java`'s server, players, recorders and write observer, which it calls by reflection, so that probe
  is unchanged; the source launcher compiles it from the same directory. Every case records what a `block_use` case
  records with `checkWrites` and `checkEffects`, plus `userEffects`: the sounds, level events and block events sent to
  the acting player's own client, in order. Vanilla leaves the user out of the waxing sound and particles its client
  predicts, and sends it the bell's sound and block event. The 114 cases wax each of the 60 waxable blocks with
  non-default properties, both halves of a door and of a double copper chest (the other half takes the wax through its
  shape update), sneaking past and opening a door and trapdoor, creative, adventure, the last honeycomb, the off hand,
  blocks that can't be waxed, and `item_used_on_block`, which vanilla fires before the write and again after it (a
  location check sees the unwaxed block the first time and the waxed one the second). Bells
  are rung on each face of each attachment, above and below the rim, powered, with an item (which isn't placed),
  sneaking, in adventure and spectator, and from the off hand. Redstone ore is used lit and unlit, with nothing, a
  stick, or a block item that can and can't be placed beside it, sneaking, in each game mode and from the off hand.
  The replay drives `UseItemOnPacket` in one world and compares every recorded field from the start, ordered writes
  with every flag bit and swings included; two cases pin the door and trapdoor opening flags (see
  [waxing, bells and redstone ore](known-gaps/waxing-bells-and-redstone-ore.md)).

- `food_and_harvest.json` (`VanillaFoodHarvest.ReplayFoodAndHarvestReference`) records phase 2 batch A's
  123 cake, candle cake, berry, pumpkin, plant-head trim and hive uses, from `Java/FoodHarvestFixtures.java`
  (`CaptureFixtures=food_and_harvest`). It reuses `BlockUseFixtures`' real server, use dispatcher, packet and game
  event recorders and the observed jar's ordered writes. All cases compare every existing observable from the
  start, including every block-write flag bit and unexpected writes. `soundPackets` also checks exact transmitted
  positions, volume, pitch and category (the independent sound-variant seed is not a replay input).
  Additional outputs are `foodAfter`,
  `saturationAfter`, `inventory` (all 41 vanilla inventory slots), `smokey`, and `bees` (occupant count and each bee's
  target/anger state); every case also compares `dropPositions` exactly. Pumpkin cases compare `dropMotion` too. The spectator bystander hears effects
  but cannot be chosen as a bee's target. Players are indexed as entities so nearby-bee targeting runs normally;
  cleanup excludes them. Each case seeds the level random and the four harvest/carve loot streams with
  `randomSeed`, default 1234. It clears seven cells below the target for smoke range/obstruction cases. The fixture
  covers age and hunger boundaries, both berry yield outcomes, all six pumpkin faces, broken shears, offhand use,
  full inventories, creative bottle exchanges, trim criteria before and after the write, occupied and obstructed
  hives, both campfire types at the smoke boundary, bees at and beyond the harvest search box, and nested codec
  predicates with array or singleton-object terms, plus omitted tool/location predicates. `shippedAdvancement`
  reads criteria directly from vanilla's advancement resource; replay verifies those conditions against Obsidian's shipped definition. All recorded fields match without pins
  (see [food and harvest](known-gaps/food-and-harvest.md)). Capture only this fixture with
  `dotnet build Obsidian.AssetGenerator -t:CaptureVanillaScenarios -p:CaptureFixtures=food_and_harvest`;
  `CaptureCases` selects exact `+`-separated names as for `block_use`.

- `cauldrons.json` (`VanillaCauldrons.ReplayCauldronReference`) records using cauldrons, from
  `Java/CauldronFixtures.java` (`CaptureFixtures=cauldrons`), which runs on `BlockUseFixtures.java`'s server, players,
  recorders and write observer by reflection, as the waxing probe does. Its cases take `block_use.json`'s inputs and
  three of their own: `components` and `offhandComponents`, SNBT component patches for each hand's stack (a water
  bottle's potion, dye, banner patterns, a shulker box's contents), and `carried`, further stacks put into inventory
  slots by vanilla's numbers. Every case records what a `block_use` case records with `checkWrites`, `checkEffects`
  and `checkInventory`, plus `userEffects`, both hands (`hand`, `otherHand`) and dropped items, each stack with its
  components. The 95 cases pour each bucket into each kind of cauldron, pour lava and powder snow under water,
  flowing water, a waterlogged slab and lava, fill buckets from full and part-full cauldrons, pour and fill water and
  glass bottles at each level, wash dyed leather and wolf armor, banners with one and two patterns and dyed shulker
  boxes with contents, and hold things the table doesn't know; with stacked hands, a full inventory, the off hand,
  creative mode with and without the result already carried, adventure, spectator, sneaking and criteria. A bucket
  that doesn't fill goes on to its own use (`rayUse`). Cauldrons keep vanilla's quirk of awarding
  `minecraft:used minecraft:air` for the last water bottle poured into a water cauldron. The replay drives
  `UseItemOnPacket` (then `UseItemPacket`, with the capture's exact rotation) in one world and compares every
  recorded field from the start; an empty bucket's own use after the cauldron passes aims with that rotation, so its
  ray passes between the cauldron's legs as vanilla's does. Two cases pin a custom effect bottle's encoding (see
  [cauldrons](known-gaps/cauldrons.md)). `CauldronExchanges` checks what vanilla can't: an
  interrupted or raced exchange neither loses nor duplicates an item or a level, and a busy inventory is waited for
  outside the level's locks.

- `dispenser.json` (`VanillaDispensers.ReplayDispenserReference`) records what a dispenser does with each item, from
  `Java/DispenserFixtures.java` (`CaptureFixtures=dispenser`). Like the block use probe it runs a dedicated server of
  its own in a flat world of air, but frozen and stepped one tick at a time, with random ticks and mob griefing off.
  A case is its input: the dispenser's facing and items, the blocks set up around it without updates, and the mobs
  standing in front (without AI; `tamed` and `canPickUpLoot` set). The probe powers the dispenser with a redstone block
  placed behind it, with every update, and after each of the case's ticks (6 by default; it fires on the fourth)
  records the blocks within 3 of the dispenser that changed since before the redstone block, the dispenser's items,
  the entities within 5 (dropped items summed by item, since item entities merge, or only their ids, or only that
  some dropped, where a case's `drops` says vanilla's are random; primed TNT with its fuse; mobs with their equipment
  and whether they can be sheared), and the sounds (positioned and following an entity, without mobs' ambient
  sounds), level events and particles a player beside the dispenser received and the game events within 16 blocks
  during that tick. The replay builds each case in one world of empty chunks, places the same redstone block and runs
  whole ticks of the level, comparing every field of every tick; game events are seen as they're emitted
  (`AbstractLevel.GameEventQueued`), since the level dispatches them later in the tick. Its mobs are spawned standing
  on their floor. Projectile positions aren't recorded: vanilla draws their spread from each projectile's own random.
  Three cases pin exact output values for their documented gaps, while every other field still compares with vanilla.
  Opt-in `details: true` cases compare full component payloads (an input item's optional `nbt` is its saved stack),
  shulker contents, equipment, rocket state, deterministic sound details/positions, particle positions and velocities.
  `flightMotion` records projectile velocity: the initial comparison permits spread, then subsequent ticks compare
  the captured drag and vertical acceleration against Obsidian's own previous velocity. Only exact random flight
  coordinates, sound seeds, random arrow-hit pitch and TNT's random horizontal impulse are omitted (see
  [dispenser behaviours](known-gaps/dispenser-behaviours.md)).

- `jigsaw_blocks.json` (`VanillaJigsawBlocks.ReplayJigsawBlockReference`) records the 26.3 jigsaw editor through
  `Java/JigsawBlockFixtures.java` (`CaptureFixtures=jigsaw_blocks`). The probe starts a dedicated server in a
  temporary flat air world with seed 12345. Its input pools are installed as a data pack; input templates are
  captured from blocks in that world through vanilla's template manager. It decodes real SetJigsawBlock and
  JigsawGenerate wire bytes, calls the native permission gates, and observes each completed action with the game
  frozen. Other actions reload the entity, use the block's empty-hand hook or ask its placement hook for a state.

  Cases cover fresh and legacy defaults, malformed saved fields, identifier qualification, arbitrary final states,
  unrestricted pool names and priorities, packet joint fallback, creative/operator permissions, wrong and missing
  block entities, negative/zero/ordinary/above-UI-limit levels, keepJigsaws, named-anchor rejection, empty and unknown
  pools, chunk crossings, joint alignment, overlapping selection-priority choices and competing placement-priority
  branches. Checkpoints contain every nonair block and every jigsaw's saved fields/components and custom-only update
  tag, preserving primitive NBT types. The replay compares all cases without pins. Existing jigsaw placement orientation and
  game-master item placement behavior are reused.

  The two `review_` cases additionally observe native FULL-chunk requests through
  `Java/JigsawBlockInstrumentation.java`, applied only to an unsigned temporary jar. Observation surrounds
  Generate, excluding setup and checkpoint reads. `recordChunks` stores the unique requested chunk coordinates.
  Cold-chunk replay makes nonresident setup readable only when its chunk is requested and asserts the exact
  generated set after excluding initially resident chunks. The cases cover waterlogging from a source across
  an unloaded chunk boundary and a sparse 96 by 96 template whose declared box must not generate empty chunks.
  Jigsaw placement uses known-shape flags, skipping the template's final shape and neighbour-update passes.

  Capture only these cases with
  `dotnet build Obsidian.AssetGenerator -t:CaptureVanillaScenarios -p:CaptureFixtures=jigsaw_blocks`.
  `-p:CaptureCases=edit_and_reload+generate_keep_jigsaws` selects exact names. The fixture remains indented CRLF JSON.
  See [jigsaw blocks](known-gaps/jigsaw-blocks.md) for asynchronous placement and inherited worldgen coverage limits.

- `structure_blocks.json` (`VanillaStructureBlocks.ReplayStructureBlockReference`) records structure blocks from
  `Java/StructureBlockFixtures.java` (`CaptureFixtures=structure_blocks`). A dedicated 26.3 server in a temporary
  flat air world handles each case on its server thread. Setup writes use quiet flags; optional `nbt` is loaded
  through vanilla's block entity loader, and `author` applies its placement author. Actions either decode and
  handle a real structure editor packet (`edit`), execute a `command` through vanilla's command dispatcher, or set
  a block with neighbor updates. `validatePath` records 26.3's `TemplatePathFactory` acceptance without opening
  a host file, allowing legal but Windows-unsafe namespace names to be checked. The game is frozen;
  checkpoints observe the completed action without advancing scheduled ticks.

  The 33 cases and 95 checkpoints cover all four modes and actions; signed-byte offset and size clamps,
  integrity bounds, invalid names and file paths, creative/operator rejection, missing saved fields and legacy
  enum defaults, one/multiple/missing/mismatched corners and the inclusive 80-block range; saving air and excluding
  structure voids; a chest/item round trip; LOAD's size-preparation first press; rotations, mirrors, seeded integrity
  and strict placement; nested generated paths, author/cache eviction and disk reload; entities included/excluded;
  and rising-edge SAVE/LOAD/CORNER, including repeated power notifications and LOAD without size preparation.
  The `review_*` cases add portable paths and Windows device names, final neighbor notifications, the command's
  trailing `strict` argument, and unloaded-command rejection. The second review adds strict/non-strict fluid
  reactions, DETECT with a reserved resource name, and namespace path validation. None of these review cases pins
  a difference.

  Checkpoints compare all nonair blocks, each structure block's custom saved tag, other block entities' saved
  data, chat, every generated file's parsed NBT (including DataVersion), item counts and armor stand positions/yaw. Primitive
  NBT values retain type prefixes. `entitySetup` records the initial entity NBT so unmodeled fields start from the
  same vanilla state; UUIDs in template files are deterministic inputs, while loaded entities get new identities.
  The four generic entity-save fields in `entities_included_and_ignored` and the unsupported wire's item count in
  `strict_false` are pinned by exact case, on both sides, as documented in [structure blocks](known-gaps/structure-blocks.md). Other outputs compare from the start.

  Capture only this fixture with
  `dotnet build Obsidian.AssetGenerator -t:CaptureVanillaScenarios -p:CaptureFixtures=structure_blocks`.
  `-p:CaptureCases=packet_clamps+detect_range_boundary` selects exact case names and leaves other cases' values
  untouched. The replay submits packet bytes and drains queued redstone actions without extra game ticks.

- `command_blocks.json` (`VanillaCommandBlocks.ReplayCommandBlockReference`) records command blocks tick by tick,
  from `Java/CommandBlockFixtures.java` (`CaptureFixtures=command_blocks`), on a dedicated server of its own in a flat
  world of air in a temporary folder, frozen and stepped one tick at a time. A case sets up its blocks without
  updates and its command blocks with their `command`, `auto` and `trackOutput`. Fields are set in the order loading
  their data sets them, so an always active repeating block schedules its first tick then. A case can also set game
  `rules` (`command_block_output`, `send_command_feedback`, `command_blocks_work` and
  `max_command_sequence_length`, each back to its default first). Its `actions` run before their tick: a block set
  with every update, or an `edit` that an operator in creative mode sends through vanilla's own
  `handleSetCommandBlock`. After each tick the probe records the area's changed blocks (a comparator and dust read
  `SuccessCount`), and each command block's success count, power, condition, `auto` and `LastOutput` without its
  wall-clock time. It also records the chat the operator received as text: `/say`, operators' `[@: …]` notices and
  the editor's "Command set". After the last tick it records what each block saves (vanilla's `saveCustomOnly`,
  which the editor is sent), with `LastExecution` relative to the game time before the first tick. A second player,
  not an operator, is online for selectors to find after the operator. The 25 cases
  cover:
  - impulse blocks on rising edges, including one powered before it was placed, which waits for an update;
  - commands that succeed, fail and are empty; untracked output; each rule; and Searge's easter egg;
  - `execute as @a run say hi` and `execute as @a if entity @s` with both players online, whose success counts of 2
    a comparator reads, and whose per-branch "Test passed. Count: 1" operators aren't told of;
  - repeating blocks, always active and while powered;
  - chains in order, past an inactive chain block and powered by redstone, conditional chains after a success and a
    failure, the sequence length, and a loop, which ends when it reaches a block that already ran this tick;
  - edits making a repeating block, resetting the success count (which leaves the comparator's output stale, as in
    vanilla), clearing tracked output, making a chain block conditional and turning a repeating block into an
    impulse one.

  The replay sends the edits as `SetCommandBlockPacket` bytes and compares everything from the start. It also
  requires Obsidian's output to start with the time wherever vanilla's does. No difference is pinned; what isn't
  captured is listed in [command blocks](known-gaps/command-blocks.md).

- `projectile_block_hits.json` (`VanillaProjectileHits.ReplayProjectileHitReference`) records projectiles hitting
  blocks, from `Java/ProjectileHitFixtures.java` (`CaptureFixtures=projectile_hits`). Like the block use probe it
  runs a dedicated server of its own in a flat world of air, at easy, with mob griefing off and time, weather and
  spawning stopped. Each case is its input: the blocks set up around the target, the projectile, where it starts
  relative to the target and its motion, whether it burns (`burning`), a trident's `enchantments`, an owner of
  `none`, the egg's `seed`, the potion, the item the owner holds, `thundering`, game `rules` and the `criteria` to
  register for the owner. The probe spawns the projectile, owned by a player, and calls `ServerLevel.tick` the case's
  `ticks` times from one task, so nothing else ticks. After each tick it records under `record` the blocks of the
  area that changed, the signal the cell east of the target receives, the entities of the area (the case's projectile
  as `projectile`, experience orbs by type alone), the sounds, level events and block events a bystander receives,
  the game events, the ordered writes with every flag bit and the blocks destroyed (through `BlockUseInstrumentation`'s
  observed scratch jar), and the criteria and statistics the owner gained; a field with nothing to report is left
  out. The owner and the bystander stand nine blocks away, where experience orbs and dragon's breath don't reach them:
  vanilla's are players the level knows of but not entities of its sections, while the replay's are entities. The
  replay ticks a test server's world the same way and compares every field of every tick, with each known difference
  pinned by case and field ([projectile block hits](known-gaps/projectile-block-hits.md)). A case with `boltSeed`
  and `levelSeed` seeds the lightning bolt its hit calls down, after the tick it appeared in and before its first
  (the bolt's own random, its seed and flashes drawn again, then the level's random its strike draws from): the
  Channeling case, whose bolt's life and copper sparks are otherwise random. The replay seeds them at the same point,
  runs that case with its players as spectators on a ticking chunk ticket (the capture's players aren't in vanilla's
  chunk map, so its storm draws no strike chances) and, like the capture, with random ticks off.
- `shelves.json` (`VanillaShelves.ReplayShelvesReference`) records 26.3's shelves, from `Java/ShelfFixtures.java`
  (`CaptureFixtures=shelves`). Like the waxing probe it takes `block_use.json`'s inputs and runs on
  `BlockUseFixtures.java`'s server, players, recorders and write observer by reflection. A case's `kind` is `use` (the
  default: the hand's item used on the clicked face), `set` (`place` set with every update, which powers, unpowers and
  connects shelves), `hopper` (the hopper at `hopper` runs `pushItemsTick` once) or `break` (the user breaks the
  clicked block); a case may select a hotbar slot (`selected`) and fill hotbar slots (`hotbar`). Every case records
  what a waxing case records, items' components among the entities, `blockEntities` (each setup block entity's saved
  data), `inventory` with `checkInventory` and `comparatorSignal` for a `comparator`. The 70 cases cover putting,
  taking and swapping in each slot, whole stacks, creative, adventure, spectator, the off hand, sneaking, faces that
  pick no slot, a click on a slot's edge (with the float a client sends), spears' silent `use_effects`, comparators
  behind, beside and in front, powered rows of one, two and three swapping with the end of the hotbar, power reaching
  shelves alone, beside powered ones, at a row's ends and middle, past a full row and across woods and facings, hopper
  insertion and extraction, and breaking (with drops and a row letting go). The replay drives the use-item-on packet,
  `SetBlockAsync`, `Hoppers.TickAsync` and a finished dig, and compares every field from the start; three break cases
  pin the shared player break effects ([player break effects](known-gaps/player-break-effects.md)).
- `straw_bed_sleep.json` (`VanillaStrawBeds.ReplayStrawBedSleepReference`) records straw beds and beds over time, from
  `Java/StrawBedFixtures.java` (`CaptureFixtures=straw_beds`), on `BlockUseFixtures.java`'s server in the overworld and
  the nether, with a stone floor and a spectating bystander (who doesn't count towards sleepers). A case sets the time
  of day, its blocks, the user's game mode, standing and respawn point, then runs steps: `use`, `tick` (that many server
  ticks: `ServerLevel.tick`, then the user's `doTick`, as its connection runs it), `leave` (the leave-bed command),
  `time`, `bystanderMode` (changing whether the bystander counts as an active player) and `respawn`
  (`findRespawnPositionAndUseSpawnBlock`). Each step records the blocks, ordered writes and
  destroyed blocks, entities, what the bystander heard, game events, statistics (but those every tick awards), the
  user's own sounds and messages, whether it sleeps, its sleep timer, its position and its respawn point; a respawn
  records whether its block was missing (the world spawn, whose spot is random, is recorded as such). The 22 cases
  cover straw beds slept in from either half, breaking as the night passes, on leaving and as the morning comes, in
  the day, occupied, obstructed, too far, in creative, without their other half, keeping an earlier spawn point, as
  plain and forced respawn points, breaking on use in the nether, and sleep-status messages when the active-player
  count changes, with beds for comparison. The replay ticks the test world and the user, confirms the user's teleports as its client would, and compares every step; a sleeper's
  position while it lies through ticks is its own physics' and isn't compared, and one case pins the bounce vanilla's
  player physics plays on a bed ([26.3 blocks](known-gaps/26-3-blocks.md)).
- `golden_dandelions.json` (`VanillaGoldenDandelions.ReplayGoldenDandelionReference`) records golden dandelions locking
  young mobs' age, from `Java/GoldenDandelionFixtures.java` (`CaptureFixtures=golden_dandelions`), on
  `BlockUseFixtures.java`'s server over a stone floor. A case spawns its `entity` (a baby unless `baby` is false) with
  `age` and `ageLocked` set as a save loads them, and gives the user its hands; steps are `interact`
  (`Player.interactOn`), `tick` (the mob's own ticks), `eatGrass` (a sheep's grass meal) and `item` (changing
  the main hand). `owned` tames a pet for the user before the steps. Each step records an interaction's result and
  hand, the bystander's sounds (`id source volume pitch`) and age particles (`pause_mob_growth`, `reset_mob_growth`,
  `happy_villager`), game events, statistics and the mob's type with its saved `Age`, `ForcedAge`, `AgeLocked` and
  `PersistenceRequired`, plus `GotFish` and `Sitting` where applicable. The 32 cases lock and unlock cows, sheep,
  horses, llamas, camels, pandas, axolotls, chickens and tadpoles, refuse adults, creative's kept dandelion, the off hand, the last dandelion, the 40-tick cooldown,
  locked growth, locked feeding, grass meals, dolphins taking fish, owned baby pets before their sitting fallback,
  sniffers' initial and reset ages, and the mobs that can't be locked. The replay sends the interact packet and ticks the
  mob; tick steps compare the particles and the mob only, since ambient sounds and steps are chance. Three cases pin
  mob behaviour outside the age lock ([26.3 blocks](known-gaps/26-3-blocks.md)).
- `turtle_eggs.json` (`VanillaTurtleEggs.ReplayTurtleEggReference`) records vanilla's turtle eggs, from
  `Java/HatchingFixtures.java` (`CaptureFixtures=turtle_eggs`). Each case is its input: the blocks of a small block
  view (air elsewhere), the origin, a seed, the overworld clock's time and the dimension, and either a random tick or
  a state to `place` with every update. The probe builds the level's environment attributes from the dimension
  type's own attributes and its timelines at that time (no biome or weather layers), uses a legacy random of the seed
  as both the tick's and the level's random, and runs each write's `onPlace` as a chunk does, then its neighbour
  notifications (with `UPDATE_NEIGHBORS`) and shape updates. It records the draws, the writes, the ticks scheduled, the sounds (without their seed), level events, game events, the entities added
  (position, yaw, age, home) and the final blocks. The cases cover cracking on each block of `#sand`, hatching one and
  four eggs, eggs on dirt and sandstone, the hatch window's edges, a later day, chance cracks outside the window and
  in the nether, and placing on and off sand. `chances` samples `gameplay/turtle_egg_hatch_chance` by dimension and
  time. The replay runs every case in one world, moved along x, through the random-tick dispatch or a block change,
  and compares everything recorded but the game events, which no client sees; the writes in order with every flag,
  as the level stores them (`LevelFluids.BlockStored`).

- `frogspawn.json` (`VanillaFrogspawn.ReplayFrogspawnReference`) records vanilla's frogspawn, from the same probe
  (`CaptureFixtures=frogspawn`). A case either places frogspawn with every update, which schedules its hatch with a
  draw of the level's random, or runs its scheduled tick (`tick`), which breaks it, then on a water source (or a
  waterlogged block) plays its sound and hatches two to five tadpoles at drawn offsets and yaws. The cases cover
  placing on water, stone and a waterlogged slab, hatching each number of tadpoles, and dying on flowing and falling
  water, stone and ice. The replay places through a block change and ticks through the level's scheduled-tick
  dispatch, in one world, and compares the draws, the writes in order with their flags, blocks, ticks, sounds, level
  events and tadpoles.

- `growing_plant_ticks.json` (`VanillaGrowingPlantTicks.ReplayGrowingPlantTickReference`) records vanilla's
  `randomTick` of growing plants and saplings, bone meal on plants, and the shape updates of kelp and the vines, from
  `Java/GrowingPlantTickFixtures.java` (`CaptureFixtures=growing_plant_ticks`). Each case is its input: the blocks of
  a small block view (air elsewhere), an optional ticked origin, optional actions after the tick (a state set with
  `UPDATE_ALL`, or a block removed), a seed, and optionally the raw light everywhere (`light`) and the `spread_vines`
  rule (`spreadVines`). The probe ticks the origin only if its state randomly ticks, with a legacy random of the seed
  as both the tick's and the level's random. It records whether the state ticks, every draw with its bound and result
  (a body turning back into a head draws its age), the ordered writes with their flags (neighbour shape updates run,
  so an old head turning into its body is one), the block and fluid ticks scheduled with their delays, and the final
  state of every position it set up or wrote. The cases cover kelp and the cave, weeping and twisting vines, melon and
  pumpkin stems, wall vines and the pitcher crop: growing, a missed draw, being blocked, the last age, light, the
  build height limits, each way a vine spreads, a tip broken off after growing, a head growing into a one-block gap
  below its plant, and support placed or removed under a head. A `bonemeal` case uses bone meal on the origin
  instead, as `BoneMealItem.growCrop` does, and records whether it took (`valid`). The probe's feature registry holds
  a stand-in for every feature in the jar, which records where it's placed (`placed`) and succeeds unless the case's
  `features` says otherwise; a huge mushroom's stand-in has its foliage radius, but no stand-in is a tree, so a
  sapling's trunk room reads 0. The eighteen `bonemealTargetOnly` cases instead retain real vanilla tree features and
  capture only `isValidBonemealTarget`: the native minimum trunk height boundary and the block immediately below it,
  for seven sapling growers and both azaleas. Tree placement remains covered by the worldgen replays. Case selection
  is supported with `CaptureCases` so adding these does not re-record the existing cases.
  The other cases cover saplings growing on random ticks and with bone meal (26.3's weighted
  growers: oak, birch, spruce and jungle squares, dark and pale oak alone and in squares, cherry, the poplar's three
  trees, the azalea and the mangrove propagule, near flowers and with the tree failing), and bone meal on stems, the
  pitcher crop, sweet berries, cocoa, kelp and the vines (heads and bodies), rooted dirt, mangrove leaves, netherrack,
  nylium, fungi, mushrooms (near the build limit too) and moss. The replay builds each case in a fresh world with the
  recording random as the level's, dispatches the state as `AbstractLevel.TickChunkBlocks` does (its
  `isRandomlyTicking`, then its generated owner), runs the actions, and compares the draws, the ordered writes and
  their neighbour, client and known-shape flags, the features asked for, the final blocks, that nothing else in the
  chunk around them changed, and the ticks pending in the chunk with their delays. The replay lights the area around
  the case with the probe's one brightness, and records features through the level's `GrowthFeatures`. Six cases list exactly where the block notification pipeline
  still parts from vanilla (see
  [reactions to block updates](known-gaps/vanilla-blocks-reactions-to-block-updates.md)).

- `melting_weather.json` (`VanillaMeltingWeather.ReplayMeltingAndWeatherReference`) records ice, frosted ice and
  snow layers melting and the chunk tick's precipitation pass, from `Java/MeltingWeatherFixtures.java`. The probe runs
  a dedicated server of its own with the game frozen. Cases use a normal overworld (sea level 63), or a flat
  overworld (`generator: flat`, sea level -63); the driver groups them into separate server runs. Each case fills the nine chunks around chunk (0, 0) with its biome and blocks, waits for vanilla's
  light engine and records the light the behaviour reads, which the replay writes into its chunks as input rather
  than relighting. `random_tick`, `tick` and `place` cases run one block's random tick, scheduled tick or placement
  with the level random seeded; `precipitation` cases run `ServerLevel.tickChunk` on chunk (0, 0) a number of times
  with the level random and `randValue` set, over layers tiled across the nine chunks. Each records the blocks that
  changed, the block and fluid ticks scheduled with their delays, the next random draw and, for precipitation, the
  position sequence afterwards. The replay drives Obsidian's random-tick binding, `RunScheduledTick`, a block write
  and `TickRandomBlocks` on the case's level with a player in chunk (0, 0), the only chunk whose neighbours are all
  loaded. Sparse frost cases capture immediate neighbour collapse, including removing an end of a trail. A
  `biomeBorder` selects the other biome at or above a quart coordinate on x, y or z; `biomeSamples` records native
  full-resolution lookups with `biomeSeed`, including all four horizontal chunk borders. Entity cases install
  armor stands without ticking them and record `entityPositions` after snow grows; standing and edge-overlapping
  entities rise, while those above or outside the new collision volume stay put. The replay also checks client
  position correction in one focused Obsidian packet test.

- `furnace_results.json` (`VanillaFurnaceResults.ReplayFurnaceResultReference`) records what vanilla's furnaces,
  blast furnaces and smokers give out, from `Java/FurnaceFixtures.java` (`CaptureFixtures=furnace_results`). Each case
  is its input: the machine, the recipes it cooked and how often, the recipes the player already knows, the
  `limited_crafting` rule, a seed for the level's random and whether a player takes the result
  (`awardUsedRecipesAndPopExperience`) or the machine is broken (`preRemoveSideEffects`). The probe decodes the
  recipes from the vanilla data pack and gives the player vanilla's recipe book; it records the recipes awarded, those
  the book added, the criterion triggers fired, the recipes `recipe_crafted` fired for, the orbs, the draws and how
  many recipes the machine still holds. A machine walks its recipes in a hash order, so lists are sorted and cases
  with several recipes give at most one a fractional experience. The replay clicks each take case's result as a
  client does, then lets the player leave, which gives them what the take queued, and removes each break case's
  machine, with the case's seed as the level's cooking random. It compares the recipes recorded as known, the
  `recipe_unlocked` and `recipe_crafted` triggers (through advancements it adds for each recipe), the orbs spawned,
  what the machine still holds, the bonus points' draws and the level random's draws. Where Obsidian knowingly
  draws differently (see [workstation details](known-gaps/workstation-details.md)), the replay asserts the
  difference by name, pinned to what Obsidian draws, so that it fails once the difference goes.

- `block_contact_scenarios.json` (`VanillaBlockContact.ScenariosMatchVanilla`) records entities touching pressure
  plates and tripwires, from `ScenarioContactCaptures.cs` over RCON like the redstone scenarios
  (`CaptureFixtures=block_contact`). It is its own fixture, not more redstone scenarios, because its entities are
  inputs the redstone fixture can't state (a type, NoAI and NoGravity, an item's stack, a teleport each tick, removal
  and death) and its checkpoints record where each entity is as well as the blocks. A scenario lists its box, its setup
  and its entity events: `summon` (with `type`, `pos`, and `item`, `noAi`, `noGravity` or `motion`), `move` (a
  teleport), `remove` (moved below the world and killed, so it leaves at once) and `kill` (a mob dies as usual,
  keeping its place for its death animation). The cases cover every kind of plate (wooden, stone, light and heavy
  weighted) with items, armor stands, pigs and husks put on, lowered onto, slid onto and walked across them, two
  entities arriving on consecutive ticks and leaving apart, a dying pig, one entity on two plates, entities that never
  touch blocks (a marker, a display, an interaction and an area effect cloud, which a plate still counts), and
  tripwires with and without hooks, entered from the side and from above, with an entity present at the recheck.
  Entities that move do so by teleports with gravity off, so the replay tests contact and not movement physics, which
  differs today: Obsidian's items fall a tick late and slide too far, its armor stands don't move, and its NoAI mobs
  fall, where vanilla's float.
  The replay runs every scenario in one test server's world, each in its own box with a player high above it, spawns
  the same entities, runs each event before its tick and compares the blocks and the entities' positions every tick.
- `block_change_packets.json` (`VanillaBlockChangePackets`) records the block and biome packets a vanilla client
  receives, in order: block updates, section updates (with their body's bytes), block events, chunk biome updates
  (`chunks_biomes`, with each chunk's position and biome data bytes) and prediction acknowledgements. It comes from
  `ScenarioPacketCaptures.cs` (`CaptureFixtures=block_change_packets`). A headless client (`ScenarioClient.cs`) logs
  in to the scenario server, which runs frozen and steps a tick at a time. A case lists quiet fills, a held item, its
  actions (a live `/setblock` or `/fillbiome`, or the client using an item on a block or starting to break one, with
  the prediction sequence the action names) and how many ticks it runs. A segment records what the client received
  after each step and after each tick's actions, up to the next server tick, and an actions segment with a
  `/fillbiome` also records what the command said back (`feedback`). The client marks ticks with acknowledged item
  uses whose sequences start at 1000000; these aren't recorded. The cases are a dust line toggled, a piston push, a
  note block, a place and a break, water spreading in two sections in one tick, and `/fillbiome` filling one chunk,
  filling four chunks across their borders, replacing by a biome tag and by a biome (and changing nothing), and
  failing on a volume too big, an unloaded position and one out of the world. Biome changes stay in the world for
  the later cases, so the `fillbiome_*` cases are recorded together, in order. The replay pauses Obsidian's server,
  the analog of a frozen game, gives its chunks the void world's biomes (each section's palette plains, then
  the_void), runs `/fillbiome` through Obsidian's command, and drives a paused turn of the tick loop after each step
  and action. Re-record with
  `dotnet build Obsidian.AssetGenerator -t:CaptureVanillaScenarios -p:CaptureFixtures=block_change_packets`, or
  only the biome cases with
  `-p:CaptureCases=fillbiome_one_chunk+fillbiome_across_chunks+fillbiome_replace+fillbiome_failures`.

Each file's `_notes` describes exactly how it was recorded, and `version` names the vanilla version; the tests check it
against the version Obsidian implements.

`VanillaSulfurBlocks.ReplayCapturedScenarioFixture` and `ReplayCapturedProbeFixture` each report one test for
their entire fixture. The probe replay includes projectile state and seeded release cases for all three projectile
types, plus both shape-update paths. Each replay collects case-labelled failures and asserts once after all cases
have run. Obsidian-only countdown, packet and projectile save/load checks use three small tables, each in one test.

## Re-recording

```sh
dotnet build Obsidian.AssetGenerator -t:CaptureVanillaScenarios
dotnet build Obsidian.AssetGenerator -t:CaptureVanillaScenarios -p:CaptureFixtures=redstone+daylight

dotnet build Obsidian.AssetGenerator -t:CaptureVanillaScenarios -p:CaptureFixtures=sulfur

dotnet build Obsidian.AssetGenerator -t:CaptureVanillaScenarios -p:CaptureFixtures=more_blocks

dotnet build Obsidian.AssetGenerator -t:CaptureVanillaScenarios -p:CaptureFixtures=structure_pieces

dotnet build Obsidian.AssetGenerator -t:CaptureVanillaScenarios -p:CaptureFixtures=heightmaps

dotnet build Obsidian.AssetGenerator -t:CaptureVanillaScenarios -p:CaptureFixtures=placement

dotnet build Obsidian.AssetGenerator -t:CaptureVanillaScenarios -p:CaptureFixtures=fire

dotnet build Obsidian.AssetGenerator -t:CaptureVanillaScenarios -p:CaptureFixtures=ticking_blocks

dotnet build Obsidian.AssetGenerator -t:CaptureVanillaScenarios -p:CaptureFixtures=block_use

dotnet build Obsidian.AssetGenerator -t:CaptureVanillaScenarios -p:CaptureFixtures=waxing_bells_ore
dotnet build Obsidian.AssetGenerator -t:CaptureVanillaScenarios -p:CaptureFixtures=projectile_hits

dotnet build Obsidian.AssetGenerator -t:CaptureVanillaScenarios -p:CaptureFixtures=dispenser
dotnet build Obsidian.AssetGenerator -t:CaptureVanillaScenarios -p:CaptureFixtures=cauldrons

dotnet build Obsidian.AssetGenerator -t:CaptureVanillaScenarios -p:CaptureFixtures=shelves

dotnet build Obsidian.AssetGenerator -t:CaptureVanillaScenarios -p:CaptureFixtures=straw_beds

dotnet build Obsidian.AssetGenerator -t:CaptureVanillaScenarios -p:CaptureFixtures=golden_dandelions

dotnet build Obsidian.AssetGenerator -t:CaptureVanillaScenarios -p:CaptureFixtures=eyeblossom_ghast_portal

dotnet build Obsidian.AssetGenerator -t:CaptureVanillaScenarios -p:CaptureFixtures=brushing

dotnet build Obsidian.AssetGenerator -t:CaptureVanillaScenarios -p:CaptureFixtures=armor_stand_use

dotnet build Obsidian.AssetGenerator -t:CaptureVanillaScenarios -p:CaptureFixtures=turtle_eggs

dotnet build Obsidian.AssetGenerator -t:CaptureVanillaScenarios -p:CaptureFixtures=frogspawn

dotnet build Obsidian.AssetGenerator -t:CaptureVanillaScenarios -p:CaptureFixtures=growing_plant_ticks

dotnet build Obsidian.AssetGenerator -t:CaptureVanillaScenarios -p:CaptureFixtures=melting_weather

dotnet build Obsidian.AssetGenerator -t:CaptureVanillaScenarios -p:CaptureFixtures=furnace_results

dotnet build Obsidian.AssetGenerator -t:CaptureVanillaScenarios -p:CaptureFixtures=block_contact

dotnet build Obsidian.AssetGenerator -t:CaptureVanillaScenarios -p:CaptureFixtures=lightning

dotnet build Obsidian.AssetGenerator -t:CaptureVanillaScenarios -p:CaptureFixtures=trial_spawners

dotnet build Obsidian.AssetGenerator -t:CaptureVanillaScenarios -p:CaptureFixtures=special_blocks

dotnet build Obsidian.AssetGenerator -t:CaptureVanillaScenarios -p:CaptureFixtures=sulfur -p:CaptureCases=spike_shatters_after_falling+review_spike_pending_fall_keeps_frustum
```

This uses the server of the Minecraft version `Obsidian.csproj` targets, from the shared vanilla cache (see
[vanilla captures](vanilla-captures.md#the-vanilla-cache)), and needs Java 25. The sulfur capture takes about 30 seconds.
To add a scenario, add its definition with placeholder checkpoints (the redstone capture records as many ticks as the
scenario has checkpoints) and capture again; the tests pick it up.

For redstone, `CaptureCases` accepts exact `+`-separated scenario names and records only those; the other
scenarios keep what they hold.

`review_retraction_notifies_base_neighbours` covers the moving base's immediate neighbour notification: a
quasi-connected piston extends in tick 1. `review_compare_mode_same_output_notifies_front` in `block_use.json`
covers a compare-mode click with unchanged output waking the piston beyond its front support. The block-use
replay compares their writes with vanilla's exact flags; no `RedstoneWriteFlags` pins remain.

`calibrated_sensor_frequency_table` records `VibrationSystem.getGameEventFrequency` for the entire game-event
registry, plus native calibrated-sensor acceptance of landings, bounces, deaths and sensor clicks at matching
and mismatching filters. The replay checks every event Obsidian exposes and the captured acceptance cases.
The two `lever_*_piston` cases also opt into seeded pitch, sound packet seed and next level-random checks for
both extension and retraction. `CaptureCases` can refresh each of these cases independently.

`block_contact` is captured only when named. Its original 16 RCON scenarios take about 15 seconds each. A scenario
gives its number of `ticks` and starts with empty `checkpoints`; `CaptureCases` records only the exact names supplied,
and the other cases keep their recordings.

The 185 `contactMoves` scenarios use `Java/BlockContactFixtures.java` on a real dedicated server, with the same
scratch-only block-write instrumentation as block uses. They drive native `Entity.move` and
`applyEffectsFromBlocks` with controlled velocities: falls, stationary contacts, walking and external pushes.
This boundary exercises native collision, fall accounting, restitution and block hooks without AI or travel forces.
Each case has a seeded level random and each living entity an `entitySeed`; `noGravity` also controls native
restitution's gravity compensation. Inputs may set initial `fallDistance`, equipment, effects, age and health.
`jumpBoost` supplies an amplifier (zero for Jump Boost I), and a tick event's `removeJumpBoost` names the entity
whose effect is removed before movement. `recordSafeFallDistance: true` also records the living entity's effective
safe-fall-distance attribute at every checkpoint, including checkpoint zero. The review cases cover water at impact,
water crossed before a dry landing, fluid touching only the body's edge, slime and bed support outside the centre,
and Jump Boost I, II, a control fall and effect removal.

The stand fire cases opt into `tickFire: true`, which calls native `Entity.baseTick` before each controlled move
and records the shared burning flag separately from remaining fire ticks. They cover periodic burn damage, break
and equipment drops away from the campfire, natural expiry and burn damage despite an active Fire Resistance effect.
`recordFreeze: true` records frozen ticks to check deferred snow melting and the pre-pass fire/freeze sound snapshot.
A summon's `equipment` object maps vanilla slot names to item ids, allowing break cases to check every held/worn drop.
`recordFireResistance: true` also checks the effect is present, including on stands. `blockDrops: false` disables
`block_drops`; suppressed stand drops still consume their three level-random location draws. `raining: true` supplies
open-sky rain for the stand burn cases: damage can break the stand before rain extinguishes it, and a surviving
stand clears its counter before its shared Burning flag updates on the next base tick.

A setup placement's `items` array fills its container with slot/id/count entries. `recordContainers: true` records
all setup containers, and `tickHoppers: true` runs native hopper ticks after the controlled entity contacts.
`review_hopper_contact_before_chest_pull` compares the item pickup and chest contents across that phase ordering.

A summon's `feet` puts an item in a living entity's feet slot (leather boots for powder snow), and `sneaking` holds
its shift key down. A tick event's `jump` runs the named entity's `jumpFromGround` before movement. A summon of
`minecraft:player` makes a player without a client (its packets are kept, like the watcher's) that plates and
tripwires find, with `pose` naming its vanilla `Pose` (`STANDING`, `CROUCHING`, `SWIMMING`, `SLEEPING`); the replay
joins a test player in that pose. The probe never ticks its entities, so their `oldPosition` stays where they were
summoned; the replay sets the same start position. The `speed_*`, `jump_*`, `cobweb_*`, `berry_bush_*`,
`powder_snow_*`, `scaffolding_*`, `slime_step_*` and `pose_*` cases cover block speed and jump factors (from the block
an entity is in and the one below its support), being stuck in cobwebs, berry bushes and powder snow, berry bush
damage, powder snow and scaffolding collision for the entity moving, slime's step damping, and posed player boxes on
tripwires and plates. Their boxes are one row of three cells, the smallest that holds each setup.

`stationaryPlayer: true` skips movement entirely so that it cannot hide a stale stored bounding box. An
`updatePose` event names a player, sets its `sneaking` flag and asks vanilla to choose its pose; `tickAir: true`
also runs its base tick (the replay runs the player's ordinary tick). These cases record and compare pose,
both box corners, eye position, the swimming flag and air supply alongside the usual observations. The replay
checks both the stored and current box, and both eye-position readers. `pose_stationary_crouch_stand` checks
shrinking and growing without movement. `pose_stationary_auto_crawl_water` checks a non-swimming player forced
to crawl beneath a ceiling in water: air drops to 299 and then 298 at the crawling eye height.

From checkpoint zero onwards, the replay compares every recorded block, position, velocity, fall distance,
grounded flag, health and last accepted damage type; ordered block writes with their exact flags; unexpected
writes anywhere; drops; sounds in order with category, position, volume and pitch; level events, block events and
game events. It also compares the next level random integer after each case. Sound playback seeds come from an
independent generator and are not recorded. The initial 16 cases retain their original block/position checkpoints.
`VanillaBlockContact.ScenariosMatchVanilla` collects all failures across both kinds of case in one test.

The 51 `inside_*` cases add cactus, lit campfires, honey sliding, hopper inside pickup, dripleaf tilting,
stepped-on shriekers and powder snow's fire/particle effects. `recordInside: true` adds removal, remaining fire,
item counts, vehicle damage, hopper slots, entity events and the next entity random integer. Particle packets
record identifier, position, spread, per-axis speed, count, randomization and limiter flags. Honey's entity event
53 is observed at vanilla's broadcast call, since these controlled moves do not tick network entity tracking.
`scheduledTicks: true` advances the native block scheduler before movement, without ticking AI or travel.
Events can `setBlock` with normal updates, `move` to a controlled position, or `remove` an entity. Summons can
set `fireTicks`, `silent`, item `count` and player `gameMode`; spectators have the physics flag their real tick sets.
The player's negative fire holdoff is pinned by six exact case names in the replay; see
[contact gaps](known-gaps/stepped-and-fallen-on-contacts.md). Every other observation compares from checkpoint zero.

For example, to record only a changed contact case:

```sh
dotnet build Obsidian.AssetGenerator -t:CaptureVanillaScenarios -p:CaptureFixtures=block_contact -p:CaptureCases=egg_step_stationary_later_tick
```

For sulfur, `CaptureCases` accepts exact scenario names separated by `+`. It replaces only those cases' checkpoints
and skips the Java probes. Other scenarios retain their stored absolute times and are replayed independently.
`SulfurFixtures.java` also accepts an optional second argument of exact `+`-separated probe names, when run directly
with the vanilla server and libraries on the classpath, to re-record only new or changed Java cases.

For `fire`, `CaptureCases` accepts exact `+`-separated case names in `fire_ticks.json` and records only those
cases' runs; the others keep theirs.

For `ticking_blocks`, `CaptureCases` accepts exact `+`-separated names and records only those Java cases. For example,
`dotnet build Obsidian.AssetGenerator -t:CaptureVanillaScenarios -p:CaptureFixtures=ticking_blocks -p:CaptureCases=review_dripstone_mud_in_nether`.
Append new inputs, select only their names, and verify existing case text is unchanged. The Java probe accepts the
same selection as its second argument when run directly with the cached server and libraries on its classpath.
`scheduled` records scheduling attempts: the first request per position/type remains pending, even when later
attempts use another delay. The pending-coral case records delays 85 and 88, but only the first is pending.

For `dispenser`, `CaptureCases` accepts exact `+`-separated names in `dispenser.json` and records only those cases;
the others keep theirs. Add a case with empty `checkpoints` and capture it on its own. The whole capture takes about
20 seconds after the server starts.

For `lightning`, `CaptureCases` accepts exact `+`-separated names in `lightning_bolts.json` and records only those
cases; the others keep theirs. Every case takes well under a second after the server starts. The probe needs the block
use probe's observed copy of the jar, which the capture builds first.

For `trial_spawners`, `CaptureCases` accepts exact `+`-separated names in `trial_spawners.json` and records only
those cases; the others keep theirs. The whole capture takes about ten seconds after the server starts. Capture them
all together: rewards roll from the world's random sequences, which go on from case to case, so a case captured alone
rolls from a sequence the replay doesn't reach. A case's
`checkpoints`, `startTime`, `finalSaved`, its players' `uuid` and a chamber's `blockEntities` are what the probe
writes; the rest is its input. The probe needs the block use probe's observed copy of the jar, which the capture
builds first.

For `special_blocks`, `CaptureCases` accepts exact `+`-separated names in `special_blocks.json` and records only those
cases; the others keep theirs. The whole capture takes about 15 seconds, on the block use probe's observed copy of the
jar.

For `eyeblossom_ghast_portal`, `CaptureCases` accepts exact `+`-separated names in
`eyeblossom_ghast_portal_ticks.json` and records only those cases; the others keep theirs. The capture takes about ten
seconds.

For `brushing` and `armor_stand_use`, `CaptureCases` accepts exact `+`-separated case names and records only those;
the others keep theirs. Each capture takes about ten seconds after its server starts. Their probes write their worlds
to a temporary folder outside the checkout and delete it.

For `more_blocks`, `CaptureCases` accepts exact `+`-separated names in `more_blocks.json` and re-records only those
Java probes. No RCON server is started and no other fixture is changed. Its source and the reusable runtime
instrument dumper are separate so editing these probes does not regenerate unrelated assets.

The `placement` capture takes about 10 seconds after the server starts and re-records every item; to add a context,
add it to `contexts` and capture again. For `block_use`, add inputs to `cases` and use `CaptureCases` with exact
`+`-separated names to record only the added cases. A setup's `text` seeds both sign faces, and `handUsed: offhand`
selects the other hand. An optional `randomSeed` seeds the level random immediately before use; the failed-growth
case verifies that a valid bone-meal target consumes the item even when its growth chance fails. Optional checks
record sign text flags and editor, attack charge after a started and a refused swing, explicit and periodic
container close sources, and awarded advancement criteria.

Further optional inputs, for blocks that hold items, are recorded after everything else and change nothing the other
cases record. A setup placement's `nbt` loads that block entity data (SNBT without the id and position) as a chunk
load would, telling no comparator. `checkBlockEntity` records the clicked block entity's saved data, as a chunk saves
it without its position, as `blockEntity`. `comparator` names a comparator's offset from the setup: once the use is
recorded, its pending tick runs and its output is recorded as `comparatorSignal`, which shows both that it heard of
the change and what it read. `breakAfterUse` makes the user break the clicked block afterwards with what they hold,
and records under `broken` what changed, the entities around (with their items' components), what the bystander
heard and the game events and statistics. The replay compares all of them: SNBT is compared as Obsidian writes the
same NBT, the comparator's tick runs by ticking the level's scheduled ticks twice, and a break goes through a
finished dig. The fixture lists
location predicate terms in Obsidian's existing format; the probe converts them to 26.3's `all_of` and `match_block`
encoding before registering them with vanilla's advancement system.
Criteria without a location predicate, including `filled_bucket` with item predicates, are registered unchanged.
The pickup cases check both an unconditional criterion and the filled item's predicate: vanilla checks its
temporary result after inventory insertion, which can have emptied that stack even though the inventory received it.

New `block_use` probe inputs are optional, so existing cases record exactly their earlier fields:

- `player: [x, y, z, yaw, pitch]` overrides the actor's standing position and aim for that case. `rayUse: true`
  records `useOnResult`, then uses the item from its own POV when that result allows it. This follows the client's
  use-on/item-use dispatch for a block hit; a client looking only at a fluid source sends the item-use packet
  directly. Water and lava buckets ignore the earlier use-on destination. Powder snow buckets are block items.
- `dimension: "minecraft:the_nether"` uses the real Nether level and its environment attributes, with that area's
  chunks forced too. This captures water evaporation, its eight large-smoke particles, bucket cost and absence
  of a fluid-place game event.
- `cats: [{"offset": [0, 1, 0], "sitting": true}]` adds a cat before the snapshot. Sitting and standing cats are
  varied independently of conducting blocks and of either double-chest half.
- `checkInventory: true` records all 36 storage slots in vanilla slot order, each stack followed by the components
  it changes from its item's as SNBT, with a lodestone tracker's target relative to the target (compared as Obsidian
  writes the same NBT). `fullInventory: true` fills every storage slot except the hand with stone. Every case starts
  with nothing in its inventory but its hands. The replay compares storage, the hand and dropped entities together.
- `checkEffects: true` records server particle packet types and counts, and each sound's position and volume
  alongside the existing sounds, level events, game events and statistics. The replay compares every added field.
  Candle smoke comes from client-local particles; campfire shovel dousing sends level event 1009. Neither sends
  a server particle packet. Random sound pitches are not fixture fields.
- `checkWrites: true` records ordered `writes` (offset, state, all integer flag bits) and `destroyed` blocks
  (offset, previous state, drops requested), from use through the block-event drain. The capture adds observation
  callbacks to `LevelChunk` storage and successful `Level.destroyBlock` returns in an unsigned scratch copy of the
  vanilla jar; the cached jar stays untouched. The observer does not replace block behavior or filter positions.
  The replay uses `LevelFluids.BlockStored` and `AbstractLevel.BlockDestroyed` for the matching observations.

For example, after adding a case, run
`dotnet build Obsidian.AssetGenerator -t:CaptureVanillaScenarios -p:CaptureFixtures=block_use -p:CaptureCases=bucket_water_evaporates`.
Select only added or deliberately changed cases, preserve existing line endings, and verify the original case
text is unchanged. Drops are checked with deterministic sapling and torch cases; grass's random seed loot is
not used as a fixed drop reference.

For `waxing_bells_ore`, `CaptureCases` likewise takes exact `+`-separated names in
`waxing_bells_redstone_ore.json` and records only those cases; the others keep what they hold.

For `cauldrons`, `CaptureCases` likewise takes exact `+`-separated names in `cauldrons.json`. The capture takes about
15 seconds.

For `projectile_hits`, `CaptureCases` accepts exact `+`-separated names in `projectile_block_hits.json` and records
only those cases; the others keep theirs. The capture takes about 15 seconds after the server starts.

For `shelves`, `straw_beds` and `golden_dandelions`, `CaptureCases` likewise takes exact `+`-separated names in
`shelves.json`, `straw_bed_sleep.json` and `golden_dandelions.json` and records only those cases. Each capture takes
about 15 seconds after the server starts.

The `turtle_eggs` and `frogspawn` captures run no server and re-record every case. To add one, add a case with its
`name`, `seed`, `origin` and `setup` (and `time`, `dimension`, `place` or `tick`) and capture again; pick a seed whose
first draw takes the branch the case is about. The `furnace_results` capture also runs no server and re-records every
case.

The `growing_plant_ticks` capture runs no server and re-records every case. To add one, add a case with its `name`,
`seed`, `setup` and an `origin` or `actions`, and capture again; pick a seed whose first draws take the branch the case
is about.

For `melting_weather`, `CaptureCases` accepts exact `+`-separated case names and records only those, leaving the
other cases unchanged. For example, add a case's inputs to `cases` and capture it with
`-p:CaptureFixtures=melting_weather -p:CaptureCases=review_frosted_pair_collapses`. Each generator group takes
about 10-20 seconds after the driver builds; it does not run other fixture captures.

A `structure_pieces` case with `captureReferences: true` also records `referenceChunks`: the saved
`structures.References` from vanilla's chunk serializer at STRUCTURE_REFERENCES, across its bounding box plus
one chunk of border. `VanillaStructureSaves.GeneratedChunksSaveVanillaReferences` compares generated chunk saves
with those compounds, including empty border chunks and packed start positions at negative coordinates.

For `structure_pieces`, `CaptureCases` accepts exact `+`-separated case names and re-records only those starts. The
capture takes about 15 seconds after the server starts. `StructurePieceFixtures.java` is an asset input like the
other dumpers, so editing it regenerates the assets once.

The underlying command is `Obsidian.AssetGenerator capture-scenarios <minecraft version> <cache directory>
<scratch directory> <test assets directory>
[redstone+fluids+daylight+sulfur+more_blocks+structure_pieces+heightmaps+saved_heightmaps+mining+placement+
copper_weathering+fire+ticking_blocks+block_use+waxing_bells_ore+cauldrons+turtle_eggs+frogspawn+growing_plant_ticks+
melting_weather+furnace_results+brushing+armor_stand_use+projectile_hits+dispenser+shelves+straw_beds+
golden_dandelions+lightning+trial_spawners+command_blocks+special_blocks]
[case names]`.

## How it captures

`ScenarioCaptures.cs` drives the server over RCON (`ScenarioServer.cs`):

- **The world** is a void superflat, and a data pack makes the nether one too while keeping its dimension type (fast
  lava). Random ticks, mob spawning and weather are off. Each scenario's chunks are force-loaded, so they keep ticking
  and load before the first tick after a restart.
- **Time** is frozen by the data pack's load function, which runs in the first tick after every start, so a start runs
  exactly one game tick. Each scenario tick is one `/tick step 1`, waited on until the game time moves.
- **Blocks** are placed with `/setblock` (live, with updates) or `/fill … strict` (fluid setup, without updates), and
  read with `execute if block`: first the block's previous state, then its id among likely ones, then each property's
  values in turn. Palettes hold full states with every property, sorted by name.
- **Reloads** save the world, stop the server and start it again; the captured `ticks` is how far the game time moved.
- **Entities** are armor stands standing in each contact cell from their event to the next one, and **arrows** fly
  straight into the face at the given location without gravity, so they cross it exactly there.
- **Daylight readings** set the overworld clock to each sample, at each phase of the update interval in turn, and
  step to the next game time that is a multiple of 20, when detectors update; vanilla ticks the clocks before the
  levels, so the clock's time then is the time the detectors saw.

Between scenarios, the area is cleared without updates and the game runs a few ticks, so that work a scenario left
scheduled finds air and is dropped.

## Deterministic mob navigation

`Assets/navigation_paths.json` is recorded by `Obsidian.AssetGenerator/Captures/NavigationFixtures.java` against
the cached 26.3 dedicated server. Run only this capture with Java 25 installed:

```powershell
./Obsidian.AssetGenerator/Captures/CaptureNavigation.ps1
```

On Linux, pass the standard cache directory as an absolute path:

```powershell
$cacheRoot = if ($env:XDG_CACHE_HOME) { $env:XDG_CACHE_HOME } else { "$HOME/.cache" }
./Obsidian.AssetGenerator/Captures/CaptureNavigation.ps1 -Cache "$cacheRoot/obsidian/vanilla/26.3"
```

The script accepts `-Cache <26.3 cache directory>` and `-Fixture <json file>`. It creates a fresh scratch world
under the OS temporary directory, runs the probe on its server thread, and keeps that world for diagnosis. It
does not regenerate other captures or assets. The fixture records the server version and the SHA-256 of the jar
actually supplying vanilla's classes (`a362163eec5d1612d520772bc16e5b39c09e3b234fdc045f56bf544284ee8ae6`).

Each `cases` entry is both input and captured output:

| Field | Meaning |
| --- | --- |
| `name` | Stable case name |
| `start` | Mob position `[x, y, z]`, without finalizing a spawn or ticking AI |
| `mob` | Entity type, `zombie` when omitted; created as an adult |
| `airborne`, `inWater` | The mob is not on the ground; the mob's fluid state is refreshed and must report water |
| `canOpenDoors`, `canFloat` | Set on the node evaluator before the search, as navigation does from its own settings |
| `target` | Integer target node `[x, y, z]`, passed directly to `PathFinder.findPath` |
| `followRange`, `requiredLength` | Maximum search length is their maximum; required length normally defaults to 16 |
| `multiplier` | Multiplies the visit budget, after flooring maximum length times 16 |
| `reach` | Manhattan node distance accepted at the target; ordinary movement uses 1 and melee uses 0 |
| `fills` | Ordered inclusive `min`/`max` boxes of any block state, such as `stone` or `snow[layers=3]` |
| `blocks` | Ordered single `pos`/`state` writes after the fills, for multi-block states such as doors |
| `nodes` | Captured whole-cell path nodes, in travel order |
| `reached` | Vanilla's `Path.canReach()` |
| `visited` | Debug closed-set size plus the reached node, which vanilla omits from that set |

The base terrain is stone at y=64, x=-24..80, z=-24..24, with air at y=63 and y=65..71. Every case restores
that terrain and invalidates vanilla's path-type cache before searching. No mob is ticked and path searches draw
no randomness. Captures cover flat ground, default reach, step-up, a wall detour, two scaled visit caps on long
paths, elevated unreachable targets, water malus, a larger follow range, a larger required length, a symmetric
partial path and the walked-length cutoff around a wall. Further cases cover a ravager and an iron golem in the
open, near lava and in one- and two-block gaps; wooden and iron doors, open and closed, for a zombie and for a villager
that opens doors; fence corners for a chicken, a zombie and a ravager; bottom slabs, a slab staircase, stairs, open
and closed trapdoors on the floor and ceiling and a trapdoor step; honey, soul sand and snow layers whose heights
compete with full blocks; and a floating mob at the water surface, a sinking one and airborne starts over stone and
a slab. The long-path caps process 63 and 31 nodes with budgets
64 and 32, respectively: vanilla increments the counter before testing the cap. The best discovered frontier node
can be in the returned path without having been visited.

`updates` records one additional deterministic scenario using a registered zombie's real navigation and
`ServerLevel.sendBlockUpdated`. Starting at `(0.5,65,0.5)`, it paths to an entity at `(9.5,65,0.5)` with reach 0.
Moving the target to `(12.5,65,0.5)` and ticking navigation leaves the stored destination unchanged. A three-block
stone column at `(4,65..67,0)` at game time 100 causes an immediate detour. Removing it at 110 defers the search:
tick 120 retains the detour, and tick 121 restores the direct path. Replacing stone with dirt below that path at
150 and changing a distant block at `(40,65,0)` at 160 retain its progress. Finally, moving the mob to
`(2.1,65,0.5)` before ticking advances past an overshot waypoint outside the horizontal arrival tolerance.
Each checkpoint stores `name`, `nodes`, `reached`, the next node index `next`, navigation completion `done`, and
the stored integer `target`. A stopped navigation has null `nodes`, `reached` and `next`; a naturally finished
path retains its nodes with `next` equal to their count.
The probe controls game time directly and does not run ordinary mob AI or travel between these checkpoints.

`stops` records pending recomputation surviving both completion and an explicit stop. A wall at
`(4,65..67,-24..24)` produces a four-node partial path at game time 100. Opening the wall at 110 defers the search;
the probe moves the mob along that partial path during ticks 111..114. `partial_finished_114` and
`finished_deferred_120` retain the completed partial path, while `finished_recomputed_121` records a fresh path
from `(3.5,65,0.5)` to the original target with reach 0. A second wall change at 200 and opening at 210 repeat the
throttle with an explicit `stop`: `explicit_stop_210` and `stopped_deferred_220` have no path, and
`stopped_recomputed_221` records the resumed search. The target remains `(9,65,0)` throughout both sequences.

`navigation` records coordinate requests through a registered zombie's `GroundPathNavigation.moveTo`, which
moves the target onto the terrain surface before searching. Each case has `start`, `fills`, `reach` and either a
`request` coordinate or a `targetEntity` position, an entity in the air at that point. `unloaded` marks a request
whose chunk the probe checks is not loaded. The case records the checkpoint fields above, so `target` is the
adjusted cell: elevated and floor-level requests land on the surface, a buried request rises out of a column, a
slab target rises above the slab, water keeps its cell, an empty column rises above the build height and an
unloaded chunk gives no path or target.

`stuck` records stuck detection from `start` with ordered `steps`. A step may set the game `time`, the mob's
`position` and its control `speed` (`Mob.setSpeed`), request `moveTo` with reach 1, then run `ticks` navigation
ticks; navigation ticks do not advance game time. Each step then records the checkpoint fields. The steps cover a
game-time jump on one node, a speed raised before the node timeout, the timeout itself, a slow request stuck by the
100-tick displacement check, a mob that keeps moving past that check, and a speed drop that makes it stuck.

`mounts` records the malus a passenger reads for every path type. Each case names a `vehicle` and `passenger`
entity type, `vehicleNoAi` for a vehicle without AI, whether the passenger is the `controlled` vehicle's
controlling passenger, and `malus`, the passenger's `getPathfindingMalus` for each path type. A zombie steering a
strider takes the strider's malus; a strider without AI, a slime rider and a pig leave the zombie's own.

`VanillaNavigationPaths.ReplayNativePathSearches` replays the searches, update checkpoints, requests, stuck steps
and mounts in one test, comparing every node, reached flag, visited count, navigation progress, target and malus.
It reuses searchers across range/length changes. Block checkpoints go through Obsidian's committed block writes
and queued entity-action phase. The fixture is embedded, so this test alone supports an artifacts directory outside
the checkout. Other tests in the requested navigation/plugin subset locate repository fixtures by walking upward
from the binary: use an artifacts directory inside the worktree for that subset, for example
`--artifacts-path .artifacts/navigation`.

`VanillaNavigationPaths.LifecycleResetDiscardsDeferredDestinations` separately checks Obsidian's lifecycle
ownership: unload cleanup, initialization in another level and entity removal clear a deferred request and its
entity reference. These are host lifecycle assertions rather than additional hand-written gameplay expectations.

These captures exercise the raw ground search and controlled navigation, not every mob's specialized evaluator or
ordinary movement physics. Remaining differences are listed in [mob navigation gaps](known-gaps/mob-navigation.md).

## Deterministic volume navigation

`Assets/volume_navigation_paths.json` is recorded by
`Obsidian.AssetGenerator/Captures/VolumeNavigationFixtures.java` against the same cached 26.3 server and jar
(`a362163eec5d1612d520772bc16e5b39c09e3b234fdc045f56bf544284ee8ae6`). Run only this capture with Java 25 installed:

```powershell
./Obsidian.AssetGenerator/Captures/CaptureVolumeNavigation.ps1
```

The script takes the same `-Cache` and `-Fixture` parameters as the ground capture, uses its own scratch world and
regenerates nothing else. No mob's AI runs: the probe ticks only what each case names. Before each case it resets
`(-24,60,-24)..(48,80,24)` to stone at y=64 with air above, then applies the case's `fills`, which take the same
`min`/`max`/`block` form. Cases may place the mob `inWater` or `airborne`, and `baby` creates a
baby. A small flier that can't start in its own cell draws its start from its random; `seed` seeds that random just
before the search or request.

| Section | Input | Captured |
| --- | --- | --- |
| `setup` | `mob` | Navigation `kind` (from `createNavigation`), `canFloat`, `canOpenDoors`, `requiredPathLength` and the constructor `malus` for every path type |
| `searches` | `mob`, `start`, `target`, `followRange`, `requiredLength`, `reach`, optional `canFloat`, `canOpenDoors`, `malus`, and `evaluator: "fly"` for an explicit `FlyNodeEvaluator` | `effectiveCanFloat`/`effectiveCanOpenDoors` the evaluator holds, `nodes` with their `types`, `reached`, `visited` and `waterMalusAfter`, the water malus once the search has prepared the mob |
| `requests` | `mob`, `start`, `request`, `reach`, `steps` that may set `position` and `onGround` and then run `ticks` navigation ticks | Per step: `nodes`, `reached`, `next`, `done`, `target` and `wanted`, the position navigation last sent the move control |
| `controls` | `mob`, `start`, `request`, `reach`, `ticks`, `checkpoints` | `observations` at each checkpoint tick: the request checkpoint fields and the `speed` the move control stored |

Searches go through the mob's own navigation's evaluator with the flags set through that navigation, as a plugin's
rules would set them. They cover bees and parrots through gaps, over lava, past closed doors and fences and to
unreachable targets, with and without floating in water; a parrot opening a door; a forbidden walkable type; an
allay's far target; a baby
happy ghast in a gap; an adult happy ghast at a pillar with an explicit flying evaluator; cod, dolphins and squid in
open and narrow water, a guardian and a tadpole in open water and an elder guardian in a narrow channel; a dolphin
breaching, a cod held under the surface and a dolphin whose breach malus is forbidden; turtles, frogs, axolotls and drowned crossing land and
water, drowned at closed doors with and without opening, a turtle at an open door; the axolotl's water malus
after its search; and a wither starting in water, floating as its navigation does and with floating turned off. Requests replay each navigation's path updates, direct moves and target cell for bees, a parrot
over water, cod in open and narrow water and out of it, a dolphin at the surface, a turtle and a frog, and cauldron
trimming for a zombie and a parrot. Controls tick navigation, then the move control, once per game tick for 105
ticks without moving the mob, so a dolphin, a cod, a nautilus and a zombie nautilus become stuck from the speed
`SmoothSwimmingMoveControl` and `FishMoveControl` store, then store none while idle.

`VanillaVolumeNavigationPaths.ReplayVolumeNavigation` replays every section in one test and aggregates the
failures. Obsidian's volume control forgets its wanted position once it has moved, so the controls replay compares
everything except `wanted`. The fixture is embedded, as the ground fixture is. Remaining differences are listed in
[mob navigation gaps](known-gaps/mob-navigation.md).

## Seeded mob goal decisions

`Obsidian.Tests/Assets/mob_wandering.json` is recorded by
`Obsidian.AssetGenerator/Captures/MobWanderingFixtures.java` against the cached **26.3** server jar.
Run from PowerShell:

```powershell
./Obsidian.AssetGenerator/Captures/CaptureMobAi.ps1
```

The script uses the existing JDK and cached server libraries, compiles into an isolated temporary directory, and
starts a disposable vanilla server there. It neither changes the cached jar nor starts a server in the checkout.
`-Cache` and `-Fixture` override the cache and fixture paths. Successful scratch worlds are deleted; a failed
capture prints its retained scratch directory. This standalone capture is separate from the RCON scenario groups.
Only this fixture is rewritten. `-Cases` selects exact `+`-separated case names; `random`, `damageTags` and
`idleness` select their fixed groups. Omit it to capture every group. `jarSha256` records the exact inner server jar;
`version` comes from the server.
Partial captures require the fixture's existing `version` and `jarSha256` to match the running server and jar.
Use a full capture to change provenance. Empty or unknown names in an explicit selector are rejected.

Each stroll/panic input records `mobSeed`: **the entity random seed**, independent of the world seed. The Java
probe calls `mob.getRandom().setSeed(mobSeed)` after construction, brain initialization and setup. The replay
calls `MobRandom.SetSeed` at the same boundary. Captures can therefore repeat a stream without claiming to
recover a live entity's clock-generated seed. This boundary must remain explicit when adding other AI captures.

After preparing each case, the probe waits for the light engine and clears the level's cached path types over the
prepared area. Vanilla forgets a cached path type only on a block update in a block-ticking chunk, and the probe's
chunks aren't ticking, so without the clear a case would read the path types an earlier case left.

The fixture has these groups:

- `random`: four Java `java.util.Random` seeds and ordered `draws` with a `method` and `value`. Methods include
  full signed integers, bounded power-of-two and rejection draws, an offset range, float, double, cached Gaussian
  draws and reseeding, signed/bounded 64-bit integers (including rejection and overflowing ranges), byte arrays,
    byte spans and the final integer after all byte fills. The reseed operation uses 777. Integer/float/double
  values compare exactly; Gaussians allow
  an absolute difference of 1e-15 for Java/.NET transcendental arithmetic.
- `stroll`: `mob`, `goal` (`default`, `land` or the native private `turtle` goal), `mobSeed`, `position`, `calls`,
  `interval`, `noActionTime`, and
  optional `home: [x, y, z, radius]`, `probability`, `inWater`, `solid`, `floorY`, `attackTarget`, `controller` or
  `incrementIdle`. `waterVolume` fills an open-water box, while turtle `goingHome` and `hasEgg` set refusal states.
  `recordLight` records each candidate's real raw light in the observation's `sampleLight` rows (position/rawLight).
  Probe subclasses call the native species method with a LevelReader view holding that observed reading fixed,
  avoiding a second asynchronous light read. No candidate rule or score formula is substituted. The replay applies
    those captured light readings before selection. `firstRollEligible` asks the Java probe to select and record a
  seed whose first interval draw
  succeeds. Each `observations` row records selection `tick`, `canUse`, and the exact double `target` or null.
  `nextRandom` is one signed integer drawn after the final observation, checking rejected candidates' draw usage too.
- `panic`: `mob`, `mobSeed`, `position`, a damage-type identifier suffix or null in `damage`, `fire`, `ages`, and
  `setup` blocks. One actual `hurtServer` call is made at time 1000. Each observation's tick is the age of that hit;
  ages 0, 40 and 41 check the inclusive expiry boundary. Burning is set separately after damage. The target and
  final `nextRandom` have the same meaning as for stroll.
- `weights`: a species, mob `position`, sampled `sample`, setup blocks and optional turtle `goingHome`, hoglin
  `repellent`, or mob fluid contact. `rawLight` and `value` are captured outputs; negative infinity is a string.
  Every score uses a LevelReader proxy holding the recorded `rawLight` fixed, calling vanilla's default light-cost
  method and the native species method. `lightLevel` overrides that reading for explicit probes. The replay sets
  the captured chunk light at the sample.
- `damageTags`: the native registry's resolved `panic_causes` and `panic_environmental_causes` identifiers,
  including nested references. The replay compares complete membership against generated codec IDs.
- `idleness`: native `Monster.updateNoActionTime`/`Raider.updateNoActionTime` probes starting at 99, with a cow
  control, the actual eye light and resulting idle count. The ordinary `Mob.serverAiStep` increment is separate.
- `despawn`: `mob`, `mobSeed`, `position`, player `distance` (or null), `noActionTime` and `persistent` inputs;
  `discarded`, `idleAfter` and `nextRandom` outputs from native checkDespawn. A real ServerPlayer is temporarily
  added to the level's player list; no player tick or network interaction runs. `firstDespawnRollZero` selects and
  records the first Java seed whose initial nextInt(800) is zero.

Setup uses a grass platform at y=63 around the mob, with explicit alternate blocks as requested. Base grass is
placed only from y=60 through y=73, inclusive. `solid` fills through y=67; `floorY` changes the platform height
within those bounds. A `floorY` below 60 removes the base platform unless `solid` is set; values above 73 stop at 73.
Use `setup` for explicit placements outside that base range. Each setup placement has absolute `pos` and vanilla
block state `block` without the `minecraft:` prefix. Entity positions are absolute too.

These are **isolated goal-decision scenarios**. Stroll selection is called at ticks 0, 2, 4, ... with the position
held fixed; navigation is not started and other goals, movement and brains do not tick. The explicit idle input
can stay fixed or advance by two per selection. Panic tests advance game time without ticking the mob. This keeps
the random boundary reproducible while navigation and the remaining goals are developed separately. The fixtures
do not demonstrate whole-mob AI tick parity. `MobWanderingReplay` replays each group in one test and collects all
case failures. Keep test artifacts inside the checkout because the fixture is found by walking up from the binary.

See [remaining wandering differences](known-gaps/mob-wandering.md) for the unconverted helper and draw sites.

## Complete mob AI tick oracle

`mob_ai_ticks.json` records native vanilla 26.3 entity ticks through `MobAiTickFixtures.java`.
Regenerate just this fixture with:

```powershell
./Obsidian.AssetGenerator/Captures/CaptureMobAiTicks.ps1
```

The script uses the pinned jar and libraries under `%LOCALAPPDATA%/Obsidian/vanilla/26.3`, compiles into a new
temporary directory, starts an isolated dedicated server and atomically replaces the fixture. `-Cache` and
`-Fixture` override those paths. It records `version` and the pinned jar's SHA-256 in `jarSha256`. A successful
run removes its scratch directory; a failure preserves it and prints its path. Regeneration is all scenarios
together; no other capture is refreshed. Two successive runs must produce byte-identical fixture files. The current
fixture came out the same from two runs; its SHA-256 is
`b8b4094b27f6a4879658eb406de867578c49231624bbe1332bc69f07e203ab76`.

Each scenario fixes the mob's random seed **after construction and equipment setup**, entity ID 2000, player ID
2001 and initial tick count zero. It supplies ticks 1 onward as the level's entity dispatcher would, with game time
`1000 + tick`. Actions run before that tick. The block view is a grass platform at y=60 through 63 over
`[-24,24]` in X/Z, otherwise air through y=90. Empty chunks from -2 through 2 are loaded on both axes. The time
marker is midnight, sky brightness is updated before capture, and difficulty is Easy. Mobs start at
`[0.5,64,0.5]`, facing yaw/pitch zero and grounded; the adult happy ghast instead starts at y=70. The survival player
starts at `[6.5,64,0.5]` with an empty hand. Horses are tamed; skeletons have a bow. Spawn finalization is omitted.

Each tick, the server-thread task first runs what `ServerLevel`'s entity loop runs before the tick: the mob's
`checkDespawn`, which resets its idle time near a player, and `commonTick`, which keeps its last position and
rotation and counts its tick. It then invokes the mob's native `tick`, including base/environment ticks, competing
goal and target selectors, navigation, species AI, move/look/jump controls and travel. It positions passengers
after each tick. The mob is kept out of the level's entity storage; the player is registered for queries and sound
delivery, with a socket-free packet listener marked client-loaded. The player is a fixed input actor and is not
ticked; arrows are counted when launched and are not ticked. This is a bounded complete **mob** tick capture,
not a whole-world or projectile-flight replay. No goal, path search, control or travel routine is replaced.

The seven short scenarios are:

- `cow_competing_goals` (300 ticks, seed 4): stroll, wheat at 30, a real player attack at 70, empty hand at 110,
  and the player moved near at 220. The native trace includes stroll, temptation, panic and both look goals.
- `zombie_chase_attack_failed_path` (180 ticks): acquire and chase the player, move the player into melee range at
  10, move it away at 75, lift the chaser off the platform at 85, and land it beside the player at 135.
  The airborne interval uses NoGravity and clears grounded status, so the native ground navigation rejects a
  subsequent move request. `meleePathDelay` captures the failure penalty as well as the ordinary countdown.
- `skeleton_ranged_and_look` (220 ticks, seed 4): ranged attacks, player switched to Creative at 100 so the look
  goal can run, then Survival at 180. Arrow totals demonstrate launches without simulating their flight.
- `cow_ambient` (240 ticks, seed 777): ordinary goal/control/travel ticks with naturally timed ambient playback.
- `horse_player_controls` (140 ticks) and `pig_player_controls` (160 ticks): mounting, saddle changes, NoAI
  disabled/enabled, dismounting, and the pig rider's carrot-on-a-stick changes. No directional rider input is sent.
- `adult_happy_ghast_still_timeout` (120 ticks): player placed on its back at 1, removed at 75; the native still
  timeout reaches zero at 84, then movement resumes.

Unspecified mob seeds are 12345. `soundSeed` is 987654321, reset after setup for each scenario. Vanilla draws sound
packet seeds from a separate level stream; `soundRandomDraws` records it too. The replay seeds Obsidian's level
sound stream the same way and compares its draws.

Every `observations` row contains the running `goals` and `targetGoals` as `priority:class`, target entity ID or
null, `navigation` nodes/next index/reached/done/target, move operation/active destination/speed, look active
destination/yaw and pitch speeds, jump request and retained jumping state, position, motion, yaw/pitch/head yaw,
body yaw, ground/AI state, controlling passenger and passenger count, ambient counter, mob/player health, arrow
count, melee path delay, and happy-ghast still timeout. Native private fields are read only for observation.
`sounds` contains emitted sound IDs, volume, pitch and seed; the capture doesn't record each sound's packet type
(positioned or entity), category or emitter, so the replay can't compare those. `randomDraws` and `soundRandomDraws` are ordered
`[bitCount, signedValue]` rows from each native LCG transition, including compound and rejection draws.
`nextRandom` peeks at the following signed integer **without consuming it**. Projectile-local random streams and
unrelated world randomness are outside this mob oracle.

`MobAiTickReplay.ReplaysCapturedVanillaTicks` is one test over every scenario. It runs every tick, collects every
differing field, including missing array elements, and writes a `MATCH` or `DIFF` line per scenario, with the
first differing tick and field and the complete differences, to xUnit output. It then fails once, naming every
scenario that differs. Numerical comparisons are exact, including angle representations and floating-point
differences. The two implementations' bow-goal class names are normalized; priorities are still compared.
The move operation is the move control's own (`WAIT`, `MOVE_TO`, `STRAFE` or `JUMPING`), and `jumping` is the jump
the mob's last move took, vanilla's `LivingEntity.jumping`. The replay
adds the mob to Obsidian's level, which lands a hit only on a mob among its entities; the level itself never ticks
it.

The comparison leaves out only what its named exclusions list, each pointing at its known-gaps entry:

- `step sounds` ([mob step sounds](known-gaps/mob-step-sounds.md)): every `.step`, `.step_wood` and `.gallop` sound
  and the two sound-seed draws its seed is made of, found by value, which Obsidian's sound stream skips at the same
  point. A step sound whose seed matches no pair of the tick's draws fails the replay.
- `player-steered mounts` ([player-steered mounts](known-gaps/player-steered-mounts.md)): `position`, `motion`
  and `onGround` on ticks where the player is the controlling passenger; the replay then moves Obsidian's mount to
  vanilla's values, as the client's vehicle move would.

Run the focused replay with an external artifacts directory, for example:

```powershell
dotnet test Obsidian.Tests -c Release --filter "FullyQualifiedName~MobAiTickReplay" `
  --artifacts-path "$env:TEMP/obsidian-mob-ai-ticks-tests" --logger "console;verbosity=detailed"
```

Use a TRX logger to retain all differences when the console would be too large. This replay locates the fixture
beside its compile-time source path, so an artifacts directory outside the checkout works; the source checkout must
remain available.

## Brain machinery oracle

`brain_ticks.json` records vanilla 26.3's brain machinery (`Brain`, `Behavior`, the one-shots `BehaviorBuilder`
makes, `GateBehavior` and `Sensor`) running a small test brain, the `BrainTicks` class in `MobAiTickFixtures.java`.
Its scenarios are under `brainScenarios`, so the same script records it:

```powershell
./Obsidian.AssetGenerator/Captures/CaptureMobAiTicks.ps1 -Fixture Obsidian.Tests/Assets/brain_ticks.json
```

The one scenario, `test_brain`, hosts the brain on a cow (entity ID 3000) for 60 ticks, with game time
`1000 + tick`. Only the brain ticks, as a brain mob's `customServerAiStep` ticks it; the cow itself doesn't. After
each brain tick the capture switches to the first valid of panic and idle. The capture seeds three streams before it
builds the brain: the mob's random (`seed` 12345), which the sensors' first delays and `picky`'s start check draw
from; the level's random (`levelSeed` 777), which every timed behaviour's run duration draws from; and each shuffled
gate's own random (`gateSeed` 4242 for `failing_gate`, 4243 for `ordered_gate`, 4244 for `weighted_gate`).
`buildDraws` holds the build's three
sensor delay draws. The mob's random is replaced after the cow is constructed, so the draws its construction makes,
such as its UUID, aren't in the trace. Spawn finalization is omitted.

The brain has three sensors, with intervals 20, 40 and 7; the first two write the game time to `heard_bell_time` and
`last_slept`. Its core activity runs a one-shot cooldown counter, two timed behaviours at the same priority, a timed
behaviour whose start check draws from the mob, a shuffled run-one gate whose three children never start (so it starts
and stops each tick, erasing its exit memory), an ordered try-all gate, and a shuffled run-one gate whose three
children, weighted 1, 2 and 3, can all start, so the weighted shuffle alone picks the one that does; it writes its
index to `visible_adult_piglin_count`. Its idle activity has, at one priority, a behaviour that switches the brain to
rest as it starts, then another that still tries to start in the same pass, as vanilla checks an activity once per
priority; rest runs a two-tick behaviour. Its panic activity is valid while `is_panicking` is present and erases
`is_panicking` and `play_dead_ticks` when the brain leaves it; `panic_hold` registers `play_dead_ticks` and
`panic_start` sets it, so leaving panic erases a present value. The actions set memories before a tick's brain tick:
times to live of 0, 1, 4, 10 and 100, permanent values, a list set non-empty then empty, a write to an unregistered
memory, `dancing` for one tick at ticks 17 and 50 (the activity switch; the second behaviour writes 1 to
`visible_adult_hoglin_count` when rest is already active as it starts, 0 otherwise), saves at ticks 30 and 45, and a
reload at tick 31. A reload packs the brain through `Brain.Packed.CODEC` and builds a new brain from it, which draws
the sensor delays again and seeds new gates the same way.

Every `observations` row has the non-core `activity`, the `running` top-level behaviours in the order the brain
ticks them, 19 `memories` (null when unregistered, `"absent"` when registered and empty, otherwise the value and its
`ttl`, null when it never expires), `mobDraws`, `levelDraws` and each gate's `draws` as `[bits, value]` rows, and each
stream's next signed int, peeked without taking it. A row with an action `save` also has `saved`: the `Brain`
compound, before that tick's brain tick, as base64 of an unnamed root compound in NBT's binary form.

`BrainTickReplay.ReplaysCapturedVanillaBrainTicks` builds the same brain on Obsidian's `MobBrain`, replacing the
bit source behind the cow's `MobRandom`, the level's `GrowthRandom` and each gate's random with seeded recording
streams, and reloads by saving the mob's memories, giving it a new store, building a new brain and loading them. It
compares the build draws and every field of every tick, and each `saved` compound as parsed NBT (tag types and
values, compounds in any order, since vanilla writes them in `HashMap` order). It also loads each saved compound into
a store that registers every key in it except `minecraft:home`, saves it, and checks the result is equal, which
covers a key kept as raw NBT. It reports every difference and fails once. Two runs of the capture can differ only
in the order of each `saved` compound's entries, which follows vanilla's `HashMap` over memory types hashed by
identity; the replay compares them as parsed NBT, so that order doesn't matter. What the capture leaves unproven is in
[mob brains](known-gaps/mob-brains.md).

## Tadpole brain oracle

`tadpole_ticks.json` records whole vanilla 26.3 tadpoles, their fish goals and their brain together, through the
`BrainMobTicks` class in `MobAiTickFixtures.java`. Its scenarios are under `brainMobScenarios`, so the same script
records it:

```powershell
./Obsidian.AssetGenerator/Captures/CaptureMobAiTicks.ps1 -Fixture Obsidian.Tests/Assets/tadpole_ticks.json
```

Unlike the goal scenarios, each scenario seeds the mob's random as if before construction: the capture replaces it,
then makes the constructor's draws again in its order (the UUID's four 32-bit draws, the starting yaw's float, then
the brain's four sensor delays), recorded as `constructionDraws`. The tadpole then stands at `[0.5,61,0.5]`, facing
yaw, pitch, head and body zero, and is made persistent. Spawn finalization runs as `/summon` runs it
(`finalizeSpawn` with `COMMAND`), drawing from the seeded level random (`levelSeed`), recorded as `spawnDraws`. The
tadpole is entity ID 2000. The survival player, ID 2001 with UUID `00000000-0000-0000-0000-000000000001`, stands at
`[9.5,62,0.5]` and is in the level's player list and entity storage, so the sensors and the fish goals find it, but
never ticks. The level's sound seed generator is seeded with `soundSeed` 987654321. Each tick runs `checkDespawn`,
`commonTick` and the tadpole's native `tick`, with game time `1000 + tick`; actions run before it.

The pool is grass up to y=59, water from y=60 through 65 within 12 blocks of the centre on X and Z and grass around
it out to 24, and air above up to y=90, at midnight on Easy. The four scenarios:

- `tadpole_idle_swim`, seed 4, level seed 41, 200 ticks with no actions.
- `tadpole_tempted_and_cooldown`, seed 12345, level seed 42, 280 ticks: the player holds a slime ball from tick 20,
  empties the hand at 110 and holds one again at 140.
- `tadpole_hurt_panic_and_recovery`, seed 777, level seed 43, 260 ticks: the player hits the tadpole for 1 at tick 30.
- `tadpole_reload`, seed 99, level seed 44, 200 ticks: a slime ball at 15, a hit at 40, an empty hand at 120, and
  reloads at 70 and 150. A reload saves the brain through `Brain.Packed.CODEC` and builds it again from the save,
  drawing the sensor delays again; that row's `saved` holds the `Brain` compound as base64 of an unnamed root compound
  in NBT's binary form.

Every `observations` row has the mob AI tick oracle's whole-mob fields (running goals, navigation, the move and look
controls, jump state, position, motion, rotation, body yaw, health and sounds), the brain's non-core `activity`, its
`running` behaviours and 12 observed memories, and the mob's, level's and sound seed's draws as `[bits, value]` rows.
The mob's and the level's streams also record their next signed int (`nextRandom`, `nextLevel`); the sound stream
records only its draws.

`TadpoleBrainReplay.ReplaysCapturedVanillaTadpoleTicks` builds the same pool and tadpole, replaces the bit source
behind the tadpole's `MobRandom`, the level's `GrowthRandom` and its sound seed random with seeded recording streams,
takes the UUID and yaw draws itself (see [mob brains](known-gaps/mob-brains.md)), and compares the construction and
spawn draws, every field of every tick, and each `saved` compound as parsed NBT. It also loads each saved compound
into a store and checks it saves back equal. It excludes nothing, reports every difference and fails once. What the
cases don't reach is in [tadpoles](known-gaps/tadpoles.md).

## Camel brain oracle

`camel_ticks.json` records whole vanilla 26.3 camels and camel husks beside other camels, through the `WorldMobTicks`
class in `MobAiTickFixtures.java`. Its scenarios are under `worldMobScenarios`, so the same script records it:

```powershell
./Obsidian.AssetGenerator/Captures/CaptureMobAiTicks.ps1 -Fixture Obsidian.Tests/Assets/camel_ticks.json
```

Each scenario builds a sand floor 49 blocks across, its top at y=60 over sandstone, with air above up to y=90. With
`shallowWater`, water at level 7 (a ninth of a block deep) covers the floor within 3 blocks of the centre at y=61,
walled by sandstone two blocks high at the fourth ring; nothing ticks the fluid. The observed camel is built as the
tadpole is: the native constructor runs first, drawing from the camel's own random; the capture then installs the seeded
random (`seed`), draws the UUID and the starting yaw again from it and rebuilds the brain, which draws the four sensor
delays (`constructionDraws`). So `constructionDraws` repeats the constructor's draws from the seeded random rather than
recording every draw the native constructor made. It stands at `[0.5,61,0.5]` facing yaw, pitch, head and body zero, on
the ground and persistent, and spawn finalization runs as `/summon` runs it (`finalizeSpawn` with `COMMAND`, which
resets the camel's pose to a full stand), at game time `spawnGameTime` if the scenario has one, or else 1000, drawing
from the seeded level random (`levelSeed`). A scenario's `baby` makes the camel a baby after its finalization, and its
`age` sets the age. Each `actors` entry, a further camel with its own ID, `seed`, `gateSeed` and position, is then
built, placed and finalized the same way, so its spawn draws follow the observed camel's in `spawnDraws`. Each brain's
gate randoms are seeded from its `gateSeed` up, in the brain's order.

The camel is entity ID 2000. The survival player, ID 2001 with UUID `00000000-0000-0000-0000-000000000001`, stands at
the scenario's `playerPosition` in the level's player list and entity storage and never ticks. The camels then join
the level's entity storage with `addFreshEntity`, the observed one first, so the nearest-living sensor finds them
through the level as it finds the player. The level's sound seed generator is seeded with `soundSeed` 987654321.
Each tick, at game time `1000 + tick`, runs the scenario's actions and then each camel in that order as the level's
entity loop does: `checkDespawn`, `commonTick` and `tick`, then its passengers (a player is set on its seat). A baby
born while breeding is seeded with `childSeed` and `childGateSeed`, its brain rebuilt, and it joins the loop; its ID
is in that tick's `born`. A bred baby gets no spawn finalization, as vanilla's breeding gives it none.

Actions: `cactus`, `rabbit_foot` and `empty_hand` set the player's main hand; `hit` and `kill` hurt the camel by 1 and
1000 as a player attack; `absorb` raises its `max_absorption` to 4 and gives it 4 absorption; `love` sets both camels
in love; `mount` and `dismount` seat and unseat the player, `saddle` and `unsaddle` put a saddle on or take it off;
`turn` turns the player to yaw 90 and `forward` holds its forward key (`zza` 1), which it keeps, as it never ticks.
`sleep` puts the player to sleep where it stands, without a bed: it sets the sleeping position `isSleeping` reads to
the player's block and the sleeping pose, whose box is 0.2 across. `team_never`, `team_push_own_team` and
`team_always` put the camels on the scoreboard team `herd`, made on first use, and set its collision rule.
`teams_never`, `teams_push_own_team`, `teams_push_other_teams` and `teams_always` put the observed camel on the team
`herd` and the other camels on the team `rivals`, each made on first use and joined after it's made, and set both
teams' collision rule. `camel_to_rivals` puts the observed camel on `rivals`, which takes it off `herd`. The capture
removes both teams when the scenario ends.
`reload` saves the whole camel (`saveWithoutId`), gives a new camel of its type, made with `EntitySpawnReason.LOAD`,
the old one's ID and the scenario's random, and loads the save into it, which builds its brain again from the saved
`Brain` compound and draws the sensor delays; the old camel is discarded and the new one added to the level. The row's
`saved` holds the old camel's `Brain` compound and `loaded` the new one's, saved right after the load. A tick takes at
most one reload; the capture refuses a second. The new camel joins the level's tick list at the end, after the actors,
as `addFreshEntity` adds it, and the capture ticks the camels in that list's order.
`reload_extras` does the same, but first adds a `gaze_cooldown_ticks` of 30 with 40 ticks to live and an
`admiring_item`, which the camel's brain doesn't have, to the save's `Brain` compound.

The seventeen scenarios:

- `camel_sit_refuse_tempt_stand`, seed 11, level seed 111, 260 ticks, finalized at game time 600 so it may change pose
  at once: the camel sits down at tick 1. The player holds a cactus from tick 140; once the camel is tempted, at tick
  153, it stands up to walk at 155, refuses to move until it has risen and walks to the player from tick 207.
- `camel_stroll_and_panic`, seed 22, level seed 221, 240 ticks: land strolls, then a hit for 1 at tick 120 and panic.
- `camel_baby_follows_adult`, seed 33, level seed 331, 200 ticks: a baby camel and an adult (ID 2002, seed 34) 12
  blocks away; the player stands at `[0.5,61,-14.5]`.
- `camel_breeding`, seed 44, level seed 441, 220 ticks: both camels (the other ID 2002, seed 45, 4 blocks away) fall in
  love at tick 2 and breed; the baby is born at tick 87.
- `camel_ridden`, seed 55, level seed 551, 170 ticks: the player gets on at tick 10, the camel is saddled at 60 and
  unsaddled at 110, and the player gets off at 130.
- `camel_reload`, seed 66, level seed 661, 180 ticks: a cactus at 10, reloads at 40 and 120, an empty hand at 60 and
  a hit at 90.
- `camel_husk_tempted_and_panic`, seed 77, level seed 771, 220 ticks: a camel husk, tempted by a rabbit's foot from
  tick 10, an empty hand at 80 and a hit at 110.
- `camel_husk_reload`, seed 88, level seed 881, 180 ticks: a camel husk, a rabbit's foot at 10, a reload with extras
  at 30, an empty hand at 60, a hit at 90 and a reload at 120.
- `camel_steered_while_sitting`, seed 11, level seed 111, 140 ticks, finalized at game time 600: the camel sits down
  at tick 1, the player turns to yaw 90 at 3, the camel is saddled at 5 and the player gets on at 8; the sitting camel
  refuses to turn or move, and stands up when the player holds forward at 40.
- `camel_shallow_water`, seed 99, level seed 991, 160 ticks, in the shallow water, which is too low to swim in.
- `camel_baby_grows_up`, seed 101, level seed 1011, 60 ticks: a camel at age -3 beside an adult (ID 2002, seed 102)
  that overlaps it at `[1.9,61,0.5]`; it grows up at tick 3, and they push apart.
- `camel_absorbed_and_lethal_hits`, seed 111, level seed 1111, 80 ticks: absorption at 20, a hit absorbed whole at
  21, and a lethal hit at 40; the dying camel is removed at 59.
- `camel_sleeping_player_push`, seed 121, level seed 1211, 40 ticks: the camel at `[0.9,61,0.5]`, an adult (ID 1999,
  seed 122, so it sorts ahead of the player among what the camel touches) overlapping it at `[0.9,61,1.9]`, and the
  player at `[1.5,61,0.5]`, inside the camel's box, asleep from tick 1; the camels push apart along z, and the
  sleeping player pushes neither.
- `camel_team_collision`, seed 131, level seed 1311, 40 ticks: an adult (ID 2002, seed 132) overlapping the camel at
  `[0.5,61,1.5]`; both join `herd` with rule `never` at tick 1, the rule becomes `pushOwnTeam` at 12, and neither
  pushes; at `always`, from tick 24, they push apart.
- `camel_two_teams_collision`, seed 143, level seed 1431, 40 ticks: an adult (ID 2002, seed 144) overlapping the camel
  at `[0.5,61,1.5]`; the camel joins `herd` and the adult `rivals`, both with rule `never`, at tick 1, the rule
  becomes `pushOtherTeams` at 12, and neither pushes; at `pushOwnTeam`, from tick 24, they push apart.
- `camel_two_teams_always`, seed 151, level seed 1511, 20 ticks: an adult (ID 2002, seed 152) overlapping the camel at
  `[0.5,61,1.5]`; the camel joins `herd` and the adult `rivals`, both with rule `always`, at tick 1, and they push
  apart.
- `camel_team_move`, seed 161, level seed 1611, 30 ticks: an adult (ID 2002, seed 162) overlapping the camel at
  `[0.5,61,1.5]`; the camel joins `herd` and the adult `rivals`, both with rule `pushOtherTeams`, at tick 1, and
  neither pushes; at tick 12 the camel moves to `rivals`, and they push apart.

Every `observations` row has the tadpole oracle's fields with 13 observed memories (the first nine of the tadpole's,
then `gaze_cooldown_ticks`, `breed_target`, `nearest_visible_adult` and `mobs` in place of its three nearest-entity
lists), the camel's `pose`, `lastPoseTick`,
`dashing`, `age` and `inLove`, each actor's ID, removal, position, age, pose, last pose change tick and next random,
the ticks' `born` IDs, `actionDraws`, how many draws the observed camel's random took for the tick's actions before
the camels ticked, the entity events the player received (`events`, each an entity ID and event byte), the
player's `playerPosition` at the tick's end, and `soundStepDraws`, the indices of the tick's sound seed draws made
within a step sound.

`CamelBrainReplay.ReplaysCapturedVanillaCamelTicks` builds the same floor, camels and player, with recording streams
behind each camel's `MobRandom`, the level's `GrowthRandom`, its sound seed random and each gate. It spawns the camels
through the level's spawn path (`TrySpawnEntity`), which builds each brain and finalizes the camel from the level's
random, and reloads through `EntityNbt.Save` and `EntityNbt`'s load, giving the new camel the scenario's random before
the load as the capture does. It compares the construction and spawn draws, every field of every tick, and each
`saved` and `loaded` compound as parsed NBT (and that every save after a reload with extras keeps the
`admiring_item`), each of which it also loads into a new mob of the scenario's type through
`EntityNbt.Load` and checks saves back equal. It leaves out six known gaps by name: step sounds and their draws
([mob step sounds](known-gaps/mob-step-sounds.md)), sounds beyond vanilla's hearing range, the player's dismount
location and a dying camel's AI step ([camels](known-gaps/camels.md)), saved memories the brain doesn't have
([mob brains](known-gaps/mob-brains.md)), and the camel's position, motion, ground state and the rider's seat on the
ticks a player steers it, where it then takes vanilla's ([player-steered mounts](known-gaps/player-steered-mounts.md)).
What the cases don't reach is in [camels](known-gaps/camels.md).

## Armadillo brain oracle

`armadillo_ticks.json` records whole vanilla 26.3 armadillos through the `WorldMobTicks` class in
`MobAiTickFixtures.java`, as the camel brain oracle does. Its scenarios are under `worldMobScenarios`, so the same
script records it:

```powershell
./Obsidian.AssetGenerator/Captures/CaptureMobAiTicks.ps1 -Fixture Obsidian.Tests/Assets/armadillo_ticks.json
```

Each scenario builds the camel oracle's sand floor (without water), its armadillo (entity ID 2000, built, placed and
finalized as the camel oracle's camel is, at game time 1000) and its survival player (ID 2001), which is in the
level's player list and entity storage and never ticks. One scenario has an armadillo actor; none has a baby or a bred
child. Vanilla's constructor draws the first scute time right after it builds the brain, so the capture draws it again
from the seeded random after rebuilding the brain, and the construction draws end with it. An armadillo's rows record
the camel oracle's 13 memories and then `danger_detected_recently`, and an `armadillo` object in place of `camel`: its
`state`, `stateTicks` (vanilla's `inStateTicks`), `age`, `inLove` and `scuteTime`. A reload's row also has
`savedState` and `loadedState`: the `state` and `scute_time` of the old armadillo's save and of the new one's save
after loading, encoded as `saved` is. Actors carry `lastPoseTick` only when they are camels.

Before the first tick and after the last, the capture checks that the level's entity query, which the nearest-living
scans use, finds the player and every mob, and fails without writing the fixture if it doesn't.

Actions, besides the camel oracle's `empty_hand`, `hit` and `reload`: `spider_eye` sets the player's main hand;
`sprint` and `walk` set and clear its sprinting flag, which it keeps, as it never ticks; `approach` moves it to
`[4.5,61,0.5]` and `retreat` to `[20.5,61,0.5]`, outside the armadillo's 16-block follow range; `burn` hurts the
armadillo for 1 with `on_fire` damage; `die` sets the player's health to 0; `brush` puts a brush in the player's main
hand and has it interact with the armadillo; `love_self` and `love_actors` put the armadillo, or the actors, in love
from the player; `reload_danger` is a reload whose save gets a `danger_detected_recently` memory with no `ttl` before
the load.

The eight scenarios:

- `armadillo_sprinting_player_stale_scan`, seed 201, level seed 2011, 400 ticks: the player sprints at
  `[20.5,61,0.5]` from tick 1 and comes near at 30. The scare sensor finds it only after the nearest-living scan at
  tick 38 does, so the armadillo rolls up at 42, is scared from 53, peeks at 266, and after the player walks at 280
  unrolls at 327 and rolls out at 357.
- `armadillo_hit_and_reload`, seed 202, level seed 2021, 320 ticks, the player at `[3.5,61,0.5]`: a hit at tick 20
  rolls the armadillo up, and its attacker scares it for 100 ticks after; reloads at 140, while it's scared, and at
  220, and a spider eye at 240.
- `armadillo_idle_and_tempted`, seed 203, level seed 2031, 260 ticks, the player at `[9.5,61,0.5]`: a spider eye at
  tick 100 and an empty hand at 180.
- `armadillo_retreating_sprinter`, seed 204, level seed 2041, 200 ticks: the player sprints at `[4.5,61,0.5]` from
  tick 1 and retreats at 60, out of the follow range; the next nearest-living scan, at tick 61, drops it, and the
  danger runs out.
- `armadillo_zero_damage_hits`, seed 205, level seed 2051, 280 ticks, the player at `[3.5,61,0.5]`: a hit at tick 20
  rolls the armadillo up; a second at 50, once the hurt cooldown is over, takes nothing from the scared armadillo but
  still refreshes its danger, with the reduced hurt sound; a fire hit at 170 also takes nothing and rolls it out,
  and after it starts to roll back up at 171 it rolls out again at 176.
- `armadillo_permanent_danger_and_brush`, seed 206, level seed 2061, 200 ticks, the player at `[3.5,61,0.5]`: a brush
  at tick 20 (the brush sound at pitch 1, no mob draws), then a `reload_danger` at 60, after which the armadillo rolls
  up and stays scared.
- `armadillo_dead_attacker`, seed 207, level seed 2071, 200 ticks, the player at `[3.5,61,0.5]`: a hit at tick 20 and
  the player's death at 25; the dead attacker no longer scares the armadillo, though the last scan still lists it,
  so the danger from the hit runs out and it unrolls at 73.
- `armadillo_love_runs_out`, seed 208, level seed 2081, 700 ticks, the player at `[20.5,61,0.5]` and an armadillo actor
  (ID 2002, seed 209, gate seed 20907) at `[3.5,61,0.5]`: the armadillo falls in love at tick 1 and the actor at 560;
  they walk to each other with a close-enough distance of 1, and the courtship stops at 601, when the armadillo's love
  runs out, before they breed.

`ArmadilloBrainReplay.ReplaysCapturedVanillaArmadilloTicks` builds the same floor, armadillo, actors and player as
`CamelBrainReplay` does, spawns the armadillos through the level's spawn path and reloads the observed one through
`EntityNbt`. It compares the construction and spawn draws, every field of every tick, and each `saved`, `loaded`,
`savedState` and `loadedState` compound as parsed NBT; each `saved` and `loaded` Brain compound it also loads into a
new armadillo and checks saves back equal. An armadillo Obsidian breeds shows in `born` as a
difference. It leaves out two known gaps by name: step sounds and their draws ([mob step
sounds](known-gaps/mob-step-sounds.md)) and sounds beyond vanilla's hearing range ([camels](known-gaps/camels.md)). What
the cases don't reach is in
[armadillos](known-gaps/armadillos.md).

## Happy ghast brain oracle

`happy_ghast_ticks.json` records whole vanilla 26.3 baby happy ghasts (ghastlings) through the same `WorldMobTicks`
class, on the camel oracle's sand floor, player and tick loop:

```powershell
./Obsidian.AssetGenerator/Captures/CaptureMobAiTicks.ps1 -Fixture Obsidian.Tests/Assets/happy_ghast_ticks.json
```

The happy ghast is built, finalized and ticked as the camel is, with its `baby` or `age` set after its finalization.
Its rows observe the camel rows' 13 memories and `nearest_visible_player`, and in place of the camel's fields a
`ghast` object: its `age`, its `home` (or null), `homeRadius` and `noGravity`, the saved flag its flying move control
sets. An actor's row has `lastPoseTick` only for a camel.
Besides the camel oracle's actions, `snowball` puts a snowball in the player's main hand and `spectator` puts the
player in spectator mode, where the ghastling's player sensor no longer sees it.

The six scenarios, each with the ghastling at `[0.5,61,0.5]`:

- `ghastling_stroll_and_panic`, seed 201, level seed 2011, 240 ticks: flying strolls, with the player at
  `[0.5,61,24.5]` out of following range, then a hit at tick 140 and panic in the air. No row has a look target, so
  the stroll gate's other branch, a flight to what the ghastling looks at, isn't captured.
- `ghastling_prefers_player_then_adult`, seed 202, level seed 2021, 320 ticks: the player at `[0.5,61,-6.5]` and an
  adult camel (ID 2002, seed 203) at `[10.5,61,0.5]`; the ghastling follows the player, and once the player turns
  spectator at tick 220, the camel.
- `ghastling_tempted`, seed 204, level seed 2041, 200 ticks: the player at `[0.5,61,-8.5]` holds a snowball from tick
  20 to 120; the ghastling flies to the player's eyes.
- `ghastling_grows_up`, seed 205, level seed 2051, 140 ticks, age -60: it grows up at tick 60 a little above the
  floor, so the grown box drops onto it, and drifts on the input it last had as a ghastling.
- `ghastling_reload`, seed 206, level seed 2061, 180 ticks: reloads at 40 (where its saved yaw of 360 loads as 0) and
  100, and a hit at 70.
- `ghastling_grows_up_tempted`, seed 207, level seed 2071, 120 ticks, age -50: tempted by a snowball from tick 10, it
  grows up at tick 50 while following; the adult's tempt goal then takes over, and it reloads at 90.

`HappyGhastBrainReplay.ReplaysCapturedVanillaHappyGhastTicks` builds them as `CamelBrainReplay` builds the camels and
compares the construction and spawn draws, every field of every tick and each `saved` and `loaded` compound. Its
`born` list holds the mobs in the level that aren't the scenario's own, leaving out the ghast's reload replacement as
the capture does. It
leaves out two known gaps by name: step sounds and their draws ([mob step sounds](known-gaps/mob-step-sounds.md)) and
sounds beyond vanilla's hearing range ([camels](known-gaps/camels.md)). What the cases don't reach is in
[happy ghasts](known-gaps/happy-ghasts.md).

## Goat brain oracle

`goat_ticks.json` uses the same `worldMobScenarios` loop. Its `spawnGoat` and `spawnBrain` fields record the
goat immediately after spawn setup, before any tick actions. Each tick's `goat` object records `screaming`,
`leftHorn`, `rightHorn`, `age`, `pose`, `width`, `height` and `discardFriction`. Its brain observations append
`long_jump_cooling_down`, `long_jump_mid_jump`, `ram_cooldown_ticks` and `ram_target` to the shared memory list.
A present `ram_target` has a raw `[x, y, z]` value in the usual memory object.

A `goat_cooldown` action takes a `tick`, a `memory` of `long_jump_cooling_down` or `ram_cooldown_ticks`, and
a `value`. An integer sets the counter before the goat ticks. A JSON null erases that memory.

Any world-mob scenario with a `longJumpShuffleSeed` seeds the JDK shuffle used by the shared long-jump vector
calculation for the duration of the scenario. Each tick's `longJumpShuffleDraws` lists `[bound, index]` pairs in
call order. Each calculation takes three pairs with bounds 4, 3 and 2. Starting with `[65, 70, 75, 80]`, swap
positions `bound - 1` and `index` for each pair to recover the angle order. The pairs are present even when every
angle fails or navigation rejects the candidate after vanilla finds a vector.

Goat scenarios also accept `actor_place`, with an actor index and a `position`, and `mob_hurt`, with an
`amount` and an optional actor or player index identifying the attacker. A `set_block` action takes a block
`position` and a `block` ID, with `minecraft:air` for removal. It applies the default block state and
invalidates the path-type cache before the tick.

`observeGoatDetails` appends `attackDamage` and `inLove` to goat state. It adds each actor's `health` and
`motion`, plus `goat` and `brain` for goat actors. On a birth row, `goatBirths` links the newborn ID to
the sensor draws made while applying `childSeed`. The actor's brain on that row retains the two cooldowns
that vanilla gave it at birth. `hornDrops` records each new horn on its spawn tick with its entity `id`,
item ID, instrument ID, `position`, and initial `motion`. `broadcastOrder` orders the sounds and entity
events received by the player. On reload, `savedState` and `loadedState` record the goat's screaming and horn
tags as binary NBT in base64, alongside the existing brain save fields.

## Frog brain oracle

`frog_ticks.json` uses the same registered `worldMobScenarios` loop. It records frog spawn, idle and swim
activities, long-jump preference and fallback, tongue targeting and loot, breeding and frogspawn, reloads,
and conversion from a tadpole. Re-record it with the pinned 26.3 server jar.

```powershell
pwsh Obsidian.AssetGenerator/Captures/CaptureMobAiTicks.ps1 -Fixture Obsidian.Tests/Assets/frog_ticks.json
```

`constructedFrog`, `spawnFrog` and `spawnBrain` bracket COMMAND finalization. `spawnDraws` includes level
draws from the primary and then its actors. `nextSpawnLevel` records the continuation immediately after the
primary's finalization. `inlineShortValues` keeps short containers on one line.

The brain rows include the selected non-core activity, active set, running behaviors and registered frog
memories. Unit values are empty objects. `visible_mobs` lists the candidates in the cached snapshot's order
without evaluating its visibility predicate. Tracker and path details include the tracker cell, any tracked
entity ID, the path's destination, index and flags. The frog row includes pose and both the raw synced
`tongueTargetId` and the ID resolved through the level. The prey's raw ID can still be set on its removal tick.

Gate rows name IDLE, LAY_SPAWN and SWIM, seeded from `gateSeed` plus 0, 1 and 2 respectively. Each order lists
the original child slots in their current order, and `running` lists slots still running on that row. SWIM
keeps insertion order and takes no shuffle draws. Preferred jump search uses `longJumpShuffleDraws` with the
same swap encoding as goat. Actor rows include cube sizes, UUID and runtime ID, pose, health, position,
motion and their RNG continuations. Frog actors also include their brain and gate rows.

`frog_cooldown` sets or erases the long-jump or temptation counter. Placement actions can reset motion.
`frog_feed` invokes the equipped player's hand interaction with the frog or an indexed actor. `frog_load_pregnant`
adds Unit pregnancy to the saved Brain before native loading. `arenaBiome` sets the biome of the prepared arena
for variant selection. Each row uses vanilla's ordinary mob tick after applying the specified actions.

Reload rows include the saved and loaded Brain and selected tags as base64 NBT, plus the pre-tick loaded brain,
ordered entity IDs, top-level NBT keys and sensor draws. `frogspawn` records the native placement event and
its queued hatch delay in place. `drops` and `experience` report new loot stacks and XP values with their
spawn positions. The conversion row identifies the discarded tadpole and the registered frog before its first
tick. The newborn's unseeded UUID is represented in the fixture as `conversion:<runtime ID>`, with a separate
flag recording whether vanilla transferred the old UUID. The harness seeds the newborn's sensor offsets
and retains the variant and jump cooldown from native conversion finalization.

## Allay brain oracle

`allay_ticks.json` records whole vanilla 26.3 allays through `WorldMobTicks`. It covers matching and pursuing
an item, partial pickup that fills the slot, delivery to the liked player, idle flight and panic, note preference
and expiry, reload during vibration travel, and jukebox-driven duplication.

```powershell
pwsh Obsidian.AssetGenerator/Captures/CaptureMobAiTicks.ps1 -Fixture Obsidian.Tests/Assets/allay_ticks.json
```

Each allay tick applies the declared actions, runs vanilla block events, ticks the registered nonplayer
entities in join order, then ticks block entities. Items and mobs created during the entity pass first tick on
the next pass. A pre-tick interaction can create an entity in time for the current pass. `blockTickChunks`
lists the chunk coordinates that need native block-event and block-entity ticking. Every allay scenario also
keeps the chunks at its players' initial positions and scripted destinations forced. The capture skips the
normal player tick, so explicit tickets keep their entity sections visible to sensors. Before actions, the
native chunk sender delivers pending batches to the capture listeners so nearby entities pair with the
observer and can deliver packets such as take-item. Players remain stationary between actions.

The `brain` rows record the active activities, running behaviors, sensor counters, and registered memories.
`activityOrder` records which activity starts first at each priority. `allay` contains the held items,
inventory slot, flight inputs, last requested waypoint, gravity, vibration, jukebox and duplication state.
The common movement and random fields include navigation, position, rotation, mob and level draws, and gate
draws. The three level draw offsets mark the end of actions, block events and the entity pass. `players`
records each registered player's hands, inventory, location and game mode.

`allay_player_hold` and `allay_drop` take a vanilla item-stack codec object with an `id`, `count` and optional
`components`. `allay_interact` uses the indicated player and hand. `allay_drop` also supplies the entity ID,
position and pickup delay, with zero motion as the default. Item births preserve the pre-tick position,
launch motion and delay. The `items` rows include both live items and the terminal row of a discarded item.
`pickups` records the native count changes during the mob tick. `allayPackets` records the take-item, block
event, level event and particle packets received by the observer, with `broadcastOrder` also including sounds
and entity events.

`allay_play_note` attacks an actual note block. `allay_note_cooldown` sets the liked note's integer timer
before the brain ticks so the last positive, zero, erasure and fallback rows fit in a short trace. The
`reload` object records before and after state, including binary NBT in base64 and readable SNBT.
`allay_jukebox_start` inserts the declared disc through the native block entity and `allay_jukebox_stop`
stops the song with the disc still in place. `allayBirths` and `allayChildren` show the newborn's pre-tick
state and each subsequent native tick, including its seeded continuation and gate.

## Copper golem brain oracle

`copper_golem_ticks.json` records vanilla 26.3 golems taking a stack from a waxed copper chest,
depositing it in a trapped chest, retrying a deposit when matching chests are full or have only
part of the needed space, retrying sources after obstruction or a failed path, and queueing for a
double chest while a player has it open. The reload case follows a held stack, a chest stack and a
loose remainder through native save and load. The panic case records the idle gate and the hurt
sensor interrupting an open chest interaction. The weathering case records waxing, scraping and
conversion into a named statue. Re-record the fixture from the vanilla server jar with this command.

```powershell
pwsh Obsidian.AssetGenerator/Captures/CaptureMobAiTicks.ps1 -Fixture Obsidian.Tests/Assets/copper_golem_ticks.json
```

Tick actions run before scheduled block ticks, block events, registered nonplayer entities, and block
entities. The chest chunk is forced for native tick eligibility. Players stay registered and are moved
only by actions. An opener recheck can send its lid packet in the current tick. A block event that a
golem queues during its entity tick is first eligible for delivery on the following tick.

`spawnContainers` gives the complete slot list for each watched chest half. Later container rows
report only changed slots by index, using null for an emptied slot. Container IDs distinguish block
entity instances. Rows also give opener counts, the last lid target received by the block entity and,
for trapped chests, weak signal and direct signal upward.

The common position, motion, navigation and RNG rows are joined by the golem's transport target, mode,
frame, carried stack, weather state and absolute deadline. The brain rows include active activities,
sensor offsets and transport position memories with their remaining lifetime. Walk and look targets
include their tracker kind. The idle gate lists its current child order and the panic row exposes
the native deadline while that behavior is running. Level draw offsets mark
the end of actions, scheduled block ticks, block events and entity ticks. `pendingBlockEvents` shows
native queue snapshots. `golemPackets` contains delivered block and level events. `gameEvents` records
native game events with their actor IDs, and `broadcastOrder` orders these observations with sounds.

The reload case gives pre-tick `golemReload` and `storageReload` snapshots. Its constructor and load
offsets index that tick's mob draws. The watched chest and loose item are reconstructed from native
tags. A loose stack's birth row gives its stack, position, launch motion and pickup delay before it
ticks. The item ID tracks it through reload and later rows.

## Piglin brute brain oracle

`piglin_brute_ticks.json` records vanilla 26.3 brute spawn and sensing, home-directed walks, oak and copper
doors, target selection and melee, retaliation and alerting, universal anger, reload, and conversion.
Re-record it from the pinned server jar.

```powershell
pwsh Obsidian.AssetGenerator/Captures/CaptureMobAiTicks.ps1 -Fixture Obsidian.Tests/Assets/piglin_brute_ticks.json
```

The fixture applies actions at the start of each frame and ticks the registered nonplayer mobs in join order.
Players move through declared actions. The melee case also decrements their damage cooldown before actions.
`levelDrawOffsets` gives the cumulative draw count after actions and after each mob in tick order. The two
idle gates record their shuffled child indexes, running children, draws and continuation. Each actor has its
own seeded stream. `soundOrigins` follows the first player's sound packets in order. `broadcastOrder` also
includes delivered entity events and the native door game events.

`brain` records activities, running behaviors, sensor counters and memories. Memory values distinguish
unregistered slots, registered empty slots and present values with their remaining TTL. The visible-mob
value lists the snapshot's ordered candidates without evaluating visibility. Walk and look targets
include a typed tracker. Path observations include their target, nodes, previous and next positions, cursor
and reachability. `actionResults` records accepted damage and the anger and attack-target state immediately
after the hurt call, before any brain ticks.

The door cases create complete closed door pairs and record both block states, sounds and game events.
The lead brute paths toward a native retaliation target. The hold case places an inert brute at the threshold
and supplies its unfinished path in a declared action. The reload case shortens the existing anger TTL before
native save and load and records the packed memories, load draws and rebuilt pre-tick brain. The conversion case
declares exposure and immunity changes. It observes the newborn before its first tick, maps its fresh UUID
to `conversion:<runtime ID>` and seeds its continuation after native creation.

## Hoglin brain oracle

`hoglin_ticks.json` records 476 frames from vanilla 26.3. The ten cases cover adult and baby COMMAND spawn,
repellent sensing, pacification, herd retaliation and retreat, adult and baby melee, baby follow, reload,
breeding, and conversion to a baby zoglin.

```powershell
pwsh Obsidian.AssetGenerator/Captures/CaptureMobAiTicks.ps1 -Fixture Obsidian.Tests/Assets/hoglin_ticks.json
```

The harness applies the declared actions before each frame and ticks mobs in join order. Players are positioned
and switched between game modes by those actions. Each mob and player has an independent seeded random, and
hoglins have separate IDLE and AVOID movement gate streams. `levelDrawOffsets` marks the draw count after
actions and after each mob. `soundOrigins` and `broadcastOrder` give the first player's packet observations.

`brain` records activities, running behaviors, sensor counters and memory values with their TTLs. The visible-mob
snapshot lists ordered candidates without asking vanilla to evaluate visibility. `repellentSites` records the
actual blocks at the declared positions so the stored repellent can be compared across scans. The herd cases
add `herdSteps` with victim health and motion and the hoglins' attack, avoid, pacification, and breeding memories
after each mob's step. This exposes same-frame TTL decrements and the retreat broadcast before a rejected hit.

The fixture declares placement, incoming damage, shortened TTLs, the rejected victim's damage cooldown and
previous hit strength, and the exposure controls. The breeding case calls the native interaction with crimson
fungus and records whether the action consumed food, changed love, and made the parent persistent. It records
the newborn and XP at birth. On birth and conversion, the harness reads native state and packed memories before
seeding the continuation, and uses `birth:<runtime ID>` or `conversion:<runtime ID>` for the new UUID.
The reload case records the saved and reloaded NBT, rebuilt brain, and new sensor draws before the first tick.

## Piglin brain oracle

`piglin_ticks.json` records 14 ordinary piglin scenarios and 1,337 frames from vanilla 26.3.

```powershell
pwsh Obsidian.AssetGenerator/Captures/CaptureMobAiTicks.ps1 -Fixture Obsidian.Tests/Assets/piglin_ticks.json
```

Each case sets its spawn reason, seeds and gamerules in a stone arena in the Overworld. The harness uses the
registered-mob mode. It applies declared actions before each frame and ticks the mobs in join order. Players
stay registered and move through declared actions. Cases that declare player cooldowns step them before actions.
`constructedNbt` and `constructionDraws` record the seeded constructor prefix. `spawnNbt`, `spawnState` and
`spawnBrain` record native finalization before immunity and inert-actor overrides. Spawn fields retain item
components, sensor offsets and separate mob and level draws.

The trace records arm pose, equipment, health and motion, active and running behaviors, typed targets, navigation
and controls. Brain slots distinguish unregistered, absent and present values. Present slots include their TTL.
`actorSteps` shows combat memories before and after each actor ticks, with mob, player, level, gate and sound
random cursors after each actor. Gates record their native shuffled order, running child indexes and draws.
`actionResults` shows the synchronous effects of damage. `broadcastOrder` records the first player's sounds and
entity events in delivery order, along with door game events.

- `piglin_spawn_crossbow` and `piglin_spawn_sword` exercise the COMMAND equipment branches. Both spawn with
  gold boots. The sword case takes the extra weapon-selection draw. Their level spawn draws match.
- `piglin_spawn_baby` uses the level age roll. It records bare hands, the baby dimensions and movement speed,
  and the common spawn work including a hunt cooldown.
- `piglin_spawn_structure` uses STRUCTURE for creation and finalization. The piglin stays adult and bare,
  with the armor rolls and hunt cooldown still present in the trace.
- `piglin_idle_look_and_stroll` has a gold-armored player hold an ingot until tick 40. The piglin senses it,
  looks at the player, interacts with an inert piglin, and later takes a random stroll.
- `piglin_sword_chase_and_melee` starts with an unarmored player eight blocks away. It records target acquisition,
  the chase, knockback, swings and three hits with cooldown expiry between them.
- `piglin_target_priority` starts with a gold-armored player, an unarmored player and a farther wither skeleton.
  The piglin picks the skeleton first and the unarmored player after the next scan clears the skeleton memory.
  Retaliation then makes it acquire the gold-armored attacker through a wall.
- `piglin_retaliation_and_alerts` records immediate anger in a walled-off adult and a nearby brute. A baby and
  a distant adult receive no alert. A later hit on the brute broadcasts anger back to the ordinary piglins.
- `piglin_universal_anger` puts the lead and one adult behind walls from both players. The lead falls back to
  its attacker. The other ordinary adult and the brute pick the player they see. The brute's universal anger
  slot is unregistered.
- `piglin_avoid_zombified_and_zoglin` moves the two threats into view in turns. A scan interrupts the fight
  each time, then the piglin starts a flee path. Removing each threat from sensing clears the corresponding
  avoid target on a later scan while its TTL is still positive.
- `piglin_baby_hurt_and_nemesis_fear` distinguishes the baby's 100-tick retreat from an attacker from its
  later fear of a nearby wither skeleton. On the hit, nearby adults take the alert while the baby retreats.
- `piglin_hoglin_outnumbered_retreat` has four adult hoglins against three adult piglins including the brute.
  A hoglin hits during a player fight. The lead drops its attack and walk targets and avoids the hoglin.
  Its ordinary ally retreats from its own nearer target. The brute keeps fighting. Moving three hoglins away
  ends the lead's retreat when the visible count refreshes.
- `piglin_target_loss_and_death` records two gold-armored attackers dying with different forgiveness settings.
  A zombie then hits the lead, leaves follow range while UUID anger remains, returns, and dies while targeted.
  The case ends on the transition to celebration.
- `piglin_repellent_and_door` records a soul campfire going out and the later repellent scan. A fixed reposition
  and hit bring the piglin to a closed oak door. Slowness keeps it near the opened door until it closes the door
  itself. The trace includes both halves, sounds and game events.

`piglin_weapon_ticks.json` records five more scenarios and 860 frames from the same jar.

```powershell
pwsh Obsidian.AssetGenerator/Captures/CaptureMobAiTicks.ps1 -Fixture Obsidian.Tests/Assets/piglin_weapon_ticks.json -PiglinWeapons
```

The weapon capture uses the level's native entity tick list. `nativeTickOrder` shows which entities stepped
in each frame. An optional Java agent supplies declared RNGs when vanilla constructs arrows, items and
zombified piglins, and records projectile impacts. Vanilla computes launch motion, performs the impacts and
applies damage. Seed sequences are separate by entity type and advance by one per birth. Players remain
hand-controlled as in the first fixture.

`weapon` records item use and held stacks with their components. Crossbow frames also record the charging
flag, local attack phase and delay, and strafe input. `projectileBirths`, `projectiles` and `projectileHits`
connect arrows to their owner, launch draws, motion and impacts. Birth frames show zero ticks on the arrow.
`kineticWeapon`, `kineticAttackRange` and `spearContacts` record the spear's native components and contacts.
The associated frames include the engage and retreat memories and the target's health and movement.

- `piglin_crossbow_charge_and_shot` approaches an unarmored player. A fixed player move triggers a backward
  strafe during charge. The case records load completion, the countdown, the shot and the arrow hitting stone.
- `piglin_crossbow_interruption_and_recovery` uses real retaliation to keep the target through two temporary
  stone walls. One interrupts active use and the other stops the countdown with an arrow loaded. The piglin
  later swaps to a sword and restores the same crossbow, then shoots and hits the player.
- `piglin_golden_spear` uses the golden spear from COMMAND spawn. It records approach, successful contacts,
  repositioning and engage expiry. A fixed target move at expiry lets the piglin start a retreat path.
- `piglin_crossbow_reload_while_readying` saves a loaded crossbow and a shield in the offhand. The loaded
  stack and persistent anger survive the reload. The new brain reacquires its target, cycles through item
  use and shoots. `piglinReload` records the weapon and brain around save and load.
- `piglin_zombification` records an immunity reset and the adult and baby exposure thresholds. The adult
  drops a gold ingot received through interaction and the quartz in its inventory. `conversionBirths` and
  `itemBirths` show the replacements, transferred equipment, nausea and the initial dropped stacks. The
  following frames show the newborns and drops enter the tick order.

`piglin_item_ticks.json` records 14 scenarios and 1,697 frames of what an ordinary piglin does with items.

```powershell
pwsh Obsidian.AssetGenerator/Captures/CaptureMobAiTicks.ps1 -PiglinItems
```

The switch records that fixture unless `-Fixture` names another. The cases use the level's entity tick list and the
Java agent, as the weapon cases do. Players don't tick, so they never pick anything up. A piglin starts without the
persistence that the other captures give their mobs, so `persistent` shows which items make it stay.

`item_drop` puts a stack in the world as a new item entity, and `item_place` and `item_remove` move or discard it.
Every item entity draws from its own random, seeded from `itemSeed` up by one per item. `itemBirths` holds each new
one with its constructor draws. Its `phase` is `declared` for a drop the case names, `action` for one that an action
caused and `tick` for one the `source` mob made in its own tick. `itemEntities` follows each item to the frame it is
removed in. An item with a null `stack` is vanilla's empty throw: storing an item throws what didn't fit, even if
that is nothing.

`carried` shows each piglin's hands, eight inventory slots and item memories at the end of a frame.
`carriedAfterActions` shows the same after the frame's actions and before any mob ticks. `itemPackets` records pickups,
swings and equipment changes sent to the first player. `barterDraws` holds the 64-bit draws a barter roll took from the
random sequence of the loot table. The case seeds that sequence with `barterSeed` in the place of the world seed.
`barterSequence` and `barterState` show its state at the start and after each frame.

- `piglin_ingot_walk_and_barter` walks to an ingot five blocks away, admires it and throws the loot at a player it
  sees.
- `piglin_barter_without_visible_player` hides the player behind a wall. The loot, an enchanted book, goes towards a
  random spot nearby.
- `piglin_ingot_from_player` hands over an ingot by interaction. The piglin drops the shield from its offhand and
  refuses a second ingot while it admires the first. It takes the shield back once it has bartered.
- `piglin_loved_gold_worn_and_stored` admires a golden helmet and puts it on. A player then hits it while it admires a
  gold block, which goes into the inventory.
- `piglin_nuggets_and_full_inventory` stores a stack of nuggets, then fills up a part stack and throws the rest. It
  leaves nuggets on the ground once no slot has room.
- `piglin_food_and_cooldown` eats one porkchop of two and leaves the other for 200 ticks. A full inventory then stops
  it from eating until a slot is free.
- `piglin_weapon_and_armor_replacement` starts with bare hands. It holds nuggets, then an iron sword, then a crossbow,
  and refuses a stone sword. It swaps iron armor for diamond, refuses leather, and keeps gold over diamond.
- `piglin_baby_ingots` ignores leather and moves an admired ingot to its main hand. A hit during the second ingot
  stores the first and puts the second in the main hand. Both ingots keep their custom name.
- `piglin_hit_while_admiring` keeps its ingot when another piglin hits it and loses it when a player does. It takes no
  gold while it has a target. Once the player turns creative it takes an ingot, though admiring is still disabled.
- `piglin_unreachable_ingot` sees an ingot across a trench and gives up after about 200 ticks. It then won't walk to gold for
  200 ticks, but still takes an ingot within reach.
- `piglin_ingot_moved_and_removed` moves the ingot out of range and back. While it is too far the piglin starts and
  stops admiring in turns and keeps walking. It walks on to a removed ingot until its next scan.
- `piglin_item_death_drops` kills a piglin that admires an ingot. It drops the ingot, then its inventory in slot order.
- `piglin_item_reload` saves and loads a piglin that admires an ingot. The load moves the inventory to the first slots
  and merges two part stacks. The piglin finishes admiring and barters.
- `piglin_pickup_disabled` leaves an ingot at its feet while `mob_griefing` is off, and while its loot pickup flag is
  off.

`piglin_hunt_ticks.json` records 12 scenarios and 1,577 frames of piglins that hunt, celebrate, ride and guard blocks.

```powershell
pwsh Obsidian.AssetGenerator/Captures/CaptureMobAiTicks.ps1 -PiglinHunt
```

The switch records that fixture unless `-Fixture` names another. Every case also has the fields of the item cases.
Hoglins are immune to zombification, and the player is in creative mode except where a case needs an attackable one. A
case can start at its own `startGameTime`, because vanilla rolls for a dance with a random seeded from the game time.
`danceRolls` shows each roll. Neighbouring game times give nearly the same roll, so one outcome often holds for
hundreds of ticks.

`piglin_hunt_cooldown` sets or clears the hunted-recently memory. `piglin_ride_ticker` sets how many eligible ticks a
baby waits before it picks a mount. `block_break` and `block_use` run a player's real break and use of a block, and
`container_close` closes the menu. Their `actionResults` show the block states and who got angry.

`huntMobs` shows each mob's vehicle, passengers and boarding cooldown at the end of a frame. For a piglin it adds the
dancing flag, the ride ticker and the gate that picks what a rider looks at. `huntAfterActions` shows the same after the
frame's actions. `huntPackets` records passenger and dancing changes sent to the first player. The harness sends them
as vanilla does, before the mobs tick, so a change that a mob makes in its tick shows in the next frame. A hoglin's row
has its own state under `hoglin`. `lootDraws` and `lootStates` follow the random sequences of the tables a case names in
`lootTables`.

Riders tick within the tick of what they ride. `nativeTickOrder` lists them after it, and a step in `actorSteps` names
them in `riders`. A step's `hunt` and `combatMemories` are null when they match the step before. `indentedLevels` keeps
each field of a frame on one line.

The arena's chunks have vanilla's `FULL` status in every piglin capture, below `BLOCK_TICKING`, though their entities
tick. `Level.setBlock` reports a change to navigation only from `BLOCK_TICKING` up, so in these captures a piglin keeps
its path when a block breaks near it.

- `piglin_hunt_start` has an adult start a hunt. It draws cooldowns for itself, the adults it alerts and the adults it
  sees. One piglin that cannot hunt gets no anger, and one behind a wall does.
- `piglin_hunt_blocked` goes through a hoglin that cannot be hunted, an ally on cooldown, a piglin that cannot hunt, a
  baby and its own cooldown. It then hunts though three hoglins outnumber two piglins.
- `piglin_hunt_celebrate` kills a hoglin and celebrates without a dance. Both piglins eat a porkchop it dropped.
- `piglin_hunt_dance` hurts a hoglin, chases it as it flees and kills it. Both piglins dance. A hit by the other piglin
  changes nothing, and a hit by a player ends one celebration. The other lasts its 300 ticks.
- `piglin_kill_wither_skeleton` celebrates without a roll at a time that would give a dance, then turns on a player
  without gold.
- `piglin_baby_ride_and_hurt` mounts a baby hoglin and looks around. It stays on when the hoglin is hurt and gets off
  when it is hurt itself.
- `piglin_baby_ride_lost_mount` gives up on a mount that is too far away. It then loses one that grows up and one that
  dies, and waits out the boarding cooldown between them.
- `piglin_baby_stack` puts three babies on one baby hoglin. A fourth waits until the top one's ride ends. A hit on the
  middle one brings it and the one above it down.
- `piglin_guarded_block_break` breaks a gold block, then a barrel. Idle piglins within reach get angry even behind a
  wall. One that admires an ingot and one too far away don't.
- `piglin_guarded_block_universal_anger` angers a piglin at the player it sees and a walled-off one at the player who
  broke the block.
- `piglin_guarded_container_sight` opens a chest while wearing gold. Only the piglin that sees the player gets angry.
- `piglin_guarded_container_kinds` opens a crafting table and a blocked chest, which anger nobody. A chest, trapped
  chest, barrel, ender chest, shulker box and copper chest each do.

## Sniffer brain oracle

`sniffer_ticks.json` covers native construction and COMMAND finalization, idle look and stroll, two dig cycles,
failed site selection, interruptions, reloads, temptation, baby feeding and breeding. Re-record it with the pinned
26.3 server jar.

```powershell
pwsh Obsidian.AssetGenerator/Captures/CaptureMobAiTicks.ps1 -Fixture Obsidian.Tests/Assets/sniffer_ticks.json
```

The script enables the existing construction agent for this filename. Pass `-Sniffer` when capturing a copy
under a different name. Initial sniffer construction uses the scenario's mob seed in the native constructor.
Other actors such as the pig use the shared setup that reconstructs the seeded constructor draws. During the
ordered mob tick loop, the hook seeds item and XP orb constructors on the capture thread in constructor order
starting at `dropSeed`. A constructor called by a pre-tick action uses its normal random and its row may omit
construction draws. The agent's projectile and piglin capture paths still use the piglin thread-local.

The native `minecraft:gameplay/sniffer_digging` loot sequence starts from `lootWorldSeed`. Loot entry 0 is
torchflower seeds and entry 1 is a pitcher pod. `initialLootState` and `lootState` are the two 64-bit Xoroshiro
state words. `lootDraws` lists the sequence's underlying signed longs on the draw tick. Mob, level, gate and sound
random rows use the shared capture format.

`constructedSniffer` and `constructedBrain` precede placement and finalization. Setup forces the mobs' grounded
and persistent flags and applies any requested baby or age override after finalization. `spawnSniffer` and
`spawnBrain` record the lead after that setup. The lead's `nextSpawnRandom` and `nextSpawnLevel` also come from
that point, before actor finalization. `spawnDraws` includes the actors' finalization draws. `spawnActors`
records the actors after finalization and before their first tick. In each actor spawn snapshot, `randomDraws`
and `constructionDraws` share the same array.

The brain rows include the active set, ground-cell sniff target and ordered explored positions.
`visible_mobs.value` is the candidate list from the visible-entities memory. Explored entries are
`[x, y, z, dimension]`. The cycle preloads 21 entries before rising ends. Vanilla retains 20 old entries and
prepends the new underfoot cell, leaving 21 in the persisted list.

The `sniffer` object records the numeric state and drop deadline, entity tick count, age and baby flag, love
ticks, pose, dimensions, eye height, handedness, follow range, fluid flags, leash flag and vehicle ID.
`drops` and `experience` are separate post-tick arrays for new item stacks and XP orbs. They record IDs, spawn
positions, motion and any constructor draws. Item rows include the pickup delay. IDs and constructor draws
show construction order. Entity registration order lies outside the capture.

`broadcastOrder` records sound, entity event, level event and particle packets delivered to the observer,
along with sniffer-sourced game events delivered to the capture listener within its 24-block range. Item and
XP spawns are recorded only in their own arrays. Digging sends event 63 and emits periodic `entity_action`
game events. The digging game event uses the block centre, while the dig drop uses the integer block corner.
The periodic searching audio and digging debris are client effects.

Actions run before the mob tick. `sniffer_explored` sets the ordered explored list from local-world block cells.
`sniffer_cooldown` shortens the TTL of an existing sniff cooldown.

- `sniffer_feed` invokes the lead's or indexed actor's mob interaction directly with the player's main hand and
  records the result and hand counts. It skips the player reach check and the player's interaction game event.
  In `love_stops_digging`, the player feeds from out of reach.
- `sniffer_leash` and `sniffer_unleash` directly attach and remove the leash, bypassing lead item use and drops
  and the tied and untied sounds. `sniffer_ride` directly mounts the indexed actor, bypassing ride checks and
  the mount event. `sniffer_dismount` gets off the vehicle.
- `set_block` quietly replaces the block and invalidates the path-type cache. It suppresses neighbour, shape
  and placement effects. The manual tick loop skips scheduled fluid ticks. `hit` applies direct player damage
  from out of reach.
- `reload` saves the whole entity and loads it into a fresh entity with the old runtime ID. The capture puts
  the old mob's random stream into the replacement before loading, reseeds the rebuilt gate from the input
  seed and appends the replacement to the manual tick order. The row's `saved` and `loaded` fields contain the
  binary Brain compounds in base64. `snifferReload` records the replacement's sniffer state, brain, tick order
  and sensor draws before it ticks.

Scenario milestones:

- `adult_idle_look_and_scent` starts scenting with navigation active at row 14. Horizontal motion starts at row 15.
- `panic_while_digging` shows the reset at row 133 and the retained drop deadline of 248 through the final row 136.
- `adult_temptation_held` starts with a survival player seven blocks away holding torchflower seeds from tick 1.
  Following starts at row 19 and horizontal movement starts at row 21. Following lasts through row 118, well
  past 60 ticks. The player empties their hand at row 116, and the sniffer stops following and starts its
  100-tick cooldown at row 119. The capture ends at row 128.

## Breeze brain oracle

`breeze_ticks.json` records 38 scenarios and 1,217 tick rows against the pinned 26.3 server jar.

```powershell
pwsh Obsidian.AssetGenerator/Captures/CaptureMobAiTicks.ps1 -Fixture Obsidian.Tests/Assets/breeze_ticks.json
```

The filename enables the construction agent. Pass `-Breeze` for a copy under a different name. The agent
installs the mob's random before vanilla draws its UUID, yaw and four independent sensor delays. The capture
places the Breeze and uses normal `COMMAND` finalization, then seeds its idle gate. Actor and projectile
constructors also get seeded randoms.

The harness forces arena chunks into ticking visibility and runs the case's registered nonplayers through
`ServerLevel.tickNonPassenger` in the native entity tick list's order. It checks removal before despawn and
completes that callback even if despawn just removed the entity. `peaceful_despawn` shows the removed Breeze
entering entity tick 10. The harness advances game time directly, decrements scripted player damage cooldowns
before actions and skips ordinary player ticks. Players can receive damage and knockback, and their positions
change through scripted actions.

Level tick-rate, chunk-distance and empty-time gates, the outer vehicle dispatch and guarded entity tick are
outside this wrapper. It also leaves out weather, day-time and border progression, sleep, scheduled functions,
raids and dragon-fight updates, scheduled and random block/fluid ticks, chunk tickets and load/ticking, queued
block events, block entities, entity management ticks and tracker synchronization. The cases use no mounted actors.

`constructed` and `spawn` bracket placement and finalization. `brain.sensors` lists the countdowns in sensor
order. The visible-mob memory records the candidate list behind vanilla's lazy visibility wrapper.
`target_out_of_follow_range` loses its target on tick 3 and can reacquire the stale candidate until the attack
sensor rescans on tick 22. `player_sensor_first_and_target_loss` sees the player in the player sensor on tick 1
and assigns an attack target through the Breeze sensor on tick 4. Both nearest-living scans run on tick 6 of
`coincident_living_scans`.

Rows record navigation, the active brain, memory TTLs, pose, motion, rotations, collision and random continuation
after every entity in the row has ticked. Fluid flags and depth come from the entity's cached fluid processing.
`born` samples action spawns before the entity loop and native in-tick spawns after the spawning entity returns.
`projectiles` includes the final row of a discarded projectile, with `impacts` recording native hit dispatch.
`owner` gives the live owner ID and `ownerUuid` the stored reference UUID. The observer leaves the reference cache
untouched. `sounds.kind` gives `entity` with an entity ID or `position` with the decoded packet coordinates.
`packets`, `sounds`, `events` and `broadcastOrder` include deliveries to the first player's packet listener.
`gameEvents` comes from a listener with a 24-block radius. The explosion packet carries the burst sound and
particle. The Breeze's timers and random draws also advance for local audio and particles outside the packet stream.

- `shoot_open_water` starts charging on tick 4, launches on tick 20 and starts its cooldown on tick 25. The charge
  hits the player on tick 32. In `shoot_occluded_after_acquisition`, sandstone goes up on tick 11. That same shot
  hits the wall on tick 27 and its blast opens the watched fence gate.
- `slide_inside_ring` gets a combat walk target on tick 3, enters the sliding pose on tick 6 and finishes
  sliding on tick 10. `jump_clear` and `jump_obstructed_after_selection` inhale on tick 3, launch on tick 14
  and finish landing on tick 38. The wall in the obstructed case clips the path on tick 29.
- `jump_leaving_water` sets its leaving-water memory on launch at tick 14 and clears it on tick 15.
  `jump_grounded_while_wet` lands on tick 28 while that marker is present. `jump_landing_space_occupied`
  replaces the selected landing block before launch. `jump_all_angles_fail` raises gravity after target
  selection and records the failed launch and memory cleanup.
- `sight_grace_across_replacement` replaces a dead target with an occluded attacker and clears that attacker
  on the 101st combined negative sight check. `unreachable_200_201` advances game time after a native partial
  path so consecutive FIGHT checks sample unreachable ages 200 and 201. It is a clock-injected test of the timestamp
  comparison only: the 194-tick jump steps no entity, sensor or memory TTL, and it also carries Shoot past its
  deadline. The boundary under ordinary ticking is not captured.
- A dry levitation grant, a Hard shot and the strict 16-block Shoot cutoff have separate cases. Two real charge
  impacts distinguish damage from Breeze and player owners. With mob griefing disabled the Breeze burst
  still samples rays and pushes its shooter, and the watched gate stays closed.
- `hurt_cooldown_and_sensor_expiry` records a differential hit and the later independent clearing of HURT_BY.
  `hurt_and_target_replacement` retains its target after another player hits it, takes the two-tick hurt landing
  cooldown on tick 38 and picks that attacker on tick 41 after its original target dies.
- Reload actions use whole-entity NBT and keep the runtime entity ID. `actionResults` records both Brain compounds
  in base64 and the constructor and load draw ranges. The capture checks compound equality for ordinary reloads.
  Cases reload at rest, while charging or recovering, during shot cooldown, during a slide, while inhaling and
  during wet flight. `reload_unknown_brain_entry` injects one unknown key before load and records the re-save.

## Warden brain ticks

`warden_ticks.json` records 58 scenarios and 9,479 native Warden tick rows against the pinned 26.3 server jar.

```powershell
pwsh -NoProfile -File Obsidian.AssetGenerator/Captures/CaptureMobAiTicks.ps1 -Warden
```

`-Fixture Obsidian.Tests/Assets/warden_ticks.json` also selects Warden instrumentation. The probe compiles with
the other mob tick probes, seeds the Warden before construction, and records its level, mob, sound and shuffled
idle-gate draws. Use `-ScratchRoot` to place the run directory under a chosen parent. The default is the OS temp folder.

COMMAND scenarios finalize a bare Warden. TRIGGERED scenarios call the native spawn search with shrieker
arguments. The arena advances game time, runs synthetic damage, item-use, item-cooldown and Darkness clocks
for script-controlled players, applies actions in input order, samples Warden tracking and dispatches native
entity ticks. Player positions are pinned to the script except for passenger placement. Hit motion records the
immediate impulse. The outer level and player connection ticks, block and fluid ticks, and chunk IO are outside
this trace. The COMMAND idle case waits the full dig interval. A few other cases shorten it with `digTtl`.

Rows include brain activities, sensors, running controls, memory TTLs, navigation, position, rotation, pose,
combat state, per-suspect anger and listener selection and travel state. `emissions` merges selected native
packet sends to the first player with scripted launch records and the events heard by one immediate-delivery arena
listener with radius 48. `otherEmissions` provides that view for each additional player. Packet order is per
recipient. Traffic outside those packet classes or the arena listener's reach is outside this trace, as are
wire encoding and tracking updates for player movement. Named events, moves, health-zero deaths, unloads,
forced rides, equipment and launch setup are scripted. Snowball flight and impact run natively. `alreadyShot`
suppresses the earlier shoot event for landing cases.

Reloads pass the whole Warden through native in-memory save and load. The trace projects `Brain`, `anger`,
`listener`, `Pose` and `PersistenceRequired` with typed SNBT leaves. It checks Brain and listener tags and
compares typed anger entries with multiplicity regardless of list order. The replacement continues the mob
random stream, reuses the numeric entity ID, starts a fresh gate stream from the scenario seed and resets the
entity tick counter. The capture fixes the anger manager's initial UUID conversion phase to two updates by
default, with paired phase 0 and phase 2 cases. Heartbeat, dig debris and emerge debris run on the client.

## Villager POI ticks

`villager_poi_ticks.json` records 46 scenarios and 1,365 native villager tick rows against the pinned 26.3 server jar.
This replay contract and the committed trace take precedence over older scenario and handoff descriptions.

```powershell
pwsh -NoProfile -File Obsidian.AssetGenerator/Captures/CaptureMobAiTicks.ps1 -VillagerPoi
```

`-Fixture Obsidian.Tests/Assets/villager_poi_ticks.json` selects the same instrumentation. Use `-ScratchRoot` to
choose the parent directory of the server's working folder.

### Arena and tick order

The native dedicated server uses a flat plains overworld with a single air layer, structures disabled, and view
and simulation distances of 2. Prepare chunks X/Z −2 through 2 and wait for their entity sections to load. Reset
the inclusive arena X/Z −24 through 24 and Y 56 through 90 to sandstone at Y 56–59, sand at Y 60 and air above.
The probe drains the reset's POI updates and installs a fresh native POI manager, empty region store and distance
graph for each case. Results have no previous-case distance history.

The optional `remoteHome` setup specifies a loaded dimension and block position. Install a separate empty
native POI manager for that dimension during the case, insert a synthetic HOME record at the position and take
its one ticket. The remote record is an index stimulus. The only bed blocks in that case are in the overworld.

Apply `blocks` in input order as individual sandstone positions, then `fills` in input order as inclusive cuboids
of the specified block's default state. Apply `states` in input order as literal `state` strings. The baseline,
setup edits and literal `block` and `fill` actions all use 818 (`UPDATE_SKIP_ALL_SIDEEFFECTS` 816 OR
`UPDATE_CLIENTS` 2). The mask omits neighbor and analog-output notifications, and skips direct and indirect
neighbor shape updates, block-entity pre-removal effects and `onPlace`. Ordinary block-state, heightmap,
lighting and block-entity storage changes still apply. The level enqueues POI changes for actual state changes.
Invalidate the path-type cache for each written cell. Drain POI updates, reserve every `taken` count through
native exact-position `take` in states order, then settle lighting across the prepared chunks and set their
entity visibility to ticking. The optional `watch` flags select output positions in `states` order. Actions
drain POI updates after each literal write or completed fill. Fills during a row accept complete state strings.

Supply loaded, `FULL` block chunks for the prepared arena and ticking **entity** visibility. The latter is set
independently of block-chunk status. For literal edits, the client-update flag calls the server block-update
hook only for an applied change whose block chunk is at least `BLOCK_TICKING`. In this arena the literal seal
on `potential_job_timeout` row 24 leaves the installed path in place. The next path shown at row 55 is partial,
with a normalized target at Y 64. When the hook runs, it marks the chunk block changed, invalidates the cell's
path type, and asks tracked mobs to recompute only when the collision shape changes. A navigation with a
pending recomputation or without an unfinished, nonempty path declines. Otherwise the edited block center
must be strictly within the remaining node count of the midpoint between the mob and the path's end node.
Recompute uses the cached target and reach range. It defers if the navigation cannot update or at most 20 game
ticks have passed since its last recomputation. The navigation tick retries a pending recomputation. An eligible
recomputation with a cached target clears the old path, searches and updates its stamp. Apply the normal
notifications for other stimuli, including native sleep, under their own block-update flags.

The root supplies `startGameTime`, `playerSeed`, `soundSeed` and `dropSeed`. `version` and `jarSha256` identify
the recording and `inlineShortValues` controls its JSON formatting. Each `worldMobScenarios` entry supplies
`name`, `mob`, `ticks`, `dayTime`, `levelSeed`, ordered actor and arena inputs, and `actions`. The probe writes
`spawn` and `observations` from those inputs. Replay uses the authored setup and actions as stimuli. Spawn and
row snapshots, source distances, retry markers, emitted events and draw lists are observations for comparison.

After settling the arena, install the seeded scenario-level RNG and separate sound RNG, set the two clocks and
join a seeded unticked player at (0.5, 61, 18.5), ID 2100, in spectator mode. Its native packet listener observes
selected sends using vanilla's tracking and recipient selection. A game-event listener occupies (0, 64, 0) with
radius 48 and receives immediate events in range. The sleeping-player case changes the observer's game mode at
the authored action. It still uses this listener. Neither the observer nor separately spawned background entities
receive their own dispatch in this trace.

Construct the villagers in actor-array order with `COMMAND` reason and the actor's `seed` installed before
construction, including the first brain and its sensor timers. Assign the numeric `id`, snap to `position` with
zero yaw, pitch, head yaw and body yaw, and mark on ground. Finalize spawn natively, using local difficulty and
plains biome. The level stream supplies the follow-range modifier's two doubles when a modifier is missing and
the handedness float. Apply optional `baby` and `age`, then optional `profession` and `villagerLevel` followed by
a brain refresh. Set optional `xp`, seed gates and join the ticking list. XP or item drops use separate entity
streams starting at `dropSeed` and incrementing per construction. The spectator has its own `playerSeed` stream.
The spawn snapshot follows the joins and includes actor construction draws and level draws from finalization.

For each one-based row, collect its actions in input order and apply **all** clock edits before executing any
action. The row's game time is `startGameTime + tick + cumulative skipGameTicks`. A `dayTime` edit sets the
actual overworld clock for that row and ordinary rows thereafter advance it by one. Invalidate the environment
attribute tick cache and refresh sky brightness when setting the clocks. Reset trace buffers, apply the actions,
and, on an action row, sample `poisAfterActions`. Visit the native entity tick list, running its despawn check
and `tickNonPassenger` for the current tracked actors eligible for dispatch. A replaced entity rejoins that list
and adopts its new position in dispatch order. Finish the row with actor, emission and POI snapshots. The outer
level tick, automatic chunk saves and unloads, ordinary block and fluid ticks, player and connection ticks and
untracked entity ticks are outside this probe. Disk and cache changes during an authored POI action run explicitly.

### Authored actions

| Action | Stimulus |
| --- | --- |
| `clock` | Apply `dayTime` or add `skipGameTicks` as described above. The timeout and retry-expiry probes jump the test clock while executing only the authored number of entity ticks. |
| `block`, `fill` | Write one literal state or all positions between the inclusive corners. The literal occupancy setup can edit a bed head alone and creates no sleeper. The crowded bed scan authors five occupied pairs with free POI tickets to test the acquisition filter. |
| `job_memory`, `potential_memory`, `home_memory` | Install the named `GlobalPos` without a ticket operation, using the actor's current dimension or the explicit `dimension` field. Setup or a prior native claim accounts for the held tickets in the inconsistent-claim cases. The validation-radius case uses a deliberately missing HOME. |
| `snap`, `age`, `refresh_profession`, `blocked_since` | Move the actor to the exact test position with zero velocity and its existing yaw and pitch. Set native age or set profession and call the native brain refresh. For `blocked_since`, erase `WALK_TARGET` and stamp `CANT_REACH_WALK_TARGET_SINCE` to current game time minus `elapsed` before dispatch. |
| `sleep_villager`, `sleep_player` | Force native `startSleeping` at the supplied bed head. It propagates occupancy to both halves. The player first switches from spectator to survival. This supplies an actual occupant without the approach or sleep scheduling phases. |
| `completed_trade` | Complete a reward-enabled, unused offer of 20 wheat for one emerald with no second cost, 16 max uses, 2 XP and a 0.05 float price multiplier. Increment uses to 1 and set the ambient counter to −80 before dispatch. Draw one mob `nextInt(4)` for an orb worth `3 + result` XP, add 2 villager XP and spawn the orb using its separate drop stream. In `job_break_trained` row 37, the roll yields 0, XP becomes 2 and the level-one villager remains below the promotion threshold. The action has no trade customer, customer event, menu or inventory exchange. Dispatch advances the counter to −79. The action consumes the first of the row's three mob draws. |
| `kill`, `discard`, `reload` | Use native `kill` or `discard`, or save the native entity, remove it as `UNLOADED_TO_CHUNK`, and construct and load a replacement using `LOAD`. It reuses the numeric ID and mob stream, rebuilds its brain and gate streams, and starts at tick count 0 before dispatch. The `reload` action leaves the live POI cache in place. |
| `poi_ticket`, `flush_poi`, `reopen_poi` | Take or release one ticket at the supplied position. Flush via native section storage and synchronize its region writer. For reopen, save and unload the actor, flush and close the region store, and install a fresh manager over the same region directory. With `entityFirst`, load the actor before the region read. Otherwise read the region and warm the index before loading the actor. Optional `invalidate` inserts one synthetic record above the given position and marks the section invalid before flush. The probe checks the reopened sections against the flushed sections, then uses native `checkConsistencyWithBlocks` when an invalid section was authored. |
| `unload_poi_chunk`, `load_poi_chunk` | In the graph case, flush and synchronize the source chunk and evict its cache entries with a native distance update notification. A later native POI lookup reloads its records. The eviction is test instrumentation for the POI cache. It leaves the block chunk and other source in place. |

Loading uses the continuing actor stream through construction and all brain creation phases, including those
triggered by native deserialization and age or profession data. Before any dispatch of the resulting brain,
seed its gates. An in-dispatch refresh publishes the replacement brain and sensor state at the end of the row
with the old brain's gate trace for that dispatch. A refresh performed by an action seeds the replacement for
the same row's dispatch.

### Behavior gates and random streams

Gate IDs use `priority:activity:control-index`. Enumerate priorities ascending, activities in each priority's
native hash-map order and controls in their insertion order. The control index counts all controls in that bucket.
Assign `gateSeed + gate index` to each top-level gate in that enumeration, including ordered and inactive gates.
The adult order is `2:idle:0`, `3:meet:2`, `3:idle:3`, `3:idle:4`, `5:rest:0`, `5:rest:1`, `5:hide:0`,
`5:meet:0`, `5:pre_raid:0`, `5:idle:0`, `5:work:0`, `5:work:1`, `5:raid:0`, `5:panic:0`.
The baby order inserts `5:play:0` and `5:play:2` before `5:rest:0` and omits both WORK gates.

The trace exercises shuffled IDLE movement and look gates with 7 and 10 floats per shuffle, and REST
home-absent and look gates with 4 and 3 floats. A shuffled gate draws in its current child order and sorts
the list in place by the negative power of each draw raised to the reciprocal child weight. Ordered gates
consume no shuffle draws. After the start pass the running pass visits the snapshot of running controls,
including outgoing controls from an activity transition. The nested shuffled one-shot gates for MEET's
bell behavior, PRE_RAID's approach and RAID's victory movement are unseeded. None of these packages runs
in a recorded scenario.

### Observation schema

| Group | Encoding |
| --- | --- |
| Row and actor | The first actor's fields are flattened into `spawn` and each row. `actors` contains the additional snapshots in authored order. `tick` is the one-based observation index, `gameTime` is absolute, `dayTime` is the actual clock and `tickCount` is the actor's counter. `id`, `age`, `xp` and `villagerLevel` are integers. `villagerType` and `profession` are registry keys. `onGround`, `ai`, `health`, `pose` and nullable `removalReason` report current actor state. A discarded actor stays in its snapshot but leaves `dispatch`. A dying actor can remain in `dispatch` with its retained memories until removal. |
| Movement | `position` and `motion` are XYZ arrays. `rotation` is yaw, pitch, head yaw, with `bodyYaw` separate. After dispatch, `move.wanted` is the stored XYZ when `move.operation` is `MOVE_TO`, otherwise null. `look.wanted` is the stored XYZ when the look controller's post-tick cooldown is positive, otherwise null. `move.speed` and the `look.yawSpeed` and `look.pitchSpeed` caps are always read, including when the corresponding `wanted` is null. `jumpRequested` is the controller flag and `jumping` is the actor flag. `navigation` has ordered `nodes`, `next` node index and `reached` (`Path.canReach`), all null when there is no path. `done` is the navigation object's state and `target` its independently cached integer position or null. An empty node list represents an existing path with no nodes. |
| Inherited fields | `goals` and `targetGoals` contain `priority:class` descriptions of active goals. `target` and `controller` are entity IDs or null. `passengers` counts riders. `ambientTime` is the sound counter, `playerHealth` is the observer's health and `arrows` counts arrows in the fixed box from (−64, 0, −64) to (64, 128, 64). `meleePathDelay` and `stillTimeout` are generic probe fields and appear as null for these villagers. |
| Brain | `activity` is the lowercase active non-core activity or null. `running` enumerates live controls as gate-style IDs in brain visitation order. `sensors` maps each registry ID to its post-row countdown. `memories` uses registry IDs and values of null for unregistered, `"absent"` for registered and empty, or `{value, ttl}` for present, with null TTL for an indefinite value. Entity references are numeric IDs. Visible mobs contain the ordered candidates in the lazy visibility object. Walk targets encode `[x,y,z,speed,tolerance]`. Look targets are tracker positions. PATH is a list of node XYZ positions alone. Damage types are registry IDs. Global positions use `{dimension, pos}`. `nearest_bed` is a block XYZ array, secondary POIs preserve list order, and doors are sorted by the JSON representation of their global positions. |
| Random | Draw tuples are `[requested bits, returned integer]` from the legacy LCG. `nextMob`, `nextLevel` and each gate's `next` peek the next signed 32-bit draw without advancing. `actionMobDraws` counts the prefix consumed before dispatch. `levelDrawOffsets` gives the cumulative count after actions and again after each ID in `dispatch`. The `gates` array follows seed order. Each entry always has `id`, `draws` and `next`. `order` is present only if the gate drew to shuffle in that frame and lists original child indices in post-shuffle order. `running` and `runningChildren` are present together only when a child is running, with original indices and corresponding native class names in current child order. Omit these optional fields when their conditions are false. `soundDraws` shows the separate sound stream. |
| POI | `pois` uses the watch order. A missing `type`, `capacity` and `freeTickets` means no record. A watched bed half exposes `bedOccupied` independently. `block` has the diagnostic format described below. `sectionsToVillage` reads the floor-divided section containing `pos`. `adjacentSectionsToVillage` reads its same-X/Y, Z+1 neighbor. Distance reads drain pending graph updates. An untouched section starts at 7 and a section with propagated distance history can read 6 after sources are removed. `poisAfterActions` is present only on action rows. Optional `graphSections` specifies section XYZ inputs in order, with corresponding `graphDistances` after the normal snapshot. With remote HOME setup, `remoteHome` reports `dimension`, `pos` and the remote record's type, capacity and free tickets at spawn and after dispatch. `remoteHomeAfterActions` samples the same fields before dispatch on action rows. |
| Retry | `watchJobRetry` enables `jobRetry` on actor snapshots. `nextScan` is the native job acquisition clock. Each entry in `markers` has the marked block `pos`, `previous` attempt timestamp, `next` eligible timestamp and current `delay`. Use the position-keyed marker comparison and encounter-order rules under Row 17 replay boundaries. Clock values are absolute game ticks, and a rebuilt brain starts with an empty retry table. In `job_retry_batch`, `traceJobBatch` adds `jobBatch` on rows whose query checks any positions. `checked` is the order the query visits positions in its retry filter, before distance sorting. `batch` lists up to five distance-sorted pairs' positions passed to the native set collector. `failureOrder` lists the positions from those same pairs in the order used to seed missing markers after a failed path. |
| Results | `results` is in action order. Trade reports `actor`, `kind`, `uses` and `xp`. Player sleep reports `actor`, `kind` and `pose`. Reload and POI reopen report `actor`, `kind` and the save fields described below. |
| Emissions | `events` stores `[entity ID, event byte]`. `sounds` stores `id`, `volume`, `pitch` and signed 64-bit `seed` from the selected native sound or entity-sound packets. `gameEvents` has registry `id`, XYZ `position`, nullable entity `source` and nullable affected `block` diagnostic state. `emissionOrder` interleaves `event:<byte>`, `sound:<id>` and `gameEvent:<zero-based index>`. Retain signed 64-bit integers when reading JSON, separately from the floating-point movement observations. |

Compare floating-point observations exactly at their native precision. Parse rotations, look caps, health and
sound volume and pitch as IEEE 754 binary32. Parse entity position, velocity, wanted controller coordinates
and move speed as binary64. In a walk target, position is binary64 and speed is binary32. Compare discrete
values exactly as integers, including integral block, chunk and section coordinates printed with `.0`. Read
draw tuple entries and peeks as signed 32-bit integers, and clocks, timestamps and seeds as signed 64-bit
integers. Keep their full precision through JSON parsing and comparison.

For `block` in POI rows and affected blocks in `gameEvents`, use `Block{<namespace>:<id>}`. If the block has
state properties, append `[name=value,...]` with names in ascending order and serialized values, without
spaces. For example, a red bed head facing east is `Block{minecraft:red_bed}[facing=east,occupied=false,part=head]`.

The `brain.memories` projection contains exactly these registry keys, each prefixed with `minecraft:`.

- `mobs`, `visible_mobs`, `nearest_players`, `nearest_visible_player`, `nearest_visible_targetable_player`,
  `nearest_visible_targetable_players`, `nearest_visible_wanted_item`, `hurt_by`, `hurt_by_entity`,
  `nearest_hostile`, `visible_villager_babies`, `golem_detected_recently`
- `walk_target`, `look_target`, `path`, `cant_reach_walk_target_since`, `last_slept`, `last_woken`,
  `last_worked_at_poi`, `heard_bell_time`, `interaction_target`, `breed_target`
- `home`, `job_site`, `potential_job_site`, `meeting_point`, `hiding_place`, `nearest_bed`,
  `secondary_job_site`, `doors_to_close`

### Save and region comparison

Entity `saved` and `loaded` project `Brain`, `VillagerData`, `VillagerDataFinalized`, `Xp`, `Age`, `FoodLevel`,
`LastRestock`, `LastGossipDecay`, `RestocksToday`, `Gossips` and `Offers`. Emit null for any missing one of those
tags. The NBT projection sorts compound keys, represents lists as arrays and represents scalar and array
leaves as typed SNBT strings, including quoted strings and `[I;...]` integer arrays. Ordinary `reload` samples
`saved` and `poiSections` before unloading the original entity, and samples `loaded` from the joined
replacement before its first dispatch.

The `poiSections`, `writtenSections`, `readSections` and `reconciledSections` arrays use distinct watched
sections in first-watch order, skipping absent cache entries and cached empty optionals. Each row has
`section` as XYZ and `nbt` as the packed section. `diskChunks` uses distinct watched chunks in first-watch
order and only includes present region tags, with `chunk` as XZ and `nbt` as the raw chunk tag. In each packed
section and each raw chunk's `Sections`, compare the POI `Records` as a set keyed by decoded block position.
Compare each record's entire typed NBT, including which tags are present. The recorded list reflects the
native store's iteration order. Other arrays retain their specified order.

The `reopen_poi` row results follow this sequence.

1. Save and unload the actor. Apply optional invalidation, then sample `writtenSections`, flush and synchronize
   the writer, and close the old manager. Install a cold manager using the same region directory.
2. Sample `coldSections` and `coldDistance`. The distance reads the section containing the first watched
   position. When `entityFirst` is true, load the actor now and sample `sectionsAfterEntity` immediately.
3. Read raw `diskChunks` from the region before warming the cache. `regionPois` is the watched POI snapshot
   that warms the index. Read `readSections` after that snapshot, before reconciliation. With `entityFirst`
   false, now load the actor and sample `sectionsAfterEntity` immediately.
4. Reconcile the invalidated section against blocks and read `reconciledSections` if invalidation was authored.
   Sample `loaded` before dispatch, after these steps.

`coldSections` and `sectionsAfterEntity` count cache entries including cached empty sections. In the two
recorded reopen cases, `sectionsAfterEntity` is 0 for entity-first and 24 for region-first. Warming the one
watched chunk caches a value or empty entry for every vertical section.

### Row 17 replay boundaries

Compare spawn and every observation through the last whole row listed below. Row 17 owns CORE, IDLE and POI
claims. Seven cases enter REST by the end of the row-21 start pass. For their remaining rows compare `brain.activity`,
`minecraft:home` for each villager, and all watched block, occupancy, POI record, ticket and distance fields in
`pois` and in `poisAfterActions` when present. Also compare the unreachable timestamp in the two `blocked_home`
cases, `remoteHome` and `remoteHomeAfterActions` in `blocked_home_other_dimension`, and the occupant's sleeping
pose from the actor snapshot or `sleep_player` result in the two native sleep stimuli. The bedtime, work,
social and raid packages have their own replay rows in the plan.

The recorded `markers` array is in native map order. Compare markers by decoded position, including
previous/next stamps and delay, and compare `nextScan` exactly. For `traceJobBatch`, the replay
adapter enumerates and checks the live query's pre-filter membership before visiting it in recorded
`checked` order. Run the actual retry filter, distance sort and cap and compare the ordered `batch`.
When the search actually fails, verify batch membership before visiting its set in recorded
`failureOrder` to seed missing markers. Run the action, search, RNG and retry logic normally. Observe
and compare the actual marker transitions, draw tuples, counts and peeks. Treat encounter arrays as
test inputs for ordering only.

For `job_retry_batch`, check the draw-to-marker relation against the recorded encounter arrays. On row 17 the
five candidates seed markers in `failureOrder`. On row 52 all five older markers are due and take their bump
draws in `checked` order. The freshly added site takes its draw on failure, after those bumps. For each draw,
add `40 + nextInt(40)` to the prior delay, starting at zero for a new marker and capping at 400. The five
initial pairs share a type holder and section, and their coordinate hashes differ by multiples of 32. The
recorded pairs fit one hash bin in the capture JVMs. A different holder identity hash can change the bin
distribution, so the trace includes the encounter order needed to interpret the draws.

| Scenario | Last whole row | Checkpoint and any later projection |
| --- | ---: | --- |
| `job_claim` | 61 | Composter reserves at 17, promotes to farmer and emits event 14 at 59. |
| `one_job_two_adults` | 37 | Actor 2001 gets the sole ticket at 4 and promotes at 17. Actor 2000 stays unclaimed. |
| `duplicate_job_prefers_more_xp` | 18 | Both actors receive the same job memory at 1. At 16 the zero-XP farmer loses the claim and resets. The ticket count stays held. |
| `job_break_untrained` | 42 | Promotion at 31. Breaking the composter on 39 clears JOB_SITE and resets the profession. |
| `job_break_trained` | 43 | The synthetic trade hook at 37 increments uses to 1 and XP to 2. Breaking the job on 39 clears the claim and retains the level-one farmer. |
| `bed_claim_and_occupancy` | 21 | HOME is claimed at 15. A literal head-only occupancy edit at 19 creates no sleeper. REST projection 22–24 shows claim erased and ticket free with head still occupied. |
| `bed_break_clears_home` | 21 | HOME is claimed at 15. At 19 both halves and the record disappear. REST projection 22–24 shows the stale memory erased. |
| `meeting_claim` | 20 | At 18 the bell goes from 32 to 31 free, with event 14 and source/adjacent distances of 0/1. |
| `unreachable_job_retry` | 91 | First scan at 17 records a backoff deadline of 18085. The path opens at 28, but scan 52 skips the marked candidate. Row 89 takes the ticket and starts pursuit with walk/look writes. The move sink installs the job path at 90. |
| `potential_job_timeout` | 56 | Pursuit starts at 17 and the route is sealed at 24. Synthetic game time jumps to 19217 on 54, with the hold intact. At 19218 on 55 pursuit stops and releases, with a stale walk target still possible. |
| `death_releases_claims` | 44 | Native kill at 41 restores the free job, home and meeting counts to 1, 1 and 32 before dispatch, emits event 3 and retains the former memories in the dying actor. |
| `death_releases_potential_job` | 20 | Native kill at 18, immediately after acquisition, restores the free job ticket before dispatch and leaves the former potential memory visible. |
| `discard_retains_claims` | 38 | Discard at 37 clears memories, leaves the ticket held and removes the actor from dispatch. |
| `reload_retains_claims` | 43 | Entity reload at 39 keeps HOME, JOB_SITE and MEETING_POINT and the live POI counts. The replacement dispatches at tick count 1. |
| `baby_bed_no_job_or_bell` | 23 | The bed begins reserved. NEAREST_BED sees it at 17 while HOME, job and meeting slots stay absent. |
| `nitwit_bed_and_bell` | 21 | HOME at 15 and MEETING_POINT at 18. The composter stays free and profession stays nitwit. |
| `bell_last_ticket` | 20 | Setup holds 31 bell tickets. The second actor starts at (14.5, 61, 12.5). Actor 2000 claims the last ticket at 9 and the other remains unclaimed. |
| `poi_region_entity_first` | 43 | Flush at 37 and release one bell ticket at 38. At 39 reload the actor into an empty cache, load the region with job/home/bell counts 0/0/30 and reconcile the invalid section against blocks. The unbacked record disappears and the retained counts persist. |
| `poi_region_region_first` | 43 | Same dirty release. At 39 load the region into the fresh index before the actor, with counts 0/0/30. The entity load preserves the same claims and counts. |
| `job_mixed_candidates` | 20 | Seven jobs of two types span sections (0, 3, −1), (0, 3, 0) and (−1, 3, 0). At 17 the scan selects a reachable barrel over closer sealed composters and more distant free jobs. The occupied-bed case isolates the cap and the retry cases check timestamped failures. |
| `job_retry_progression` | 91 | Keep the composter sealed. Scans at 17 and 52 show a new marker and a backoff skip. At 89 the due retry grows from 68 to 147 ticks. On 90 the 400-tick clock advance expires that marker and creates a new one with delay 77. |
| `occupied_beds_fill_candidate_batch` | 55 | Five closer occupied but untaken bed heads consume the first batch. Remove them at 16. The farther free bed at (9, 61, 0) is claimed at 49. |
| `job_equal_path_tie` | 20 | From the snapped origin, the two workstations are equally distant with symmetric flat approaches. The east composter wins at 17 with the south ticket still free. |
| `job_scan_radius` | 18 | From snapped X 24, the X −24 composter at the same Z is exactly 48 blocks away. It is reserved on 17. The adjacent Z+1 barrel is outside the radius. |
| `job_scan_outside_radius` | 18 | Only the outside barrel remains. The due scan at 17 produces neither a reservation nor a retry marker. |
| `yield_job_none` | 22 | With the composter already held, inject the giver's potential at 18. The qualified jobless farmer receives potential and walk/look targets. The giver clears its potential and the count remains held. |
| `yield_job_different` | 22 | At 18 the candidate already holds another composter. The giver keeps its potential, with no transfer or count change. |
| `yield_job_same` | 22 | At 18 the only candidate already holds this job. The giver clears potential and the other actor keeps the original claim without receiving another ticket or potential memory. |
| `blocked_home_deadline` | 21 | REST projection 22–24 shows HOME held at elapsed 1200, then erased and the ticket released at 1201 with the failure stamp set to the current game time. Each action computes the injected stamp from that row's time and elapsed input. Both yield 16822. |
| `occupied_home_villager` | 21 | Actor 2001 has the native HOME hold from 11. The awake actor retains its synthetic duplicate HOME after row 21. Native sleep and validation on row 22 occupy both halves and erase the awake claim while the sleeper and ticket remain. Compare that projection on 22–23. |
| `occupied_home_player` | 21 | REST projection 22–23 shows native player sleep, both halves occupied and the awake villager's claim erased with its ticket returned. |
| `duplicate_equal_xp` | 24 | Three XP-2 farmers receive the same JOB_SITE. In dispatch order 2000, 2001, 2002, only 2001 retains it at 16. The hold stays fixed. |
| `duplicate_equal_xp_reverse` | 24 | Reverse that roster's construction and dispatch order. Only 2000 retains it at 16. |
| `baby_takes_free_home` | 16 | The baby claims the free bed and emits event 14 on 15. |
| `baby_grows_with_home` | 19 | The same baby claims at 15. Setting age to −1 at 16 crosses into adulthood on that dispatch, rebuilds the brain and preserves HOME and its held ticket. |
| `poi_distance_graph` | 5 | Two sources, section shifts and a 3D diagonal. Eviction and restore on 2 and 3 change the first source section from 0 to 3 and back to 0. Releasing both sources at 4 and 5 leaves propagated sections at 6 and the untouched remote section at 7. |
| `potential_removed_before_promotion` | 22 | Composter held on 17 is removed on 18. The pending memory clears with the vanished record. |
| `potential_retyped_before_promotion` | 22 | Replace the held composter with a barrel at 18. The new ticket is free. At 19 the snapped villager promotes to fisherman with the barrel's ticket still free. |
| `potential_interrupted_by_refresh` | 22 | At 18 a forced profession refresh stops existing pursuit and clears potential while returning the ticket. Subsequent controls use the replacement brain. |
| `potential_reloaded_during_pursuit` | 22 | Save and reload at 18 with the potential memory held. Native persistence retains both pending memory and the held ticket across the actor replacement. |
| `level_two_without_xp` | 2 | A level-two farmer with XP zero keeps its profession without a job. |
| `home_validation_radius` | 21 | REST projection 22–23 tests a missing HOME at exactly 16 blocks from the snap, where the memory survives. At 15 blocks on 23 it is erased. |
| `job_promotion_radius` | 4 | A pending reservation survives a snap at exactly 2 blocks on row 1 and promotes inside that radius on row 2. |
| `job_retry_batch` | 52 | At 17 five buried composters all remain free and get markers. At 52 (`gameTime` 18097) all five markers advance, including (11, 61, 2) whose delay grows from 57 to 133 even though the new nearer site displaces it from the five. The new site gets a marker with delay 52. |
| `job_same_pop_tie` | 17 | At 17 the first popped node (3, 68, 3) reaches both (3, 67, 3) and (4, 68, 3) at range 1. Both paths have one node. The reached-set tie goes to the east composter at (4, 68, 3), which is reserved and promoted to JOB_SITE. The lower composter stays free. |
| `blocked_home_other_dimension` | 21 | At 22 inject Nether HOME and a 10-tick failure age. REST erases HOME, sets the failure stamp to 18022 and returns the Nether ticket. The overworld bed at the same position retains its held ticket. |

## Villager rest ticks

`villager_rest_ticks.json` records 36 scenarios and 1,147 native villager tick rows. The arena, actor ordering,
clock edits, gates, memory encoding and save projection follow Villager POI ticks.

```powershell
pwsh -NoProfile -File Obsidian.AssetGenerator/Captures/CaptureMobAiTicks.ps1 -VillagerRest
```

`-Fixture Obsidian.Tests/Assets/villager_rest_ticks.json` selects the same instrumentation. The root flag
`villagerRest` enables the additions below. The spectator observes from (0.5, 61, 12.5), within range of the
work-site sound.

### Additional inputs and observations

| Input | Replay stimulus |
| --- | --- |
| Actor `motion` | Optional initial XYZ velocity, set after spawn finalization. The downward increment lets the actor finish its first dispatch grounded before the walk sink tries its path. |
| Actor `offers` | Ordered native offers initialized with each `uses`, `maxUses` and `demand`. Each trades 20 wheat for one emerald with no second cost, 2 XP, and a 0.05 float price multiplier. Offers are installed directly so they consume no trade-generation draws. |
| Action `hurt` | Apply the given `amount` as generic native damage to the actor. |
| Action `last_woken` | Set the indefinite `LAST_WOKEN` timestamp to current game time minus `elapsed`. |
| Action `use_offer` | Increment uses of the zero-based `offer` by `count` through the native offer. This models an already-used offer without a customer, XP, or trade feedback. |
| Scenario `brownianSeed` | Record `brownianDraws` as `[bound, result]` tuples for the native indoor walk's separate JDK shuffle stream. The probe seeds that stream for this control and restores the original stream after the case. |
| Scenario `brownianProbes` | On row 1, `brownianBeforeDispatch` records `bodyClear` and, for each listed position, the native `seesSky` and `standable` checks. The probes run before the actor's dispatch. |
| Scenario `tradeSequence`, `tradeWorldSeed` | Start the named server trade sequence fresh with the given world seed, record its raw signed 64-bit draws in `tradeSequenceDraws`, and restore its prior state after the case. The level, mob, gate and sound draws stay in their own fields. |
| Scenario `watchBedValidation` | Add `bedsAfterActions` on action rows with each actor's `id`, `sleepingPos` and `boundingBox` in authored order. This precedes dispatch and the sleeper's first-tick recentering. |
| Scenario `watchBedJump` | Add `bedJump` on actor snapshots. It maps each gate ID with a running jump child to its target `bed` XYZ, remaining `reachTicks` and `jumps`, and `cooldown`. An empty map means no running jump child. |

Actor snapshots add `sleepingPos` (block XYZ or null) and `boundingBox` (`[minimum XYZ, maximum XYZ]` in binary64).
For actors with installed offers they include ordered `offers` (`uses`, `maxUses`, `demand`), `lastRestock`,
`restocksToday`, `lastRestockCheckDay` and, when the brain has the work control, `lastWorkCheck`. The work and
restock timestamps count game ticks. `lastRestockCheckDay` counts periods of the overworld day timeline.
Reload results also project typed `sleeping_pos` from the saved and loaded NBT.
Scenarios with `tradeSequence` also record the full native `generatedOffers` serialization, with null while the
offer list is absent. Reading the snapshot leaves lazy generation to the villager.

Rest snapshots, including existing rows, add `levelEvents` in packet order with numeric `type`, `data` and block
XYZ `position`. Each packet also adds `levelEvent:<type>` to `emissionOrder`. On a composter event during villager
dispatch, `restockAtComposterEvent` records the actor's ID, today's restock count and any existing offer uses at
packet delivery. A villager's `block_close` game event includes its `sourcePose` at delivery.

### Scenarios

| Scenario | Evidence |
| --- | --- |
| `sleep_walk_to_claimed_bed` | The walk target appears on row 1. Sleep starts on row 50, gives the actor a sleeping box and position, stamps `LAST_SLEPT`, and sets occupancy on both bed halves. |
| `sleep_wake_at_schedule_change` | The daytime edit is on row 5. The running sleep control wakes the actor on the REST-to-IDLE transition at row 21 and clears occupancy. |
| `sleep_hurt` | Generic damage on row 5 wakes the sleeper and reduces health to 18. |
| `sleep_bed_removed` | Row 5 removes both halves, forgets `HOME` and wakes the sleeper at its current position. |
| `sleep_bed_removed_after_reload` | Row 5 reloads the sleeper in REST with no running sleep control. Row 6 removes the bed, clears the claim and wakes the villager. |
| `sleep_bed_replaced` | The new blue bed is unoccupied from row 5. The sleeping position, pose and claim persist. |
| `sleep_closes_remembered_door` | The villager opens and remembers the oak door while walking on row 28. Row 36 closes both halves, consumes a level pitch draw, plays the close sound and emits `block_close` while standing. The villager ends the row sleeping with an empty door set. |
| `sleep_recently_woken` | Rows 1 and 2 block sleep at 98 and 99 ticks after waking. Row 3 allows it at 100. |
| `sleep_reload_in_rest` | Row 5 preserves the saved sleeping position and resumes with a new brain while the bed stays occupied. |
| `sleep_reload_before_wake` | Reload at row 5, entry into IDLE at row 26 and CORE wake-up at row 27. |
| `validate_bed_other_sleeper` | The awake claimant loses `HOME` on row 1. The other sleeper preserves the ticket. |
| `validate_bed_sleeping_box_hits` | The offset sleeping box still overlaps the head on row 1 and preserves the ticket. |
| `validate_bed_sleeping_box_misses` | The offset sleeping box misses the head on row 1, although the standing box at that position would intersect. Vanilla releases the ticket. |
| `rest_without_claim_walk_to_closest_home` | The fallback targets a bed with its ticket taken on row 1, walks from row 2 and drops the target on row 23. |
| `rest_closest_home_more_than_four` | The first batch on row 1 searches the four enclosed homes and writes no target. Row 106 selects the fifth, accessible home. Navigation starts on row 107. |
| `rest_without_claim_walk_indoors` | Row 1 records the 26 shuffle choices and the selected walk target under the roof. |
| `rest_brownian_partial_roof` | Row 1 skips standable glass exposed to sky and covered air with no standing face. It selects the covered sandstone step. Row 2 starts a path that can reach the cell above the step. |
| `rest_brownian_colliding_body` | Row 1 uses the same shuffle and candidate positions. An overhead block overlaps the actor, so the walk sets no target. |
| `rest_without_claim_walk_to_village` | Rows 1–2 choose targets that improve the distance to a claimed bell's section. Navigation begins on row 3. |
| `play_bed_jumps` | The baby starts toward the bed on row 1. Its six jump requests are on rows 23, 34, 41, 47, 53 and 64, and the control stops on row 65. |
| `play_no_bed_in_range` | PLAY runs in an arena with no bed POIs and starts no jump control. |
| `play_bed_unreachable` | The baby scans on rows 1 and 21 with a bed four blocks away inside a sealed enclosure. `NEAREST_BED` stays absent and no jump starts. |
| `idle_bed_jumps` | The IDLE gate starts a four-jump budget on row 1. Row 23 uses the first jump. |
| `play_reload_during_bed_jumps` | The baby has one jump left on row 59. Reload on row 60 discards the running control and the nonpersistent nearest-bed memory. |
| `work_restock_used_offers` | WORK begins on row 21. Row 22 plays the librarian sound and updates both offers' demand. The work run ends on row 83. Rows 84–85 show the stroll to and around the site. |
| `work_check_cooldown` | Work starts on row 22. At rows 84 and 85 the elapsed game times are 299 and 300, with a new work start on row 85. |
| `work_without_used_offers` | Row 22 works and plays its sound with the initial uses and demand unchanged. |
| `work_first_time_generates_offers` | Row 22 generates two novice librarian offers from four draws on the named trade sequence. The offers have zero uses and the restock count stays zero. |
| `work_first_time_catchup_generates_offers` | On row 22, the clock has passed the half-day threshold. Catch-up generates the same two offers and reduces each demand to −24. |
| `work_outside_restock_range` | At row 22 the successful work coin stamps the check clock before the range check fails. The worker gets a walk target and retains the used offer. |
| `work_restock_gap_and_daily_limit` | Rows 22 and 26 restock. Row 24 refuses a restock at exactly 2,400 elapsed ticks. Row 36 works beyond the gap with a used offer and refuses the third restock that day. |
| `work_restock_gap_plus_one` | Row 24 accepts a second restock at 2,401 ticks after the first. |
| `work_restock_new_day_catchup` | Row 24 observes the next timeline day, clears uses, updates demand for the missed restock and resets the count. Row 37 performs the new day's first regular restock. |
| `work_restock_half_day_catchup` | Row 24 is exactly 12,000 game ticks after the previous restock and leaves the count intact. Row 26 catches up on the same timeline day. |
| `work_reload_restock_state` | Save and load on row 23 preserve offer state, the count and the last restock timestamp. The transient clocks start at zero and the row-24 work still honors the restock gap. |
| `work_farmer_at_empty_composter` | Row 22 plays the farmer sound and sends level event 1500 with data 0 at (4, 61, 0). At delivery the first offer still has three uses and the restock count is zero. By the end of the row the offer is reset and the count is one. |

## Villager farm ticks

`villager_farm_ticks.json` records 50 scenarios and 3,718 native villager tick rows. It uses the Villager POI
arena, brain and clock setup, and the Villager rest observer position and level-event capture. In addition to the
villagers, dispatch each case's loose items through the level's native entity tick list. Outer level ticks,
including random crop growth and the composter-ready scheduled tick, remain outside the capture.

```powershell
pwsh -NoProfile -File Obsidian.AssetGenerator/Captures/CaptureMobAiTicks.ps1 -VillagerFarm
```

The fixture basename also selects the instrumentation. The root `villagerFarm` flag enables the fields below.

| Input | Replay stimulus |
| --- | --- |
| Actor `inventory` | Ordered `{slot, item, count}` entries set native slots after spawn finalization. Entries use plain item stacks with default components. |
| Scenario `items` | Ordered `{id, item, count, position, pickupDelay}` entries create loose item entities after actor joins, before the spawn snapshot. Initial velocity is zero and pickup delay defaults to zero. Native drops get their normal velocity and delay. |
| Scenario `mobGriefing` | Override the native game rule for the case. The default is true. |
| Scenario `lootTables`, root `lootSeed` | Fresh native named sequences for the crop loot tables used by each case. Each sequence is restored after the case. |
| Actor `offers` | Uses the rest fixture's offers stimulus. Work cases supply an offer array to isolate their item operations from lazy trade generation. |
| Action `secondary_memory` | Set indefinite SECONDARY_JOB_SITE from the ordered `sites` array of `{dimension, pos}` objects. |
| Action `item_cooldown` | Set ITEM_PICKUP_COOLDOWN_TICKS with both its value and its memory expiry set to `ttl`. |
| Action `clear_targets` | Erase the actor's walk and look memories before dispatch. |

The existing `pois` and `poisAfterActions` include watched crop, farmland and composter block states. For
intermediate composter changes, use the affected state in the ordered `gameEvents` entries. Each actor adds
`inventory` in slot order, `mainHand` and the item pickup cooldown in `brain.memories`. Slots and held stacks
are `{item, count}` or null. Reload results add the typed native `Inventory` list. Actors with nonempty offers
also include the rest fixture's offer and work-clock observations.

Each row adds `items`, sorted by ID, with stack, position, motion, pickup delay and age. `itemDispatch` gives
the order of item ticks and `itemTakes` gives packet triples `[item ID, collector ID, count]`.
`farmTimeline` interleaves the two entity dispatch kinds, the traced control starts and stops, seeded draws,
and references to the sound, game event, level event and pickup observations. LCG draws are `[bits, value]`;
crop loot sequence draws are signed 64-bit values. The optional Java call site aids diagnosis of level draws.
The existing `levelDraws`, `mobDraws`, `gates`, `soundDraws` and `emissionOrder` keep their earlier schema.

### Scenarios

| Scenario | Evidence |
| --- | --- |
| `harvest_ripe_with_seeds` | Row 42 breaks wheat and drops the loot. Row 43 plants from inventory, row 53 collects the drops, and row 103 ends the run. |
| `harvest_ripe_without_seeds` | Row 42 breaks the crop. The plot stays bare until pickup on row 53 provides a seed for row 54. The run stops on row 103. |
| `plant_wheat_seeds` | Row 42 spends one seed and plants age-zero wheat. Row 103 stops. |
| `plant_beetroot_seeds` | Row 42 spends one seed and plants age-zero beetroots. Row 103 stops. |
| `plant_carrot` | Row 42 spends a carrot and plants age-zero carrots. Row 103 stops. |
| `plant_potato` | Row 42 spends a potato and plants age-zero potatoes. Row 103 stops. |
| `plant_torchflower_seeds` | Row 42 spends one seed and plants age-zero torchflower crop. Row 103 stops. |
| `plant_pitcher_pod` | Row 42 spends a pod and plants the age-zero lower pitcher crop. Row 103 stops. |
| `harvest_unripe_only` | The sensor finds farmland on row 37. With only unripe wheat, the harvest control stays stopped and seeds stay in inventory. |
| `harvest_multiple_positions` | Row 47 chooses the bare plot and row 53 plants it. Rows 54 and 77 retarget, with beetroot broken and replanted on 75–76. An authored snap puts the farmer within reach of the third target on row 98. It breaks and is replanted on 98–99. The run stops on 108. |
| `harvest_mob_griefing_off` | The farmer remembers farmland on row 37 with harvesting disabled by the rule. Ripe wheat and seed count stay fixed. |
| `harvest_wrong_profession` | Row 22 supplies a secondary memory and puts the librarian within crop reach. The WORK gate passes over harvest, and the native scan erases the synthetic memory on row 37. |
| `harvest_full_inventory` | Row 42 breaks the wheat and the drops stay loose while the full inventory prevents pickup. Row 103 ends the run. |
| `bonemeal_growth_and_cooldown` | Row 70 starts the control and grows wheat to age four. A second use on row 110 makes it ripe, and row 111 clears the display hand. Row 270 restores the plot during the restart cooldown. Use resumes on row 290. |
| `bonemeal_without_item` | The adjacent unripe crop remains at age zero through row 111 with an empty inventory. |
| `composter_seed_surplus` | Row 22 consumes 13 wheat seeds and seven beetroot seeds, adds three layers and emits 1500 with data 1 before restocking. The work run stops on row 83. |
| `composter_too_few_seeds` | Row 22 keeps both seed stacks and emits 1500 with data 0. |
| `composter_wheat_to_bread` | Row 22 consumes nine wheat and adds three bread to the existing 36. |
| `composter_ready_with_room` | Row 22 resets the composter and drops one bone meal. Pickup on row 33 adds it to inventory. |
| `composter_ready_full_inventory` | Row 22 resets the composter and drops one bone meal, which stays in the arena while the inventory is full. |
| `secondary_farmer_native_scan` | Row 37 remembers three sites in scan order, including the edge site at X 8. Row 84 selects that site. Row 85 rolls again during the walk-write cooldown. |
| `secondary_farmer_none_in_range` | The native scan on row 37 leaves the memory absent with farmland beyond range. |
| `secondary_armorer_has_no_secondary_blocks` | The native scan on row 37 leaves the memory absent beside farmland and an iron block. |
| `secondary_draw_before_wrong_dimension` | Row 22 draws an index for the synthetic Nether site, then rejects the stroll. |
| `secondary_draw_before_job_distance` | Rows 22–24 and 29 draw before rejecting the far primary job site. |
| `wanted_farmer_bone_meal` | Row 1 remembers the item and starts the walk. Row 17 takes five bone meal and row 21 clears the sensor memory. |
| `wanted_jobless_bread` | Row 1 remembers bread and starts the walk. Row 17 takes five bread and row 21 clears the sensor memory. |
| `unwanted_jobless_bone_meal` | The jobless villager leaves nearby bone meal alone through row 45. |
| `unwanted_diamond` | The farmer leaves the nearby diamond alone through row 45. |
| `wanted_outside_walk_range` | Row 1 remembers wheat at exactly four blocks with no wanted-item walk start. |
| `wanted_outside_sensor_range` | Row 1 leaves the item memory absent at the exact 32-block boundary. |
| `wanted_occluded` | The wall keeps the nearby wheat out of the visible-item memory. |
| `wanted_visible_unreachable` | Row 1 remembers the wheat across the trench. Row 3 supplies a partial path. Later attempts leave the stack in place. |
| `wanted_partial_stack` | Row 1 takes three wheat from the stack of eight. The same entity retains five. |
| `wanted_baby` | Row 13 remembers the carrot and starts the walk. Row 26 takes four carrots. |
| `wanted_mob_griefing_off` | Row 1 remembers the wheat and starts the walk. Physical pickup stays disabled. |
| `wanted_pickup_cooldown` | The wanted item is remembered on row 1. The cooldown value stays 7 as its TTL reaches zero on row 7. Row 8 erases the memory and starts the walk. Row 21 picks up the wheat. |
| `reload_inventory` | Row 3 saves three stacks in list order. Loading compacts the occupied slots to 0–2. |
| `reload_during_harvest` | Rows 42–43 break and replant. Row 54 reloads during the run and preserves the stacks. The new brain scans the field and rebuilds the secondary-site memory on that dispatch. |
| `composter_stops_at_seven` | Row 22 reaches level 7 after five beetroot-seed attempts, leaving the wheat-seed stack alone. |
| `composter_bread_above_threshold` | Row 22 leaves the wheat and all 37 bread in inventory. |
| `composter_drops_bread_overflow` | Row 22 spends nine wheat without clearing a slot and drops three bread. |
| `wanted_nearest_acceptable_stack` | Row 1 skips the closer diamond for wheat. Row 13 takes that wheat, row 21 remembers the bone meal, and row 25 takes it. |
| `plant_pitcher_pod_second_plot` | Row 42 plants the pitcher pod at X 4. The look target stays there through row 102 and is cleared by the stop on row 103. The second plot stays bare throughout. |
| `bonemeal_beetroots` | Row 70 advances beetroots to age one. Row 110 spends another bone meal and emits 1505 with the age still one. The run stops on row 131. |
| `bonemeal_torchflower` | Row 70 advances the crop to age one. Row 110 changes it into the flower. Both uses spend one bone meal without an age draw. The run stops on row 111. |
| `bonemeal_several_crops` | Row 70 rolls across three unripe crops and selects wheat. Row 74 grows the wheat and rerolls to carrots. Row 114 grows carrots and rerolls across the three crops again. |
| `composter_two_stacks_one_type` | Row 22 retains the six seeds in the higher slot and spends five from the lower slot, leaving four there for ten total. |
| `composter_extract_then_insert` | Row 22 drops bone meal and resets the composter from eight to zero before spending eight seeds and reaching level three. One fill event follows. Row 33 picks up the bone meal. |
| `wanted_just_inside_sensor_range` | Row 1 remembers wheat at 31.875 blocks. The item is outside the wanted-item walk range. |

## Villager trade ticks

`villager_trade_ticks.json` records 68 scenarios and 4,132 native villager tick rows. It keeps the farm fixture's
arena, inputs, item dispatch, `farmTimeline` and clock setup, and adds a customer, gossip, and the trade and
meeting controls. The start game time is 2000, because villagers that have not gossiped yet pass nothing on below
game time 1200.

```powershell
pwsh -NoProfile -File Obsidian.AssetGenerator/Captures/CaptureMobAiTicks.ps1 -VillagerTrade
```

The fixture basename also selects the instrumentation. The root `villagerTrade` flag enables the fields below.

| Input | Replay stimulus |
| --- | --- |
| Scenario `customer` | A survival player with ID 2100 at `position`, holding `item` and `count`. `heroAmplifier` adds Hero of the Village. `ticks` runs the player tick, which closes a menu that is no longer valid. |
| Actor `gossips` | Ordered `{target, type, value}` entries. `target` is the low half of a player UUID whose high half is zero. |
| Actor `lastGossipDecay` | Set the decay stamp. |
| Offer `cost`, `secondCost`, `result`, `multiplier` | Override parts of the default offer: 20 wheat, multiplier 0.05. |
| Scenario `quietRows` | The inclusive row range `[first, last]` keeps only the fields listed below. |
| Action `open_trade` | The customer interacts with the actor. The result gives the outcome and the open menu. |
| Action `close_menu` | The customer closes the open menu. |
| Action `player_hold`, `player_move` | Replace the customer's main hand, or move the customer to `position`. |
| Action `player_trade` | Put `item` and `count` in the first payment slot and take the result with a pickup click. A payment that makes a valid result plays the trade sound, unless the villager's sound throttle holds it back. The result gives the carried and payment stacks. |
| Action `player_hurt` | Hurt the actor by `amount` with a player attack by the customer. |
| Action `cure_reputation` | Raise the native zombie-villager-cured reputation event for the customer. No zombie villager is converted. |
| Action `interaction_target` | Set INTERACTION_TARGET to the actor or customer with ID `target`. |
| Action `meeting_memory` | Set MEETING_POINT to `pos`. |

`skipGameTicks` on any action moves the game time before that row's actions. It leaves the day time alone.

The customer is the arena's observer player switched to survival. It is ticked only where `ticks` asks for it, at its
place in the entity tick list. Its class overrides `tick` to hold a running damage cooldown still. No case hurts the
customer, so the override changes no row.

A quiet row holds `tick`, `position`, `mainHand`, `nextMob`, `nextLevel` and `farmTimeline`. If its timeline has a
`gameEvent:N` emission, it also holds `gameEvents`, the list that `N` indexes. Sounds, draws, memories, gates and other
actors' state are not kept, so a quiet row says nothing about them beyond its timeline.

Each row adds `menu`, `customerMainHand`, `customerPosition` and `offerPackets`. While experience orbs exist, rows
also have `experienceOrbs` with each orb's value and position. The capture does not tick orbs. Each villager adds
`gossips` as `[target, type, value]`, `reputation` with the customer, `lastGossip`, `lastGossipDecay`, `unhappy`,
`tradingPlayer` and, with offers, `prices` as `[special price, first cost count]`.

Vanilla keeps no fixed order between the gossip types about one player, so live and saved gossips are sorted by
target and then type. The transfer cases give each type its own target, which keeps their selection reproducible.

`farmTimeline` also has the starts and stops of the three trade controls. A `start` marks the entry of the control's
successful start attempt, so it comes before the duration draw. Vanilla makes that draw before it calls the control's
own start step. A `stop` likewise comes before what the stopping pass emits.

The timeline also has the `openScreen`, `merchantOffers` and `closeScreen` packets, and the call site of the meeting
controls' level draws. MEET's shuffled one-shots are the gate `2:meet:trigger`, seeded after all other gates.

The food, seed, gossip, meeting and `reload_mid_villager_trade` cases set an age cooldown on row 1 so that no
villager breeds.

### Scenarios

| Scenario | Evidence |
| --- | --- |
| `follow_customer_in_range` | Row 3 opens the menu and starts the follow control. It keeps following after the move on row 10. |
| `follow_customer_leaves_range` | Row 8 moves the customer past four blocks and stops the control with the menu open. Row 17 moves it 14 blocks away and the menu closes. |
| `follow_customer_menu_closes` | Closing the menu on row 10 stops the control and clears the walk and look targets. |
| `customer_asleep_refused` | Row 2 opens no menu for a sleeping villager. |
| `customer_baby_refused` | Row 2 opens no menu, plays the refusal sound and starts the unhappy counter, which reaches zero on row 41. |
| `customer_falls_asleep_mid_trade` | The villager sleeps from row 8 with the menu open and the control running. |
| `show_single_match` | The show starts on row 17, ends with its look time on row 917 and restarts on row 918. |
| `show_times_out` | The drawn duration of 771 lets the show run on rows 17–788. It stops on row 789 and restarts on row 790. |
| `show_cycle_three_matches` | The shown item changes on rows 56, 96 and 136. |
| `show_second_cost` | Row 17 shows an offer whose second cost matches. |
| `show_out_of_stock_skipped` | Row 17 skips the used-up offer. |
| `show_no_match` | The show runs without an item from row 17 to 57 and restarts on row 58. |
| `show_empty_hand` | The same rows with an empty-handed customer. |
| `show_no_offers` | Row 17 starts the show with an empty offer list and shows nothing. |
| `show_player_leaves` | Row 26 moves the customer away, stops the show and clears the hand. |
| `show_swap_item` | Row 45 swaps the customer's item and shows a new match at once. The next changes are on rows 56 and 96. |
| `show_generates_offers` | Row 17 generates the missing offers from the farmer level 1 trade sequence. |
| `show_in_work` | Row 23 starts the WORK show beside the IDLE show from row 17. Both stop on row 30 as the customer leaves. |
| `show_in_meet` | The IDLE show from row 17 ends on row 22. MEET's own player target never lasts long enough to start another. |
| `show_in_meet_authored_target` | The authored target on row 25 starts and stops a show on one row. |
| `prices_positive` | Row 3 lowers both prices for reputation 35. They stay after the close on row 7 and the reload on row 10. |
| `prices_negative` | Row 3 raises both prices for reputation -65. They stay likewise. |
| `prices_hero_of_the_village` | Row 3 lowers both prices for Hero of the Village. They stay likewise. |
| `trade_bread` | Row 25 starts the trade and throws 16 of 33 bread. Row 36 picks it up and row 86 ends the run. |
| `trade_carrot` | Row 25 throws 16 of 33 carrots. |
| `trade_potato` | Row 25 throws 32 of 64 potatoes and row 26 throws eight more. A farmer shares whatever the partner's appetite. |
| `trade_beetroot` | Row 25 throws 16 of 33 beetroots. |
| `trade_25_to_32_throws_excess` | Row 25 throws six of 30 bread and keeps 24. |
| `farmer_to_farmer` | Row 25 throws 20 of 40 wheat. The 40 seeds stay. |
| `farmer_to_librarian` | The same wheat throw. The seeds stay here too. |
| `librarian_seeds_to_farmer` | Row 25 throws 20 of 40 seeds and row 26 throws 20 of 40 wheat. |
| `trade_no_excess` | Five bread are below the excess and stay. |
| `trade_excess_in_small_stacks` | Stacks of 20 bread and 20 carrots are excess food, but neither is large enough to throw. Counting the food wrongly would keep them too. |
| `trade_partner_not_hungry` | A librarian keeps 33 bread beside a partner that holds three. |
| `trade_partner_leaves` | Row 26 moves the partner out of reach. The run goes on, and the villager walks after it and throws again on rows 52–54. |
| `trade_partner_dies` | Killing the partner on row 26 stops the trade on that row. |
| `trade_partner_removed` | Discarding the partner on row 26 does the same. |
| `gossip_each_type` | Row 25 passes on every type but major positive, each lowered by its transfer loss. |
| `gossip_goes_one_way` | Row 25 gives the ticking villager its partner's gossip. The partner receives nothing. |
| `gossip_keeps_larger_value` | Row 25 keeps the receiver's 90 over the lowered 80 and replaces its 10 with 80. |
| `gossip_too_small_to_pass` | Row 25 passes minor positive 7 as 2 and leaves minor negative 21 behind. |
| `gossip_interval_1199_1200` | Row 29 trades 1,199 ticks after the last gossip without any. Row 30 gossips again and stamps both villagers. |
| `decay_each_type` | Row 3 lowers four types by their daily decay and leaves major positive at 20. |
| `decay_removes_below_two` | Row 3 removes the entries that fall below two and keeps minor negative at 2. |
| `decay_first_stamp` | Row 1 stamps a zero decay time without decay. |
| `decay_once_for_missed_days` | Row 3 decays once after three days. |
| `decay_23999_24000` | Row 3 does not decay. Row 4 does. |
| `decay_across_reload` | Row 3 reloads. Row 5 is 24,000 ticks after the saved stamp and decays. |
| `reputation_trade` | Row 5 fills the payment slot, which plays the trade sound, then takes the result and awards an orb of five experience. The villager gets trading gossip 2 on its tick that row. |
| `reputation_cure` | Row 3 gives major positive 20 and minor positive 25, for reputation 125. |
| `reputation_cure_while_trading` | Row 6 also lowers the open menu's price and resends the offers. |
| `reputation_hurt` | Row 3 gives minor negative 25 and entity event 13. |
| `reputation_killed_witnesses` | Row 25 gives both witnesses major negative 25. The victim gets minor negative 25 and no event 13. |
| `meet_stroll` | Row 22 picks a walk target near the bell. The next stroll is on row 203. |
| `meet_none_in_sight` | The socialize roll hits on row 23 with no villager in sight and sets no target. |
| `meet_socialize` | The roll on row 23 targets the partner and starts the trade. They come within reach on row 26. The partner's own roll hits on row 39. |
| `meet_partner_too_far` | The roll hits on row 27 with the only partner more than eight blocks away and sets no target. |
| `meet_bell_out_of_reach` | The meeting point is a stale memory 49 blocks away, with no bell or point of interest there. On row 22 one villager walks toward it. No stroll starts, and the roll that hits on row 24 sets no target. |
| `meet_socialize_then_trade` | Row 23 rolls, starts the trade, throws 16 bread and receives gossip. |
| `reload_mid_player_trade` | Row 6 reloads the villager. The trading player is not saved, and the player tick closes the menu. |
| `reload_mid_villager_trade` | Row 27 reloads both villagers and ends the trade. The gossip time is not saved, so row 48 gossips again. Loading merges the bread stacks. |
| `show_work_to_meet_carryover` | The WORK show from row 23 is running when MEET takes over at the end of row 42. The player target is still set, so row 43 starts MEET's show too. The trade gate erases the target and all three shows stop on that row. |
| `show_swap_after_cycle` | Row 56 moves to the second match and row 70 swaps the item. Row 96 wraps to the first new match, which is already shown, and row 136 shows the second. |
| `trade_librarian_feeds_hungry` | Row 25: a librarian throws 16 of 33 bread to a partner without food. |
| `follow_customer_target_reasserted` | Row 7 erases the walk target. The running follow control sets it again on that row. |
| `reputation_killed_unseen_villager` | Row 25 gives both witnesses major negative 25. A villager in a stone cell four blocks from the victim gets nothing. |
| `meet_partner_inside_eight_blocks` | The roll hits on row 24 with the bell in reach and the partner seven blocks away. It sets no target. |
| `meet_real_bell_out_of_reach` | The roll hits on row 24 with the partner two blocks away and the placed bell ten blocks away. It sets no target. |
