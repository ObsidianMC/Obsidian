# Mob riders

**Status:** open. A mob that rides another ticks right after it, travels, takes its seat, and gets off beside or on top of
its mount. The baby piglins' captures (`piglin_hunt_ticks.json`) check that for hoglins and piglins. What follows concerns
every riding mob and still differs from vanilla. For riding players see [Player-steered mounts](player-steered-mounts.md),
and for passengers in saves [Saved passenger trees and leads](saved-passenger-trees-and-leads.md).

## The ride tick

- **A mob spawned in its mount's tick can tick at once.** `AbstractLevel.TickWithRidersAsync` ticks whatever rides by then,
  also a mob that joined the level during this tick. Vanilla asks whether its entity tick list has the rider
  (`ServerLevel.java:850`), which can let a new one in too. Obsidian's own rule is that an entity waits for the next tick
  (`Entity.TryClaimTick`), and a rider is the exception.
- **Range and despawning.** Vanilla checks every entity for despawning before it leaves riders to their vehicle
  (`ServerLevel.java:436-453`). Obsidian's mobs do it in their own tick, so a rider of a mob that doesn't tick is never
  checked. A rider just outside the ticking range neither ticks nor goes back to its seat by itself, even if its mount
  moves on. Only a boat, a minecart or a corpse that still moves seats it. Boats and minecarts tick wherever their chunk
  is loaded, also where vanilla would stop them.
- **A rider that changed mounts.** If a rider moved to another mount during its vehicle's tick, vanilla takes it off that
  one (`ServerLevel.java:847-849`). Obsidian skips it, so it stays on. When what a rider sat on is gone from the level,
  `AbstractLevel.TicksWithVehicle` calls `LeaveVehicle`, which takes it off whatever it rides by then, also a new mount.
- **Blocks touched.** Vanilla applies the blocks a rider's travel passed before it goes back to its seat
  (`LivingEntity.java:3113-3157`). Obsidian looks at the blocks around the seat afterwards (`EntityContacts.TouchAsync`), so
  a rider can miss a berry bush it moved through or set off a tripwire at its seat.
- **Rest and falling.** Vanilla clears the motion of every rider before its tick (`Entity.java:2462-2468`) and the fall
  distance of every living one after it (`LivingEntity.java:3284-3287`). Obsidian does so only in a mob's full tick
  (`Mob.RunTickAsync`): an item or other rider that isn't a mob moves with the speed it had, and a mob that got off, or
  whose tick ended early, keeps its fall distance. A dead rider that hasn't been removed yet doesn't travel.
- **Boats and minecarts seat their riders early.** `VehicleEntity.FinishTick` and `Mob.MoveCorpse` put mob riders in their
  seats before those have ticked, and the riders that tick take the seat again after. Vanilla seats each once, after its
  tick.
- **A seat worked out during travel.** `Entity.PositionPassengers` works out a rider's seat from its mount's position
  without the transfer lock. If a plugin on another thread takes both to another level meanwhile, the rider can get its
  old coordinates there.
- **A mob that steers its mount.** Vanilla's `Mob.getNavigation` and `getMoveControl` are the mount's for a mob that steers
  one (`Mob.java:217-232`), so a jockey's goals and brain move the mount. In Obsidian only the limit on the head's turn
  (`LookControl`) and the replay's reading use `Mob.SteeredMob`. Goals and the brain's walk (`MoveToTargetBehavior`) still
  move the rider, which then goes back to its seat. No capture has a rider directing its mount.

## Getting on

- **Who may board.** Vanilla refuses a sneaking rider (`Entity.java:2550-2552`), and a species can refuse riders, as a
  strider with its eyes in lava does (`Strider.java:371-373`). `Entity.TryBoard` asks for neither. It checks the
  cooldown and free seats, and refuses the entity itself, a vehicle in another level, one that rides the entity, and
  either of them while it's on its way into a level.
- **Travel starts the cooldown.** Vanilla keeps riders on through a teleport within the level, and a mob that changes levels
  arrives without a cooldown (`Entity.java:3187-3247`). Obsidian takes riders off and seats them again
  (`Entity.TeleportAsync`), which leaves them with 60 ticks to wait, also when the teleport fails.
- **Two dismounts at 60.** `Entity.TickBoardingCooldown` keeps a cooldown that another thread restarted by comparing its
  value. If a plugin seats a mob and takes it off again while the level counts 60 down, both values are 60 and the new wait
  is a tick short. Vanilla changes it on one thread (`Entity.java:556-557, 2616`).
- **Seats.** Vanilla gives species attachment points of their own (`EntityTypes.java`). Of the riding mobs, Obsidian has a
  skeleton's, the baby hoglin's and the baby piglin's. An adult hoglin seats its rider at the top of its box, and an adult
  piglin sits with its feet there. A chicken jockey sits too far forward and too high: vanilla puts the chicken's seat 0.1
  blocks to the rear and the baby zombie's own point 0.1875 above its feet (`Zombie.java:90-92`). A skeleton sits 0.135
  blocks too high on a spider.

## Getting off

- **Vehicles that died or went away.** A rider in Obsidian gets off a mount as soon as that is dead. In vanilla it stays
  until the mount is removed (`ServerLevel.java:443-449`). When the vehicle is removed, or stands in a portal, vanilla
  leaves the rider where it is, moved only out of blocks (`LivingEntity.java:2338-2351`). Obsidian looks for a spot beside
  or on top of it as usual, also when the vehicle's chunk unloads.
- **Dead riders.** Vanilla sets down a dead rider that hasn't been removed yet like a living one
  (`LivingEntity.java:2332-2337`). Obsidian leaves it at its seat.
- **Ways off of other mounts.** `DismountSpots` puts a mob beside any animal, or else on top of what it rode. Vanilla has
  rules of their own for horses (`AbstractHorse.java:978-1022`), striders (`Strider.java:217-261`), happy ghasts
  (`HappyGhast.java:598-599`), boats (`AbstractBoat.java:665-697`) and minecarts (`AbstractMinecart.java:190-249`). It also
  tries the rider's other poses (`Animal.java:253-281`) and keeps its whole box inside the world border
  (`DismountHelper.java:40-55`). Players stay in the seat's place; see [Camels](camels.md).
- **Previous positions of the riders above.** When a mob that carries others gets off, vanilla also resets their previous
  positions (`Entity.teleportPassengers`). `Entity.StepOff` only puts them on their seats, so until their next tick they
  seem to have moved there.
- **The same mount twice.** `Entity.StepOff` looks for the spot without a lock. If a plugin on another thread puts the
  mob back on the same mount and takes it off again at the same place meanwhile, the first search moves it.
- **A move sent before the spot.** The position after a dismount is queued (`Mob.SynchronizeTeleport`), and a move in the
  same tick is sent at once (`Mob.SynchronizeMovement`). A client can apply them in the wrong order and show the mob in
  the wrong place until its next full position. The same goes for every teleport of a mob that moves in the same tick.
- **Mob-test pens.** In a mob-test world, `AbstractLevel.TryMoveEntity` reads the mob's `Dimension` to keep it in its
  pen, and `Entity.StepOff` calls it under the transfer lock. A plugin's override that waits for another thread there can
  block the level.
- **Who hears of it.** Vanilla sends a changed list of riders to the players tracking the vehicle (`ServerEntity.java:106`).
  `Entity.SynchronizePassengers` queues it for every player in range, also one whose client doesn't know the vehicle or
  the rider yet.
- **Mount and dismount game events.** `Entity.StepOff` emits `entity_dismount` at the vehicle with the rider as the
  source, before moving it aside. `Entity.TryBoard` leaves out `entity_mount`, which vanilla emits at the vehicle
  (`Entity.startRiding`). Remaining dismount cases:
  - **Travel.** `Entity.DetachPassengersForTravel` detaches under the transfer lock, which suppresses the event in
    `Entity.EmitDismount`. Vanilla emits in the source level when a rider teleports on its own within or between
    dimensions, or when a non-player vehicle moves its riders to another dimension (`Entity.teleport` and
    `ServerPlayer.teleport`). A vehicle that teleports within its level keeps its passengers aboard in vanilla.
  - **Death and removal.** `Mob.DropInvalidPassengers` and `VehicleEntity.DropInvalidPassengers` can take a dead rider
    off on the next tick. `PlayerBase.CompleteDeathAsync` detaches a player on death. Vanilla keeps riders aboard until
    removal, including the old player at respawn (`ServerLevel.tickPassenger`, `ServerPlayer.die` and
    `PlayerList.respawn`). `Entity.EmitDismount` suppresses all already removed mob riders. Vanilla's
    `Entity.setRemoved` and `removeVehicle` distinguish destruction from unload and other non-destroying removals.
  - **Disconnect from a shared vehicle.** `MainEventHandler.RemoveRiddenVehicleAsync` explicitly detaches a player
    riding alone. On a shared vehicle the event waits for invalid-passenger cleanup, which requires another vehicle
    tick. Vanilla detaches the player on disconnect (`ServerPlayer.disconnect` and `PlayerList.remove`).
  - **Several riders thrown off at once.** `Entity.EjectPassengers` emits from the first seat to the last, whether
    the vehicle sank or was removed. Vanilla's `Entity.ejectPassengers` goes from the last seat to the first, and only
    `Entity.setRemoved` goes forward. A sculk sensor in reach of both events can pick the other rider's.

**Where to start:** capture a skeleton on a spider that chases a player, with its seat, its path and the way off. It covers
the steering and the seats, which players see most.
