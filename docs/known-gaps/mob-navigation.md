# Mob navigation after the deterministic 26.3 capture replay

Ground searches now replay the native references in `Assets/navigation_paths.json`: node order, reached state and
visited count. Navigation snapshots entity destinations, accepts Manhattan reach (ordinary requests 1, melee 0),
uses width/vertical waypoint tolerances and advances at overshot corners. Search budgets read the current follow
range and required length for every search. Committed client-notified collision changes queue navigation work
outside block/transfer locks, with the remaining-path proximity test and the strict greater-than-20-ticks
recompute interval. The world tick drains late random-tick and block-event changes before ticking entities.
Ordinary stops retain a pending recompute, destination and reach; completed paths retain their final node index.
The native `stops` checkpoints verify both resume after the throttle expires. Level changes, removal, death and
plugin unload instead discard the request, so navigation cannot revive across those lifecycle boundaries.

Reference behavior comes from 26.3 `PathNavigation.moveTo`, `createPath`, `followThePath`,
`shouldTargetNextNodeInDirection`, `shouldRecomputePath` and `recomputePath`; `PathFinder.findPath` and `getBestH`;
`WalkNodeEvaluator.getNeighbors`; `Direction.Plane.HORIZONTAL`; `BinaryHeap`; `Mob.onAttributeUpdated`; and
`ServerLevel.sendBlockUpdated`. `MeleeAttackGoal.tick` supplies reach 0 and adds 15 ticks after failed movement.
The capture format and reproduction command are in [scenario captures](../scenario-captures.md).

The following boundaries remain:

- The new public mob API and asynchronous navigation completion belong to phase 1 and its follow-up. This change
  adds internal search/move options only. Legacy `Target`/`TargetLocation` setters still bypass request setup until
  the phase 1 adapters replace them.
- The captures use an adult ground zombie. They do not establish complete parity for wide mobs, doors, fences,
  partial collision surfaces, floating ground mobs, swimming or flying evaluators. `WalkNodeEvaluator` still
  selects terrain surfaces with Obsidian's existing swept-box clearance checks. `VolumeMovement` still uses its
  existing six-axis neighbor search; specialized vanilla flying/swimming neighbor rules and direct-ray corner
  skipping are not implemented by this work.
- `GroundPathNavigation.findSurfacePosition` adjusts coordinate targets above or below solid terrain. Obsidian's
  raw search retains the supplied target cell. The elevated-target capture intentionally tests raw `PathFinder`,
  rather than claiming that it reproduces this navigation-level target adjustment.
- Existing stuck detection uses navigation-tick time spent on each node and the movement-speed attribute. Vanilla
  uses game-time accumulation and the mob's current control speed.
- Block writes are coalesced until an unlocked entity-action drain or the pre-entity phase. The replay covers a
  drain after each complete wall change; it does not claim vanilla's intermediate searches between several writes
  in the same locked update chain. Changes during an entity tick are observed by the next drain. Block-entity
  collision is read from its currently published shape; a removed/replaced entity's previous dynamic shape cannot
  be recovered here. Dynamic shape changes without a committed block-state change are not subscribed to.
- Mounted mobs still read their own malus array. Vanilla `Mob.getPathfindingMalus` can inherit the controlled
  vehicle's malus when that vehicle opts in. This needs a separate mounted-navigation capture and mob-level work.
- Melee's failure delay is matched to the native method, but the new fixture does not replay random goal timing
  or attacks. Phase 3 owns the Java-compatible mob random source and wandering/panic captures.

Entity-following callers were audited without changing their goal cadence: `TemptGoal`, `FollowParentGoal`,
`BreedGoal`, `BlazeAttackGoal`, `BreezeAttackGoal`, `CatFollowOwnerGoal`, `LlamaSpitGoal`, `DrownedTridentGoal`,
`FollowSchoolGoal`, `NautilusFollowOwnerGoal`, `ParrotFollowGoal`, `PiglinCrossbowGoal`, `PillagerCrossbowGoal`,
`BowAttackGoal`, `SkeletonHorseRiderGoal`, `SnowGolemAttackGoal`, `TraderLlamaFollowGoal`, `WitchThrowPotionGoal`
and `WolfFollowOwnerGoal` already request fresh movement from their ticks or their existing path timers.
Only `MeleeAttackGoal` changed. Coordinate-following brain approximations and their species-specific behavior
remain outside this navigation change.
