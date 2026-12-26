# Zoglins

**Status:** open.

The zoglin runs on vanilla's zoglin brain (`ZoglinAi.cs`) instead of goals: the nearest-living and nearest-player
sensors; a core activity that looks at its look target and walks to its walk target; an idle activity that picks the
nearest visible living entity it may attack (no zoglin or creeper), glances at any entity within 8 blocks, and
strolls, walks to what it looks at or waits; and a fight activity, while it has a target, that walks to the target
until it's in reach, hits it every 40 ticks (15 for a baby) and drops it once it can't be attacked, is dead or gone, or
the zoglin has failed to reach it for over 200 ticks. It growls as it starts to fight, is aggressive while it has a
target and plays its angry sound in place of its ambient one. A hit from a living entity it may attack, not more than
4 blocks further than its target, makes that entity its target for 200 ticks. Its hit is vanilla's
`HoglinBase.hurtAndThrowTarget`, drawing from the level's random; a baby has its own box (0.75 by 0.85) and a 0.5
attack damage, and spawn finalization makes a fifth of zoglins babies from the level's random. The combat behaviours
are shared (`CombatBehaviors.cs`), and the brain changes the target through the mob's cancellable target path.

`ZoglinBrainReplay` replays nine whole-zoglin captures (`zoglin_ticks.json`) and matches every field of every tick
except what its three named exclusions leave out: step sounds ([mob step sounds](mob-step-sounds.md)), sounds beyond
vanilla's hearing range and the pose of an actor the zoglin killed ([camels](camels.md), "A dying horse stops its AI
step", which covers the dying pose). These parts are still Obsidian's own, or not covered by those captures:

- **A throw's push isn't compared.** The capture's player isn't ticked and its actors have no AI, so neither moves,
  and rows don't record the player's motion. The throw's three level draws are compared (`HoglinBase.throwTarget`);
  the push it gives, turned by vanilla's sine table, isn't.
- **A hit counts as landed when the target's health dropped.** Vanilla's `HoglinBase.hurtAndThrowTarget` throws the
  target when `hurtServer` returns true, which includes a hit that absorption hearts take whole. Obsidian's
  `ZoglinAttack` throws only when the target's health went down, as `HoglinAttack` does.
- **A shield doesn't throw its holder.** Vanilla's `Zoglin.blockedByItem` throws a target that blocked the hit with a
  shield; Obsidian's zoglin doesn't.
- **Arm swings aren't recorded.** `CombatBehaviors.MeleeAttack` swings the main hand, as vanilla's `MeleeAttack` does
  (`Mob.swingForAttack`), but rows record no swing animations.
- **Melee reach is computed in single precision and ignores a vehicle.** `Mob.IsWithinMeleeRange` grows the box by
  `MathF.Sqrt(2.04f) - 0.6f`; vanilla's `Mob.isWithinMeleeAttackRange` uses the double `Math.sqrt(2.04F) - 0.6F`, and
  its `getAttackBoundingBox` joins a ridden vehicle's box. No capture has a zoglin riding or at the reach's edge.
- **Uncaptured paths.** The creeper and ghast exclusions (`Zoglin.findNearestValidAttackTarget`, `Mob.canAttack`),
  peaceful difficulty, team allies (`TargetingConditions`), a zoglin that converts from a hoglin, leashes, swimming
  (vanilla's zoglin has no swim behaviour) and a zoglin killed while fighting follow vanilla's code, but no capture
  covers them.
