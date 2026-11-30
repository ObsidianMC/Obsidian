# Mob AI API

**Status:** phase 1, its navigation API half and phase 2 navigation parity of the
[mob AI plan](../mob-ai-api-plan.md) are done; the remaining items below wait on later work.

- `IMobNavigation`, `IMob.Navigation`, `IMob.Controls`, `IAiBuilder.Navigation` and `PathRules` are available,
  including `MoveToAsync` cancellation on replacement, stop, token cancellation, removal, level change and plugin
  unload. The detached public `Navigator()` constructor and public `IsNavigating` setter are gone.
- `PathRules` has no independent `CanPassDoors` flag. Obsidian always passes open doors, matching vanilla's
  default; its evaluator cannot disable that separately. `CanOpenDoors` controls closed wooden doors. Mobs without
  a pathfinding body expose navigation but return no path; they cannot set a path-node malus.
- `PathRules` applies to ground searches only. Flying and underwater swimming volume searches ignore node malus
  (including -1), door settings, floating and fall limits; they use collision and fluid clearance. Honouring those
  settings needs separate volume-search work and parity validation.
- Navigation ownership is the plugin call active when `MoveToAsync` starts, independent of how its ValueTask is
  awaited or bridged with `AsTask`. A move started without a known plugin call is cancelled on every plugin unload.
  Cancellation runs before active plugin calls drain, so an unloading command awaiting a paused move can finish.
- `MobTargetEventArgs` fires for `IMob.SetTargetAsync`, the target goals and their stops, and the targeting species
  do on their own (see [the plugin guide](../plugin-content.md#ai)). These target changes still bypass it:
  - Cleanup of a target that's no longer valid: it died or left, the mob can't target it any more (creative or
    spectator, out of sight or range, peaceful difficulty), or a ghast's or the dragon's search finds no one.
  - A mob entering a state that allows no target: an axolotl playing dead, a wolf tamed or ordered to sit, a piglin
    admiring gold, a shulker teleporting, a wither charging after it spawns, a guardian after its beam hits, an owned
    zombie nautilus, or a plugin unloading.
- The hurt-by goal's alerts skip vanilla's team and owner checks: an alerted mob on the attacker's team, or a tamed
  one whose owner is the attacker, still turns on it. Axolotls, breezes, foxes, hoglins, zoglins, piglins, piglin
  brutes and zombie nautiluses, whose vanilla targeting is brain-driven, keep Obsidian's hurt-by goal alerting their
  own type.
- Camels still pause their whole goal selector while ridden, which vanilla's brain-driven camels don't. A happy ghast
  pauses its selector while a player stands on it (its still timeout).
- A NoAI mob travels only while a player steers it, as vanilla's does, by its species' rule for a steering rider:
  horses and camels (saddled), happy ghasts, nautiluses, pigs and striders (saddled, holding their stick), and plugin
  mobs. Other rideable mobs have no such rule, so under NoAI they don't move with a rider.
- When a target goal interrupts another, whose stop drops the target, and the new goal's target change is cancelled,
  the dropped target comes back only if nothing else changed the target while the event ran and it is still a valid
  target in the mob's level. Otherwise the mob is left with whatever target it has then, usually none, until a target
  goal picks one again.
- A handler that calls `SetTargetAsync` on the same mob during that mob's own target event is overridden by an
  uncancelled outer change when its participants remain valid. Deferred goal-stop clears are guarded by a target
  revision instead: a handler's target change supersedes the pending clear.
- The obsolete `IGoal`, `IGoalController`, `IEntity.GoalController`, `INavigator`, `IPathfinder`, `IPathBody` and
  `IEntity.Navigator` stay, and keep working, until the 26.3 port ships (the plan's open question 4).
- Movement and navigation speeds must be finite and not negative, but have no upper bound, as vanilla's speed
  modifiers have none. A huge speed, such as `1e30f`, overflows the mob's acceleration.
- A plugin unloading while the mob's navigation tick runs cancels its pending `MoveToAsync` at once, but the await
  resumes only when that tick returns. A plugin callback that blocks inside the tick delays it, as it delays the
  level's tick.
