# Breezes

**Status:** open. `BreezeAi` runs the breeze's sensors and CORE, IDLE and FIGHT activities. `BreezeBrainReplay`
compares against the vanilla scenarios in `breeze_ticks.json`. See the [brain plan](../mob-ai-brains-plan.md).

## What the captures leave out

- **Passenger and riding-target cases.** Vanilla's `ShootWhenStuck` can grant a shot while the breeze is a
  passenger. `Shoot` aims at 80 percent of a riding target's height and 30 percent otherwise. The capture leaves
  both riding cases out. Start at `BreezeAi.Fighting` with a mounted breeze and a separately mounted target.
- **Time spent trying to reach a target.** `CombatBehaviors.StopAttackingIfTargetInvalid` uses an unreachable
  age greater than 200 ticks, as vanilla does. `unreachable_200_201` takes a partial path and then advances the
  game clock by 194 ticks without stepping the entities, sensors or memory lifetimes. It samples the threshold at
  ages 200 and 201. Start with the same partial path under ordinary level ticking to cover the full interval.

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
