# Movement and swing details


**Status:** open.

- **Swings from uses of entities and items in the air.** Since 26.3 the server decides when a use swings an arm: a
  use that succeeds swings it for the players around (`InteractionResult.SUCCESS`) or for everyone
  (`SUCCESS_SERVER`). Uses of blocks do (`UseItemOnPacket`, replayed by `VanillaBlockUse`); uses of entities and of
  items in the air don't track their results yet, so they show no swing.
- **Stepped movement.** Vanilla sends living entities' per-tick positions between updates as stepped `VecDelta`s and
  `PositionPath`s. Obsidian sends one linear move per update, so a mob's path between updates is a straight line.
- **Snow lifting a player.** Snow that thickens under an entity lifts it by the growth in the snow's height
  (`Entity.LiftForBlockChange`), and a player's new position is registered with the pending-teleport owner, so stale
  client movement cannot undo the lift. The lift doesn't look for a ceiling, and a rider and its vehicle are lifted
  independently; what vanilla does in those cases isn't captured.
- **Other position writers racing travel.** Serverbound player movement commits, boat client-movement commits and
  player passenger positioning now recheck teleport state at commitment. This is not a guarantee for every entity
  position write. In particular:
  - A moving piston computes a displacement and calls `Entity.UpdatePositionAsync`. Its chunk lookup can await;
    a server teleport can then commit a newer destination before the lookup resumes and writes the older position.
    Both overloads of `UpdatePositionAsync` lack a generation carried from the displacement's calculation.
  - Server-driven mob travel computes a position in `Travel` for `Mob.AI` to commit later. A server teleport can
    intervene between that calculation and the ordinary position write. Client-driven boat and plugin-mob moves
    instead carry their accepted snapshot into an owning-level transfer lock and the rider's teleport gate, where
    their generation and controlling passenger are rechecked; this does not guard server-driven mob travel.
  These races predate the pending-teleport rule. Fixing them needs generation-aware displacement/transform commits
  across those callers; it must not hold locks across chunk awaits or virtual/plugin code, or add movement limits.
- **A seat write after a plain dismount.** `PositionFromVehicle` checks the riding link under `teleportStateGate`,
  but `LeaveVehicle` changes that link under the level's transfer lock. A server-driven seat update can pass the
  membership check, then a dismount can remove the link before the seat update writes its previously calculated
  position. One stale seat write can therefore land after dismounting. This exists on 26.3.x and is not closed here;
  player teleports have a separate generation check, but a plain dismount does not advance that generation.

**Where to start:** have the entity interactions in `MainEventHandler` and the item uses in `ItemUseBehaviors`
report vanilla's result, and swing as `Living.SwingForUse` does for blocks; record a per-tick step history on `Mob` for `EntityMoveDelta`'s
stepped forms.

## Mob travel and fall distance

- **Levitation.** `EntityMovement.Move` applies levitation instead of gravity after ordinary dry travel. The
  frictionless long-jump path also corrects velocity after the move. Fluid travel skips the lift. Only a breeze
  on land has a capture for levitation. `Ghast.Travel` also takes the ordinary air correction, while vanilla's
  flying travel applies 0.91 drag on all three axes and skips levitation. Start by capturing a levitating ghast
  and a mob with ordinary travel entering water during the effect.
- **Fall distance at the start of travel.** Vanilla resets fall distance on the water sample and before travel
  with Levitation or Slow Falling. `EntityMovement.Move` handles wet contact after resolving the move, and the
  breeze's start-of-tick sample leaves the accumulated distance alone. A mob that exits water on that move or
  lands on the first move with an effect can keep an old fall. Reset the distance used by the contact pass before
  travel and capture those transitions.
- **Striders in lava.** `Living.RaiseLandingDust` skips a strider in lava but `EntityMovement.Move` still tracks
  its fall. Vanilla resets the distance and skips the fall check. Capture a strider surfacing and then landing on
  dry ground. Start at the fall check rather than the particle call.
