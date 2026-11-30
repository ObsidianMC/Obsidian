# Mob navigation after the deterministic 26.3 capture replay

Ground searches now replay the native references in `Assets/navigation_paths.json`: node order, reached state and
visited count. Internal movement snapshots entity destinations; the legacy public `NavigateTo(IEntity)` adapter
continues following a live entity. Navigation accepts Manhattan reach (ordinary requests 1, melee 0),
uses width/vertical waypoint tolerances and advances at overshot corners. Search budgets read the current follow
range and required length for every search. Committed client-notified collision changes queue navigation work
outside block/transfer locks, with the remaining-path proximity test and the strict greater-than-20-ticks
recompute interval. The world tick drains late random-tick and block-event changes before ticking entities.
Ordinary stops retain a pending recompute, destination and reach; completed paths retain their final node index.
The native `stops` checkpoints verify both resume after the throttle expires. Level changes, removal, death and
plugin unload instead discard the request, so navigation cannot revive across those lifecycle boundaries.

Plugins use `IMob.Navigation` and `IMob.Controls`, with path settings exposed through `PathRules` and
`IAiBuilder.Navigation`. `MoveToAsync` completes with the navigation result or cancellation on replacement,
stop, token cancellation, removal, level change or plugin unload. Accepted `IMob.Navigation` moves end legacy
entity following; an automatic follow search cannot replace a newer request accepted while that search was running.

Reference behavior comes from 26.3 `PathNavigation.moveTo`, `createPath`, `followThePath`,
`shouldTargetNextNodeInDirection`, `shouldRecomputePath` and `recomputePath`; `PathFinder.findPath` and `getBestH`;
`WalkNodeEvaluator.getNeighbors`; `Direction.Plane.HORIZONTAL`; `BinaryHeap`; `Mob.onAttributeUpdated`; and
`ServerLevel.sendBlockUpdated`. `MeleeAttackGoal.tick` supplies reach 0 and adds 15 ticks after failed movement.
The capture format and reproduction command are in [scenario captures](../scenario-captures.md).

The following boundaries remain:

- The obsolete navigator's `Target`/`TargetLocation` setters still bypass request setup. Use `IMob.Navigation`
  move methods for request transitions and completion handling.
- A one-shot coordinate request made while a ground mob cannot update its path (for example, while airborne)
  clears its current path without scheduling a retry on landing. This follows `PathNavigation.createPath`
  returning null and coordinate `moveTo` clearing the path; callers must submit the request again when no
  recomputation is already pending. The old navigator retried retained coordinate requests automatically.
- The captures use an adult ground zombie. They do not establish complete parity for wide mobs, doors, fences,
  partial collision surfaces, floating ground mobs, swimming or flying evaluators. `WalkNodeEvaluator` still
  selects terrain surfaces with Obsidian's existing swept-box clearance checks. `VolumeMovement` still uses its
  existing six-axis neighbor search; specialized vanilla flying/swimming neighbor rules and direct-ray corner
  skipping are not implemented by this work.
  When two accepted fractional surface heights share a cell, the search retains the first height and ignores
  later edges to the other height, keeping each stored waypoint consistent with its validated parent edge.
- `GroundPathNavigation.findSurfacePosition` adjusts coordinate targets above or below solid terrain. Obsidian's
  raw search retains the supplied target cell. The elevated-target capture intentionally tests raw `PathFinder`,
  rather than claiming that it reproduces this navigation-level target adjustment.
- Existing stuck detection uses navigation-tick time spent on each node and the movement-speed attribute. Vanilla
  uses game-time accumulation and the mob's current control speed.
- Block writes remain coalesced until an unlocked entity-action drain or the pre-entity phase. The native
  `collision_notification.json` case `ordered_block_clear` records air -> stone -> air at `(4,65,0)`, game time 100:
  vanilla retains the intermediate step-up path through tick 120 and searches flat terrain at 121; Obsidian searches
  final air at the drain. Matching those intermediate searches requires unlocking the write chain between writes.
  The dynamic replacement/removal cases now replay vanilla: replacing an open shulker with stone leaves the path
  unchanged, while removal to air recomputes. Vanilla also queries the old state's fallback shape after removal,
  losing the expanded lid. Published plugin collision changes, including unloading to saved data and rebinding,
  queue navigation work outside locks; equivalent occupied volumes do not trigger a search.
  Resident `/data` loads queue shape/client snapshots for the next block-entity update phase. The `Load` callback
  itself still runs on the caller's thread and can race the level tick; that pre-existing boundary is unchanged.
- A deferred NBT collision notification is lost when a plugin entity on a beacon publishes empty collision,
  `/data` changes it to full, and stone replaces the block before the next tick, because both states' fallbacks match.
- A staged NBT load can publish shapes directly after becoming resident when its `GetUpdateData` or `GetShapes`
  callback inserts the entity through `SetBlockEntityAt` during the load.
- Mounted mobs still read their own malus array. Vanilla `Mob.getPathfindingMalus` can inherit the controlled
  vehicle's malus when that vehicle opts in. This needs a separate mounted-navigation capture and mob-level work.
- Melee's failure delay is matched to the native method, but the new fixture does not replay random goal timing
  or attacks. Phase 3 owns the Java-compatible mob random source and wandering/panic captures.

Entity-following callers were audited without changing their goal cadence: `TemptGoal`, `FollowParentGoal`,
`BreedGoal`, `BlazeAttackGoal`, `BreezeAttackGoal`, `CatFollowOwnerGoal`, `LlamaSpitGoal`, `DrownedTridentGoal`,
`FollowSchoolGoal`, `NautilusFollowOwnerGoal`, `ParrotFollowGoal`, `PiglinCrossbowGoal`, `PillagerCrossbowGoal`,
`BowAttackGoal`, `SkeletonHorseRiderGoal`, `SnowGolemAttackGoal`, `TraderLlamaFollowGoal`, `WitchThrowPotionGoal`
and `WolfFollowOwnerGoal` already request fresh movement from their ticks or their existing path timers.
`NavigationGoal` sends entity requests through the internal snapshot entry point; `MeleeAttackGoal` also supplies
reach 0 and the failed-movement delay. Coordinate-following brain approximations and their species-specific
behavior remain outside this navigation change.
