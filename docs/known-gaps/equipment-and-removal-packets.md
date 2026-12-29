# Equipment and removal packets

**Status:** open. Who gets these packets, and in what order, differs from vanilla, and a hand swap is sent as two slots.

- **Changed gear goes to the players in range.** Vanilla sends a mob's changed equipment to the players tracking it.
  `Mob.SendEquipmentChanges` queues it for every player in range, also one whose client hasn't loaded the mob's chunk
  and doesn't know the mob.
- **Changed riders go to the players in range too**, not to those tracking the vehicle; see [Mob riders](mob-riders.md).
- **Swapped hands are sent as two slots.** When a mob's two hands hold what the other held a tick before, vanilla sends
  entity event 55 and no equipment (`LivingEntity.handleHandSwap`). Obsidian sends both slots. A player who starts to
  see the mob gets its gear directly (`Mob.SendEquipmentToAsync`), and a swap event queued just before could arrive
  after that and turn the right hands round. Clients end up showing the same hands either way. No capture has a swap.
- **A removal goes to the whole level, and can go twice.** Vanilla tells the players tracking an entity once that it's
  gone. When an entity leaves its level, such as an item whose stack is empty on its first tick, `AbstractLevel` queues
  the removal for every player there, and the tracking pass of a player who saw it sends another. Clients ignore an ID
  they don't know, so it shows only as extra packets, for example to a proxy.

**Where to start:** send both through the players that track the entity (`Player.TrackedEntities`), in one order with
the packets that start and stop the tracking.
