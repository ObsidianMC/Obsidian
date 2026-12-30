# Bosses

**Status:** open. Neither boss has a whole-mob tick capture. `mob_wandering.json` and `volume_navigation_paths.json`
cover wither wandering and paths, and `dispenser.json` covers construction. No fixture or capture scenario mentions
the ender dragon. Its tests in `Obsidian.Tests/MobParity.cs` are hand-written. See [issue #830][830].

Every entry below comes from reading both sides. None is proven by a capture.

## Wither

- **Goal priorities and main target.** Vanilla's `WitherBoss` registers charge pause (0), ranged attack (2),
  water-avoiding random flight (5), look at player (6) and random look (7). Both use retaliation (1) and nearest
  attackable target (2). Vanilla's nearest goal has no interval roll. It needs sight to acquire a target and keeps
  one it can no longer see. [`Wither.cs`][wither] uses a flight goal (0) and random stroll (5). Its nearest goal
  rolls one in five before it searches, and also needs sight to acquire.
- **When targets are chosen.** Vanilla's `Mob` runs the target and action goals before the wither's own AI step,
  and the charge pause holds move, jump and look but leaves the target selector running. Obsidian runs the
  wither's tick before its selectors, blocks the target goals during the charge and can run them in the update
  where the countdown reaches zero ([`Wither.cs`][wither]).
- **Spawn charge and explosion.** Vanilla's `WitherSkullBlock` charges the wither before adding it to the level.
  Obsidian adds it before starting the charge in [`AbstractLevel.MobBlocks.cs`][mobblocks]. `WitherBoss` blasts at
  eye height and sends the spawn event when audible. [`Wither.cs`][wither] blasts at the entity position and queues
  the event unconditionally. Vanilla checks damage types for charge bypass. Obsidian's mob damage path exempts void.
- **Chase and facing.** Vanilla's `WitherBoss` damps vertical motion before accelerating toward the entity in
  main-head metadata, and turns its yaw toward horizontal velocity. `RangedAttackGoal` also navigates toward the
  target until close with sustained sight. [`Wither.cs`][wither] steers from the live attack target in its flight
  goal, stops navigation, requests a look at the target and damps vertical motion in the mob tick.
- **Main-head shot.** Vanilla's `RangedAttackGoal` uses a 40-tick interval and tests sight on the shot tick. The
  20-block radius controls navigation. When a due shot fails its sight test, the goal starts a full wait on the
  next tick; sight coming back doesn't fire it. [`Wither.cs`][wither] clears the target on lost sight, starts the
  wait again when the target ID changes and requires the target to be within 20 blocks to fire.
- **Side-head targets and shots.** Vanilla's `WitherBoss` acquires from its box expanded by 20 horizontally and
  8 vertically, with combat targeting conditions. A head clears a failed target and waits for another check to
  acquire. [`Wither.cs`][wither] searches by range and can pick a replacement on the same check. Vanilla fires
  side slots 1 and 2 from head positions 2 and 3. Obsidian uses positions 1 and 2, reversing their sides.
- **Blue skulls and idle counters.** `WitherBoss` rolls a 0.1% blue chance on a main-head shot and uses normal
  skulls on aimed side shots, as [`Wither.cs`][wither] does. On Normal and Hard, vanilla checks the previous idle
  count before incrementing and draws continuous coordinates for the blue idle shot. Obsidian checks the
  incremented count and draws whole-block offsets. Vanilla aims at half eye height and uses body yaw and scale
  for the origins. Obsidian aims at half hitbox height and uses entity yaw and fixed offsets.
- **Side-head rotation and particles.** `WitherBoss` slews the side heads toward their targets or back toward
  body yaw when idle. It also contains head smoke, armoured particles and charge particle logic.
  [`Wither.cs`][wither] publishes the head target IDs and charge counter, with no server-side equivalents for
  those rotations or particle draws in the wither tick.
- **Breaking blocks after a hit.** `WitherBoss` starts the 20-tick break timer and bumps both idle counters before
  shared damage handling, even if that handling then rejects the hit. [`Wither.cs`][wither] does this from the
  accepted-hit hook. Vanilla sizes the break box from the current dimensions, removes the blocks in the break
  tick and signals only a successful removal. Obsidian uses a fixed 3-by-3 footprint and four layers, queues the
  removal, and queues the event if it finds a block to destroy.
- **Regeneration order.** `WitherBoss` heals one health every 20 ticks after its head updates and block breaking.
  [`Wither.cs`][wither] updates health and health metadata before handling the heads and breaking blocks.
- **Armoured damage rules.** `WitherBoss` tests the half-health threshold, then rejects a direct projectile that
  is an `AbstractArrow` (tridents included) or a `WindCharge`. A breeze's wind charge is a sibling class and isn't
  covered. It also uses a damage-type tag for wither immunity and refuses hits from withers and Wither Friends.
  [`Wither.cs`][wither] uses the same threshold and the same two attacker checks, and lists arrow, spectral arrow,
  trident and wind charge IDs in place of the classes.
- **Boss bar.** `WitherBoss` fills the purple bar by elapsed charge time during construction and by health
  afterward. [`BossMob.cs`][bar] uses health for the wither throughout the charge, so its bar starts about a third full.
- **Save state.** `WitherBoss` saves only `Invul` beyond shared mob data. [`Wither.cs`][wither] also saves the
  block-break countdown, remaining head timers and idle shot counts, and bounds `Invul` on load. It saves no head
  targets, so the first main target after a load starts a full 40-tick wait, while the side-head timers and idle
  counts carry over.

The 220-tick construction charge, one-third starting health, ten-health heal every ten charge ticks, uncharged
ordinary summon, 10–19 and 40–59 tick side-head schedules, and tracked-player bar membership match by inspection,
as rules. The ticks they land on are for a capture to show.

## Ender dragon

- **Phase changes.** Vanilla's `EnderDragonPhaseManager` calls exit and entry hooks. `EnderDragon` ticks the new
  phase once in the same tick as a transition. [`EnderDragon.cs`][dragon] resets shared phase fields and dispatches
  once, so the next phase can steer using the previous destination before it runs.
- **Holding pattern.** `DragonHoldingPatternPhase` repaths on either collision axis and rolls for landing or
  strafing using the fight's crystal count and the player nearest the podium heightmap point.
  [`EnderDragon.Navigation.cs`][nav] checks horizontal collision, counts crystals around the arena and searches
  for a player around the stored arena position.
- **Strafe player.** `DragonStrafePlayerPhase` keeps its own target and circling direction. Both count a charge
  up on each tick with the target in sight and range and down on each tick without, and shoot at five. Vanilla
  shoots when the facing error plus half a degree is below 10 degrees, and starts the fireball half the head's
  height plus 0.5 above the head's base, offset by the horizontal part of the view vector.
  [`EnderDragon.cs`][dragon] uses the shared attack target and a plain 10-degree check, and starts the fireball
  0.5 above the head's base, one block forward. [`EnderDragon.Navigation.cs`][nav] shares the circling direction
  with holding.
- **Landing approach.** `DragonLandingApproachPhase` routes opposite the player nearest the podium, using the
  heightmap at the podium for its fallback and reacting to both collision axes. [`EnderDragon.Navigation.cs`][nav]
  chooses the player around the stored arena, uses arena height for the fallback and checks horizontal collision.
- **Landing.** `DragonLandingPhase` clears its target on entry and samples the no-leaves motion-blocking heightmap
  on its first server call, which can be in the same tick. It resets the flame count at touchdown.
  [`EnderDragon.cs`][dragon] uses a cached scan for any non-air block from the arena's height to ten blocks above
  it, and resets both the flame count and accumulated seated damage.
- **Takeoff.** `DragonTakeoffPhase` picks a node opposite the phase-adjusted head look and returns to holding
  outside the 10-block radius of the heightmap podium block's centre. [`EnderDragon.Navigation.cs`][nav] uses a
  horizontal facing vector and measures departure from the stored arena.
- **Sitting flaming.** `DragonSittingFlamingPhase` counts flames on entry, scans below the head's midpoint for
  the cloud floor, and discards its cloud when it exits. [`EnderDragon.cs`][dragon] counts on completion, projects
  along body facing and stops its floor search 16 blocks below the arena.
- **Sitting scanning.** `DragonSittingScanningPhase` uses combat sight checks, accepts a vertical difference of
  exactly 10 blocks and makes a head-relative turn until facing the target. [`EnderDragon.cs`][dragon] uses a strict
  vertical cutoff, omits sight for scan and charge targets, and caps direct yaw changes at 10 degrees per tick.
- **Sitting attacking.** `DragonSittingAttackingPhase` switches on its 41st server call and plays the growl
  locally each client tick. [`EnderDragon.cs`][dragon] growls once on its first attack tick and switches on its 40th.
- **Charging player.** `DragonChargePlayerPhase` gives up if no target point was set, and begins recovery on
  either collision axis or on a distance threshold. [`EnderDragon.cs`][dragon] always uses a destination vector,
  including after load, and tests horizontal collision. Both can advance the recovery counter twice per tick.
- **Dying approach.** `DragonDeathPhase` flies toward the motion-blocking podium height, holds health at one
  until its distance or either collision flag ends the flight, and emits a periodic client particle.
  [`EnderDragon.cs`][dragon] uses the shared podium scan, tests horizontal collision only and starts its death
  animation via the kill path.
- **Hovering.** `DragonHoverPhase` starts the dragon in a sitting phase, captures its position as a fly target
  and lets ordinary steering run. [`EnderDragon.cs`][dragon] starts in the same phase but zeros motion and
  skips steering.
- **Flight graph and path.** `EnderDragon` uses 24 heightmap nodes in three rings. It gates outer nodes on the
  fight's live spike crystals, floors the closest-node query and can return no path if it makes no progress. Its
  closest-node search starts from node 0 with a squared distance of 10,000, so a far or high position yields
  node 0. [`EnderDragon.Navigation.cs`][nav] uses the same layout. It reads loaded chunks for height, counts any
  live crystals in arena range, compares unfloored positions, always returns the closest eligible node and retains
  a one-node path when search stalls.
- **Collision flags.** Vanilla's move sets both collision flags, and several phases branch on them. Obsidian's
  phases read the horizontal flag, but the dragon's travel in [`EnderDragon.cs`][dragon] adds its displacement
  without resolving block collisions, so nothing sets it. Touching a wall reaches block destruction and wall
  drag, not a phase's collision branch.
- **Body parts and hit rules.** Vanilla's `EnderDragonPart` forwards to `EnderDragon`, which moves the parts
  after flight and gives both head and neck full damage. It accepts player damage or tagged damage types.
  `AbstractDragonSittingPhase` rejects and ignites direct arrows and wind charges. [`EnderDragon.cs`][dragon]
  updates part positions before travel, reduces neck damage, checks player, crystal or explosion, and rejects
  projectiles broadly while perched, including hover, without igniting them.
- **Crystal healing and crystal death.** `EnderDragon` rolls a one-in-ten chance each tick to search its expanded
  box for a crystal and heals one health every ten ticks while linked. Obsidian refreshes its link every 20 ticks
  from a 32-block entity query, and skips healing in the dying phase. When a crystal breaks, `EnderDragonFight`
  calls back only its own tracked dragon, and not at all for a crystal of the respawn ritual, which it aborts
  instead. Vanilla's `EndCrystal` blasts first, and only for a hit that isn't an explosion. [`EndCrystal.cs`][crystal]
  notifies every dragon within 256 blocks before its blast, and doesn't check for an incoming explosion. On both
  sides a linked crystal attempts a 10-point hit on the head, which the damage rules can still refuse or reduce.
  Vanilla then lets only the holding pattern react, by strafing the attacker or else the eligible player nearest
  the crystal. [`EnderDragon.cs`][dragon] needs a player source to strafe.
- **Wing buffet and head attacks.** `EnderDragon` skips contact attacks just after it takes a hit, checks the
  victim's last mob hit for wing damage and checks team damage rules. It sweeps each wing, then the old head
  and neck boxes before moving them. [`EnderDragon.cs`][dragon] loops over nearby victims, uses its own wing hit
  timestamps, and checks refreshed head and neck boxes. It has no equivalent gates for the dragon's own hurt
  state or team damage.
- **Block destruction and wall drag.** `EnderDragon` removes blocks touched by head, neck and body, emits a
  break event at a random position in each affected box, and scales the next move when blocked.
  [`EnderDragon.cs`][dragon] sets blocks to air, skips the break event and scales stored motion after steering
  has already set this tick's displacement in [`EnderDragon.Flight.cs`][flight].
- **Death animation and experience.** `EnderDragon` rises for 200 ticks, moving its parts with it, and sends a
  global death event if audible. It pays 8% of the experience every fifth tick from 155 to 200, before that
  tick's rise, and the last 20% on tick 200, after it. [`EnderDragon.cs`][dragon] adds a yaw spin, queues an
  ordinary level event unconditionally and pays every instalment after the rise. It moves only the parent; the
  parts' boxes follow when something reads them. Both use totals of 500 or 12,000. Vanilla checks the fight's
  kill history, while Obsidian reads the dragon's `PreviouslyKilled` flag.
- **Save state.** `EnderDragon` saves phase, death time and `sitting_damage_received` beyond shared mob data.
  [`EnderDragon.cs`][dragon] shares the phase and death keys, uses its own key for seated damage, and also
  saves phase ticks, flame count, flight point, destination, arena and previous-kill status. Neither saves a live
  path or the strafe target. Vanilla's phase entry starts them empty. Obsidian restores the destination and a
  flight point clamped to 0–11, though holding can pick the middle ring, and doesn't restore the path queue.

## Where to start

Record whole-mob ticks on vanilla 26.3 in the style of the other `*_ticks.json` fixtures. Record the server tick
of every target and projectile change, and block changes as well as events. Where a capture checks sounds, vanilla
sends the wither's and the dragon's shot cues as level events gated on silence and the dragon's death as a global
event; Obsidian sends mob sounds and an ordinary level event.

- **Wither.** Record construction through the blast and an ordinary summon, with the target and shot state on the
  blast tick and the one after. Cover a target hidden from the start, a target hidden after it was acquired, a
  shot that comes due while the target is hidden, all three heads firing, idle blue shots, a hit through the
  block-break delay, and crossing half health. Save and reload during charge and during combat, and record the
  first target and shot after the load. Start the replay at [`Wither.cs`][wither] with controlled random draws
  for goal selection, skull choice and side-head checks.
- **Ender dragon.** Record an unbound hover and a fight with and without spike crystals. Cover holding, strafe,
  landing, repeated seated breath, takeoff and charge. Record linked crystal destruction, including one beside a
  second crystal, part hits and wall contact, plus first and repeat deaths and saves in strafe, charge and landing
  approach. Start in [`EnderDragon.cs`][dragon] with controlled random draws for path choices, waypoint heights
  and crystal searches. The fight's inputs come from four places, and a replay has to drive each: the arena, kill
  history and kill callback in [`AbstractLevel.EndFight.cs`][fight], the podium scan in
  [`EnderDragon.cs`][dragon], the crystal count in [`EnderDragon.Navigation.cs`][nav], and the crystal's
  destruction notice in [`EndCrystal.cs`][crystal]. The test-world generator turns off fight ticks and block
  destruction, so a replay needs a level that has them on.

[830]: https://github.com/ObsidianMC/Obsidian/issues/830
[wither]: ../../Obsidian/Entities/Wither.cs
[bar]: ../../Obsidian/Entities/BossMob.cs
[mobblocks]: ../../Obsidian/WorldData/AbstractLevel.MobBlocks.cs
[dragon]: ../../Obsidian/Entities/EnderDragon.cs
[nav]: ../../Obsidian/Entities/EnderDragon.Navigation.cs
[flight]: ../../Obsidian/Entities/EnderDragon.Flight.cs
[crystal]: ../../Obsidian/Entities/EndCrystal.cs
[fight]: ../../Obsidian/WorldData/AbstractLevel.EndFight.cs
