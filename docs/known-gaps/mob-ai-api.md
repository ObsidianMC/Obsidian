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
- `MobTargetEventArgs` fires for the target goals (nearest target, hurt by, alerted by an ally, an iron golem's and a
  trader llama's defending, a wolf's retaliating) and for `IMob.SetTargetAsync`. Species that set targets of their
  own outside goals don't raise it yet: bees, creakings, the ender dragon, endermen, evokers' vexes, ghasts, polar
  bears, vexes, wardens, zombified piglins and phantom spawning. Most of those run in synchronous paths; each needs an
  async path to await the event. Forgetting a target (it died or left, or a goal stopped) never raises it.
- `IVanillaGoals.HurtByTarget` always alerts mobs of the same type, as Obsidian's goal does; vanilla's
  `setAlertOthers` is optional and takes exception types.
- Camels still pause their whole goal selector while ridden, which vanilla's brain-driven camels don't. A happy ghast
  pauses its selector while a player stands on it (its still timeout).
- A NoAI mob travels only while a player steers it, as vanilla's does, by its species' rule for a steering rider:
  horses and camels (saddled), happy ghasts, nautiluses, pigs and striders (saddled, holding their stick), and plugin
  mobs. Other rideable mobs have no such rule, so under NoAI they don't move with a rider.
- When a target goal interrupts another, whose stop drops the target, and the new goal's target change is cancelled,
  the dropped target comes back only if nothing else changed the target while the event ran and it is still a valid
  target in the mob's level. Otherwise the mob is left with whatever target it has then, usually none, until a target
  goal picks one again.
- The obsolete `IGoal`, `IGoalController`, `IEntity.GoalController`, `INavigator`, `IPathfinder`, `IPathBody` and
  `IEntity.Navigator` stay until the plan's open question 4 is settled.
