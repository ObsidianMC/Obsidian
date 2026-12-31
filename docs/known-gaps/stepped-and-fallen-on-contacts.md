# Stepped and fallen-on contacts

**Status:** the phase 3 inside, fallen-on and stepped-on behaviours, posed player boxes, block speed and jump factors,
stuck-in-block and entity-dependent collision are implemented; broader movement and sculk parity remain open.

`block_contact_scenarios.json` contains the original 16 live RCON cases and 185 controlled native movement cases.
`VanillaBlockContact.ScenariosMatchVanilla` compares every recorded checkpoint from the start, including ordered
writes and flags, motion, health, accepted damage types, drops and effects. No case has a blanket skip, delayed
comparison start, or ignored unexpected write. Sound playback seeds are deliberately outside the capture;
categories, positions, volume, pitch and ordering are compared. The 51 `inside_*` cases also compare removal,
remaining fire ticks, item counts, vehicle damage, hopper slots, snowflake packet fields, honey particle events,
and the next entity random integer as well as the next level random integer. Seventeen additional `review_*` cases
cover stand break/drop boundaries, Frost Walker slot checks, fire ticking and expiry, minecart slide effects, and
snow visited before a campfire. Fire-ticking cases invoke vanilla's `baseTick` before each controlled move and also
compare the shared burning flag; the mixed snow/campfire cases compare frozen ticks. These cases have no pins.

The controlled moves exercise vanilla's collision and contact routines on a dedicated server. They are not a
capture of autonomous travel or AI. In particular, `fall_slime_item` supplies its movement and therefore does not
prove item gravity timing; `farmland_fall_pig` supplies its movement and does not make vanilla's NoAI mob fall by
itself. Obsidian's ordinary items still start falling a tick later and slide farther, armor stands do not move
themselves, and NoAI mobs fall where vanilla's float. These pre-existing differences were already the reason the
16 RCON cases used teleports with gravity off. Extending complete entity-tick captures is follow-up work, rather
than an exemption from any recorded contact field.

The contact pass checks inside effects at the final box rather than along the swept movement path. A fast entity
can still cross an inside-effect block without touching it. Fall accounting separately checks water along the
movement path and at impact; the `review_water_*` cases capture those resets and a dry control. The slime edge
cases and `review_bed_edge` capture support-based restitution, and `review_jump_boost_*` capture the effect's
safe-fall-distance modifier, its removal and the resulting fall damage. These cases have no pinned differences.

Player movement remains client driven; the controlled contact cases cover posed players, mobs, armor stands, items,
boats, minecarts and primed TNT, but not player packet handling or vanilla spawn-protection policy. The probe leaves
players' and boats' fall accounting to their outer packet/tick paths, and avoids dispatching a minecart's inside
effects twice (its native `move` already dispatches them).
Obsidian does not currently enforce vanilla's spawn protection when a player tramples farmland, breaks turtle eggs
or melts powder snow.
Surface lifts use the shared immediate lift and player correction path; ceiling clearance and independently lifted
riders retain the limitations described in [movement details](movement-and-swing-details.md).

Redstone ore lighting when stepped on is supplied by the merged PR #725.

## Landing dust and event blocks

- **Player landing dust.** `EntityMovement.Move` calls `Living.RaiseLandingDust` for mob travel. The player's
  `PlayerBase.ApplyPlayerMovementAsync` path does not call it. Vanilla's `LivingEntity.checkFallDamage` sends
  dust for a sufficiently long landing for players too. The breeze capture exercises mob landings. Start with a
  player landing through the movement packet path.
- **Landing at an edge.** `Living.RaiseLandingDust` sends the dust at the entity's landing position. When a
  neighbouring block supports the entity over air, vanilla's `LivingEntity.checkFallDamage` moves the dust to
  that block's horizontal edge. Start with the support cell `EntityMovement.Move` already has at the landing.
- **Thin blocks in game events.** Where a block is found to hold the entity up, a STEP names it
  (`EntityContactPass.SteppedBlock`) and a LAND does too (`EntityContactPass.SupportUnder`), as vanilla's supporting
  position and recorded main supporting block do. Where none is found, both fall back to
  `EntityContactPass.SupportAt`, the legacy lookup a fifth of a block below the feet, which under a thin surface can
  name the block below it. Vanilla's STEP then looks 0.00001 below the feet and sends nothing if that block is air,
  so with the feet at 1.1 over a full block Obsidian sends a STEP that vanilla doesn't. Vanilla's `hit_ground` falls
  back to the fall-effect block. No capture has a step on a thin block. Two scaffolding landings in
  `block_contact_scenarios.json` are on a thin surface, but they don't record the event's block. See
  [Mob step sounds](mob-step-sounds.md) for step emission.
- **When support is sampled.** The event layer runs a new support lookup after movement. Vanilla uses the STEP
  state sampled by the move and the fall's recorded support position after the fall hook. It falls back to the
  earlier fall-effect state when no support was recorded. The captured sand landing gives both lookups the same
  answer. Pass the step state and the recorded fall support and fallback to `AbstractLevel.EmitGameEvent`.

## Poses, speed factors, stuck blocks and entity-dependent collision

A player's box follows their pose (standing, sneaking, swimming or crawling, gliding, spinning, sleeping), worked
out each tick as vanilla's `updatePlayerPose` does, and the contact pass, plates, tripwires and collision read it.
Mobs and items the server moves are slowed by soul sand and honey (speed factor), jump half as high from honey, and
are stuck in cobwebs, sweet berry bushes (which prick them from age 1, with the `sweet_berry_bush` damage type) and
powder snow. Powder snow holds up what can walk on it and catches long falls short of its top, without fall damage;
scaffolding holds up what stands on it unless it sneaks, and an unsupported bottom piece catches what's in it.
Slime damps the horizontal movement of what walks on it. These original pose and factor cases have no pins.

## Inside effects, dripleaf and shriekers

- **Cactus:** movement uses its captured collision, inset 1/16 on each horizontal side and 15/16 high; inside
  damage covers its cell, including the gap beside that collision. Damage uses `cactus`, with one point per hit.
  Items lose one of their five health per contact, including netherite items. Boats and minecarts use their
  existing vehicle damage and drop paths.
- **Campfires:** lit campfires deal one point of `campfire` damage, soul campfires two. They do not ignite ordinary
  mobs or damage items. Fire immunity and Frost Walker in the feet slot prevent damage; Fire Resistance protects
  ordinary living entities, but does not protect armor stands.
  Armor stands instead ignite for five seconds and lose 0.15 health on subsequent contacts. They break when the
  resulting health would be at most 0.5, without storing that last damage, play their break sound and drop equipment
  in slot order (except vanishing-cursed equipment), unless `block_drops` is false. Suppressing the drops still
  consumes the location draws, as vanilla's `popResource` does. Frost Walker protects stands too. Their remaining fire ticks
  count down, update the burning flag and deal 4 health every 20 ticks, even with an active Fire Resistance effect;
  fire can break a stand away from the campfire. Rain is applied after inside effects, so due burn damage can break
  a stand before rain puts it out. Survivors clear their fire counter and play the extinguish sound that pass;
  their shared Burning flag is updated by the next base tick. The rain cases explicitly supply open-sky skylight
  in the replay's empty plains chunks.
- **Honey:** side sliding resets fall distance, limits downward speed and damps a fast slide's horizontal speed.
  The level draws sound first and then event 53, which makes clients draw honey particles. Silent entities still
  consume both draws. Items slide without those effects; living entities, boats, all minecart types and primed TNT
  produce them.
- **Hoppers:** the inside hook shares the ordinary tick's push/pull implementation and cooldown, taking the touching
  item from the bowl's suction area. The tick still collects items above the hopper. The hook adds no second
  pickup implementation. `EntityContactSafety.HopperContactTriesBusyInventoryUnderTickAndTransferLocksWithoutLosingItems`
  forces inventory contention with explicit gates and checks retry and conservation across contact and ticking.
  `review_hopper_contact_before_chest_pull` captures a raw-iron item taken by contact before the block-entity tick,
  while cobblestone stays in the chest above during cooldown. This also explains why a block-entity lifecycle test
  must remove a furnace's unused input before replacing it with a hopper: random replacement drops can otherwise
  enter the hopper first. `TickingBlockEntities.BlockEntitiesTickExactlyWhileInPlace` retains every lifecycle and
  chest-transfer assertion with that isolated fixture.
- **Dripleaf:** vanilla routes standing contact through `entityInside`, including sneaking entities and items.
  Unstable lasts 10 ticks, partial 10, full 100, followed by reset. Tilt sounds, vibrations and redstone reset are
  captured. Arrows and snowballs immediately tilt it fully and schedule its 100-tick reset, even while powered
  (`projectile_block_hits.json`: `arrow_big_dripleaf`, `snowball_big_dripleaf`, `arrow_big_dripleaf_powered`).
  Ticks use the existing persisted block scheduler.
- **Shriekers:** stepping directly triggers a shriek, including sneaking or standing still. Spectators and unowned
  items/mobs do not trigger it. Both placed and natural shriekers are covered at activation; a placed shrieker's
  90-tick reset is captured. The shriek uses a scheduled block tick and emits `shriek`; placed shriekers do not
  apply darkness. The old movement-event underfoot scan is removed.
- **Powder snow:** clears fire, melts without loot when a burning entity may interact (players bypass
  `mob_griefing`, including adventure players), and sends snowflakes with vanilla's per-axis speeds and
  randomization mode. Fire-immune entities do not melt it or play an extinguish sound. Extinguishing is completed
  after all inside hooks: two touched snow cells can both melt, after both particle draws. The extinguish sound
  is audible even for a silent entity. Each snow cell queues a deferred melt check even when the entity is not yet
  burning: a later campfire hook in the same pass can ignite it. Sound eligibility uses the fire/freeze state from
  before the pass, so that ignition causes no extra extinguish sound or entity-random draws that pass.

`EntityContactSafety.EmptyAndFrostWalkerProtectedContactsAllocateNothing` checks 0 B/op for empty passes and
Frost Walker-protected mob, player and stand campfire contacts, with warmed allocation counts and no clock.

The only pinned difference is the player's fire holdoff: native player block effects set remaining fire to
`-20`, whereas Obsidian keeps zero. `VanillaBlockContact` pins exactly `-20 != 0` from tick 1 through the last
checkpoint of `inside_campfire_creative`, `inside_snow_player_griefing_off`, `inside_snow_adventure`,
`inside_shrieker_player`, `inside_shrieker_sneak` and `inside_shrieker_can_summon`. Each pin must still occur;
all other fields, including checkpoint zero, are compared normally.

What's still different:

- **Mob landing order.** `EntityMovement.Displace` applies restitution during the move. `EntityContactPass.TouchAsync`
  runs the fall hook after `Mob.RunTickAsync` has processed lava damage, push and post-travel work. When the contact
  pass runs, it emits LAND and BOUNCE before the held STEP or SWIM. Vanilla's `Entity.move` finishes the fall hook,
  ground event, restitution, bounce and movement emission before `LivingEntity.aiStep` runs inside effects. A fall onto
  shallow lava can give lava the first damage attempt in Obsidian. In vanilla, fall damage gets the first attempt.
  When the level skips a mob's contact pass, as for one that walked out of the ticking range, it emits the held STEP
  or SWIM at once (`EntityContactPass.HeldMovementEvent`) and the landing waits for a later pass, so the step comes
  first. For a mob that changed level in its tick the old level emits nothing: the held event stays until a later
  move replaces it or a later pass or skip in the new level emits it. Vanilla emits it within the move it belongs to.
- **Swept lava and mixed contacts.** `Mob.BurnInLavaAsync` checks lava where the mob stood before its move and where
  it stands after, separately from `EntityContactPass.TouchAsync`.
  Vanilla's `Entity.applyEffectsFromBlocks` checks the ordered movement segments against fluid shapes and runs
  `stepOn` before inside effects. It can find lava crossed partway through a move and order it with water, fire
  and powder snow along that path.

- **Pose fit.** Whether a pose fits checks blocks only, not the entities (boats, shulkers) and world border vanilla's
  `noCollision` also counts, so a player against a boat stands where vanilla would crouch or crawl. Obsidian never
  gives a player who dies vanilla's dying pose (0.2 by 0.2).
- **A player's movement for blocks.** Vanilla reads a player's last client move (`getKnownMovement`) for berry bush
  pricks and powder snow's snowflake draw; Obsidian reads how far the player moved since their previous tick.
- **Powder snow fall sounds.** A long fall into it plays `entity.generic.*_fall` for everything, where vanilla plays a monster's or player's
  own fall sound, as Obsidian's other fall sounds also do.
- **Who the factors and collision apply to.** Speed factors and stuck multipliers apply where an entity moves through
  `EntityMovement.Displace` (mobs and items). Boats, minecarts, primed TNT, experience orbs and falling blocks move on
  their own paths and aren't slowed; vehicles and TNT do get the entity-dependent collision. Mobs' pathfinding still
  plans with the entity-free shapes (scaffolding solid, powder snow open). A camel's dash doesn't read the jump
  factor, and a mob's jump still leaves out Jump Boost.
- **Friction** is still read from the block 0.5 below the feet's centre, not the block holding the entity up, as the
  speed and jump factors now are.

Remaining phase 3 follow-ups include swept inside contacts, player movement/negative fire-holdoff parity,
spawn protection, honey-slide advancement criteria, and complete natural-shrieker response captures. Warning
levels and a shrieker's response state are not persisted; warning suppression, warden reply sounds, summon placement
and delayed darkness still need full lifecycle parity. The broader sculk work (persisted sensor timers
and more event sources), scaffolding support and water-started bubble columns remain separate work. Calibrated
sensor filtering and vibration frequency/timing corrections were merged in #739.
