# Progress parity


The core progress API, vanilla save envelopes and packet fields are implemented. These gaps keep phase 5's
Progress item from being marked done:

- Advancement visibility is currently reset-plus-all, including recipe and hidden definitions. Content reload
  also resets everything. Displays use the server's compact tree layout, replayed against vanilla 26.3 captures;
  visibility-depth rules, chat announcements and full icon component JSON parsing remain. Display flags and telemetry
  are encoded, but telemetry is not collected.
- Supported triggers are listed in [Progress](../plugin-content.md#progress). `bred_animals` is deferred because
  breeding currently keeps no responsible-player identity. Other trigger ids never fire.
- Predicate support is deliberately strict. Unsupported condition fields never match, including component
  predicates other than active enchantments, entity flags/equipment/effects/subpredicates, killing-blow/damage
  predicates, biome/structure/light/fluid/smokey location predicates, `recipe_crafted` ingredients, location
  offsets, and arbitrary loot predicate terms. Add these to `ProgressConditions` with captured references before
  enabling the affected vanilla advancements.
- `inventory_changed` observes inventory versions on a tick, so transient changes between ticks are not captured.
  `location` runs every 20 ticks. Placement, plugin item-on-block uses and portal igniters fire
  `item_used_on_block`; successful bucket/entity use, music-block, campfire and queued bone-meal operations still
  need their own confirmation hooks. There is no broad attempt-based fallback that could grant failed actions.
- Recipe rewards explicitly add existing displays, persist known recipe ids in `recipeBook.recipes`, and fire
  `recipe_unlocked` on first reward unlock, under the player's tick gate, so a save sees a recipe known only together
  with its trigger having fired; if the trigger throws, the recipe is forgotten again. Taking a furnace's, blast
  furnace's or smoker's result takes the recipes it cooked with the output and queues them for the player's next
  progress tick, which does the same for each, then fires `recipe_crafted` for each (`furnace_results.json`). Crafted
  recipes' `recipe_crafted` uses the same queue. A player leaving is given what's queued before the leave's save; a
  server stopping hard before the next tick loses what that tick would have given (never a recipe known without its
  trigger). The existing recipe book still exposes all crafting recipes on join and holds no cooking displays, so a
  cooking recipe unlocked this way is known and saved but the client's furnace recipe book isn't told; selective
  unlocking, cooking displays and vanilla recipe-book settings, notifications and highlights are a separate change.
- A reward's loot items are handed over through the inventory work of the flow that fired the trigger. Grants made
  from the player's progress tick or their leave run outside any such work, so the items arrive under the tick gate,
  before any save. A trigger fired inside an inventory transaction (a click or a trade, say) is granted once the
  transaction let go of its locks, under the gate, but the items are queued to the transaction again and handed over
  after the gate is released. A leave that takes the gate in between saves the player without them, and they're then
  added to a player who has left, so they're gone when the player comes back.
- Function reward identifiers are read but cannot execute: the server has no Minecraft function system. Loot
  rewards use the existing loot evaluator and inherit its unsupported-condition/table-loading limitations.
- Automatic statistics cover play/world time, death/rest/sneak timers, deaths, jumps, common movement distances,
  combat damage and kills, mining, crafting, consumables, block placement, plugin uses, bows/crossbows/tridents,
  thrown eyes, item breakage, pickups and drops. Remaining vanilla custom interactions, vehicle distances,
  scoreboard stat criteria, and item uses outside those confirmed hooks need additional event integration.
  The requested swim/distance stats follow the server's existing movement flags and terrain checks; complete
  physics/swimming validation is outside progress. Statistics are sent on request, not periodically unsolicited.
- **Damage resisted and absorbed.** Vanilla's `LivingEntity.getDamageAfterMagicAbsorb` awards the player damage
  resisted, and `Player.actuallyHurt` awards damage absorbed. Obsidian applies both reductions and records damage
  taken, but omits the two mitigation statistics. Capture a fresh Normal sonic hit with Resistance I and at
  least eight absorption points. Compare the player's resisted and absorbed stat increases of 20 and 80.
- Custom stat ids are synced and remain reserved across unload. The Obsidian client's registry API still needs
  matching custom-stat registration before a client-side plugin can declare these through the same method.
  Server-only players (`ServerPlayer`) and alternative `IPlayer` implementations retain the default unsupported
  progress accessors; the persisted implementation currently belongs to connected `Player` instances.
- `/advancement` currently accepts an online player and `only`, with an optional criterion. Selector targets and
  `everything`, `from`, `until`, `through` modes are deferred. Older save versions are retained/read without
  running Mojang data fixers; renamed historical stat/advancement ids are not migrated.

Continue in `Obsidian/Progress`, `Player.Progress.cs`, and the three registries for advancements, triggers and
custom statistics. Existing gameplay files only contain small calls into that runtime. The three tests in
`Obsidian.Tests/Progress.cs` replay captured vanilla 26.3 packet/save fixtures and exercise reward idempotence
and plugin unload/reload.
