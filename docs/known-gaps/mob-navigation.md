# Mob navigation after the deterministic 26.3 capture replay

Ground searches now replay the native references in `Assets/navigation_paths.json`: node order, reached state and
visited count. Internal movement snapshots entity destinations; the legacy public `NavigateTo(IEntity)` adapter
continues following a live entity. Navigation accepts Manhattan reach (ordinary requests 1, melee 0),
uses width/vertical waypoint tolerances and advances at overshot corners. Search budgets read the current follow
range and required length for every search. Committed client-notified collision changes queue navigation work
outside block/transfer locks, with the remaining-path proximity test and the strict greater-than-20-ticks
recompute interval. A change in a chunk that doesn't tick blocks as it happens (`IsBlockTicking`) queues none, as in
vanilla. The world tick drains late random-tick and block-event changes before ticking entities.
Ordinary stops retain a pending recompute, destination and reach; completed paths retain their final node index.
The native `stops` checkpoints verify both resume after the throttle expires. Level changes, removal and plugin unload
instead discard the request and the path, so navigation cannot revive across those lifecycle boundaries.

A mob's death ends its request but keeps its path to be read, as vanilla's corpse does (`Navigator.EndRequest`): a
plugin's `MoveToAsync` completes as cancelled, also one that is still searching, and block changes don't make the corpse
search again. Vanilla's corpse
can still get a new path from a block change until it's removed. The ender dragon drops its path too.

Whether a chunk ticks blocks is asked as the change is published. A block use publishes its changes after it stored them
(`BlockUseEffects.Publish`), so a chunk that starts or stops ticking in between is judged by the later state. Vanilla
asks as it stores the block (`Level.setBlock`).

Plugins use `IMob.Navigation` and `IMob.Controls`, with path settings exposed through `PathRules` and
`IAiBuilder.Navigation`. `MoveToAsync` completes with the navigation result or cancellation on replacement,
stop, token cancellation, death, removal, level change or plugin unload. Accepted `IMob.Navigation` moves end legacy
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

Flying, swimming and amphibious mobs now search with vanilla's own evaluators, replayed from
`Assets/volume_navigation_paths.json`: bees and parrots through gaps, over lava, past doors and fences and to
unreachable targets, with and without floating; an allay, baby and adult happy ghasts; cod, dolphins, squid,
guardians, elder guardians and tadpoles in open or narrow water, a dolphin breaching and a cod held under the
surface; and turtles, frogs, axolotls and drowned crossing land and water, through closed, opening and open doors,
with the axolotl's water malus reset; and a wither starting in water, floating and not. Coordinate requests replay
each navigation's direct-move check, path updates and cauldron trimming. A dolphin, a cod, a nautilus and a zombie
nautilus replay stuck timing from the speed their controls store.
The basis is 26.3 `FlyNodeEvaluator`, `SwimNodeEvaluator`, `AmphibiousNodeEvaluator` and `FrogNodeEvaluator`;
`FlyingPathNavigation`, `WaterBoundPathNavigation`, `AmphibiousPathNavigation` and `FrogPathNavigation`, including
`canUpdatePath`, `getTempMobPos`, `canMoveDirectly` and `PathNavigation.trimPath`; each mob's `createNavigation` and
constructor malus; and `SmoothSwimmingMoveControl` and `FishMoveControl`. Plugin bodies choose the flying or
swimming evaluator from `FlyingNavigation` and `SwimmingNavigation`. Their terrain must still be free for each
step: at the higher endpoint's height for a walking step, and across both endpoints for a flying or swimming one.
A swimming step must also end where the terrain's `IsInFluid` reports water. A move trims its route for cauldrons
before it takes the navigation's lock, so a plugin's chunk answers that read outside it.

`Navigator.ProbePath` asks for a path without walking it, as vanilla's `createPath` does when a behaviour calls it
directly. A path it finds, even one that stops short, leaves its target and reach on the navigator and resets the stuck
timeout, but the current route stays. If the current route already leads there, it returns that one. Only the goat's
long-jump search and ram preparation use it, and `GoatBrainReplay` checks the target it leaves. `FindPath` and
`TryFindPath` still leave no target.

The following boundaries remain:

- The obsolete navigator's `Target`/`TargetLocation` setters still bypass request setup. Use `IMob.Navigation`
  move methods for request transitions and completion handling.
- A one-shot coordinate request made while a ground mob cannot update its path (for example, while airborne)
  clears its current path without scheduling a retry on landing. This follows `PathNavigation.createPath`
  returning null and coordinate `moveTo` clearing the path; callers must submit the request again when no
  recomputation is already pending. The old navigator retried retained coordinate requests automatically.
- The adult happy ghast navigates with flying navigation and the baby's settings. Vanilla gives the adult a ground
  navigation its goals never use, and moves it through its own controls; that ridden and leashed movement isn't
  captured. The ghast and the bat aren't `PathfinderMob`s: vanilla gives them a ground navigation their movement
  doesn't use, and Obsidian keeps them on ground navigation.
- Flying and swimming mobs still move through Obsidian's `VolumeMoveControl` rather than `FlyingMoveControl`, and it
  forgets the wanted position once it has moved, so the controls replay compares speed and progress but not the
  wanted position. The stored speed follows `SmoothSwimmingMoveControl` and `FishMoveControl`; the frog's ×0.2
  movement-speed override feeds its smooth-swimming speed. The out-of-water smooth-swimming speed and its turning
  factor follow the bytecode but aren't captured, nor is the frog's shallow-water penalty below sea level minus 10.
- `MobGoals`' random positions for flying and swimming mobs still test cells with `VolumeMovement.UsesVolume` and
  `CanOccupy` rather than vanilla's evaluators. That code belongs to the goal work (PR 4).
- Ground searches approximate `BlockState.isPathfindable(LAND)` from each block's path type and collision shape,
  rather than from each block's own override, when finding an airborne mob's start. Path types themselves come from
  the generated vanilla table. `GroundPathNavigation.setCanWalkOverFences`, which camels use, isn't modeled: no
  Obsidian mob walks over fences (see [camels](camels.md)).
- `WalkNodeEvaluator.canReachWithoutCollision` and its other collision checks read block collision only. Vanilla's
  `Level.noCollision` also counts entities that act as collision, such as boats and shulkers.
- Goals other than navigation's own callers (`MobGoals`, cats, parrots, breezes, skeletons and villagers) still use the
  older Obsidian `WalkNodeEvaluator` for ground and neighbor checks. The door-opener capture replays the search with
  `canOpenDoors`; the brain behavior that opens and closes the door (`InteractWithDoorBehavior.cs`) is replayed with the
  [piglin brute](piglin-brutes.md).
- When a mob has dealt with the last door it remembered, `InteractWithDoorBehavior` erases its `doors_to_close` memory.
  Vanilla empties the set in place, so the memory stays present with nothing in it. No captured route gets that far.
- A mob opens or closes a door only if the door is still as it saw it (`InteractWithDoorBehavior.TrySetOpenAsync`). The
  check that the chunk is loaded comes before that write, though, so a chunk that unloads between the two can be loaded
  again by the write.
- A path in a brain's memory reads its progress from the navigator (`MoveToTargetBehavior.ToMemory`). Once the navigator
  replaces that path, the memory keeps the progress that was last read, until the move behavior stores the new path.
  Vanilla's path carries its own progress, so the old one still says how far the mob got. Doors are handled before the
  move behavior stores the new path, so a mob can act on a node it already passed, or hold a door open for another mob,
  or close it on one, by out-of-date progress. The captured follower has a constant progress and doesn't show it.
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
`FollowSchoolGoal`, `ParrotFollowGoal`, `PiglinCrossbowGoal`, `PillagerCrossbowGoal`,
`BowAttackGoal`, `SkeletonHorseRiderGoal`, `SnowGolemAttackGoal`, `TraderLlamaFollowGoal`, `WitchThrowPotionGoal`
and `WolfFollowOwnerGoal` already request fresh movement from their ticks or their existing path timers.
`NavigationGoal` sends entity requests through the internal snapshot entry point; `MeleeAttackGoal` also supplies
reach 0 and the failed-movement delay. Coordinate-following brain approximations and their species-specific
behavior remain outside this navigation change.
