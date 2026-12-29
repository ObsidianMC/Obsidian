# Equipment and removal packets

**Status:** open. The packets carry what vanilla's do. Who gets them, and in what order, differs.

- **Changed gear goes to the players in range.** Vanilla sends a mob's changed equipment, and the entity event that
  swaps its hands, to the players tracking it. `Mob.SendEquipmentChanges` queues both for every player in range, also
  one whose client hasn't loaded the mob's chunk and doesn't know the mob. A player who starts to see the mob gets its
  gear directly (`Mob.SendEquipmentToAsync`), so a swap queued just before can arrive after it. That client then shows
  the two hands the wrong way round until one of them changes.
- **A removal goes to the whole level, and can go twice.** Vanilla tells the players tracking an entity once that it's
  gone. When an entity leaves its level, such as an item whose stack is empty on its first tick, `AbstractLevel` queues
  the removal for every player there, and the tracking pass of a player who saw it sends another. Clients ignore an ID
  they don't know, so it shows only as extra packets, for example to a proxy.

**Where to start:** send both through the players that track the entity (`Player.TrackedEntities`), in one order with
the packets that start and stop the tracking.
