# Mob AI API

**Status:** phase 1 of the [mob AI plan](../mob-ai-api-plan.md) is done without its navigation half; the rest waits
on the plan's later phases.

- Plugins have no navigation API of their own: `IMobNavigation`, `IMob.Navigation`, `IMob.Controls`,
  `IAiBuilder.Navigation` and `PathRules` come after the plan's phase 2, which reworks `Navigator`. Until then
  `IEntity.Navigator` (`INavigator`) is what plugins have, with its public `Navigator()` constructor and
  `IsNavigating` setter.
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
- The obsolete `IGoal`, `IGoalController` and `IEntity.GoalController` stay until the plan's open question 4 is
  settled.
