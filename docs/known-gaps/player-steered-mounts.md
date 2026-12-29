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

## Chicken jockey seats

Obsidian seats the jockey at the top of the chicken. Vanilla offsets the chicken's passenger attachment 0.1 blocks
rearward (`EntityTypes.java`) and places the baby zombie's vehicle attachment 0.1875 blocks above its feet
(`Zombie.java`). Obsidian's riding code uses neither offset, so the jockey sits too far forward and too high.

## When a riding player ticks

Vanilla gives a riding player its ride tick right after its vehicle's (`ServerLevel.tickPassenger`). In Obsidian a riding
player keeps its own turn in the level's tick (`AbstractLevel.TicksWithVehicle`), before or after its vehicle, so it ticks
exactly once however it gets on or off meanwhile. Mobs do follow their vehicle. No capture covers the player's case.
