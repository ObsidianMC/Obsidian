# Mob AI phase 5: brains

Phase 5 of the [mob AI plan](mob-ai-api-plan.md#phase-5-separate-plan-brains). Phases 1 to 4 gave goal-driven mobs
vanilla's goal selection, navigation, randomness and controls, checked by whole-mob tick captures. Vanilla 26.3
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
memory conditions, or (villagers) by a schedule sampled from the environment's `villager_activity` attribute every
21+ ticks. Leaving an activity erases its exit memories; its running behaviours stop through their own checks, not
at once.

**Behaviours.** A behaviour is stopped or running: `tryStart`, `tickOrStop`, `doStop`. Starting one draws its
duration from the **level's** random (`Behavior.java:47`), even when the duration is fixed. One-shot behaviours start
and stop in the same brain tick. Gates run their children in order or shuffled, and run one or all of them. A shuffled
gate keeps its own random and draws one float per child each time it shuffles; `RunOne` tries children in weighted
shuffled order until one starts. Brain behaviours don't take part in the goal selector's move, look and jump locks.

**Tick order.** `Brain.tick`: memories expire, sensors tick in order, every stopped behaviour of the active activities
tries to start (by priority, then insertion order), then every running behaviour ticks, including those started this
tick. The mob calls it from `customServerAiStep`, after navigation and before the controls, every tick it has AI.

**Random draws the machinery makes:** one mob draw per sensor when built; one level draw per behaviour start; one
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
  Breeze and warden have two sensors writing the same memories on different schedules; that has to stay.
- **Activities and behaviours.** A brain holds activity graphs: priority, behaviour, entry conditions and exit
  memories. Behaviours have vanilla's lifecycle and draws. A small typed builder covers vanilla's one-shot style
  (present, absent and registered memory triggers). Gates have ordered and shuffled order, run-one and try-all, with
  their own Java-compatible random.
- **Randomness.** The mob's `MobRandom` for sensors and species draws; the level's random for behaviour durations,
  which needs a Java-compatible level random a capture can seed, as the sound seed stream already is; and one random
  per shuffled gate.
- **Place in the tick.** `Mob.AI.cs` gets a brain step after navigation and before the controls, where vanilla's
  `customServerAiStep` runs. A mob's species code that the brain replaces moves out of `TickMobAsync`, so no mob runs
  both.
- **Targets.** The attack-target memory and `IMob.Target` stay one value. Writing the memory goes through the same
  cancellable, reentrancy-safe path as setting the target (`Mob.AI.cs` target events).

### Plugin API

- `IMob.Memories`: get, set with an optional time to live, erase and check a memory, by `MemoryKey<T>`. Plugins
  register their own keys with a codec if they want them saved.
- A plugin can add behaviours to a brain mob's activities and add sensors, through `IAiBuilder`, the way it adds goals.
  Plugin-owned behaviours, sensors and memory keys are removed when the plugin unloads, as plugin goals are.
- Plugin goals still run on brain mobs. The goal selector runs where it does now and the brain after navigation, as in
  vanilla, where some brain mobs (the adult happy ghast's goals, for one) already mix them. A plugin goal that moves the
  mob competes with brain walk targets by last write, as vanilla's goals and brain would; the API docs say so.
- Codecs and plugin callbacks run outside internal locks.

## Captures

Each PR is proven by whole-mob tick captures, extending `MobAiTickFixtures.java` and `MobAiTickReplay` from leftovers
PR 6 (merging soon). Each tick records the activity, the memories that matter with their time to live, targets, path,
pose, and the mob, level and gate random continuations. New for brains:

- Seed the level's random and each shuffled gate's random, not only the mob's.
- A separate build-and-load capture: the main captures seed after construction, which hides the sensors' startup
  draws. One capture builds the mob with a known seed, and one saves and reloads it mid-scenario.
- A `Brain` NBT round trip: vanilla's saved compound loads and saves back byte-identical, for every mob in this plan.
- One replay test per fixture, reporting every differing case. Exclusions are named and each points at a known gap.

## PRs, in order

Sizes: S small, M a focused feature, L substantial, XL split further. Each mob PR moves that mob off its goals and
species tick, and replaces its known-gaps entries with what's still left.

| # | PR | Size | What the capture proves |
|---|---|---|---|
| 1 | **Core:** memories, saving, sensors, activities, behaviours, gates, level random, tick placement, `IMob.Memories`; generated memory and sensor registries; capture plumbing | L | A test brain: memory states, time to live 0, 1 and permanent, empty collections, same-priority order, start-and-tick in one tick, exit erasure, one-shot and gate failure paths, all three random streams; `Brain` NBT load and save |
| 2 | **Shared animal behaviours and the tadpole:** look and walk targets, random strolls (land, swim, fly), cooldown counters, panic, temptation, adult following, breeding | M–L | Tadpole: idle swim, tempted, cooldown, hurt and panic, recovery |
| 3 | **Camel and camel husk** | M | Sitting and standing, refusal, temptation, panic, following an adult; the brain keeps running while ridden |
| 4 | **Armadillo; baby happy ghast** | M each | Armadillo: stale scare perception, the 80-tick memory, roll, peek and unroll. Ghastling: player and adult preference, flying panic, growing up |
| 5 | **Shared combat; zoglin and creaking** | M | Acquire, chase, hit, lose the target; creaking watched and unwatched (its heart rules stay a known gap if not covered) |
| 6 | **Axolotl** | M | Hunting versus always-hostile tags, hunting cooldown, play dead, helping a player |
| 7 | **Nautilus and zombie nautilus** | M | Wild hostility, charge and its cooldown, tamed home radius (vanilla has no owner-follow; drop Obsidian's) |
| 8 | **Long jump; goat** | L | Jump candidates and landing, ram preparation, hit, miss and horn |
| 9 | **Frog** | L | Land and swim activities, preferred-block jumps, tongue reach and failure, pregnancy, laying spawn |
| 10 | **Allay** | M–L | Pickup, full inventory, player and note block targets, throwing, reload |
| 11 | **Copper golem** | L | Source and destination chests, blocked and full containers, retries, item conservation across reload |
| 12 | **Piglin brute and hoglin** | M–L | Brute home, anger and doors; hoglin repellent timing, herd counts, retreat |
| 13 | **Piglin**, split into combat (melee, crossbow, spear) and social and items (admiring, barter, hunting, celebrating, riding) | XL | Group traces of each |
| 14 | **Sniffer** | M–L | Search, sniff, dig, loot, explored sites saved |
| 15 | **Breeze** | L | Shoot, slide, inhale, jump; blocked landing; leaving water |
| 16 | **Warden**, split into vibration and anger foundations, then behaviours | XL | Vibration, investigate, sniff, roar, melee, sonic boom, dig |
| 17–20 | **Villager:** POIs and claims; work, rest and restock; sharing, farming, breeding and gossip; raids and hiding | XL | One small village arena per step |

PR 1 comes first and alone. After it, PRs 2 to 7 build the shared animal and combat behaviours most other mobs reuse.
From PR 8 on, mobs that share no files can run in parallel. Villagers come last: they need a POI index (vanilla's
tickets and village distances), which `AbstractLevel.Villages.cs`'s claim dictionary isn't.

## Risks

- **Random order.** Fixed-duration behaviours still draw; sensor order matters; three streams. Equal-priority order
  across two activities isn't pinned by vanilla's code (a `HashMap`); take it from captures.
- **Saving.** Old Obsidian saves with `Obsidian*` timers, vanilla saves with brains, and unknown keys must all load
  and save cleanly.
- **Systems outside the brain.** Many mobs also need POIs, game-event timing, item and container transactions or
  species mechanics that a brain alone doesn't fix. Each mob PR names what it leaves out in known-gaps.
- **Performance.** Sensors on staggered schedules, shared spatial queries, no per-behaviour scans. Measure with
  `Obsidian.MobAiBench` and the load test before and after PR 1 and the villager PRs.
- **API.** `MemoryKey<T>` and the behaviour API are public once PR 1 lands. Settle the open questions first.

## Open questions

1. Should plugins be able to add behaviours and sensors in PR 1, or only memories, with behaviours later? Proposed:
   memories in PR 1, behaviours and sensors in PR 2 once the shared behaviours show the shape.
2. Should `MemoryKey<T>` reuse the data component codec types, or have its own? Proposed: reuse them.
3. Which vanilla memories get typed public keys in `Obsidian.API`? Proposed: all 115 generated, as `VanillaMemories`.
