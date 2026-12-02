# Happy ghasts

**Status:** open.

The baby happy ghast (the ghastling) runs on vanilla's happy ghast brain (`HappyGhastAi.cs`): swimming, panic in the
air, looking and flying, the temptation cooldown, following temptation (to the player's eyes), then a player, then an
adult, or else a flying stroll or a flight to what it looks at, and a panic activity while it panics. Only a ghastling
ticks the brain; an adult runs its goals. A ghastling's move request sets its saved `NoGravity` flag, as vanilla's
hovering `FlyingMoveControl` does, and nothing clears it. Growing up, whether the ghast ages or its age is set, follows
vanilla's `adultGhastSetup`: the box grows to the nearest place it fits (unless the age crossed before the ghast's first
tick), the navigator's and the look control's requests are cleared, the move control drops its request but keeps the
input the ghastling left, the running behaviours stop and the vanilla brain's memories are erased.
`HappyGhastBrainReplay` replays six whole-ghastling captures (`happy_ghast_ticks.json`) and matches every field of
every tick except what its two named exclusions leave out. These parts are still Obsidian's own, or not covered by
those captures:

- **A burning ghastling doesn't look for water.** Vanilla's `AnimalPanic` sends a burning mob to the nearest water
  before it picks a random place to flee to (`AnimalPanic.java` `getPanicPos`). `FlyingPanicBehavior`, like the
  shared `AnimalPanicBehavior`, always picks a random place in the air. No capture sets a ghastling on fire.
- **Only a growing happy ghast fits its box to the blocks.** Vanilla moves any entity whose box grows to the nearest
  place it fits (`Entity.refreshDimensions`, `fudgePositionAfterSizeChange`). `FreePositions.FitAfterGrowing` does it
  for a happy ghast growing up, and only there: other babies growing up, and other size changes, keep their position.
  The search leaves out the world border, and where two free spots are equally near it may pick another one than
  vanilla, whose shape merges cells before it compares them. `ghastling_grows_up` and `ghastling_grows_up_tempted` grow
  up over a flat floor.
- **The adult keeps the ghastling's flying navigator.** Vanilla's `adultGhastSetup` gives the adult a new ground
  navigator (`createNavigation`), which its goals never use, as they move it through its move control. Obsidian keeps
  the ghastling's flying navigator and only clears its request; this was so before the ghastling had a brain.
- **A set age grows the ghast up on its next tick.** Vanilla's `setAge` runs `adultGhastSetup` at once. Obsidian runs
  it at once only for the ghast's own aging; any other age change (a plugin's, which may be on another thread, or a
  feeding player's) is recorded, and the ghast grows up at the start of its next AI step, on its tick thread. A save in
  between keeps the ghastling's brain memories. An age set to adult and back to a baby before the ghast's next tick
  skips the brain reset that vanilla runs at the first crossing. Age writes from another thread aren't serialised with
  the ghast's tick: one that lands while the tick grows the ghast up, or in the same tick as its own aging, can skip the
  reset or apply it to a baby. Plugins that set the age from the ghast's tick thread avoid both.
- **Mob sounds reach farther than vanilla's**, and step sounds aren't vanilla's. `HappyGhastBrainReplay` leaves these
  out as the camel replay does (its `SoundRange` and `StepSounds` exclusions; see [camels](camels.md) and
  [mob step sounds](mob-step-sounds.md)).
- **Not covered by the captures:** the stroll gate's flight to what the ghastling looks at (no row has a look target), a
  box over 4 blocks on a side growing up (vanilla's `refreshDimensions` then doesn't fit it), a fit that crosses into
  another region, the navigator's stuck check on a blocked ghastling, a plugin setting the age, growing up before the
  first tick (the brain's reset without the box fit), a plugin's timed memory on an adult, a load of a rotation outside
  a turn or a non-finite one, a ghastling in water (the swim behaviour and the move in water), a ghastling following an
  adult happy ghast rather than another followable mob (the capture uses a camel), a ghastling hatched from a dried
  ghast block, a ghastling spawned from bare spawn data (`FinalizeBareSpawn`), and a scale attribute other than 1 (the
  ghastling's eye height and the grown box scale with it). The adult's goals after growing up are covered only as far as
  `ghastling_grows_up` and `ghastling_grows_up_tempted` run them; the adult's own captures are in
  [mob wandering](mob-wandering.md).
