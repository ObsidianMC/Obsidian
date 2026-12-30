# Death protection

**Status:** open. Obsidian's ordinary lethal damage path skips held-item death protection.

- **Held protection items.** Vanilla's `LivingEntity.checkTotemDeathProtection` checks both hands when
  ordinary damage is lethal. It consumes one protection item, restores one health, applies its effects and
  broadcasts entity event 35. Obsidian goes through death handling for both players and mobs. Capture a
  lethal warden hit on a player and on a mob holding a Totem of Undying, and compare the item, health,
  effects and event.
