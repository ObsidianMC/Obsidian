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
- A NoAI mob travels only while a player steers it, as vanilla's does. Horses, happy ghasts, nautiluses, striders and
  plugin mobs say when their rider steers; pigs and camels don't yet, so a NoAI pig or camel doesn't move under a
  steering rider, unlike vanilla's.
- The obsolete `IGoal`, `IGoalController` and `IEntity.GoalController` stay until the plan's open question 4 is
  settled.
