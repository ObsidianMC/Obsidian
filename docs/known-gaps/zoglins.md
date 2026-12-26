# Zoglins

**Status:** open.

The zoglin runs on vanilla's zoglin brain (`ZoglinAi.cs`) instead of goals: the nearest-living and nearest-player
sensors; a core activity that looks at its look target and walks to its walk target; an idle activity that picks the
nearest visible living entity it may attack (no zoglin, creeper, ghast, teammate or invulnerable entity), glances at
any entity within 8 blocks, and strolls, walks to what it looks at or waits; and a fight activity, while it has a
target, that walks to the target until it's in reach, hits it every 40 ticks (15 for a baby) and drops it once it can't
be attacked, is dead or gone, or the zoglin has failed to reach it for over 200 ticks. It growls as it starts to fight,
is aggressive while it has a target and plays its angry sound in place of its ambient one. A hit from a living entity
it may attack, not more than 4 blocks further than its target, makes that entity its target for 200 ticks. Its hit is
vanilla's `HoglinBase.hurtAndThrowTarget`, drawing from the level's random: an adult throws a target that took the hit,
one whose absorption took all of it included, and the new velocity goes to the target's own client and those around it.
A baby has its own box (0.75 by 0.85) and a 0.5 attack damage, and spawn finalization makes a fifth of zoglins babies
from the level's random. The combat behaviours are shared (`CombatBehaviors.cs`), and the brain changes the target
through the mob's cancellable target path.

`ZoglinBrainReplay` replays 13 whole-zoglin captures (`zoglin_ticks.json`) and matches every field of every tick
except what its four named exclusions leave out: step sounds ([mob step sounds](mob-step-sounds.md)), sounds beyond
vanilla's hearing range, the pose of an actor the zoglin killed ([camels](camels.md), "A dying horse stops its AI
step", which covers the dying pose) and the player's motion after the first hit (below). The motion each hit and throw
gives the actors is compared on every tick. These parts are still Obsidian's own, or not covered by those captures:

- **A hit within a player's hurt cooldown knocks it back.** Vanilla's `LivingEntity.hurtServer` knocks a target back
  only on a hit past the hurt cooldown (its `tookFullDamage`). Obsidian's `PlayerBase.DamageCombatAsync` knocks a
  player back on every accepted melee or projectile hit; its mobs follow vanilla. The capture's player isn't ticked,
  so every hit after the first lands within its cooldown, and vanilla's mobs also push a player they touch
  ([camels](camels.md)): the replay compares the player's motion through the first hit's knockback and throw only.
- **A shield doesn't throw its holder.** Vanilla's `Zoglin.blockedByItem` throws a target that blocked the hit with a
  shield. A blocked hit tells its attacker nothing in Obsidian (`PlayerBase.DamageCombatAsync`), so the zoglin doesn't.
- **A hit's enchantments do nothing after it.** Vanilla's `HoglinBase.hurtAndThrowTarget` runs
  `EnchantmentHelper.doPostAttackEffects` (thorns, for one) before the throw; Obsidian's `ZoglinAttack` runs none.
- **A tamed pet of a teammate can be picked.** `Sensor.isEntityAttackable` leaves out allies through
  `Entity.isAlliedTo`; `TamableAnimal.getTeam` and `considersEntityAsAlly` take a pet's from its owner. Obsidian
  compares the two entities' own teams only (`VanillaSensor.IsAttackable`).
- **A temporarily invulnerable entity can be picked.** Vanilla's `LivingEntity.canBeSeenAsEnemy` asks
  `Entity.isInvulnerable`, which includes the `invulnerable_time` countdown (`Entity.isTemporarilyInvulnerable`).
  Obsidian doesn't count that down, and reads only the saved `Invulnerable` flag and a player's abilities.
- **Arm swings aren't recorded.** `CombatBehaviors.MeleeAttack` swings the main hand, as vanilla's `MeleeAttack` does
  (`Mob.swingForAttack`), but rows record no swing animations.
- **Melee reach is computed in single precision and ignores a vehicle.** `Mob.IsWithinMeleeRange` grows the box by
  `MathF.Sqrt(2.04f) - 0.6f`; vanilla's `Mob.isWithinMeleeAttackRange` uses the double `Math.sqrt(2.04F) - 0.6F`, and
  its `getAttackBoundingBox` joins a ridden vehicle's box. No capture has a zoglin riding or at the reach's edge.
- **Melee reach ignores the active item's range.** Vanilla's `Mob.isWithinMeleeAttackRange` takes its least and
  greatest reach from the `attack_range` component of the item in use; `Mob.IsWithinMeleeRange` always uses the default
  reach.
- **A lethal hit retaliates before the zoglin dies.** Vanilla's `Zoglin.hurtServer` picks the attacker once
  `LivingEntity.hurtServer` has finished, its hurt sound and death included. Obsidian's `Zoglin.OnHurtAsync` runs before
  both, so a zoglin a hit kills still raises the target event for its attacker, though the change isn't made.
- **The regular spawner finalizes a zoglin too early.** Vanilla's `BaseSpawner.serverTick` loads the spawn data, checks
  that the mob fits, and only then finalizes one from bare data. Obsidian's (`MobSpawner.Blocks.cs`) finalizes every
  mob as it initializes its AI, before it reads custom spawn data and before the last fit check, so a zoglin with
  custom data, or one that then doesn't fit, draws from the level's random where vanilla's doesn't.
- **The follow range's spawn bonus joins its base value.** Vanilla's `Mob.finalizeSpawn` adds the `random_spawn_bonus`
  attribute modifier. Obsidian folds the bonus into the base value, so a save holds no modifier.
- **A creeper and a ghast don't finalize from the level's random.** Vanilla's `Mob.finalizeSpawn` draws two doubles and
  a float for every mob. The replay takes those draws itself for its creeper and ghast actors.
- **A hoglin's conversion leaves some state behind.** Vanilla's `ConversionType.SINGLE` moves the leash, the passenger
  and the vehicle over, and copies absorption and active effects, and the new zoglin starts at full health
  (`Hoglin.finishConversion`). Obsidian's `Mob.ConvertToAsync` carries none of those, and keeps the hoglin's health.
- **The sound range is judged from the start of the tick.** Vanilla's `ServerLevel` picks a sound's listeners as it
  plays. The replay's range exclusion measures from where each mob was as the tick began, so a mob that crosses the
  16-block edge and plays a sound in one tick could be judged wrongly.
- **Uncaptured paths.** Peaceful difficulty (`LivingEntity.canAttack`), a zoglin that converts from a hoglin, leashes,
  swimming (vanilla's zoglin has no swim behaviour) and a zoglin killed while fighting have no capture.
