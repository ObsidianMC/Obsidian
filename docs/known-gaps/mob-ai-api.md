# Mob AI API

**Status:** phase 1 of the [mob AI plan](../mob-ai-api-plan.md) is done without its navigation half; the rest waits
on the plan's later phases.

- Plugins have no navigation API of their own: `IMobNavigation`, `IMob.Navigation`, `IMob.Controls`,
  `IAiBuilder.Navigation` and `PathRules` come after the plan's phase 2, which reworks `Navigator`. Until then
  `IEntity.Navigator` (`INavigator`) is what plugins have, with its public `Navigator()` constructor and
  `IsNavigating` setter.
- `MobTargetEventArgs` fires for `IMob.SetTargetAsync`, the target goals, and the targeting species do on their own
  (see [the plugin guide](../plugin-content.md#ai)). These target changes still bypass it:
  - A bee that a hive harvest angers: the harvest sets the target from its block use's synchronous effects.
  - A phantom spawned at night, which the synchronous mob spawner aims at its player before it joins the level.
  - A goal's `Stop`, which is synchronous: the nearest-target, hurt-by, iron golem, trader llama, wolf and guardian
    goals clear the target there. For the same reason an untamed wolf whose anger runs out, whose retaliating goal
    stops with it, and a spider giving up in daylight, whose target goals stop first, clear it directly.
  - Cleanup of a target that's no longer valid: it died or left, the mob can't target it any more (creative or
    spectator, out of sight or range, peaceful difficulty), or a ghast's or the dragon's search finds no one.
  - A mob entering a state that allows no target: an axolotl playing dead, a wolf tamed or ordered to sit, a piglin
    admiring gold, a shulker teleporting, a wither charging after it spawns, a guardian after its beam hits, an owned
    zombie nautilus, or a plugin unloading.
- `IVanillaGoals.HurtByTarget` always alerts mobs of the same type, as Obsidian's goal does; vanilla's
  `setAlertOthers` is optional and takes exception types.
- Camels still pause their whole goal selector while ridden, which vanilla's brain-driven camels don't. A happy ghast
  pauses its selector while a player stands on it (its still timeout).
- NoAI mobs with a passenger still travel, so a mount's own code decides whether a rider steers it; vanilla moves
  only a mount whose controlling passenger is a player.
- The obsolete `IGoal`, `IGoalController` and `IEntity.GoalController` stay until the plan's open question 4 is
  settled.
