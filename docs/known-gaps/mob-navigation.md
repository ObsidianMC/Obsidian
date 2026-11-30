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

Ground searches also replay wide mobs near lava and in narrow gaps, wooden and iron doors for openers and
non-openers, fence corners for narrow and wide bodies, slabs, stairs, trapdoors, honey and snow beside full blocks, and
floating, sinking and airborne starts. Coordinate requests replay vanilla's surface adjustment for elevated, buried,
open-column, water and unloaded targets; stuck detection replays control-speed changes and game-time jumps; and a
mob steering a strider replays the strider's malus.

Reference behavior comes from 26.3 `PathNavigation.moveTo`, `createPath`, `followThePath`, `doStuckDetection`,
`timeoutPath`, `getGroundY`, `shouldTargetNextNodeInDirection`, `shouldRecomputePath` and `recomputePath`;
`GroundPathNavigation.createPath`, `findSurfacePosition`, `getTempMobPos` and `getSurfaceY`; `PathFinder.findPath`
and `getBestH`; `WalkNodeEvaluator.getStart`, `getNeighbors`, `isDiagonalValid`, `findAcceptedNode` and
`getFloorLevel`; `Mob.getPathfindingMalus`; the `Strider` constructor and `shouldPassengersInheritMalus`;
`Direction.Plane.HORIZONTAL`; `BinaryHeap`; `Mob.onAttributeUpdated`; and `ServerLevel.sendBlockUpdated`.
`MeleeAttackGoal.tick` supplies reach 0 and adds 15 ticks after failed movement. The capture format and reproduction
command are in [scenario captures](../scenario-captures.md).

The following boundaries remain:

- The obsolete navigator's `Target`/`TargetLocation` setters still bypass request setup. Use `IMob.Navigation`
  move methods for request transitions and completion handling.
- A one-shot coordinate request made while a ground mob cannot update its path (for example, while airborne)
  clears its current path without scheduling a retry on landing. This follows `PathNavigation.createPath`
  returning null and coordinate `moveTo` clearing the path; callers must submit the request again when no
  recomputation is already pending. The old navigator retried retained coordinate requests automatically.
- Swimming and flying mobs still use `VolumeMovement`'s six-axis neighbor search, without malus or vanilla's
  specialized neighbor rules and direct-ray corner skipping. When two fractional surface heights share a cell there,
  the volume search keeps the first one. Ground nodes are whole cells, as vanilla's are, so this no longer applies to
  ground searches.
- Swimming control speed still omits controller-specific factors: vanilla smooth swimming applies an in-water
  `0.02` factor and `outsideWaterSpeedModifier` out of water, while fish interpolate the stored speed by `0.125`.
  PR 3's swimming work covers this existing gap.
- Ground searches approximate `BlockState.isPathfindable(LAND)` from each block's path type and collision shape,
  rather than from each block's own override, when finding an airborne mob's start. Path types themselves come from
  the generated vanilla table. `GroundPathNavigation.setCanWalkOverFences`, which camels use, isn't modeled: no
  Obsidian mob walks over fences.
- `WalkNodeEvaluator.canReachWithoutCollision` and its other collision checks read block collision only. Vanilla's
  `Level.noCollision` also counts entities that act as collision, such as boats and shulkers.
- Goals other than navigation's own callers (`MobGoals`, cats, parrots, breezes, skeletons and villagers) still use the
  older Obsidian `WalkNodeEvaluator` for ground and neighbor checks. The door-opener capture replays the search with
  `canOpenDoors`; the brain behavior that opens and closes the door is outside this work.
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
