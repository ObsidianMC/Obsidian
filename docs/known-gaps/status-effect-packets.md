# Status effect packets

**Status:** partial. A player's ordinary effect updates, including Darkness, reach that player.

- **Effect recipients and blend flags.** Vanilla's `ServerPlayer.onEffectAdded` sets the blend bit (8) on
  the player's first update. `LivingEntity.sendEffectToPassengers` and `LivingEntity.onEffectsRemoved` send
  updates and removals to riders, and `ServerPlayer.onEffectsRemoved` sends removals to the affected player.
  Obsidian omits the blend bit and sends player updates only to the affected player. Mob updates and all
  removals go to the whole level. Vanilla's `LivingEntity.updateSynchronizedMobEffectParticles` supplies
  the visual metadata for bystanders. Obsidian sends an empty particle list. Capture apply, refresh and
  removal for a player and a mob with riders and bystanders.
  Vanilla's `PlayerList.placeNewPlayer` resends saved effects at login. Obsidian neither restores them from
  player NBT nor resends them at login. Compare a reconnect with an active effect and a dimension transfer,
  where Obsidian sends the player's active effects to their own client with particle and icon flags set.
