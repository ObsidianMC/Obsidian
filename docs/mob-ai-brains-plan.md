# Mob AI phase 5: brains

Phase 5 of the [mob AI plan](mob-ai-api-plan.md#phase-5-separate-plan-brains). Phases 1 to 4 gave goal-driven mobs
vanilla's goal selection, navigation and randomness, and the leftovers' whole-mob tick captures (#792) checked their
controls and every goal together. Vanilla 26.3
drives 21 more mobs with brains instead of goals: villagers, piglins, piglin brutes, hoglins, zoglins, axolotls,
goats, camels, camel husks, allays, frogs, tadpoles, sniffers, breezes, armadillos, wardens, creakings, copper golems,
nautiluses, zombie nautiluses and baby happy ghasts. Obsidian runs each of them on approximate goals and species
ticks, so their timing, random draws and decisions can't match vanilla.

This plan adds a brain layer (memories, sensors, activities and behaviours), then moves the mobs onto it a group at
a time, each proven by a whole-mob capture. It also gives plugins `IMob.Memories`.

## How vanilla's brain works

The facts the design has to keep. Class names are under `net.minecraft.world.entity.ai`.

**Memories.** `MemoryModuleType` has 115 registered types; 52 have a codec and are saved. A brain knows a memory as
unregistered, registered but empty, or present. Reading an unregistered memory throws; writing one does nothing.
Writing an empty collection erases the value. Each value can carry a time to live: the brain checks expiry before it
counts down, so a value with one tick left is still present that tick and gone the next. `Long.MAX_VALUE` means it
never expires. Most memories are registered by what the sensors and behaviours ask for, not listed by hand.

**Saving.** `Brain: { memories: { "minecraft:<key>": { value: …, ttl: <long, optional> } } }`. Only present values
with a codec are saved. Activities, running behaviours, their deadlines and sensor countdowns are rebuilt on load,
not saved.

**Sensors.** 24 sensor types. Most scan every 20 ticks; `secondary_pois` every 40, `golem_detected` every 200,
`armadillo_scare_detected` every 5. Each sensor, as the brain builds it, draws `nextInt(interval)` from the **mob's**
random for its first scan (`Brain.java:85`), in the order the mob lists them. Loading a mob builds its brain again and
draws again.

**Activities.** 26 activities. A brain runs CORE plus one other activity, chosen by the mob: the first valid one, by
memory conditions, or (villagers) by a schedule sampled from the environment's `villager_activity` attribute
(`baby_villager_activity` for babies, `Villager.java:209`) every 21+ ticks. Leaving an activity erases its exit memories; its running behaviours stop through their own checks, not
at once.

**Behaviours.** A behaviour is stopped or running: `tryStart`, `tickOrStop`, `doStop`. A timed `Behavior` that
starts draws its run duration from the **level's** random (`Behavior.java:47`), even when the duration is fixed. A
rejected start, a one-shot (`OneShot.tryStart`, which starts and stops in the same brain tick) and a gate
(`GateBehavior.tryStart`) make no run-duration draw, but a behaviour's own checks and triggers can still draw: a
rejected long jump samples its cooldown (`LongJumpToRandomPos.java:93`), a look-target trigger samples its interval
(`SetEntityLookTargetSometimes.java:60`), and `DoNothing` samples its own duration (`DoNothing.java:30`). Gates run their children in order or shuffled, and run one or all of them. A shuffled
gate keeps its own random and draws one float per child each time it shuffles; `RunOne` tries children in weighted
shuffled order until one starts. Brain behaviours don't take part in the goal selector's move, look and jump locks.

**Tick order.** `Brain.tick`: memories expire, sensors tick in order, every stopped behaviour of the active activities
tries to start (by priority, then insertion order), then every running behaviour ticks, including those started this
tick. The mob calls it from `customServerAiStep`, after navigation and before the controls, every tick it has AI.

**Random draws the machinery makes:** one mob draw per sensor when built; one level run-duration draw per timed
behaviour that starts, plus whatever a behaviour's own checks and triggers draw; one
float per child from a gate's own random per shuffle; one extra level `nextInt(20)` per nearest-bed scan by a baby.
Species code adds its own (goat jump and ram cooldowns, frog jump cooldown, piglin first hunt, nautilus attack
cooldown), often from the level's random during spawn.

## Design

Obsidian's own structure, not a port of Mojang's classes. What has to match is what a capture can see: memory values,
activities, decisions, positions and every random draw.

- **Memories.** `MemoryKey<T>`: a registry id, a value type and an optional codec, shaped like the data component
  types. A per-mob memory store keeps the three states, the time to live and expiry, and the empty-collection rule.
  Vanilla's 115 keys are generated from the jar (the AssetGenerator dumps the registry and which have codecs), not
  hand-written.
- **Saving.** The store reads and writes vanilla's `Brain` compound. It replaces the copied compound that
  `Mob.Persistence.cs` keeps today, so a mob never saves two brains. Unknown keys (a plugin's, or vanilla's that
  Obsidian doesn't model) are kept as raw NBT and written back. Existing `Obsidian*` timer fields that a memory replaces
  are read once for old saves and no longer written.
- **Sensors.** A sensor type has an interval and the memories it fills. Sensors share the level's spatial queries and
  the mob's per-tick line-of-sight cache, but each keeps its own schedule and its own stale results, as vanilla's do.
  The visible-entities snapshot keeps its targetability answers until a scan replaces it
  (`NearestVisibleLivingEntities.java:25`), so a shared line-of-sight cache can't refresh it early. The breeze has two
  sensors writing the nearest-living memories, each independently scheduled and sometimes on the same tick
(`Breeze.java:50`); that has to stay. The
  warden's specific sensor is the only writer of its nearest-living memories (`WardenEntitySensor.java:22`).
- **Activities and behaviours.** A brain holds activity graphs: priority, behaviour, entry conditions and exit
  memories. Behaviours have vanilla's lifecycle and draws. A small typed builder covers vanilla's one-shot style
  (present, absent and registered memory triggers). Gates have ordered and shuffled order, run-one and try-all, with
  their own Java-compatible random.
- **Randomness.** Each draw uses the stream vanilla's does. The mob's `MobRandom` for sensors and the species draws
  vanilla takes from the mob; the level's random for run durations and the species draws vanilla takes from the level
  (such as the spawn cooldowns above), which needs a Java-compatible level random a capture can seed, as the sound
  seed stream already is; and one random per shuffled gate. Each species PR names the stream of every draw it adds.
- **Place in the tick.** `Mob.AI.cs` gets a brain step after navigation and before the controls, where vanilla's
  `customServerAiStep` runs. A mob's species code that the brain replaces moves out of `TickMobAsync`, so no mob runs
  both.
- **Targets.** The attack-target memory and `IMob.Target` stay one value. Writing the memory goes through the same
  cancellable, reentrancy-safe path as setting the target (`Mob.AI.cs` target events).

### Plugin API

- **PR 1:** `IMob.Memories`: get, set with an optional time to live, erase and check a memory, by `MemoryKey<T>`.
  `MemoryKey<T>` uses the data component codec types, so a memory saves the way a component does. All 115 vanilla
  memories are generated as typed keys in `VanillaMemories`. Plugins register their own keys, with a codec if they
  want them saved.
- **PR 2:** a plugin can add behaviours to a brain mob's activities and add sensors, through `IAiBuilder`, the way it
  adds goals. This waits for PR 2 so the shared animal behaviours show the API's shape first. Plugin-owned
  behaviours, sensors and memory keys are removed when the plugin unloads, as plugin goals are. As built,
  `IAiBuilder.Brain` is an `IMobBrain`: `AddBehavior(activity, priority, MobBehavior)` and `AddSensor(MobSensor)`. A
  behaviour starts on `MemoryCondition`s and its own `CanStart`, then gets `Start`, `CanContinue` with `Tick` or
  `Stop`; with `CanContinue` left false it's a one-shot. A sensor is an interval and the memories it fills. Neither
  draws from the mob's or the level's random, so they don't move the draws of the brain's own parts. An unloading
  plugin's keys are no longer found, and its saved values stay in the mob's `Brain` compound as unknown keys do.
- Plugin goals still run on brain mobs. Vanilla mixes the two only in places: the tadpole runs its inherited fish
  goals and its brain in the same tick (`AbstractFish.java:92`, `Tadpole.java:85`), which PR 2 keeps, while the happy
  ghast switches (adults restore goals and clear the brain, babies drop goals, `HappyGhast.java:120` and 400). For a
  plugin goal on any brain mob, the contract is Obsidian's own. The goal selector runs where it does now and the brain after navigation. A plugin goal that moves the mob can
  be overridden when the brain's movement behaviour starts or changes a path; writing the walk-target memory doesn't
  move the mob by itself, since that behaviour takes it up only when its own checks pass (`MoveToTargetSink.java:91`).
  The API docs say both.
- Codecs and plugin callbacks run outside internal locks.

## Captures

Each PR is proven by whole-mob tick captures, extending `MobAiTickFixtures.java` and `MobAiTickReplay` from #792.
Each tick records the activity, the memories that matter with their time to live, targets, path, pose, and the mob,
level and gate random continuations. New for brains:

- Seed the level's random and each shuffled gate's random, not only the mob's.
- **Construction, spawn and reload are part of the scenario.** Vanilla builds the brain in the mob's constructor
  (`LivingEntity.java:296`) and draws each sensor's start offset from the mob's random there (`Brain.java:83`), before
  today's harness replaces that random. Spawn finalization sets more state: the piglin brute's `HOME`, and the goat,
  frog, piglin and nautilus cooldowns (`PiglinBrute.java:58`). So every brain capture seeds the mob's random before
  construction, runs spawn finalization where the mob would have it, and states it. A reload case saves, rebuilds the
  brain (drawing the sensor offsets again) and continues.
- **A world-tick mode.** Today's harness leaves the mob out of vanilla's entity storage and ticks it by hand
  (`MobAiTickFixtures.java:116`). Mobs that react to other entities or level events need it ticked by the level with
  its actors present. PR 3 adds it first, for registered mob actors; each later PR adds the observations it needs: PR 10 a registered vibration
  listener (the allay's note block), PR 10 and 11 inventories and item entities in the trace (to prove items are
  conserved across reload), PR 12 visible actor entities (hoglin herds). PR 3's mode puts the mobs and the player in
  the level's entity storage, where the level's queries find them, but still ticks the mobs by hand in the order
  they joined (`MobAiTickFixtures.java:1328`, `CamelBrainReplay.cs:189`), not through `ServerLevel.tick`; the level's
  own steps between entity ticks aren't captured (see [camels](known-gaps/camels.md)).
- **Reloads go through the entity save and load** from PR 3 on: the whole mob is saved, a new one of its type loads
  the save and takes its place, and the row holds the old mob's `Brain` compound and the new one's after the load.
- A `Brain` NBT round trip for every mob in this plan: vanilla's saved compound loads and saves back equal as parsed
  NBT (tag types, values, times to live and unknown entries). Not byte-equal: vanilla writes compounds in `HashMap`
  order (`CompoundTag.java:168`).
- One replay test per fixture, reporting every differing case. Exclusions are named and each points at a known gap.

## PRs, in order

Sizes: S small, M a focused feature, L substantial, XL split further. Each mob PR moves that mob off its goals and
species tick, and replaces its known-gaps entries with what's still left.

| # | PR | Size | What the capture proves |
|---|---|---|---|
| 1 | **Core:** memories, saving, sensors, activities, behaviours, gates, level random, tick placement; generated memory and sensor registries; capture plumbing (level and gate seeds; construction, spawn and reload). Public: `MemoryKey<T>`, `IMob.Memories`, `VanillaMemories` | L | A test brain: memory states, time to live 0, 1 and permanent, empty collections, same-priority order, start-and-tick in one tick, exit erasure, all three random streams; a timed start, a rejected start, a one-shot and a gate whose children all fail; `Brain` NBT load and save |
| 2 | **Done.** **Shared animal behaviours and the tadpole:** look and walk targets, swim strolls, cooldown counters, panic, temptation; a brain workload of tadpoles in `Obsidian.MobAiBench` (`--workload tadpoles`). Public: plugin behaviours and sensors through `IAiBuilder.Brain` (`IMobBrain`, `MobBehavior`, `MobSensor`, `MemoryCondition`) | M–L | Tadpole, keeping its inherited fish goals: idle swim, tempted, cooldown, hurt and panic, recovery. The tempting player comes from the level's player list (`TemptingSensor.java:40`), which today's harness already fills, so PR 2 needs no world-tick mode |
| 3 | **Done.** **Camel and camel husk**, adding land strolls, adult following and breeding | M | Sitting and standing, refusal, a land stroll, temptation, panic, following an adult, breeding, reloads through the entity save and load, shallow water, a steered camel that refuses, absorbed and lethal hits (the first capture with registered mob actors in the level's entity storage, ticked by hand in the order they joined it, since the nearest-living scan queries it: `NearestLivingEntitySensor.java:17`, `CamelAi.java:68`); with a passenger the brain keeps running, but while a player steers it the brain step is skipped (`AbstractHorse.java:963`, `LivingEntity.java:3074`) |
| 4 | **Armadillo done** (`armadillo_ticks.json`); **baby happy ghast done** (`happy_ghast_ticks.json`), adding flying strolls | M each | Armadillo: stale scare perception, the 80-tick memory, roll, peek and unroll, a reload while scared (see [armadillos](known-gaps/armadillos.md)). Ghastling: player and adult preference, flying strolls and panic, temptation to the player's eyes, growing up (the grown box fitted to the blocks, the controls and the navigator's request started over with the ghastling's input kept, the brain stopped and emptied), reloads (`HappyGhastBrainReplay`; see [happy ghasts](known-gaps/happy-ghasts.md)); the brain ticks only for a ghastling (`HappyGhast.java` `customServerAiStep`) |
| 5 | **Zoglin done** (`zoglin_ticks.json`); **shared combat** with it (start attacking, walking to the target out of reach, melee on a cooldown, dropping an invalid target, the brain's target writes through the target path); **creaking done** (`creaking_ticks.json`) | M | Zoglin: idle looks and strolls, acquiring a survival player, chasing and hitting on its cooldown as an adult and a baby, a target that dies, turns creative or stays out of reach for 200 ticks, a zoglin it won't target beside an armadillo it kills, hits from a mob and a far player (a 200-tick target), a reload mid-fight (`ZoglinBrainReplay`; see [zoglins](known-gaps/zoglins.md)). Creaking: idling, waking within 12 blocks, freezing while watched (through glass, not stone), chasing and hitting, freezing mid-chase, going dormant, two players, deaths, knockback and swimming (`CreakingBrainReplay`; see [creakings](known-gaps/creakings.md), which keeps its heart rules as a gap) |
| 6 | **Done.** **Axolotl** (`axolotl_ticks.json`), adding finding water, playing dead and speeds that differ in and out of water | M | Hunting versus always-hostile tags, hunting cooldown, play dead and the hurt rule, helping a player, drying out, temptation, following, breeding and two reloads (see [axolotls](known-gaps/axolotls.md)) |
| 7 | **Done.** **Nautilus and zombie nautilus** (`nautilus_ticks.json`), adding the charge; the owner-follow goal, which vanilla doesn't have, is gone | M | Hunting a pufferfish and its search cooldown, anger at a player, the charge, its cooldown and what gets in its way, panic, temptation, taming, the tamed home radius, breeding and a reload (see [nautiluses](known-gaps/nautiluses.md)) |
| 8 | **Done.** **Long jump; goat** (`goat_ticks.json`), adding the long jump's search and flight and the ram | L | Jump candidates, a blocked arc, a landing, honey and a search that finds nothing; ram preparation, replanning, hit, miss, no run-up and a broken horn; a baby's and a screaming goat's ram, panic, temptation, following, breeding and a reload (`GoatBrainReplay`; see [goats](known-gaps/goats.md)) |
| 9 | **Done.** **Frog** (`frog_ticks.json`), adding jumps to preferred blocks, the tongue, the shore search and laying | L | Idling and croaking, temptation and panic; preferred-block jumps and a search that falls back; swimming and finding the shore; prey eaten, surviving the tongue and out of reach; feeding, breeding, pregnancy and laying spawn; reloads while pregnant and while panicking in water; a tadpole turning into a frog (`FrogBrainReplay`; see [frogs](known-gaps/frogs.md)) |
| 10 | **Done.** **Allay** (`allay_ticks.json`), adding fetching wanted items, carrying them to a target and hearing note blocks | M–L | Matching and pursuing an item, a full slot that leaves the rest, throwing to its player, idle flight and panic, a note block's priority, refresh and expiry, a reload with a carried stack and a note on its way, dancing and duplication with a reload (`AllayBrainReplay`; see [allays](known-gaps/allays.md)) |
| 11 | **Done.** **Copper golem** (`copper_golem_ticks.json`), adding carrying items between chests and golems as chest openers; it opens doors with row 12's shared behaviour | L | A source chest and a trapped destination, a full chest and a partial deposit, blocked and unreachable chests with a retry, a reload with a held stack, a chest and a loose item, queueing at a double chest, the idle choice and panic, weathering, waxing, scraping and turning into a statue (`CopperGolemBrainReplay`; see [copper golems](known-gaps/copper-golems.md)) |
| 12 | **Done.** **Piglin brute and hoglin** (`piglin_brute_ticks.json`, `hoglin_ticks.json`), adding the home memory, anger, the shared door behaviour, herd reactions, and breeding and zombification under a brain | M–L | Brute: the spawn and idling, strolls home and around it, oak and copper doors and holding one for another brute, the choice of target and melee, retaliation and telling nearby brutes, `universal_anger` and forgiveness, a reload while angry, zombification (`PiglinBruteBrainReplay`; see [piglin brutes](known-gaps/piglin-brutes.md)). Hoglin: adult and baby spawns, repellent timing and walking away, pacification, an outnumbered retreat, an equal herd's attack and adult melee, a baby following, attacking and retreating, a reload, breeding, a baby turning into a zoglin (`HoglinBrainReplay`; see [hoglins](known-gaps/hoglins.md)) |
| 13 | **Done.** **Piglin**, in three PRs. **13a (#821):** combat and the move off goals (`piglin_ticks.json`, `piglin_weapon_ticks.json`), adding fleeing, telling other piglins, the crossbow and zombification. **13b (#822):** items, admiring, barter and the inventory (`piglin_item_ticks.json`). **13c (#823):** hunting, celebrating with a dance, baby piglins riding, and anger over guarded blocks and containers (`piglin_hunt_ticks.json`), adding the order riders tick in, the boarding cooldown and where a mob gets off | XL | 13a: four spawns, idling, the sword chase and melee, the choice of target, retaliation and telling nearby piglins, `universal_anger`, fleeing zombified mobs, a wither skeleton and an attacker, an outnumbered retreat, the loss and death of a target, a repellent and a door; charging, shooting, interrupting and reloading a crossbow, an adult and a baby zombifying (`PiglinBrainReplay`; see [piglins](known-gaps/piglins.md)). 13b: walking to an ingot and giving up on one, the hand-over, barter with and without a player in sight, gold worn and stored, nuggets and a full inventory, food, better weapons and armor, a baby's ingots, hits while admiring, the pickup switches, death drops and a reload. 13c: who starts and joins a hunt and what blocks one, the kill, the celebration and the dance, a killed wither skeleton, a baby riding a hoglin, losing its mount and stacking on other babies, a guarded block broken with and without `universal_anger`, guarded containers in and out of sight (see also [mob riders](known-gaps/mob-riders.md)) |
| 14 | **Done.** **Sniffer (#824)** (`sniffer_ticks.json`), moving it to a brain for idle behavior, sniffing, searching and digging, with seed loot, saved explored sites and cooldowns, temptation and egg breeding | M–L | 19 scenarios cover idle looking, scenting and strolling, two digs and their drops, soil rejection, exploration and reloads, panic and interruptions from fluids, a lead, riding and love, adult temptation held and lost, baby temptation and feeding, and the breeding egg and experience (`SnifferBrainReplay`; see [sniffers](known-gaps/sniffers.md)) |
| 15 | **Done.** **Breeze (#825)** (`breeze_ticks.json`), moving it to a brain for targeting, sliding, long jumps and shooting, with its wind charge's flight and burst, projectile deflection and saved jump and shoot memories | L | 38 scenarios cover idle rest, player and iron golem targets and their loss, sight grace and the unreachable limit, slides, clear, blocked, obstructed and wet long jumps, shots in open water, behind cover, on hard, at the 16-block cutoff, while stuck and with mob griefing off, hits by a player's and a breeze's wind charge, a turned arrow, fall immunity, peaceful despawn and reloads mid-charge, mid-slide, mid-jump and in flight (`BreezeBrainReplay`; see [breezes](known-gaps/breezes.md)) |
| 16 | **Done.** **Warden**, in three PRs (`warden_ticks.json`). **16a (#826):** listening, anger, emerging, digging away, investigating, sniffing, touch and Darkness. **16b (#827):** the roar, the choice of target and melee, with the shield, damage source and iron golem crack rules they need. **16c (#828):** the sonic boom | XL | 58 scenarios (`WardenBrainReplay`; see [wardens](known-gaps/wardens.md)): 36 for 16a, ten more for 16b and the twelve sonic boom ones for 16c |
| 17 | **Done.** **Villager POIs and claims (#829)** (`villager_poi_ticks.json`), adding the schedule, sensors and POI index with vanilla's region format | XL | 46 scenarios cover claims on beds, job sites and meeting points, selection and retries, claim transfer and release, village distances and saved claims (`VillagerPoiReplay`, see [villagers](known-gaps/villagers.md) and [POI storage](known-gaps/poi-storage.md)) |
| 18 | **Done.** **Villager work, rest and restock** (`villager_rest_ticks.json`) | XL | 36 scenarios cover sleeping and waking, bed validation with the sleeping box, nights without a home, the baby's bed jump, work at the job site, the composter and restocking (`VillagerPoiReplay`, see [villagers](known-gaps/villagers.md)) |
| 19a | **Done.** **Villager farming and items** (`villager_farm_ticks.json`) | L | 50 scenarios cover the inventory and its save, wanted items and picking them up, harvesting and planting, bone meal, the farmer's bread, composting and taking of bone meal, and the stroll to secondary job sites (`VillagerPoiReplay`, see [villagers](known-gaps/villagers.md)) |
| 19b | **Done.** **Villager trading and gossip** (`villager_trade_ticks.json`) | XL | 68 scenarios cover the trading player and prices, showing trades, sharing food and crops with other villagers, gossip and its decay, what villagers remember of trades, hits, killings and cures, and the meeting at the bell (`VillagerPoiReplay`, see [villagers](known-gaps/villagers.md)) |
| 19c | **Villager breeding.** The partner search, the make-love lifecycle, eating and the food level, and tag between babies | L | One small village arena per step. See [controls deferred from rows 17 to 19b](known-gaps/villagers.md#not-built-in-rows-17-to-19b). |
| 20 | **Villager raids and hiding.** Fleeing in panic, the bell reaction, the raid reset's quiet roll, the hero gift and golems summoned by gossiping villagers | XL | As for 19c |

PR 1 comes first and alone. After it, PRs 2 to 7 build the shared animal and combat behaviours most other mobs reuse.
A shared behaviour lands with the first mob whose capture exercises it, so none goes in unproven. From PR 8 on, mobs
that share no files can run in parallel; PR 9 waits for PR 8. Rows 18 through 20 build on row 17's POI index,
which tracks tickets and village distances.

## Risks

- **Random order.** Fixed-duration behaviours still draw; sensor order matters; three streams. Equal-priority order
  across two activities isn't pinned by vanilla's code (a `HashMap`); take it from captures.
- **Saving.** Old Obsidian saves with `Obsidian*` timers, vanilla saves with brains, and unknown keys must all load
  and save cleanly.
- **Systems outside the brain.** Many mobs also need POIs, game-event timing, item and container transactions or
  species mechanics that a brain alone doesn't fix. Each mob PR names what it leaves out in known-gaps.
- **Performance.** Sensors on staggered schedules, shared spatial queries, no per-behaviour scans. Measure with
  `Obsidian.MobAiBench` and the load test before and after PR 2 and the villager PRs. The bench today runs only
  goal mobs (`Obsidian.MobAiBench/Scenario.cs:96`) and reaches the server only through its public API. PR 1 has only
  a test brain, so PR 2 adds a workload of tadpoles, the first mob with real sensors, and the villager PRs one with
  villagers.
  PR 2 measured (7 interleaved runs a build, CPU 30): the goal workload stayed level (median 1.96 ms a tick before,
  1.84 after), and 448 tadpoles (`--workload tadpoles`) take 2.89 ms a tick, allocating about 2.5 MB a tick.

  The allocation fix was measured with 3 interleaved runs a build (`--workload tadpoles --cpu 30`, warmup 400, 2000
  ticks, the bench's defaults), before at `ce5896454` and after at `f7739e258`. Every run replays the same fingerprint.

  | Tadpoles | ms/tick median | ms/tick mean | bytes/tick median |
  |---|---|---|---|
  | Before the allocation fix | 2.9336 | 2.9191 | 2,538,767 |
  | After | 2.6216 | 2.5946 | 1,954,794 |

  The bench reports process-wide allocation, so the remaining per-source share is unmeasured.
- **API.** `MemoryKey<T>`, `IMob.Memories` and `VanillaMemories` are public once PR 1 lands; the behaviour and sensor
  API once PR 2 does.

## Decisions (2026-11-30)

1. Plugins get memories in PR 1, and behaviours and sensors in PR 2, once the shared behaviours show the API's shape.
2. `MemoryKey<T>` uses the data component codec types, not codecs of its own.
3. All 115 vanilla memories get typed public keys, generated from the jar as `VanillaMemories`.
