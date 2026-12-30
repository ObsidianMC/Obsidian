# Mob brains

**Status:** open. PR 1 of the [brains plan](../mob-ai-brains-plan.md) adds the brain core, PR 2 moves the tadpole
onto it and lets plugins add behaviours and sensors, PR 3 moves the camel and the camel husk, and PR 5 adds the
shared combat behaviours with the zoglin ([zoglins](zoglins.md)) and the creaking ([creakings](creakings.md)). `TadpoleBrainReplay`
replays whole vanilla tadpoles (`tadpole_ticks.json`), which proves the brain step's place in the mob tick, after
navigation and before the move and look controls, and the brain's construction draws from a mob random seeded before
the mob exists. `CamelBrainReplay` replays whole vanilla camels (`camel_ticks.json`) beside other camels in the
level's entity storage, which proves the nearest-living scan over the level's mobs, breeding and the baby it makes,
and the brain running under a passenger but skipped while a player steers. What's left:

- **A mob's UUID and starting yaw don't come from its random.** Vanilla's constructor draws the UUID (four 32-bit
  draws) and the starting yaw (one 24-bit float) from the mob's random before it builds the brain, whose sensors then
  draw their first delays. Obsidian draws neither from the mob's random, so `TadpoleBrainReplay` and `CamelBrainReplay`
  take those five draws themselves before they build the brain, and the sensor delays then line up with vanilla's. A mob Obsidian makes on
  its own starts its random five draws behind vanilla's.
- **A plugin key is the plugin's only if it was made in the plugin's call or holds the plugin's types or codec.**
  `MemoryKey.Create` takes its owner from the plugin call it runs in, which covers registration, event handlers,
  goals, behaviours and sensors, and work a plugin's call started, or else from the value type and codec. A key made
  outside any plugin call, of a value type that isn't the plugin's and without a codec of the plugin's, such as a
  `MemoryKey<int>` without a codec, is never forgotten. A key two plugins make under one
  identifier is the first's, and goes when that one unloads. A codec whose delegates come from several plugins makes
  the key belong to each of them, so any one of them unloading forgets it.
- **A plugin using another plugin's key can run that plugin's code after it unloads.** Plugin A may set a key plugin B
  made. Once B unloads the mob forgets the key, but A's saved value can still reach B's decoder on a load, under A's
  error guard rather than B's.
- **A plugin unloading while a mob queues its addition can keep the plugin referenced for a tick.** An addition
  queued between the unload's closing check and its drain stays in the mob's queue until the mob's next brain tick,
  which drops it.
- **Background work of an unloaded plugin can still make keys.** Work a plugin's call started keeps the plugin as its
  owner after the call ends. A key it makes after the unload forgot the plugin's keys stays found, owned by the
  unloaded plugin, and blocks a reloaded copy from that identifier. Refusing such work outright would also refuse the
  plugin's own unloading callback, which may look its keys up with `MemoryKey.Create`.
- **Two copies of a plugin unloading before the level's next tick can save the wrong value.** A mob drops an unloaded
  plugin's keys on its level's next tick. A dropped key's value is kept only when no entry is kept for its identifier
  yet, which protects a later load the live key couldn't decode but can't tell older from newer. When copy A saved a
  value and both A and its reloaded copy B unload before that tick, neither key is live when they're dropped: if B
  erased its value, A's comes back, and if both hold values, the first one dropped is the one kept.
- **A replacement key that saves differently from the old one can leave the old value saved.** A mob saves the
  identifier's live key once that key is written, but setting a value without a codec leaves an entry kept for the
  identifier (erasing one, or setting it to null or an empty collection, drops it). A reloaded plugin's key without a
  codec therefore leaves the old key's kept value saved. A key made outside any plugin's call under an unloaded
  plugin's identifier, with no codec and a value type that isn't a plugin's, has no owner, so its first write doesn't
  republish: the old key's value stays in the saved compound until something else republishes it or the level drops
  the old key.
- **A reloaded plugin can't take its identifiers until the old copy is released.** `MemoryKey.Create` refuses an
  identifier the old copy's key still holds. A reload that doesn't wait for the release (one started inside a
  plugin's call, or a release past the 5-second drain timeout) fails to load a plugin that makes its keys while
  loading: the failure is logged, the plugin stays unloaded until it's loaded again, and plugins depending on it are
  staged.
- **Unloading a plugin can reorder other plugins' queued additions.** A mob drops the unloading plugin's queued
  additions by taking the queue's entries off and queueing the others again, so an addition another thread queues
  meanwhile can join ahead of ones queued before it.
- **Plugins can't add activities or switch them.** `IMobBrain.AddBehavior` takes only the activities the mob's brain
  has (`IMobBrain.Activities`), and only the species code picks the active one. Plugin behaviours can't join the
  brain's gates either.
- **Plugins can't write the attack-target memory.** `VanillaMemories.AttackTarget` reads the mob's `IMob.Target`
  and its time to live, and a plugin's write or erase throws, pointing at `IMob.SetTargetAsync`. The brain's own
  behaviours change it through the same cancellable path (`MobBrain.ChangeTarget`), which runs right after the
  behaviour, before the brain goes on, so a plugin's handler that awaits holds the mob's tick until it's done. The
  brain's change is dropped if anything else changed the target meanwhile, such as the handler setting another one. A
  target set any other way (a plugin, a target goal) never expires, and any change of target ends a time to live the
  brain gave the old one; a target an interrupted goal dropped keeps its time if it comes back. A goal that sets the
  target makes it permanent even when it picks the one that was just dropped, since the goal now owns it. A handler that
  cancels a `Forgotten` clear keeps the target for the rest of the mob's tick: the brain, the goals and the species
  don't ask again about it until the next tick (`Mob.ChangeTargetAsync`).
- **The player sensor's attackable memories follow vanilla for every brain mob.** `NearestPlayersSensor` fills the
  attackable-player memories through vanilla's `Sensor.isEntityAttackable`, which leaves out players on peaceful,
  invulnerable ones and teammates. Vanilla 26.3 captures for the tadpole and baby happy ghast record a visible
  survival player in both attackable memories. Both memories are absent when the visible player is creative, is on
  the mob's scoreboard team, or is in survival on peaceful difficulty.
- **A mob taken away during its brain's tick ends that tick.** When a target event or an attack returns and the mob is
  dead, removed, in another level or without its AI, no later behaviour runs and the mob's AI tick stops there, without
  its species step, controls or travel. Vanilla has no such events: a mob its own attack kills (by thorns, for one)
  finishes its tick there.
- **Some memory keys take wider types than vanilla's.** The API has no type of its own for vanilla's `ItemEntity`,
  `Hoglin`, `AbstractPiglin` or `AgeableMob`, so `NearestVisibleWantedItem` takes any `IEntity`;
  `NearestVisibleHuntableHoglin`, `NearestVisibleBabyHoglin`, `NearestVisibleAdultPiglin`, `NearbyAdultPiglins`,
  `NearestVisibleAdultPiglins` and `NearestVisibleAdultHoglins` take any `IMob`; and `BreedTarget` takes any `IMob`.
  A plugin can store a value vanilla's brain never would. Narrow them when the API gains those types.
- **A saved memory the brain doesn't have is kept.** Vanilla's load builds the brain with its own memories only and
  drops any other saved entry, such as an `admiring_item` in a camel's save (`Brain.java`, the brain's constructor
  from `Brain.Packed`). `MobMemories` keeps an entry of a key the mob doesn't register and saves it back, so a
  plugin's key finds its value again once the plugin registers it, whether the key is a plugin's or vanilla's.
  `CamelBrainReplay`'s husk reload loads such an entry, checks that each later save keeps it, and leaves the kept
  entries out of the comparison with vanilla's saves (its `KeptMemories` exclusion).
- **Loading can run a plugin's codec.** A saved value of a plugin key the mob already registered is decoded when the
  mob loads, wherever the load runs. Plugin keys are registered by plugins after a mob loads, so this needs a plugin
  that registers keys on a mob before it loads; saving never runs a codec.
- **Loading a saved mob draws four sensor delays too few.** A saved mob's brain is built once, in the constructor the
  load goes through, and that draws the four sensor delays from the mob's random. Vanilla's constructor first builds an
  empty brain and then the loaded one (`LivingEntity.java:294`, `:296`, `:828`), so vanilla draws eight, and Obsidian's
  mob random runs four draws behind vanilla after a load. `TadpoleBrainReplay`'s reload rows rebuild the brain on the
  same mob, so they don't catch it. `CamelBrainReplay`'s reloads go through the whole entity save and load, but the
  capture gives the new mob the scenario's random after its constructor ran, as the replay does, so they check the
  load's four draws and not the constructor's.

**Where to start:** draw a new mob's UUID and starting yaw from its random, in vanilla's order, and drop
`TakeUuidAndYawDraws` from `TadpoleBrainReplay`.

## Shared behavior in the breeze replay

- **A later scan changes the targeting range.** `VanillaSensor.OnScanning` writes the scanner's follow range to
  `AbstractLevel.SensorTargetingRange`. The next targeting check can therefore use another mob's range in the
  same tick. Vanilla's `Sensor` keeps that shared range for the whole server, so a scan in another level can also
  change it there. The breeze capture has no competing scan at the check. Start with two mobs with different
  follow ranges and vary their scan order, then run the scans in separate levels.
- **Fluid surface in current calculations.** `MobTerrain.FluidPush` adds the block Y to the fluid height in
  double precision, as vanilla's fluid interaction does. The breeze replay has no row that distinguishes this
  change from adding the height in single precision. Start with a current that changes its measured depth when
  the surface rounds to the neighbouring float.
- **Long-jump heading precision.** `LongJumpFlight.Direction` uses `JavaMath.MathAtan2` for the breeze, goat and
  frog. It uses the platform's `Math.Atan` inside the calculation, where Java uses its own implementation. In the
  review's 1,024 short-offset probe, eight headings differed from Java by one bit. The previous `.NET Math.Atan2`
  differed on 180 of the same inputs. Start with a short jump whose initial velocity differs in the probe.
