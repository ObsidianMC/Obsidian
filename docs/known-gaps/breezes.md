# Breezes

**Status:** open. `BreezeAi` runs the breeze's sensors and CORE, IDLE and FIGHT activities. `BreezeBrainReplay`
compares against the vanilla scenarios in `breeze_ticks.json`. See the [brain plan](../mob-ai-brains-plan.md).

## What the captures leave out

- **Passenger and riding-target cases.** `BreezeShootWhenStuckBehavior` can grant a shot while the breeze is a
  passenger. `BreezeShootBehavior` aims at 80 percent of a riding target's height and 30 percent otherwise,
  as vanilla does. The capture leaves both cases out. Capture a mounted breeze and a separately mounted target.
- **Time spent trying to reach a target.** `CombatBehaviors.StopAttackingIfTargetInvalid` uses an unreachable
  age greater than 200 ticks, as vanilla does. `unreachable_200_201` takes a partial path and then advances the
  game clock by 194 ticks without stepping the entities, sensors or memory lifetimes. It samples the threshold at
  ages 200 and 201. Start with the same partial path under ordinary level ticking to cover the full interval.
- **Impact timing.** `BreezeBrainReplay` infers impacts from accepted damage, overlap or a raycast after the
  projectile's tick. A projectile removed by another path at the expected position can yield the same impact.
  The `impact entries of broadcastOrder` exclusion drops these entries from packet order. Record actual hit
  dispatch with the target or block face, exact position and order relative to packets.
- **Packet fields.** The `projectile movement packets` exclusion covers missing teleport and motion packets.
  `arrow_deflection` compares the arrow's and victim's state. Capture the turned arrow's movement and rotation
  updates, their count and order, and the hit player's velocity packet. The `sound category, particle speed and
  particle block-state payload` exclusion names other absent fields. Record them on both kinds of sound packet
  and on the relevant particle packets.

## Water and lava travel

- **Water on exit.** `Breeze.InWater` reads the end position. Vanilla retains the tick-start water sample on
  `jump_leaving_water` tick 14 and `shoot_occluded_after_acquisition` ticks 102 and 108. The replay's
  `direct breeze.water on water exit ticks` exclusion accepts the retained depth as contact on those rows and
  compares depth directly. Start with a shared tick water sample for the fall check and movement events.
- **Splash strength.** `Breeze.AfterTravelAsync` passes clipped displacement to `WaterMovementSounds.UpdateContact`.
  Vanilla uses the velocity before collision changes it. A wall at water entry can change the splash's volume
  or sound in Obsidian. Capture that entry and take the velocity from the move before applying the collision response.
- **Ground jumps in shallow fluid.** `Breeze.IsInDeepLava` uses `MobTerrain.FluidHeight`, which measures depth from
  the inset used to check contact. Vanilla measures from the feet. `Breeze.FluidJump` checks water first when both
  fluids overlap, while vanilla uses the lava depth first. The cooldown set by `Mob.TryJump` counts down after
  a released request, where vanilla clears it. The capture leaves lava and shallow-fluid ground jumps out. Start
  with a lava surface near eye height and a shallow-fluid jump request that is released and renewed.

## Summoning and iron golems

See [Wardens](wardens.md#combat-checks-requiring-a-plugin-or-a-second-thread) for overlapping hits and crack sounds.

- **An iron golem's crack sound under a short entity broadcast distance.** Vanilla's `ServerLevel.playSeededSound`
  sends the sound to players within its 16 blocks. Obsidian sends it at the golem's position through the entity
  broadcast, which the configured entity broadcast distance also limits. Set that distance to 10, stand 12 blocks
  from a golem and take it below three quarters of its health.
  See [Mob ambient sounds](mob-ambient-sounds.md#sound-delivery) for the shared cap on other sounds.

- **Bare `/summon` for species without their own setup.** `EntitySpawner.SpawnBareSummon` calls
  `Mob.FinalizeBareSpawn` once with the level's random. Species that override it (breezes, zombies, skeletons,
  spiders, piglins and others) take vanilla's draws. The rest fall back to `FinalizeSpawn`, which draws from the
  mob's own random and takes neither the follow-range bonus nor the left-handed roll: a summoned sheep, for one.
  Start by giving the inherited hook `Mob.FinalizeMobSpawnFromLevel` and each species' own draws in vanilla's order.
- **Summoning beside the level's tick.** The command draws from `AbstractLevel.GrowthRandom` on its own thread
  while the level's tick draws from it too, and it adds a jockey's mob to the level before it boards its vehicle,
  so a tick in between can see it unmounted. A plugin's summon gives the jockey's companion to the host, not to
  the plugin, so unloading the plugin can leave it behind. Start by running the summon's finalisation and
  boarding on the level's tick.
- **An iron golem's dust draws.** `IronGolem.OnTickStarted` takes them after the tick's status-effect damage and
  not at all on a tick the golem is dead; vanilla takes them in `Entity.baseTick`, before both. The capture has
  an ordinary moving tick only.

## Shared gaps

- Landing dust, including for players and at edges, and the block named in step and landing events are covered in
  [Stepped and fallen-on contacts](stepped-and-fallen-on-contacts.md#landing-dust-and-event-blocks).
- Sound recipients and the breeze's sound packet exclusion are covered in
  [Mob ambient sounds](mob-ambient-sounds.md#sound-delivery).
- Sensor range sharing and the fluid-current precision check are covered in
  [Mob brains](mob-brains.md#shared-behavior-in-the-breeze-replay).
- Wind charge border, direct hit and burst cases are covered in
  [Projectile block hits](projectile-block-hits.md#wind-charge-hits-and-bursts).
- Which projectiles the breeze turns back and what happens on recontact are covered in
  [Arrows](arrows.md#breeze-deflection).
- Wind charge owner bookkeeping and damage event packets are covered in
  [Hit attribution in plugin overrides and levels](hit-attribution-in-plugin-overrides-and-levels.md#wind-charge-hits-and-mob-damage-events).
- Levitation and fall resets are covered in
  [Movement and swing details](movement-and-swing-details.md#mob-travel-and-fall-distance).

## Follow-ups

`BreezeAttackEntitySensor` and `BreezeSlideBehavior` subclass shared brain classes unsealed for the breeze.
