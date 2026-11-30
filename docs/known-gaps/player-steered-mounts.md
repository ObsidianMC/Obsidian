# Player-steered mounts

**Status:** open.

While a player steers a mob, vanilla's server doesn't move it. `LivingEntity.isEffectiveAi` is false whenever a player
is the controlling passenger, so the mob runs no `serverAiStep`, and `travelRidden` leaves its movement to the client,
which sends the mount's position back in `ServerboundMoveVehiclePacket`. The server only checks that position and keeps
it. Obsidian skips the AI step the same way, but its mob never receives a client position in the replay, since the
capture sends no rider input and records the mount where the client put it.

`MobAiTickReplay` leaves this movement out through its `SteeredMounts` exclusion. On every tick where vanilla's
`controller` is the player, it drops `position`, `motion` and `onGround` from both rows, then moves Obsidian's mob to
vanilla's values, as a client move would. The captured `mob_ai_ticks.json` has these ticks:

- `horse_player_controls`: 25 to 69 and 110 to 124.
- `pig_player_controls`: 40 to 84 and 100 to 114.

**Where to start:** have the replay send the mount's captured position as a vehicle move from the rider, through the
same path a connected client's `ServerboundMoveVehiclePacket` takes, then remove the `SteeredMounts` exclusion.
