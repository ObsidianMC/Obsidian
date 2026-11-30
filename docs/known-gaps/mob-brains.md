# Mob brains

**Status:** open. PR 1 of the [brains plan](../mob-ai-brains-plan.md) adds the brain core; no mob runs on a brain
yet, so these stay open until the mob PRs that follow it.

- **The brain step's place in the mob tick is unproven.** `brain_ticks.json` ticks only the brain, as
  `customServerAiStep` would, and `BrainTickReplay` calls `MobBrain.Tick` directly. `Mob.AI.cs` runs the brain after
  navigation and before the move and look controls, where vanilla's `customServerAiStep` does, but no capture checks
  that yet: every mob's `Brain` is null. The first mob that moves onto a brain (PR 2) proves it with a whole-mob tick
  capture.
- **Construction draws aren't modelled.** Vanilla builds a mob's brain in its constructor, after the constructor has
  drawn from the mob's random (its UUID among them), so a brain's sensor delays come from a stream that has already
  moved. The capture and the replay both seed the mob's random after the mob exists and then build the brain, which
  lines up the sensor draws but leaves out what came before them. A species capture has to seed before construction
  and replay those draws, as the plan's captures section says.
- **Plugin memory keys outlive their plugin.** `MemoryKey.Create` keeps a key for the life of the process, and a
  mob's memory store keeps any key registered on it, with its value, until the mob goes. Nothing removes a plugin's
  keys or values when the plugin unloads; PR 2 does this together with plugin behaviours and sensors.

**Where to start:** the first brain mob's capture (the tadpole, PR 2) seeds its random before construction and
records whole-mob ticks, which covers the first two; plugin unload cleanup goes in with the `IAiBuilder` brain API.
