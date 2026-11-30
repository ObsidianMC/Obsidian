# Mob brains

**Status:** open. PR 1 of the [brains plan](../mob-ai-brains-plan.md) adds the brain core and PR 2 moves the tadpole
onto it. `TadpoleBrainReplay` replays whole vanilla tadpoles (`tadpole_ticks.json`), which proves the brain step's
place in the mob tick, after navigation and before the move and look controls, and the brain's construction draws
from a mob random seeded before the mob exists. What's left:

- **A mob's UUID and starting yaw don't come from its random.** Vanilla's constructor draws the UUID (four 32-bit
  draws) and the starting yaw (one 24-bit float) from the mob's random before it builds the brain, whose sensors then
  draw their first delays. Obsidian draws neither from the mob's random, so `TadpoleBrainReplay` takes those five
  draws itself before it builds the brain, and the sensor delays then line up with vanilla's. A mob Obsidian makes on
  its own starts its random five draws behind vanilla's.
- **Plugin memory keys outlive their plugin.** `MemoryKey.Create` keeps a key for the life of the process, and a
  mob's memory store keeps any key registered on it, with its value, until the mob goes. Nothing removes a plugin's
  keys or values when the plugin unloads; PR 2 does this together with plugin behaviours and sensors.
- **The attack-target memory can't be written yet.** `VanillaMemories.AttackTarget` reads the mob's `IMob.Target`,
  and writing or erasing it throws, pointing at `IMob.SetTargetAsync`: a target changes only through that cancellable,
  async path, which a memory write can't await. Vanilla's combat behaviours write and erase the memory directly; PR 5,
  which adds them, gives the brain a way to change the target through the same path.
- **Some memory keys take wider types than vanilla's.** The API has no type of its own for vanilla's `ItemEntity`,
  `Hoglin`, `AbstractPiglin` or `AgeableMob`, so `NearestVisibleWantedItem` takes any `IEntity`;
  `NearestVisibleHuntableHoglin`, `NearestVisibleBabyHoglin`, `NearestVisibleAdultPiglin`, `NearbyAdultPiglins`,
  `NearestVisibleAdultPiglins` and `NearestVisibleAdultHoglins` take any `IMob`; and `BreedTarget` takes any `IMob`.
  A plugin can store a value vanilla's brain never would. Narrow them when the API gains those types.
- **Loading can run a plugin's codec.** A saved value of a plugin key the mob already registered is decoded when the
  mob loads, wherever the load runs. Plugin keys are registered by plugins after a mob loads, so this needs a plugin
  that registers keys on a mob before it loads; saving never runs a codec.

**Where to start:** draw a new mob's UUID and starting yaw from its random, in vanilla's order, and drop
`TakeUuidAndYawDraws` from `TadpoleBrainReplay`; plugin unload cleanup goes in with the `IAiBuilder` brain API, and
attack-target writes with the shared combat behaviours (PR 5).
