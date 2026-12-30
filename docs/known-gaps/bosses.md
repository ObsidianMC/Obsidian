# Bosses

**Status:** open. Neither boss has a whole-mob tick capture. `mob_wandering.json` and `volume_navigation_paths.json`
cover wither wandering and paths, and `dispenser.json` covers construction. No fixture or capture scenario mentions
the ender dragon. Its tests in `Obsidian.Tests/MobParity.cs` are hand-written. See [issue #830][830].

## Wither

- **Goal priorities and main target.** Vanilla's `WitherBoss` registers charge pause (0), ranged attack (2),
  water-avoiding random flight (5), look at player (6) and random look (7). Both use retaliation (1) and nearest
  attackable target (2). Vanilla's nearest goal has no interval roll or sight requirement. [`Wither.cs`][wither]
  uses a flight goal (0) and random stroll (5). Its nearest goal rolls for acquisition and requires line of sight.
- **Spawn charge and explosion.** Vanilla's `WitherSkullBlock` charges the wither before adding it to the level.
  Obsidian adds it before starting the charge in [`AbstractLevel.MobBlocks.cs`][mobblocks]. `WitherBoss` blasts at
  eye height and sends the spawn event when audible. [`Wither.cs`][wither] blasts at the entity position and queues
  the event unconditionally. Vanilla checks damage types for charge bypass. Obsidian's mob damage path exempts void.
- **Chase and facing.** Vanilla's `WitherBoss` damps vertical motion before accelerating toward the entity in
  main-head metadata, and turns its yaw toward horizontal velocity. `RangedAttackGoal` also navigates toward the
  target until close with sustained sight. [`Wither.cs`][wither] steers from the live attack target in its flight
  goal, stops navigation, requests a look at the target and damps vertical motion in the mob tick.
- **Main-head shot.** Vanilla's `RangedAttackGoal` uses a 40-tick interval and tests sight on the shot tick. The
  20-block radius controls navigation. [`Wither.cs`][wither] clears the target on lost sight, starts the wait again
  when the target ID changes and requires the target to be within 20 blocks to fire.
- **Side-head targets and shots.** Vanilla's `WitherBoss` acquires from its box expanded by 20 horizontally and
  8 vertically, with combat targeting conditions. A head clears a failed target and waits for another check to
  acquire. [`Wither.cs`][wither] searches by range and can pick a replacement on the same check. Vanilla fires
  side slots 1 and 2 from head positions 2 and 3. Obsidian uses positions 1 and 2, reversing their sides.
- **Blue skulls and idle counters.** `WitherBoss` rolls a 0.1% blue chance on a main-head shot and uses normal
  skulls on aimed side shots, as [`Wither.cs`][wither] does. On Normal and Hard, vanilla checks the previous idle
  count before incrementing and draws continuous coordinates for the blue idle shot. Obsidian checks the
  incremented count and draws whole-block offsets. Vanilla aims at half eye height and uses body yaw and scale
  for the origins. Obsidian aims at half hitbox height and uses entity yaw and fixed offsets.
- **Idle head rotation and particles.** `WitherBoss` slews the side heads toward their targets or back toward
  body yaw when idle. It also contains head smoke, armoured particles and charge particle logic.
  [`Wither.cs`][wither] publishes the head target IDs and charge counter, with no server-side equivalents for
  those rotations or particle draws in the wither tick.
- **Breaking blocks after a hit.** `WitherBoss` starts the 20-tick break timer and bumps both idle counters before
  shared damage handling, even if that handling then rejects the hit. [`Wither.cs`][wither] does this from the
  accepted-hit hook. Vanilla sizes the break box from the current dimensions and signals a successful removal.
  Obsidian uses a fixed 3-by-3 footprint and four layers, and queues the event if it finds a block to destroy.
- **Regeneration order.** `WitherBoss` heals one health every 20 ticks after its head updates and block breaking.
  [`Wither.cs`][wither] updates health and health metadata before handling the heads and breaking blocks.
- **Armoured damage rules.** `WitherBoss` tests the half-health threshold, then uses the direct projectile's
  class to reject arrows and wind charges, and uses a damage-type tag for wither immunity.
  [`Wither.cs`][wither] uses the same half-health threshold, lists arrow, spectral arrow, trident and wind charge
  IDs, and checks the attacker's type and Wither Friends tag in its boss-specific damage filter.
- **Boss bar.** `WitherBoss` fills the purple bar by elapsed charge time during construction and by health
  afterward. [`BossMob.cs`][bar] uses health for the wither throughout the charge, so its bar starts about a third full.
- **Save state.** `WitherBoss` saves only `Invul` beyond shared mob data. [`Wither.cs`][wither] also saves the
  block-break countdown, remaining head timers and idle shot counts, and bounds `Invul` on load.

The 220-tick construction charge, one-third starting health, ten-health heal every ten charge ticks, uncharged
ordinary summon, 10–19 and 40–59 tick side-head schedules, and tracked-player bar membership match by inspection.

## Ender dragon

- **Phase changes.** Vanilla's `EnderDragonPhaseManager` calls exit and entry hooks. `EnderDragon` ticks the new
  phase once in the same tick as a transition. [`EnderDragon.cs`][dragon] resets shared phase fields and dispatches
  once, so the next phase can steer using the previous destination before it runs.
- **Holding pattern.** `DragonHoldingPatternPhase` repaths on either collision axis and rolls for landing or
  strafing using the fight's crystal count and the player nearest the podium heightmap point.
  [`EnderDragon.Navigation.cs`][nav] checks horizontal collision, counts crystals around the arena and searches
  for a player around the stored arena position.
- **Strafe player.** `DragonStrafePlayerPhase` keeps its own target and circling direction. It shoots after five
  visible ticks when the facing error plus half a degree is below 10 degrees, using the view vector and head
  midpoint for the origin. [`EnderDragon.cs`][dragon] uses the shared attack target, a plain 10-degree check and
  a lower origin offset horizontally. [`EnderDragon.Navigation.cs`][nav] shares the circling direction with holding.
- **Landing approach.** `DragonLandingApproachPhase` routes opposite the player nearest the podium, using the
  heightmap at the podium for its fallback and reacting to both collision axes. [`EnderDragon.Navigation.cs`][nav]
  chooses the player around the stored arena, uses arena height for the fallback and checks horizontal collision.
- **Landing.** `DragonLandingPhase` samples the no-leaves motion-blocking heightmap on entry and resets the flame
  count at touchdown. [`EnderDragon.cs`][dragon] uses a cached local scan for any non-air block and resets both
  the flame count and accumulated seated damage.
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
  fight's live spike crystals, floors the closest-node query and can return no path if it makes no progress.
  [`EnderDragon.Navigation.cs`][nav] uses the same graph. It reads loaded chunks for height, counts any live
  crystals in arena range, compares unfloored positions and retains a one-node path when search stalls.
- **Body parts and hit rules.** Vanilla's `EnderDragonPart` forwards to `EnderDragon`, which moves the parts
  after flight and gives both head and neck full damage. It accepts player damage or tagged damage types.
  `AbstractDragonSittingPhase` rejects and ignites direct arrows and wind charges. [`EnderDragon.cs`][dragon]
  updates part positions before travel, reduces neck damage, checks player, crystal or explosion, and rejects
  projectiles broadly while perched, including hover, without igniting them.
- **Crystal healing and crystal death.** `EnderDragon` rolls a one-in-ten chance each tick to search its expanded
  box for a crystal and heals one health every ten ticks while linked. Obsidian refreshes its link every 20 ticks
  and skips healing in the dying phase. `EnderDragonFight` notifies its dragon after a crystal breaks. The dragon
  takes a 10-point head hit if linked and can strafe the attacker or a nearby player. [`EndCrystal.cs`][crystal]
  notifies all dragons in range. [`EnderDragon.cs`][dragon] takes the linked hit and needs a player source to strafe.
- **Wing buffet and head attacks.** `EnderDragon` skips contact attacks just after it takes a hit, checks the
  victim's last mob hit for wing damage and checks team damage rules. It sweeps each wing, then the old head
  and neck boxes before moving them. [`EnderDragon.cs`][dragon] loops over nearby victims, uses its own wing hit
  timestamps, and checks refreshed head and neck boxes. It has no equivalent gates for the dragon's own hurt
  state or team damage.
- **Block destruction and wall drag.** `EnderDragon` removes blocks touched by head, neck and body, emits a
  break event at a random position in each affected box, and scales the next move when blocked.
  [`EnderDragon.cs`][dragon] sets blocks to air, skips the break event and scales stored motion after steering
  has already set this tick's displacement in [`EnderDragon.Flight.cs`][flight].
- **Death animation and experience.** `EnderDragon` rises for 200 ticks, moving its parts with it. It sends a
  global death event if audible and drops XP in instalments before each rise. [`EnderDragon.cs`][dragon] adds a
  yaw spin, queues the event to the level unconditionally and pays after rising. Both use totals of 500 or
  12,000. Vanilla checks the fight's kill history, while Obsidian reads the dragon's `PreviouslyKilled` flag.
- **Save state.** `EnderDragon` saves phase, death time and `sitting_damage_received` beyond shared mob data.
  [`EnderDragon.cs`][dragon] shares the phase and death keys, uses its own key for seated damage, and also
  saves phase ticks, flame count, flight point, destination, arena and previous-kill status.

## Where to start

Record whole-mob ticks on vanilla 26.3 in the style of the other `*_ticks.json` fixtures.

- **Wither.** Record construction through the blast and an ordinary summon. Cover target loss and reacquisition,
  all three heads firing, idle blue shots, a hit through the block-break delay, and crossing half health.
  Save and reload during charge and during combat. Start the replay at [`Wither.cs`][wither] with controlled
  random draws for goal selection, skull choice and side-head checks.
- **Ender dragon.** Record an unbound hover and a fight with and without spike crystals. Cover holding, strafe,
  landing, repeated seated breath, takeoff and charge. Record linked crystal destruction, part hits and wall
  contact, plus first and repeat deaths and saves mid-phase. Start in [`EnderDragon.cs`][dragon] with controlled
  random draws for path choices, waypoint heights and crystal searches. Supply the `EnderDragonFight` inputs and
  callbacks at [`AbstractLevel.EndFight.cs`][fight] for podium, crystal count, crystal destruction and kill history.

[830]: https://github.com/ObsidianMC/Obsidian/issues/830
[wither]: ../../Obsidian/Entities/Wither.cs
[bar]: ../../Obsidian/Entities/BossMob.cs
[mobblocks]: ../../Obsidian/WorldData/AbstractLevel.MobBlocks.cs
[dragon]: ../../Obsidian/Entities/EnderDragon.cs
[nav]: ../../Obsidian/Entities/EnderDragon.Navigation.cs
[flight]: ../../Obsidian/Entities/EnderDragon.Flight.cs
[crystal]: ../../Obsidian/Entities/EndCrystal.cs
[fight]: ../../Obsidian/WorldData/AbstractLevel.EndFight.cs
